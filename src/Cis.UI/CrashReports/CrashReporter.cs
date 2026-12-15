using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using Cis.Reactive;
using Cis.Storage;
using Cis.UI.Automation;

namespace Cis.UI;

/// <summary>
/// Writes a report when a run of the app ends badly, into a folder of the app's, and hands the reports of earlier runs
/// to the next (<see cref="Pending"/>, which <see cref="Application.CrashReports"/> shows the app): the app decides
/// whether to show them, send them or leave them, and marks each handled (<see cref="CrashReport.MarkHandled"/>).
/// </summary>
/// <remarks>
/// <para>
/// A run starts (<see cref="Start"/>) by leaving a marker in the folder, which it holds locked until it ends: it takes
/// the marker away as it exits as it should (<see cref="Exited"/>), or once it has written the report of its failure
/// (<see cref="Report(Exception, string?)"/>: an exception the app threw into the platform, or one nothing caught on
/// any thread, <see cref="AppDomain.UnhandledException"/>). A marker the next run finds unlocked is a run that ended
/// otherwise: killed (SIGKILL, force-quit), or crashed outside managed code. A run asked to end exited: the process
/// exiting through the runtime (<see cref="AppDomain.ProcessExit"/>: <c>Main</c> returning,
/// <see cref="Environment.Exit(int)"/>), or sent SIGTERM (as <c>kill</c> and a development loop's restart do) or SIGINT
/// (Control-C in a terminal), which end it as they would have. That run is reported as having ended without
/// exiting, with the system's own crash log of it where one is found (<see cref="FindSystemCrashLog"/>). A marker
/// still locked is a run going on beside this one, and left alone.
/// </para>
/// <para>
/// A report holds the exception (type, message, the stack, inner exceptions and those an aggregate holds), the app's
/// name, version and identifier, the system, architecture and runtime (JIT or NativeAOT), how long the process had
/// run, the time (UTC), and the last <see cref="ConsoleLines"/> lines the app wrote through <see cref="Console"/>.
/// Each is written all or nothing (<see cref="AtomicFile"/>); the newest <see cref="Keep"/> are kept.
/// </para>
/// <para>
/// Reporting a failure never throws: what can't be written is left, as the failure is what matters. It formats only
/// the exception then, cut at <see cref="MaxExceptionText"/> characters: the rest was gathered as the run started.
/// </para>
/// </remarks>
public sealed class CrashReporter : IDisposable
{
    /// <summary>How many of the last lines the app wrote to its console a report holds.</summary>
    public const int ConsoleLines = 100;

    /// <summary>The longest exception text a report holds, in characters; a longer one is cut there, and says so.</summary>
    public const int MaxExceptionText = 256 * 1024;

    private const string ReportPrefix = "crash-";
    private const string ReportExtension = ".txt";
    private const string MarkerPrefix = ".run-";
    private const int MaxMarkerBytes = 64 * 1024;

    private readonly Lock _lock = new();
    private readonly Lock _consoleLock = new();
    private readonly Queue<ConsoleLine> _console = new();
    private readonly ReactiveList<CrashReport> _pending = new();
    private readonly HashSet<Exception> _reported = new(ReferenceEqualityComparer.Instance);
    private readonly UnhandledExceptionEventHandler _unhandled;
    private readonly EventHandler _processExiting;
    private readonly List<PosixSignalRegistration> _signals = new();
    private readonly int _keep = 10;
    private IDisposable? _consoleListener;
    private FileStream? _marker;
    private string? _markerPath;
    private string _runHeader = "";
    private DateTime _processStartedUtc;
    private bool _started;
    private bool _disposed;

    /// <param name="folder">The folder the reports go in, the app's own (made if it isn't there).</param>
    /// <param name="appName">The app's name, as reports give it.</param>
    public CrashReporter(string folder, string appName)
    {
        ArgumentException.ThrowIfNullOrEmpty(folder);
        ArgumentException.ThrowIfNullOrEmpty(appName);
        Folder = System.IO.Path.GetFullPath(folder);
        AppName = appName;
        _unhandled = OnUnhandledException;
        _processExiting = OnProcessExit;
    }

    /// <summary>The folder the reports go in.</summary>
    public string Folder { get; }

    /// <summary>The app's name, as reports give it.</summary>
    public string AppName { get; }

    /// <summary>The app's version, as reports give it; null where it isn't known.</summary>
    public string? Version { get; init; }

    /// <summary>The app's identifier (a bundle identifier on macOS), as reports give it; null where it has none.</summary>
    public string? Identifier { get; init; }

    /// <summary>How many reports are kept: the newest; 10 unless set.</summary>
    /// <exception cref="ArgumentOutOfRangeException">Less than one.</exception>
    public int Keep
    {
        get => _keep;
        init
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, 1);
            _keep = value;
        }
    }

    /// <summary>
    /// Finds the system's own crash log of a run that ended without exiting, from the name of its executable and when it
    /// started: a path, or null. Null (the default) looks for none. Desktop apps on macOS look in
    /// <c>~/Library/Logs/DiagnosticReports</c>.
    /// </summary>
    public Func<string, DateTimeOffset, string?>? FindSystemCrashLog { get; init; }

    /// <summary>The clock reports are timed by: the system's unless set.</summary>
    public TimeProvider Time { get; init; } = TimeProvider.System;

    /// <summary>
    /// The reports of earlier runs not yet handled, oldest first, as <see cref="Start"/> found them (with those of runs
    /// it found ended without exiting); a report leaves as it is marked handled. Reading it in a computation follows it.
    /// Never the reports this run writes: those are the next run's.
    /// </summary>
    public IReadOnlyList<CrashReport> Pending => _pending;

    /// <summary>
    /// Starts the run: reports the runs that ended without exiting, reads the reports not yet handled
    /// (<see cref="Pending"/>), leaves this run's marker, keeps the last lines the app writes to its console, and reports
    /// an exception nothing catches on any thread. On the thread that made it (the UI thread), before the app runs. A
    /// folder that can't be written turns reporting off for the run (said on the standard error), rather than stopping
    /// the app.
    /// </summary>
    /// <exception cref="InvalidOperationException">It started already.</exception>
    public void Start()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_started) throw new InvalidOperationException("The crash reporter started already.");
        _started = true;
        var now = Time.GetUtcNow();
        try
        {
            _processStartedUtc = Process.GetCurrentProcess().StartTime.ToUniversalTime();
        }
        catch (Exception e) when (e is InvalidOperationException or NotSupportedException or System.ComponentModel.Win32Exception)
        {
            _processStartedUtc = now.UtcDateTime;
        }
        _runHeader = RunHeader(now);
        try
        {
            Directory.CreateDirectory(Folder);
            ReportEndedRuns(now);
            var reports = ReadReports();
            _pending.Reset(reports);
            LeaveMarker(now);
        }
        catch (Exception e)
        {
            // Whatever is in the folder (a file of the user's, one of another version's) never stops the app starting.
            Console.Error.WriteLine($"cis: crash reports are off for this run: {e.Message}");
        }
        _consoleListener = ConsoleCapture.Listen(KeepLine);
        AppDomain.CurrentDomain.UnhandledException += _unhandled;
        AppDomain.CurrentDomain.ProcessExit += _processExiting;
        foreach (var signal in (ReadOnlySpan<PosixSignal>)[PosixSignal.SIGTERM, PosixSignal.SIGINT])
        {
            try
            {
                // Not cancelled: the signal ends the process as it would have, this run's marker taken away first.
                _signals.Add(PosixSignalRegistration.Create(signal, _ => Exited()));
            }
            catch (PlatformNotSupportedException)
            {
                // A platform without the signal: nothing sends it.
            }
        }
    }

    /// <summary>
    /// The run ended as it should (the app exited): takes this run's marker away, so the next run finds nothing to
    /// report of it. Once; later calls do nothing.
    /// </summary>
    public void Exited()
    {
        lock (_lock) RemoveMarker();
    }

    /// <summary>
    /// Writes the report of the app's failure with <paramref name="exception"/>, once for each exception (the same one
    /// reported again, as the platform rethrows it, is written once), and takes this run's marker away: its end is told.
    /// On any thread; never throws.
    /// </summary>
    /// <param name="where">Where the failure happened, as the report says it; the app reported it, unless given.</param>
    /// <returns>The report written; null if it was written before, or couldn't be.</returns>
    public CrashReport? Report(Exception exception, string? where = null)
    {
        if (exception is null) return null;
        try
        {
            lock (_lock)
            {
                if (_reported.Contains(exception)) return null;
                var now = Time.GetUtcNow();
                // Reported before the run started (or without it): what the report says of the run is gathered now.
                if (_runHeader.Length == 0) _runHeader = RunHeader(now);
                var text = FailureReport(exception, where ?? "reported by the app", now);
                var path = Write(text, now, Environment.ProcessId);
                // Once written: one that couldn't be (the disk full for a moment) is tried again as it is reported again.
                _reported.Add(exception);
                RemoveMarker();
                Prune();
                return CrashReport.Written(path, text, owner: null, now);
            }
        }
        catch (Exception)
        {
            // Out of memory, a full disk, a folder gone: the failure itself is what matters, and goes on as it would.
            return null;
        }
    }

    /// <summary>
    /// Stops following the console and exceptions nothing catches, and lets go of this run's marker: one left (the run
    /// neither exited nor reported its failure) is reported by the next run as ended without exiting.
    /// </summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        AppDomain.CurrentDomain.UnhandledException -= _unhandled;
        AppDomain.CurrentDomain.ProcessExit -= _processExiting;
        foreach (var signal in _signals) signal.Dispose();
        _signals.Clear();
        _consoleListener?.Dispose();
        _consoleListener = null;
        lock (_lock)
        {
            _marker?.Dispose();
            _marker = null;
        }
    }

    internal void Handled(CrashReport report) => _pending.Remove(report);

    /// <summary>The path of this run's marker while it holds one; null otherwise.</summary>
    internal string? MarkerPath
    {
        get
        {
            lock (_lock) return _marker is null ? null : _markerPath;
        }
    }

    // The process exits through the runtime (Main returned, Environment.Exit): asked to end, not ended badly, so the run
    // exited. An exception nothing caught, Environment.FailFast, SIGKILL and a native crash end the process without this;
    // SIGTERM and SIGINT don't raise it either (.NET 10 ends the process on them directly), so they are followed above.
    internal void OnProcessExit(object? sender, EventArgs e) => Exited();

    // An exception nothing caught, on any thread: written before the process ends, as it does after this.
    internal void OnUnhandledException(object? sender, UnhandledExceptionEventArgs e)
    {
        var exception = e.ExceptionObject as Exception ?? new InvalidOperationException($"An object that isn't an exception was thrown: {e.ExceptionObject}");
        var thread = Thread.CurrentThread;
        var name = thread.Name is { Length: > 0 } named ? $"thread \"{named}\"" : thread.IsThreadPoolThread ? "a thread pool thread" : "a thread";
        Report(exception, $"{name} ({thread.ManagedThreadId}): nothing caught it{(e.IsTerminating ? ", and the process ended" : "")}");
    }

    /// <summary>What a report says of the run: gathered as it starts, so that a failure only formats the exception.</summary>
    private string RunHeader(DateTimeOffset now)
    {
        var text = new StringBuilder();
        CrashReportFormat.AppendLine(text, CrashReportFormat.AppKey, AppName);
        CrashReportFormat.AppendLine(text, CrashReportFormat.VersionKey, Version);
        CrashReportFormat.AppendLine(text, CrashReportFormat.IdentifierKey, Identifier);
        CrashReportFormat.AppendLine(text, CrashReportFormat.ExecutableKey, ExecutableName());
        CrashReportFormat.AppendLine(text, CrashReportFormat.ProcessKey, Environment.ProcessId.ToString(CultureInfo.InvariantCulture));
        CrashReportFormat.AppendLine(text, CrashReportFormat.RunStartedKey, CrashReportFormat.FormatTime(now));
        CrashReportFormat.AppendLine(text, CrashReportFormat.SystemKey, SystemName());
        CrashReportFormat.AppendLine(text, CrashReportFormat.ArchitectureKey, RuntimeInformation.ProcessArchitecture.ToString());
        CrashReportFormat.AppendLine(text, CrashReportFormat.RuntimeKey,
            $"{RuntimeInformation.FrameworkDescription}, {(RuntimeFeature.IsDynamicCodeSupported ? "JIT" : "NativeAOT")}");
        return text.ToString();
    }

    /// <summary>The name the system knows the process by: its executable's (<c>dotnet</c> for an app run with it).</summary>
    private static string ExecutableName() =>
        Environment.ProcessPath is { Length: > 0 } path ? System.IO.Path.GetFileName(path) : CrashReportFormat.Unknown;

    /// <summary>The system's name and version, as .NET gives it ("macOS 26.6.0").</summary>
    private static string SystemName() => RuntimeInformation.OSDescription;

    private string FailureReport(Exception exception, string where, DateTimeOffset now)
    {
        var text = new StringBuilder(4096);
        CrashReportFormat.AppendLine(text, CrashReportFormat.KindKey, CrashReportFormat.Failed);
        CrashReportFormat.AppendLine(text, CrashReportFormat.TimeKey, CrashReportFormat.FormatTime(now));
        CrashReportFormat.AppendLine(text, CrashReportFormat.SummaryKey, Summary(exception));
        text.Append(_runHeader);
        var uptime = DateTime.UtcNow - _processStartedUtc;
        CrashReportFormat.AppendLine(text, CrashReportFormat.UptimeKey,
            _started && uptime >= TimeSpan.Zero ? uptime.ToString(@"d\.hh\:mm\:ss\.fff", CultureInfo.InvariantCulture) : null);
        CrashReportFormat.AppendLine(text, CrashReportFormat.WhereKey, where);
        text.Append("\nException:\n");
        AppendException(text, exception);
        AppendConsole(text);
        return text.ToString();
    }

    private static string Summary(Exception exception)
    {
        try
        {
            var message = exception.Message;
            var end = message.AsSpan().IndexOfAny('\r', '\n');
            return $"{exception.GetType().FullName}: {(end < 0 ? message : message[..end])}";
        }
        catch (Exception)
        {
            return exception.GetType().FullName ?? "An exception";
        }
    }

    private static void AppendException(StringBuilder text, Exception exception)
    {
        string written;
        try
        {
            // The type, message and stack, with the inner exceptions' and those an aggregate holds.
            // Its lines end as the report's do, on every system (.NET ends them with the system's newline).
            written = exception.ToString().ReplaceLineEndings("\n");
        }
        catch (Exception)
        {
            // Its message or stack threw: the type is all there is.
            written = exception.GetType().FullName ?? "An exception";
        }
        if (written.Length > MaxExceptionText)
        {
            text.Append(written, 0, MaxExceptionText).Append(CultureInfo.InvariantCulture, $"\n[… cut at {MaxExceptionText} of {written.Length} characters]");
        }
        else
        {
            text.Append(written);
        }
        text.Append('\n');
    }

    private void AppendConsole(StringBuilder text)
    {
        ConsoleLine[] lines;
        lock (_consoleLock) lines = _console.ToArray();
        if (lines.Length == 0) return;
        text.Append(CultureInfo.InvariantCulture, $"\nConsole (the last {lines.Length} lines):\n");
        foreach (var line in lines)
        {
            text.Append(line.Time.UtcDateTime.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture))
                .Append(line.Stream == ConsoleStream.Error ? " err " : " out ")
                .Append(line.Text)
                .Append('\n');
        }
    }

    // Under the writer's lock (see ConsoleCapture): only this, and never the console.
    private void KeepLine(ConsoleLine line)
    {
        lock (_consoleLock)
        {
            if (_console.Count == ConsoleLines) _console.Dequeue();
            _console.Enqueue(line);
        }
    }

    /// <summary>Writes a report into the folder, named for its time and process; returns its path.</summary>
    private string Write(string text, DateTimeOffset time, int processId)
    {
        Directory.CreateDirectory(Folder);
        var name = $"{ReportPrefix}{time.UtcDateTime.ToString("yyyyMMdd'T'HHmmss'.'fff'Z'", CultureInfo.InvariantCulture)}-{processId.ToString(CultureInfo.InvariantCulture)}";
        var path = System.IO.Path.Combine(Folder, name + ReportExtension);
        for (var i = 2; File.Exists(path); i++) path = System.IO.Path.Combine(Folder, $"{name}-{i.ToString(CultureInfo.InvariantCulture)}{ReportExtension}");
        AtomicFile.Write(path, Encoding.UTF8.GetBytes(text));
        return path;
    }

    /// <summary>The report files in the folder, oldest first (their names start with their time).</summary>
    private string[] ReportFiles()
    {
        var files = Directory.GetFiles(Folder, ReportPrefix + "*" + ReportExtension);
        Array.Sort(files, StringComparer.Ordinal);
        return files;
    }

    private List<CrashReport> ReadReports()
    {
        Prune();
        var reports = new List<CrashReport>();
        foreach (var file in ReportFiles())
        {
            if (CrashReport.Read(file, this) is { } report) reports.Add(report);
        }
        reports.Sort(static (a, b) => a.Time.CompareTo(b.Time));
        return reports;
    }

    /// <summary>Deletes the oldest reports beyond <see cref="Keep"/>.</summary>
    private void Prune()
    {
        string[] files;
        try
        {
            files = ReportFiles();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return;
        }
        for (var i = 0; i < files.Length - _keep; i++)
        {
            try
            {
                File.Delete(files[i]);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    /// <summary>
    /// Reports each run whose marker is left unlocked: it ended without exiting or reporting a failure. A marker locked
    /// is a run going on (another instance); one another run is reporting meanwhile is locked by it, or gone.
    /// </summary>
    private void ReportEndedRuns(DateTimeOffset now)
    {
        foreach (var path in Directory.GetFiles(Folder, MarkerPrefix + "*"))
        {
            FileStream marker;
            try
            {
                marker = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, HeldAlone);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                continue;
            }
            using (marker)
            {
                try
                {
                    var bytes = new byte[(int)Math.Min(marker.Length, MaxMarkerBytes)];
                    marker.ReadExactly(bytes);
                    var run = CrashReportFormat.ParseHeader(Encoding.UTF8.GetString(bytes));
                    var processId = run.TryGetValue(CrashReportFormat.ProcessKey, out var id) && int.TryParse(id, CultureInfo.InvariantCulture, out var pid) ? pid : 0;
                    Write(EndedReport(run, now), now, processId);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    // Not reported: the marker stays for a later run to report.
                    continue;
                }
                // Deleted while locked: another run looking at it meanwhile finds it locked, then gone.
                TryDelete(path);
            }
        }
    }

    private string EndedReport(Dictionary<string, string> run, DateTimeOffset now)
    {
        var app = run.TryGetValue(CrashReportFormat.AppKey, out var name) ? name : AppName;
        string? systemLog = null;
        if (FindSystemCrashLog is { } find && run.TryGetValue(CrashReportFormat.ExecutableKey, out var executable)
            && run.TryGetValue(CrashReportFormat.RunStartedKey, out var started) && CrashReportFormat.TryParseTime(started, out var start))
        {
            try
            {
                systemLog = find(executable, start);
            }
            catch (Exception)
            {
                // A log that can't be looked for is left out: the run is reported all the same.
            }
        }
        var text = new StringBuilder();
        CrashReportFormat.AppendLine(text, CrashReportFormat.KindKey, CrashReportFormat.EndedWithoutExiting);
        CrashReportFormat.AppendLine(text, CrashReportFormat.TimeKey, CrashReportFormat.FormatTime(now));
        CrashReportFormat.AppendLine(text, CrashReportFormat.SummaryKey, $"{app} ended without exiting.");
        foreach (var key in (ReadOnlySpan<string>)[CrashReportFormat.AppKey, CrashReportFormat.VersionKey, CrashReportFormat.IdentifierKey,
            CrashReportFormat.ExecutableKey, CrashReportFormat.ProcessKey, CrashReportFormat.RunStartedKey, CrashReportFormat.SystemKey,
            CrashReportFormat.ArchitectureKey, CrashReportFormat.RuntimeKey])
        {
            CrashReportFormat.AppendLine(text, key, run.GetValueOrDefault(key));
        }
        if (systemLog is not null) CrashReportFormat.AppendLine(text, CrashReportFormat.SystemCrashLogKey, systemLog);
        text.Append("\nThe run ended without exiting, and without an exception reaching the app's failure handling: the process was ended ")
            .Append("from outside (killed, force-quit) or crashed outside managed code. Found as the next run started.\n");
        text.Append(systemLog is null
            ? "The system kept no crash log of it that was found.\n"
            : "The system's crash log above is of a process of the same name, written after the run started: likely this run's.\n");
        return text.ToString();
    }

    /// <summary>Leaves this run's marker, locked until the process lets go of it (it exits, or is ended).</summary>
    private void LeaveMarker(DateTimeOffset now)
    {
        var path = System.IO.Path.Combine(Folder,
            $"{MarkerPrefix}{Environment.ProcessId.ToString(CultureInfo.InvariantCulture)}-{now.UtcDateTime.ToString("yyyyMMdd'T'HHmmssfffffff", CultureInfo.InvariantCulture)}");
        var marker = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, HeldAlone);
        try
        {
            // Not flushed to the disk, which would cost every launch a sync: a run ended by the power going off is the
            // system's ending, not the app's, and if its marker is lost with it, so is nothing of the app's.
            marker.Write(Encoding.UTF8.GetBytes(_runHeader));
            marker.Flush();
        }
        catch
        {
            marker.Dispose();
            TryDelete(path);
            throw;
        }
        lock (_lock)
        {
            _marker = marker;
            _markerPath = path;
        }
    }

    // Under the lock.
    private void RemoveMarker()
    {
        if (_marker is null) return;
        // Deleted while still locked: a run starting meanwhile finds it locked, then gone.
        TryDelete(_markerPath!);
        _marker.Dispose();
        _marker = null;
    }

    /// <summary>
    /// How a marker is opened: shared with no other open, which is the lock, yet deletable while held, as a marker is
    /// deleted before it is let go of. On Unix .NET takes <see cref="FileShare.None"/> as an exclusive <c>flock</c>, and
    /// a file can be deleted however it is open; on Windows a file can be deleted while open only if every open shares
    /// deleting, and sharing nothing else still keeps out any other open for reading or writing.
    /// </summary>
    private static FileShare HeldAlone => OperatingSystem.IsWindows() ? FileShare.Delete : FileShare.None;

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }
}

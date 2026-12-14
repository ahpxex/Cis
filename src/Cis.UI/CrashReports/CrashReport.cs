using System.Globalization;
using System.Text;

namespace Cis.UI;

/// <summary>How a run of the app that a <see cref="CrashReport"/> tells of ended.</summary>
public enum CrashReportKind
{
    /// <summary>The app failed with an exception nothing caught: the report has it, with its stack.</summary>
    Failed,

    /// <summary>
    /// The run ended without exiting and without an exception reaching the app's failure handling: the process was
    /// ended from outside (killed, force-quit) or crashed outside managed code. The system may have a crash log of it
    /// (<see cref="CrashReport.SystemCrashLog"/>).
    /// </summary>
    EndedWithoutExiting,
}

/// <summary>
/// A report of a run of the app that ended badly, as <see cref="CrashReporter"/> wrote it: a text file the app can show
/// the user, send, or leave, and marks handled once it has (<see cref="MarkHandled"/>).
/// </summary>
/// <remarks>
/// The file is plain text: a header of <c>Key: value</c> lines (what this reads its properties from), a blank line,
/// then the exception with its stack and the last lines the app wrote to its console. <see cref="Text"/> is all of it,
/// as it is to be shown or copied.
/// </remarks>
public sealed class CrashReport
{
    /// <summary>How much of a report file is read, at most: a report is written far smaller (<see cref="CrashReporter"/>).</summary>
    internal const int MaxReadBytes = 2 * 1024 * 1024;

    private readonly CrashReporter? _owner;

    private CrashReport(CrashReporter? owner, string path, string text, IReadOnlyDictionary<string, string> header, DateTimeOffset written)
    {
        _owner = owner;
        Path = path;
        Text = text;
        Kind = header.TryGetValue(CrashReportFormat.KindKey, out var kind) && kind == CrashReportFormat.EndedWithoutExiting
            ? CrashReportKind.EndedWithoutExiting
            : CrashReportKind.Failed;
        Time = header.TryGetValue(CrashReportFormat.TimeKey, out var time) && CrashReportFormat.TryParseTime(time, out var parsed) ? parsed : written;
        RunStarted = header.TryGetValue(CrashReportFormat.RunStartedKey, out var started) && CrashReportFormat.TryParseTime(started, out var start) ? start : null;
        Summary = header.TryGetValue(CrashReportFormat.SummaryKey, out var summary) && summary.Length > 0 ? summary : "The app ended unexpectedly.";
        AppVersion = header.TryGetValue(CrashReportFormat.VersionKey, out var version) && version != CrashReportFormat.Unknown ? version : null;
        SystemCrashLog = header.TryGetValue(CrashReportFormat.SystemCrashLogKey, out var log) && log.Length > 0 ? log : null;
    }

    /// <summary>The report's file.</summary>
    public string Path { get; }

    /// <summary>How the run ended.</summary>
    public CrashReportKind Kind { get; }

    /// <summary>
    /// When the report was written (UTC): as the app failed; for a run that ended without exiting, when the next run
    /// found it had (when it ended isn't known: some time after <see cref="RunStarted"/>).
    /// </summary>
    public DateTimeOffset Time { get; }

    /// <summary>When the run the report tells of started (UTC), if the report says.</summary>
    public DateTimeOffset? RunStarted { get; }

    /// <summary>
    /// One line saying what happened, to show the user: the exception's type and the first line of its message, or that
    /// the app ended without exiting.
    /// </summary>
    public string Summary { get; }

    /// <summary>The version of the app that ran, if it was known (a bundle's, on macOS); null otherwise.</summary>
    public string? AppVersion { get; }

    /// <summary>
    /// The system's own crash log of the run, where one was found (on macOS, in <c>~/Library/Logs/DiagnosticReports</c>,
    /// by the process's name and time: likely the run's, not certainly), for a run that ended without exiting; null
    /// otherwise.
    /// </summary>
    public string? SystemCrashLog { get; }

    /// <summary>The whole report, as written: to show the user or send.</summary>
    public string Text { get; }

    /// <summary>
    /// The app is done with the report (showed it, sent it, or decided to leave it): deletes its file and takes it out of
    /// the reporter's <see cref="CrashReporter.Pending"/> (and so <see cref="Application.CrashReports"/>). On the UI
    /// thread. A file that can't be deleted (gone already, its folder closed) is left, and the report still leaves the
    /// list.
    /// </summary>
    public void MarkHandled()
    {
        try
        {
            File.Delete(Path);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
        _owner?.Handled(this);
    }

    public override string ToString() => $"{Kind} at {Time:O}: {Summary}";

    /// <summary>Reads the report at <paramref name="path"/>, as much of it as <see cref="MaxReadBytes"/>; null if it can't be read.</summary>
    internal static CrashReport? Read(string path, CrashReporter? owner)
    {
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var length = (int)Math.Min(file.Length, MaxReadBytes);
            var bytes = new byte[length];
            file.ReadExactly(bytes);
            var text = Encoding.UTF8.GetString(bytes);
            if (file.Length > MaxReadBytes) text += "\n[…]";
            return new CrashReport(owner, path, text, CrashReportFormat.ParseHeader(text), new DateTimeOffset(File.GetLastWriteTimeUtc(path), TimeSpan.Zero));
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>A report just written, from its text.</summary>
    internal static CrashReport Written(string path, string text, CrashReporter? owner, DateTimeOffset time) =>
        new(owner, path, text, CrashReportFormat.ParseHeader(text), time);
}

/// <summary>The keys and values of a crash report's header, written and read the same way.</summary>
internal static class CrashReportFormat
{
    public const string KindKey = "Kind";
    public const string TimeKey = "Time";
    public const string SummaryKey = "Summary";
    public const string AppKey = "App";
    public const string VersionKey = "Version";
    public const string IdentifierKey = "Identifier";
    public const string ProcessKey = "Process";
    public const string ExecutableKey = "Executable";
    public const string RunStartedKey = "Run started";
    public const string UptimeKey = "Uptime";
    public const string SystemKey = "System";
    public const string ArchitectureKey = "Architecture";
    public const string RuntimeKey = "Runtime";
    public const string WhereKey = "Where";
    public const string SystemCrashLogKey = "System crash log";

    public const string Failed = "failed";
    public const string EndedWithoutExiting = "ended without exiting";
    public const string Unknown = "unknown";

    /// <summary>The longest value a header line holds; a longer one is cut there.</summary>
    public const int MaxValue = 300;

    /// <summary>The header's <c>Key: value</c> lines, up to the first blank line.</summary>
    public static Dictionary<string, string> ParseHeader(string text)
    {
        var header = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var line in text.AsSpan().EnumerateLines())
        {
            if (line.IsWhiteSpace()) break;
            var colon = line.IndexOf(": ", StringComparison.Ordinal);
            if (colon <= 0) continue;
            header.TryAdd(line[..colon].ToString(), line[(colon + 2)..].Trim().ToString());
        }
        return header;
    }

    /// <summary>Appends a header line, its value on one line and cut at <see cref="MaxValue"/>.</summary>
    public static void AppendLine(StringBuilder text, string key, string? value)
    {
        text.Append(key).Append(": ");
        var start = text.Length;
        foreach (var c in (value ?? Unknown).AsSpan())
        {
            if (text.Length - start >= MaxValue)
            {
                text.Append('…');
                break;
            }
            text.Append(char.IsControl(c) ? ' ' : c);
        }
        text.Append('\n');
    }

    public static string FormatTime(DateTimeOffset time) => time.UtcDateTime.ToString("O", CultureInfo.InvariantCulture);

    public static bool TryParseTime(string text, out DateTimeOffset time) =>
        DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out time);
}

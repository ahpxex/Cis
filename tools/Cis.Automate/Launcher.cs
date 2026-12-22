using System.Diagnostics;
using System.Globalization;
using System.Text;
using Cis.UI.Automation;

namespace Cis.Automate;

/// <summary>
/// Starts an app serving automation and stops it again, so that an agent doesn't write the same shell around every run:
/// a private folder, <c>CIS_AUTOMATION</c> set to a socket in it, the app detached with its output in a log, a wait for
/// its first window, and the log's end when it dies first instead of a wait that runs out.
/// </summary>
/// <remarks>
/// Each launched app has a folder <c>&lt;root&gt;/&lt;name&gt;/</c>, only the user's (mode 700, like the development
/// server's), holding the socket <c>s</c>, the app's output <c>log</c>, <c>pid</c> (the process id and when it started,
/// so that a process id the system has since given to another process is never taken for the app) and the
/// <c>command</c> it was started with. Launching a name that runs already stops that run first, so launch is also a
/// restart. Stopping closes the app's windows through its automation (the app's own way out, which saves what it saves
/// on closing), and kills it with everything it started (a <c>dotnet watch</c> and its app) only when that doesn't end
/// it.
/// </remarks>
internal sealed class Launcher(string root, TextWriter output, TextWriter error)
{
    // A socket's path is limited by sockaddr_un (104 bytes on macOS, 108 on Linux), less the terminating zero.
    private const int LogLines = 40;

    /// <summary>The folder launched apps are kept in: <c>cis-&lt;user&gt;/launched</c> in the user's temporary folder.</summary>
    public static string DefaultRoot => Path.Combine(UserFolder, "launched");

    /// <summary>The user's folder for Cis's sockets, where development builds serve too (DevelopmentServer).</summary>
    public static string UserFolder => Path.Combine(Path.GetTempPath(), "cis-" + SafeName(Environment.UserName));

    /// <summary>
    /// The name a command's app goes by when none is given: the project of <c>--project</c> (as <c>dotnet run</c> and
    /// <c>dotnet watch</c> take it), else the first argument that is an assembly or project file, else the program's.
    /// </summary>
    public static string NameFor(IReadOnlyList<string> command)
    {
        ArgumentNullException.ThrowIfNull(command);
        for (var i = 0; i + 1 < command.Count; i++)
        {
            if (command[i] is "--project" or "-p") return SafeName(BaseName(command[i + 1]));
        }
        foreach (var word in command.Skip(1))
        {
            if (word.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) || word.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase))
                return SafeName(BaseName(word));
        }
        return SafeName(BaseName(command[0]));
    }

    /// <summary>
    /// A path's last part without the extension of an assembly, project or program: <c>samples/Cis.Todo</c> is
    /// Cis.Todo, not Cis, as a dotted name's last part isn't an extension.
    /// </summary>
    private static string BaseName(string path)
    {
        var name = Path.GetFileName(path.TrimEnd('/', '\\'));
        foreach (var extension in (ReadOnlySpan<string>)[".dll", ".csproj", ".exe"])
        {
            if (name.Length > extension.Length && name.EndsWith(extension, StringComparison.OrdinalIgnoreCase)) return name[..^extension.Length];
        }
        return name;
    }

    /// <summary>A name made safe for a file: letters, digits, dots, dashes and underscores kept, anything else a dash.</summary>
    public static string SafeName(string name)
    {
        var safe = new StringBuilder(name.Length);
        foreach (var c in name) safe.Append(char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_' ? c : '-');
        return safe.Length == 0 ? "app" : safe.ToString();
    }

    /// <summary>The socket a launched app serves at, or null if nothing was launched as <paramref name="name"/>.</summary>
    /// <exception cref="IOException">A folder on the way isn't the user's alone (see <see cref="CheckPrivate"/>).</exception>
    public string? SocketOf(string name)
    {
        var folder = Path.Combine(root, name);
        if (!Directory.Exists(folder)) return null;
        foreach (var path in FoldersTo(folder)) CheckPrivate(path);
        return Path.Combine(folder, "s");
    }

    /// <summary>
    /// Checks that <paramref name="folder"/> is a folder, not a link, that only the user may enter or list
    /// (<see cref="PrivateFolder"/>), as the folders an app's channel is served from must be. A channel in a folder
    /// someone else made (in a shared temporary folder such as Linux's /tmp) would be theirs, and a client connecting to
    /// it would send them the text it types.
    /// </summary>
    /// <exception cref="IOException">It isn't.</exception>
    public static void CheckPrivate(string folder)
    {
        if (PrivateFolder.Problem(folder) is { } problem) throw new IOException($"{problem}: not using a channel in it.");
    }

    /// <summary><paramref name="folder"/> and the folders above it up to the user's folder (or only it, outside that).</summary>
    private List<string> FoldersTo(string folder)
    {
        var folders = new List<string> { folder };
        for (var parent = Path.GetDirectoryName(folder); parent is not null && (Within(parent, UserFolder) || Within(parent, root)); parent = Path.GetDirectoryName(parent))
            folders.Insert(0, parent);
        return folders;
    }

    private static bool Within(string path, string folder) =>
        path == folder || path.StartsWith(folder.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.Ordinal);

    /// <summary>
    /// Starts <paramref name="command"/> as <paramref name="name"/> (else <see cref="NameFor"/>) and waits up to
    /// <paramref name="timeout"/> for it to serve automation with a window open. 0 when it does; 1 when it exits first or
    /// the time runs out (the end of its log said; one still running is left running); 2 when it can't be started.
    /// </summary>
    public async Task<int> LaunchAsync(string? name, TimeSpan timeout, IReadOnlyList<string> command)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (command.Count == 0)
        {
            error.WriteLine("cis-automate: say what to launch after \"--\": cis-automate launch -- dotnet artifacts/bin/Cis.Gallery/release/Cis.Gallery.dll");
            return 2;
        }
        name ??= NameFor(command);
        string folder;
        try
        {
            folder = MakeFolder(name);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            error.WriteLine($"cis-automate: {e.Message}");
            return 2;
        }
        var socket = Path.Combine(folder, "s");
        var log = Path.Combine(folder, "log");
        if (!PrivateChannel.Fits(socket))
        {
            error.WriteLine($"cis-automate: the socket's path is too long for a socket ({socket}): give a shorter name with --app.");
            return 2;
        }

        if (ReadRecord(folder) is { } earlier && Running(earlier) is { } still)
        {
            still.Dispose();
            output.WriteLine($"{name} runs already (pid {earlier.Pid}): stopping it first.");
            if (await StopAsync(name).ConfigureAwait(false) != 0) return 2;
        }
        File.Delete(socket);

        int pid;
        try
        {
            pid = StartDetached(command, log, socket);
        }
        catch (Exception e) when (e is IOException or InvalidOperationException or System.ComponentModel.Win32Exception or FormatException)
        {
            error.WriteLine($"cis-automate: couldn't start {string.Join(' ', command)}: {e.Message}");
            return 2;
        }
        // An app that fails at once can be gone before it is asked when it started: it exited before it served.
        if (StartTicks(pid) is not { } started) return ExitedEarly();
        var record = new Record(pid, started);
        File.WriteAllText(Path.Combine(folder, "pid"), string.Create(CultureInfo.InvariantCulture, $"{record.Pid} {record.Started}\n"));
        File.WriteAllLines(Path.Combine(folder, "command"), command);

        var clock = Stopwatch.StartNew();
        while (true)
        {
            using (var process = Running(record))
            {
                if (process is null) return ExitedEarly();
            }
            if (await WindowsAsync(socket).ConfigureAwait(false) is { } windows)
            {
                output.WriteLine($"Launched {name} (pid {pid}) in {clock.Elapsed.TotalSeconds:0.#} s; its output goes to {log}.");
                output.WriteLine(windows.TrimEnd('\n'));
                output.WriteLine($"Drive it with: cis-automate --app {name} COMMAND …   Stop it with: cis-automate stop --app {name}");
                return 0;
            }
            if (clock.Elapsed >= timeout)
            {
                error.WriteLine(string.Create(CultureInfo.InvariantCulture,
                    $"{name} (pid {pid}) runs, but after {timeout.TotalSeconds:0.#} s it serves no window at {socket}. It's left running (cis-automate stop --app {name} ends it). The end of its log ({log}):"));
                error.WriteLine(Tail(log));
                return 1;
            }
            await Task.Delay(200).ConfigureAwait(false);
        }

        int ExitedEarly()
        {
            error.WriteLine($"{name} (pid {pid}) exited before it served automation with a window open. The end of its log ({log}):");
            error.WriteLine(Tail(log));
            return 1;
        }
    }

    /// <summary>
    /// Stops the app launched as <paramref name="name"/>: closes its windows through its automation, waits for it to
    /// exit, and kills it with what it started if it doesn't. 0 when it isn't running afterwards; 2 when nothing was
    /// launched as that name.
    /// </summary>
    public async Task<int> StopAsync(string name)
    {
        var folder = Path.Combine(root, name);
        if (ReadRecord(folder) is not { } record)
        {
            error.WriteLine($"cis-automate: nothing was launched as \"{name}\".{Known()}");
            return 2;
        }
        using var process = Running(record);
        if (process is null)
        {
            output.WriteLine($"{name} isn't running (pid {record.Pid} exited).");
            File.Delete(Path.Combine(folder, "s"));
            return 0;
        }
        var socket = Path.Combine(folder, "s");
        var closed = await CloseWindowsAsync(socket).ConfigureAwait(false);

        // Wait for it to end. An app quitting with its last window runs its exit hooks (saving what it has, which can
        // take a while) before it stops serving, the last thing it does: so it is given until then, up to ten seconds,
        // and a second after; a process still there a second after its app stopped serving (a dotnet watch waiting
        // for a change) is killed with what it started, as is one that goes on serving without windows.
        var clock = Stopwatch.StartNew();
        TimeSpan? unserved = null;
        while (!process.HasExited && clock.Elapsed < TimeSpan.FromSeconds(10))
        {
            if (unserved is null && !File.Exists(socket)) unserved = clock.Elapsed;
            if (unserved is { } since && clock.Elapsed - since > TimeSpan.FromSeconds(1)) break;
            await Task.Delay(100).ConfigureAwait(false);
        }
        if (process.HasExited)
        {
            output.WriteLine($"Stopped {name} (pid {record.Pid}): its windows closed and it exited.");
            return 0;
        }
        // Whether it still serves automation, though its windows closed: an app that ends its server with them but
        // doesn't exit, or one that goes on serving.
        var serving = File.Exists(socket);
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException)
        {
            // It exited just now.
        }
        if (!process.WaitForExit(TimeSpan.FromSeconds(5)))
        {
            error.WriteLine($"cis-automate: {name} (pid {record.Pid}) didn't exit even when killed.");
            return 1;
        }
        File.Delete(socket);
        output.WriteLine($"Stopped {name} (pid {record.Pid}): {(closed ? $"it outlived its windows{(serving ? ", still serving automation" : "")}, so it was killed" : "it didn't answer to close its windows, so it was killed")}, with what it started.");
        return 0;
    }

    /// <summary>Lists the launched apps, running or not, and the development builds serving in the user's folder.</summary>
    public int List()
    {
        var any = false;
        if (Directory.Exists(root))
        {
            foreach (var folder in Directory.GetDirectories(root).Order(StringComparer.Ordinal))
            {
                if (ReadRecord(folder) is not { } record) continue;
                any = true;
                using var process = Running(record);
                var command = File.Exists(Path.Combine(folder, "command")) ? string.Join(' ', File.ReadAllLines(Path.Combine(folder, "command"))) : "?";
                output.WriteLine($"{Path.GetFileName(folder)}: {(process is null ? $"exited (was pid {record.Pid})" : $"running, pid {record.Pid}")}: {command}");
                output.WriteLine($"    socket {Path.Combine(folder, "s")}, log {Path.Combine(folder, "log")}");
            }
        }
        try
        {
            foreach (var (name, socket) in DevelopmentSockets())
            {
                any = true;
                output.WriteLine($"{name}: a development build serving at {socket}");
            }
        }
        catch (IOException e)
        {
            error.WriteLine($"cis-automate: {e.Message}");
        }
        if (!any) output.WriteLine("Nothing launched, and no development build serving.");
        return 0;
    }

    /// <summary>
    /// The sockets development builds serve at in the user's folder (DevelopmentServer), by app name: those something
    /// accepts a connection on, not the file an app that was killed left behind.
    /// </summary>
    /// <exception cref="IOException">The user's folder isn't the user's alone (see <see cref="CheckPrivate"/>).</exception>
    public static IEnumerable<(string Name, string Socket)> DevelopmentSockets()
    {
        if (!Directory.Exists(UserFolder)) yield break;
        CheckPrivate(UserFolder);
        foreach (var socket in Directory.GetFiles(UserFolder, "*.sock").Order(StringComparer.Ordinal))
        {
            if (Serves(socket)) yield return (Path.GetFileNameWithoutExtension(socket), socket);
        }
    }

    private static bool Serves(string path) => PrivateChannel.IsServed(path);

    private string Known()
    {
        var names = Directory.Exists(root) ? Directory.GetDirectories(root).Select(Path.GetFileName).Order(StringComparer.Ordinal).ToList() : [];
        return names.Count == 0 ? " Nothing has been." : $" Launched: {string.Join(", ", names)}.";
    }

    private string MakeFolder(string name)
    {
        // Each folder on the way made the user's alone, and checked to be: one that was there already and isn't (a
        // link, or someone else's that can't be made private) is refused.
        var folders = FoldersTo(Path.Combine(root, name));
        foreach (var path in folders)
        {
            if (OperatingSystem.IsWindows())
            {
                // Made with an access list of the user's alone; one there already is checked, not changed.
                if (!PrivateFolder.TryCreate(path, out var problem)) throw new IOException($"{problem}: not launching in it.");
                continue;
            }
            Directory.CreateDirectory(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            var info = new DirectoryInfo(path);
            if (info.LinkTarget is null && (info.UnixFileMode & ~(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute)) != 0)
                info.UnixFileMode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
            CheckPrivate(path);
        }
        return folders[^1];
    }

    /// <summary>
    /// The variable that keeps the app from writing to the user's shell (on Windows, its URL schemes' and document
    /// types' keys, its jump list): an agent's run leaves the user's system as it found it, as it leaves their data.
    /// </summary>
    private const string NoShellRegistration = "CIS_NO_SHELL_REGISTRATION";

    /// <summary>
    /// Starts <paramref name="command"/> apart from this process (it runs on when this one exits), its output and
    /// errors written to <paramref name="log"/>, its input empty, and <c>CIS_AUTOMATION</c> set to <paramref name="socket"/>.
    /// </summary>
    /// <remarks>
    /// A process started here with <see cref="Process"/> writes into pipes this process reads, which close when it exits
    /// (and keep whoever runs this one waiting for them); only a shell redirects a child's output into a file. On Unix
    /// it starts the command in the background under <c>nohup</c>, which ignores the hangup of a closing terminal and
    /// then becomes the command, so the process id the shell prints is the app's. On Windows it is made directly,
    /// detached (<see cref="DetachedProcess"/>).
    /// </remarks>
    private static int StartDetached(IReadOnlyList<string> command, string log, string socket)
    {
        if (OperatingSystem.IsWindows())
        {
            return DetachedProcess.Start(command, log, Environment.CurrentDirectory,
                new Dictionary<string, string> { ["CIS_AUTOMATION"] = socket, [NoShellRegistration] = "1" });
        }

        var start = new ProcessStartInfo("/bin/sh")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            WorkingDirectory = Environment.CurrentDirectory,
        };
        start.ArgumentList.Add("-c");
        start.ArgumentList.Add("log=$1; shift; nohup \"$@\" > \"$log\" 2>&1 < /dev/null & echo $!");
        start.ArgumentList.Add("cis-automate-launch");
        start.ArgumentList.Add(log);
        foreach (var word in command) start.ArgumentList.Add(word);
        start.Environment["CIS_AUTOMATION"] = socket;
        start.Environment[NoShellRegistration] = "1";
        using var shell = Process.Start(start) ?? throw new InvalidOperationException("the shell didn't start.");
        var printed = shell.StandardOutput.ReadToEnd();
        shell.WaitForExit();
        return int.Parse(printed.Trim(), CultureInfo.InvariantCulture);
    }

    /// <summary>The text of the <c>windows</c> command when the app at <paramref name="socket"/> answers with a window open; else null.</summary>
    private static async Task<string?> WindowsAsync(string socket)
    {
        if (!File.Exists(socket)) return null;
        try
        {
            using var client = await AutomationClient.ConnectAsync(socket, TimeSpan.FromSeconds(1)).ConfigureAwait(false);
            if (client is null) return null;
            var reply = await client.SendAsync("""{"command": "windows", "settle": 0}""").ConfigureAwait(false);
            return reply.Ok && reply.Text is { } text && !text.StartsWith("No windows", StringComparison.Ordinal) ? text : null;
        }
        catch (Exception e) when (e is IOException or System.Net.Sockets.SocketException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Closes the windows of the app at <paramref name="socket"/>, one by one; whether it answered.</summary>
    private static async Task<bool> CloseWindowsAsync(string socket)
    {
        if (!File.Exists(socket)) return false;
        try
        {
            using var client = await AutomationClient.ConnectAsync(socket, TimeSpan.FromSeconds(1)).ConfigureAwait(false);
            if (client is null) return false;
            for (var i = 0; i < 20; i++)
            {
                var windows = await client.SendAsync("""{"command": "windows", "settle": 0}""").ConfigureAwait(false);
                if (!windows.Ok || windows.Text is not { } text || text.StartsWith("No windows", StringComparison.Ordinal)) return true;
                await client.SendAsync("""{"command": "close", "settle": 0}""").ConfigureAwait(false);
                await Task.Delay(100).ConfigureAwait(false);
            }
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            // It runs as an administrator, which this process doesn't.
            return false;
        }
        catch (Exception e) when (e is IOException or System.Net.Sockets.SocketException or ObjectDisposedException)
        {
            // The connection ended with the app: what closing its last window does.
            return true;
        }
    }

    private static string Tail(string log)
    {
        if (!File.Exists(log)) return "    (no log)";
        // The app may still be writing it: read alongside (Windows refuses a reader that doesn't share writing).
        var lines = new List<string>();
        using (var reader = new StreamReader(new FileStream(log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)))
        {
            while (reader.ReadLine() is { } line) lines.Add(line);
        }
        if (lines.Count == 0) return "    (the log is empty)";
        return string.Join('\n', lines.Skip(Math.Max(0, lines.Count - LogLines)).Select(l => "    " + l));
    }

    private readonly record struct Record(int Pid, long Started);

    private static Record? ReadRecord(string folder)
    {
        var path = Path.Combine(folder, "pid");
        if (!File.Exists(path)) return null;
        var words = File.ReadAllText(path).Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return words.Length == 2 && int.TryParse(words[0], CultureInfo.InvariantCulture, out var pid) && long.TryParse(words[1], CultureInfo.InvariantCulture, out var started)
            ? new Record(pid, started)
            : null;
    }

    /// <summary>
    /// When the process <paramref name="pid"/> started, or null once it has ended: between finding it and asking it, it
    /// can end, which macOS answers as information it can't retrieve (a <see cref="System.ComponentModel.Win32Exception"/>).
    /// </summary>
    private static long? StartTicks(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return process.StartTime.ToUniversalTime().Ticks;
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// The process <paramref name="record"/> names while it runs: the same id and started when it was, so that an id the
    /// system gave to another process after the app's ended is never taken for the app (and never killed).
    /// </summary>
    private static Process? Running(Record record)
    {
        Process? process = null;
        try
        {
            process = Process.GetProcessById(record.Pid);
            if (!process.HasExited && Math.Abs(process.StartTime.ToUniversalTime().Ticks - record.Started) < TimeSpan.TicksPerSecond)
            {
                var running = process;
                process = null;
                return running;
            }
            return null;
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return null;
        }
        finally
        {
            process?.Dispose();
        }
    }
}

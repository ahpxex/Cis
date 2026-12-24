using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using Cis.Interop.Windows;
using Microsoft.Win32.SafeHandles;
using static Cis.Interop.Windows.Kernel32;

namespace Cis.Platform.Windows;

/// <summary>
/// Runs a command once this process has ended (<see cref="IUpdateInstaller.RelaunchAfterExit"/>): a helper,
/// <c>cmd.exe</c> running a fixed command line, waits on a pipe whose writing end only this process holds; the system
/// closes it when the process ends, however it ends, and the helper then goes on. Writing a line to the pipe instead
/// cancels it.
/// </summary>
/// <remarks>
/// <para>
/// Waiting on a pipe rather than on the process's id: an id is reused. The helper's <c>set /p</c> reads a line from its
/// input, the pipe, and comes back at its end with nothing read; given a line, it ends. The writing end isn't
/// inheritable, so nothing this process starts holds it open, and it is kept referenced here (in
/// <see cref="s_pending"/>) so the collector never closes it early.
/// </para>
/// <para>
/// The helper runs nothing it is given as text to interpret: its command line is a constant, and the paths it acts on
/// come in environment variables, which <c>cmd</c> puts in the command line as it reads it, once, inside quotation marks
/// (a path can't hold one), with delayed expansion off: a path's <c>&amp;</c>, <c>%</c>, <c>!</c> or <c>^</c> is a
/// character of the path, never cmd's. It is started with only the pipe as its input (no other handle of this process),
/// with no console window, out of this process's job when the job allows it (a job that ends its processes with the app
/// would end the helper too), and with the user's own environment as Windows makes it for a new logon, not the app's.
/// The variables it is given are cleared before it starts anything, so what it starts doesn't see them.
/// </para>
/// </remarks>
internal sealed unsafe class WinAfterExit : IRelaunch
{
    /// <summary>
    /// What the helper runs to start the app: <c>start</c> opens the program the way the shell opens one
    /// (<c>ShellExecuteEx</c>), in its folder, without waiting for it.
    /// </summary>
    internal const string RelaunchCommand =
        "set /p \"line=\" & if defined line (exit /b 0) else (set \"CIS_RUN_FOLDER=\" & set \"CIS_RUN_PROGRAM=\" & start \"\" /b /d \"%CIS_RUN_FOLDER%\" \"%CIS_RUN_PROGRAM%\")";

    /// <summary>
    /// The same with arguments, which <see cref="ShellArguments"/> wrote so that <c>cmd</c> reads none of their characters
    /// as its own. Apart, as <c>cmd</c> leaves the name of a variable that is empty as it stands.
    /// </summary>
    internal const string RelaunchWithArgumentsCommand =
        "set /p \"line=\" & if defined line (exit /b 0) else (set \"CIS_RUN_FOLDER=\" & set \"CIS_RUN_PROGRAM=\" & set \"CIS_RUN_ARGUMENTS=\" & start \"\" /b /d \"%CIS_RUN_FOLDER%\" \"%CIS_RUN_PROGRAM%\" %CIS_RUN_ARGUMENTS%)";

    /// <summary>
    /// What the helper runs to remove a folder (an app's, as it is uninstalled): <c>rd</c> removes links in it, never
    /// following them. The pipe closes as the process's handles do, which may be a moment before the system lets go of
    /// its program's file, so a folder still there is tried again after a second, then two, four and eight
    /// (<c>ping</c> of this machine waits: <c>timeout</c> wants a console). Written out, not as a <c>for</c> loop: a
    /// loop's <c>%</c> variable before the path's would make <c>cmd</c> read the two as one name.
    /// </summary>
    internal const string RemoveFolderCommand =
        "set /p \"line=\" & if defined line (exit /b 0) else (set \"CIS_RUN_FOLDER=\""
        + " & rd /s /q \"%CIS_RUN_FOLDER%\" 2>nul"
        + " & if exist \"%CIS_RUN_FOLDER%\" (ping -n 2 127.0.0.1 >nul & rd /s /q \"%CIS_RUN_FOLDER%\" 2>nul)"
        + " & if exist \"%CIS_RUN_FOLDER%\" (ping -n 3 127.0.0.1 >nul & rd /s /q \"%CIS_RUN_FOLDER%\" 2>nul)"
        + " & if exist \"%CIS_RUN_FOLDER%\" (ping -n 5 127.0.0.1 >nul & rd /s /q \"%CIS_RUN_FOLDER%\" 2>nul)"
        + " & if exist \"%CIS_RUN_FOLDER%\" (ping -n 9 127.0.0.1 >nul & rd /s /q \"%CIS_RUN_FOLDER%\" 2>nul))";

    // Relaunches not cancelled, so their pipes stay open until the process ends.
    private static readonly HashSet<WinAfterExit> s_pending = [];

    private readonly AnonymousPipeServerStream _pipe;
    private readonly SafeProcessHandle _process;
    private bool _done;

    private WinAfterExit(AnonymousPipeServerStream pipe, SafeProcessHandle process, uint processId)
    {
        _pipe = pipe;
        _process = process;
        ProcessId = processId;
    }

    /// <summary>The helper's process id.</summary>
    internal uint ProcessId { get; }

    /// <summary>Starts the helper, which runs <paramref name="program"/> (a full path) in <paramref name="folder"/> once this process has ended.</summary>
    /// <exception cref="InvalidOperationException">The helper couldn't be started.</exception>
    public static WinAfterExit Relaunch(string program, string folder) => Relaunch(program, folder, []);

    /// <summary>As the other overload, giving the program <paramref name="arguments"/>.</summary>
    /// <exception cref="ArgumentException">An argument holds a line break, which ends <c>cmd.exe</c>'s command, or together they are longer than it takes.</exception>
    public static WinAfterExit Relaunch(string program, string folder, IReadOnlyList<string> arguments)
    {
        ArgumentException.ThrowIfNullOrEmpty(program);
        ArgumentException.ThrowIfNullOrEmpty(folder);
        if (!Path.IsPathFullyQualified(program) || !Path.IsPathFullyQualified(folder)) throw new ArgumentException("The program and its folder are named by their full paths.");
        CheckPath(program);
        CheckPath(folder);
        return arguments.Count == 0
            ? Start(RelaunchCommand, [("CIS_RUN_PROGRAM", program), ("CIS_RUN_FOLDER", folder)])
            : Start(RelaunchWithArgumentsCommand, [("CIS_RUN_PROGRAM", program), ("CIS_RUN_FOLDER", folder), ("CIS_RUN_ARGUMENTS", ShellArguments(arguments))]);
    }

    /// <summary>Starts the helper, which removes <paramref name="folder"/> (a full path) and all it holds once this process has ended.</summary>
    /// <exception cref="InvalidOperationException">The helper couldn't be started.</exception>
    public static WinAfterExit RemoveFolder(string folder)
    {
        ArgumentException.ThrowIfNullOrEmpty(folder);
        if (!Path.IsPathFullyQualified(folder)) throw new ArgumentException("The folder is named by its full path.", nameof(folder));
        CheckPath(folder);
        return Start(RemoveFolderCommand, [("CIS_RUN_FOLDER", Path.TrimEndingDirectorySeparator(folder))]);
    }

    private static void CheckPath(string path)
    {
        // A path holds neither; were it to, the command line would read differently.
        if (path.AsSpan().IndexOfAny("\"\r\n\0") >= 0) throw new ArgumentException($"'{path}' isn't a path.");
    }

    /// <summary>
    /// <paramref name="arguments"/> as the end of a <c>cmd.exe</c> command that gives them to a program unchanged: each
    /// quoted as Windows' own command lines are read (<c>CommandLineToArgvW</c>), then every character that means
    /// something to <c>cmd.exe</c>, the quotes too, escaped with a caret, so it reads none of them as its own.
    /// </summary>
    internal static string ShellArguments(IReadOnlyList<string> arguments)
    {
        var line = new StringBuilder();
        foreach (var argument in arguments)
        {
            if (argument.AsSpan().IndexOfAny('\r', '\n', '\0') >= 0) throw new ArgumentException("An argument can't hold a line break here.", nameof(arguments));
            if (line.Length > 0) line.Append(' ');
            line.Append('"');
            var backslashes = 0;
            foreach (var c in argument)
            {
                if (c == '\\')
                {
                    backslashes++;
                    continue;
                }
                // Backslashes before a quote are doubled, and the quote gets one more.
                line.Append('\\', c == '"' ? 2 * backslashes + 1 : backslashes).Append(c);
                backslashes = 0;
            }
            line.Append('\\', 2 * backslashes).Append('"');
        }
        var escaped = new StringBuilder();
        foreach (var c in line.ToString())
        {
            if ("()<>&|^\"!%".Contains(c)) escaped.Append('^');
            escaped.Append(c);
        }
        // cmd.exe reads 8191 characters, of which the paths and the command take their part.
        if (escaped.Length > 7000) throw new ArgumentException("The arguments are longer than Windows' shell passes on.", nameof(arguments));
        return escaped.ToString();
    }

    private static WinAfterExit Start(string command, (string Name, string Value)[] variables)
    {
        // The reading end, inheritable, goes to the helper; the writing end stays here.
        var pipe = new AnonymousPipeServerStream(PipeDirection.Out, HandleInheritability.Inheritable);
        try
        {
            var input = pipe.ClientSafePipeHandle.DangerousGetHandle();
            var shell = Path.Combine(Environment.SystemDirectory, "cmd.exe");
            var commandLine = $"\"{shell}\" /d /q /v:off /s /c \"{command}\"";
            var environment = UserEnvironment(variables);
            var (process, id) = Spawn(shell, commandLine, environment, input);
            pipe.DisposeLocalCopyOfClientHandle();
            var helper = new WinAfterExit(pipe, new SafeProcessHandle(process, ownsHandle: true), id);
            lock (s_pending) s_pending.Add(helper);
            return helper;
        }
        catch
        {
            pipe.Dispose();
            throw;
        }
    }

    /// <summary>The user's environment as for a new logon, with <paramref name="variables"/> added, as a block for <c>CreateProcessW</c>.</summary>
    private static string UserEnvironment((string Name, string Value)[] variables)
    {
        var values = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        nint token;
        if (UserEnv.OpenProcessToken(GetCurrentProcess(), UserEnv.TOKEN_QUERY | UserEnv.TOKEN_DUPLICATE, &token) == 0)
        {
            throw new InvalidOperationException($"The user's environment can't be read: error {Marshal.GetLastPInvokeError()}.");
        }
        try
        {
            char* block;
            if (UserEnv.CreateEnvironmentBlock(&block, token, 0) == 0)
            {
                throw new InvalidOperationException($"The user's environment can't be read: error {Marshal.GetLastPInvokeError()}.");
            }
            try
            {
                for (var entry = block; *entry != '\0';)
                {
                    var text = new string(entry);
                    entry += text.Length + 1;
                    // "=C:=C:\..." and the like name nothing an app reads; a name is never empty.
                    var equals = text.IndexOf('=', 1);
                    if (equals > 0) values[text[..equals]] = text[(equals + 1)..];
                }
            }
            finally
            {
                _ = UserEnv.DestroyEnvironmentBlock(block);
            }
        }
        finally
        {
            _ = CloseHandle(token);
        }
        foreach (var (name, value) in variables) values[name] = value;
        var builder = new StringBuilder();
        foreach (var (name, value) in values) builder.Append(name).Append('=').Append(value).Append('\0');
        return builder.Append('\0').ToString();
    }

    /// <summary>Starts <paramref name="program"/> with only <paramref name="input"/> inherited, as its standard input.</summary>
    private static (nint Process, uint Id) Spawn(string program, string commandLine, string environment, nint input)
    {
        nuint size = 0;
        _ = InitializeProcThreadAttributeList(null, 1, 0, &size);
        var list = NativeMemory.Alloc(size);
        try
        {
            if (InitializeProcThreadAttributeList(list, 1, 0, &size) == 0) throw Failure("InitializeProcThreadAttributeList");
            try
            {
                var handles = input;
                if (UpdateProcThreadAttribute(list, 0, PROC_THREAD_ATTRIBUTE_HANDLE_LIST, &handles, (nuint)sizeof(nint), null, null) == 0)
                {
                    throw Failure("UpdateProcThreadAttribute");
                }
                var startup = new STARTUPINFOEXW
                {
                    StartupInfo = new STARTUPINFOW { cb = (uint)sizeof(STARTUPINFOEXW), dwFlags = STARTF_USESTDHANDLES, hStdInput = input },
                    lpAttributeList = list,
                };
                // CreateProcessW may write into the command line.
                var line = (commandLine + "\0").ToCharArray();
                var flags = EXTENDED_STARTUPINFO_PRESENT | CREATE_UNICODE_ENVIRONMENT | CREATE_NO_WINDOW | CREATE_NEW_PROCESS_GROUP;
                PROCESS_INFORMATION information;
                fixed (char* application = program)
                fixed (char* text = line)
                fixed (char* block = environment)
                fixed (char* folder = Environment.SystemDirectory)
                {
                    // Out of the app's job where it may leave it; a job that doesn't allow that keeps it.
                    if (CreateProcessW(application, text, null, null, 1, flags | CREATE_BREAKAWAY_FROM_JOB, block, folder, &startup, &information) == 0
                        && CreateProcessW(application, text, null, null, 1, flags, block, folder, &startup, &information) == 0)
                    {
                        throw Failure("CreateProcessW");
                    }
                }
                _ = CloseHandle(information.hThread);
                return (information.hProcess, information.dwProcessId);
            }
            finally
            {
                DeleteProcThreadAttributeList(list);
            }
        }
        finally
        {
            NativeMemory.Free(list);
        }
    }

    private static InvalidOperationException Failure(string function) =>
        new($"The helper that acts after the app ends couldn't be started: {function} failed with error {Marshal.GetLastPInvokeError()}.");

    public void Cancel()
    {
        lock (s_pending)
        {
            if (_done) return;
            _done = true;
            s_pending.Remove(this);
        }
        try
        {
            var line = "cancel\r\n"u8;
            _pipe.Write(line);
            _pipe.Flush();
        }
        catch (IOException)
        {
            // The helper ended already.
        }
        _pipe.Dispose();
        // Ended, it can no longer act.
        _ = Wait();
    }

    /// <summary>Closes the pipe as this process's end would, for the tests (a test process can't end).</summary>
    internal void CloseAsIfExited()
    {
        lock (s_pending)
        {
            if (_done) return;
            _done = true;
            s_pending.Remove(this);
        }
        _pipe.Dispose();
    }

    /// <summary>Waits (up to 10 seconds) for the helper to end, and gives its exit code, or -1 if it didn't end.</summary>
    internal int Wait(int milliseconds = 10_000)
    {
        var process = _process.DangerousGetHandle();
        if (WaitForSingleObject(process, (uint)milliseconds) != WAIT_OBJECT_0) return -1;
        uint code;
        return GetExitCodeProcess(process, &code) != 0 ? (int)code : -1;
    }
}

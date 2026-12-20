using System.Collections;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using Cis.Interop.Linux;

namespace Cis.Platform.Linux;

/// <summary>
/// Runs a program once this process has ended (<see cref="IUpdateInstaller.RelaunchAfterExit"/>): a helper,
/// <c>/bin/sh</c> running a fixed script, waits on a pipe whose writing end only this process holds; the kernel closes
/// it when the process ends, however it ends, and the helper then runs the program. Writing a line to the pipe instead
/// cancels it. The same as macOS' <c>MacRelaunch</c>, but for how the program is started (Linux has no
/// <c>open</c>: the helper runs the program itself, as the app's desktop entry would).
/// </summary>
/// <remarks>
/// <para>
/// Waiting on a pipe rather than polling the process's id: an id is reused, and a process that has ended but not been
/// reaped still answers to it. The writing end is closed on exec (the pipe .NET makes is), so nothing this process
/// starts later holds it open, and kept referenced here (in <see cref="s_pending"/>) so the collector never closes it
/// early.
/// </para>
/// <para>
/// The helper runs nothing it is given as text to interpret: the script is a constant, and the program and its
/// arguments are its positional parameters, run with <c>exec "$@"</c>. It is spawned with <c>posix_spawn</c> in a
/// session of its own (no terminal to hang up on it), every signal at its default action and none blocked (as a
/// launcher starts a program, not as this process left them), with nothing open but the pipe as its input (the program
/// it runs reads <c>/dev/null</c> instead) and <c>/dev/null</c> as its outputs: every other descriptor is closed where
/// the C library can say so (glibc 2.34), and before that those of .NET and the platform are closed on exec anyway. It
/// starts the program in the user's home folder, as a launcher does.
/// </para>
/// <para>
/// The program gets this process's environment, as a restart by the user in the same session would: Linux has no
/// environment of the user's own to start from, as Windows makes one for a new logon (a desktop's launcher passes on its
/// session's, and that is where this one came from). The launch's own tokens are left out
/// (<c>XDG_ACTIVATION_TOKEN</c>, <c>DESKTOP_STARTUP_ID</c>): spent on the first run's window, they would be refused, or
/// show the wrong launch. So the new window comes up as the compositor places a window opened without a token: on
/// most, without taking the keyboard from the app in front, which is what the user left when quitting.
/// </para>
/// </remarks>
internal sealed unsafe class LinuxRelaunch : IUpdateRelaunch
{
    /// <summary>
    /// What the helper runs: reads a line; at the end of the input with none (the app ended), goes to the home folder
    /// and runs the program, its input <c>/dev/null</c> rather than the pipe; given a line (cancelled), ends.
    /// </summary>
    internal const string Script = "IFS= read -r line\n[ -z \"$line\" ] || exit 0\ncd \"$HOME\" 2>/dev/null || cd /\nexec \"$@\" </dev/null\n";

    private const string Shell = "/bin/sh";

    /// <summary>The environment variables that belong to the launch that started this process, not to the program started again.</summary>
    private static readonly string[] s_launchOnly = ["XDG_ACTIVATION_TOKEN", "DESKTOP_STARTUP_ID"];

    // Relaunches not cancelled, so their pipes stay open until the process ends.
    private static readonly HashSet<LinuxRelaunch> s_pending = [];

    private readonly AnonymousPipeServerStream _pipe;
    private bool _done;

    private LinuxRelaunch(AnonymousPipeServerStream pipe, int processId)
    {
        _pipe = pipe;
        ProcessId = processId;
    }

    /// <summary>The helper's process id.</summary>
    internal int ProcessId { get; }

    /// <summary>Starts the helper, which runs <paramref name="program"/> (an absolute path) with <paramref name="arguments"/> once this process has ended.</summary>
    /// <exception cref="InvalidOperationException">The helper couldn't be started.</exception>
    public static LinuxRelaunch Start(string program, IReadOnlyList<string> arguments)
    {
        ArgumentNullException.ThrowIfNull(program);
        ArgumentNullException.ThrowIfNull(arguments);
        if (!Path.IsPathFullyQualified(program)) throw new ArgumentException("The program to run is named by its full path.", nameof(program));
        // Its reading end goes to the helper; its writing end, not inheritable, stays here.
        var pipe = new AnonymousPipeServerStream(PipeDirection.Out, HandleInheritability.None);
        try
        {
            var readEnd = checked((int)pipe.ClientSafePipeHandle.DangerousGetHandle());
            string[] argv = [Shell, "-c", Script, "cis-relaunch", program, .. arguments];
            var processId = Spawn(argv, ProgramEnvironment(), readEnd);
            pipe.DisposeLocalCopyOfClientHandle();
            var relaunch = new LinuxRelaunch(pipe, processId);
            lock (s_pending) s_pending.Add(relaunch);
            return relaunch;
        }
        catch
        {
            pipe.Dispose();
            throw;
        }
    }

    /// <summary>This process's environment, as <c>NAME=value</c>, without the launch's own variables (see the remarks).</summary>
    internal static List<string> ProgramEnvironment() => ProgramEnvironment(System.Environment.GetEnvironmentVariables());

    /// <summary><paramref name="variables"/> (names and values) as <c>NAME=value</c>, without the launch's own variables (see the remarks).</summary>
    internal static List<string> ProgramEnvironment(IDictionary variables)
    {
        var environment = new List<string>();
        foreach (DictionaryEntry variable in variables)
        {
            var name = (string)variable.Key;
            // A name or value holding '=' first or a zero byte can't be passed on as one variable.
            if (name.Length == 0 || name.Contains('=', StringComparison.Ordinal) || name.Contains('\0', StringComparison.Ordinal)) continue;
            if (variable.Value is not string value || value.Contains('\0', StringComparison.Ordinal)) continue;
            if (s_launchOnly.Contains(name, StringComparer.Ordinal)) continue;
            environment.Add($"{name}={value}");
        }
        return environment;
    }

    private static int Spawn(string[] argv, List<string> environment, int input)
    {
        var strings = new List<nint>();
        Libc.SpawnFileActions actions;
        Libc.SpawnAttributes attributes;
        var actionsMade = false;
        var attributesMade = false;
        try
        {
            var args = stackalloc byte*[argv.Length + 1];
            for (var i = 0; i < argv.Length; i++) args[i] = Utf8(argv[i], strings);
            args[argv.Length] = null;
            var envp = (byte**)NativeMemory.Alloc((nuint)(environment.Count + 1), (nuint)sizeof(byte*));
            strings.Add((nint)envp);
            for (var i = 0; i < environment.Count; i++) envp[i] = Utf8(environment[i], strings);
            envp[environment.Count] = null;
            var devNull = Utf8("/dev/null", strings);

            Check(Libc.posix_spawn_file_actions_init(&actions), "posix_spawn_file_actions_init");
            actionsMade = true;
            Check(Libc.posix_spawn_file_actions_adddup2(&actions, input, 0), "posix_spawn_file_actions_adddup2");
            Check(Libc.posix_spawn_file_actions_addopen(&actions, 1, devNull, Libc.O_WRONLY, 0), "posix_spawn_file_actions_addopen");
            Check(Libc.posix_spawn_file_actions_addopen(&actions, 2, devNull, Libc.O_WRONLY, 0), "posix_spawn_file_actions_addopen");
            try
            {
                Check(Libc.posix_spawn_file_actions_addclosefrom_np(&actions, 3), "posix_spawn_file_actions_addclosefrom_np");
            }
            catch (EntryPointNotFoundException)
            {
                // Older than glibc 2.34: what this process opens is closed on exec, the pipe's reading end included.
            }

            Check(Libc.posix_spawnattr_init(&attributes), "posix_spawnattr_init");
            attributesMade = true;
            Libc.SignalSet all, none;
            _ = Libc.sigfillset(&all);
            _ = Libc.sigemptyset(&none);
            Check(Libc.posix_spawnattr_setsigdefault(&attributes, &all), "posix_spawnattr_setsigdefault");
            Check(Libc.posix_spawnattr_setsigmask(&attributes, &none), "posix_spawnattr_setsigmask");
            Check(Libc.posix_spawnattr_setflags(&attributes, Libc.POSIX_SPAWN_SETSID | Libc.POSIX_SPAWN_SETSIGDEF | Libc.POSIX_SPAWN_SETSIGMASK), "posix_spawnattr_setflags");
            int processId;
            Check(Libc.posix_spawn(&processId, args[0], &actions, &attributes, args, envp), "posix_spawn");
            return processId;
        }
        finally
        {
            if (actionsMade) _ = Libc.posix_spawn_file_actions_destroy(&actions);
            if (attributesMade) _ = Libc.posix_spawnattr_destroy(&attributes);
            foreach (var pointer in strings) NativeMemory.Free((void*)pointer);
        }
    }

    private static byte* Utf8(string text, List<nint> strings)
    {
        var bytes = Encoding.UTF8.GetByteCount(text);
        var pointer = (byte*)NativeMemory.Alloc((nuint)bytes + 1);
        strings.Add((nint)pointer);
        var span = new Span<byte>(pointer, bytes + 1);
        Encoding.UTF8.GetBytes(text, span);
        span[bytes] = 0;
        return pointer;
    }

    private static void Check(int result, string function)
    {
        // These return the error rather than set errno.
        if (result != 0) throw new InvalidOperationException($"The relaunch helper couldn't be started ({function}: {Marshal.GetPInvokeErrorMessage(result)}).");
    }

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
            _pipe.Write("cancel\n"u8);
            _pipe.Flush();
        }
        catch (IOException)
        {
            // The helper is gone already.
        }
        _pipe.Dispose();
        _ = Wait();
    }

    /// <summary>
    /// Closes the writing end as the process's end would, so the helper runs the program now: for tests, which can't end
    /// their own process.
    /// </summary>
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

    /// <summary>Waits for the helper (or the program it became) to end and reaps it; its wait status.</summary>
    internal int Wait()
    {
        int status;
        while (Libc.waitpid(ProcessId, &status, 0) < 0)
        {
            if (Marshal.GetLastPInvokeError() != Libc.EINTR) return -1;
        }
        return status;
    }
}

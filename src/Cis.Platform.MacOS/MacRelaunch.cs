using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;

namespace Cis.Platform.MacOS;

/// <summary>
/// Opens a program once this process has ended (<see cref="IUpdateInstaller.RelaunchAfterExit"/>): a helper,
/// <c>/bin/sh</c> running a fixed script, waits on a pipe whose writing end only this process holds; the system closes
/// it when the process ends, however it ends, and the helper then runs the program. Writing a line to the pipe instead
/// cancels it.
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
/// session of its own (no terminal to hang up on it), with nothing open but the pipe as its input and
/// <c>/dev/null</c> as its outputs, and an environment of its own (a fixed <c>PATH</c>, and the user's <c>HOME</c>,
/// <c>USER</c>, <c>LOGNAME</c>, <c>TMPDIR</c> and <c>LANG</c>): nothing of the app's environment (a
/// <c>DYLD_*</c> variable, say) reaches it.
/// </para>
/// </remarks>
internal sealed unsafe class MacRelaunch : IUpdateRelaunch
{
    /// <summary>
    /// What the helper runs: reads a line; at the end of the input with none (the app ended), runs the program; given a
    /// line (cancelled), ends.
    /// </summary>
    internal const string Script = "IFS= read -r line\n[ -z \"$line\" ] || exit 0\nexec \"$@\"\n";

    private const string Shell = "/bin/sh";

    private static readonly string[] s_inherited = ["HOME", "USER", "LOGNAME", "TMPDIR", "LANG"];

    // Relaunches not cancelled, so their pipes stay open until the process ends.
    private static readonly HashSet<MacRelaunch> s_pending = [];

    private readonly AnonymousPipeServerStream _pipe;
    private bool _done;

    private MacRelaunch(AnonymousPipeServerStream pipe, int processId)
    {
        _pipe = pipe;
        ProcessId = processId;
    }

    /// <summary>The helper's process id.</summary>
    internal int ProcessId { get; }

    /// <summary>Starts the helper, which runs <paramref name="program"/> (an absolute path) with <paramref name="arguments"/> once this process has ended.</summary>
    /// <exception cref="InvalidOperationException">The helper couldn't be started.</exception>
    public static MacRelaunch Start(string program, IReadOnlyList<string> arguments)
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
            var environment = new List<string> { "PATH=/usr/bin:/bin:/usr/sbin:/sbin" };
            foreach (var name in s_inherited)
            {
                if (Environment.GetEnvironmentVariable(name) is { Length: > 0 } value) environment.Add($"{name}={value}");
            }
            var processId = Spawn(argv, environment, readEnd);
            pipe.DisposeLocalCopyOfClientHandle();
            var relaunch = new MacRelaunch(pipe, processId);
            lock (s_pending) s_pending.Add(relaunch);
            return relaunch;
        }
        catch
        {
            pipe.Dispose();
            throw;
        }
    }

    private static int Spawn(string[] argv, List<string> environment, int input)
    {
        var strings = new List<nint>();
        nint actions = 0;
        nint attributes = 0;
        var actionsMade = false;
        var attributesMade = false;
        try
        {
            var args = stackalloc byte*[argv.Length + 1];
            for (var i = 0; i < argv.Length; i++) args[i] = Utf8(argv[i], strings);
            args[argv.Length] = null;
            var envp = stackalloc byte*[environment.Count + 1];
            for (var i = 0; i < environment.Count; i++) envp[i] = Utf8(environment[i], strings);
            envp[environment.Count] = null;
            var devNull = Utf8("/dev/null", strings);

            Check(UpdatePosix.posix_spawn_file_actions_init(&actions), "posix_spawn_file_actions_init");
            actionsMade = true;
            Check(UpdatePosix.posix_spawn_file_actions_adddup2(&actions, input, 0), "posix_spawn_file_actions_adddup2");
            Check(UpdatePosix.posix_spawn_file_actions_addopen(&actions, 1, devNull, UpdatePosix.OpenWriteOnly, 0), "posix_spawn_file_actions_addopen");
            Check(UpdatePosix.posix_spawn_file_actions_addopen(&actions, 2, devNull, UpdatePosix.OpenWriteOnly, 0), "posix_spawn_file_actions_addopen");
            Check(UpdatePosix.posix_spawnattr_init(&attributes), "posix_spawnattr_init");
            attributesMade = true;
            Check(UpdatePosix.posix_spawnattr_setflags(&attributes, UpdatePosix.SpawnSetSid | UpdatePosix.SpawnCloseByDefault), "posix_spawnattr_setflags");
            int processId;
            Check(UpdatePosix.posix_spawn(&processId, args[0], &actions, &attributes, args, envp), "posix_spawn");
            return processId;
        }
        finally
        {
            if (actionsMade) _ = UpdatePosix.posix_spawn_file_actions_destroy(&actions);
            if (attributesMade) _ = UpdatePosix.posix_spawnattr_destroy(&attributes);
            foreach (var pointer in strings) Marshal.FreeHGlobal(pointer);
        }
    }

    private static byte* Utf8(string text, List<nint> strings)
    {
        var bytes = Encoding.UTF8.GetByteCount(text);
        var pointer = Marshal.AllocHGlobal(bytes + 1);
        strings.Add(pointer);
        var span = new Span<byte>((void*)pointer, bytes + 1);
        Encoding.UTF8.GetBytes(text, span);
        span[bytes] = 0;
        return (byte*)pointer;
    }

    private static void Check(int result, string function)
    {
        // These return the error rather than set errno.
        if (result != 0) throw new InvalidOperationException($"The relaunch helper couldn't be started ({function}: {UpdatePosix.Describe(result)}).");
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
        while (UpdatePosix.waitpid(ProcessId, &status, 0) < 0)
        {
            if (Marshal.GetLastPInvokeError() != UpdatePosix.Interrupted) return -1;
        }
        return status;
    }
}

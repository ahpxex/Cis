using System.Diagnostics;

namespace Cis.Interop.Linux.Tests;

/// <summary>
/// A message bus of the tests' own: a <c>dbus-daemon</c> started with a configuration that lets every connection
/// own any name and talk to any other, ended when disposed or when the test process ends in any way.
/// </summary>
/// <remarks>
/// <para>
/// The daemon runs under a shell that holds it: the shell's standard input is a pipe from the test process, and when
/// that closes (<see cref="Stop"/>, or the process dying) the shell stops the daemon it started, by its process ID,
/// and waits for it. The bus listens on an abstract socket, and its configuration file is removed once the daemon
/// has read it, so nothing is left behind either way; a bus asked for a socket file keeps it in a temporary
/// directory removed when disposed.
/// </para>
/// <para>
/// Where there is no bus to start (not Linux, no <c>dbus-daemon</c> installed) the tests that need one skip, saying
/// why; set <c>CIS_REQUIRE_DBUS=1</c> to make them fail instead, so a machine meant to run them doesn't pass by skipping.
/// </para>
/// </remarks>
public sealed class PrivateBus : IDisposable
{
    private static readonly string[] s_daemonPaths = ["/usr/bin/dbus-daemon", "/bin/dbus-daemon", "/usr/local/bin/dbus-daemon"];

    /// <summary>Runs the daemon (<c>$0</c> with its arguments) until standard input closes, then stops it.</summary>
    private const string Keeper = """
        "$0" "$@" &
        daemon=$!
        read -r _
        kill "$daemon" 2>/dev/null
        wait "$daemon"
        """;

    private readonly Process? _keeper;
    private readonly string? _directory;
    private readonly string? _unavailable;
    private readonly string? _address;

    public PrivateBus()
        : this(pathSocket: false)
    {
    }

    /// <param name="pathSocket">Listen on a socket file rather than an abstract socket.</param>
    internal PrivateBus(bool pathSocket)
    {
        if (!OperatingSystem.IsLinux())
        {
            _unavailable = "D-Bus is tested on Linux, where its sockets and dbus-daemon are.";
            return;
        }
        var daemon = Array.Find(s_daemonPaths, File.Exists);
        if (daemon is null)
        {
            _unavailable = "dbus-daemon isn't installed (looked in " + string.Join(", ", s_daemonPaths) + ").";
            return;
        }
        _directory = Directory.CreateTempSubdirectory("cis-dbus-").FullName;
        var listen = pathSocket ? "unix:path=" + Path.Combine(_directory, "bus") : "unix:abstract=" + Path.GetFileName(_directory);
        var config = Path.Combine(_directory, "bus.conf");
        File.WriteAllText(config, $"""
            <busconfig>
              <type>session</type>
              <listen>{listen}</listen>
              <auth>EXTERNAL</auth>
              <!-- The session bus's limits (session.conf), above the daemon's defaults for a bus without them. -->
              <limit name="max_incoming_bytes">1000000000</limit>
              <limit name="max_incoming_unix_fds">250000000</limit>
              <limit name="max_outgoing_bytes">1000000000</limit>
              <limit name="max_outgoing_unix_fds">250000000</limit>
              <limit name="max_message_size">1000000000</limit>
              <limit name="max_replies_per_connection">50000</limit>
              <policy context="default">
                <allow send_destination="*" eavesdrop="true"/>
                <allow eavesdrop="true"/>
                <allow own="*"/>
              </policy>
            </busconfig>
            """);
        var start = new ProcessStartInfo("/bin/sh")
        {
            ArgumentList = { "-c", Keeper, daemon, "--config-file=" + config, "--nofork", "--nopidfile", "--nosyslog", "--print-address=1" },
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        _keeper = Process.Start(start) ?? throw new InvalidOperationException("The shell to run dbus-daemon in didn't start.");
        _keeper.ErrorDataReceived += (_, line) =>
        {
            if (line.Data is not null) lock (Log) Log.Add(line.Data);
        };
        _keeper.BeginErrorReadLine();
        var addressLine = _keeper.StandardOutput.ReadLineAsync();
        if (!addressLine.Wait(TimeSpan.FromSeconds(10)) || string.IsNullOrEmpty(addressLine.Result))
        {
            Dispose();
            throw new InvalidOperationException("dbus-daemon didn't print its address: " + string.Join(" | ", Log));
        }
        _address = addressLine.Result.Trim();
        // The daemon has read its configuration; with an abstract socket nothing else of it is in the directory.
        if (!pathSocket) RemoveDirectory();
    }

    /// <summary>The bus's address, to connect to.</summary>
    public string Address => _address ?? throw new InvalidOperationException(_unavailable ?? "The bus isn't running.");

    /// <summary>What the daemon wrote to its standard error.</summary>
    public List<string> Log { get; } = [];

    /// <summary>Skips the calling test (or fails it, under <c>CIS_REQUIRE_DBUS=1</c>) when there is no bus.</summary>
    public void Require()
    {
        if (_unavailable is null) return;
        if (Environment.GetEnvironmentVariable("CIS_REQUIRE_DBUS") == "1") Assert.Fail(_unavailable + " CIS_REQUIRE_DBUS=1 asks for the D-Bus tests to run.");
        Assert.Skip(_unavailable);
    }

    /// <summary>A new connection to the bus (said Hello), delivering on <paramref name="context"/> (default: the reader thread).</summary>
    internal Task<DBusConnection> ConnectAsync(SynchronizationContext? context = null) =>
        DBusConnection.ConnectAsync(Address, new DBusConnectionOptions { Context = context });

    /// <summary>Stops the daemon now, as a bus that goes away, and waits until it has.</summary>
    public void Stop()
    {
        if (_keeper is null || _keeper.HasExited) return;
        // Closing the shell's input has it stop the daemon and wait for it.
        _keeper.StandardInput.Close();
        if (_keeper.WaitForExit(TimeSpan.FromSeconds(10))) return;
        // Only the shell and the daemon it started: the process tree of the one this started.
        _keeper.Kill(entireProcessTree: true);
        _keeper.WaitForExit();
    }

    public void Dispose()
    {
        Stop();
        _keeper?.Dispose();
        RemoveDirectory();
    }

    private void RemoveDirectory()
    {
        if (_directory is not null && Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }
}

/// <summary>Skips a test that needs Linux's sockets on other systems.</summary>
internal static class LinuxOnly
{
    public static void Require()
    {
        if (OperatingSystem.IsLinux()) return;
        if (Environment.GetEnvironmentVariable("CIS_REQUIRE_DBUS") == "1") Assert.Fail("D-Bus sockets are tested on Linux; CIS_REQUIRE_DBUS=1 asks for them to run.");
        Assert.Skip("D-Bus is tested on Linux, where its sockets are.");
    }
}

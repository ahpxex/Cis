using System.Diagnostics;

namespace Cis.Interop.Linux.Tests;

/// <summary>
/// Other implementations of the protocol talking to these connections on the private bus: GLib's <c>gdbus</c> and
/// systemd's <c>busctl</c> (sd-bus) call and introspect an exported object, and libdbus's <c>dbus-send</c> emits a
/// signal a subscription receives. Each is skipped, saying so, where its tool isn't installed.
/// </summary>
public sealed class InteropTests(PrivateBus bus) : IClassFixture<PrivateBus>
{
    private static readonly DBusInterfaceInfo s_calculator = new("org.example.Calculator",
    [
        new DBusMethodInfo("Add", [new("a", "i"), new("b", "i")], [new("sum", "i")]),
        new DBusMethodInfo("Echo", [new("value", "v")], [new("value", "v")]),
    ],
    properties: [new DBusPropertyInfo("Name", "s")]);

    private static TestInterface Calculator()
    {
        var calculator = new TestInterface(s_calculator, call =>
        {
            var reader = call.GetReader();
            if (call.Member == "Add")
            {
                var reply = call.CreateReply("i");
                reply.WriteInt32(reader.ReadInt32() + reader.ReadInt32());
                call.Reply(reply);
                return true;
            }
            if (call.Member != "Echo") return false;
            var echo = call.CreateReply("v");
            echo.WriteVariant(reader.ReadVariant());
            call.Reply(echo);
            return true;
        });
        calculator.Properties["Name"] = DBusValue.String("calc");
        return calculator;
    }

    [Fact]
    public async Task GLib_calls_and_introspects_an_exported_object()
    {
        bus.Require();
        var gdbus = Tool("/usr/bin/gdbus", "GLib's gdbus (libglib2.0-bin)");
        using var server = await bus.ConnectAsync().Within();
        using var registration = server.RegisterObject("/org/example/Calculator", DBusObject.Of(Calculator()));
        // gdbus takes its command first, then where to connect.
        string[] Command(string command, params string[] arguments) => [command, "--address", bus.Address, .. arguments];
        string[] Call(string method, params string[] arguments) =>
            Command("call", ["--dest", server.UniqueName!, "--object-path", "/org/example/Calculator", "--method", method, .. arguments]);

        Assert.Equal("(5,)", Run(gdbus, Call("org.example.Calculator.Add", "2", "3")));
        Assert.Equal("(<{'a': <[byte 0x01, 0x02]>, 'b': <[('x', 1.5)]>}>,)", Run(gdbus, Call("org.example.Calculator.Echo", "<{'a': <[byte 1, 2]>, 'b': <@a(sd) [('x', 1.5)]>}>")));
        Assert.Equal("(<'calc'>,)", Run(gdbus, Call("org.freedesktop.DBus.Properties.Get", "org.example.Calculator", "Name")));
        Assert.Contains("org.freedesktop.DBus.Error.UnknownMethod", Fails(gdbus, Call("org.example.Calculator.Subtract")), StringComparison.Ordinal);

        // GLib parses the introspection data into its own description of the interface.
        var introspection = Run(gdbus, Command("introspect", "--dest", server.UniqueName!, "--object-path", "/org/example/Calculator"));
        Assert.Contains("interface org.example.Calculator {", introspection, StringComparison.Ordinal);
        Assert.Contains("Add(in  i a,", introspection, StringComparison.Ordinal);
        Assert.Contains("out i sum);", introspection, StringComparison.Ordinal);
        Assert.Contains("readonly s Name = 'calc';", introspection, StringComparison.Ordinal);
        var root = Run(gdbus, Command("introspect", "--dest", server.UniqueName!, "--object-path", "/", "--recurse"));
        Assert.Contains("node /org/example/Calculator {", root, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Systemd_calls_and_introspects_an_exported_object()
    {
        bus.Require();
        var busctl = Tool("/usr/bin/busctl", "systemd's busctl");
        using var server = await bus.ConnectAsync().Within();
        using var registration = server.RegisterObject("/org/example/Calculator", DBusObject.Of(Calculator()));
        string Busctl(params string[] arguments) => Run(busctl, ["--address=" + bus.Address, .. arguments]);

        Assert.Equal("i 5", Busctl("call", server.UniqueName!, "/org/example/Calculator", "org.example.Calculator", "Add", "ii", "2", "3"));
        Assert.Equal("v a{sv} 2 \"a\" ay 2 1 2 \"b\" t 18446744073709551615",
            Busctl("call", server.UniqueName!, "/org/example/Calculator", "org.example.Calculator", "Echo", "v", "a{sv}", "2", "a", "ay", "2", "1", "2", "b", "t", "18446744073709551615"));
        Assert.Equal("s \"calc\"", Busctl("get-property", server.UniqueName!, "/org/example/Calculator", "org.example.Calculator", "Name"));
        var introspection = Busctl("introspect", server.UniqueName!, "/org/example/Calculator");
        Assert.Matches(@"\.Add\s+method\s+ii\s+i\s", introspection);
        Assert.Matches(@"\.Name\s+property\s+s\s+""calc""", introspection);
        // busctl's tree walks the nodes introspection lists.
        Assert.Contains("/org/example/Calculator", Busctl("tree", server.UniqueName!), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Signals_libdbus_emits_reach_subscriptions()
    {
        // libdbus's dbus-send rather than gdbus: gdbus emit sends its signal before the bus has answered its Hello,
        // and dbus-daemon (1.14) passes such a signal to monitors only, not even to GLib's own subscribers.
        bus.Require();
        var dbusSend = Tool("/usr/bin/dbus-send", "libdbus's dbus-send (dbus-bin)");
        using var listener = await bus.ConnectAsync().Within();
        var heard = new TaskCompletionSource<DBusValue>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var subscription = await listener.AddMatchAsync(new DBusMatchRule { Interface = "org.example.Signals", Member = "Said" },
            signal => heard.TrySetResult(signal.GetReader().ReadValue("(" + signal.Signature + ")")), TestContext.Current.CancellationToken).Within();
        Run(dbusSend, ["--bus=" + bus.Address, "--type=signal", "/org/example/Emitter", "org.example.Signals.Said",
            "string:h\u00e9llo", "variant:uint32:7", "array:int32:1,-2", "dict:string:double:x,1.5"]);
        Assert.Equal(DBusValue.Struct(
            DBusValue.String("h\u00e9llo"),
            DBusValue.Variant(DBusValue.UInt32(7)),
            DBusValue.Array("i", DBusValue.Int32(1), DBusValue.Int32(-2)),
            DBusValue.Array("{sd}", DBusValue.DictEntry(DBusValue.String("x"), DBusValue.Double(1.5)))), await heard.Task.Within());
    }

    private static string Tool(string path, string name)
    {
        if (!File.Exists(path)) Assert.Skip($"{name} isn't installed at {path}.");
        return path;
    }

    /// <summary>Runs <paramref name="tool"/> and returns its output, trimmed; fails the test if it fails or doesn't finish.</summary>
    private static string Run(string tool, string[] arguments)
    {
        var (exitCode, output, error) = Execute(tool, arguments);
        Assert.True(exitCode == 0, $"{Path.GetFileName(tool)} {string.Join(' ', arguments)} failed ({exitCode}): {error}");
        return output.Trim();
    }

    /// <summary>Runs <paramref name="tool"/>, expecting it to fail, and returns what it said.</summary>
    private static string Fails(string tool, string[] arguments)
    {
        var (exitCode, _, error) = Execute(tool, arguments);
        Assert.NotEqual(0, exitCode);
        return error;
    }

    private static (int ExitCode, string Output, string Error) Execute(string tool, string[] arguments)
    {
        var start = new ProcessStartInfo(tool)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new InvalidOperationException($"{tool} didn't start.");
        var output = process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
        var error = process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
        if (!process.WaitForExit(Waits.Timeout))
        {
            // Only the process this started.
            process.Kill();
            process.WaitForExit();
            Assert.Fail($"{Path.GetFileName(tool)} {string.Join(' ', arguments)} didn't finish within {Waits.Timeout.TotalSeconds} s.");
        }
        return (process.ExitCode, output.Result, error.Result);
    }
}

using Cis.Interop.Linux;
using Cis.Interop.Linux.Tests;

namespace Cis.Platform.Linux.Tests;

/// <summary>One run of an app per id on the session bus (<see cref="LinuxInstance"/>), on a private bus.</summary>
public sealed class InstanceTests : IDisposable
{
    private static readonly TimeSpan s_wait = TimeSpan.FromSeconds(5);

    private readonly PrivateBus _bus = new();

    public void Dispose() => _bus.Dispose();

    private LinuxInstance? Claim(string id, out bool handedOver, string? token = null, params string[] arguments) =>
        LinuxInstance.Claim(_bus.ConnectAsync().GetAwaiter().GetResult(), id, arguments, "/home/user", token, s_wait, out handedOver);

    [Fact]
    public void The_first_run_holds_the_id_and_later_runs_hand_over_to_it_with_their_token()
    {
        _bus.Require();
        using var first = Claim("org.example.App", out var handedOver);
        Assert.NotNull(first);
        Assert.False(handedOver);
        Assert.Equal(LinuxInstance.BusNameOf("org.example.App"), first.BusName);

        // Before the app launched: kept, then told in order.
        Assert.Null(Claim("org.example.App", out handedOver, "token-1", "a.txt", "--flag"));
        Assert.True(handedOver);
        var told = new List<(SecondInstance Instance, string? Token)>();
        first.Deliver((instance, token) =>
        {
            lock (told) told.Add((instance, token));
        });
        Assert.Null(Claim("org.example.App", out handedOver, null, "b.txt"));
        Assert.True(handedOver);

        lock (told)
        {
            Assert.Equal(2, told.Count);
            Assert.Equal(["a.txt", "--flag"], told[0].Instance.Arguments);
            Assert.Equal("/home/user", told[0].Instance.WorkingDirectory);
            Assert.Equal("token-1", told[0].Token);
            Assert.Equal(["b.txt"], told[1].Instance.Arguments);
            Assert.Null(told[1].Token);
        }

        // Another id is another app's.
        using var other = Claim("org.example.Other", out handedOver);
        Assert.NotNull(other);
    }

    [Fact]
    public void Once_the_first_run_lets_go_the_next_is_the_first()
    {
        _bus.Require();
        var first = Claim("org.example.App", out _);
        Assert.NotNull(first);
        first.Dispose();
        using var next = Claim("org.example.App", out var handedOver);
        Assert.NotNull(next);
        Assert.False(handedOver);
    }

    [Fact]
    public async Task More_than_a_run_hands_over_is_refused_on_both_sides()
    {
        _bus.Require();
        using var first = Claim("org.example.App", out _);
        Assert.Throws<ArgumentException>(() => Claim("org.example.App", out _, null, [.. Enumerable.Repeat("x", SecondInstance.MaxArguments + 1)]));
        Assert.Throws<ArgumentException>(() => Claim("org.example.App", out _, null, new string('x', SecondInstance.MaxBytes)));
        var unused = await _bus.ConnectAsync().Within();
        Assert.Throws<ArgumentException>(() => LinuxInstance.Claim(unused, "org.example.App", [], "relative", null, s_wait, out _));

        // A caller that isn't a run of the app is refused by the first run, which keeps serving.
        using var caller = await _bus.ConnectAsync().Within();
        var call = DBusMessageWriter.MethodCall(first!.BusName, LinuxInstance.ObjectPath, LinuxInstance.InterfaceName, "HandOver", "assa{sv}");
        call.BeginArray();
        call.EndArray();
        call.WriteString("relative/folder");
        call.BeginArray();
        call.EndArray();
        var refused = await Assert.ThrowsAsync<DBusException>(() => caller.CallAsync(call, TestContext.Current.CancellationToken).Within());
        Assert.Equal(DBusErrors.InvalidArgs, refused.ErrorName);
        Assert.Null(Claim("org.example.App", out var handedOver, null, "after"));
        Assert.True(handedOver);
    }

    [Fact]
    public async Task A_name_owned_by_something_else_is_said_after_the_wait()
    {
        _bus.Require();
        using var squatter = await _bus.ConnectAsync().Within();
        Assert.Equal(DBusRequestNameReply.PrimaryOwner, await squatter.RequestNameAsync(LinuxInstance.BusNameOf("org.example.App"), cancellationToken: TestContext.Current.CancellationToken).Within());
        var connection = await _bus.ConnectAsync().Within();
        var e = Assert.Throws<InvalidOperationException>(() => LinuxInstance.Claim(connection, "org.example.App", [], "/", null, TimeSpan.FromMilliseconds(200), out _));
        Assert.Contains("isn't a run of the app", e.Message);
    }

    [Fact]
    public void Bus_names_are_valid_for_any_id()
    {
        foreach (var id in new[] { "org.example.App", "a", "with spaces/and:colons", "日本語", new string('x', 1000) })
        {
            var name = LinuxInstance.BusNameOf(id);
            Assert.Matches(@"^io\.github\.ahpxex\.Cis\.Instance\.I[0-9a-f]{16}$", name);
            // In a Flatpak, under the application's id: the only names it lets the app own.
            Assert.Matches(@"^org\.example\.Todo\.Instance\.I[0-9a-f]{16}$", LinuxInstance.BusNameOf(id, "org.example.Todo"));
        }
        Assert.NotEqual(LinuxInstance.BusNameOf("a"), LinuxInstance.BusNameOf("b"));
    }
}

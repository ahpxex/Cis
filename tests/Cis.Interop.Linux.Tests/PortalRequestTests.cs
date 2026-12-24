namespace Cis.Interop.Linux.Tests;

/// <summary>
/// Portal requests (<see cref="PortalRequest"/>) against a fake portal on the private bus: the path made of the sender
/// and token, the response however it comes, closing, and the portal going away.
/// </summary>
public sealed class PortalRequestTests(PrivateBus bus) : IClassFixture<PrivateBus>
{
    private const string Interface = "org.example.portal.Ask";

    private static readonly FakePortalInterface s_ask = new(Interface, 3, new FakePortalMethod("Ask", "sa{sv}"));

    private static Task<PortalRequest> AskAsync(DBusConnection connection, string question, params KeyValuePair<string, DBusValue>[] options) =>
        PortalRequest.StartAsync(connection, Interface, "Ask", "sa{sv}", call => call.WriteString(question), options, TestContext.Current.CancellationToken);

    [Fact]
    public void The_request_path_is_the_senders_name_and_the_token()
    {
        Assert.Equal("/org/freedesktop/portal/desktop/request/1_42/cis7_ab", PortalRequest.RequestPath(":1.42", "cis7_ab"));
        Assert.Equal("/org/freedesktop/portal/desktop/request/1_42_7/t", PortalRequest.RequestPath(":1.42.7", "t"));
        var first = PortalRequest.NewToken();
        var second = PortalRequest.NewToken();
        Assert.NotEqual(first, second);
        Assert.StartsWith("cis", first, StringComparison.Ordinal);
        // A token is an object path's element: letters, digits and underscores only.
        Assert.True(first.All(c => char.IsAsciiLetterOrDigit(c) || c == '_'));
        Assert.True(DBusNames.IsObjectPath(PortalRequest.RequestPath(":1.1", first)));
    }

    [Fact]
    public async Task The_call_carries_the_token_and_options_and_its_response_comes_with_results()
    {
        bus.Require();
        using var portal = await FakeDesktopPortal.StartAsync(bus, s_ask);
        using var connection = await bus.ConnectAsync().Within();
        using var request = await AskAsync(connection, "Which?", KeyValuePair.Create("modal", DBusValue.Boolean(true))).Within();
        var call = await portal.NextCallAsync();
        Assert.Equal("Which?", call.Arguments[0].AsString());
        Assert.Equal(request.Token, call.Token);
        Assert.True(call.Options["modal"].AsBoolean());
        Assert.Equal(PortalRequest.RequestPath(connection.UniqueName!, request.Token), request.ExpectedPath);
        Assert.Equal(request.ExpectedPath, request.Handle);
        Assert.False(request.Response.IsCompleted);

        portal.Respond(call, 0, KeyValuePair.Create("answer", DBusValue.String("this one")), KeyValuePair.Create("count", DBusValue.UInt32(3)));
        var response = await request.Response.Within();
        Assert.Equal(PortalResponseCode.Success, response.Code);
        Assert.True(response.TryGet("answer", "s", out var answer));
        Assert.Equal("this one", answer.AsString());
        Assert.False(response.TryGet("count", "s", out _));
        Assert.True(response.TryGet("count", "u", out _));
    }

    [Fact]
    public async Task A_response_that_comes_before_the_reply_is_not_missed()
    {
        bus.Require();
        using var portal = await FakeDesktopPortal.StartAsync(bus, s_ask);
        portal.RespondBeforeReply = true;
        portal.AutoRespond = _ => (1u, []);
        using var connection = await bus.ConnectAsync().Within();
        using var request = await AskAsync(connection, "Quick?").Within();
        Assert.Equal(PortalResponseCode.Cancelled, (await request.Response.Within()).Code);
    }

    [Fact]
    public async Task An_older_portals_own_request_path_is_followed()
    {
        bus.Require();
        using var portal = await FakeDesktopPortal.StartAsync(bus, s_ask);
        portal.OwnPath = _ => "/org/freedesktop/portal/desktop/request/legacy/r1";
        using var connection = await bus.ConnectAsync().Within();
        using var request = await AskAsync(connection, "Old?").Within();
        Assert.Equal("/org/freedesktop/portal/desktop/request/legacy/r1", request.Handle);
        Assert.NotEqual(request.ExpectedPath, request.Handle);
        var call = await portal.NextCallAsync();
        portal.Respond(call, 0, KeyValuePair.Create("uris", DBusValue.StringArray("file:///tmp/a")));
        var response = await request.Response.Within();
        Assert.Equal(PortalResponseCode.Success, response.Code);
    }

    [Fact]
    public async Task Closing_tells_the_portal_and_ends_as_cancelled()
    {
        bus.Require();
        using var portal = await FakeDesktopPortal.StartAsync(bus, s_ask);
        using var connection = await bus.ConnectAsync().Within();
        using var request = await AskAsync(connection, "Never mind?").Within();
        var call = await portal.NextCallAsync();
        request.Close();
        Assert.Equal(PortalResponseCode.Cancelled, (await request.Response.Within()).Code);
        await Waits.RoundTripAsync(connection, portal.Connection);
        Assert.True(portal.WasClosed(call));
        // A response that comes after doesn't change how it ended.
        portal.Respond(call, 0);
        await Waits.RoundTripAsync(portal.Connection, connection);
        Assert.Equal(PortalResponseCode.Cancelled, (await request.Response).Code);
    }

    /// <summary>
    /// A request given up while the portal's reply is on its way is one the portal has: what it shows would stay up,
    /// with nobody to answer to.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Cancelling_closes_the_request_whether_or_not_the_portal_has_replied(bool replied)
    {
        bus.Require();
        using var portal = await FakeDesktopPortal.StartAsync(bus, s_ask);
        var held = new TaskCompletionSource<Action>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!replied) portal.HoldReply = (_, reply) => held.SetResult(reply);
        using var connection = await bus.ConnectAsync().Within();
        using var cancel = new CancellationTokenSource();
        var starting = PortalRequest.StartAsync(connection, Interface, "Ask", "sa{sv}", static call => call.WriteString("Still there?"), null, cancel.Token);
        var call = await portal.NextCallAsync();
        if (replied)
        {
            using var request = await starting.Within();
            var waiting = request.WaitAsync(cancel.Token);
            cancel.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting.Within());
        }
        else
        {
            cancel.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => starting.Within());
            Assert.False(portal.WasClosed(call));
            (await held.Task.Within())();
        }
        await Waits.UntilAsync(() => portal.WasClosed(call), "the request to be closed");
    }

    [Fact]
    public async Task Responses_on_another_path_or_from_another_sender_are_not_the_requests()
    {
        bus.Require();
        using var portal = await FakeDesktopPortal.StartAsync(bus, s_ask);
        using var connection = await bus.ConnectAsync().Within();
        using var request = await AskAsync(connection, "Mine?").Within();
        var call = await portal.NextCallAsync();

        using var impostor = await bus.ConnectAsync().Within();
        var forged = DBusMessageWriter.Signal(call.RequestPath, PortalRequest.RequestInterface, "Response", "ua{sv}", connection.UniqueName);
        forged.WriteUInt32(0);
        forged.BeginArray();
        forged.EndArray();
        impostor.Send(forged);
        await Waits.RoundTripAsync(impostor, connection);
        var other = new PortalCall(call.Sender, call.Interface, call.Method, call.Arguments, call.Options, "other") { RequestPath = PortalRequest.RequestPath(call.Sender, "other") };
        portal.Respond(other, 0);
        await Waits.RoundTripAsync(portal.Connection, connection);
        Assert.False(request.Response.IsCompleted);

        portal.Respond(call, 2);
        Assert.Equal(PortalResponseCode.Ended, (await request.Response.Within()).Code);
    }

    [Fact]
    public async Task The_portal_leaving_the_bus_ends_the_request()
    {
        bus.Require();
        var portal = await FakeDesktopPortal.StartAsync(bus, s_ask);
        using var connection = await bus.ConnectAsync().Within();
        using var request = await AskAsync(connection, "Still there?").Within();
        portal.Dispose();
        Assert.Equal(PortalResponseCode.Ended, (await request.Response.Within()).Code);
    }

    [Fact]
    public async Task Without_a_portal_the_call_fails_as_absent_and_versions_are_null()
    {
        bus.Require();
        using var connection = await bus.ConnectAsync().Within();
        var failure = await Assert.ThrowsAsync<DBusException>(() => AskAsync(connection, "Anyone?").Within());
        Assert.True(failure.IsAbsence);
        Assert.Null(await PortalRequest.ReadVersionAsync(connection, Interface, TestContext.Current.CancellationToken).Within());

        using var portal = await FakeDesktopPortal.StartAsync(bus, s_ask);
        Assert.Equal(3u, await PortalRequest.ReadVersionAsync(connection, Interface, TestContext.Current.CancellationToken).Within());
        Assert.Null(await PortalRequest.ReadVersionAsync(connection, "org.example.portal.Missing", TestContext.Current.CancellationToken).Within());
    }

    [Fact]
    public async Task A_refused_call_fails_with_the_portals_error()
    {
        bus.Require();
        using var portal = await FakeDesktopPortal.StartAsync(bus, s_ask);
        portal.Fail = _ => new DBusException("org.freedesktop.portal.Error.NotAllowed", "No.");
        using var connection = await bus.ConnectAsync().Within();
        var failure = await Assert.ThrowsAsync<DBusException>(() => AskAsync(connection, "May I?").Within());
        Assert.Equal("org.freedesktop.portal.Error.NotAllowed", failure.ErrorName);
        Assert.False(failure.IsAbsence);
    }
}

using Cis.Interop.Linux;
using Cis.Interop.Linux.Tests;

namespace Cis.Platform.Linux.Tests;

/// <summary>The app's notifications (<see cref="LinuxNotifications"/>) through a notification server and a portal of the tests' own.</summary>
public class NotificationTests
{
    private const string Server = FreedesktopNotifications.ServerInterface;

    private static readonly string[] s_actions = ["default", "", "action-0", "Mark as Completed", "action-1", "Later"];

    /// <summary>A notification server whose Notify gives ids from 7 up, with <paramref name="capabilities"/>.</summary>
    private static Task<FakeService> StartServerAsync(PrivateBus bus, params string[] capabilities)
    {
        uint next = 7;
        var info = new DBusInterfaceInfo(Server,
        [
            new DBusMethodInfo("GetCapabilities", [], [new("capabilities", "as")]),
            new DBusMethodInfo("Notify", [new("app_name", "s"), new("replaces_id", "u"), new("app_icon", "s"), new("summary", "s"), new("body", "s"),
                new("actions", "as"), new("hints", "a{sv}"), new("expire_timeout", "i")], [new("id", "u")]),
            new DBusMethodInfo("CloseNotification", [new("id", "u")]),
        ]);
        return FakeService.StartAsync(bus, FreedesktopNotifications.ServerName, FreedesktopNotifications.ServerPath, info, call =>
        {
            switch (call.Member)
            {
                case "GetCapabilities":
                    {
                        var reply = call.CreateReply("as");
                        reply.WriteStringArray(capabilities);
                        call.Reply(reply);
                        break;
                    }
                case "Notify":
                    {
                        var reply = call.CreateReply("u");
                        reply.WriteUInt32(next++);
                        call.Reply(reply);
                        break;
                    }
                default:
                    call.ReplyEmpty();
                    break;
            }
        });
    }

    private static (string Member, IReadOnlyList<DBusValue> Arguments) NextNotify(FakeService server)
    {
        while (true)
        {
            var call = server.NextCall();
            if (call.Member != "GetCapabilities") return call;
        }
    }

    [Fact]
    public async Task The_server_shows_it_with_its_buttons_and_tells_which_was_pressed()
    {
        using var desktop = await DesktopFixture.StartAsync();
        using var server = await StartServerAsync(desktop.Bus, "actions", "body", "body-markup");
        var notifications = new LinuxNotifications(await desktop.HostAsync());
        Assert.Equal(NotificationAccess.Granted, await desktop.Ui.Run(notifications.GetAccessAsync));
        Assert.Equal(NotificationAccess.Granted, await desktop.Ui.Run(notifications.RequestAccessAsync));
        var notification = new Notification("due-1", "Buy milk")
        {
            Subtitle = "Groceries",
            Body = "2 bottles & <eggs>",
            PlaysSound = false,
            Actions = [new NotificationAction("done", "Mark as Completed"), new NotificationAction("later", "Later")],
        };
        await desktop.Ui.Run(() => notifications.PostAsync(notification));
        var (_, arguments) = NextNotify(server);
        Assert.Equal(LinuxApp.Name, arguments[0].AsString());
        Assert.Equal(0u, arguments[1].AsUInt32());
        Assert.Equal("Buy milk", arguments[3].AsString());
        // The subtitle is the body's first line; the body escaped, the server reading markup.
        Assert.Equal("Groceries\n2 bottles &amp; &lt;eggs&gt;", arguments[4].AsString());
        Assert.Equal(s_actions, Enumerable.Range(0, arguments[5].Count).Select(i => arguments[5][i].AsString()));
        Assert.True(arguments[6].TryGetValue("desktop-entry", out var entry));
        Assert.Equal(LinuxApp.Id, entry.AsVariant().AsString());
        Assert.True(arguments[6].TryGetValue("suppress-sound", out var suppress) && suppress.AsVariant().AsBoolean());
        Assert.Equal(-1, arguments[7].AsInt32());

        // The token comes before the action, as the specification has it; both reach the app together.
        server.Signal(FreedesktopNotifications.ServerPath, Server, "ActivationToken", "us", w =>
        {
            w.WriteUInt32(7);
            w.WriteString("token-7");
        });
        server.Signal(FreedesktopNotifications.ServerPath, Server, "ActionInvoked", "us", w =>
        {
            w.WriteUInt32(7);
            w.WriteString("action-0");
        });
        // Another app's notification (an id not the app's) is no response of the app's.
        server.Signal(FreedesktopNotifications.ServerPath, Server, "ActionInvoked", "us", w =>
        {
            w.WriteUInt32(99);
            w.WriteString("default");
        });
        server.Signal(FreedesktopNotifications.ServerPath, Server, "ActionInvoked", "us", w =>
        {
            w.WriteUInt32(7);
            w.WriteString("default");
        });
        await Waits.RoundTripAsync(server.Connection, desktop.App);
        await desktop.Ui.Run(() => Task.CompletedTask);
        Assert.Equal(new (NotificationResponse, string?)[] { (new("due-1", "done"), "token-7"), (new("due-1", null), null) }, desktop.Responses.ToArray());
    }

    [Fact]
    public async Task Posting_again_replaces_it_and_removing_closes_it()
    {
        using var desktop = await DesktopFixture.StartAsync();
        using var server = await StartServerAsync(desktop.Bus, "body");
        var notifications = new LinuxNotifications(await desktop.HostAsync());
        await desktop.Ui.Run(() => notifications.PostAsync(new Notification("n", "First") { PlaysSound = true, Actions = [new NotificationAction("a", "A")] }));
        var (_, first) = NextNotify(server);
        // Without the actions capability no actions are given; the sound is the theme's.
        Assert.Equal(0, first[5].Count);
        Assert.True(first[6].TryGetValue("sound-name", out var sound));
        Assert.Equal("message-new-instant", sound.AsVariant().AsString());
        await desktop.Ui.Run(() => notifications.PostAsync(new Notification("n", "Second")));
        var (_, second) = NextNotify(server);
        Assert.Equal(7u, second[1].AsUInt32());
        await desktop.Ui.Run(() => notifications.Remove("n"));
        var (member, closed) = server.NextCall();
        Assert.Equal("CloseNotification", member);
        Assert.Equal(8u, closed[0].AsUInt32());
        // Removing one not shown does nothing.
        await desktop.Ui.Run(() => notifications.Remove("other"));
        await Waits.RoundTripAsync(desktop.App, server.Connection);
        Assert.Empty(server.Calls);
    }

    [Fact]
    public async Task One_to_show_later_waits_in_the_app_and_removing_it_first_drops_it()
    {
        using var desktop = await DesktopFixture.StartAsync();
        using var server = await StartServerAsync(desktop.Bus, "body");
        var notifications = new LinuxNotifications(await desktop.HostAsync());
        var now = DateTimeOffset.UtcNow;
        await desktop.Ui.Run(() => notifications.PostAsync(new Notification("later", "Later") { DeliverAt = now.AddMilliseconds(300) }));
        await desktop.Ui.Run(() => notifications.PostAsync(new Notification("dropped", "Dropped") { DeliverAt = now.AddMilliseconds(300) }));
        await desktop.Ui.Run(() => notifications.Remove("dropped"));
        Assert.DoesNotContain(server.Calls, c => c.Member == "Notify");
        var (_, arguments) = NextNotify(server);
        Assert.Equal("Later", arguments[3].AsString());
        Assert.True(DateTimeOffset.UtcNow >= now.AddMilliseconds(300));
        await Task.Delay(500, TestContext.Current.CancellationToken);
        Assert.DoesNotContain(server.Calls, c => c.Member == "Notify");
    }

    [Fact]
    public async Task In_a_sandbox_the_portal_shows_it_and_tells_the_button_by_its_target()
    {
        using var desktop = await DesktopFixture.StartAsync();
        using var server = await StartServerAsync(desktop.Bus, "actions");
        using var portal = await FakeDesktopPortal.StartAsync(desktop.Bus, new FakePortalInterface(PortalInterfaces.Notification, 2,
            new FakePortalMethod("AddNotification", "sa{sv}", MakesRequest: false, OutSignature: ""),
            new FakePortalMethod("RemoveNotification", "s", MakesRequest: false, OutSignature: "")));
        var notifications = new LinuxNotifications(await desktop.HostAsync(sandboxed: true));
        await desktop.Ui.Run(() => notifications.PostAsync(new Notification("p1", "Title")
        {
            Body = "Body",
            PlaysSound = true,
            Actions = [new NotificationAction("yes", "Yes"), new NotificationAction("no", "No")],
            Reply = new("answer", "Reply"),
            Urgency = NotificationUrgency.High,
        }));
        var call = await portal.NextCallAsync();
        Assert.Equal("AddNotification", call.Method);
        Assert.Equal("p1", call.Arguments[0].AsString());
        var entries = call.Arguments[1];
        Assert.True(entries.TryGetValue("title", out var title) && title.AsVariant().AsString() == "Title");
        Assert.True(entries.TryGetValue("default-action", out var defaultAction) && defaultAction.AsVariant().AsString() == "app.cis-default");
        Assert.True(entries.TryGetValue("sound", out var sound) && sound.AsVariant().AsString() == "default");
        Assert.True(entries.TryGetValue("buttons", out var buttons));
        Assert.True(entries.TryGetValue("priority", out var priority) && priority.AsVariant().AsString() == "urgent");
        // The reply's button first, its target after the others'.
        Assert.True(buttons.AsVariant()[0].TryGetValue("target", out var reply) && reply.AsVariant().AsUInt32() == 2);
        var second = buttons.AsVariant()[2];
        Assert.True(second.TryGetValue("label", out var label) && label.AsVariant().AsString() == "No");
        Assert.True(second.TryGetValue("target", out var target) && target.AsVariant().AsUInt32() == 1);
        // The server is the sandbox's to reach through the portal only.
        Assert.DoesNotContain(server.Calls, c => c.Member == "Notify");

        void Invoke(string id, string action, DBusValue? parameter)
        {
            var signal = DBusMessageWriter.Signal(FakeDesktopPortal.PortalPath, PortalInterfaces.Notification, "ActionInvoked", "sssav");
            signal.WriteString("");
            signal.WriteString(id);
            signal.WriteString(action);
            signal.BeginArray();
            if (parameter is { } value) signal.WriteVariant(value);
            signal.EndArray();
            portal.Connection.Send(signal);
        }
        Invoke("p1", "app.cis-action", DBusValue.UInt32(1));
        Invoke("p1", "app.cis-action", DBusValue.UInt32(2));
        Invoke("p1", "app.cis-default", null);
        Invoke("p1", "app.cis-action", DBusValue.UInt32(9));
        Invoke("unknown", "app.cis-default", null);
        await Waits.RoundTripAsync(portal.Connection, desktop.App);
        await desktop.Ui.Run(() => Task.CompletedTask);
        Assert.Equal(new[] { new NotificationResponse("p1", "no"), new NotificationResponse("p1", "answer"), new NotificationResponse("p1", null) }, desktop.Responses.Select(r => r.Response));

        await desktop.Ui.Run(() => notifications.Remove("p1"));
        var removed = await portal.NextCallAsync();
        Assert.Equal("RemoveNotification", removed.Method);
        Assert.Equal("p1", removed.Arguments[0].AsString());
    }

    /// <summary>Has <paramref name="server"/> say <paramref name="member"/> of a notification, with a string or a reason.</summary>
    private static void Say(FakeService server, string member, uint id, string? text = null, uint reason = 0) =>
        server.Signal(FreedesktopNotifications.ServerPath, Server, member, text is null ? "uu" : "us", w =>
        {
            w.WriteUInt32(id);
            if (text is null) w.WriteUInt32(reason);
            else w.WriteString(text);
        });

    [Fact]
    public async Task A_server_with_a_field_shows_the_reply_in_it_with_the_picture_and_urgency_and_tells_what_was_typed()
    {
        using var desktop = await DesktopFixture.StartAsync();
        using var server = await StartServerAsync(desktop.Bus, "actions", "body", "inline-reply");
        var notifications = new LinuxNotifications(await desktop.HostAsync());
        await desktop.Ui.Run(() => notifications.PostAsync(new Notification("lunch", "Lunch?")
        {
            Reply = new("answer", "Reply", "Your answer"),
            ImagePath = "/tmp/a picture.png",
            Urgency = NotificationUrgency.High,
            PlaysSound = true,
        }));
        var (_, arguments) = NextNotify(server);
        Assert.Equal(["default", "", "inline-reply", "Reply"], Enumerable.Range(0, arguments[5].Count).Select(i => arguments[5][i].AsString()));
        Assert.True(arguments[6].TryGetValue("urgency", out var urgency) && urgency.AsVariant().AsByte() == 2);
        Assert.True(arguments[6].TryGetValue("image-path", out var image) && image.AsVariant().AsString() == "file:///tmp/a%20picture.png");
        Assert.True(arguments[6].TryGetValue("x-kde-reply-placeholder-text", out var placeholder) && placeholder.AsVariant().AsString() == "Your answer");

        Say(server, "NotificationReplied", 7, "At one");
        // The server takes it down as dismissed: the user answered it, so it isn't one.
        Say(server, "NotificationClosed", 7, reason: 2);
        await Waits.RoundTripAsync(server.Connection, desktop.App);
        await desktop.Ui.Run(() => Task.CompletedTask);
        Assert.Equal([new NotificationResponse("lunch", "answer", "At one")], desktop.Responses.Select(r => r.Response));
        Assert.Empty(desktop.Dismissed);
    }

    [Fact]
    public async Task A_server_without_a_field_has_a_button_for_the_reply_and_says_which_the_user_dismissed()
    {
        using var desktop = await DesktopFixture.StartAsync();
        using var server = await StartServerAsync(desktop.Bus, "actions", "body");
        var notifications = new LinuxNotifications(await desktop.HostAsync());
        var notification = new Notification("lunch", "Lunch?") { Reply = new("answer", "Reply…"), PlaysSound = true, Urgency = NotificationUrgency.Low };
        await desktop.Ui.Run(() => notifications.PostAsync(notification));
        var (_, arguments) = NextNotify(server);
        Assert.Equal(["default", "", "reply", "Reply…"], Enumerable.Range(0, arguments[5].Count).Select(i => arguments[5][i].AsString()));
        Assert.True(arguments[6].TryGetValue("urgency", out var urgency) && urgency.AsVariant().AsByte() == 0);
        Assert.True(arguments[6].TryGetValue("suppress-sound", out _));
        Say(server, "ActionInvoked", 7, "reply");
        Say(server, "NotificationClosed", 7, reason: 2);

        foreach (var id in (string[])["dismissed", "expired", "removed"]) await desktop.Ui.Run(() => notifications.PostAsync(new Notification(id, id)));
        await desktop.Ui.Run(() => notifications.Remove("removed"));
        Say(server, "NotificationClosed", 8, reason: 2);
        Say(server, "NotificationClosed", 9, reason: 1);
        Say(server, "NotificationClosed", 10, reason: 3);
        await Waits.RoundTripAsync(server.Connection, desktop.App);
        await desktop.Ui.Run(() => Task.CompletedTask);
        Assert.Equal([new NotificationResponse("lunch", "answer")], desktop.Responses.Select(r => r.Response));
        Assert.Equal(["dismissed"], desktop.Dismissed);
    }

    [Fact]
    public async Task Without_a_server_or_a_portal_it_is_denied_and_shows_nothing()
    {
        using var desktop = await DesktopFixture.StartAsync();
        var notifications = new LinuxNotifications(await desktop.HostAsync());
        Assert.Equal(NotificationAccess.Denied, await desktop.Ui.Run(notifications.GetAccessAsync));
        await desktop.Ui.Run(() => notifications.PostAsync(new Notification("x", "Nowhere")));
    }

    [Fact]
    public async Task A_server_that_refuses_fails_the_post_saying_why()
    {
        using var desktop = await DesktopFixture.StartAsync();
        var info = new DBusInterfaceInfo(Server,
        [
            new DBusMethodInfo("GetCapabilities", [], [new("capabilities", "as")]),
            new DBusMethodInfo("Notify", [new("a", "s"), new("b", "u"), new("c", "s"), new("d", "s"), new("e", "s"), new("f", "as"), new("g", "a{sv}"), new("h", "i")], [new("id", "u")]),
        ]);
        using var server = await FakeService.StartAsync(desktop.Bus, FreedesktopNotifications.ServerName, FreedesktopNotifications.ServerPath, info, call =>
        {
            if (call.Member == "GetCapabilities")
            {
                var reply = call.CreateReply("as");
                reply.WriteStringArray([]);
                call.Reply(reply);
            }
            else
            {
                call.ReplyError("org.freedesktop.Notifications.Error.ExcessNotificationGeneration", "Too many");
            }
        });
        var notifications = new LinuxNotifications(await desktop.HostAsync());
        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => desktop.Ui.Run(() => notifications.PostAsync(new Notification("x", "X"))));
        Assert.Contains("Too many", failure.Message, StringComparison.Ordinal);
    }
}

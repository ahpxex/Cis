using Cis.Interop.Linux;
using Cis.Interop.Linux.Tests;
using Cis.Platform.Headless;
using Cis.Reactive;
using Cis.Testing;
using Cis.Threading;
using Cis.UI.Testing;
using static Cis.UI.Markup;

namespace Cis.Platform.Linux.Tests;

/// <summary>
/// A window of Cis.UI's controls served over AT-SPI as the Linux backend serves its views: on a Headless platform, the
/// view's notices passed to the bridge as <c>LinuxView</c> passes them, read and operated by assistive technology on a
/// private bus.
/// </summary>
public class AtspiUITests
{
    [Fact]
    public void Assistive_technology_reads_and_operates_a_window_of_controls()
    {
        Environment.SetEnvironmentVariable(Atspi.BusAddressVariable, null);
        using var bus = new PrivateBus();
        bus.Require();
        var saved = 0;
        var wifi = new Signal<bool>(false);
        var name = new Signal<string>("");
        using var ui = AppSession.Open(Window("Profile", size: new Size(320, 240), content: () =>
            StackPanel(spacing: 8, padding: 12, content: () =>
            {
                TextBox(name, accessibilityLabel: "Name");
                CheckBox(wifi, text: "Wi-Fi");
                Button("Save", onClick: () => saved++);
            })), new AppSessionOptions { Platform = TestSystemFonts.With(new HeadlessOptions()) });
        var platform = ui.Platform;
        // The window has the keyboard, as the user's active window does.
        platform.RunAsApp(() => ui.View.SetFocus(true));
        ui.Frames();
        void Run(Task task)
        {
            platform.RunUntil(task, frames: true);
            task.GetAwaiter().GetResult();
        }
        T Wait<T>(Task<T> task)
        {
            Run(task);
            return task.Result;
        }

        using var desktop = Wait(AtspiDesktop.StartAsync(bus));
        using var client = Wait(AtClient.ConnectAsync(bus));
        using var sessionBus = Wait(bus.ConnectAsync(new DispatcherSynchronizationContext(platform.Dispatcher)));
        var window = new ViewWindow(ui.View);
        var app = new FakeApp { Name = "Profile", Clipboard = platform.Clipboard };
        app.WindowList.Add(window);
        var logged = new List<string>();
        var bridge = new AtspiBridge(sessionBus, app, platform.Dispatcher, (message, exception) => logged.Add(message + ": " + exception.Message), AtspiMode.Auto);
        ui.View.AccessibilityChanged += (node, changes) => bridge.Notify(window, node, changes);
        platform.RunAsApp(bridge.Start);
        var appName = Wait(desktop.Calls.WaitAsync(call => call.Member == "Embed")).Name;
        void Listen(params string[] events)
        {
            foreach (var @event in events) desktop.Listen(client.Name, @event);
            // The registry's signals and then its ping reach the application's UI thread in order.
            Run(desktop.Connection.CallAsync(DBusMessageWriter.MethodCall(appName, "/", DBusConnection.PeerInterface, "Ping")));
        }

        var root = new AtRef(appName, Atspi.RootPath);
        var frame = Wait(client.ChildrenAsync(root))[0];
        Assert.Equal("Profile", Wait(client.NameAsync(frame)));
        var field = Wait(client.FindAsync(frame, AtspiRole.Entry, "Name"));
        var check = Wait(client.FindAsync(frame, AtspiRole.CheckBox, "Wi-Fi"));
        var save = Wait(client.FindAsync(frame, AtspiRole.PushButton, "Save"));
        Assert.Contains(Atspi.EditableTextInterface, Wait(client.InterfacesAsync(field)));

        // Pressing a button runs its handler.
        Assert.True(Wait(client.CallAsync(save, Atspi.ActionInterface, "DoAction", "i", call => call.WriteInt32(0))).AsBoolean());
        Assert.Equal(1, saved);

        // Toggling the check box sets its signal, and the state it now has is told.
        Listen("object:state-changed:checked", "object:text-changed:insert", "object:state-changed:focused");
        Assert.Equal("toggle", Wait(client.CallAsync(check, Atspi.ActionInterface, "GetName", "i", call => call.WriteInt32(0))).AsString());
        Assert.True(Wait(client.CallAsync(check, Atspi.ActionInterface, "DoAction", "i", call => call.WriteInt32(0))).AsBoolean());
        var checkedEvent = Wait(client.Events.WaitAsync(e => e.Is(check, "StateChanged", "checked")));
        Assert.Equal(1, checkedEvent.Detail1);
        Assert.True(wifi.Value);
        Assert.Contains(AtspiState.Checked, Wait(client.StatesAsync(check)));

        // Text set by assistive technology is the field's, as if typed, and told as inserted.
        Assert.True(Wait(client.CallAsync(field, Atspi.EditableTextInterface, "SetTextContents", "s", call => call.WriteString("Ada"))).AsBoolean());
        var inserted = Wait(client.Events.WaitAsync(e => e.Is(field, "TextChanged", "insert")));
        Assert.Equal((0, 3, "Ada"), (inserted.Detail1, inserted.Detail2, inserted.Value.AsString()));
        ui.Frames();
        Assert.Equal("Ada", name.Value);
        Assert.Equal("Ada", Wait(client.CallAsync(field, Atspi.TextInterface, "GetText", "ii", call =>
        {
            call.WriteInt32(0);
            call.WriteInt32(-1);
        })).AsString());

        // Focus given by assistive technology moves the keyboard there, and is told.
        Assert.True(Wait(client.CallAsync(field, Atspi.ComponentInterface, "GrabFocus")).AsBoolean());
        var focused = Wait(client.Events.WaitAsync(e => e.Is(field, "StateChanged", "focused") && e.Detail1 == 1));
        Assert.Equal(field.Path, focused.Path);
        Assert.Contains(AtspiState.Focused, Wait(client.StatesAsync(field)));

        // Stopping leaves the desktop.
        platform.RunAsApp(bridge.Stop);
        Run(desktop.Calls.WaitAsync(call => call == ("Unembed", appName)));
        Assert.Empty(logged);
    }

    /// <summary>A Headless view as the bridge reads a window.</summary>
    private sealed class ViewWindow(HeadlessView view) : IAtspiWindow
    {
        public bool IsOpen => !view.IsClosed;

        public string Title => view.Title;

        public Size Size => view.Metrics.Size;

        public bool IsShown => view.IsVisible;

        public bool IsActive => view.IsFocused;

        public bool IsResizable => true;

        public IAccessibilityTree? Tree => view.Accessibility;
    }
}

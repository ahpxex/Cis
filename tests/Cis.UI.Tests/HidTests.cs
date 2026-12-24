using Cis.Platform;
using Cis.Platform.Headless;
using Cis.Reactive;
using Cis.Testing;
using Cis.UI.Testing;
using static Cis.UI.Markup;

namespace Cis.UI.Tests;

/// <summary>Human interface devices through the app (<see cref="Application.Hid"/>), played by the headless platform.</summary>
public class HidTests
{
    private static readonly HidDevice s_pad = new("pad", 1, 2, "Pad") { MaxInputReport = 2 };

    [Fact]
    public void Before_launch_or_where_the_platform_has_none_the_app_is_told()
    {
        var app = new Application(() => Window("Devices", size: new Size(80, 40), content: () => { }));
        Assert.False(app.Hid.IsAvailable);
        Assert.Empty(app.Hid.Devices);
        Assert.Throws<InvalidOperationException>(() => { _ = app.Hid.OpenAsync(s_pad, static _ => { }); });
        using var ui = AppSession.Launch(app, new AppSessionOptions { Platform = TestSystemFonts.With(new HeadlessOptions { HasHid = false }) });
        Assert.False(app.Hid.IsAvailable);
        Assert.Empty(app.Hid.Devices);
        Assert.Throws<NotSupportedException>(() => { _ = app.Hid.OpenAsync(s_pad, static _ => { }); });
    }

    [Fact]
    public void A_view_listing_the_devices_follows_them_and_a_connection_awaited_comes_back_to_the_ui_thread()
    {
        var app = new Application(static app => Window("Devices", size: new Size(160, 40), content: () =>
            Label(() => $"{app.Hid.Devices.Count} connected")));
        // Read before launch, as by a view model made first: it follows from the launch on.
        var before = new Computed<int>(() => app.Hid.Devices.Count);
        Assert.Equal(0, before.Value);
        using var ui = AppSession.Launch(app, new AppSessionOptions { Platform = TestSystemFonts.With(new HeadlessOptions()) });
        ui.Platform.Hid!.Connect(s_pad);
        ui.Frames();
        Assert.Equal("1 connected", ui.Window.Content is Label label ? label.Text : null);
        Assert.Equal(1, before.Value);

        var thread = 0;
        var received = new List<string>();
        ui.Step("the app opens the device", async () =>
        {
            using var connection = await app.Hid.OpenAsync(app.Hid.Devices[0], report => received.Add(Convert.ToHexString(report.Data)));
            thread = Environment.CurrentManagedThreadId;
            ui.Platform.Hid.Connections[0].SendFromDevice(0, [1, 2]);
            await Task.Yield();
        });
        ui.WaitUntil(() => ui.Platform.Hid.Connections.Count == 0 && thread != 0);
        Assert.Equal(Environment.CurrentManagedThreadId, thread);
        Assert.Equal(["0102"], received);

        ui.Platform.Hid.Disconnect(s_pad);
        ui.Frames();
        Assert.Equal("0 connected", ((Label)ui.Window.Content!).Text);
    }
}

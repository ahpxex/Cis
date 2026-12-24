using Cis.Testing;

namespace Cis.Platform.Headless.Tests;

public partial class HeadlessTests
{
    private static readonly HidDevice s_pad = new("pad", 0x1234, 0x5678, "Macro pad")
    {
        Usages = [new HidUsage(0xFF00, 1)],
        MaxInputReport = 4,
        MaxOutputReport = 8,
        MaxFeatureReport = 3,
    };

    private static HeadlessPlatform HidPlatform()
    {
        var platform = new HeadlessPlatform();
        platform.Launch(new RecordingApplication { ViewCount = 0 });
        return platform;
    }

    private static HeadlessHidConnection OpenPad(HeadlessPlatform platform, HidReportHandler received, Action<HidConnection>? ended = null)
    {
        platform.Hid!.Connect(s_pad);
        platform.RunPending();
        return (HeadlessHidConnection)Answer(platform, platform.Hid.OpenAsync(s_pad, received, ended));
    }

    private static T Result<T>(Task<T> completed)
    {
        Assert.True(completed.IsCompletedSuccessfully);
        return completed.Result;
    }

    [Fact]
    public void Devices_connected_together_are_told_of_once_with_a_new_list()
    {
        var platform = HidPlatform();
        var hid = platform.Hid!;
        var before = hid.Devices;
        var changes = 0;
        hid.Changed += () => changes++;
        hid.Connect(s_pad);
        hid.Connect(s_pad with { Id = "other" });
        Assert.Empty(hid.Devices);
        platform.RunPending();
        Assert.Equal((1, 2, 0), (changes, hid.Devices.Count, before.Count));
        Assert.True(hid.Disconnect(s_pad));
        Assert.False(hid.Disconnect(s_pad));
        platform.RunPending();
        Assert.Equal("other", Assert.Single(hid.Devices).Id);
        Assert.Null(new HeadlessPlatform(new HeadlessOptions { HasHid = false }).Hid);
    }

    [Fact]
    public void Reports_come_in_order_on_the_ui_thread_and_those_sent_reach_the_device()
    {
        var platform = HidPlatform();
        var received = new List<(byte Id, string Data)>();
        using var connection = OpenPad(platform, report => received.Add((report.Id, Convert.ToHexString(report.Data))));
        connection.SendFromDevice(1, [1, 2, 3, 4]);
        connection.SendFromDevice(2, [5]);
        // More than the device described is cut to what it described.
        connection.SendFromDevice(3, [1, 2, 3, 4, 5, 6]);
        Assert.Empty(received);
        platform.RunPending();
        Assert.Equal([(1, "01020304"), (2, "05"), (3, "01020304")], received);

        var first = connection.SendReportAsync(7, [1, 2]);
        var second = connection.SendReportAsync(0, [3]);
        platform.RunUntil(() => second.IsCompleted);
        Assert.True(first.IsCompletedSuccessfully);
        Assert.Equal([(7, "0102"), (0, "03")], connection.Sent.Select(static s => (s.Id, Convert.ToHexString(s.Data))));
        Assert.Throws<ArgumentException>(() => { _ = connection.SendReportAsync(0, new byte[9]); });

        connection[2] = [9, 8, 7];
        var feature = connection.GetFeatureReportAsync(2);
        platform.RunUntil(() => feature.IsCompleted);
        Assert.Equal([9, 8, 7], Result(feature));
        connection.RefusesReports = true;
        var refused = connection.SendFeatureReportAsync(2, [1]);
        // One that fails doesn't hold those after it.
        var after = connection.GetFeatureReportAsync(2);
        platform.RunUntil(() => after.IsCompleted);
        Assert.IsType<IOException>(refused.Exception!.InnerException);
        Assert.IsType<IOException>(after.Exception!.InnerException);
    }

    [Fact]
    public void A_busy_ui_thread_loses_the_oldest_reports_and_a_steady_stream_allocates_nothing()
    {
        var platform = HidPlatform();
        var last = -1;
        var count = 0;
        using var connection = OpenPad(platform, report =>
        {
            last = BitConverter.ToInt32(report.Data);
            count++;
        });
        Span<byte> data = stackalloc byte[4];
        for (var i = 0; i < 1000; i++)
        {
            BitConverter.TryWriteBytes(data, i);
            connection.SendFromDevice(0, data);
        }
        platform.RunPending();
        Assert.Equal((256, 999, 744L), (count, last, connection.ReportsDropped));

        var allocated = Allocations.Measure(() =>
        {
            for (var i = 0; i < 100; i++) connection.SendFromDevice(0, [1, 2, 3, 4]);
            platform.RunPending();
        });
        Assert.Equal(0, allocated);
    }

    [Fact]
    public void Unplugged_the_app_has_the_last_reports_then_is_told_once_and_a_disposed_connection_tells_nothing()
    {
        var platform = HidPlatform();
        var log = new List<string>();
        var connection = OpenPad(platform, report => log.Add($"report {report.Id}"), c => log.Add($"ended open={c.IsOpen} {c.Error}"));
        connection.SendFromDevice(5, [1]);
        platform.Hid!.Disconnect(s_pad);
        connection.SendFromDevice(6, [1]);
        platform.RunPending();
        Assert.Equal(["report 5", "ended open=False The device “Macro pad” is no longer connected."], log);
        Assert.Empty(platform.Hid.Connections);
        Assert.Throws<ObjectDisposedException>(() => { _ = connection.SendReportAsync(0, [1]); });
        connection.Dispose();

        log.Clear();
        connection = OpenPad(platform, report => log.Add("report"), _ => log.Add("ended"));
        connection.SendFromDevice(0, [1]);
        connection.Dispose();
        platform.Hid.Disconnect(s_pad);
        platform.RunPending();
        Assert.Empty(log);
        Assert.Null(connection.Error);
    }

    [Fact]
    public void A_handler_that_fails_doesnt_lose_the_reports_after_it()
    {
        var platform = HidPlatform();
        var count = 0;
        using var connection = OpenPad(platform, _ =>
        {
            if (++count == 1) throw new InvalidOperationException("The app's bug.");
        });
        connection.SendFromDevice(0, [1]);
        connection.SendFromDevice(0, [2]);
        Assert.Throws<InvalidOperationException>(() => platform.RunPending());
        platform.RunPending();
        Assert.Equal(2, count);
    }

    [Fact]
    public void Keyboards_and_security_keys_are_listed_and_not_opened()
    {
        var platform = HidPlatform();
        var keyboard = s_pad with { Id = "keys", Usages = [new HidUsage(0xFF00, 1), new HidUsage(HidUsage.GenericDesktopPage, 6)] };
        platform.Hid!.Connect(keyboard);
        platform.Hid.Connect(s_pad with { Id = "key", Usages = [new HidUsage(HidUsage.FidoPage, 1)] });
        platform.Hid.Connect(s_pad);
        platform.RunPending();
        Assert.Equal([true, true, false], platform.Hid.Devices.Select(static d => d.IsProtected));
        Assert.Throws<UnauthorizedAccessException>(() => Answer(platform, platform.Hid.OpenAsync(keyboard, static _ => { })));
        // Nor by a record that says it is something else.
        Assert.Throws<UnauthorizedAccessException>(() => Answer(platform, platform.Hid.OpenAsync(keyboard with { Usages = [] }, static _ => { })));
        Assert.Throws<IOException>(() => Answer(platform, platform.Hid.OpenAsync(s_pad with { Id = "gone" }, static _ => { })));
        platform.Hid.Refuses = static _ => new IOException("In use.");
        Assert.Throws<IOException>(() => Answer(platform, platform.Hid.OpenAsync(s_pad, static _ => { })));
    }

    [Fact]
    public void What_the_app_left_open_is_let_go_with_the_run()
    {
        var platform = HidPlatform();
        var ended = 0;
        var connection = OpenPad(platform, static _ => { }, _ => ended++);
        platform.Exit();
        Assert.False(connection.IsOpen);
        Assert.Equal(0, ended);
    }
}

using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Threading.Channels;
using Cis.Interop.Windows;
using Cis.Threading;

namespace Cis.Platform.Windows.Tests;

/// <summary>
/// The HID interfaces Windows lists on this machine, and that a keyboard or pointer among them isn't opened. One that is
/// neither, where there is one, is opened to read and closed again, nothing sent to it.
/// </summary>
public class HidTests
{
    [Fact]
    public unsafe void The_structures_are_as_long_as_the_headers_say()
    {
        Assert.Equal(64, sizeof(HidpCaps));
        Assert.Equal(12, sizeof(HiddAttributes));
        Assert.Equal(416, sizeof(CfgMgr32.NotifyFilter));
        Assert.Equal(16, (int)Marshal.OffsetOf<CfgMgr32.NotifyFilter>(nameof(CfgMgr32.NotifyFilter.InterfaceClass)));
        Assert.Equal(32, sizeof(Kernel32.Overlapped));
    }

    [Fact]
    public void The_machines_devices_are_listed_and_only_unprotected_ones_open()
    {
        using var wake = new AutoResetEvent(false);
        var dispatcher = new Dispatcher(() => wake.Set());
        using var hid = new WinHid(dispatcher);
        var devices = hid.Devices;
        Assert.Equal(devices.Count, devices.Select(static d => d.Id).Distinct().Count());
        foreach (var device in devices)
        {
            Assert.Single(device.Usages);
            TestContext.Current.TestOutputHelper?.WriteLine($"{device} usages {string.Join(' ', device.Usages)} protected {device.IsProtected}");
            var opening = hid.OpenAsync(device with { Usages = [] }, static _ => { });
            var until = DateTime.UtcNow.AddSeconds(10);
            while (!opening.IsCompleted && DateTime.UtcNow < until)
            {
                dispatcher.RunPending();
                wake.WaitOne(20);
            }
            Assert.True(opening.IsCompleted, $"{device.Name} neither opened nor refused.");
            if (device.IsProtected)
            {
                Assert.IsType<UnauthorizedAccessException>(opening.Exception!.InnerException);
            }
            else if (opening.IsCompletedSuccessfully)
            {
                // Ends though the device sends nothing.
                Close(opening);
                TestContext.Current.TestOutputHelper?.WriteLine("  opened and closed");
            }
            else
            {
                TestContext.Current.TestOutputHelper?.WriteLine($"  {opening.Exception!.InnerException!.Message}");
                Assert.True(opening.Exception!.InnerException is IOException or UnauthorizedAccessException);
            }
        }
        var gone = new HidDevice(@"\\?\hid#none", 1, 2, "Gone");
        Assert.IsType<IOException>(hid.OpenAsync(gone, static _ => { }).Exception!.InnerException);
    }

    [Fact]
    public async Task Reports_go_both_ways_until_the_other_end_goes_away()
    {
        // A pipe in a device's place: read and written by the same calls, a message for each report.
        var name = $"cis-hid-{Guid.NewGuid():N}";
        using var other = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Message, PipeOptions.Asynchronous);
        var device = new HidDevice($@"\\.\pipe\{name}", 1, 2, "Pad") { MaxInputReport = 4, MaxOutputReport = 3 };
        var handle = WinHidConnection.OpenPath(device);
        var cancel = TestContext.Current.CancellationToken;
        await other.WaitForConnectionAsync(cancel);

        var log = Channel.CreateUnbounded<string>();
        var dispatcher = Channel.CreateUnbounded<bool>();
        var ui = new Thread(() =>
        {
            var work = new Dispatcher(() => dispatcher.Writer.TryWrite(true));
            var connection = new WinHidConnection(device, handle, work, report => log.Writer.TryWrite($"{report.Id}:{Convert.ToHexString(report.Data)}"),
                c => log.Writer.TryWrite($"ended {c.Error}"), _ => log.Writer.TryWrite("closed"));
            // Padded to the length Windows takes, its number first.
            _ = connection.SendReportAsync(7, [1, 2]);
            while (connection.IsOpen)
            {
                work.RunPending();
                Thread.Sleep(5);
            }
        })
        { IsBackground = true };
        ui.Start();

        var buffer = new byte[16];
        Assert.Equal(4, await other.ReadAsync(buffer, cancel));
        Assert.Equal([7, 1, 2, 0], buffer[..4]);
        await other.WriteAsync(new byte[] { 3, 10, 20, 30, 40 }, cancel);
        await other.WriteAsync(new byte[] { 4, 50, 60, 70, 80 }, cancel);
        Assert.Equal("3:0A141E28", await log.Reader.ReadAsync(cancel));
        Assert.Equal("4:323C4650", await log.Reader.ReadAsync(cancel));
        other.Disconnect();
        Assert.Equal("closed", await log.Reader.ReadAsync(cancel));
        Assert.Equal("ended “Pad” is no longer connected.", await log.Reader.ReadAsync(cancel));
        ui.Join();
    }

    private static void Close(Task<HidConnection> opened)
    {
        opened.Result.Dispose();
        Assert.False(opened.Result.IsOpen);
    }
}

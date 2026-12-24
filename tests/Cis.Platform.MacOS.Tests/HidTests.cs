using Cis.Threading;

namespace Cis.Platform.MacOS.Tests;

/// <summary>
/// The devices IOKit lists on this machine. None is opened: opening one may have macOS ask the user for Input
/// Monitoring, so that reports go both ways is checked by hand with a device made for it.
/// </summary>
public class HidTests
{
    [Fact]
    public void The_machines_devices_are_listed_and_its_keyboards_stay_closed()
    {
        var dispatcher = new Dispatcher(() => { });
        using var hid = new MacHid(dispatcher);
        var devices = hid.Devices;
        Assert.Equal(devices.Count, devices.Select(static d => d.Id).Distinct().Count());
        foreach (var device in devices)
        {
            Assert.InRange(device.MaxInputReport, 0, ushort.MaxValue);
            Assert.DoesNotContain('\0', device.Name);
            TestContext.Current.TestOutputHelper?.WriteLine($"{device} usages {string.Join(' ', device.Usages)} protected {device.IsProtected}");
        }
        Assert.Same(devices, hid.Devices);
        foreach (var device in devices.Where(static d => d.IsProtected))
        {
            // Nor when the app's record says that it is something else.
            Assert.IsType<UnauthorizedAccessException>(hid.OpenAsync(device, static _ => { }).Exception!.InnerException);
            Assert.IsType<UnauthorizedAccessException>(hid.OpenAsync(device with { Usages = [] }, static _ => { }).Exception!.InnerException);
        }
        var gone = new HidDevice("0", 1, 2, "Gone");
        Assert.IsType<IOException>(hid.OpenAsync(gone, static _ => { }).Exception!.InnerException);
    }
}

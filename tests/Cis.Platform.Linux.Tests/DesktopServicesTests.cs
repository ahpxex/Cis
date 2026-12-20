using Cis.Interop.Linux;
using Cis.Interop.Linux.Tests;

namespace Cis.Platform.Linux.Tests;

/// <summary>What the session bus offers (<see cref="DesktopServices.ProbeAsync"/>), read from a private bus.</summary>
public class DesktopServicesTests
{
    [Fact]
    public async Task An_empty_bus_offers_nothing()
    {
        using var desktop = await DesktopFixture.StartAsync();
        var services = await (await desktop.HostAsync()).ServicesAsync();
        Assert.Equal(DesktopServices.None, services);
        Assert.Empty(desktop.Logged);
    }

    [Fact]
    public async Task The_portals_interfaces_are_read_with_their_versions_and_the_services_by_their_names()
    {
        using var desktop = await DesktopFixture.StartAsync();
        using var portal = await FakeDesktopPortal.StartAsync(desktop.Bus,
            new FakePortalInterface(PortalInterfaces.FileChooser, 4, new FakePortalMethod("OpenFile", "ssa{sv}")),
            new FakePortalInterface(PortalInterfaces.Inhibit, 3, new FakePortalMethod("Inhibit", "sua{sv}")),
            new FakePortalInterface(PortalInterfaces.Print, 2, new FakePortalMethod("Print", "ssha{sv}")));
        using var secrets = await FakeSecretService.StartAsync(desktop.Bus);
        using var screenSaver = await FakeService.StartAsync(desktop.Bus, FreedesktopNames.ScreenSaver, FreedesktopNames.ScreenSaverPath,
            new DBusInterfaceInfo(FreedesktopNames.ScreenSaver, []));
        var services = await (await desktop.HostAsync()).ServicesAsync();
        Assert.Equal(new DesktopServices
        {
            FileChooser = 4,
            Inhibit = 3,
            Print = 2,
            HasSecretService = true,
            HasScreenSaver = true,
        }, services);
        Assert.Empty(desktop.Logged);
    }
}

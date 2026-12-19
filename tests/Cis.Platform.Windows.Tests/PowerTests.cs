using static Cis.Interop.Windows.Kernel32;

namespace Cis.Platform.Windows.Tests;

/// <summary>The power as Windows' status reads (<see cref="WinPower.StateOf"/>), for each kind of computer.</summary>
public sealed class PowerTests
{
    private static PowerState Of(byte line, byte flags, byte percent) =>
        WinPower.StateOf(new SYSTEM_POWER_STATUS { ACLineStatus = line, BatteryFlag = flags, BatteryLifePercent = percent });

    [Fact]
    public void A_computer_without_a_battery_runs_on_the_mains()
    {
        Assert.Equal(new PowerState(PowerSource.External, null, false), Of(AC_LINE_ONLINE, BATTERY_FLAG_NO_BATTERY, BATTERY_PERCENTAGE_UNKNOWN));
        // Whatever the line says (a virtual machine's may say nothing).
        Assert.Equal(new PowerState(PowerSource.External, null, false), Of(255, BATTERY_FLAG_NO_BATTERY, BATTERY_PERCENTAGE_UNKNOWN));
    }

    [Fact]
    public void A_laptop_says_which_and_how_charged()
    {
        Assert.Equal(new PowerState(PowerSource.Battery, 0.42, false), Of(AC_LINE_OFFLINE, 0, 42));
        Assert.Equal(new PowerState(PowerSource.External, 0.9, true), Of(AC_LINE_ONLINE, BATTERY_FLAG_CHARGING, 90));
        Assert.Equal(new PowerState(PowerSource.External, 1, false), Of(AC_LINE_ONLINE, 1, 100));
    }

    [Fact]
    public void What_Windows_doesnt_know_isnt_said()
    {
        Assert.Equal(new PowerState(PowerSource.Unknown, null, false), Of(255, BATTERY_FLAG_UNKNOWN, BATTERY_PERCENTAGE_UNKNOWN));
        Assert.Equal(new PowerState(PowerSource.Battery, null, false), Of(AC_LINE_OFFLINE, 0, BATTERY_PERCENTAGE_UNKNOWN));
    }
}

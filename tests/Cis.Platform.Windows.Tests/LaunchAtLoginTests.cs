using Microsoft.Win32;

namespace Cis.Platform.Windows.Tests;

/// <summary>
/// Opening the app at login, against the registry itself but in keys of the tests' own under the user's (deleted
/// after), never the user's Run key: nothing is really opened at login.
/// </summary>
public sealed class LaunchAtLoginTests : IDisposable
{
    private const string Name = "Cis Example";
    private readonly string _root = $@"Software\Cis tests {Guid.NewGuid():N}";
    private readonly string _command = WinLaunchAtLogin.Command(@"C:\Program Files\Cis Example\Cis Example.exe");
    private readonly WinLaunchAtLogin _launch;

    public LaunchAtLoginTests()
    {
        _launch = new WinLaunchAtLogin(null, Name, _command, _root + @"\Run", _root + @"\Approved");
    }

    public void Dispose() => Registry.CurrentUser.DeleteSubKeyTree(_root, throwOnMissingSubKey: false);

    [Fact]
    public void Enabled_the_run_key_opens_the_app_and_disabled_it_no_longer_does()
    {
        Assert.Equal(LaunchAtLoginStatus.Off, _launch.Status);
        Assert.Equal(LaunchAtLoginStatus.On, _launch.Enable());
        Assert.Equal(_command, Read("Run"));
        Assert.Equal(LaunchAtLoginStatus.On, _launch.Enable());
        Assert.Equal(LaunchAtLoginStatus.Off, _launch.Disable());
        Assert.Null(Read("Run"));
        Assert.Equal(LaunchAtLoginStatus.Off, _launch.Disable());
    }

    [Fact]
    public void A_value_that_opens_another_copy_of_the_app_is_off_until_enabled_again()
    {
        Write("Run", WinLaunchAtLogin.Command(@"D:\Old\Cis Example.exe"));
        Assert.Equal(LaunchAtLoginStatus.Off, _launch.Status);
        Assert.Equal(LaunchAtLoginStatus.On, _launch.Enable());
        Assert.Equal(_command, Read("Run"));
        // The path compared as Windows compares paths: without regard to case.
        Write("Run", _command.ToUpperInvariant());
        Assert.Equal(LaunchAtLoginStatus.On, _launch.Status);
    }

    [Fact]
    public void Turned_off_by_the_user_it_needs_approval_and_asking_again_doesnt_turn_it_on()
    {
        _ = _launch.Enable();
        using (var approved = Registry.CurrentUser.CreateSubKey(_root + @"\Approved"))
        {
            approved.SetValue(Name, new byte[] { 3, 0, 0, 0, 0x10, 0x20, 0x30, 0x40, 0x50, 0x60, 0x70, 0x01 }, RegistryValueKind.Binary);
        }
        Assert.Equal(LaunchAtLoginStatus.NeedsApproval, _launch.Status);
        Assert.Equal(LaunchAtLoginStatus.NeedsApproval, _launch.Enable());
        using (var approved = Registry.CurrentUser.OpenSubKey(_root + @"\Approved", writable: true)!)
        {
            Assert.Equal(3, ((byte[])approved.GetValue(Name)!)[0]);
            // Turned back on by the user.
            approved.SetValue(Name, new byte[] { 2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }, RegistryValueKind.Binary);
        }
        Assert.Equal(LaunchAtLoginStatus.On, _launch.Status);
    }

    [Fact]
    public void The_command_quotes_the_path_as_Windows_splits_one_at_its_spaces()
    {
        Assert.Equal("\"C:\\Program Files\\Cis Example\\Cis Example.exe\"", _command);
    }

    private string? Read(string key)
    {
        using var opened = Registry.CurrentUser.OpenSubKey(_root + "\\" + key);
        return opened?.GetValue(Name) as string;
    }

    private void Write(string key, string command)
    {
        using var opened = Registry.CurrentUser.CreateSubKey(_root + "\\" + key);
        opened.SetValue(Name, command, RegistryValueKind.String);
    }
}

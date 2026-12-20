using Cis.Interop.Linux;
using Cis.Interop.Linux.Tests;

namespace Cis.Platform.Linux.Tests;

/// <summary>Opening the app at login (<see cref="LinuxLaunchAtLogin"/>): an autostart entry in a folder of the tests' own, or a portal of theirs.</summary>
public sealed class LaunchAtLoginTests : IDisposable
{
    private const string Id = "io.example.Tests";
    private readonly string _root = Directory.CreateTempSubdirectory("cis-autostart-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string Folder => Path.Join(_root, "config", "autostart");

    private string Executable => Path.Join(_root, "My App", "bin", "my-app");

    private LinuxLaunchAtLogin Of(DesktopHost host, string? executable = null) => new(host, executable ?? Executable, Folder, Id, "My App", opener: null);

    [Fact]
    public async Task Enabling_writes_an_entry_that_runs_the_executable_and_disabling_deletes_it()
    {
        using var desktop = await DesktopFixture.StartAsync();
        var login = Of(await desktop.HostAsync());
        Assert.Equal(LaunchAtLoginStatus.Off, await desktop.Ui.Run(() => login.Status));
        Assert.Equal(LaunchAtLoginStatus.On, await desktop.Ui.Run(login.Enable));
        Assert.Equal(LaunchAtLoginStatus.On, await desktop.Ui.Run(() => login.Status));
        Assert.Equal(Path.Join(Folder, Id + ".desktop"), login.EntryPath);
        var text = File.ReadAllText(login.EntryPath);
        Assert.Equal($"[Desktop Entry]\nType=Application\nName=My App\nExec=\"{Executable}\"\nX-GNOME-Autostart-enabled=true\n", text);
        // Enabling again leaves it.
        Assert.Equal(LaunchAtLoginStatus.On, await desktop.Ui.Run(login.Enable));
        Assert.False(File.Exists(login.EntryPath + ".cis-new"));

        Assert.Equal(LaunchAtLoginStatus.Off, await desktop.Ui.Run(login.Disable));
        Assert.False(File.Exists(login.EntryPath));
        Assert.Equal(LaunchAtLoginStatus.Off, await desktop.Ui.Run(() => login.Status));
        Assert.Equal(LaunchAtLoginStatus.Off, await desktop.Ui.Run(login.Disable));
    }

    [Theory]
    [InlineData("Hidden=true")]
    [InlineData("X-GNOME-Autostart-enabled=false")]
    public async Task An_entry_the_user_turned_off_needs_approval_and_enabling_leaves_it_so(string off)
    {
        using var desktop = await DesktopFixture.StartAsync();
        var login = Of(await desktop.HostAsync());
        Directory.CreateDirectory(Folder);
        var entry = $"# Kept by the desktop's settings\n[Desktop Entry]\nType=Application\nExec={LinuxLaunchAtLogin.EscapeValue(LinuxLaunchAtLogin.QuoteArgument(Executable))} --hidden\n{off}\n";
        File.WriteAllText(login.EntryPath, entry);
        Assert.Equal(LaunchAtLoginStatus.NeedsApproval, await desktop.Ui.Run(() => login.Status));
        Assert.Equal(LaunchAtLoginStatus.NeedsApproval, await desktop.Ui.Run(login.Enable));
        Assert.Equal(entry, File.ReadAllText(login.EntryPath));
        Assert.Equal(LaunchAtLoginStatus.Off, await desktop.Ui.Run(login.Disable));
        Assert.False(File.Exists(login.EntryPath));
    }

    [Fact]
    public async Task Another_copys_entry_is_off_for_this_one_and_kept_by_disabling()
    {
        using var desktop = await DesktopFixture.StartAsync();
        var host = await desktop.HostAsync();
        var other = Of(host, Path.Join(_root, "elsewhere", "my-app"));
        var login = Of(host);
        Assert.Equal(LaunchAtLoginStatus.On, await desktop.Ui.Run(other.Enable));
        Assert.Equal(LaunchAtLoginStatus.Off, await desktop.Ui.Run(() => login.Status));
        Assert.Equal(LaunchAtLoginStatus.Off, await desktop.Ui.Run(login.Disable));
        Assert.Equal(LaunchAtLoginStatus.On, await desktop.Ui.Run(() => other.Status));
        // Enabling makes it this copy's.
        Assert.Equal(LaunchAtLoginStatus.On, await desktop.Ui.Run(login.Enable));
        Assert.Equal(LaunchAtLoginStatus.Off, await desktop.Ui.Run(() => other.Status));
    }

    [Theory]
    [InlineData("/usr/bin/app", "/usr/bin/app")]
    [InlineData("/opt/My App/app", "\"/opt/My App/app\"")]
    [InlineData("/opt/a\"b$c`d\\e/app", "\"/opt/a\\\"b\\$c\\`d\\\\e/app\"")]
    [InlineData("/opt/100%/app", "\"/opt/100%%/app\"")]
    [InlineData("", "\"\"")]
    public void Arguments_are_quoted_as_the_exec_key_has_it_and_read_back(string argument, string quoted)
    {
        Assert.Equal(quoted, LinuxLaunchAtLogin.QuoteArgument(argument));
        var exec = LinuxLaunchAtLogin.EscapeValue(LinuxLaunchAtLogin.QuoteArgument(argument) + " %U");
        Assert.Equal(new[] { argument, "%U" }, LinuxLaunchAtLogin.ParseExec(LinuxLaunchAtLogin.UnescapeValue(exec)));
    }

    [Fact]
    public void Values_are_escaped_and_read_back()
    {
        const string Value = "a\\b\nc\td\re";
        Assert.Equal("a\\\\b\\nc\\td\\re", LinuxLaunchAtLogin.EscapeValue(Value));
        Assert.Equal(Value, LinuxLaunchAtLogin.UnescapeValue(LinuxLaunchAtLogin.EscapeValue(Value)));
        Assert.Equal("a b", LinuxLaunchAtLogin.UnescapeValue("a\\sb"));
    }

    [Fact]
    public async Task In_a_sandbox_the_portal_asks_the_user_and_the_answer_is_kept()
    {
        using var desktop = await DesktopFixture.StartAsync();
        using var portal = await FakeDesktopPortal.StartAsync(desktop.Bus, new FakePortalInterface(PortalInterfaces.Background, 1, new FakePortalMethod("RequestBackground", "sa{sv}")));
        var login = Of(await desktop.HostAsync(sandboxed: true));
        Assert.Equal(LaunchAtLoginStatus.Off, await desktop.Ui.Run(() => login.Status));
        Assert.Equal(LaunchAtLoginStatus.NeedsApproval, await desktop.Ui.Run(login.Enable));
        var call = await portal.NextCallAsync();
        Assert.Equal("RequestBackground", call.Method);
        Assert.Equal("wayland:test-window", call.Arguments[0].AsString());
        Assert.True(call.Options["autostart"].AsBoolean());
        Assert.Equal(Executable, call.Options["commandline"][0].AsString());
        Assert.Equal("Open My App at login", call.Options["reason"].AsString());
        Assert.Equal(LaunchAtLoginStatus.NeedsApproval, await desktop.Ui.Run(() => login.Status));
        // Outside the sandbox the portal writes the entry; the app writes none of its own.
        Assert.False(File.Exists(login.EntryPath));

        portal.Respond(call, 0, KeyValuePair.Create("background", DBusValue.Boolean(true)), KeyValuePair.Create("autostart", DBusValue.Boolean(true)));
        var deadline = DateTime.UtcNow + Waits.Timeout;
        while (await desktop.Ui.Run(() => login.Status) != LaunchAtLoginStatus.On)
        {
            Assert.True(DateTime.UtcNow < deadline, "The portal's answer wasn't kept.");
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }

        Assert.Equal(LaunchAtLoginStatus.Off, await desktop.Ui.Run(login.Disable));
        var stop = await portal.NextCallAsync();
        Assert.False(stop.Options["autostart"].AsBoolean());
        Assert.Equal(LaunchAtLoginStatus.Off, await desktop.Ui.Run(() => login.Status));
    }

    [Fact]
    public async Task In_a_sandbox_without_the_background_portal_enabling_fails()
    {
        using var desktop = await DesktopFixture.StartAsync();
        var login = Of(await desktop.HostAsync(sandboxed: true));
        await Assert.ThrowsAsync<InvalidOperationException>(() => desktop.Ui.Run(login.Enable));
    }
}

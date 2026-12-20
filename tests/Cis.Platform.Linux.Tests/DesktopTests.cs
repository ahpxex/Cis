namespace Cis.Platform.Linux.Tests;

/// <summary>What an app's entry point reads of Linux outside a run: the app's identity, where its logs go, crash logs and activation.</summary>
public class DesktopTests
{
    [Fact]
    public void Logs_are_kept_in_the_users_state_folder()
    {
        Assert.Equal("/home/u/.local/state/Cis Books/logs", LinuxPlatform.LogsFolder("Cis Books", State(null)));
        Assert.Equal("/var/state/Cis Books/logs", LinuxPlatform.LogsFolder("Cis Books", State("/var/state")));
        // The specification ignores a relative path, and an empty one.
        Assert.Equal("/home/u/.local/state/App/logs", LinuxPlatform.LogsFolder("App", State("state")));
        Assert.Equal("/home/u/.local/state/App/logs", LinuxPlatform.LogsFolder("App", State("")));
        // A name is one folder's.
        Assert.Equal("a-b", LinuxPlatform.FolderName("a/b"));
        Assert.Equal("App", LinuxPlatform.FolderName(".."));
        Assert.Equal("App", LinuxPlatform.FolderName("  "));
        Assert.EndsWith("/Cis Todo/logs", LinuxPlatform.LogsFolder("Cis Todo"), StringComparison.Ordinal);
        Assert.Throws<ArgumentException>(() => LinuxPlatform.LogsFolder(""));

        static XdgDirectories State(string? stateHome) => new(name => name == "XDG_STATE_HOME" ? stateHome : null, "/home/u");
    }

    [Fact]
    public void The_app_is_named_by_its_process()
    {
        var identity = LinuxPlatform.Identity;
        // Run by the dotnet host or by its own launcher, the test assembly's name either way.
        Assert.Equal(AppDomain.CurrentDomain.FriendlyName, identity.Name);
        Assert.Null(identity.Version);
        Assert.Null(identity.Identifier);
    }

    [Fact]
    public void There_are_no_crash_logs_to_find_and_activation_has_nothing_to_wait_for()
    {
        Assert.Null(LinuxPlatform.FindCrashLog("dotnet", DateTimeOffset.UtcNow.AddHours(-1)));
        Assert.True(LinuxPlatform.ActivateProcess(Environment.ProcessId));
        Assert.Throws<ArgumentOutOfRangeException>(() => LinuxPlatform.ActivateProcess(0));
    }
}

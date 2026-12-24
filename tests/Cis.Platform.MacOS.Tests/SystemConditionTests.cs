using Cis.Interop.ObjC;

namespace Cis.Platform.MacOS.Tests;

/// <summary>What the Mac says of its condition, the user's languages, the app's folders, and what opens the app again.</summary>
public sealed class SystemConditionTests
{
    public SystemConditionTests() => Frameworks.EnsureAppKitLoaded();

    [Fact]
    public void The_thermal_state_is_one_macos_names()
    {
        using var pool = AutoreleasePool.Push();
        Assert.NotEqual(ThermalState.Unknown, MacPlatform.ReadCondition().Thermal);
    }

    [Fact]
    public void The_folders_are_the_apps_own_in_the_library()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var folders = MacPlatform.FoldersOf("Notes");
        Assert.Equal($"{home}/Library/Application Support/Notes", folders.Data);
        Assert.Equal($"{home}/Library/Caches/Notes", folders.Cache);
        Assert.Equal(folders.Data, folders.State);
        Assert.Equal($"{home}/Library/Logs/Notes", folders.Logs);
        // The user's own temporary folder, which nobody else reads or writes, not /tmp.
        var temporary = System.IO.Path.GetDirectoryName(folders.Temporary)!;
        Assert.Equal("Notes", System.IO.Path.GetFileName(folders.Temporary));
        Assert.Equal(UnixFileMode.None, File.GetUnixFileMode(temporary) & ~(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute));
        // A name is one folder, never a way out of it.
        Assert.Equal($"{home}/Library/Caches", System.IO.Path.GetDirectoryName(MacPlatform.FoldersOf("a/b").Cache));
    }

    [Fact]
    public void The_app_is_opened_again_as_its_bundle_its_executable_or_its_assembly_in_dotnet()
    {
        string[] commandLine = ["/apps/Notes.dll", "--old"];
        Assert.Equal(("/usr/bin/open", "-n|/apps/Notes.app"), Command("/apps/Notes.app", "/apps/Notes.app/Contents/MacOS/Notes"));
        Assert.Equal(("/usr/bin/open", "-n|/apps/Notes.app|--args|--new|a b"), Command("/apps/Notes.app", "/apps/Notes.app/Contents/MacOS/Notes", "--new", "a b"));
        // The old arguments aren't given again: the app says which it wants.
        Assert.Equal(("/apps/Notes", "--new"), Command(null, "/apps/Notes", "--new"));
        Assert.Equal(("/usr/local/bin/dotnet", "/apps/Notes.dll|--new"), Command(null, "/usr/local/bin/dotnet", "--new"));
        Assert.Null(Command(null, null).Program);

        (string? Program, string Arguments) Command(string? bundle, string? process, params string[] arguments)
        {
            var (program, all) = MacPlatform.RelaunchCommand(bundle, process, commandLine, arguments);
            return (program, string.Join("|", all));
        }
    }
}

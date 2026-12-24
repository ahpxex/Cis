namespace Cis.Platform.Windows.Tests;

/// <summary>The app's folders on Windows. The rest of the computer's condition needs the platform running: the window tests check it.</summary>
public sealed class SystemConditionTests
{
    [Fact]
    public void The_folders_are_the_apps_own_in_the_users_local_data()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var folders = WinPlatform.FoldersOf("Notes");
        Assert.Equal(System.IO.Path.Combine(local, "Notes"), folders.Data);
        Assert.Equal(System.IO.Path.Combine(local, "Notes", "Cache"), folders.Cache);
        Assert.Equal(folders.Data, folders.State);
        Assert.StartsWith(folders.Data, folders.Logs, StringComparison.Ordinal);
        Assert.Equal(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "Notes"), folders.Temporary);
        // A name is one folder, never a way out of it.
        Assert.Equal(local, System.IO.Path.GetDirectoryName(WinPlatform.FoldersOf(@"a\b").Data));
    }
}

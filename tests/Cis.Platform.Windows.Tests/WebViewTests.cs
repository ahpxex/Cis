using Cis.Interop.Windows;
using Microsoft.Win32;

namespace Cis.Platform.Windows.Tests;

/// <summary>What the web views work out themselves; what WebView2 does with them, <c>WebPages</c> of the window tests checks.</summary>
public sealed class WebViewTests : IDisposable
{
    private readonly string _root = $@"Software\Cis Tests\{Guid.NewGuid():N}";
    private readonly DirectoryInfo _programs = Directory.CreateTempSubdirectory("cis-webview-tests-");

    public void Dispose()
    {
        Registry.CurrentUser.DeleteSubKeyTree(_root, throwOnMissingSubKey: false);
        _programs.Delete(recursive: true);
    }

    private WinWebViews.Runtime? Find()
    {
        using var root = Registry.CurrentUser.CreateSubKey(_root);
        return WinWebViews.FindRuntime(root, _programs.FullName);
    }

    private void Register(string? version, string? location = null)
    {
        using var client = Registry.CurrentUser.CreateSubKey($@"{_root}\SOFTWARE\Microsoft\EdgeUpdate\Clients\{WebView2.RuntimeClientId}");
        if (version is not null) client.SetValue("pv", version);
        if (location is not null) client.SetValue("location", location);
    }

    private static string Install(string folder, string version)
    {
        var architecture = System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture == System.Runtime.InteropServices.Architecture.Arm64 ? "arm64" : "x64";
        var library = System.IO.Path.Combine(folder, version, "EBWebView", architecture, "EmbeddedBrowserWebView.dll");
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(library)!);
        File.WriteAllBytes(library, []);
        return library;
    }

    [Fact]
    public void The_runtime_is_found_as_the_updater_says_it_is_installed()
    {
        Assert.Null(Find());
        Register("120.0.2210.91");
        // Its key left behind by one that is gone.
        Assert.Null(Find());
        var library = Install(System.IO.Path.Combine(_programs.FullName, "Microsoft", "EdgeWebView", "Application"), "120.0.2210.91");
        Assert.Equal(new WinWebViews.Runtime("120.0.2210.91", library), Find());

        var elsewhere = System.IO.Path.Combine(_programs.FullName, "Elsewhere");
        Register("121.0.1.2", elsewhere);
        library = Install(elsewhere, "121.0.1.2");
        Assert.Equal(new WinWebViews.Runtime("121.0.1.2", library), Find());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("0.0.0.0")]
    [InlineData(@"..\..\evil")]
    public void One_taken_out_or_misnamed_is_none(string? version)
    {
        Register(version);
        Assert.Null(Find());
    }

    [Fact]
    public void A_private_profile_has_a_name_of_its_own_and_its_folder_goes_once_no_view_has_it()
    {
        using var held = new PrivateProfile();
        string left;
        using (var closed = new PrivateProfile()) left = closed.Name;
        Assert.NotEqual(held.Name, left);

        // As the engine names them, and one that isn't a private view's.
        string FolderOf(string name) => System.IO.Path.Combine(_programs.FullName, "WV2Profile_" + name.ToLowerInvariant());
        foreach (var folder in (string[])[FolderOf(held.Name), FolderOf(left), FolderOf("private-someone"), System.IO.Path.Combine(_programs.FullName, "Default")])
        {
            Directory.CreateDirectory(folder);
            File.WriteAllText(System.IO.Path.Combine(folder, "Preferences"), "{}");
        }
        PrivateProfile.DeleteLeft(_programs.FullName);
        Assert.True(Directory.Exists(FolderOf(held.Name)));
        Assert.False(Directory.Exists(FolderOf(left)));
        Assert.True(Directory.Exists(FolderOf("private-someone")));
        Assert.True(Directory.Exists(System.IO.Path.Combine(_programs.FullName, "Default")));
        // A folder that isn't there yet is nothing to delete from.
        PrivateProfile.DeleteLeft(System.IO.Path.Combine(_programs.FullName, "missing"));
    }

    [Theory]
    [InlineData(Key.A, "a", "a", "KeyA")]
    [InlineData(Key.A, null, "a", "KeyA")]
    [InlineData(Key.Digit1, "!", "!", "Digit1")]
    [InlineData(Key.Enter, null, "Enter", "Enter")]
    [InlineData(Key.ShiftLeft, null, "Shift", "ShiftLeft")]
    [InlineData(Key.ArrowLeft, null, "ArrowLeft", "ArrowLeft")]
    [InlineData(Key.F5, null, "F5", "F5")]
    [InlineData(Key.Space, " ", " ", "Space")]
    public void Automations_keys_are_named_as_a_page_reads_them(Key key, string? text, string name, string code)
    {
        Assert.Equal(name, WinWebView.NameOf(key, text));
        Assert.Equal(code, WinWebView.CodeOf(key));
    }
}

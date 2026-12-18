using Microsoft.Win32;

namespace Cis.Platform.Windows.Tests;

/// <summary>
/// The app's URL schemes, against the registry itself but in a key of the tests' own under the user's (deleted after)
/// standing for the user's classes, never those: no scheme is really registered.
/// </summary>
public sealed class UrlSchemeTests : IDisposable
{
    private const string App = "Cis Example";
    private const string Executable = @"C:\Program Files\Cis Example\Cis Example.exe";
    private readonly string _classes = $@"Software\Cis tests {Guid.NewGuid():N}";

    public void Dispose() => Registry.CurrentUser.DeleteSubKeyTree(_classes, throwOnMissingSubKey: false);

    [Fact]
    public void The_declared_schemes_are_read_from_the_runtime_option_in_lower_case_each_once()
    {
        Assert.Equal(["cis-todo", "x.y+z"], WinUrlSchemes.Declared(name => name == "Cis.UrlSchemes" ? " Cis-Todo;x.y+z;;cis-todo;" : null));
        // Not schemes, and file, the system's own: left out.
        Assert.Equal(["ok"], WinUrlSchemes.Declared(_ => "1abc;a b;file;FILE;ok"));
        Assert.Empty(WinUrlSchemes.Declared(_ => null));
        Assert.Empty(WinUrlSchemes.Declared(_ => 5));
    }

    [Fact]
    public void Registering_makes_missing_keys_runs_the_executable_and_changes_nothing_when_they_already_do()
    {
        Assert.True(WinUrlSchemes.Register(["cis-example", "cis-other"], App, Executable, _classes));
        using (var key = Registry.CurrentUser.OpenSubKey($@"{_classes}\cis-example")!)
        {
            Assert.Equal("URL:Cis Example", key.GetValue(""));
            Assert.Equal("", key.GetValue("URL Protocol"));
            Assert.Equal(App, key.GetValue("CisApp"));
            Assert.Equal($"\"{Executable}\",0", key.OpenSubKey("DefaultIcon")!.GetValue(""));
            Assert.Equal($"\"{Executable}\" --cis-open-url \"%1\"", key.OpenSubKey(@"shell\open\command")!.GetValue(""));
        }
        Assert.Equal(["cis-example", "cis-other"], Served(["cis-example", "cis-other", "cis-missing"], Executable));
        Assert.False(WinUrlSchemes.Register(["cis-example", "cis-other"], App, Executable, _classes));
    }

    [Fact]
    public void A_key_the_app_made_follows_the_executable_and_one_another_program_holds_is_left_alone()
    {
        _ = WinUrlSchemes.Register(["cis-example"], App, @"D:\Old\Cis Example.exe", _classes);
        // Another program's: no CisApp value, or another app's.
        using (var key = Registry.CurrentUser.CreateSubKey($@"{_classes}\cis-taken\shell\open\command"))
            key.SetValue("", "\"C:\\Other\\other.exe\" \"%1\"");
        using (var key = Registry.CurrentUser.CreateSubKey($@"{_classes}\cis-another"))
            key.SetValue("CisApp", "Another App");

        Assert.Equal([], Served(["cis-example"], Executable));
        Assert.True(WinUrlSchemes.Register(["cis-example", "cis-taken", "cis-another"], App, Executable, _classes));
        Assert.Equal(["cis-example"], Served(["cis-example", "cis-taken", "cis-another"], Executable));
        Assert.Equal("\"C:\\Other\\other.exe\" \"%1\"", Command("cis-taken"));
        Assert.Null(Command("cis-another"));
        // The command compared as Windows compares paths: without regard to case.
        Assert.Equal(["cis-example"], Served(["cis-example"], Executable.ToUpperInvariant()));
        // Run by the dotnet host, no scheme is the app's.
        Assert.Empty(WinUrlSchemes.Served(["cis-example"], null, Command));
    }

    [Fact]
    public void Only_an_absolute_link_of_a_declared_scheme_not_a_files_is_one_the_app_opens()
    {
        string[] schemes = ["cis-example"];
        Assert.Equal(new Uri("cis-example://show/today"), WinUrlSchemes.LinkOf("CIS-EXAMPLE://show/today", schemes));
        // A quotation mark in the host makes no URL at all; in the path, it is the path's (escaped, as untrusted input).
        Assert.Null(WinUrlSchemes.LinkOf("cis-example://x\" --data \"\\\\host\\share", schemes));
        Assert.Equal("/x%22%20--data", WinUrlSchemes.LinkOf("cis-example:///x\" --data", schemes)!.AbsolutePath);
        Assert.Null(WinUrlSchemes.LinkOf("https://example.org/", schemes));
        Assert.Null(WinUrlSchemes.LinkOf("show/today", schemes));
        Assert.Null(WinUrlSchemes.LinkOf("file:///C:/x.txt", ["file"]));
        Assert.Null(WinUrlSchemes.LinkOf("", schemes));
    }

    private IReadOnlyList<string> Served(IReadOnlyList<string> declared, string executable) => WinUrlSchemes.Served(declared, executable, Command);

    private string? Command(string scheme)
    {
        using var key = Registry.CurrentUser.OpenSubKey($@"{_classes}\{scheme}\shell\open\command");
        return key?.GetValue("") as string;
    }
}

using Microsoft.Win32;

namespace Cis.Platform.Windows.Tests;

/// <summary>
/// The app's URL schemes, against the registry itself but in a key of the tests' own under the user's (deleted after)
/// standing for the user's classes, never those: no scheme is really registered. The command lines are those the shell
/// starts: the command with the link put in its <c>%1</c> as text, as seen on Windows 11 (a probe program registered for a
/// throwaway scheme printed <c>GetCommandLineW</c> for each link given to <c>ShellExecuteEx</c>).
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

    [Theory]
    [InlineData("cis-example://show/today?list=Home")]
    [InlineData("cis-example://a b/c")]
    [InlineData("cis-example://x\" --data \"\\\\host\\share")]
    [InlineData("cis-example://x\\")]
    [InlineData("cis-example://x\\\" --evil")]
    [InlineData("cis-example:\"")]
    [InlineData("cis-example://ü/%41\t")]
    public void The_link_is_everything_after_the_switch_whatever_it_holds(string link)
    {
        // As the shell starts the command: the link put in for %1 as it is.
        var commandLine = WinUrlSchemes.Command(Executable).Replace("%1", link, StringComparison.Ordinal);
        Assert.True(WinUrlSchemes.IsSystemRun(commandLine));
        Assert.Equal(link, WinUrlSchemes.LinkInCommandLine(commandLine));
    }

    [Fact]
    public void A_command_line_is_a_system_runs_only_when_its_arguments_start_with_the_switch()
    {
        Assert.Equal("x://a", WinUrlSchemes.LinkInCommandLine("app.exe --cis-open-url \"x://a\"  "));
        Assert.Equal("x://a", WinUrlSchemes.LinkInCommandLine("\"C:\\A B\\app.exe\"\t--cis-open-url\t\"x://a\""));
        // The program's name holding the switch is still the program's.
        Assert.False(WinUrlSchemes.IsSystemRun("\"C:\\--cis-open-url x\\app.exe\" x://a"));
        Assert.False(WinUrlSchemes.IsSystemRun("app.exe x://a --cis-open-url \"x://b\""));
        Assert.False(WinUrlSchemes.IsSystemRun("app.exe --cis-open-urls \"x://b\""));
        Assert.False(WinUrlSchemes.IsSystemRun("app.exe"));
        Assert.False(WinUrlSchemes.IsSystemRun(""));
        // The switch, but no quoted link after it: the system's run, carrying none.
        Assert.True(WinUrlSchemes.IsSystemRun("app.exe --cis-open-url"));
        Assert.Null(WinUrlSchemes.LinkInCommandLine("app.exe --cis-open-url"));
        Assert.Null(WinUrlSchemes.LinkInCommandLine("app.exe --cis-open-url x://a"));
        Assert.Null(WinUrlSchemes.LinkInCommandLine("app.exe --cis-open-url \""));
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

    [Fact]
    public void Arguments_handed_over_are_a_system_runs_only_when_they_start_with_the_switch()
    {
        // This test process declares no scheme, so a system run's link is none the app opens.
        Assert.Null(WinPlatform.LinksIn(["cis-example://show/today"]));
        Assert.Null(WinPlatform.LinksIn([]));
        Assert.Empty(WinPlatform.LinksIn(["--cis-open-url", "cis-example://show/today"])!);
        Assert.Empty(WinPlatform.LinksIn(["--cis-open-url"])!);
        // The test host isn't started as a scheme's command.
        Assert.Null(WinPlatform.SystemRunArguments);
    }

    private IReadOnlyList<string> Served(IReadOnlyList<string> declared, string executable) => WinUrlSchemes.Served(declared, executable, Command);

    private string? Command(string scheme)
    {
        using var key = Registry.CurrentUser.OpenSubKey($@"{_classes}\{scheme}\shell\open\command");
        return key?.GetValue("") as string;
    }
}

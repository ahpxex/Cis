namespace Cis.Platform.Windows.Tests;

/// <summary>
/// Runs Windows starts to open the app's links and documents. The command lines are those the shell starts: the
/// command with the link or the path put in its <c>%1</c> as text, as seen on Windows 11 (a probe program registered for
/// a throwaway scheme printed <c>GetCommandLineW</c> for each link given to <c>ShellExecuteEx</c>).
/// </summary>
public sealed class SystemRunTests : IDisposable
{
    private const string Executable = @"C:\Program Files\Cis Example\Cis Example.exe";
    private readonly string _folder = Directory.CreateTempSubdirectory("cis-system-run-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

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
        Assert.Equal(("--cis-open-url", link), WinSystemRun.Read(commandLine));
    }

    [Fact]
    public void The_file_is_everything_after_its_switch()
    {
        var commandLine = WinDocumentTypes.Command(Executable).Replace("%1", @"C:\Users\someone\My Books\Walden.epub", StringComparison.Ordinal);
        Assert.Equal(("--cis-open-file", @"C:\Users\someone\My Books\Walden.epub"), WinSystemRun.Read(commandLine));
    }

    [Fact]
    public void A_command_line_is_a_system_runs_only_when_its_arguments_start_with_a_switch()
    {
        Assert.Equal(("--cis-open-url", "x://a"), WinSystemRun.Read("app.exe --cis-open-url \"x://a\"  "));
        Assert.Equal(("--cis-open-url", "x://a"), WinSystemRun.Read("\"C:\\A B\\app.exe\"\t--cis-open-url\t\"x://a\""));
        // The program's name holding the switch is still the program's.
        Assert.Null(WinSystemRun.Read("\"C:\\--cis-open-url x\\app.exe\" x://a"));
        Assert.Null(WinSystemRun.Read("app.exe x://a --cis-open-url \"x://b\""));
        Assert.Null(WinSystemRun.Read("app.exe --cis-open-urls \"x://b\""));
        Assert.Null(WinSystemRun.Read("app.exe"));
        Assert.Null(WinSystemRun.Read(""));
        // A switch, but nothing quoted after it: the system's run, opening nothing.
        Assert.Equal(("--cis-open-url", (string?)null), WinSystemRun.Read("app.exe --cis-open-url"));
        Assert.Equal(("--cis-open-file", (string?)null), WinSystemRun.Read("app.exe --cis-open-file x.epub"));
        Assert.Equal(("--cis-open-url", (string?)null), WinSystemRun.Read("app.exe --cis-open-url \""));
    }

    [Fact]
    public void Arguments_handed_over_are_a_system_runs_only_when_they_start_with_a_switch_and_open_what_is_there()
    {
        var book = System.IO.Path.Combine(_folder, "Walden.epub");
        File.WriteAllText(book, "");
        Assert.False(WinPlatform.OpenedBySystem(["cis-example://show/today"], out _, out _));
        Assert.False(WinPlatform.OpenedBySystem([book], out _, out _));
        Assert.False(WinPlatform.OpenedBySystem([], out _, out _));

        Assert.True(WinPlatform.OpenedBySystem(["--cis-open-file", book], out var files, out var links));
        Assert.Equal([book], files.Select(file => file.Path));
        Assert.Empty(links);
        // A file that isn't there, a folder, a relative path, or none: nothing.
        string[][] nothing = [["--cis-open-file", System.IO.Path.Combine(_folder, "Gone.epub")], ["--cis-open-file", _folder],
            ["--cis-open-file", "Walden.epub"], ["--cis-open-file"], ["--cis-open-file", book, "more"]];
        foreach (var arguments in nothing)
        {
            Assert.True(WinPlatform.OpenedBySystem(arguments, out files, out links));
            Assert.Empty(files);
            Assert.Empty(links);
        }
        // This test process declares no scheme, so a system run's link is none the app opens.
        Assert.True(WinPlatform.OpenedBySystem(["--cis-open-url", "cis-example://show/today"], out files, out links));
        Assert.Empty(links);
        // The test host isn't started as a command of the app's.
        Assert.Null(WinPlatform.SystemRunArguments);
    }
}

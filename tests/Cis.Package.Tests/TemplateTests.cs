using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

namespace Cis.Package.Tests;

/// <summary>
/// The apps <c>dotnet new</c> makes from the packed Cis.Templates, built against the packed Cis with nothing else of the
/// repository, as someone who installed them does: they build, their tests pass, and one command makes the packages the
/// app is handed out as. The templates are installed in a folder of the test's own, not among the user's.
/// </summary>
public sealed class TemplateTests : IDisposable
{
    private readonly string _artifacts;

    // Outside the repository, whose build settings would otherwise be the new app's.
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("cis-templates-");

    public TemplateTests()
    {
        _artifacts = Path.GetFullPath(Path.Combine(Folder(), "..", "..", "artifacts"));
        // The packages restored for this project: Cis as it was packed last (ForgetPackedCis).
        File.WriteAllText(Path.Combine(_folder.FullName, "NuGet.config"), $"""
            <configuration>
              <packageSources>
                <clear />
                <add key="cis-packed" value="{Path.Combine(_artifacts, "package", "release")}" />
                <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
              </packageSources>
              <packageSourceMapping>
                <packageSource key="cis-packed"><package pattern="Cis" /><package pattern="Cis.UI.Testing.Xunit" /></packageSource>
                <packageSource key="nuget.org"><package pattern="*" /></packageSource>
              </packageSourceMapping>
              <config><add key="globalPackagesFolder" value="{Path.Combine(_artifacts, "package-tests", "packages")}" /></config>
            </configuration>
            """);
        var package = new DirectoryInfo(Path.Combine(_artifacts, "package", "release")).EnumerateFiles("Cis.Templates.*.nupkg").OrderBy(f => f.LastWriteTimeUtc).LastOrDefault()
            ?? throw new InvalidOperationException("Cis.Templates isn't packed: dotnet pack Cis.slnx -c Release.");
        _ = Dotnet(_folder.FullName, "new", "install", package.FullName, "--debug:custom-hive", Hive);
    }

    private string Hive => Path.Combine(_folder.FullName, "hive");

    private static string Folder([CallerFilePath] string path = "") => Path.GetDirectoryName(path)!;

    public void Dispose() => _folder.Delete(recursive: true);

    [Fact]
    public void An_app_with_tests_builds_and_its_tests_pass()
    {
        _ = Dotnet(_folder.FullName, "new", "cis-app-tests", "-n", "Ledger", "--identifier", "com.example.ledger", "--debug:custom-hive", Hive);
        var app = Path.Combine(_folder.FullName, "Ledger");
        Assert.Contains("<CisBundleIdentifier>com.example.ledger<", File.ReadAllText(Path.Combine(app, "Ledger", "Ledger.csproj")), StringComparison.Ordinal);

        _ = Dotnet(app, "test", "--minimum-expected-tests", "1");
    }

    [Fact]
    public void An_app_is_made_into_packages_by_one_command()
    {
        // A name with a blank, which its namespace can't have.
        _ = Dotnet(_folder.FullName, "new", "cis-app", "-n", "My Notes", "--debug:custom-hive", Hive);
        var app = Path.Combine(_folder.FullName, "My Notes");
        Assert.Contains("<CisBundleIdentifier>org.example.my-notes<", File.ReadAllText(Path.Combine(app, "My Notes.csproj")), StringComparison.Ordinal);

        // Without NativeAOT, whose toolchain a machine may not have; what Windows' installer needs it for is checked in
        // CI's windows-publish. AppImage is left out: its runtime is downloaded.
        var system = OperatingSystem.IsMacOS() ? "osx" : OperatingSystem.IsWindows() ? "win" : "linux";
        var architecture = RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "arm64" : "x64";
        _ = Dotnet(app, "publish", "-c", "Release", "-r", $"{system}-{architecture}", "--self-contained", "false", "-p:PublishAot=false", "-p:CisPackages=archive%3Bdmg%3Bdeb%3Brpm");

        var packages = Directory.EnumerateDirectories(Path.Combine(app, "bin"), "packages", SearchOption.AllDirectories).Single();
        string[] expected = system switch
        {
            "osx" => [$"My-Notes-0.1.0-{architecture}.dmg", $"My-Notes-0.1.0-macos-{architecture}.zip"],
            "win" => [$"My-Notes-0.1.0-windows-{architecture}.zip"],
            _ =>
            [
                $"My-Notes-0.1.0-linux-{architecture}.tar.gz", $"my-notes-0.1.0-1.{(architecture == "arm64" ? "aarch64" : "x86_64")}.rpm",
                $"my-notes_0.1.0_{(architecture == "arm64" ? "arm64" : "amd64")}.deb",
            ],
        };
        Assert.Equal(expected, Directory.EnumerateFiles(packages).Select(Path.GetFileName).Order(StringComparer.Ordinal));
    }

    /// <summary>Runs dotnet in a folder; its output. A failure throws with it.</summary>
    private static string Dotnet(string folder, params string[] arguments)
    {
        var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet", arguments)
        {
            WorkingDirectory = folder,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        // This test's own run tells the programs it starts about itself: the build must start afresh.
        foreach (var name in start.Environment.Keys.Where(k => k.StartsWith("MSBUILD", StringComparison.OrdinalIgnoreCase) || k.StartsWith("TESTINGPLATFORM", StringComparison.OrdinalIgnoreCase)).ToList()) start.Environment.Remove(name);
        start.Environment["MSBUILDDISABLENODEREUSE"] = "1";
        start.Environment["DOTNET_CLI_UI_LANGUAGE"] = "en";
        using var process = Process.Start(start)!;
        var output = new StringBuilder();
        void Keep(object sender, DataReceivedEventArgs line)
        {
            lock (output) output.AppendLine(line.Data);
        }
        process.OutputDataReceived += Keep;
        process.ErrorDataReceived += Keep;
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        process.WaitForExit();
        lock (output)
        {
            return process.ExitCode == 0 ? output.ToString() : throw new InvalidOperationException($"dotnet {string.Join(' ', arguments)} ended with {process.ExitCode}:\n{output}");
        }
    }
}

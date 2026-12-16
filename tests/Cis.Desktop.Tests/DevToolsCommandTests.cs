using Cis.Testing;
namespace Cis.Desktop.Tests;

/// <summary>Which DevTools a development build opens, and how it is started on the app's socket.</summary>
public sealed class DevToolsCommandTests : IDisposable
{
    private readonly ShortFolder _folder = new();

    public void Dispose() => _folder.Dispose();

    private string Touch(string name)
    {
        var path = Path.Combine(_folder.Path, name);
        File.WriteAllText(path, "");
        return path;
    }

    private static Func<string, string?> Environment(params (string Name, string Value)[] values) =>
        name => values.FirstOrDefault(v => v.Name == name).Value;

    private static Func<string, object?> Options(string? devTools) => name => name == DevToolsCommand.RuntimeOption ? devTools : null;

    [Fact]
    public void The_environment_names_DevTools_before_the_build_and_a_published_app_names_none()
    {
        Assert.Equal(TestPaths.Rooted("/opt/a/Cis.DevTools.dll"), DevToolsCommand.Find(Environment(), Options(TestPaths.Rooted("/opt/a/Cis.DevTools.dll")))!.Path);
        Assert.Equal(TestPaths.Rooted("/opt/b/devtools"), DevToolsCommand.Find(Environment((DevToolsCommand.Variable, TestPaths.Rooted("/opt/b/devtools"))), Options(TestPaths.Rooted("/opt/a/Cis.DevTools.dll")))!.Path);
        // An empty variable names nothing, so the build's stands.
        Assert.Equal(TestPaths.Rooted("/opt/a/Cis.DevTools.dll"), DevToolsCommand.Find(Environment((DevToolsCommand.Variable, "")), Options(TestPaths.Rooted("/opt/a/Cis.DevTools.dll")))!.Path);
        Assert.Null(DevToolsCommand.Find(Environment(), Options(null)));
        // A relative path is taken from where the app runs.
        Assert.Equal(Path.GetFullPath("tools/devtools"), DevToolsCommand.Find(Environment((DevToolsCommand.Variable, "tools/devtools")), Options(null))!.Path);
    }

    [Fact]
    public void An_assembly_runs_on_the_dotnet_host_and_an_executable_by_itself_both_on_the_apps_socket_closing_with_it()
    {
        var assembly = Touch("Cis.DevTools.dll");
        var info = new DevToolsCommand(assembly).StartInfo("/tmp/s/app.sock", "/usr/bin/dotnet-host", out var whyNot)!;
        Assert.Null(whyNot);
        Assert.Equal("/usr/bin/dotnet-host", info.FileName);
        Assert.Equal([assembly, "--target", "/tmp/s/app.sock", "--close-with-target"], info.ArgumentList);
        Assert.False(info.UseShellExecute);
        Assert.Equal(_folder.Path, info.WorkingDirectory);

        var executable = Touch("cis-devtools");
        info = new DevToolsCommand(executable).StartInfo("/tmp/s/app.sock", dotnetHost: null, out whyNot)!;
        Assert.Null(whyNot);
        Assert.Equal(executable, info.FileName);
        Assert.Equal(["--target", "/tmp/s/app.sock", "--close-with-target"], info.ArgumentList);
    }

    [Fact]
    public void What_cant_be_started_says_why()
    {
        Assert.Null(new DevToolsCommand(Path.Combine(_folder.Path, "missing.dll")).StartInfo("/tmp/s", "/usr/bin/dotnet", out var whyNot));
        Assert.StartsWith("DevTools isn't at ", whyNot, StringComparison.Ordinal);
        Assert.Contains("dotnet build tools/Cis.DevTools", whyNot, StringComparison.Ordinal);

        Assert.Null(new DevToolsCommand(Touch("Cis.DevTools.dll")).StartInfo("/tmp/s", dotnetHost: null, out whyNot));
        Assert.StartsWith("there is no dotnet host", whyNot, StringComparison.Ordinal);
    }

    [Fact]
    public void The_dotnet_host_running_the_tests_is_found()
    {
        var host = DevToolsCommand.FindDotnetHost();
        Assert.NotNull(host);
        Assert.True(File.Exists(host), host);
        Assert.Equal(OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet", Path.GetFileName(host));
    }
}

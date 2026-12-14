using System.Runtime.CompilerServices;
using Cis.UI.Testing.Xunit;

namespace Cis.UI.Testing.Tests;

/// <summary>Automation scripts run against an app in a session, each command a step, and as a theory's cases.</summary>
public sealed class ScriptTests : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("cis-script-tests-");

    public void Dispose() => _folder.Delete(recursive: true);

    [Theory]
    [AutomationScripts("Scripts/*.cis-automate")]
    public void Each_script_is_a_case_of_its_own(string script)
    {
        using var ui = AppSession.Launch(Apps.CounterApp(), Apps.Options());

        var replies = ui.RunScript(script);

        Assert.All(replies, each => Assert.True(each.Reply.Ok));
        Assert.Equal(4, replies.Count);
    }

    [Fact]
    public void The_pattern_takes_a_folder_and_with_two_stars_the_folders_in_it()
    {
        var here = Path.GetDirectoryName(SourceFile())!;

        var flat = AutomationScriptsAttribute.Find("Scripts/*.cis-automate", here);
        var deep = AutomationScriptsAttribute.Find("**/count-*.cis-automate", here);

        Assert.Equal(["count-back.cis-automate", "count-up.cis-automate"], flat.Select(Path.GetFileName));
        Assert.Equal(flat, deep);
        Assert.Empty(AutomationScriptsAttribute.Find("Scripts/none-*.cis-automate", here));
        Assert.Empty(AutomationScriptsAttribute.Find("Nowhere/*.cis-automate", here));
    }

    [Fact]
    public void A_command_that_fails_names_its_script_and_line_and_is_a_step_of_the_trace()
    {
        var script = Path.Combine(_folder.FullName, "broken.cis-automate");
        File.WriteAllLines(script, ["# Counts once, then waits for what never comes.", "click label=Add role=Button", "wait label=7 role=Text timeout=0.2"]);
        using var ui = AppSession.Launch(Apps.CounterApp(), Apps.Options(TraceMode.OnFailure, Path.Combine(_folder.FullName, "traces")));

        var failure = Assert.Throws<ExpectationException>(() => ui.RunScript(script));

        Assert.StartsWith("broken.cis-automate:3: wait label=7 role=Text timeout=0.2", failure.Message, StringComparison.Ordinal);
        var html = File.ReadAllText(Assert.IsType<string>(failure.TracePath));
        Assert.Contains("click label=Add role=Button", html, StringComparison.Ordinal);
    }

    private static string SourceFile([CallerFilePath] string path = "") => path;
}

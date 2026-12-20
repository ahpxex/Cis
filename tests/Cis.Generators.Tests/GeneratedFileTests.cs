namespace Cis.Generators.Tests;

/// <summary>
/// The checked-in output of the generators that need no outside sources is what they generate now: a change to a
/// generator's list (a control function's parameter, say) without running it fails here, saying how to run it.
/// </summary>
public class GeneratedFileTests
{
    [Fact]
    public void The_markup_functions_are_what_the_generator_writes() =>
        AssertUpToDate(MarkupFunctions.OutputPath, MarkupFunctions.Generate(), "markup-functions");

    [Fact]
    public void The_wayland_bindings_are_what_the_generator_writes()
    {
        var generated = WaylandProtocols.Generate();
        foreach (var (path, text) in generated) AssertUpToDate(path, text, "wayland-protocols");
        foreach (var directory in new[] { WaylandProtocols.LibraryOutput, WaylandProtocols.TestOutput })
        {
            var stale = Directory.GetFiles(Sources.InRepository(directory), "*.g.cs")
                .Select(f => $"{directory}/{Path.GetFileName(f)}")
                .Where(f => !generated.ContainsKey(f))
                .ToArray();
            Assert.True(stale.Length == 0, $"generated files of no protocol: {string.Join(", ", stale)}; run the generator again: dotnet run -c Release --project tools/Cis.Generators -- wayland-protocols");
        }
    }

    private static void AssertUpToDate(string path, string generated, string generator)
    {
        var file = File.ReadAllText(Sources.InRepository(path));
        if (file == generated) return;
        var fileLines = file.Split('\n');
        var generatedLines = generated.Split('\n');
        var line = 0;
        while (line < fileLines.Length && line < generatedLines.Length && fileLines[line] == generatedLines[line]) line++;
        Assert.Fail(
            $"{path} isn't what tools/Cis.Generators writes now, from line {line + 1}:\n" +
            $"  checked in: {(line < fileLines.Length ? fileLines[line].Trim() : "(the end)")}\n" +
            $"  generated:  {(line < generatedLines.Length ? generatedLines[line].Trim() : "(the end)")}\n" +
            $"Run it again: dotnet run -c Release --project tools/Cis.Generators -- {generator}");
    }
}

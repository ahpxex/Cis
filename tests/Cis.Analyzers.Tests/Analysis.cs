using System.Collections.Immutable;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Cis.Analyzers.Tests;

/// <summary>
/// Compiles a source against the assemblies this test runs with (the framework and Cis.UI with what it uses) and runs
/// every analyzer of Cis.Analyzers on it, so a test of one rule also checks that the others don't report there.
/// </summary>
/// <remarks>
/// The source says what it expects: a line ending in a comment naming rule IDs (<c>// CIS0001</c>, or
/// <c>// CIS0001 CIS0002</c>) expects those diagnostics on it, and every other line none. The source must compile
/// without errors, so that what is checked is the analyzer on valid code, not on code the compiler already rejects.
/// </remarks>
internal static partial class Analysis
{
    private const string Usings = """
        using System;
        using System.Collections.Generic;
        using System.Threading.Tasks;
        using Cis;
        using Cis.Graphics;
        using Cis.Reactive;
        using Cis.UI;
        using static Cis.UI.Markup;

        """;

    private static readonly ImmutableArray<DiagnosticAnalyzer> s_analyzers = [new ContentBlockAnalyzer(), new NewControlAnalyzer()];

    private static readonly Lazy<ImmutableArray<MetadataReference>> s_references = new(() =>
    [
        .. ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
            .Split(Path.PathSeparator)
            .Select(path => MetadataReference.CreateFromFile(path)),
    ]);

    /// <summary>
    /// Checks that the diagnostics on <paramref name="source"/> (after the usings every source gets) are those its
    /// comments expect.
    /// </summary>
    public static Task Expect(string source) => Expect(Usings + source, referenceCis: true);

    /// <summary>
    /// Checks that <paramref name="source"/>, compiled without Cis (and without the usings), gets no diagnostics: the
    /// analyzer has nothing to look for there.
    /// </summary>
    public static Task ExpectNoneWithoutCis(string source) => Expect(source, referenceCis: false);

    private static async Task Expect(string text, bool referenceCis)
    {
        var compilation = Compile(text, referenceCis);
        var errors = compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
        Assert.True(errors.Length == 0, "The source doesn't compile:\n" + string.Join("\n", errors.Select(e => e.ToString())));

        var diagnostics = await compilation
            .WithAnalyzers(s_analyzers)
            .GetAnalyzerDiagnosticsAsync(TestContext.Current.CancellationToken);
        var actual = diagnostics
            .Select(d => $"{d.Location.GetLineSpan().StartLinePosition.Line + 1}: {d.Id}")
            .Order(StringComparer.Ordinal)
            .ToArray();
        var lines = text.Split('\n');
        var expected = lines
            .SelectMany((line, index) => ExpectedIds().Match(line) is { Success: true } match
                ? match.Groups["ids"].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(id => $"{index + 1}: {id}")
                : [])
            .Order(StringComparer.Ordinal)
            .ToArray();
        Assert.True(expected.SequenceEqual(actual),
            $"Expected:\n{Describe(expected, lines)}\nActual:\n{Describe(actual, lines)}\nMessages:\n" +
            string.Join("\n", diagnostics.Select(d => d.ToString())));
    }

    /// <summary>
    /// The compiler's errors on <paramref name="source"/> (which must have some) and the analyzer's diagnostics, for
    /// checking that code the compiler already rejects doesn't get the analyzer's rules piled on its errors.
    /// </summary>
    public static async Task<(ImmutableArray<Diagnostic> Errors, ImmutableArray<Diagnostic> Analyzer)> DiagnoseBroken(string source)
    {
        var compilation = Compile(Usings + source, referenceCis: true);
        var errors = compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToImmutableArray();
        Assert.False(errors.IsEmpty, "The source compiles: it is meant to have an error.");
        var analyzer = await compilation
            .WithAnalyzers(s_analyzers)
            .GetAnalyzerDiagnosticsAsync(TestContext.Current.CancellationToken);
        return (errors, analyzer);
    }

    /// <summary>The diagnostics on <paramref name="source"/>, for checking their messages.</summary>
    public static async Task<ImmutableArray<Diagnostic>> Diagnose(string source) =>
        await Compile(Usings + source, referenceCis: true)
            .WithAnalyzers(s_analyzers)
            .GetAnalyzerDiagnosticsAsync(TestContext.Current.CancellationToken);

    /// <summary>A compilation of nothing but a reference to Cis.UI, for looking at its symbols.</summary>
    public static CSharpCompilation Cis() => Compile("", referenceCis: true);

    private static CSharpCompilation Compile(string text, bool referenceCis)
    {
        var references = referenceCis
            ? s_references.Value
            : [.. s_references.Value.Where(r => !Path.GetFileName(r.Display ?? "").StartsWith("Cis.", StringComparison.Ordinal))];
        return CSharpCompilation.Create(
            "Checked",
            [CSharpSyntaxTree.ParseText(text, new CSharpParseOptions(LanguageVersion.Latest))],
            references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
    }

    private static string Describe(IEnumerable<string> found, string[] lines) =>
        string.Join("\n", found.Select(f => $"  {f}    {lines[int.Parse(f[..f.IndexOf(':', StringComparison.Ordinal)], System.Globalization.CultureInfo.InvariantCulture) - 1].Trim()}"));

    [GeneratedRegex(@"// (?<ids>(CIS\d{4} ?)+)\s*$")]
    private static partial Regex ExpectedIds();
}

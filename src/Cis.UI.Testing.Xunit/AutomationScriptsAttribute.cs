using System.Reflection;
using System.Runtime.CompilerServices;
using Xunit;
using Xunit.Sdk;
using Xunit.v3;

namespace Cis.UI.Testing.Xunit;

/// <summary>
/// A theory's cases from automation scripts: one case for each file <see cref="Pattern"/> names, given its full path
/// and named by it, for the test to run (<see cref="AppSession.RunScript"/>):
/// <code>
/// [Theory, AutomationScripts("Walks/*.cis-automate")]
/// public void Walk(string script)
/// {
///     using var session = AppSession.Launch(new MyApp());
///     session.RunScript(script);
/// }
/// </code>
/// </summary>
/// <param name="pattern">
/// The scripts: a folder and a file name pattern (<c>*</c> and <c>?</c>), the folder relative to the test's source
/// file unless absolute; <c>**/</c> before the file name takes the folder's folders too.
/// </param>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = true)]
public sealed class AutomationScriptsAttribute(string pattern, [CallerFilePath] string sourceFile = "") : DataAttribute
{
    /// <summary>The scripts, as given.</summary>
    public string Pattern { get; } = pattern;

    public override ValueTask<IReadOnlyCollection<ITheoryDataRow>> GetData(MethodInfo testMethod, DisposalTracker disposalTracker)
    {
        var scripts = Find(Pattern, Path.GetDirectoryName(sourceFile) ?? Environment.CurrentDirectory);
        if (scripts.Count == 0) throw new InvalidOperationException($"No automation script matches \"{Pattern}\" (from {Path.GetDirectoryName(sourceFile)}).");
        IReadOnlyCollection<ITheoryDataRow> rows = [.. scripts.Select(script => new TheoryDataRow<string>(script).WithTestDisplayName($"{testMethod.Name}({Path.GetFileName(script)})"))];
        return new ValueTask<IReadOnlyCollection<ITheoryDataRow>>(rows);
    }

    public override bool SupportsDiscoveryEnumeration() => true;

    /// <summary>The files <paramref name="pattern"/> names, from <paramref name="baseFolder"/>, in order of their paths.</summary>
    internal static List<string> Find(string pattern, string baseFolder)
    {
        ArgumentNullException.ThrowIfNull(pattern);
        var normalized = pattern.Replace('\\', '/');
        var cut = normalized.LastIndexOf('/');
        var folder = cut < 0 ? "" : normalized[..cut];
        var files = cut < 0 ? normalized : normalized[(cut + 1)..];
        var deep = folder == "**" || folder.EndsWith("/**", StringComparison.Ordinal);
        if (deep) folder = folder[..Math.Max(0, folder.Length - 3)];
        var root = Path.GetFullPath(Path.IsPathRooted(folder) ? folder : Path.Combine(baseFolder, folder));
        if (!Directory.Exists(root)) return [];
        var found = Directory.GetFiles(root, files, deep ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly).ToList();
        found.Sort(StringComparer.Ordinal);
        return found;
    }
}

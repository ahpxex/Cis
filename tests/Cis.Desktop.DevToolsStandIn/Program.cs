using System.Collections;

// Stands in for DevTools: appends to runs.txt beside itself how it was started (its arguments, and of its variables
// those the launcher withholds from DevTools and the test's own), then "end", and waits until the test stops it.
string[] named = ["CIS_AUTOMATION", "CIS_DEVTOOLS", "DOTNET_STARTUP_HOOKS", "DOTNET_MODIFIABLE_ASSEMBLIES"];
string[] prefixes = ["DOTNET_WATCH", "DOTNET_HOTRELOAD", "CISTEST_"];
var lines = new List<string> { "args:" + string.Join(' ', args) };
foreach (var entry in Environment.GetEnvironmentVariables().Cast<DictionaryEntry>()
    .Select(entry => (Name: (string)entry.Key, Value: (string?)entry.Value))
    .Where(entry => named.Contains(entry.Name, StringComparer.Ordinal) || prefixes.Any(prefix => entry.Name.StartsWith(prefix, StringComparison.Ordinal)))
    .OrderBy(entry => entry.Name, StringComparer.Ordinal))
{
    lines.Add($"env:{entry.Name}={entry.Value}");
}
lines.Add("end");
File.AppendAllLines(Path.Combine(AppContext.BaseDirectory, "runs.txt"), lines);
Thread.Sleep(TimeSpan.FromSeconds(60));

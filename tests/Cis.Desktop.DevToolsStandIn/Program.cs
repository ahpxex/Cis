using System.Collections;

// Stands in for DevTools: writes how it was started (its arguments, and of its variables those the launcher withholds
// from DevTools and the test's own), then "end", into a file of its own in the folder STAND_IN_RUNS names, and waits
// until the test stops it. The file is written under a temporary name and then renamed, so the test only ever sees
// whole runs and never opens a file a stand-in is writing: on Windows a reader and a writer of one file can shut each
// other out. Its name starts with the time, so the runs sort in the order they started. It runs from where it was
// built and writes into the test's folder, so the test deletes only what it wrote: on Windows an assembly a process has
// loaded can't be deleted, and a killed process can hold its image a moment longer.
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
var folder = Environment.GetEnvironmentVariable("STAND_IN_RUNS") ?? throw new InvalidOperationException("STAND_IN_RUNS names no folder.");
var name = Path.Combine(folder, $"{DateTime.UtcNow.Ticks:D19}-{Environment.ProcessId}");
File.WriteAllLines(name + ".tmp", lines);
File.Move(name + ".tmp", name + ".run");
Thread.Sleep(TimeSpan.FromSeconds(60));

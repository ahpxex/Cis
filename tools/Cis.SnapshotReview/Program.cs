using Cis.SnapshotReview;

// Puts the snapshots a change touched side by side, to look at each before committing it: a baseline only guards
// against regressions, it doesn't prove the picture right, so every changed one is looked at.
//
//   cis-snapshots [--against REVISION] [--out FOLDER] [FILTER ...]
//
// It finds the baselines (PNG files in a Snapshots folder) changed, added or deleted in the working tree against
// REVISION (HEAD), and every name.actual.png a failing test wrote under tests/ (against the baseline it was compared
// with); FILTERs keep those whose path contains one of them. Each is drawn with its path and what changed (sizes, how
// many pixels differ, by how much and where), then before, after and the difference in red; when the change is a small
// part of the image, that part of before and after enlarged pixel for pixel underneath. Small images are enlarged by a
// whole factor, large ones scaled down. The sheets are written as sheet-01.png… in FOLDER (artifacts/snapshot-review,
// emptied of earlier sheets first), at most 2000 pixels a side so that an image reader shows every pixel, and their
// paths and each snapshot's summary are printed. Exit 0, also when there is nothing to review; 2 on bad arguments.
//
//   dotnet artifacts/bin/Cis.SnapshotReview/debug/cis-snapshots.dll                  (all, against HEAD)
//   dotnet artifacts/bin/Cis.SnapshotReview/debug/cis-snapshots.dll Gallery Button   (paths with Gallery or Button)
//   dotnet artifacts/bin/Cis.SnapshotReview/debug/cis-snapshots.dll --against HEAD~3 (what the last three commits and the working tree changed)

var against = "HEAD";
string? output = null;
var filters = new List<string>();
for (var i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--against" when i + 1 < args.Length:
            against = args[++i];
            break;
        case "--out" when i + 1 < args.Length:
            output = args[++i];
            break;
        case "-h" or "--help":
            Console.WriteLine("cis-snapshots [--against REVISION] [--out FOLDER] [FILTER ...]   (see tools/Cis.SnapshotReview/Program.cs)");
            return 0;
        case var option when option.StartsWith('-'):
            Console.Error.WriteLine($"cis-snapshots: no option {option}: it takes --against REVISION, --out FOLDER and filters.");
            return 2;
        default:
            filters.Add(args[i]);
            break;
    }
}

string repository;
List<ReviewItem> items;
try
{
    repository = Snapshots.RepositoryOf(Environment.CurrentDirectory);
    items = Snapshots.Find(repository, against, filters);
}
catch (InvalidOperationException e)
{
    Console.Error.WriteLine($"cis-snapshots: {e.Message}");
    return 2;
}
if (items.Count == 0)
{
    Console.WriteLine($"No snapshot changed against {against}, and no test left a mismatch{(filters.Count > 0 ? " (among those filtered)" : "")}.");
    return 0;
}

output ??= Path.Combine(repository, "artifacts", "snapshot-review");
Directory.CreateDirectory(output);
foreach (var earlier in Directory.GetFiles(output, "sheet-*.png")) File.Delete(earlier);

var changed = items.Count(i => !i.IsMismatch);
var mismatches = items.Count - changed;
Console.WriteLine($"{changed} snapshot{(changed == 1 ? "" : "s")} changed against {against}, {mismatches} mismatch{(mismatches == 1 ? "" : "es")} left by tests:");
var sheets = Sheets.Lay(items);
for (var s = 0; s < sheets.Count; s++)
{
    var path = Path.Combine(output, $"sheet-{s + 1:00}.png");
    await File.WriteAllBytesAsync(path, await Sheets.DrawAsync(sheets[s]));
    Console.WriteLine(path);
    foreach (var block in sheets[s]) Console.WriteLine($"    {block.Item.Path}: {block.Item.Summary}");
}
return 0;

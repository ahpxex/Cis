using System.Text.Json;
using Cis.Reactive;

namespace Cis.DevTools.Tests;

/// <summary>
/// The console's lines: the most recent up to the capacity, the oldest going as new ones come in one change with them,
/// and the counts of what went to standard error kept with them.
/// </summary>
public class ConsoleLogTests
{
    private static readonly DateTimeOffset s_now = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);

    /// <summary>A <c>console</c> event of lines, each "e…" to standard error and the rest to standard output.</summary>
    private static JsonElement Event(params string[] lines)
    {
        var items = lines.Select(text => $$"""{"time":0,"stream":"{{(text.StartsWith('e') ? "error" : "out")}}","text":"{{text}}"}""");
        using var json = JsonDocument.Parse($$"""{"lines":[{{string.Join(",", items)}}]}""");
        return json.RootElement.Clone();
    }

    [Fact]
    public void The_most_recent_lines_stay_and_what_went_to_standard_error_is_counted_with_them()
    {
        var log = new ConsoleLog(capacity: 4);
        log.Add(Event("o1", "e1", "o2"), s_now);
        Assert.Equal(3, log.Count);
        Assert.Equal(1, log.Errors);

        log.Add(Event("e2", "o3"), s_now);
        Assert.Equal(["e1", "o2", "e2", "o3"], log.Lines.Peek().Select(line => line.Text));
        Assert.Equal(2, log.Errors);
        Assert.Equal(2, log.ErrorsWritten);

        // More than it holds at once: only the last of them stay.
        log.Add(Event("e3", "o4", "o5", "e4", "o6"), s_now);
        Assert.Equal(["o4", "o5", "e4", "o6"], log.Lines.Peek().Select(line => line.Text));
        Assert.Equal(1, log.Errors);
        Assert.Equal(4, log.ErrorsWritten);

        log.Clear();
        Assert.Equal(0, log.Count);
        Assert.Equal(0, log.Errors);
        Assert.Equal(4, log.ErrorsWritten);
    }

    [Fact]
    public void Lines_coming_to_a_full_log_are_one_change_with_the_lines_going()
    {
        var log = new ConsoleLog(capacity: 3);
        log.Add(Event("a", "b", "c"), s_now);
        var changes = new List<ListChange>();
        var counts = new List<int>();
        using var following = log.Lines.Follow(changes.Add);
        using var counting = new Effect(() => counts.Add(log.Count));

        log.Add(Event("d", "f"), s_now);
        Assert.Equal(
        [
            new ListChange(ListChangeKind.Removed, 0, 2, 0),
            new ListChange(ListChangeKind.Inserted, 1, 2, 1),
        ], changes);
        // Told as one: what reads the count ran once more, finding it as it was, never the count between.
        Assert.Equal([3, 3], counts);
        Assert.Equal(["c", "d", "f"], log.Lines.Peek().Select(line => line.Text));
    }
}

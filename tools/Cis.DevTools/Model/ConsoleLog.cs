using System.Text.Json;
using Cis.Reactive;

namespace Cis.DevTools;

/// <summary>What a line of the console is.</summary>
public enum ConsoleKind
{
    /// <summary>Written to the app's standard output.</summary>
    Out,

    /// <summary>Written to the app's standard error.</summary>
    Error,

    /// <summary>DevTools' own note between the app's lines: the connection was made, lines were left out.</summary>
    Note,
}

/// <summary>A line of the console: when the app wrote it (the app's clock), where, and what.</summary>
/// <param name="Partial">Written without a line break: the app's next text may go on from it.</param>
public sealed record ConsoleEntry(DateTimeOffset Time, ConsoleKind Kind, string Text, bool Partial = false);

/// <summary>
/// The lines the app wrote to its console, the oldest first, up to <see cref="Capacity"/>: what the console pane
/// shows. Once it is full, the oldest lines go as new ones come, in one change with them, so the list showing them
/// moves its rows rather than showing every line afresh. Reading it tracks it.
/// </summary>
public sealed class ConsoleLog
{
    private readonly ReactiveList<ConsoleEntry> _lines = new();
    // The lines of the event being taken in, added together.
    private readonly List<ConsoleEntry> _coming = new();
    private readonly Signal<int> _errors = new(0);
    private readonly Signal<long> _errorsWritten = new(0);

    public ConsoleLog(int capacity = 5000)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
        Capacity = capacity;
    }

    public int Capacity { get; }

    /// <summary>The lines kept, the oldest first.</summary>
    public ReactiveList<ConsoleEntry> Lines => _lines;

    /// <summary>How many lines are kept.</summary>
    public int Count => _lines.Count;

    /// <summary>How many of the lines kept the app wrote to standard error.</summary>
    public int Errors => _errors.Value;

    /// <summary>
    /// How many lines the app wrote to standard error since the log was made: kept or not, cleared or not, so the count
    /// at one time taken from the count at another is how many came between.
    /// </summary>
    public long ErrorsWritten => _errorsWritten.Value;

    /// <summary>The <paramref name="index"/>th line kept, the oldest first.</summary>
    public ConsoleEntry this[int index] => _lines[index];

    /// <summary>
    /// Takes in a <c>console</c> event. The lines a connection starts with (<c>backlog</c>) follow a note saying so:
    /// connected again to the same app, they are lines already shown.
    /// </summary>
    public void Add(JsonElement json, DateTimeOffset now)
    {
        var lines = json.GetProperty("lines");
        if (json.TryGetProperty("backlog", out var backlog) && backlog.GetBoolean())
        {
            var count = lines.GetArrayLength();
            _coming.Add(new ConsoleEntry(now, ConsoleKind.Note, count switch
            {
                0 => "Connected: the app had written nothing to its console.",
                1 => "Connected: the line the app wrote before follows.",
                _ => $"Connected: the last {count} lines the app wrote before follow.",
            }));
        }
        foreach (var line in lines.EnumerateArray())
        {
            _coming.Add(new ConsoleEntry(DateTimeOffset.FromUnixTimeMilliseconds(line.GetProperty("time").GetInt64()),
                line.GetProperty("stream").GetString() == "error" ? ConsoleKind.Error : ConsoleKind.Out,
                line.GetProperty("text").GetString() ?? "",
                line.TryGetProperty("partial", out var partial) && partial.GetBoolean()));
        }
        if (json.TryGetProperty("leftOut", out var leftOut))
        {
            _coming.Add(new ConsoleEntry(now, ConsoleKind.Note, $"The app wrote {leftOut.GetInt64()} more lines faster than they could be sent; they were left out."));
        }
        TakeComing();
    }

    /// <summary>Adds a note of DevTools' own.</summary>
    public void Note(DateTimeOffset now, string text)
    {
        _coming.Add(new ConsoleEntry(now, ConsoleKind.Note, text));
        TakeComing();
    }

    /// <summary>Adds the lines coming, the oldest going to make room for them: the most recent <see cref="Capacity"/> stay.</summary>
    private void TakeComing()
    {
        // More than the log holds: only the last of them would stay.
        var skipped = Math.Max(0, _coming.Count - Capacity);
        var errors = _errors.Peek();
        var written = _errorsWritten.Peek();
        foreach (var line in _coming)
        {
            if (line.Kind == ConsoleKind.Error) written++;
        }
        for (var i = 0; i < skipped; i++)
        {
            if (_coming[i].Kind == ConsoleKind.Error) errors--;
        }
        var kept = _lines.Peek();
        var going = Math.Min(kept.Count, Math.Max(0, kept.Count + _coming.Count - skipped - Capacity));
        for (var i = 0; i < going; i++)
        {
            if (kept[i].Kind == ConsoleKind.Error) errors--;
        }
        for (var i = 0; i < _coming.Count; i++)
        {
            if (_coming[i].Kind == ConsoleKind.Error) errors++;
        }
        Reactive.Reactive.Batch(() =>
        {
            _lines.RemoveRange(0, going);
            _lines.AddRange(skipped == 0 ? _coming : _coming.Skip(skipped));
            _errors.Value = errors;
            _errorsWritten.Value = written;
        });
        _coming.Clear();
    }

    /// <summary>Forgets every line.</summary>
    public void Clear()
    {
        Reactive.Reactive.Batch(() =>
        {
            _lines.Clear();
            _errors.Value = 0;
        });
    }
}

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
/// shows. A ring, so a chatty app costs no more once it is full. Reading it tracks it.
/// </summary>
public sealed class ConsoleLog
{
    private readonly ConsoleEntry[] _entries;
    private int _start;
    private int _count;
    private int _errors;
    private long _errorsWritten;
    private readonly Signal<int> _version = new(0);

    public ConsoleLog(int capacity = 5000)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
        _entries = new ConsoleEntry[capacity];
    }

    public int Capacity => _entries.Length;

    /// <summary>How many lines are kept.</summary>
    public int Count
    {
        get
        {
            _ = _version.Value;
            return _count;
        }
    }

    /// <summary>How many of the lines kept the app wrote to standard error.</summary>
    public int Errors
    {
        get
        {
            _ = _version.Value;
            return _errors;
        }
    }

    /// <summary>
    /// How many lines the app wrote to standard error since the log was made: kept or not, cleared or not, so the count
    /// at one time taken from the count at another is how many came between.
    /// </summary>
    public long ErrorsWritten
    {
        get
        {
            _ = _version.Value;
            return _errorsWritten;
        }
    }

    /// <summary>A number that changes whenever a line comes or the log is cleared, for what follows the log.</summary>
    public int Version => _version.Value;

    /// <summary>The <paramref name="index"/>th line kept, the oldest first.</summary>
    public ConsoleEntry this[int index]
    {
        get
        {
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)index, (uint)_count);
            return _entries[(_start + index) % _entries.Length];
        }
    }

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
            Put(new ConsoleEntry(now, ConsoleKind.Note, count switch
            {
                0 => "Connected: the app had written nothing to its console.",
                1 => "Connected: the line the app wrote before follows.",
                _ => $"Connected: the last {count} lines the app wrote before follow.",
            }));
        }
        foreach (var line in lines.EnumerateArray())
        {
            Put(new ConsoleEntry(DateTimeOffset.FromUnixTimeMilliseconds(line.GetProperty("time").GetInt64()),
                line.GetProperty("stream").GetString() == "error" ? ConsoleKind.Error : ConsoleKind.Out,
                line.GetProperty("text").GetString() ?? "",
                line.TryGetProperty("partial", out var partial) && partial.GetBoolean()));
        }
        if (json.TryGetProperty("leftOut", out var leftOut))
        {
            Put(new ConsoleEntry(now, ConsoleKind.Note, $"The app wrote {leftOut.GetInt64()} more lines faster than they could be sent; they were left out."));
        }
        _version.Value++;
    }

    /// <summary>Adds a note of DevTools' own.</summary>
    public void Note(DateTimeOffset now, string text)
    {
        Put(new ConsoleEntry(now, ConsoleKind.Note, text));
        _version.Value++;
    }

    private void Put(ConsoleEntry entry)
    {
        if (_count < _entries.Length)
        {
            _entries[(_start + _count++) % _entries.Length] = entry;
        }
        else
        {
            if (_entries[_start].Kind == ConsoleKind.Error) _errors--;
            _entries[_start] = entry;
            _start = (_start + 1) % _entries.Length;
        }
        if (entry.Kind == ConsoleKind.Error)
        {
            _errors++;
            _errorsWritten++;
        }
    }

    /// <summary>Forgets every line.</summary>
    public void Clear()
    {
        _start = 0;
        _count = 0;
        _errors = 0;
        _version.Value++;
    }
}

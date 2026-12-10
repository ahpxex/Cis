using System.Text.Json;
using Cis.Reactive;

namespace Cis.DevTools;

/// <summary>A frame the app inspected produced: when, how long its parts took (in milliseconds), and what it redrew.</summary>
/// <param name="Before">Running what comes before layout: the frame's handlers, animations.</param>
/// <param name="Layout">Measuring and arranging what needed it.</param>
/// <param name="Compose">Drawing what changed into the frame's scene.</param>
/// <param name="Total">The whole frame on the UI thread.</param>
/// <param name="Damage">The area redrawn, in the window's logical units; null for none.</param>
public readonly record struct FrameSample(long WindowId, long Frame, double Time, double Before, double Layout, double Compose, double Total, Rect? Damage);

/// <summary>
/// The frames last told of, the newest last, up to <see cref="Capacity"/>: what the timeline shows. A ring, so taking
/// frames in allocates nothing once it is full.
/// </summary>
public sealed class FrameHistory
{
    private readonly FrameSample[] _frames;
    private int _start;
    private readonly Signal<int> _version = new(0);

    public FrameHistory(int capacity = 600)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
        _frames = new FrameSample[capacity];
    }

    public int Capacity => _frames.Length;

    /// <summary>How many frames are kept; reading it tracks the history, so what shows it follows.</summary>
    public int Count
    {
        get
        {
            _ = _version.Value;
            return CountNow;
        }
    }

    /// <summary>
    /// How many frames were left out of the batches told (the app's queue for this connection was full); reading it
    /// tracks the history, as <see cref="Count"/> does.
    /// </summary>
    public long LeftOut
    {
        get
        {
            _ = _version.Value;
            return _leftOut;
        }
    }

    private long _leftOut;

    private int CountNow { get; set; }

    /// <summary>The <paramref name="index"/>th frame kept, the oldest first.</summary>
    public FrameSample this[int index]
    {
        get
        {
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)index, (uint)CountNow);
            return _frames[(_start + index) % _frames.Length];
        }
    }

    /// <summary>Takes in the frames of a <c>"frames"</c> event.</summary>
    public void Add(JsonElement batch)
    {
        foreach (var frame in batch.GetProperty("frames").EnumerateArray())
        {
            Rect? damage = frame.TryGetProperty("damage", out var area) && area.ValueKind == JsonValueKind.Array ? ElementTree.ReadRect(area) : null;
            Add(new FrameSample(frame.GetProperty("windowId").GetInt64(), frame.GetProperty("frame").GetInt64(), frame.GetProperty("time").GetDouble(),
                frame.GetProperty("before").GetDouble(), frame.GetProperty("layout").GetDouble(), frame.GetProperty("compose").GetDouble(),
                frame.GetProperty("total").GetDouble(), damage));
        }
        if (batch.TryGetProperty("leftOut", out var leftOut)) _leftOut += leftOut.GetInt64();
        _version.Value++;
    }

    private void Add(FrameSample frame)
    {
        if (CountNow < _frames.Length)
        {
            _frames[(_start + CountNow++) % _frames.Length] = frame;
            return;
        }
        _frames[_start] = frame;
        _start = (_start + 1) % _frames.Length;
    }

    /// <summary>Forgets every frame.</summary>
    public void Clear()
    {
        _start = 0;
        CountNow = 0;
        _leftOut = 0;
        _version.Value++;
    }
}

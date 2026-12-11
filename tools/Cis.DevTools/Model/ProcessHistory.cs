using System.Text.Json;
using Cis.Reactive;

namespace Cis.DevTools;

/// <summary>A window of the app's, as a sample of the process saw it.</summary>
/// <param name="Fps">The frames it produced a second since the sample before.</param>
/// <param name="Gpu">The GPU memory its renderer's device had allocated, in bytes.</param>
public readonly record struct WindowSample(long WindowId, double Fps, long Gpu, string Renderer);

/// <summary>
/// A sample of the app's process (a <c>process</c> event): what it used since the sample before, and where its memory
/// stood.
/// </summary>
/// <param name="Time">When it came, on DevTools' clock.</param>
/// <param name="Interval">The seconds since the sample before.</param>
/// <param name="Cpu">The processor it used, in percent of one core (two busy cores are 200).</param>
/// <param name="Cores">The cores the machine has.</param>
/// <param name="Resident">Its resident memory, in bytes.</param>
/// <param name="Heap">The bytes the managed heap holds, live and not yet collected.</param>
/// <param name="Committed">The bytes the managed heap has committed.</param>
/// <param name="Allocated">The bytes it allocated since the sample before.</param>
/// <param name="Collections">The collections of each generation (0, 1, 2) since the sample before.</param>
/// <param name="Pause">The milliseconds collections paused it since the sample before.</param>
/// <param name="Threads">Its threads.</param>
/// <param name="UiWait">How long work posted to its UI thread waited to run, in milliseconds (long while it is stuck).</param>
/// <param name="Gpu">The GPU memory of all its windows, in bytes.</param>
/// <param name="AfterGap">The first sample after the connection was made again (the app may have restarted): not to be joined to the one before.</param>
public sealed record ProcessSample(
    DateTimeOffset Time, double Interval, double Cpu, int Cores, long Resident, long Heap, long Committed, long Allocated,
    int[] Collections, double Pause, int Threads, double UiWait, long Gpu, IReadOnlyList<WindowSample> Windows, bool AfterGap)
{
    /// <summary>The bytes allocated a second.</summary>
    public double AllocationRate => Interval > 0 ? Allocated / Interval : 0;

    /// <summary>The frames a second of window <paramref name="windowId"/>, or 0 if it wasn't open.</summary>
    public double FpsOf(long? windowId)
    {
        foreach (var window in Windows)
        {
            if (window.WindowId == windowId) return window.Fps;
        }
        return 0;
    }

    /// <summary>Reads a <c>process</c> event.</summary>
    public static ProcessSample Read(JsonElement json, DateTimeOffset time, bool afterGap)
    {
        var collections = new int[3];
        var i = 0;
        foreach (var count in json.GetProperty("collections").EnumerateArray())
        {
            if (i < 3) collections[i++] = count.GetInt32();
        }
        var windows = new List<WindowSample>();
        foreach (var window in json.GetProperty("windows").EnumerateArray())
        {
            windows.Add(new WindowSample(window.GetProperty("windowId").GetInt64(), window.GetProperty("fps").GetDouble(),
                window.GetProperty("gpu").GetInt64(), window.GetProperty("renderer").GetString() ?? ""));
        }
        return new ProcessSample(time, json.GetProperty("interval").GetDouble() / 1000, json.GetProperty("cpu").GetDouble(),
            json.GetProperty("cores").GetInt32(), json.GetProperty("resident").GetInt64(), json.GetProperty("heap").GetInt64(),
            json.GetProperty("committed").GetInt64(), json.GetProperty("allocated").GetInt64(), collections,
            json.GetProperty("pause").GetDouble(), json.GetProperty("threads").GetInt32(), json.GetProperty("uiWait").GetDouble(),
            json.GetProperty("gpu").GetInt64(), windows, afterGap);
    }
}

/// <summary>
/// The samples of the app's process last told of, the oldest first, up to <see cref="Capacity"/> (five minutes at one
/// a second): what the performance pane charts. Reading it tracks it, so what shows it follows.
/// </summary>
public sealed class ProcessHistory
{
    private readonly ProcessSample[] _samples;
    private int _start;
    private int _count;
    private bool _gap;
    private readonly Signal<int> _version = new(0);

    public ProcessHistory(int capacity = 300)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
        _samples = new ProcessSample[capacity];
    }

    public int Capacity => _samples.Length;

    /// <summary>How many samples are kept.</summary>
    public int Count
    {
        get
        {
            _ = _version.Value;
            return _count;
        }
    }

    /// <summary>The <paramref name="index"/>th sample kept, the oldest first.</summary>
    public ProcessSample this[int index]
    {
        get
        {
            _ = _version.Value;
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)index, (uint)_count);
            return _samples[(_start + index) % _samples.Length];
        }
    }

    /// <summary>The newest sample, or null before any came.</summary>
    public ProcessSample? Latest => Count == 0 ? null : this[_count - 1];

    /// <summary>Takes in a <c>process</c> event.</summary>
    public void Add(JsonElement json, DateTimeOffset time)
    {
        var sample = ProcessSample.Read(json, time, _gap && _count > 0);
        _gap = false;
        if (_count < _samples.Length)
        {
            _samples[(_start + _count++) % _samples.Length] = sample;
        }
        else
        {
            _samples[_start] = sample;
            _start = (_start + 1) % _samples.Length;
        }
        _version.Value++;
    }

    /// <summary>The connection ended: the next sample isn't joined to the last.</summary>
    public void Break() => _gap = true;

    /// <summary>Forgets every sample.</summary>
    public void Clear()
    {
        _start = 0;
        _count = 0;
        _gap = false;
        _version.Value++;
    }
}

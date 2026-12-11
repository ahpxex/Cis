using System.Diagnostics;
using System.Text.Json;
using Cis.Platform;
using Cis.Threading;

namespace Cis.UI.Automation;

/// <summary>
/// Measures the app's process every so often, for the <c>process</c> event: how much of the processor it used since
/// the last time, its memory (resident, the managed heap, what it allocated, the collections and their pauses), its
/// threads, each window's GPU memory and frames, and how long work posted to the UI thread waited to run.
/// </summary>
/// <remarks>
/// It runs on a timer's thread, not the UI thread, so an app whose UI thread is stuck still reports, and says how long
/// it has been stuck (<see cref="Probe"/>). Each sample is the change since the one before it; the first is taken
/// when sampling starts and isn't told.
/// </remarks>
internal sealed class ProcessSampler : IDisposable
{
    private readonly Process _process = Process.GetCurrentProcess();
    private readonly Dispatcher _dispatcher;
    private long _time;
    private TimeSpan _cpu;
    private long _allocated;
    private TimeSpan _pause;
    private readonly int[] _collections = new int[3];
    private readonly Dictionary<IPlatformView, long> _produced = new(ReferenceEqualityComparer.Instance);
    // The probe posted to the UI thread and not yet run (its timestamp), or 0; the wait of the last one that ran.
    private long _probePosted;
    private double _lastWait;
    // Sampling and disposing take turns: the timer may fire again while a sample is taken, or as sampling stops.
    private readonly Lock _lock = new();
    private bool _disposed;

    public ProcessSampler(Dispatcher dispatcher)
    {
        _dispatcher = dispatcher;
        _time = Stopwatch.GetTimestamp();
        _cpu = Environment.CpuUsage.TotalTime;
        _allocated = GC.GetTotalAllocatedBytes();
        _pause = GC.GetTotalPauseDuration();
        for (var generation = 0; generation < 3; generation++) _collections[generation] = GC.CollectionCount(generation);
    }

    /// <summary>
    /// A <c>process</c> event: the change since the last sample. <paramref name="views"/> are the app's open windows,
    /// by their automation ids. Null once disposed. On any thread.
    /// </summary>
    public byte[]? Sample(IReadOnlyList<(long Id, IPlatformView View)> views)
    {
        lock (_lock)
        {
            return _disposed ? null : AutomationEvents.Line("process", json => Write(json, views));
        }
    }

    private void Write(Utf8JsonWriter json, IReadOnlyList<(long Id, IPlatformView View)> views)
    {
        var now = Stopwatch.GetTimestamp();
        var seconds = Stopwatch.GetElapsedTime(_time, now).TotalSeconds;
        _time = now;
        var cpu = Environment.CpuUsage.TotalTime;
        var allocated = GC.GetTotalAllocatedBytes();
        var pause = GC.GetTotalPauseDuration();
        _process.Refresh();

        json.WriteNumber("interval", Math.Round(seconds * 1000, 1));
        // Percent of one core, as Activity Monitor shows it: a process busy on two cores is at 200.
        json.WriteNumber("cpu", seconds > 0 ? Math.Round((cpu - _cpu).TotalSeconds / seconds * 100, 1) : 0);
        json.WriteNumber("cores", Environment.ProcessorCount);
        json.WriteNumber("resident", Environment.WorkingSet);
        json.WriteNumber("heap", GC.GetTotalMemory(false));
        json.WriteNumber("committed", GC.GetGCMemoryInfo().TotalCommittedBytes);
        json.WriteNumber("allocated", allocated - _allocated);
        json.WriteStartArray("collections");
        for (var generation = 0; generation < 3; generation++)
        {
            var count = GC.CollectionCount(generation);
            json.WriteNumberValue(count - _collections[generation]);
            _collections[generation] = count;
        }
        json.WriteEndArray();
        json.WriteNumber("pause", Math.Round((pause - _pause).TotalMilliseconds, 2));
        json.WriteNumber("threads", _process.Threads.Count);
        json.WriteNumber("uiWait", Math.Round(Probe(now), 1));
        _cpu = cpu;
        _allocated = allocated;
        _pause = pause;

        long gpu = 0;
        json.WriteStartArray("windows");
        foreach (var (id, view) in views)
        {
            var statistics = view.Statistics;
            gpu += statistics.GpuMemory;
            var produced = _produced.TryGetValue(view, out var before) ? statistics.Produced - before : 0;
            _produced[view] = statistics.Produced;
            json.WriteStartObject();
            json.WriteNumber("windowId", id);
            json.WriteNumber("frames", produced);
            json.WriteNumber("fps", seconds > 0 ? Math.Round(produced / seconds, 1) : 0);
            json.WriteNumber("gpu", statistics.GpuMemory);
            json.WriteString("renderer", statistics.Renderer);
            json.WriteEndObject();
        }
        json.WriteEndArray();
        json.WriteNumber("gpu", gpu);
        // Windows closed since: their counts go.
        if (_produced.Count > views.Count)
        {
            foreach (var view in _produced.Keys.Where(v => !views.Any(w => ReferenceEquals(w.View, v))).ToList()) _produced.Remove(view);
        }
    }

    /// <summary>
    /// How long, in milliseconds, work posted to the UI thread waits to run: the wait of the last probe that ran, or,
    /// while one posted is still waiting, how long it has waited if that is longer (a stuck UI thread shows a growing
    /// wait). Posts the next probe once the last has run.
    /// </summary>
    private double Probe(long now)
    {
        var posted = Interlocked.Read(ref _probePosted);
        var waiting = posted == 0 ? 0 : Stopwatch.GetElapsedTime(posted, now).TotalMilliseconds;
        var wait = Math.Max(Volatile.Read(ref _lastWait), waiting);
        if (posted == 0 && !_dispatcher.HasShutDown)
        {
            Interlocked.Exchange(ref _probePosted, now);
            _dispatcher.Post(() =>
            {
                var sent = Interlocked.Exchange(ref _probePosted, 0);
                if (sent != 0) Volatile.Write(ref _lastWait, Stopwatch.GetElapsedTime(sent).TotalMilliseconds);
            });
        }
        return wait;
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _disposed = true;
            _process.Dispose();
        }
    }
}

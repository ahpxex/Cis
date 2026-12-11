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
/// <para>
/// It runs on a timer's thread, not the UI thread, so an app whose UI thread is stuck still reports, and says how long
/// it has been stuck (<see cref="Probe"/>, called ten times a second so that short stalls between samples are seen).
/// Each sample is the change since the one before it; the first is taken when sampling starts and isn't told.
/// </para>
/// <para>
/// What it allocates to sample (reading the threads, writing the event) is left out of what the app allocated: an app
/// that allocates nothing reads as allocating nothing while it is watched. That takes the process's count with
/// <c>precise: true</c>, which stops the app's threads to add up what each has allocated in the block it was last
/// given: measured with six threads allocating, 0.14 ms (median) to 0.58 ms (worst of 200), once a second, and only
/// while a client is subscribed to the process. The count without it leaves out up to a block (about 8 KB) a thread,
/// more than an idle app allocates in a second, so the samples would say little.
/// </para>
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
    // The probe posted to the UI thread and not yet run (its timestamp), or 0; the longest wait of those that ran since
    // the last sample (its bits, so it can be swapped atomically).
    private long _probePosted;
    private long _longestWait;
    private readonly Action _probe;
    private readonly Func<long> _totalAllocated;
    // What sampling allocated after reading the total, left out of the next sample's allocation; this sample's start
    // on its thread's count, and what it allocated before reading the total, left out of this one's.
    private long _carried;
    private long _sampleStart;
    private long _beforeTotal;
    // Sampling and disposing take turns: the timer may fire again while a sample is taken, or as sampling stops.
    private readonly Lock _lock = new();
    private bool _disposed;

    /// <param name="totalAllocated">
    /// What the process has allocated in all, in bytes: <see cref="GC.GetTotalAllocatedBytes"/> unless given (a test
    /// gives its own thread's count, which other tests running beside it don't move).
    /// </param>
    public ProcessSampler(Dispatcher dispatcher, Func<long>? totalAllocated = null)
    {
        _dispatcher = dispatcher;
        _totalAllocated = totalAllocated ?? (static () => GC.GetTotalAllocatedBytes(precise: true));
        _probe = ProbeRan;
        _time = Stopwatch.GetTimestamp();
        _cpu = Environment.CpuUsage.TotalTime;
        _allocated = _totalAllocated();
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
            if (_disposed) return null;
            _sampleStart = GC.GetAllocatedBytesForCurrentThread();
            var line = Line(views);
            // What it allocated from reading the total on comes into the next sample's total.
            _carried = GC.GetAllocatedBytesForCurrentThread() - _sampleStart - _beforeTotal;
            return line;
        }
    }

    // A method of its own: the closure the lambda needs is made on entry, after the sample's start is read.
    private byte[] Line(IReadOnlyList<(long Id, IPlatformView View)> views) => AutomationEvents.Line("process", json => Write(json, views));

    private void Write(Utf8JsonWriter json, IReadOnlyList<(long Id, IPlatformView View)> views)
    {
        var now = Stopwatch.GetTimestamp();
        var seconds = Stopwatch.GetElapsedTime(_time, now).TotalSeconds;
        _time = now;
        var cpu = Environment.CpuUsage.TotalTime;
        var allocated = _totalAllocated();
        _beforeTotal = GC.GetAllocatedBytesForCurrentThread() - _sampleStart;
        var own = _carried + _beforeTotal;
        var pause = GC.GetTotalPauseDuration();
        _process.Refresh();

        json.WriteNumber("interval", Math.Round(seconds * 1000, 1));
        // Percent of one core, as Activity Monitor shows it: a process busy on two cores is at 200.
        json.WriteNumber("cpu", seconds > 0 ? Math.Round((cpu - _cpu).TotalSeconds / seconds * 100, 1) : 0);
        json.WriteNumber("cores", Environment.ProcessorCount);
        json.WriteNumber("resident", Environment.WorkingSet);
        json.WriteNumber("heap", GC.GetTotalMemory(false));
        json.WriteNumber("committed", GC.GetGCMemoryInfo().TotalCommittedBytes);
        json.WriteNumber("allocated", Math.Max(0, allocated - _allocated - own));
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
        json.WriteNumber("uiWait", Math.Round(LongestWait(now), 1));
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
    /// Posts a probe to the UI thread, unless the last is still waiting to run: how long each waits is what the
    /// samples tell. On any thread, about ten times a second; allocates nothing.
    /// </summary>
    public void Probe()
    {
        if (Interlocked.Read(ref _probePosted) != 0 || _dispatcher.HasShutDown) return;
        Interlocked.Exchange(ref _probePosted, Stopwatch.GetTimestamp());
        _dispatcher.Post(_probe);
    }

    // On the UI thread: the probe ran; its wait counts towards the longest since the last sample.
    private void ProbeRan()
    {
        var sent = Interlocked.Exchange(ref _probePosted, 0);
        if (sent == 0) return;
        var wait = Stopwatch.GetElapsedTime(sent).TotalMilliseconds;
        var longest = Interlocked.Read(ref _longestWait);
        while (wait > BitConverter.Int64BitsToDouble(longest))
        {
            var was = Interlocked.CompareExchange(ref _longestWait, BitConverter.DoubleToInt64Bits(wait), longest);
            if (was == longest) break;
            longest = was;
        }
    }

    /// <summary>
    /// The longest, in milliseconds, work posted to the UI thread waited since the last sample: of the probes that ran,
    /// and the one still waiting (a stuck UI thread shows a wait that grows from sample to sample). Starts over.
    /// </summary>
    private double LongestWait(long now)
    {
        var posted = Interlocked.Read(ref _probePosted);
        var waiting = posted == 0 ? 0 : Stopwatch.GetElapsedTime(posted, now).TotalMilliseconds;
        var ran = BitConverter.Int64BitsToDouble(Interlocked.Exchange(ref _longestWait, 0));
        return Math.Max(ran, waiting);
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

using Cis.Threading;

namespace Cis.Platform;

/// <summary>
/// An open device (<see cref="IHidDevices.OpenAsync"/>): the reports it sends come to the handler it was opened with, and
/// the app sends it reports. Used on the UI thread. Each platform's connection derives from it, and hands it the reports
/// it reads from any one thread.
/// </summary>
/// <remarks>
/// Reports wait for the UI thread in a buffer made as the device opened, so a device that sends a thousand a second
/// allocates nothing and posts one piece of work for all that wait. A UI thread kept busy for longer than the buffer
/// lasts loses the oldest (<see cref="ReportsDropped"/>): the latest say how the device is now.
/// </remarks>
public abstract class HidConnection : IDisposable
{
    /// <summary>How many reports wait for the UI thread at most: a quarter of a second of the fastest USB devices'.</summary>
    internal const int Capacity = 256;

    private readonly Dispatcher _dispatcher;
    private readonly HidReportHandler _received;
    private readonly Action<HidConnection>? _onEnded;
    private readonly Action _deliver;
    private readonly int _slot;
    private readonly byte[] _current;
    private readonly Lock _lock = new();

    // Guarded by _lock: a ring of reports, each its number, its length and room for the longest.
    private readonly byte[] _ring;
    private readonly (byte Id, int Length)[] _reports = new (byte, int)[Capacity];
    private int _first;
    private int _count;
    private bool _posted;
    private bool _ending;
    private long _dropped;

    // The last of the reports sent and asked for, which run one after another.
    private Task _requests = Task.CompletedTask;

    /// <param name="device">What is open.</param>
    /// <param name="dispatcher">The UI thread's dispatcher.</param>
    /// <param name="received">Each input report, on the UI thread.</param>
    /// <param name="ended">Told on the UI thread when the connection ended by itself.</param>
    protected HidConnection(HidDevice device, Dispatcher dispatcher, HidReportHandler received, Action<HidConnection>? ended)
    {
        ArgumentNullException.ThrowIfNull(device);
        ArgumentNullException.ThrowIfNull(dispatcher);
        ArgumentNullException.ThrowIfNull(received);
        Device = device;
        _dispatcher = dispatcher;
        _received = received;
        _onEnded = ended;
        _slot = device.MaxInputReport;
        _ring = new byte[_slot * Capacity];
        _current = new byte[_slot];
        _deliver = Deliver;
    }

    /// <summary>What is open.</summary>
    public HidDevice Device { get; }

    /// <summary>Whether the connection still is: false once disposed, or the device went away.</summary>
    public bool IsOpen { get; private set; } = true;

    /// <summary>Why the connection ended though the app didn't dispose of it; null while it is open, and for one the app disposed.</summary>
    public string? Error { get; private set; }

    /// <summary>How many reports were lost to a UI thread too busy to take them.</summary>
    public long ReportsDropped => Interlocked.Read(ref _dropped);

    /// <summary>
    /// Sends the device an output report, after those sent before; completes on the UI thread once the device has it.
    /// </summary>
    /// <param name="id">The report's number; 0 for a device whose reports have none.</param>
    /// <param name="data">What it holds, without the number; copied, and made up to the length the system wants with zeros.</param>
    /// <exception cref="ArgumentException">The data is longer than the device's output reports (<see cref="HidDevice.MaxOutputReport"/>).</exception>
    /// <exception cref="ObjectDisposedException">The connection is over.</exception>
    /// <exception cref="IOException">The device didn't take it.</exception>
    public Task SendReportAsync(byte id, ReadOnlySpan<byte> data) => Send(id, data, Device.MaxOutputReport, SendOutput);

    /// <summary>Sends the device a feature report, as <see cref="SendReportAsync"/> does an output report.</summary>
    /// <inheritdoc cref="SendReportAsync" path="/param"/>
    /// <inheritdoc cref="SendReportAsync" path="/exception"/>
    public Task SendFeatureReportAsync(byte id, ReadOnlySpan<byte> data) => Send(id, data, Device.MaxFeatureReport, SendFeature);

    /// <summary>Asks the device for a feature report: what it holds, without its number, on the UI thread.</summary>
    /// <param name="id">The report's number; 0 for a device whose reports have none.</param>
    /// <exception cref="ObjectDisposedException">The connection is over.</exception>
    /// <exception cref="IOException">The device didn't give it.</exception>
    public Task<byte[]> GetFeatureReportAsync(byte id)
    {
        CheckOpen();
        var asked = After(_requests, () => GetFeature(id));
        _requests = asked;
        return _dispatcher.Complete(asked);
    }

    /// <summary>Closes the device; nothing is told after. Called on the UI thread.</summary>
    public void Dispose()
    {
        _dispatcher.VerifyAccess();
        Finish(null, tell: false);
        GC.SuppressFinalize(this);
    }

    /// <summary>Closes the device as the platform's run ends, without telling the app.</summary>
    protected internal void EndWithRun() => Finish(null, tell: false);

    /// <summary>
    /// Sends <paramref name="report"/>, its number first (0 for a device whose reports have none), on a thread of the
    /// pool; one call at a time.
    /// </summary>
    /// <exception cref="IOException">The device didn't take it.</exception>
    protected abstract void SendOutput(byte[] report);

    /// <inheritdoc cref="SendOutput"/>
    protected abstract void SendFeature(byte[] report);

    /// <summary>The feature report numbered <paramref name="id"/>, without its number, on a thread of the pool; one call at a time.</summary>
    /// <exception cref="IOException">The device didn't give it.</exception>
    protected abstract byte[] GetFeature(byte id);

    /// <summary>
    /// Stops reading and lets the device go, once, on the UI thread. A request may still be running, or start after: it
    /// fails with an <see cref="IOException"/>.
    /// </summary>
    protected abstract void Close();

    /// <summary>Takes a report the device sent, without its number. Callable on any thread, one at a time.</summary>
    protected void Receive(byte id, ReadOnlySpan<byte> data)
    {
        // A device that sends more than it described is cut to what it described.
        if (data.Length > _slot) data = data[.._slot];
        lock (_lock)
        {
            if (_ending) return;
            if (_count == Capacity)
            {
                _first = (_first + 1) % Capacity;
                _count--;
                _dropped++;
            }
            var at = (_first + _count++) % Capacity;
            _reports[at] = (id, data.Length);
            data.CopyTo(_ring.AsSpan(at * _slot));
            if (_posted) return;
            _posted = true;
        }
        _dispatcher.Post(_deliver);
    }

    /// <summary>
    /// Says the device went away or can't be read any more: once the reports it sent before are handed over, the
    /// connection ends and the app is told. Callable on any thread; only the first counts.
    /// </summary>
    protected void End(string error)
    {
        lock (_lock)
        {
            if (_ending) return;
            _ending = true;
        }
        _dispatcher.Post(() =>
        {
            Deliver();
            Finish(error, tell: true);
        });
    }

    private void Deliver()
    {
        // Those waiting now, not those that come meanwhile: a flood leaves the UI thread its other work.
        int waiting;
        lock (_lock) waiting = _count;
        try
        {
            for (; waiting > 0 && IsOpen; waiting--)
            {
                (byte Id, int Length) report;
                lock (_lock)
                {
                    report = _reports[_first];
                    _ring.AsSpan(_first * _slot, report.Length).CopyTo(_current);
                    _first = (_first + 1) % Capacity;
                    _count--;
                }
                _received(new HidReport(report.Id, _current.AsSpan(0, report.Length)));
            }
        }
        finally
        {
            bool again;
            lock (_lock) again = _posted = _count > 0 && IsOpen;
            if (again) _dispatcher.Post(_deliver);
        }
    }

    private void Finish(string? error, bool tell)
    {
        if (!IsOpen) return;
        IsOpen = false;
        Error = error;
        lock (_lock)
        {
            _ending = true;
            _count = 0;
        }
        try
        {
            Close();
        }
        finally
        {
            if (tell) _onEnded?.Invoke(this);
        }
    }

    private Task<bool> Send(byte id, ReadOnlySpan<byte> data, int longest, Action<byte[]> send)
    {
        CheckOpen();
        if (data.Length > longest) throw new ArgumentException($"The device takes at most {longest} bytes in such a report, not {data.Length}.", nameof(data));
        var report = new byte[data.Length + 1];
        report[0] = id;
        data.CopyTo(report.AsSpan(1));
        var sent = After(_requests, () =>
        {
            send(report);
            return true;
        });
        _requests = sent;
        return _dispatcher.Complete(sent);
    }

    /// <summary>Runs <paramref name="request"/> on the pool once <paramref name="previous"/> is over, however it went.</summary>
    private static async Task<T> After<T>(Task previous, Func<T> request)
    {
        await previous.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing | ConfigureAwaitOptions.ForceYielding);
        return request();
    }

    private void CheckOpen()
    {
        _dispatcher.VerifyAccess();
        ObjectDisposedException.ThrowIf(!IsOpen, this);
    }
}

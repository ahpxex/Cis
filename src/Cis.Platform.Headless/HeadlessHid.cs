namespace Cis.Platform.Headless;

/// <summary>
/// The human interface devices connected to the computer (<see cref="IPlatform.Hid"/>), played by the test: it connects
/// and disconnects them (<see cref="Connect"/>, <see cref="Disconnect"/>), and plays the device of each connection the
/// app opens (<see cref="Connections"/>). None is connected at first. Used on the UI thread.
/// </summary>
public sealed class HeadlessHid : IHidDevices
{
    private readonly HeadlessPlatform _platform;
    private readonly List<HidDevice> _devices = new();
    private readonly List<HeadlessHidConnection> _connections = new();
    private bool _changePosted;

    internal HeadlessHid(HeadlessPlatform platform) => _platform = platform;

    /// <inheritdoc/>
    public event Action? Changed;

    /// <inheritdoc/>
    public IReadOnlyList<HidDevice> Devices { get; private set; } = [];

    /// <summary>What the app has open now, in the order it opened them.</summary>
    public IReadOnlyList<HeadlessHidConnection> Connections => [.. _connections];

    /// <summary>
    /// Why the system refuses to open a device, by asking what the test answers; null, the default or the answer, opens
    /// it. Protected devices are refused before it is asked.
    /// </summary>
    public Func<HidDevice, Exception?>? Refuses { get; set; }

    /// <summary>The user connects <paramref name="device"/>; the app is told in posted work.</summary>
    /// <exception cref="ArgumentException">A device of the same id is connected.</exception>
    public void Connect(HidDevice device)
    {
        ArgumentNullException.ThrowIfNull(device);
        if (_devices.Any(d => d.Id == device.Id)) throw new ArgumentException($"A device with the id “{device.Id}” is connected.", nameof(device));
        _devices.Add(device);
        TellChange();
    }

    /// <summary>The user disconnects the device: the app's connections to it end, told in posted work as the list's change is.</summary>
    /// <returns>Whether it was connected.</returns>
    public bool Disconnect(HidDevice device)
    {
        ArgumentNullException.ThrowIfNull(device);
        if (_devices.RemoveAll(d => d.Id == device.Id) == 0) return false;
        foreach (var connection in _connections.ToArray())
        {
            if (connection.Device.Id == device.Id) connection.DeviceGone();
        }
        TellChange();
        return true;
    }

    /// <inheritdoc/>
    public Task<HidConnection> OpenAsync(HidDevice device, HidReportHandler reportReceived, Action<HidConnection>? ended = null)
    {
        ArgumentNullException.ThrowIfNull(device);
        ArgumentNullException.ThrowIfNull(reportReceived);
        _platform.Dispatcher.VerifyAccess();
        var opened = new TaskCompletionSource<HidConnection>();
        _platform.Dispatcher.Post(() =>
        {
            var known = _devices.Find(d => d.Id == device.Id);
            var refusal = known is null
                ? HeadlessHidConnection.Gone(device)
                : known.IsProtected
                    ? new UnauthorizedAccessException($"The device “{known.Name}” is a keyboard, a pointer or a security key, which apps don't open.")
                    : Refuses?.Invoke(known);
            if (refusal is null && _platform.HasExited) refusal = new OperationCanceledException("The app ended as the device was opened.");
            if (refusal is not null)
            {
                opened.SetException(refusal);
                return;
            }
            var connection = new HeadlessHidConnection(known!, _platform, reportReceived, ended, c => _connections.Remove(c));
            _connections.Add(connection);
            opened.SetResult(connection);
        });
        return opened.Task;
    }

    /// <summary>The run ended: what the app left open is let go.</summary>
    internal void EndWithRun()
    {
        foreach (var connection in _connections.ToArray()) connection.EndRun();
    }

    private void TellChange()
    {
        // The list and the event come together, several changes at once as one, as on a desktop backend.
        if (_changePosted) return;
        _changePosted = true;
        _platform.Dispatcher.Post(() =>
        {
            _changePosted = false;
            Devices = [.. _devices];
            Changed?.Invoke();
        });
    }
}

/// <summary>A device the app opened, played by the test: it sends reports, sees those it was sent, and answers for its feature reports.</summary>
public sealed class HeadlessHidConnection : HidConnection
{
    private readonly Action<HeadlessHidConnection> _closed;
    private readonly Lock _lock = new();
    private readonly List<(byte Id, byte[] Data)> _sent = new();
    private readonly Dictionary<byte, byte[]> _features = new();
    private volatile bool _isClosed;

    internal HeadlessHidConnection(HidDevice device, HeadlessPlatform platform, HidReportHandler received, Action<HidConnection>? ended, Action<HeadlessHidConnection> closed)
        : base(device, platform.Dispatcher, received, ended) => _closed = closed;

    /// <summary>The output reports the app sent, by their number and what they held, oldest first.</summary>
    public IReadOnlyList<(byte Id, byte[] Data)> Sent
    {
        get
        {
            lock (_lock) return [.. _sent];
        }
    }

    /// <summary>Whether the device refuses every report sent to it or asked of it.</summary>
    public bool RefusesReports { get; set; }

    /// <summary>The device sends an input report; the app has it in posted work. Callable on any one thread, as a device's reports come.</summary>
    /// <param name="id">The report's number; 0 for a device whose reports have none.</param>
    /// <param name="data">What it holds, without the number.</param>
    public void SendFromDevice(byte id, ReadOnlySpan<byte> data) => Receive(id, data);

    /// <summary>What the device's feature report numbered <paramref name="id"/> holds: set by the test, or by the app sending it.</summary>
    public byte[]? this[byte id]
    {
        get
        {
            lock (_lock) return _features.GetValueOrDefault(id);
        }
        set
        {
            lock (_lock)
            {
                if (value is null) _features.Remove(id);
                else _features[id] = value;
            }
        }
    }

    internal void DeviceGone() => End(Gone(Device).Message);

    internal void EndRun() => EndWithRun();

    internal static IOException Gone(HidDevice device) => new($"The device “{device.Name}” is no longer connected.");

    /// <inheritdoc/>
    protected override void SendOutput(byte[] report)
    {
        CheckTakes();
        lock (_lock) _sent.Add((report[0], report[1..]));
    }

    /// <inheritdoc/>
    protected override void SendFeature(byte[] report)
    {
        CheckTakes();
        this[report[0]] = report[1..];
    }

    /// <inheritdoc/>
    protected override byte[] GetFeature(byte id)
    {
        CheckTakes();
        return this[id] is { } data ? [.. data] : throw new IOException($"The device “{Device.Name}” has no feature report {id}.");
    }

    /// <inheritdoc/>
    protected override void Close()
    {
        _isClosed = true;
        _closed(this);
    }

    private void CheckTakes()
    {
        if (_isClosed) throw Gone(Device);
        if (RefusesReports) throw new IOException($"The device “{Device.Name}” refused the report.");
    }
}

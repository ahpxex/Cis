using System.Runtime.InteropServices;
using Cis.Interop.ObjC;
using Cis.Threading;

namespace Cis.Platform.MacOS;

/// <summary>
/// The devices IOKit's HID manager knows. The manager is never opened: it only says which devices come and go, on the main
/// run loop, and each device the app wants is opened by itself. That matters because opening a keyboard or a mouse has
/// macOS ask the user for Input Monitoring; those are protected (<see cref="HidDevice.IsProtected"/>), so it is never asked.
/// </summary>
internal sealed unsafe class MacHid : IHidDevices, IDisposable
{
    private readonly Dispatcher _dispatcher;
    private readonly nint _manager;
    private readonly GCHandle _self;
    private readonly List<MacHidConnection> _connections = new();
    private IReadOnlyList<HidDevice>? _devices;
    private bool _changePosted;
    private bool _disposed;

    public MacHid(Dispatcher dispatcher)
    {
        _dispatcher = dispatcher;
        _self = GCHandle.Alloc(this);
        _manager = HidLib.IOHIDManagerCreate(0, 0);
        HidLib.IOHIDManagerSetDeviceMatching(_manager, 0);
        var context = GCHandle.ToIntPtr(_self);
        HidLib.IOHIDManagerRegisterDeviceMatchingCallback(_manager, &OnDevice, context);
        HidLib.IOHIDManagerRegisterDeviceRemovalCallback(_manager, &OnDevice, context);
        HidLib.IOHIDManagerScheduleWithRunLoop(_manager, CoreFoundation.CFRunLoopGetMain(), CoreFoundation.CommonModes);
    }

    public event Action? Changed;

    public IReadOnlyList<HidDevice> Devices => _devices ??= [.. Read().Select(static found => found.Device)];

    public Task<HidConnection> OpenAsync(HidDevice device, HidReportHandler reportReceived, Action<HidConnection>? ended = null)
    {
        ArgumentNullException.ThrowIfNull(device);
        ArgumentNullException.ThrowIfNull(reportReceived);
        _dispatcher.VerifyAccess();
        if (device.IsProtected) return Task.FromException<HidConnection>(HidErrors.Protected(device));
        nint handle = 0;
        foreach (var (found, native) in Read(keep: device.Id))
        {
            if (native != 0) handle = native;
            // The usages are the system's, not those of a record the app made: a keyboard isn't opened by another name.
            if (found.Id == device.Id) device = found;
        }
        if (handle == 0) return Task.FromException<HidConnection>(HidErrors.Gone(device));
        if (device.IsProtected)
        {
            CoreFoundation.CFRelease(handle);
            return Task.FromException<HidConnection>(HidErrors.Protected(device));
        }
        // Opening asks the device's driver, which may take its time, so it isn't done on the UI thread.
        var opening = Task.Run(() => HidLib.IOHIDDeviceOpen(handle, 0));
        return _dispatcher.Complete(opening, result =>
        {
            if (result != HidLib.Success)
            {
                CoreFoundation.CFRelease(handle);
                throw result is HidLib.NotPermitted or HidLib.NotPrivileged
                    ? HidErrors.NotAllowed(device)
                    : result == HidLib.ExclusiveAccess
                        ? HidErrors.InUse(device)
                        : new IOException($"{HidErrors.Named(device)} couldn't be opened: IOKit answered 0x{result:X8}.");
            }
            if (_disposed)
            {
                _ = HidLib.IOHIDDeviceClose(handle, 0);
                CoreFoundation.CFRelease(handle);
                throw new OperationCanceledException("The app ended as the device was opened.");
            }
            var connection = new MacHidConnection(device, handle, _dispatcher, reportReceived, ended, c => _connections.Remove(c));
            _connections.Add(connection);
            return (HidConnection)connection;
        });
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        foreach (var connection in _connections.ToArray()) connection.EndWithRun();
        HidLib.IOHIDManagerUnscheduleFromRunLoop(_manager, CoreFoundation.CFRunLoopGetMain(), CoreFoundation.CommonModes);
        CoreFoundation.CFRelease(_manager);
        _self.Free();
    }

    /// <summary>The devices there are, that of <paramref name="keep"/> with its IOHIDDevice, retained for the caller.</summary>
    private List<(HidDevice Device, nint Native)> Read(string? keep = null)
    {
        var read = new List<(HidDevice, nint)>();
        var set = HidLib.IOHIDManagerCopyDevices(_manager);
        if (set == 0) return read;
        try
        {
            var natives = new nint[HidLib.CFSetGetCount(set)];
            fixed (nint* values = natives) HidLib.CFSetGetValues(set, values);
            foreach (var native in natives)
            {
                if (Describe(native) is not { } device) continue;
                read.Add((device, device.Id == keep ? CoreFoundation.CFRetain(native) : 0));
            }
        }
        finally
        {
            CoreFoundation.CFRelease(set);
        }
        return read;
    }

    private static HidDevice? Describe(nint native)
    {
        ulong entry;
        if (HidLib.IORegistryEntryGetRegistryEntryID(HidLib.IOHIDDeviceGetService(native), &entry) != HidLib.Success) return null;
        // The descriptor tells the lengths without the reports' numbers, which IOKit's own maximums count.
        var descriptor = HidReportDescriptor.Parse(Property(native, "ReportDescriptor", static value =>
            CoreFoundation.CFGetTypeID(value) == CoreFoundation.CFDataGetTypeID() ? CoreFoundation.ToArray(value) : null));
        return new HidDevice(entry.ToString("X", System.Globalization.CultureInfo.InvariantCulture), Number(native, "VendorID"), Number(native, "ProductID"), Text(native, "Product"))
        {
            Manufacturer = Text(native, "Manufacturer"),
            SerialNumber = Text(native, "SerialNumber"),
            Usages = descriptor.Usages.Count > 0 ? descriptor.Usages : [new HidUsage(Number(native, "PrimaryUsagePage"), Number(native, "PrimaryUsage"))],
            MaxInputReport = descriptor.MaxInput,
            MaxOutputReport = descriptor.MaxOutput,
            MaxFeatureReport = descriptor.MaxFeature,
        };
    }

    private static string Text(nint device, string key) => Property(device, key, static value =>
        CoreFoundation.CFGetTypeID(value) == CoreFoundation.CFStringGetTypeID() ? CoreFoundation.ToManagedString(value) : null)?.Trim('\0', ' ') ?? "";

    private static ushort Number(nint device, string key) => Property(device, key, static value =>
        CoreFoundation.CFGetTypeID(value) == CoreFoundation.CFNumberGetTypeID() && CoreFoundation.TryGetInt64(value, out var number) ? (ushort)number : (ushort)0);

    private static T? Property<T>(nint device, string key, Func<nint, T?> read)
    {
        var name = CoreFoundation.CreateString(key);
        var value = HidLib.IOHIDDeviceGetProperty(device, name);
        CoreFoundation.CFRelease(name);
        return value == 0 ? default : read(value);
    }

    [UnmanagedCallersOnly]
    private static void OnDevice(nint context, int result, nint sender, nint device)
    {
        // Told once for each device, at first for each there is: the app hears of them together, in posted work.
        if (GCHandle.FromIntPtr(context).Target is not MacHid { _disposed: false, _changePosted: false } self) return;
        self._changePosted = true;
        self._dispatcher.Post(self.TellChange);
    }

    private void TellChange()
    {
        _changePosted = false;
        if (_disposed) return;
        var before = _devices;
        _devices = null;
        // The manager's first round tells of the devices already read.
        if (before is not null && before.Select(static d => d.Id).ToHashSet().SetEquals(Devices.Select(static d => d.Id))) return;
        Changed?.Invoke();
    }
}

/// <summary>
/// A device open through IOKit. Its reports come on the platform's HID thread, whose run loop does nothing else, so a UI
/// thread at work loses none.
/// </summary>
internal sealed unsafe class MacHidConnection : HidConnection
{
    private readonly nint _device;
    private readonly bool _numbered;
    private readonly Action<MacHidConnection> _closed;
    private readonly HidThread _thread;
    private readonly byte* _buffer;
    private readonly GCHandle _self;
    // Held while a report is sent or asked for, so the device isn't closed under it.
    private readonly Lock _requests = new();
    private bool _isClosed;

    /// <param name="device">What is open.</param>
    /// <param name="handle">Its IOHIDDevice, open and retained: the connection's from here on.</param>
    /// <param name="dispatcher">The UI thread's, which hears of it.</param>
    /// <param name="received">Each report.</param>
    /// <param name="ended">Told when the device went away.</param>
    /// <param name="closed">Called as the connection closes.</param>
    public MacHidConnection(HidDevice device, nint handle, Dispatcher dispatcher, HidReportHandler received, Action<HidConnection>? ended, Action<MacHidConnection> closed)
        : base(device, dispatcher, received, ended)
    {
        _device = handle;
        _closed = closed;
        _numbered = IsNumbered(handle);
        _self = GCHandle.Alloc(this);
        var room = device.MaxInputReport + 1;
        _buffer = (byte*)NativeMemory.AllocZeroed((nuint)room);
        _thread = new HidThread(runLoop =>
        {
            HidLib.IOHIDDeviceRegisterInputReportCallback(_device, _buffer, room, &OnReport, GCHandle.ToIntPtr(_self));
            HidLib.IOHIDDeviceRegisterRemovalCallback(_device, &OnRemoved, GCHandle.ToIntPtr(_self));
            HidLib.IOHIDDeviceScheduleWithRunLoop(_device, runLoop, CoreFoundation.DefaultMode);
        }, runLoop =>
        {
            HidLib.IOHIDDeviceRegisterInputReportCallback(_device, _buffer, room, null, 0);
            HidLib.IOHIDDeviceRegisterRemovalCallback(_device, null, 0);
            HidLib.IOHIDDeviceUnscheduleFromRunLoop(_device, runLoop, CoreFoundation.DefaultMode);
        });
    }

    protected override void SendOutput(byte[] report) => Set(HidLib.Output, report);

    protected override void SendFeature(byte[] report) => Set(HidLib.Feature, report);

    protected override byte[] GetFeature(byte id)
    {
        // The number comes back first when the device's reports have one.
        var report = new byte[Device.MaxFeatureReport + 1];
        report[0] = id;
        nint length = report.Length;
        lock (_requests)
        {
            if (_isClosed) throw HidErrors.Gone(Device);
            fixed (byte* bytes = report) Check(HidLib.IOHIDDeviceGetReport(_device, HidLib.Feature, id, bytes, &length));
        }
        var from = _numbered && length > 0 ? 1 : 0;
        return report[from..(int)Math.Clamp(length, from, report.Length)];
    }

    protected override void Close()
    {
        _thread.Dispose();
        _closed(this);
        // A request the device is slow to answer holds the device, not the UI thread.
        _ = Task.Run(() =>
        {
            lock (_requests)
            {
                _isClosed = true;
                _ = HidLib.IOHIDDeviceClose(_device, 0);
            }
            CoreFoundation.CFRelease(_device);
            NativeMemory.Free(_buffer);
            _self.Free();
        });
    }

    private void Set(int type, byte[] report)
    {
        lock (_requests)
        {
            if (_isClosed) throw HidErrors.Gone(Device);
            // The number is part of what is sent only when the device's reports have one.
            var from = _numbered ? 0 : 1;
            fixed (byte* bytes = report) Check(HidLib.IOHIDDeviceSetReport(_device, type, report[0], bytes + from, report.Length - from));
        }
    }

    private void Check(int result)
    {
        if (result != HidLib.Success) throw new IOException($"{HidErrors.Named(Device)} refused the report: IOKit answered 0x{result:X8}.");
    }

    private static bool IsNumbered(nint device)
    {
        var name = CoreFoundation.CreateString("ReportDescriptor");
        var value = HidLib.IOHIDDeviceGetProperty(device, name);
        CoreFoundation.CFRelease(name);
        return value != 0 && CoreFoundation.CFGetTypeID(value) == CoreFoundation.CFDataGetTypeID() && HidReportDescriptor.Parse(CoreFoundation.ToArray(value)).HasReportIds;
    }

    [UnmanagedCallersOnly]
    private static void OnReport(nint context, int result, nint sender, int type, uint id, byte* report, nint length)
    {
        if (result != HidLib.Success || GCHandle.FromIntPtr(context).Target is not MacHidConnection self) return;
        var bytes = new ReadOnlySpan<byte>(report, (int)length);
        self.Receive((byte)id, self._numbered && !bytes.IsEmpty ? bytes[1..] : bytes);
    }

    [UnmanagedCallersOnly]
    private static void OnRemoved(nint context, int result, nint sender)
    {
        if (GCHandle.FromIntPtr(context).Target is MacHidConnection self) self.End(HidErrors.Gone(self.Device).Message);
    }
}

/// <summary>A thread that runs a run loop for one device's reports, from its start until it is disposed.</summary>
internal sealed class HidThread : IDisposable
{
    private readonly ManualResetEventSlim _started = new();
    private readonly Thread _thread;
    private RunLoopSource? _stop;
    private bool _stopped;

    /// <param name="start">Run first on the thread, with its run loop.</param>
    /// <param name="stop">Run last on it.</param>
    public HidThread(Action<nint> start, Action<nint> stop)
    {
        _thread = new Thread(() =>
        {
            var runLoop = CoreFoundation.CFRunLoopGetCurrent();
            _stop = new RunLoopSource(runLoop, () => _stopped = true, static ex => Environment.FailFast("A device's thread failed as it stopped.", ex));
            start(runLoop);
            _started.Set();
            while (!_stopped)
            {
                using var pool = AutoreleasePool.Push();
                _ = CoreFoundation.CFRunLoopRunInMode(CoreFoundation.DefaultMode, double.MaxValue, 1);
            }
            stop(runLoop);
            _stop.Dispose();
        })
        {
            IsBackground = true,
            Name = "Cis HID",
        };
        _thread.Start();
        _started.Wait();
    }

    /// <summary>Ends the thread, which is over when this returns: no report comes after.</summary>
    public void Dispose()
    {
        _stop!.Signal();
        _thread.Join();
        _started.Dispose();
    }
}

using System.Runtime.InteropServices;
using Cis.Interop.Windows;
using Cis.Threading;

namespace Cis.Platform.Windows;

/// <summary>
/// The HID interfaces devices have now, as the configuration manager lists them. Windows makes one of each top-level
/// collection, so a device with several is listed for each. A device is asked what it is through a handle that neither
/// reads nor writes, which even a keyboard, the system's own, gives.
/// </summary>
internal sealed unsafe class WinHid : IHidDevices, IDisposable
{
    private readonly Dispatcher _dispatcher;
    private readonly List<WinHidConnection> _connections = new();
    private readonly GCHandle _self;
    private readonly nint _notification;
    private IReadOnlyList<HidDevice>? _devices;
    private int _changePosted;
    private bool _disposed;

    public WinHid(Dispatcher dispatcher)
    {
        _dispatcher = dispatcher;
        _self = GCHandle.Alloc(this);
        var filter = new CfgMgr32.NotifyFilter { Size = (uint)sizeof(CfgMgr32.NotifyFilter), InterfaceClass = InterfaceClass };
        nint notification;
        if (CfgMgr32.CM_Register_Notification(&filter, GCHandle.ToIntPtr(_self), &OnInterface, &notification) == CfgMgr32.Success) _notification = notification;
    }

    public event Action? Changed;

    public IReadOnlyList<HidDevice> Devices => _devices ??= [.. Paths().Select(Describe).OfType<HidDevice>()];

    private static Guid InterfaceClass
    {
        get
        {
            Guid guid;
            Hid.HidD_GetHidGuid(&guid);
            return guid;
        }
    }

    public Task<HidConnection> OpenAsync(HidDevice device, HidReportHandler reportReceived, Action<HidConnection>? ended = null)
    {
        ArgumentNullException.ThrowIfNull(device);
        ArgumentNullException.ThrowIfNull(reportReceived);
        _dispatcher.VerifyAccess();
        // As the system describes it, not a record the app made: a keyboard isn't opened by another name.
        var known = Paths().Contains(device.Id) ? Describe(device.Id) : null;
        if (known is null) return Task.FromException<HidConnection>(HidErrors.Gone(device));
        if (known.IsProtected) return Task.FromException<HidConnection>(HidErrors.Protected(known));
        return _dispatcher.Complete(Task.Run(() => WinHidConnection.OpenPath(known)), handle =>
        {
            if (_disposed)
            {
                _ = Kernel32.CloseHandle(handle);
                throw new OperationCanceledException("The app ended as the device was opened.");
            }
            var connection = new WinHidConnection(known, handle, _dispatcher, reportReceived, ended, c => _connections.Remove(c));
            _connections.Add(connection);
            return (HidConnection)connection;
        });
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_notification != 0) _ = CfgMgr32.CM_Unregister_Notification(_notification);
        foreach (var connection in _connections.ToArray()) connection.EndWithRun();
        _self.Free();
    }

    /// <summary>The paths of the interfaces there are.</summary>
    private static List<string> Paths()
    {
        var guid = InterfaceClass;
        // Another device may come between asking for the length and for the list.
        for (var attempt = 0; attempt < 8; attempt++)
        {
            uint length;
            if (CfgMgr32.CM_Get_Device_Interface_List_SizeW(&length, &guid, null, 0) != CfgMgr32.Success) return [];
            var buffer = new char[length];
            uint result;
            fixed (char* p = buffer) result = CfgMgr32.CM_Get_Device_Interface_ListW(&guid, null, p, length, 0);
            if (result == CfgMgr32.BufferSmall) continue;
            return result == CfgMgr32.Success ? [.. new string(buffer).Split('\0', StringSplitOptions.RemoveEmptyEntries)] : [];
        }
        return [];
    }

    private static HidDevice? Describe(string path)
    {
        var handle = Kernel32.CreateFileW(path, 0, Kernel32.FILE_SHARE_READ_WRITE, null, Kernel32.OPEN_EXISTING, 0, 0);
        if (handle == Kernel32.INVALID_HANDLE_VALUE) return null;
        try
        {
            var attributes = new HiddAttributes { Size = (uint)sizeof(HiddAttributes) };
            nint preparsed;
            if (Hid.HidD_GetAttributes(handle, &attributes) == 0 || Hid.HidD_GetPreparsedData(handle, &preparsed) == 0) return null;
            HidpCaps caps;
            var read = Hid.HidP_GetCaps(preparsed, &caps);
            _ = Hid.HidD_FreePreparsedData(preparsed);
            if (read != Hid.Success) return null;
            return new HidDevice(path, attributes.VendorId, attributes.ProductId, Text(handle, &Hid.HidD_GetProductString))
            {
                Manufacturer = Text(handle, &Hid.HidD_GetManufacturerString),
                SerialNumber = Text(handle, &Hid.HidD_GetSerialNumberString),
                Usages = [new HidUsage(caps.UsagePage, caps.Usage)],
                MaxInputReport = Math.Max(0, caps.InputReportByteLength - 1),
                MaxOutputReport = Math.Max(0, caps.OutputReportByteLength - 1),
                MaxFeatureReport = Math.Max(0, caps.FeatureReportByteLength - 1),
            };
        }
        finally
        {
            _ = Kernel32.CloseHandle(handle);
        }
    }

    private static string Text(nint handle, delegate*<nint, char*, uint, byte> read)
    {
        // USB's strings are 126 characters at most, and the drivers refuse a buffer over 4093 bytes.
        const int Room = 128;
        var buffer = stackalloc char[Room];
        if (read(handle, buffer, Room * sizeof(char)) == 0) return "";
        buffer[Room - 1] = '\0';
        return new string(buffer).Trim();
    }

    [UnmanagedCallersOnly]
    private static uint OnInterface(nint notification, nint context, uint action, nint data, uint size)
    {
        // On a thread of the system's; several changes at once are told together.
        if (GCHandle.FromIntPtr(context).Target is WinHid self && Interlocked.Exchange(ref self._changePosted, 1) == 0) self._dispatcher.Post(self.TellChange);
        return 0;
    }

    private void TellChange()
    {
        Volatile.Write(ref _changePosted, 0);
        if (_disposed) return;
        _devices = null;
        if (_connections.Count > 0)
        {
            // One that sends nothing isn't being read, which is how the others learn that they are gone.
            var paths = Paths();
            foreach (var connection in _connections.ToArray())
            {
                if (!paths.Contains(connection.Device.Id)) connection.DeviceGone();
            }
        }
        Changed?.Invoke();
    }
}

/// <summary>A device open to read and write, read by a thread of its own that waits for a report or for the connection's end.</summary>
internal sealed unsafe class WinHidConnection : HidConnection
{
    /// <summary>How long the device has to take an output report: one that hangs mustn't hold those after it forever.</summary>
    private const uint WriteMilliseconds = 5000;

    private readonly nint _device;
    private readonly ManualResetEvent _stop = new(false);
    private readonly Action<WinHidConnection> _closed;
    private readonly Thread _reader;
    // Held while a report is sent or asked for, so the handle isn't closed under it.
    private readonly Lock _requests = new();
    private bool _isClosed;

    /// <param name="device">What is open.</param>
    /// <param name="handle">Its handle, for overlapped reads and writes: the connection's from here on.</param>
    /// <param name="dispatcher">The UI thread's, which hears of it.</param>
    /// <param name="received">Each report.</param>
    /// <param name="ended">Told when the device went away.</param>
    /// <param name="closed">Called as the connection closes.</param>
    public WinHidConnection(HidDevice device, nint handle, Dispatcher dispatcher, HidReportHandler received, Action<HidConnection>? ended, Action<WinHidConnection> closed)
        : base(device, dispatcher, received, ended)
    {
        _device = handle;
        _closed = closed;
        _ = Hid.HidD_SetNumInputBuffers(handle, 64);
        _reader = new Thread(Read) { IsBackground = true, Name = "Cis HID" };
        _reader.Start();
    }

    /// <summary>Opens <paramref name="device"/> to read and write, shared with others.</summary>
    /// <exception cref="UnauthorizedAccessException">The system keeps it.</exception>
    /// <exception cref="IOException">It is gone, or another app has it to itself.</exception>
    public static nint OpenPath(HidDevice device)
    {
        var handle = Kernel32.CreateFileW(device.Id, Kernel32.GENERIC_READ_WRITE, Kernel32.FILE_SHARE_READ_WRITE, null, Kernel32.OPEN_EXISTING, Kernel32.FILE_FLAG_OVERLAPPED, 0);
        if (handle != Kernel32.INVALID_HANDLE_VALUE) return handle;
        var error = Marshal.GetLastPInvokeError();
        throw error switch
        {
            Kernel32.ERROR_ACCESS_DENIED => HidErrors.NotAllowed(device),
            Kernel32.ERROR_SHARING_VIOLATION => HidErrors.InUse(device),
            Kernel32.ERROR_FILE_NOT_FOUND or Kernel32.ERROR_PATH_NOT_FOUND => HidErrors.Gone(device),
            _ => new IOException($"{HidErrors.Named(device)} couldn't be opened: {Marshal.GetPInvokeErrorMessage(error)}"),
        };
    }

    /// <summary>The system no longer lists the device.</summary>
    public void DeviceGone() => End(HidErrors.Gone(Device).Message);

    protected override void SendOutput(byte[] report)
    {
        using var done = new ManualResetEvent(false);
        lock (_requests)
        {
            if (_isClosed) throw HidErrors.Gone(Device);
            // Windows takes output reports only as long as the longest.
            var bytes = Padded(report, Device.MaxOutputReport);
            var overlapped = new Kernel32.Overlapped { Event = done.SafeWaitHandle.DangerousGetHandle() };
            uint written = 0;
            int ok;
            fixed (byte* p = bytes)
            {
                ok = Kernel32.WriteFile(_device, p, (uint)bytes.Length, null, &overlapped);
                if (ok == 0 && Marshal.GetLastPInvokeError() == Kernel32.ERROR_IO_PENDING)
                {
                    if (!done.WaitOne((int)WriteMilliseconds)) _ = Kernel32.CancelIoEx(_device, &overlapped);
                    ok = Kernel32.GetOverlappedResult(_device, &overlapped, &written, 1);
                }
            }
            if (ok == 0) throw Refused();
        }
    }

    protected override void SendFeature(byte[] report)
    {
        lock (_requests)
        {
            if (_isClosed) throw HidErrors.Gone(Device);
            var bytes = Padded(report, Device.MaxFeatureReport);
            fixed (byte* p = bytes)
            {
                if (Hid.HidD_SetFeature(_device, p, (uint)bytes.Length) == 0) throw Refused();
            }
        }
    }

    protected override byte[] GetFeature(byte id)
    {
        var report = new byte[Device.MaxFeatureReport + 1];
        report[0] = id;
        lock (_requests)
        {
            if (_isClosed) throw HidErrors.Gone(Device);
            fixed (byte* p = report)
            {
                if (Hid.HidD_GetFeature(_device, p, (uint)report.Length) == 0) throw Refused();
            }
        }
        return report[1..];
    }

    protected override void Close()
    {
        _stop.Set();
        _reader.Join();
        _stop.Dispose();
        _closed(this);
        // A request the device is slow to answer holds the handle, not the UI thread.
        _ = Task.Run(() =>
        {
            lock (_requests)
            {
                _isClosed = true;
                _ = Kernel32.CloseHandle(_device);
            }
        });
    }

    private static byte[] Padded(byte[] report, int longest)
    {
        if (report.Length == longest + 1) return report;
        var padded = new byte[longest + 1];
        report.CopyTo(padded, 0);
        return padded;
    }

    private IOException Refused() => new($"{HidErrors.Named(Device)} refused the report: {Marshal.GetPInvokeErrorMessage(Marshal.GetLastPInvokeError())}");

    private void Read()
    {
        // Nothing to wait for but the end: that such a device went away is known from the list of devices (DeviceGone).
        if (Device.MaxInputReport == 0)
        {
            _stop.WaitOne();
            return;
        }
        var length = (uint)Device.MaxInputReport + 1;
        using var done = new ManualResetEvent(false);
        var buffer = (byte*)NativeMemory.Alloc(length);
        try
        {
            var handles = stackalloc nint[2];
            handles[0] = _stop.SafeWaitHandle.DangerousGetHandle();
            handles[1] = done.SafeWaitHandle.DangerousGetHandle();
            while (true)
            {
                var overlapped = new Kernel32.Overlapped { Event = handles[1] };
                uint read = 0;
                if (Kernel32.ReadFile(_device, buffer, length, null, &overlapped) == 0 && Marshal.GetLastPInvokeError() != Kernel32.ERROR_IO_PENDING)
                {
                    End(HidErrors.Gone(Device).Message);
                    return;
                }
                var stopped = Kernel32.WaitForMultipleObjects(2, handles, 0, Kernel32.INFINITE) == Kernel32.WAIT_OBJECT_0;
                if (stopped) _ = Kernel32.CancelIoEx(_device, &overlapped);
                // Over in either case before the buffer is used, or let go.
                var ok = Kernel32.GetOverlappedResult(_device, &overlapped, &read, 1);
                if (stopped) return;
                if (ok == 0)
                {
                    End(HidErrors.Gone(Device).Message);
                    return;
                }
                if (read > 0) Receive(buffer[0], new ReadOnlySpan<byte>(buffer + 1, (int)read - 1));
            }
        }
        finally
        {
            NativeMemory.Free(buffer);
        }
    }
}

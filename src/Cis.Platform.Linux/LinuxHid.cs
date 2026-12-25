using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using Cis.Interop.Linux;
using Cis.Threading;

namespace Cis.Platform.Linux;

/// <summary>
/// The devices the kernel gives raw access to: what sysfs says of each <c>hidraw</c>, and its node in <c>/dev</c>, which
/// the user may open where a udev rule gives it to them (desktops give few; an app's package installs a rule for its
/// device). Devices coming and going are seen in <c>/dev</c>, where a rule's change of a node's mode is too.
/// </summary>
/// <remarks>In a Flatpak without <c>--device=all</c> there are no nodes: the devices are listed and none opens.</remarks>
internal sealed class LinuxHid : IHidDevices, IDisposable
{
    private readonly Dispatcher _dispatcher;
    private readonly string _nodes;
    private readonly string _sysfs;
    private readonly FileSystemWatcher? _watcher;
    private readonly List<LinuxHidConnection> _connections = new();
    private IReadOnlyList<HidDevice>? _devices;
    private int _changePosted;
    private bool _disposed;

    /// <param name="dispatcher">The UI thread's, which hears of the devices.</param>
    /// <param name="nodes">Where the devices' nodes are.</param>
    /// <param name="sysfs">Where the kernel tells of them.</param>
    public LinuxHid(Dispatcher dispatcher, string nodes = "/dev", string sysfs = "/sys/class/hidraw")
    {
        _dispatcher = dispatcher;
        _nodes = nodes;
        _sysfs = sysfs;
        try
        {
            _watcher = new FileSystemWatcher(nodes, "hidraw*") { NotifyFilter = NotifyFilters.FileName | NotifyFilters.Attributes };
            _watcher.Created += OnNode;
            _watcher.Changed += OnNode;
            _watcher.Deleted += OnNode;
            _watcher.EnableRaisingEvents = true;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException)
        {
            // No watch left to the user, or nothing to watch: the devices there are at first are all the app hears of.
            Console.Error.WriteLine($"cis: Devices connected later aren't seen: {ex.Message}");
        }
    }

    public event Action? Changed;

    public IReadOnlyList<HidDevice> Devices => _devices ??= Read(_sysfs);

    public Task<HidConnection> OpenAsync(HidDevice device, HidReportHandler reportReceived, Action<HidConnection>? ended = null)
    {
        ArgumentNullException.ThrowIfNull(device);
        ArgumentNullException.ThrowIfNull(reportReceived);
        _dispatcher.VerifyAccess();
        // As the kernel describes it, not a record the app made: a keyboard isn't opened by another name.
        var found = IsNode(device.Id) ? Describe(_sysfs, device.Id) : null;
        if (found is not { } known) return Task.FromException<HidConnection>(HidErrors.Gone(device));
        if (known.Device.IsProtected) return Task.FromException<HidConnection>(HidErrors.Protected(known.Device));
        var path = System.IO.Path.Combine(_nodes, device.Id);
        var opening = Task.Run(() => LinuxHidConnection.OpenNode(path, known.Device));
        return _dispatcher.Complete(opening, fd =>
        {
            if (_disposed)
            {
                _ = Libc.close(fd);
                throw new OperationCanceledException("The app ended as the device was opened.");
            }
            var connection = new LinuxHidConnection(known.Device, fd, known.IsNumbered, _dispatcher, reportReceived, ended, c => _connections.Remove(c));
            _connections.Add(connection);
            return (HidConnection)connection;
        });
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _watcher?.Dispose();
        foreach (var connection in _connections.ToArray()) connection.EndWithRun();
    }

    /// <summary>The devices under <paramref name="sysfs"/>, by their nodes' numbers.</summary>
    internal static IReadOnlyList<HidDevice> Read(string sysfs)
    {
        var devices = new List<HidDevice>();
        if (!Directory.Exists(sysfs)) return devices;
        foreach (var entry in Directory.EnumerateFileSystemEntries(sysfs).Select(System.IO.Path.GetFileName).Order(StringComparer.Ordinal))
        {
            if (entry is not null && IsNode(entry) && Describe(sysfs, entry) is { } found) devices.Add(found.Device);
        }
        return devices;
    }

    private static bool IsNode(string id) => id.StartsWith("hidraw", StringComparison.Ordinal) && id.Length > 6 && id.AsSpan(6).IndexOfAnyExceptInRange('0', '9') < 0;

    /// <summary>What sysfs says of the device whose node is <paramref name="id"/>; null when it went away.</summary>
    private static (HidDevice Device, bool IsNumbered)? Describe(string sysfs, string id)
    {
        var folder = System.IO.Path.Combine(sysfs, id, "device");
        try
        {
            ushort vendor = 0, product = 0;
            string name = "", serial = "";
            foreach (var line in File.ReadLines(System.IO.Path.Combine(folder, "uevent")))
            {
                var (key, value) = line.IndexOf('=') is > 0 and var at ? (line[..at], line[(at + 1)..]) : (line, "");
                switch (key)
                {
                    case "HID_ID":
                        // The bus, the vendor and the product, in hexadecimal: 0003:0000046D:0000C52B.
                        if (value.Split(':') is [_, var v, var p])
                        {
                            _ = uint.TryParse(v, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var vendorId);
                            _ = uint.TryParse(p, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var productId);
                            (vendor, product) = ((ushort)vendorId, (ushort)productId);
                        }
                        break;
                    case "HID_NAME": name = value.Trim(); break;
                    case "HID_UNIQ": serial = value.Trim(); break;
                }
            }
            var descriptor = HidReportDescriptor.Parse(ReadDescriptor(System.IO.Path.Combine(folder, "report_descriptor")));
            var device = new HidDevice(id, vendor, product, name)
            {
                SerialNumber = serial,
                Usages = descriptor.Usages,
                MaxInputReport = descriptor.MaxInput,
                MaxOutputReport = descriptor.MaxOutput,
                MaxFeatureReport = descriptor.MaxFeature,
            };
            return (device, descriptor.HasReportIds);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// Reads until the end, not as many bytes as the file says it has, as <see cref="File.ReadAllBytes(string)"/> insists
    /// on: sysfs says 4096 of every descriptor.
    /// </summary>
    private static byte[] ReadDescriptor(string path)
    {
        using var file = File.OpenRead(path);
        using var bytes = new MemoryStream();
        file.CopyTo(bytes);
        return bytes.ToArray();
    }

    private void OnNode(object sender, FileSystemEventArgs e)
    {
        // On the watcher's thread; several changes at once are told together.
        if (Interlocked.Exchange(ref _changePosted, 1) == 0) _dispatcher.Post(TellChange);
    }

    private void TellChange()
    {
        Volatile.Write(ref _changePosted, 0);
        if (_disposed) return;
        _devices = null;
        Changed?.Invoke();
    }
}

/// <summary>A device's node, read by a thread of its own that waits for a report or for the connection's end.</summary>
internal sealed unsafe class LinuxHidConnection : HidConnection
{
    private readonly int _device;
    private readonly int _stop;
    private readonly bool _numbered;
    private readonly Action<LinuxHidConnection> _closed;
    private readonly Thread _reader;
    // Held while a report is sent or asked for, so the descriptor isn't closed under it.
    private readonly Lock _requests = new();
    private bool _isClosed;

    /// <param name="device">What is open.</param>
    /// <param name="fd">Its node, open: the connection's from here on.</param>
    /// <param name="isNumbered">Whether its reports start with their number.</param>
    /// <param name="dispatcher">The UI thread's, which hears of it.</param>
    /// <param name="received">Each report.</param>
    /// <param name="ended">Told when the device went away.</param>
    /// <param name="closed">Called as the connection closes.</param>
    public LinuxHidConnection(HidDevice device, int fd, bool isNumbered, Dispatcher dispatcher, HidReportHandler received,
        Action<HidConnection>? ended, Action<LinuxHidConnection> closed)
        : base(device, dispatcher, received, ended)
    {
        _device = fd;
        _numbered = isNumbered;
        _closed = closed;
        _stop = Libc.eventfd(0, Libc.EFD_CLOEXEC | Libc.EFD_NONBLOCK);
        _reader = new Thread(Read) { IsBackground = true, Name = "Cis HID" };
        _reader.Start();
    }

    /// <summary>Opens the device's node at <paramref name="path"/> to read and write.</summary>
    /// <exception cref="UnauthorizedAccessException">The user may not.</exception>
    /// <exception cref="IOException">It is gone, or can't be opened.</exception>
    public static int OpenNode(string path, HidDevice device)
    {
        int fd, error;
        fixed (byte* p = Encoding.UTF8.GetBytes(path + '\0'))
        {
            fd = Libc.open(p, Libc.O_RDWR | Libc.O_CLOEXEC | Libc.O_NONBLOCK, 0);
            error = Marshal.GetLastPInvokeError();
        }
        if (fd >= 0) return fd;
        throw error switch
        {
            Libc.EACCES => HidErrors.NotAllowed(device),
            Libc.ENOENT => HidErrors.Gone(device),
            _ => new IOException($"{HidErrors.Named(device)} couldn't be opened: {Marshal.GetPInvokeErrorMessage(error)}."),
        };
    }

    // A write's first byte is the number, 0 for a device whose reports have none; the kernel then leaves it out.
    protected override void SendOutput(byte[] report) => Request(() =>
    {
        fixed (byte* bytes = report) return (int)Libc.write(_device, bytes, (nuint)report.Length);
    });

    protected override void SendFeature(byte[] report)
    {
        if (report.Length > Libc.MaxIoctlBytes) throw new IOException($"A feature report of {report.Length} bytes is longer than Linux passes on.");
        _ = Request(() =>
        {
            fixed (byte* bytes = report) return Libc.ioctl(_device, Libc.HidSetFeature(report.Length), bytes);
        });
    }

    protected override byte[] GetFeature(byte id)
    {
        var report = new byte[Math.Min(Device.MaxFeatureReport + 1, Libc.MaxIoctlBytes)];
        report[0] = id;
        var length = Request(() =>
        {
            fixed (byte* bytes = report) return Libc.ioctl(_device, Libc.HidGetFeature(report.Length), bytes);
        });
        return report[1..Math.Clamp(length, 1, report.Length)];
    }

    protected override void Close()
    {
        var one = 1L;
        _ = Libc.write(_stop, &one, sizeof(long));
        _reader.Join();
        _closed(this);
        // A request the device is slow to answer holds the descriptor, not the UI thread.
        _ = Task.Run(() =>
        {
            lock (_requests)
            {
                _isClosed = true;
                _ = Libc.close(_device);
                _ = Libc.close(_stop);
            }
        });
    }

    private int Request(Func<int> request)
    {
        lock (_requests)
        {
            if (_isClosed) throw HidErrors.Gone(Device);
            var done = request();
            return done >= 0 ? done : throw new IOException($"{HidErrors.Named(Device)} refused the report: {Marshal.GetPInvokeErrorMessage(Marshal.GetLastPInvokeError())}.");
        }
    }

    private void Read()
    {
        var room = Device.MaxInputReport + 1;
        var buffer = new byte[room];
        var polled = stackalloc Libc.PollFd[2];
        while (true)
        {
            polled[0] = new Libc.PollFd { Fd = _device, Events = Libc.POLLIN };
            polled[1] = new Libc.PollFd { Fd = _stop, Events = Libc.POLLIN };
            if (Libc.poll(polled, 2, -1) < 0) continue; // Interrupted by a signal.
            if (polled[1].Revents != 0) return;
            nint length;
            fixed (byte* bytes = buffer) length = Libc.read(_device, bytes, (nuint)room);
            if (length > 0)
            {
                var report = buffer.AsSpan(0, (int)length);
                if (_numbered) Receive(report[0], report[1..]);
                else Receive(0, report);
            }
            else if ((polled[0].Revents & ~Libc.POLLIN) != 0 || length == 0 || Marshal.GetLastPInvokeError() is not (Libc.EAGAIN or Libc.EINTR))
            {
                // POLLHUP and POLLERR, or a read that fails: the device was unplugged.
                End(HidErrors.Gone(Device).Message);
                return;
            }
        }
    }
}

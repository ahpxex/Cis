using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;
using Cis.Interop.Linux;
using Path = System.IO.Path;

namespace Cis.Platform.Linux.Tests;

/// <summary>
/// Devices through <see cref="LinuxHid"/>: listed from a sysfs tree made here, and read and written on a FIFO in a
/// device node's place, which gives back what is written to it. Where the user may use <c>/dev/uhid</c>, a device of the
/// tests' own is made in the kernel and spoken to as a real one; <c>CIS_REQUIRE_UHID=1</c> (CI's Linux job, which loads
/// the module) makes it fail rather than skip without.
/// </summary>
public sealed class HidTests : IDisposable
{
    // Reports 1 (4 bytes in, 2 out) and 2 (3 bytes of feature), of the vendor's own page.
    private static readonly byte[] s_descriptor =
    [
        0x06, 0x00, 0xFF, 0x09, 0x01, 0xA1, 0x01, 0x75, 0x08, 0x15, 0x00, 0x26, 0xFF, 0x00,
        0x85, 0x01, 0x95, 0x04, 0x09, 0x02, 0x81, 0x02, 0x95, 0x02, 0x09, 0x03, 0x91, 0x02,
        0x85, 0x02, 0x95, 0x03, 0x09, 0x04, 0xB1, 0x02, 0xC0,
    ];

    private readonly string _folder = Directory.CreateTempSubdirectory("cis-hid-").FullName;
    private readonly UiThread _ui = new();

    private string Nodes => Path.Combine(_folder, "dev");

    private string Sysfs => Path.Combine(_folder, "sys");

    public HidTests() => Directory.CreateDirectory(Nodes);

    public void Dispose()
    {
        _ui.Dispose();
        Directory.Delete(_folder, recursive: true);
    }

    [Fact]
    public void Devices_are_read_from_sysfs_and_what_isnt_one_is_left_out()
    {
        Describe("hidraw0", "0003:0000046D:0000C52B", "Pad", "A1", s_descriptor);
        Describe("hidraw1", "0005:000005AC:00000267", "Keys", "", [0x05, 0x01, 0x09, 0x06, 0xA1, 0x01, 0xC0]);
        Directory.CreateDirectory(Path.Combine(Sysfs, "hidraw2")); // Going away: no description any more.
        Describe("other", "0003:00000001:00000001", "", "", s_descriptor);
        var devices = LinuxHid.Read(Sysfs);
        Assert.Equal(["hidraw0", "hidraw1"], devices.Select(static d => d.Id));
        Assert.Equal((0x046D, 0xC52B, "Pad", "A1"), (devices[0].VendorId, devices[0].ProductId, devices[0].Name, devices[0].SerialNumber));
        Assert.Equal((4, 2, 3), (devices[0].MaxInputReport, devices[0].MaxOutputReport, devices[0].MaxFeatureReport));
        Assert.Equal([false, true], devices.Select(static d => d.IsProtected));
        Assert.Empty(LinuxHid.Read(Path.Combine(_folder, "none")));
    }

    [Fact]
    public async Task Reports_are_read_and_written_until_the_connection_closes()
    {
        Describe("hidraw0", "0003:0000046D:0000C52B", "Pad", "", s_descriptor);
        MakeFifo(Path.Combine(Nodes, "hidraw0"));
        using var hid = await _ui.Run(() => new LinuxHid(_ui.Dispatcher, Nodes, Sysfs));
        var received = new Recorder<string>();
        var connection = await _ui.Run(() => hid.OpenAsync(hid.Devices[0], report => received.Add($"{report.Id}:{Convert.ToHexString(report.Data)}")));
        // Written with its number first, and read back as a report of that number.
        await _ui.Run(() => connection.SendReportAsync(1, [0xAB, 0xCD]));
        _ = await received.WaitAsync(static item => item == "1:ABCD");
        // A FIFO has no feature reports: the kernel's refusal is told.
        await Assert.ThrowsAsync<IOException>(() => _ui.Run(() => connection.GetFeatureReportAsync(2)));
        await _ui.Run(connection.Dispose);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => _ui.Run(() => connection.SendReportAsync(1, [1])));
        _ui.ThrowIfFailed();
    }

    [Fact]
    public async Task What_cant_be_opened_says_why()
    {
        Describe("hidraw0", "0003:0000046D:0000C52B", "Pad", "", s_descriptor);
        Describe("hidraw1", "0003:000005AC:00000267", "Keys", "", [0x05, 0x01, 0x09, 0x06, 0xA1, 0x01, 0xC0]);
        using var hid = await _ui.Run(() => new LinuxHid(_ui.Dispatcher, Nodes, Sysfs));
        var devices = await _ui.Run(() => hid.Devices);
        // Listed and without a node, as in a sandbox.
        await Assert.ThrowsAsync<IOException>(() => _ui.Run(() => hid.OpenAsync(devices[0], static _ => { })));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => _ui.Run(() => hid.OpenAsync(devices[1], static _ => { })));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => _ui.Run(() => hid.OpenAsync(devices[1] with { Usages = [] }, static _ => { })));
        await Assert.ThrowsAsync<IOException>(() => _ui.Run(() => hid.OpenAsync(devices[0] with { Id = "../hidraw0" }, static _ => { })));

        MakeFifo(Path.Combine(Nodes, "hidraw0"));
        File.SetUnixFileMode(Path.Combine(Nodes, "hidraw0"), UnixFileMode.None);
        if (Environment.IsPrivilegedProcess) return; // Root opens anything.
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => _ui.Run(() => hid.OpenAsync(devices[0], static _ => { })));
    }

    [Fact]
    public async Task Devices_connected_and_disconnected_are_told_of()
    {
        using var hid = await _ui.Run(() => new LinuxHid(_ui.Dispatcher, Nodes, Sysfs));
        var changes = new Recorder<int>();
        Assert.Empty(await _ui.Run(() => hid.Devices));
        await _ui.Run(() => hid.Changed += () => changes.Add(hid.Devices.Count));
        Describe("hidraw3", "0003:0000046D:0000C52B", "Pad", "", s_descriptor);
        File.WriteAllText(Path.Combine(Nodes, "hidraw3"), "");
        _ = await changes.WaitAsync(static item => item == 1);
        Directory.Delete(Path.Combine(Sysfs, "hidraw3"), recursive: true);
        File.Delete(Path.Combine(Nodes, "hidraw3"));
        _ = await changes.WaitAsync(static item => item == 0);
    }

    [Fact]
    public async Task A_device_in_the_kernel_is_found_spoken_to_and_unplugged()
    {
        var uhid = OpenUhid();
        if (uhid < 0)
        {
            if (Environment.GetEnvironmentVariable("CIS_REQUIRE_UHID") == "1") Assert.Fail($"/dev/uhid can't be opened: {Marshal.GetLastPInvokeErrorMessage()}.");
            Assert.Skip("Needs /dev/uhid (sudo modprobe uhid) and the right to use it and the hidraw nodes.");
        }
        var name = $"Cis test pad {Environment.ProcessId}";
        using var device = new KernelDevice(uhid, name, s_descriptor);
        using var hid = await _ui.Run(() => new LinuxHid(_ui.Dispatcher));
        var found = await WaitForAsync(hid, name);
        Assert.Equal((0x1209, 0x0001, "serial 7"), (found.VendorId, found.ProductId, found.SerialNumber));
        Assert.Equal((4, 2, 3), (found.MaxInputReport, found.MaxOutputReport, found.MaxFeatureReport));

        var received = new Recorder<string>();
        var ended = new Recorder<string>();
        var connection = await OpenAsync(hid, found, report => received.Add($"{report.Id}:{Convert.ToHexString(report.Data)}"), c => ended.Add(c.Error!));
        device.Send([1, 0x10, 0x20, 0x30, 0x40]);
        _ = await received.WaitAsync(static item => item == "1:10203040");
        await _ui.Run(() => connection.SendReportAsync(1, [0xAB, 0xCD]));
        _ = await device.Received.WaitAsync(static item => item == "output 01ABCD");
        await _ui.Run(() => connection.SendFeatureReportAsync(2, [7, 8, 9]));
        _ = await device.Received.WaitAsync(static item => item == "feature 02070809");
        Assert.Equal([7, 8, 9], await _ui.Run(() => connection.GetFeatureReportAsync(2)));

        device.Unplug();
        _ = await ended.WaitAsync(item => item == $"“{name}” is no longer connected.");
        _ui.ThrowIfFailed();
    }

    private async Task<HidDevice> WaitForAsync(LinuxHid hid, string name)
    {
        var appeared = new Recorder<HidDevice>();
        await _ui.Run(() =>
        {
            hid.Changed += Look;
            Look();
        });
        return await appeared.WaitAsync(static _ => true);

        void Look()
        {
            if (hid.Devices.FirstOrDefault(d => d.Name == name) is { } device) appeared.Add(device);
        }
    }

    /// <summary>Opens the device once udev gave it to the user, a moment after it appeared.</summary>
    private async Task<HidConnection> OpenAsync(LinuxHid hid, HidDevice device, HidReportHandler received, Action<HidConnection> ended)
    {
        for (var left = 100; ; left--)
        {
            try
            {
                return await _ui.Run(() => hid.OpenAsync(device, received, ended));
            }
            catch (Exception ex) when (left > 0 && ex is (UnauthorizedAccessException or IOException))
            {
                await Task.Delay(50, TestContext.Current.CancellationToken);
            }
        }
    }

    private void Describe(string node, string id, string name, string serial, byte[] descriptor)
    {
        var folder = Directory.CreateDirectory(Path.Combine(Sysfs, node, "device")).FullName;
        File.WriteAllText(Path.Combine(folder, "uevent"), $"DRIVER=hid-generic\nHID_ID={id}\nHID_NAME={name}\nHID_PHYS=usb-1/input0\nHID_UNIQ={serial}\nMODALIAS=hid:b0003\n");
        File.WriteAllBytes(Path.Combine(folder, "report_descriptor"), descriptor);
    }

    private static void MakeFifo(string path)
    {
        using var made = System.Diagnostics.Process.Start("mkfifo", ["-m", "600", path]);
        made.WaitForExit();
        Assert.Equal(0, made.ExitCode);
    }

    private static unsafe int OpenUhid()
    {
        fixed (byte* path = "/dev/uhid\0"u8) return Libc.open(path, Libc.O_RDWR | Libc.O_CLOEXEC | Libc.O_NONBLOCK, 0);
    }

    /// <summary>A device made through <c>/dev/uhid</c> (linux/uhid.h), which keeps its feature report and tells what it is sent.</summary>
    private sealed unsafe class KernelDevice : IDisposable
    {
        private const int EventBytes = 4 + 4372;
        private const uint Destroy = 1, Output = 6, GetReport = 9, GetReportReply = 10, Create2 = 11, Input2 = 12, SetReport = 13, SetReportReply = 14;

        private readonly int _uhid;
        private readonly Thread _thread;
        private volatile bool _stopping;
        private byte[] _feature = [2, 0, 0, 0];

        public KernelDevice(int uhid, string name, byte[] descriptor)
        {
            _uhid = uhid;
            Write(Create2, u =>
            {
                Encoding.UTF8.GetBytes(name, u);
                Encoding.UTF8.GetBytes("serial 7", u.AsSpan(192));
                BinaryPrimitives.WriteUInt16LittleEndian(u.AsSpan(256), (ushort)descriptor.Length);
                BinaryPrimitives.WriteUInt16LittleEndian(u.AsSpan(258), 3); // BUS_USB
                BinaryPrimitives.WriteUInt32LittleEndian(u.AsSpan(260), 0x1209); // pid.codes' vendor number, for tests.
                BinaryPrimitives.WriteUInt32LittleEndian(u.AsSpan(264), 0x0001);
                descriptor.CopyTo(u, 276);
            });
            _thread = new Thread(Answer) { IsBackground = true, Name = "Kernel device" };
            _thread.Start();
        }

        public Recorder<string> Received { get; } = new();

        public void Send(byte[] report) => Write(Input2, u =>
        {
            BinaryPrimitives.WriteUInt16LittleEndian(u, (ushort)report.Length);
            report.CopyTo(u, 2);
        });

        public void Unplug() => Write(Destroy, static _ => { });

        public void Dispose()
        {
            _stopping = true;
            _thread.Join();
            _ = Libc.close(_uhid);
        }

        private void Answer()
        {
            var buffer = new byte[EventBytes];
            while (!_stopping)
            {
                var polled = new Libc.PollFd { Fd = _uhid, Events = Libc.POLLIN };
                if (Libc.poll(&polled, 1, 20) <= 0) continue;
                nint length;
                fixed (byte* p = buffer) length = Libc.read(_uhid, p, EventBytes);
                if (length < 4) continue;
                var u = buffer.AsSpan(4);
                var id = u[..4].ToArray();
                switch (BinaryPrimitives.ReadUInt32LittleEndian(buffer))
                {
                    case Output:
                        Received.Add($"output {Convert.ToHexString(u[..BinaryPrimitives.ReadUInt16LittleEndian(u[4096..])])}");
                        break;
                    case GetReport:
                        Write(GetReportReply, reply =>
                        {
                            id.CopyTo(reply, 0);
                            BinaryPrimitives.WriteUInt16LittleEndian(reply.AsSpan(6), (ushort)_feature.Length);
                            _feature.CopyTo(reply, 8);
                        });
                        break;
                    case SetReport:
                        _feature = u.Slice(8, BinaryPrimitives.ReadUInt16LittleEndian(u[6..])).ToArray();
                        Write(SetReportReply, reply => id.CopyTo(reply, 0));
                        Received.Add($"feature {Convert.ToHexString(_feature)}");
                        break;
                }
            }
        }

        private void Write(uint type, Action<byte[]> fill)
        {
            var body = new byte[EventBytes - 4];
            fill(body);
            var bytes = new byte[EventBytes];
            BinaryPrimitives.WriteUInt32LittleEndian(bytes, type);
            body.CopyTo(bytes, 4);
            fixed (byte* p = bytes) Assert.Equal(EventBytes, Libc.write(_uhid, p, EventBytes));
        }
    }
}

namespace Cis.Platform;

/// <summary>
/// The human interface devices connected to the computer that an app speaks to itself (<see cref="IPlatform.Hid"/>):
/// macro pads, foot switches, scales, lamps, and whatever else describes itself as HID without the system having a use
/// for it. Used on the UI thread; everything it tells comes there.
/// </summary>
/// <remarks>
/// <para>
/// Keyboards, mice and security keys are listed but never opened (<see cref="HidDevice.IsProtected"/>), as in browsers:
/// what they report is what the user types into every app. Game controllers have an interface of their own, in the
/// layout games expect.
/// </para>
/// <para>
/// A device with several interfaces is listed once for each, as systems do; Windows also splits an interface into its
/// top-level collections.
/// </para>
/// </remarks>
public interface IHidDevices
{
    /// <summary>The devices connected now, in no particular order; the list given stays as it was, a new one replaces it.</summary>
    IReadOnlyList<HidDevice> Devices { get; }

    /// <summary>
    /// A device was connected or disconnected: <see cref="Devices"/> is another list. On Linux also when the system gave
    /// the user a device, which udev does a moment after it is connected: one that didn't open then may now.
    /// </summary>
    event Action? Changed;

    /// <summary>
    /// Opens <paramref name="device"/>, off the UI thread; the task completes in work posted to the UI dispatcher. The
    /// connection lasts until it is disposed, the device is disconnected or the app ends.
    /// </summary>
    /// <param name="device">One of <see cref="Devices"/>.</param>
    /// <param name="reportReceived">Each input report the device sends, in order, on the UI thread.</param>
    /// <param name="ended">Told once, on the UI thread, when the connection ended though the app didn't dispose of it (<see cref="HidConnection.Error"/>).</param>
    /// <exception cref="UnauthorizedAccessException">
    /// The device is protected (<see cref="HidDevice.IsProtected"/>), or the system doesn't let the user open it: on
    /// Linux, a device no udev rule gives them.
    /// </exception>
    /// <exception cref="IOException">The device is gone, or couldn't be opened (another app has it to itself).</exception>
    Task<HidConnection> OpenAsync(HidDevice device, HidReportHandler reportReceived, Action<HidConnection>? ended = null);
}

/// <summary>What a device, or a part of it, is for: a usage of a usage page, as the USB HID usage tables number them.</summary>
public readonly record struct HidUsage(ushort Page, ushort Id)
{
    /// <summary>The page of pointers, mice, keyboards, joysticks and system controls (generic desktop).</summary>
    public const ushort GenericDesktopPage = 0x01;

    /// <summary>The page of security keys (FIDO).</summary>
    public const ushort FidoPage = 0xF1D0;

    /// <summary>Whether what it reports is the user's input to every app, or their credentials: a pointer, mouse, keyboard, keypad, system control or security key.</summary>
    public bool IsProtected => Page == FidoPage || Page == GenericDesktopPage && Id is 0x01 or 0x02 or 0x06 or 0x07 or 0x80;

    public override string ToString() => $"{Page:X4}:{Id:X4}";
}

/// <summary>A human interface device connected to the computer (<see cref="IHidDevices.Devices"/>).</summary>
/// <param name="Id">Names the device among those connected, until it is disconnected; not kept from one connection to the next.</param>
/// <param name="VendorId">Who makes it, by their USB (or Bluetooth) vendor number.</param>
/// <param name="ProductId">Which of the vendor's products it is.</param>
/// <param name="Name">What the device calls itself; empty when it doesn't.</param>
public sealed record HidDevice(string Id, ushort VendorId, ushort ProductId, string Name)
{
    /// <summary>The maker's name, as the device gives it; empty when it doesn't, or the system doesn't pass it on.</summary>
    public string Manufacturer { get; init; } = "";

    /// <summary>What tells it from others of its kind; empty for the many devices without one.</summary>
    public string SerialNumber { get; init; } = "";

    /// <summary>What the device is for: the usage of each of its top-level collections.</summary>
    public IReadOnlyList<HidUsage> Usages { get; init; } = [];

    /// <summary>The longest input report's data, in bytes, without the report's number; 0 for a device that sends none.</summary>
    public int MaxInputReport { get; init; }

    /// <summary>The longest output report's data, in bytes, without the report's number; 0 for a device that takes none.</summary>
    public int MaxOutputReport { get; init; }

    /// <summary>The longest feature report's data, in bytes, without the report's number; 0 for a device that has none.</summary>
    public int MaxFeatureReport { get; init; }

    /// <summary>Whether it is a keyboard, a pointer or a security key, wholly or in part, which an app can't open (<see cref="HidUsage.IsProtected"/>).</summary>
    public bool IsProtected => Usages.Any(static usage => usage.IsProtected);
}

/// <summary>A report a device sent. <paramref name="data"/> is the connection's own buffer: read, or copied, before the handler returns.</summary>
/// <param name="id">The report's number; 0 for a device whose reports have none.</param>
/// <param name="data">What it holds, without the number.</param>
public readonly ref struct HidReport(byte id, ReadOnlySpan<byte> data)
{
    /// <summary>The report's number; 0 for a device whose reports have none.</summary>
    public byte Id { get; } = id;

    /// <summary>What it holds, without the number.</summary>
    public ReadOnlySpan<byte> Data { get; } = data;
}

/// <summary>Takes a report a device sent (<see cref="IHidDevices.OpenAsync"/>).</summary>
public delegate void HidReportHandler(HidReport report);

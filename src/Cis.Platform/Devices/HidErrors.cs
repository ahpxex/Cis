namespace Cis.Platform;

/// <summary>What the platforms say when a device can't be opened or used, the same everywhere.</summary>
internal static class HidErrors
{
    public static string Named(HidDevice device) => device.Name.Length > 0 ? $"“{device.Name}”" : $"The device {device.VendorId:X4}:{device.ProductId:X4}";

    public static UnauthorizedAccessException Protected(HidDevice device) =>
        new($"{Named(device)} is a keyboard, a pointer or a security key: what it reports is the user's input to every app, so apps don't open it.");

    public static UnauthorizedAccessException NotAllowed(HidDevice device) => new($"The system doesn't let the user's apps open {Named(device)}.");

    public static IOException Gone(HidDevice device) => new($"{Named(device)} is no longer connected.");

    public static IOException InUse(HidDevice device) => new($"Another app has {Named(device)} to itself.");
}

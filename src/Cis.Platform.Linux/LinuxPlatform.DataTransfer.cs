namespace Cis.Platform.Linux;

/// <summary>The primary selection.</summary>
public sealed partial class LinuxPlatform
{
    /// <summary>The primary selection, where the compositor has the protocol for it; null where it hasn't.</summary>
    public IClipboard? PrimarySelection => _wayland is { } wayland ? wayland.PrimarySelection : throw new InvalidOperationException("The platform is not running.");
}

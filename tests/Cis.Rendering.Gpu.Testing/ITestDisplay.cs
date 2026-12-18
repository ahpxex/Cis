namespace Cis.Rendering.Gpu.Testing;

/// <summary>
/// A display stand-in for a backend's presenting renderer: an offscreen image the renderer's frames are presented
/// into, as they would be into a window, which the shared tests read back.
/// </summary>
public interface ITestDisplay : IDisposable
{
    /// <summary>Whether the display takes a frame now; while false, acquiring its image fails, as for a hidden window.</summary>
    bool Available { get; set; }

    /// <summary>How many frames were presented to it.</summary>
    int Presented { get; }

    /// <summary>What the display shows: <paramref name="width"/> x <paramref name="height"/> premultiplied BGRA8 pixels.</summary>
    byte[] Read(int width, int height);
}

using Cis.Interop.Windows;

namespace Cis.Rendering.D3D11;

/// <summary>
/// Where a renderer that draws for a display puts finished frames: a window's swap chain
/// (<see cref="SwapChainPresenter"/>), or a stand-in in tests. Called on the renderer's thread, in the order
/// <see cref="Attach"/> once, then for each shown frame <see cref="Resize"/> when the size changed,
/// <see cref="TryAcquire"/>, and <see cref="Present"/> once the frame is drawn into what was acquired.
/// </summary>
/// <remarks>
/// The presenter holds no view of its buffers for the renderer: the backend makes the render target view of each
/// buffer acquired, and releases it before it asks for a <see cref="Resize"/>, which a swap chain can only do while
/// nothing refers to its buffers.
/// </remarks>
internal unsafe interface ID3D11Presenter : IDisposable
{
    /// <summary>The renderer draws with <paramref name="device"/>; acquired buffers must belong to it.</summary>
    void Attach(ID3D11Device* device);

    /// <summary>The size of the buffers in pixels; 0 x 0 before the first <see cref="Resize"/>.</summary>
    int Width { get; }

    /// <inheritdoc cref="Width"/>
    int Height { get; }

    /// <summary>
    /// Makes the buffers <paramref name="width"/> x <paramref name="height"/> BGRA8 pixels. The caller holds no
    /// reference to a buffer acquired before. Throws when the system can't, unless the device was removed, which the
    /// next frame finds out.
    /// </summary>
    void Resize(int width, int height);

    /// <summary>
    /// Takes the buffer to put the next frame in, waiting until the display can take another frame; the caller owns a
    /// reference to it. False when none comes in time (the display is not taking frames): the frame is drawn but not
    /// shown.
    /// </summary>
    bool TryAcquire(out ID3D11Texture2D* buffer);

    /// <summary>
    /// Shows the buffer acquired last once the work queued before is done. Returns the system's result: a success
    /// (which may be <see cref="Dxgi.StatusOccluded"/>), <see cref="Dxgi.ErrorDeviceRemoved"/> or
    /// <see cref="Dxgi.ErrorDeviceReset"/> when the device is gone, or another failure.
    /// </summary>
    int Present();
}

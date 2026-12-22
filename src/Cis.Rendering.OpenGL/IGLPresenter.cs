namespace Cis.Rendering.OpenGL;

/// <summary>
/// Where a renderer that draws for a display puts finished frames: a Wayland surface, through an EGL window surface
/// the renderer makes on the presenter's <c>wl_egl_window</c>. The platform makes the presenter for a window and paces
/// its frames; the renderer owns it once made and disposes it.
/// </summary>
/// <remarks>
/// <para>
/// The renderer makes its EGL display on <see cref="NativeDisplay"/> (<c>EGL_PLATFORM_WAYLAND_KHR</c>) and its window
/// surface on <see cref="NativeWindow"/>, when it is made, on the thread that makes it. After that every call comes
/// from the thread drawing the frame, with the renderer's context current, in this order for each frame shown:
/// <see cref="Resize"/> when the frame's size differs from <see cref="Width"/> x <see cref="Height"/>,
/// <see cref="TryAcquire"/>, then, once the frame is drawn into the window's framebuffer, <see cref="Presenting"/>
/// right before the renderer swaps the buffers (<c>eglSwapBuffers</c>, which attaches the new buffer to the
/// <c>wl_surface</c> and commits it). The window surface is bound to the context only between
/// <see cref="TryAcquire"/> and the swap: binding it is when EGL takes the window's next buffer, so the window must
/// have the frame's size by then, and a frame that isn't shown takes none.
/// </para>
/// <para>
/// The renderer swaps with a swap interval of 0, so EGL never waits for the compositor's frame callbacks itself: the
/// platform paces frames, asking for a <c>wl_surface.frame</c> callback in <see cref="Presenting"/>, whose request is
/// committed with the buffer, and waiting for it in <see cref="TryAcquire"/>. Any other state that must change with the
/// buffer in one commit (the buffer scale, a viewport's destination, the opaque region) is set in
/// <see cref="Presenting"/> too.
/// </para>
/// <para>
/// The framebuffer's pixels are premultiplied BGRA (an ARGB8888 buffer with alpha) and its rows are shown bottom first,
/// as GL draws them; the renderer turns its frames over as it draws them into it, so the window shows them upright.
/// </para>
/// <para>
/// When the renderer is disposed it destroys its window surface, then disposes the presenter, which destroys the
/// <c>wl_egl_window</c> (and may destroy the <c>wl_surface</c>); the platform must dispose its renderers before it
/// disconnects the <c>wl_display</c>, as the EGL display made on it is terminated with the last of them.
/// </para>
/// </remarks>
internal interface IGLPresenter : IDisposable
{
    /// <summary>The <c>wl_display*</c> the window's surface belongs to.</summary>
    nint NativeDisplay { get; }

    /// <summary>The <c>wl_egl_window*</c> the renderer makes its window surface on, alive until <see cref="IDisposable.Dispose"/>.</summary>
    nint NativeWindow { get; }

    /// <summary>The size of the window's buffers in pixels.</summary>
    int Width { get; }

    /// <inheritdoc cref="Width"/>
    int Height { get; }

    /// <summary>
    /// The radius the window's corners are cut to, in pixels, 0 for square ones: outside it the window's pixels are
    /// transparent. The frame itself stays whole (<see cref="GLRenderer"/>'s pixels as read back): the corners are cut
    /// as it is copied into the window. Read for each frame shown; a frame shown only for a new radius must be asked to
    /// draw something, as one with no damage isn't shown.
    /// </summary>
    float CornerRadius { get; }

    /// <summary>
    /// Makes the window's buffers <paramref name="width"/> x <paramref name="height"/> pixels from the next frame drawn
    /// (<c>wl_egl_window_resize</c>), after which <see cref="Width"/> and <see cref="Height"/> say so.
    /// </summary>
    void Resize(int width, int height);

    /// <summary>
    /// Waits until the display can take another frame. False when none comes in time (the window is hidden or the
    /// compositor isn't taking frames): the frame is drawn but not shown, and a later frame shows it.
    /// </summary>
    bool TryAcquire();

    /// <summary>
    /// The frame is drawn into the window's framebuffer and is about to be swapped: the last moment to add requests to
    /// the commit that carries it.
    /// </summary>
    void Presenting();
}

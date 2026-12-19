using System.Runtime.InteropServices;

namespace Cis.Interop.Windows;

/// <summary>
/// DirectComposition: a tree of visuals the compositor draws over a window, each showing a composition swap chain's
/// frames with their alpha, so what is behind the window shows through where the frame is transparent. A window made
/// with <see cref="User32.WS_EX_NOREDIRECTIONBITMAP"/> has nothing of its own under the tree.
/// </summary>
internal static unsafe partial class DComp
{
    private const string Library = "dcomp.dll";

    [LibraryImport(Library)]
    public static partial int DCompositionCreateDevice(IDXGIDevice* dxgiDevice, Guid* iid, void** device);

    /// <summary>
    /// Makes a device that composes surfaces of <paramref name="device"/>'s (an <c>ID3D11Device</c>, which every one is
    /// an <see cref="IDXGIDevice"/>); the caller owns it.
    /// </summary>
    public static IDCompositionDevice* CreateDevice(IUnknown* device)
    {
        var iid = IDXGIDevice.Iid;
        IDXGIDevice* dxgiDevice;
        Com.ThrowIfFailed(device->QueryInterface(&iid, (void**)&dxgiDevice), "QueryInterface (IDXGIDevice)");
        try
        {
            iid = IDCompositionDevice.Iid;
            IDCompositionDevice* composition;
            Com.ThrowIfFailed(DCompositionCreateDevice(dxgiDevice, &iid, (void**)&composition), nameof(DCompositionCreateDevice));
            return composition;
        }
        finally
        {
            Com.Release(ref dxgiDevice);
        }
    }
}

/// <summary>
/// Makes and commits a composition's targets and visuals (IDCompositionDevice). Slots follow the Windows SDK's
/// <c>dcomp.h</c>: IUnknown's 0 to 2, then <c>Commit</c>, <c>WaitForCommitCompletion</c>, <c>GetFrameStatistics</c>,
/// <c>CreateTargetForHwnd</c>, <c>CreateVisual</c>.
/// </summary>
internal unsafe struct IDCompositionDevice
{
    public static Guid Iid => new(0xc37ea93a, 0xe7aa, 0x450d, 0xb1, 0x6f, 0x97, 0x46, 0xcb, 0x04, 0x07, 0xf3);

    /// <summary>Hands what was changed since the last commit to the compositor, as one change.</summary>
    public int Commit() =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IDCompositionDevice*, int>)Com.Slot(ref this, 3))(Com.This(ref this));

    /// <summary>
    /// The target that shows a visual tree over <paramref name="window"/>, above the window's own content when
    /// <paramref name="topmost"/>; the caller owns it. A window has one target of each kind.
    /// </summary>
    public int CreateTargetForHwnd(nint window, bool topmost, IDCompositionTarget** target) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IDCompositionDevice*, nint, int, IDCompositionTarget**, int>)Com.Slot(ref this, 6))(
            Com.This(ref this), window, topmost ? 1 : 0, target);

    /// <summary>A visual, which the caller owns.</summary>
    public int CreateVisual(IDCompositionVisual** visual) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IDCompositionDevice*, IDCompositionVisual**, int>)Com.Slot(ref this, 7))(Com.This(ref this), visual);
}

/// <summary>Where a visual tree is shown: over a window (IDCompositionTarget).</summary>
internal unsafe struct IDCompositionTarget
{
    /// <summary>The visual at the tree's root; null for none.</summary>
    public int SetRoot(IDCompositionVisual* visual) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IDCompositionTarget*, IDCompositionVisual*, int>)Com.Slot(ref this, 3))(Com.This(ref this), visual);
}

/// <summary>
/// A visual (IDCompositionVisual). Slots follow <c>dcomp.h</c>, where each setter that takes an animation or a value
/// has two slots (the animation's first): offsets 3 to 6, transforms 7 to 9, effect 10, interpolation 11, border 12,
/// clip 13 and 14, then <c>SetContent</c>.
/// </summary>
internal unsafe struct IDCompositionVisual
{
    /// <summary>What the visual shows: a composition swap chain, or null for nothing.</summary>
    public int SetContent(IUnknown* content) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IDCompositionVisual*, IUnknown*, int>)Com.Slot(ref this, 15))(Com.This(ref this), content);
}

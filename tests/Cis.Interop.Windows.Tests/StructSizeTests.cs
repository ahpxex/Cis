namespace Cis.Interop.Windows.Tests;

/// <summary>
/// The structures passed to Windows by pointer have the sizes the Windows SDK's headers give them (64-bit), so a field
/// left out, misplaced or of the wrong width shows here rather than as memory the system reads or writes past.
/// </summary>
public class StructSizeTests
{
    [Fact]
    public unsafe void Structures_have_the_sizes_of_the_SDK_headers()
    {
        Assert.Equal(8, sizeof(nint));
        Assert.Equal(8, sizeof(User32.POINT));
        Assert.Equal(16, sizeof(User32.RECT));
        Assert.Equal(48, sizeof(User32.MSG));
        Assert.Equal(80, sizeof(User32.WNDCLASSEXW));
        Assert.Equal(80, sizeof(User32.CREATESTRUCTW));
        Assert.Equal(40, sizeof(User32.MINMAXINFO));
        Assert.Equal(44, sizeof(User32.WINDOWPLACEMENT));
        Assert.Equal(24, sizeof(User32.TRACKMOUSEEVENT));
        Assert.Equal(104, sizeof(User32.MONITORINFOEXW));
        Assert.Equal(220, sizeof(User32.DEVMODEW));
        Assert.Equal(840, sizeof(User32.DISPLAY_DEVICEW));
        Assert.Equal(72, sizeof(User32.PAINTSTRUCT));
        Assert.Equal(292, sizeof(Dwm.DWM_TIMING_INFO));
        Assert.Equal(40, sizeof(Gdi32.BITMAPINFOHEADER));
        Assert.Equal(96, sizeof(User32.POINTER_INFO));
        Assert.Equal(120, sizeof(User32.POINTER_PEN_INFO));
        Assert.Equal(144, sizeof(User32.POINTER_TOUCH_INFO));
        Assert.Equal(152, sizeof(User32.POINTER_TYPE_INFO));
        Assert.Equal(92, sizeof(User32.LOGFONTW));
        Assert.Equal(504, sizeof(User32.NONCLIENTMETRICSW));
        Assert.Equal(24, sizeof(DWriteFontProperty));
        Assert.Equal(8, sizeof(DWriteFontAxisValue));
        Assert.Equal(48, sizeof(DxgiSwapChainDesc1));
    }
}

using Cis.Platform;

namespace Cis.UI;

/// <summary>
/// What a window draws of itself rather than the system, over its content and its popups: its minimize, maximize and
/// close buttons, where the system draws none over an overlaid title bar (<see cref="IPlatformView.HandlerDrawsWindowButtons"/>).
/// A root of the window's of its own, laid out across the title bar's strip (the top of the safe area), the buttons at
/// its right end.
/// </summary>
/// <remarks>
/// It is the window's, not the app's: it never takes focus, and assistive technology reads what is in it after the
/// content and the popups. It takes no presses itself: where nothing in it is, a press goes on to what is under it (the
/// content, or the title bar that moves the window).
/// </remarks>
internal sealed class WindowChrome : Element
{
    public WindowChrome(Window window, bool drawsButtons)
    {
        if (drawsButtons)
        {
            Buttons = new WindowButtons(window);
            AddChild(Buttons);
        }
    }

    /// <summary>The window's buttons, where it draws them.</summary>
    public WindowButtons? Buttons { get; }

    protected override Size MeasureOverride(Size available)
    {
        var height = float.IsFinite(available.Height) ? available.Height : 0;
        Buttons?.Measure(new Size(float.PositiveInfinity, height));
        return new Size(float.IsFinite(available.Width) ? available.Width : Buttons?.DesiredSize.Width ?? 0, height);
    }

    protected override void ArrangeOverride(Rect content)
    {
        if (Buttons is not { } buttons) return;
        var width = buttons.DesiredSize.Width;
        buttons.Arrange(new Rect(content.Right - width, content.Y, width, content.Height));
    }
}

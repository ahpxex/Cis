using Cis.Graphics;

namespace Cis.Platform.Tests;

/// <summary>The mouse's event stream a backend builds with <see cref="PointerTracker"/>.</summary>
public class PointerTrackerTests
{
    [Fact]
    public void A_pointer_enters_before_it_acts_and_leaves_only_once_released()
    {
        var handler = new RecordingHandler();
        var pointer = new PointerTracker(handler);
        var t = TimeSpan.Zero;
        pointer.Pressed(PointerButtons.Primary, new Point(1, 1), PointerType.Mouse, KeyModifiers.None, 1, t, 1);
        pointer.Moved(new Point(2, 2), PointerType.Mouse, KeyModifiers.None, 1, t);
        pointer.Exited(new Point(-5, 2), KeyModifiers.None, t); // dragged out of the view
        pointer.Moved(new Point(-9, 2), PointerType.Mouse, KeyModifiers.None, 1, t);
        pointer.Pressed(PointerButtons.Secondary, new Point(-9, 2), PointerType.Mouse, KeyModifiers.None, 1, t, 1);
        pointer.Released(PointerButtons.Primary, new Point(-9, 2), PointerType.Mouse, KeyModifiers.None, t, 1);
        pointer.Released(PointerButtons.Secondary, new Point(-9, 2), PointerType.Mouse, KeyModifiers.None, t, 1);
        pointer.Released(PointerButtons.Secondary, new Point(-9, 2), PointerType.Mouse, KeyModifiers.None, t, 1); // not held: ignored

        Assert.Equal(
            ["Enter None", "Down Primary", "Move Primary", "Move Primary", "Down Primary, Secondary", "Up Secondary", "Up None", "Leave None"],
            handler.Pointers.Select(p => $"{p.Kind} {p.Buttons}"));
        Assert.All(handler.Pointers, p => Assert.Equal(PointerTracker.MousePointerId, p.PointerId));
        Assert.Equal([0f, 0.5f, 0.5f, 0.5f, 0.5f, 0f, 0f, 0f], handler.Pointers.Select(p => p.Pressure));
        Assert.False(pointer.IsHovering);
    }

    [Fact]
    public void Returning_inside_during_a_drag_cancels_the_leave_and_a_lost_press_is_cancelled()
    {
        var handler = new RecordingHandler();
        var pointer = new PointerTracker(handler);
        var t = TimeSpan.Zero;
        pointer.Entered(new Point(1, 1), KeyModifiers.None, t);
        pointer.Pressed(PointerButtons.Primary, new Point(1, 1), PointerType.Pen, KeyModifiers.None, 0.8f, t, 1);
        pointer.Exited(new Point(-1, 1), KeyModifiers.None, t);
        pointer.Entered(new Point(1, 1), KeyModifiers.None, t);
        pointer.Released(PointerButtons.Primary, new Point(1, 1), PointerType.Pen, KeyModifiers.None, t, 1);
        Assert.True(pointer.IsHovering);
        pointer.Pressed(PointerButtons.Middle, new Point(3, 3), PointerType.Mouse, KeyModifiers.Alt, 1, t, 2);
        pointer.Exited(new Point(-1, 1), KeyModifiers.None, t);
        pointer.Cancel(t);

        Assert.Equal(["Enter", "Down", "Up", "Down", "Cancel", "Leave"], handler.Pointers.Select(p => p.Kind.ToString()));
        Assert.Equal((PointerType.Pen, PointerTracker.PenPointerId, 0.8f), (handler.Pointers[1].Type, handler.Pointers[1].PointerId, handler.Pointers[1].Pressure));
        Assert.Equal(new Point(3, 3), handler.Pointers[^1].Position);
        // Presses carry the backend's count of presses in a row; other events none.
        Assert.Equal([0, 1, 1, 2, 0, 0], handler.Pointers.Select(p => p.ClickCount));
        Assert.Equal(PointerButtons.None, pointer.Buttons);
    }

    private sealed class RecordingHandler : IViewHandler
    {
        public List<PointerEvent> Pointers { get; } = [];

        public void OnPointer(in PointerEvent e) => Pointers.Add(e);

        public void OnMetricsChanged(in ViewMetrics metrics)
        {
        }

        public void OnColorSchemeChanged(ColorScheme scheme)
        {
        }

        public void OnScrollBarStyleChanged(ScrollBarStyle style)
        {
        }

        public void OnReducesMotionChanged(bool reduces)
        {
        }

        public void OnContrastChanged(in ContrastPreference contrast)
        {
        }

        public void OnTextScaleChanged(float scale)
        {
        }

        public void OnPopupPlaced(Rect? bounds)
        {
        }

        public void OnPlacementChanged(in WindowPlacement placement)
        {
        }

        public WindowRegion HitTestWindow(Point position) => WindowRegion.Content;

        public void OnScroll(in ScrollEvent e)
        {
        }

        public void OnGesture(in GestureEvent e)
        {
        }

        public DropEffects OnDrag(in DragEvent e) => DropEffects.None;

        public bool OnEditCommand(EditCommand command, bool perform) => false;

        public bool OnKey(in KeyEvent e) => false;

        public void OnFocusChanged(bool focused)
        {
        }

        public void OnVisibilityChanged(bool visible)
        {
        }

        public Rect? OnFrame(Scene target, in FrameTiming timing) => null;

        public bool OnCloseRequested() => true;

        public void OnClosed()
        {
        }

        public IAccessibilityTree? Accessibility => null;
    }
}

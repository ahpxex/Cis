using System.Numerics;

namespace Cis.Platform.Headless.Tests;

public partial class HeadlessTests
{
    [Fact]
    public void A_view_with_the_keyboard_holds_the_pointer_until_it_loses_it()
    {
        var platform = new HeadlessPlatform();
        var handler = new RecordingHandler();
        var view = (HeadlessView)platform.CreateView(new ViewOptions(), handler);

        Assert.False(view.TrySetPointerLock(PointerLock.Locked));
        view.SetFocus(true);
        Assert.True(view.TrySetPointerLock(PointerLock.Locked));
        Assert.Equal(PointerLock.Locked, view.PointerLock);

        // How far the mouse moved arrives, with the buttons held, and no moves.
        view.SendPointer(new PointerEvent { Kind = PointerEventKind.Down, Position = new Point(5, 5), ChangedButton = PointerButtons.Primary, Buttons = PointerButtons.Primary, ClickCount = 1 });
        view.SendPointerMotion(new Vector2(3, -4), KeyModifiers.Shift);
        var motion = Assert.Single(handler.Motions);
        Assert.Equal((new Vector2(3, -4), PointerButtons.Primary, KeyModifiers.Shift), (motion.Delta, motion.Buttons, motion.Modifiers));
        Assert.Throws<InvalidOperationException>(() => view.SendPointer(new PointerEvent { Kind = PointerEventKind.Move, Position = new Point(9, 9) }));

        // The keyboard going takes the pointer along, told before.
        handler.Calls.Clear();
        view.SetFocus(false);
        Assert.Equal(["pointer lock ended", "focus False"], handler.Calls);
        Assert.Equal(PointerLock.None, view.PointerLock);
        Assert.Throws<InvalidOperationException>(() => view.SendPointerMotion(Vector2.One));

        // Letting go itself isn't told; confined, moves go on as ever.
        view.SetFocus(true);
        Assert.True(view.TrySetPointerLock(PointerLock.Confined));
        handler.Calls.Clear();
        view.SendPointer(new PointerEvent { Kind = PointerEventKind.Move, Position = new Point(9, 9) });
        Assert.True(view.TrySetPointerLock(PointerLock.None));
        Assert.Equal(["pointer Move"], handler.Calls);
    }

    [Fact]
    public void A_platform_can_hold_the_pointer_in_some_ways_only_and_never_for_a_view_it_passes_through()
    {
        var platform = new HeadlessPlatform(new HeadlessOptions { PointerLocks = [PointerLock.Locked] });
        var view = (HeadlessView)platform.CreateView(new ViewOptions(), new RecordingHandler());
        view.SetFocus(true);
        Assert.False(view.TrySetPointerLock(PointerLock.Confined));
        Assert.True(view.TrySetPointerLock(PointerLock.Locked));

        var through = (HeadlessView)platform.CreateView(new ViewOptions { IgnoresPointer = true, Transparent = true }, new RecordingHandler());
        through.SetFocus(true);
        Assert.False(through.TrySetPointerLock(PointerLock.Locked));
    }
}

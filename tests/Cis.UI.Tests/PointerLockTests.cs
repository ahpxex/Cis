using System.Numerics;
using Cis.Platform;
using Cis.Platform.Headless;
using Cis.Reactive;
using static Cis.UI.Markup;

namespace Cis.UI.Tests;

/// <summary>The mouse pointer held by a window: its motion to one element, and when it is let go.</summary>
public class PointerLockTests
{
    private static UIHarness Look(List<Vector2> moved, Prop<bool>? visible = null, HeadlessOptions? options = null)
    {
        var ui = new UIHarness(Window("Look", size: new Size(200, 100), content: () => StackPanel(content: () =>
        {
            Box(height: 50, background: Colors.Blue, visible: visible, accessibilityLabel: "Scene",
                onPointerDown: e => e.LockPointer(e.Source),
                onPointerMotion: e => moved.Add(e.Delta),
                onPointerUp: e => e.ReleasePointer());
        })), options);
        ui.View.SetFocus(true);
        ui.Frames();
        return ui;
    }

    [Fact]
    public void An_element_locks_the_pointer_while_pressed_and_hears_how_far_the_mouse_moves()
    {
        var moved = new List<Vector2>();
        using var ui = Look(moved);
        ui.Down(10, 10);
        Assert.Equal(PointerLock.Locked, ui.View.PointerLock);
        Assert.Equal(PointerLock.Locked, ui.Window.PointerLock);
        Assert.NotNull(ui.Window.PointerLockElement);

        ui.View.SendPointerMotion(new Vector2(500, 0));
        ui.View.SendPointerMotion(new Vector2(500, -7));
        Assert.Equal([new Vector2(500, 0), new Vector2(500, -7)], moved);

        ui.Up(10, 10);
        Assert.Equal(PointerLock.None, ui.View.PointerLock);
        Assert.Equal(PointerLock.None, ui.Window.PointerLock);
        Assert.Null(ui.Window.PointerLockElement);
    }

    [Fact]
    public void The_pointer_is_let_go_as_the_window_loses_the_keyboard_and_as_the_element_goes()
    {
        var visible = new Signal<bool>(true);
        using var ui = Look([], visible);
        ui.Down(10, 10);
        ui.View.SetFocus(false);
        Assert.Equal(PointerLock.None, ui.Window.PointerLock);
        Assert.Null(ui.Window.PointerLockElement);

        ui.View.SetFocus(true);
        ui.Down(10, 10);
        Assert.Equal(PointerLock.Locked, ui.Window.PointerLock);
        visible.Value = false;
        Assert.Equal(PointerLock.None, ui.View.PointerLock);
        Assert.Equal(PointerLock.None, ui.Window.PointerLock);
    }

    [Fact]
    public void A_window_that_cant_hold_the_pointer_says_so()
    {
        using var ui = Look([], options: new HeadlessOptions { PointerLocks = [PointerLock.Locked] });
        Assert.False(ui.Window.ConfinePointer());
        Assert.Equal(PointerLock.None, ui.Window.PointerLock);
        ui.View.SetFocus(false);
        Assert.False(ui.Window.LockPointer(ui.Window.HitTest(new Point(10, 10))!));
        Assert.Equal(PointerLock.None, ui.Window.PointerLock);
    }

    [Fact]
    public void A_confined_pointer_moves_and_shows_as_ever()
    {
        using var ui = Look([]);
        Assert.True(ui.Window.ConfinePointer());
        Assert.Equal(PointerLock.Confined, ui.Window.PointerLock);
        ui.Move(20, 20);
        ui.Window.ReleasePointer();
        Assert.Equal(PointerLock.None, ui.View.PointerLock);
    }
}

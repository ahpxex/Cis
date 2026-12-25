using System.Numerics;
using Cis.Platform;
using Cis.Platform.Headless;
using Cis.Testing;
using Cis.UI.Testing;
using static Cis.UI.Testing.Expectations;

namespace Cis.Gallery.Tests;

/// <summary>The Pointer page, as a user works it: a shape over each tile, the number dragged with the pointer locked, and the pointer kept in the window until the page goes.</summary>
public class PointerPageTests
{
    private static AppSession Launch()
    {
        var ui = AppSession.Launch(new GalleryApp(null), new AppSessionOptions { Platform = TestSystemFonts.With(new HeadlessOptions { Scale = 2 }) });
        ui.GetByRole(AccessibilityRole.ListItem, "Pointer").Click();
        Expect(ui.GetByText("Crosshair")).ToBeVisible();
        return ui;
    }

    [Fact]
    public void Each_tile_shows_its_shape_and_the_apps_own_its_image()
    {
        using var ui = Launch();
        ui.GetByText("Crosshair").Hover();
        Assert.Same(PointerCursor.Crosshair, ui.View.Cursor);
        ui.GetByText("Hidden").Hover();
        Assert.Same(PointerCursor.Hidden, ui.View.Cursor);
        ui.GetByText("Ring").Hover();
        Assert.Equal(CursorShape.Image, ui.View.Cursor.Shape);
        Assert.Equal(new Point(16, 16), ui.View.Cursor.HotSpot);
    }

    [Fact]
    public void The_number_goes_on_with_the_mouse_while_its_name_is_dragged_the_pointer_locked()
    {
        using var ui = Launch();
        var box = ui.GetByRole(AccessibilityRole.TextField, PointerPage.NumberName);
        box.ScrollIntoView();
        var name = ui.GetByRole(AccessibilityRole.Text, PointerPage.NumberName);
        var at = ui.Driver.PointOn(name.Node);
        ui.Driver.Down(at);
        Assert.Equal(PointerLock.Locked, ui.Window.PointerLock);
        ui.View.SendPointerMotion(new Vector2(4000, 0));
        ui.View.SendPointerMotion(new Vector2(-2000, 5));
        ui.Frames();
        Expect(box).ToHaveValue("500");
        ui.Driver.Up(at);
        Assert.Equal(PointerLock.None, ui.Window.PointerLock);
    }

    [Fact]
    public void The_pointer_is_kept_in_the_window_until_the_system_takes_it_back_or_the_page_goes()
    {
        using var ui = Launch();
        var keep = ui.GetByRole(AccessibilityRole.Switch, "Keep the pointer in the window");
        keep.Click();
        Assert.Equal(PointerLock.Confined, ui.Window.PointerLock);
        ui.View.SetFocus(false);
        ui.Frames();
        Expect(keep).Not.ToBeChecked();
        ui.View.SetFocus(true);
        keep.Click();
        Expect(keep).ToBeChecked();
        ui.GetByRole(AccessibilityRole.ListItem, "Drawing").Click();
        Assert.Equal(PointerLock.None, ui.Window.PointerLock);
    }
}

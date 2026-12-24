using Cis.Platform;
using Cis.UI.Testing;
using static Cis.UI.Markup;

namespace Cis.UI.Tests;

/// <summary>Windows that open where the user left them (<see cref="Window.PlacementName"/>).</summary>
public sealed class WindowPlacementsTests : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("cis-placements-");

    public void Dispose() => _folder.Delete(recursive: true);

    private string File => System.IO.Path.Combine(_folder.FullName, "app", "window-placements.json");

    private static Window NamedWindow(string? name = "main", WindowAbilities abilities = WindowAbilities.All, WindowPlacement? placement = null)
    {
        var window = Window("Main", size: new Size(400, 300), placementName: name, placement: placement, content: () => Label("Hello"));
        window.Abilities = abilities;
        return window;
    }

    private AppSession Run(Func<Window>? window = null)
    {
        var app = new Application(window ?? (() => NamedWindow()));
        app.WindowPlacements.File = File;
        return AppSession.Launch(app);
    }

    [Fact]
    public void A_named_window_opens_where_it_was_left_in_an_earlier_run()
    {
        using (var first = Run())
        {
            first.Frames();
            // Never moved, there is nothing to remember: the app's own size may change with its next version.
            Assert.Null(first.Window.Application!.WindowPlacements.Find("main"));
            Assert.True(first.Window.Move(new Point(30, 40)));
            first.View.Resize(new Size(500, 350));
            first.Frames();
        }
        Assert.True(System.IO.File.Exists(File));
        using (var second = Run())
        {
            Assert.Equal(new WindowPlacement(new Rect(30, 40, 500, 350), false), second.Window.Placement);
            second.Window.SetFullScreen(true);
            second.Frames();
        }
        using var third = Run();
        third.Frames();
        Assert.Equal(new WindowPlacement(new Rect(30, 40, 500, 350), true), third.Window.Placement);

        // Forgotten, it opens as the app gives it.
        third.Window.Application!.WindowPlacements.Forget("main");
        third.Window.Close();
        using var fourth = Run();
        Assert.Equal(new Size(400, 300), fourth.Window.Placement!.Value.Bounds.Size);
    }

    [Fact]
    public void A_second_window_of_the_name_opens_a_step_from_the_first()
    {
        using var ui = Run();
        ui.Frames();
        ui.Window.Move(new Point(100, 100));
        ui.Frames();
        var second = NamedWindow();
        second.Open(ui.Window.Application!);
        Assert.Equal(new Rect(124, 124, 400, 300), second.Placement!.Value.Bounds);
        var third = NamedWindow();
        third.Open(ui.Window.Application!);
        Assert.Equal(new Rect(148, 148, 400, 300), third.Placement!.Value.Bounds);
        var other = NamedWindow("other");
        other.Open(ui.Window.Application!);
        Assert.NotEqual(124, other.Placement!.Value.Bounds.X);
        other.Close();
        third.Close();
        second.Close();
    }

    [Fact]
    public void A_window_the_user_cant_resize_keeps_the_apps_size_and_the_apps_own_placement_goes_first()
    {
        System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(File)!);
        System.IO.File.WriteAllText(File, """{ "windows": { "main": { "x": 50, "y": 60, "width": 700, "height": 500, "maximized": true } } }""");
        using (var fixedSize = Run(() => NamedWindow(abilities: WindowAbilities.All & ~WindowAbilities.Resize)))
            Assert.Equal(new WindowPlacement(new Rect(50, 60, 400, 300), false), fixedSize.Window.Placement);
        var given = new WindowPlacement(new Rect(70, 80, 320, 240), false);
        using (var own = Run(() => NamedWindow(placement: given))) Assert.Equal(given, own.Window.Placement);
        using var unnamed = Run(() => NamedWindow(name: null));
        Assert.NotEqual(50, unnamed.Window.Placement!.Value.Bounds.X);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("""{ "windows": [] }""")]
    [InlineData("""{ "windows": { "main": { "x": 5, "y": "6", "width": 700, "height": 500 } } }""")]
    [InlineData("""{ "windows": { "main": { "x": 5, "y": 6, "width": -700, "height": 500 } } }""")]
    [InlineData("""{ "windows": { "main": 3 } }""")]
    public void A_file_that_makes_no_sense_is_as_good_as_none(string text)
    {
        System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(File)!);
        System.IO.File.WriteAllText(File, text);
        using (var ui = Run())
        {
            ui.Frames();
            Assert.Equal(new Size(400, 300), ui.Window.Placement!.Value.Bounds.Size);
            ui.Window.Move(new Point(10, 40));
            ui.Frames();
        }
        using var again = Run();
        Assert.Equal(new Point(10, 40), again.Window.Placement!.Value.Bounds.Position);
    }

    [Fact]
    public void Kiosk_mode_isnt_remembered_and_the_file_is_said_before_the_first_window()
    {
        using var ui = Run();
        ui.Frames();
        ui.Window.Move(new Point(10, 40));
        ui.Window.IsKiosk = true;
        ui.Frames();
        Assert.True(ui.Window.IsFullScreen);
        Assert.False(ui.Window.Application!.WindowPlacements.Find("main")!.Value.IsFullScreen);
        Assert.Throws<InvalidOperationException>(() => ui.Window.Application!.WindowPlacements.File = File);
        Assert.Throws<InvalidOperationException>(() => ui.Window.PlacementName = "else");
        ui.Window.IsKiosk = false;
        ui.Frames();
        Assert.Equal(new Point(10, 40), ui.Window.Application!.WindowPlacements.Find("main")!.Value.Bounds.Position);
    }
}

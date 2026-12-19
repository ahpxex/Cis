using Cis.Platform.Headless;
using Cis.Reactive;
using Cis.Testing;
using static Cis.UI.Markup;

namespace Cis.UI.Tests;

/// <summary>
/// The user's text size (<see cref="Window.TextScale"/>): text grows by it, smaller text more than larger as WinUI's
/// does, whatever size it was given, and what holds it makes room while padding stays; a change lays the window out
/// again; an element can keep its text at the sizes given.
/// </summary>
public class TextScaleTests
{
    [Fact]
    public void Text_grows_as_winui_grows_it_smaller_sizes_more_and_not_at_all_at_the_standard_size()
    {
        // At the standard size every size is its own, exactly.
        foreach (var size in new[] { 0.5f, 9f, 13f, 20f, 1000f }) Assert.Equal(size, TextScaling.Apply(size, 1));
        // WinUI's rule: s + max(18 - e ln s, 0) (f - 1).
        Assert.Equal(13 + ((18 - (MathF.E * MathF.Log(13))) * 0.5f), TextScaling.Apply(13, 1.5f), 4);
        Assert.Equal(18.51f, TextScaling.Apply(13, 1.5f), 2);
        Assert.Equal(24.93f, TextScaling.Apply(20, 1.5f), 2);
        Assert.Equal(26.78f, TextScaling.Apply(13, 2.25f), 2);
        // Smaller text grows more in proportion; text big enough doesn't grow at all.
        Assert.True(TextScaling.Apply(11, 2) / 11 > TextScaling.Apply(13, 2) / 13);
        Assert.True(TextScaling.Apply(13, 2) / 13 > TextScaling.Apply(28, 2) / 28);
        Assert.Equal(800, TextScaling.Apply(800, 2.25f));
        // Sizes under a point grow as one point does, rather than without end.
        Assert.Equal(0.5f + 18, TextScaling.Apply(0.5f, 2));
        // Smaller than standard, every size shrinks in proportion.
        Assert.Equal(6.5f, TextScaling.Apply(13, 0.5f));
        Assert.Throws<ArgumentOutOfRangeException>(() => TextScaling.Apply(0, 1.5f));
        Assert.Throws<ArgumentOutOfRangeException>(() => TextScaling.Apply(13, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => TextScaling.Apply(13, float.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => TextScaling.Apply(float.PositiveInfinity, 1.5f));
    }

    [Fact]
    public void A_label_a_button_and_a_text_box_grow_with_their_text_and_keep_their_padding()
    {
        var standard = Measure(1);
        var larger = Measure(1.5f);
        var ratio = TextScaling.Apply(13, 1.5f) / 13;

        Assert.InRange(larger.Label.Width / standard.Label.Width, ratio * 0.97f, ratio * 1.03f);
        Assert.InRange(larger.Label.Height / standard.Label.Height, ratio * 0.9f, ratio * 1.1f);
        // A label given a size of its own grows too, as WinUI's text does, by less: it is larger.
        var titleRatio = TextScaling.Apply(24, 1.5f) / 24;
        Assert.InRange(larger.Title.Width / standard.Title.Width, titleRatio * 0.97f, titleRatio * 1.03f);
        Assert.True(titleRatio < ratio);
        // The button grows by its text's growth alone: its padding is the same.
        Assert.Equal(standard.Button.Width - standard.ButtonText.Width, larger.Button.Width - larger.ButtonText.Width, 2);
        Assert.Equal(standard.Button.Height - standard.ButtonText.Height, larger.Button.Height - larger.ButtonText.Height, 2);
        Assert.True(larger.Button.Height > standard.Button.Height);
        // A text box is as tall as its larger line, with the same padding around it.
        Assert.InRange(larger.Box.Height - standard.Box.Height, (larger.Label.Height - standard.Label.Height) - 1, (larger.Label.Height - standard.Label.Height) + 1);

        static (Size Label, Size Title, Size Button, Size ButtonText, Size Box) Measure(float textScale)
        {
            Label? label = null, title = null;
            Button? button = null;
            TextBox? box = null;
            using var ui = new UIHarness(Window("Text", sizeToContent: SizeToContent.WidthAndHeight, content: () => StackPanel(padding: 12, spacing: 8, content: () =>
            {
                label = Label("The quick brown fox", horizontalAlignment: Alignment.Start);
                title = Label("Chapter One", fontSize: 24, horizontalAlignment: Alignment.Start);
                button = Button("Continue", horizontalAlignment: Alignment.Start);
                box = TextBox(new Signal<string>("Typed"), width: 200, horizontalAlignment: Alignment.Start);
            })), new HeadlessOptions { TextScale = textScale });
            Assert.Equal(textScale, ui.Window.TextScale);
            var buttonText = Descendants(button!).OfType<Label>().Single();
            return (label!.DesiredSize, title!.DesiredSize, button!.DesiredSize, buttonText.DesiredSize, box!.DesiredSize);
        }
    }

    [Fact]
    public void A_change_lays_the_window_out_again_its_popups_too_and_back_again_as_it_was()
    {
        var open = new Signal<bool>(false);
        Label? label = null, inPopup = null;
        Button? anchor = null;
        using var ui = new UIHarness(Window("Text", size: new Size(400, 300), content: () => StackPanel(padding: 12, spacing: 8, content: () =>
        {
            label = Label("Followed", horizontalAlignment: Alignment.Start);
            anchor = Button("Open", onClick: () => open.Value = true, horizontalAlignment: Alignment.Start);
            Popover(open, anchor, content: () => inPopup = Label("In a popover"));
        })));
        var window = ui.Window;
        Assert.Equal(1, window.TextScale);
        var seen = new List<float>();
        using var watch = new Effect(() => seen.Add(window.TextScale));
        open.Value = true;
        ui.Frames();
        var before = (label!.DesiredSize, anchor!.DesiredSize, inPopup!.DesiredSize);

        ui.View.SetTextScale(2);
        Assert.Equal([1f, 2f], seen);
        Assert.True(ui.View.IsFrameRequested);
        ui.Frames();
        Assert.True(label.DesiredSize.Height > before.Item1.Height * 1.4f);
        Assert.True(anchor.DesiredSize.Width > before.Item2.Width);
        Assert.True(inPopup.DesiredSize.Width > before.Item3.Width * 1.4f);

        // The same scale again is no change; back to the standard size, everything is as it was.
        ui.View.SetTextScale(2);
        Assert.Equal([1f, 2f], seen);
        ui.View.SetTextScale(1);
        ui.Frames();
        Assert.Equal([1f, 2f, 1f], seen);
        Assert.Equal(before, (label.DesiredSize, anchor.DesiredSize, inPopup.DesiredSize));
    }

    [Fact]
    public void An_element_can_keep_its_subtree_at_the_sizes_given_and_something_in_it_can_grow_again()
    {
        Label? free = null, kept = null, keptOwnSize = null, again = null;
        Box? fixedBox = null;
        using var ui = new UIHarness(Window("Text", size: new Size(300, 300), content: () => StackPanel(padding: 12, spacing: 8, content: () =>
        {
            free = Label("Sized", horizontalAlignment: Alignment.Start);
            fixedBox = Box(scalesText: false, content: () => StackPanel(content: () =>
            {
                kept = Label("Sized", horizontalAlignment: Alignment.Start);
                keptOwnSize = Label("Sized", fontSize: 20, horizontalAlignment: Alignment.Start);
                Box(scalesText: true, content: () => again = Label("Sized", horizontalAlignment: Alignment.Start));
            }));
        })), new HeadlessOptions { TextScale = 1.5f });
        Assert.False(kept!.TextScales);
        Assert.Null(kept.ScalesText);
        var standard = Width("Sized", 13);
        Assert.True(free!.DesiredSize.Width > standard * 1.3f);
        Assert.Equal(standard, kept.DesiredSize.Width);
        Assert.Equal(Width("Sized", 20), keptOwnSize!.DesiredSize.Width);
        Assert.Equal(free.DesiredSize, again!.DesiredSize);

        // Let go of, the subtree grows with the rest.
        fixedBox!.ScalesText = null;
        ui.Frames();
        Assert.Equal(free.DesiredSize, kept.DesiredSize);

        static float Width(string text, float size)
        {
            Label? label = null;
            using var ui = new UIHarness(Window("Text", sizeToContent: SizeToContent.WidthAndHeight, content: () =>
                label = Label(text, fontSize: size, horizontalAlignment: Alignment.Start)));
            return label!.DesiredSize.Width;
        }
    }

    [Fact]
    public void A_window_takes_the_text_size_its_view_reports_as_it_opens_and_scales_font_sizes_for_the_app()
    {
        var window = new Window { InitialSize = new Size(200, 100) };
        Assert.Equal(1, window.TextScale);
        Assert.Equal(13, window.ScaleFontSize(13));
        using var ui = new UIHarness(window, new HeadlessOptions { TextScale = 2.25f });
        Assert.Equal(2.25f, window.TextScale);
        Assert.Equal(TextScaling.Apply(15, 2.25f), window.ScaleFontSize(15));
        var sizes = new List<float>();
        using var watch = new Effect(() => sizes.Add(window.ScaleFontSize(15)));
        ui.View.SetTextScale(1);
        Assert.Equal([TextScaling.Apply(15, 2.25f), 15f], sizes);
        Assert.Throws<ArgumentOutOfRangeException>(() => ui.View.SetTextScale(0));
    }

    [Fact]
    public void Rows_given_a_height_and_a_calendars_days_make_room_for_their_text_as_it_grows()
    {
        var standard = Lay(1);
        Assert.Equal((28f, 24f), (standard.Row, standard.TreeRow));
        // Grown in the proportion the body text grows, up to whole device pixels (here at 2x).
        var ratio = TextScaling.Apply(13, 1.5f) / 13;
        var larger = Lay(1.5f);
        Assert.Equal((Up(28 * ratio), Up(24 * ratio)), (larger.Row, larger.TreeRow));
        Assert.Equal(7 * (Up(Calendar.DaySize * ratio) - Calendar.DaySize), larger.Calendar - standard.Calendar, 3);
        // Where text keeps the sizes given, so do the rows and the days.
        Assert.Equal(standard, Lay(1.5f, scalesText: false));

        static float Up(float length) => MathF.Ceiling(length * 2) / 2;

        static (float Row, float TreeRow, float Calendar) Lay(float textScale, bool? scalesText = null)
        {
            var rows = new List<Element>();
            var treeRows = new List<Element>();
            Calendar? calendar = null;
            using var ui = new UIHarness(Window("Text", size: new Size(600, 900), content: () => StackPanel(padding: 12, spacing: 8, scalesText: scalesText, content: () =>
            {
                VirtualList(3, index => rows.Add(Box(content: () => Label("A row"))), rowHeight: 28, height: 200);
                TreeView(3, index => treeRows.Add(Box(content: () => Label("An item"))), height: 200);
                calendar = Calendar(new Signal<DateOnly?>(new DateOnly(2026, 12, 20)), horizontalAlignment: Alignment.Start);
            })), new HeadlessOptions { TextScale = textScale, Scale = 2 });
            // A tree row centers what the template made at the height it asks for.
            return (rows[0].Bounds.Height, treeRows[0].Parent!.Bounds.Height, calendar!.DesiredSize.Width);
        }
    }

    [Fact]
    public void Frames_at_a_larger_text_size_allocate_nothing_once_steady()
    {
        var count = new Signal<int>(0);
        using var ui = new UIHarness(Window("Text", size: new Size(400, 300), content: () => StackPanel(padding: 12, spacing: 8, content: () =>
        {
            Label(() => count.Value % 2 == 0 ? "Even" : "Odd");
            Button("Press");
            VirtualList(50, index => Label("A row"), rowHeight: 28, height: 150);
        })), new HeadlessOptions { TextScale = 1.5f }, checkFrames: false);
        void Frames()
        {
            for (var i = 0; i < 4; i++)
            {
                count.Value++;
                ui.Platform.RenderFrames();
            }
        }
        for (var i = 0; i < 40; i++) Frames();
        Allocations.SkipUnlessOptimized();
        Assert.Equal(0, Allocations.Measure(Frames));
    }

    [Fact]
    public void Controls_at_a_larger_text_size()
    {
        var choice = new Signal<string>("Medium");
        using var ui = new UIHarness(Window("Text", sizeToContent: SizeToContent.WidthAndHeight, content: () => StackPanel(padding: 12, spacing: 10, content: () =>
        {
            Label("Text size 150%", fontSize: 20, fontWeight: 600);
            Label("Body text grows more than the title above it.", style: LabelStyle.Secondary);
            StackPanel(orientation: Orientation.Horizontal, spacing: 8, content: () =>
            {
                Button("Cancel");
                Button("Save", style: ButtonStyle.Accent);
            });
            CheckBox(new Signal<bool>(true), "Remember me");
            TextBox(new Signal<string>("Typed text"), width: 220);
            ComboBox(choice, ["Small", "Medium", "Large"]);
        })), new HeadlessOptions { TextScale = 1.5f });
        ui.Frames();
        Cis.Testing.Snapshot.Match(ui.View.Pixels, ui.View.PixelWidth, ui.View.PixelHeight, "text-scale-150");
    }

    private static IEnumerable<Element> Descendants(Element element)
    {
        for (var i = 0; i < element.ChildCount; i++)
        {
            var child = element.GetChild(i);
            yield return child;
            foreach (var below in Descendants(child)) yield return below;
        }
    }
}

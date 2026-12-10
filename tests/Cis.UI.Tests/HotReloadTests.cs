using System.Runtime.CompilerServices;
using Cis.Platform;
using Cis.Platform.Headless;
using Cis.Reactive;
using Cis.UI.Testing;
using static Cis.UI.Markup;

namespace Cis.UI.Tests;

/// <summary>
/// Hot reload: a window made with a content block builds its content again (<see cref="Window.Reload"/>), as it does
/// when <c>dotnet watch</c> changes the code. Here the "code" that changes is what the block reads from the test.
/// </summary>
public class HotReloadTests
{
    private enum Field
    {
        None,
        Name,
        Notes,
    }

    [Fact]
    public void Reloading_builds_the_content_again_keeping_state_outside_the_block_after_cleaning_up_what_the_old_one_made()
    {
        var heading = "Old heading";
        var count = new Signal<int>(3);
        // State outside the block that a component claims while built and gives back when cleaned up.
        var current = new Signal<string?>(null);
        var log = new List<string>();
        var builds = 0;
        var closed = 0;
        Signal<int>? local = null;
        var window = Window("Reload", size: new Size(300, 200), onClosed: () => closed++, content: () => StackPanel(content: () =>
        {
            var build = ++builds;
            log.Add($"build {build}");
            current.Value = $"component {build}";
            OnCleanup(() =>
            {
                log.Add($"cleanup {build}");
                current.Value = null;
            });
            local = new Signal<int>(0);
            Label(heading);
            Label(() => $"{count.Value} items, {local.Value} local");
        }));
        using var ui = new UIHarness(window);
        ui.Frames();
        local!.Value = 5;
        ui.Frames();
        var before = (StackPanel)ui.Window.Content!;
        Assert.Equal("3 items, 5 local", ((Label)before.GetChild(1)).Text);

        heading = "New heading";
        var reload = ui.Window.Reload();
        ui.Frames();

        Assert.True(reload.Rebuilt);
        Assert.Null(reload.Error);
        var after = (StackPanel)ui.Window.Content!;
        Assert.NotSame(before, after);
        Assert.True(before.IsDisposed);
        Assert.Equal("New heading", ((Label)after.GetChild(0)).Text);
        // What lives outside the block stays; what the block's components made for themselves starts over.
        Assert.Equal("3 items, 0 local", ((Label)after.GetChild(1)).Text);
        count.Value = 4;
        ui.Frames();
        Assert.Equal("4 items, 0 local", ((Label)after.GetChild(1)).Text);
        // The old build went before the new one was made, as a Switch's case does: the new one's claim stands.
        Assert.Equal(["build 1", "cleanup 1", "build 2"], log);
        Assert.Equal("component 2", current.Value);
        // The window is the same one, not closed and opened again.
        Assert.True(ui.Window.IsOpen);
        Assert.Equal(0, closed);
        ui.Window.Close();
        Assert.Equal(["build 1", "cleanup 1", "build 2", "cleanup 2"], log);
        Assert.Equal(1, closed);
    }

    [Fact]
    public void The_keyboard_and_the_scrollers_go_back_to_the_same_places_in_the_new_tree_even_in_a_list_row()
    {
        var withBanner = false;
        var window = Window("Places", size: new Size(480, 220), content: () => StackPanel(orientation: Orientation.Horizontal, content: () =>
        {
            // Elements of another type added before those kept don't lose them.
            if (withBanner) Label("Banner");
            ScrollView(width: 140, height: 160, content: () => StackPanel(content: () =>
            {
                for (var i = 0; i < 40; i++) Label($"Line {i}");
            }));
            VirtualList(count: 200, rowHeight: 40, width: 240, height: 160, template: index => StackPanel(orientation: Orientation.Horizontal, content: () =>
            {
                Label(() => $"Row {index.Value}");
                TextBox("", width: 120);
            }));
        }));
        using var ui = new UIHarness(window);
        ui.Frames();
        var (scroll, list) = Scrollers(ui.Window);
        scroll.Offset = new Point(0, 300);
        list.Offset = new Point(0, 40 * 120);
        ui.Frames();
        var row = RowShowing(list, "Row 122");
        row.Focus();
        ui.Frames();
        Assert.Same(row, ui.Window.FocusedElement);

        withBanner = true;
        var first = ui.Window.Reload();
        // A second change before any frame: the places it starts from are where the first put them.
        var second = ui.Window.Reload();
        ui.Frames();

        Assert.Equal((true, (bool?)true, 2, 0), (first.Rebuilt, first.FocusRestored, first.ScrollsRestored, first.ScrollsLost));
        Assert.Equal((true, (bool?)true, 2, 0), (second.Rebuilt, second.FocusRestored, second.ScrollsRestored, second.ScrollsLost));
        Assert.True(row.IsDisposed);
        var (newScroll, newList) = Scrollers(ui.Window);
        Assert.NotSame(scroll, newScroll);
        Assert.Equal(new Point(0, 300), newScroll.Offset);
        Assert.Equal(new Point(0, 40 * 120), newList.Offset);
        Assert.Same(RowShowing(newList, "Row 122"), ui.Window.FocusedElement);

        // The text box in the list's row that shows the label given.
        static TextBox RowShowing(VirtualList list, string label) =>
            Descendants(list).OfType<StackPanel>()
                .Single(row => row.Children.ToArray().OfType<Label>().Any(l => l.Text == label))
                .Children.ToArray().OfType<TextBox>().Single();

        static IEnumerable<Element> Descendants(Element element) =>
            element.Children.ToArray().SelectMany(child => Descendants(child).Prepend(child));

        static (ScrollView, VirtualList) Scrollers(Window window)
        {
            var row = (StackPanel)window.Content!;
            return (row.Children.ToArray().OfType<ScrollView>().Single(), row.Children.ToArray().OfType<VirtualList>().Single());
        }
    }

    [Fact]
    public void A_signal_the_keyboard_is_bound_to_keeps_its_value_and_its_element_has_the_keyboard_again()
    {
        var focus = new Signal<Field>(Field.None);
        TextBox? notes = null;
        var window = Window("Bound", size: new Size(300, 200), content: () => StackPanel(content: () =>
        {
            TextBox("Ada", focused: focus.Is(Field.Name));
            notes = TextBox("", focused: focus.Is(Field.Notes));
        }));
        using var ui = new UIHarness(window);
        ui.Frames();
        focus.Value = Field.Notes;
        ui.Frames();
        var old = notes;
        Assert.Same(old, ui.Window.FocusedElement);

        var reload = ui.Window.Reload();
        ui.Frames();

        Assert.True(reload.FocusRestored);
        Assert.NotSame(old, notes);
        Assert.Same(notes, ui.Window.FocusedElement);
        Assert.Equal(Field.Notes, focus.Value);
    }

    [Fact]
    public void A_text_box_being_typed_in_keeps_its_caret_rather_than_selecting_all_as_taking_focus_does()
    {
        var query = new Signal<string>("");
        var window = Window("Search", size: new Size(300, 120), content: () => TextBox(query, selectAllOnFocus: true, accessibilityLabel: "Search"));
        using var ui = new UIHarness(window);
        ui.Frames();
        ui.Driver.Click("Search");
        ui.Driver.Type("milk");
        ui.Frames();
        var before = (TextBox)ui.Window.Content!;
        Assert.Equal(new TextRange(4, 4), before.Selection);

        Assert.True(ui.Window.Reload().FocusRestored);
        ui.Frames();

        var after = Assert.IsType<TextBox>(ui.Window.FocusedElement);
        Assert.NotSame(before, after);
        Assert.Equal("milk", after.Text);
        Assert.Equal(new TextRange(4, 4), after.Selection);
    }

    [Fact]
    public void A_block_that_throws_shows_the_exception_and_the_reload_that_fixes_it_puts_the_keyboard_and_scrolling_back()
    {
        var broken = false;
        var window = Window("Broken", size: new Size(300, 200), content: () => ScrollView(content: () => StackPanel(content: () =>
        {
            for (var i = 0; i < 30; i++) Label($"Line {i}");
            TextBox("Last");
            if (broken) throw new InvalidOperationException("The new code is wrong.");
        })));
        using var ui = new UIHarness(window, auditLayout: false); // The exception's text is long, and wraps; nothing to audit there.
        ui.Frames();
        var scroll = (ScrollView)ui.Window.Content!;
        scroll.Offset = new Point(0, 250);
        ui.Frames();
        var box = ((StackPanel)scroll.Content!).Children.ToArray().OfType<TextBox>().Single();
        box.Focus();
        ui.Frames();
        // Focusing the box scrolled it into view: that is where the scroller is.
        var offset = scroll.Offset;
        Assert.NotEqual(Point.Zero, offset);

        broken = true;
        var failed = ui.Window.Reload();
        ui.Frames();

        Assert.False(failed.Rebuilt);
        Assert.Equal("The new code is wrong.", failed.Error?.Message);
        Assert.True(scroll.IsDisposed);
        var shown = ui.Driver.DescribeTree();
        Assert.Contains("couldn't be built again", shown, StringComparison.Ordinal);
        Assert.Contains("The new code is wrong.", shown, StringComparison.Ordinal);

        // Broken again: still the error, and the places from before the first failure are still kept.
        Assert.False(ui.Window.Reload().Rebuilt);
        ui.Frames();

        broken = false;
        var fixedUp = ui.Window.Reload();
        ui.Frames();

        Assert.True(fixedUp.Rebuilt);
        Assert.True(fixedUp.FocusRestored);
        Assert.Equal(1, fixedUp.ScrollsRestored);
        var again = (ScrollView)ui.Window.Content!;
        Assert.Equal(offset, again.Offset);
        Assert.Equal("Last", Assert.IsType<TextBox>(ui.Window.FocusedElement).Text);
    }

    [Fact]
    public void A_list_row_whose_new_code_throws_as_the_list_lays_out_fails_the_reload_without_ending_the_app()
    {
        var broken = false;
        var window = Window("Rows", size: new Size(300, 200), content: () =>
            VirtualList(count: 50, rowHeight: 30, template: index =>
            {
                if (broken) throw new InvalidOperationException("The row's new code is wrong.");
                Label(() => $"Row {index.Value}");
            }));
        using var ui = new UIHarness(window, auditLayout: false); // The exception's text is long, and wraps; nothing to audit there.
        ui.Frames();

        broken = true;
        var failed = ui.Window.Reload();
        ui.Frames();
        Assert.False(failed.Rebuilt);
        Assert.Equal("The row's new code is wrong.", failed.Error?.Message);
        Assert.Contains("The row's new code is wrong.", ui.Driver.DescribeTree(), StringComparison.Ordinal);

        broken = false;
        Assert.True(ui.Window.Reload().Rebuilt);
        ui.Frames();
        Assert.IsType<VirtualList>(ui.Window.Content);
    }

    [Fact]
    public void A_window_whose_content_was_set_without_a_block_is_left_as_it_is()
    {
        var label = new Label("Set by hand");
        using var ui = new UIHarness(label);
        ui.Frames();

        var reload = ui.Window.Reload();

        Assert.False(reload.Rebuilt);
        Assert.Null(reload.Error);
        Assert.Same(label, ui.Window.Content);
    }

    [Fact]
    public void Hot_reload_rebuilds_each_listed_app_on_its_own_thread_and_lets_go_of_apps_that_ended()
    {
        var apps = new HotReloadApps();
        var (first, firstWindow, firstBuilds) = Launch();
        var (second, secondWindow, secondBuilds) = Launch();
        apps.Add(first.App);
        apps.Add(first.App);
        Assert.Equal(1, apps.Count);

        apps.Reload([typeof(HotReloadTests)]);
        // Posted to the app's dispatcher, not run on the calling thread.
        Assert.Equal(1, firstBuilds());
        first.Platform.RunPending();
        Assert.Equal(2, firstBuilds());
        Assert.Equal(1, first.App.Reloads);
        // An app not listed (another test's, running alongside) isn't touched.
        second.Platform.RunPending();
        Assert.Equal(1, secondBuilds());
        Assert.Equal(0, second.App.Reloads);
        firstWindow.Close();
        secondWindow.Close();

        AddEnded(apps);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        Assert.Equal(1, apps.Count);
        GC.KeepAlive(first.App);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void AddEnded(HotReloadApps apps)
    {
        var (ended, window, _) = Launch();
        apps.Add(ended.App);
        window.Close();
    }

    private static ((HeadlessPlatform Platform, Application App), Window, Func<int>) Launch()
    {
        var platform = new HeadlessPlatform(TestSystemFonts.With(new HeadlessOptions()));
        var builds = 0;
        Window? window = null;
        var app = new Application(() => window = Window("App", size: new Size(200, 100), content: () =>
        {
            builds++;
            Label("Hello");
        }));
        platform.Launch(app);
        platform.RenderFrames();
        return ((platform, app), window!, () => builds);
    }
}

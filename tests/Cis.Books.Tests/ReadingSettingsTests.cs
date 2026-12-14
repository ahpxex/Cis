using Cis.Platform;
using Cis.Testing;

namespace Cis.Books.Tests;

/// <summary>The reading settings: the text's size, the page's look, the face and justified lines, set as the user does and kept for next time.</summary>
public sealed class ReadingSettingsTests : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("cis-books-settings-");

    private string Library => Path.Combine(_folder.FullName, "Library");

    private string MakeBook()
    {
        var builder = new EpubBuilder { Title = "Pride and Prejudice", Identifier = "pride" }
            .Chapter("Chapter I", """
                <h1>Chapter I.</h1>
                <p>It is a truth universally acknowledged, that a single man in possession of a good fortune, must be in want of a wife.</p>
                <p>However little known the feelings or views of such a man may be on his first entering a neighbourhood, this truth is so well fixed in the minds of the surrounding families, that he is considered the rightful property of some one or other of their daughters.</p>
                <p>“My dear Mr. Bennet,” said his lady to him one day, “have you heard that Netherfield Park is let at last?”</p>
                <p>Mr. Bennet replied that he had not.</p>
                """)
            .Chapter("Chapter II", "<h1>Chapter II.</h1><p>Mr. Bennet was among the earliest of those who waited on Mr. Bingley.</p>");
        builder.Authors.Clear();
        builder.Authors.Add("Jane Austen");
        return builder.BuildFile(_folder.FullName, "pride.epub");
    }

    /// <summary>The library with the book, opened to read it, at a size where the settings panel and the page both show.</summary>
    private BooksHarness Open(ColorScheme scheme = ColorScheme.Light)
    {
        var ui = new BooksHarness(Library, [MakeBook()], size: new Size(960, 640), colorScheme: scheme);
        ui.WaitFor(ui.State.Opening);
        ui.WaitUntil(() => ui.State.Reading.Peek()?.Shown.Peek() is not null);
        return ui;
    }

    private static float SizeShown(BooksHarness ui) => ui.State.Reading.Peek()!.Shown.Peek()!.Layout.Settings.Size;

    [Fact]
    public void Settings_change_the_book_at_once_and_are_kept_for_next_time()
    {
        using (var ui = Open())
        {
            Assert.Equal(19, SizeShown(ui));
            ui.Click("Reading Settings", AccessibilityRole.Button);
            var slider = ui.Find("Text size", AccessibilityRole.Slider);
            // The keyboard is on the size, as the panel opens.
            Assert.Same(slider, ui.View.Accessibility!.Focused);
            ui.Press(Key.ArrowRight);
            ui.Press(Key.ArrowRight);
            ui.WaitUntil(() => SizeShown(ui) == 21);
            Assert.Equal("21 points", ui.Find("Text size", AccessibilityRole.Slider).Value);

            ui.Click("Sepia");
            ui.Click("Sans Serif", AccessibilityRole.RadioButton);
            // Lines are justified at first; the box sets them ragged.
            Assert.True(ui.State.Reading.Peek()!.Shown.Peek()!.Layout.Settings.Justify);
            ui.Click("Justify Lines");
            ui.WaitUntil(() => !ui.State.Reading.Peek()!.Shown.Peek()!.Layout.Settings.Justify);
            var settings = ui.State.Reading.Peek()!.Shown.Peek()!.Layout.Settings;
            Assert.Equal("SF Pro Text", settings.BodyFamilies[0]);
            Assert.Equal(PageLook.Sepia, ui.State.Preferences.Look.Peek());

            // Escape puts the panel away, and the keyboard goes back to the page.
            ui.Press(Key.Escape);
            Assert.False(ui.Has("Text size"));
            Assert.Equal("Pride and Prejudice", ui.View.Accessibility!.Focused?.Label);
            // Saved a moment after the last change.
            ui.Platform.AdvanceTime(AppState.PreferenceSaveDelay);
            ui.Frames();
        }

        using (var again = Open())
        {
            Assert.Equal(21, SizeShown(again));
            var preferences = again.State.Preferences;
            Assert.Equal(PageLook.Sepia, preferences.Look.Peek());
            Assert.Equal(BookFace.Sans, preferences.Face.Peek());
            Assert.False(preferences.Justify.Peek());
        }
    }

    [Fact]
    public void Another_family_is_picked_in_the_systems_font_panel_and_kept_for_next_time()
    {
        using (var ui = Open())
        {
            ui.Click("Reading Settings", AccessibilityRole.Button);
            ui.Click("Choose a Font", AccessibilityRole.Button);
            var panel = ui.Platform.FontPanel!;
            Assert.True(panel.IsOpen);
            Assert.Equal(new FontChoice("New York", 400, false, 19), panel.Value);

            // Each pick sets the book at once, in the family and at the size picked; the serif faces stand in after it.
            panel.Pick(new FontChoice("Palatino", 700, true, 22.4f));
            ui.WaitUntil(() => SizeShown(ui) == 22);
            var settings = ui.State.Reading.Peek()!.Shown.Peek()!.Layout.Settings;
            Assert.Equal(["Palatino", "New York", "Iowan Old Style", "Georgia", "Times New Roman"], settings.BodyFamilies);
            Assert.True(ui.Has("Palatino"));
            Assert.Equal(BookFace.Other, ui.State.Preferences.Face.Peek());

            // Serif again, from the panel: the family picked is still there to go back to.
            ui.Click("Serif", AccessibilityRole.RadioButton);
            ui.WaitUntil(() => ui.State.Reading.Peek()!.Shown.Peek()!.Layout.Settings.BodyFamilies[0] == "New York");
            Assert.True(ui.Has("Other fonts"));
            panel.Pick(new FontChoice("Palatino", 400, false, 22));
            ui.WaitUntil(() => ui.State.Reading.Peek()!.Shown.Peek()!.Layout.Settings.BodyFamilies[0] == "Palatino");
            panel.Close();
            ui.Platform.AdvanceTime(AppState.PreferenceSaveDelay);
            ui.Frames();
        }

        using var again = Open();
        Assert.Equal(BookFace.Other, again.State.Preferences.Face.Peek());
        Assert.Equal("Palatino", again.State.Reading.Peek()!.Shown.Peek()!.Layout.Settings.BodyFamilies[0]);
    }

    [Fact]
    public void A_choice_made_just_before_the_window_closes_is_kept()
    {
        using (var ui = Open())
        {
            ui.Click("Reading Settings", AccessibilityRole.Button);
            ui.Click("Sepia");
            // Closed at once, before the moment the choice waits for.
        }

        using var again = Open();
        Assert.Equal(PageLook.Sepia, again.State.Preferences.Look.Peek());
    }

    [Fact]
    public void Saved_choices_that_cant_be_read_are_left_as_they_are()
    {
        var preferences = new ReadingPreferences();
        preferences.Load(new Dictionary<string, string>
        {
            ["text-size"] = "NaN",
            ["page-look"] = "7",
            ["justify"] = "maybe",
            ["face"] = "Comic",
        });
        Assert.Equal(ReadingPreferences.DefaultTextSize, preferences.TextSize.Peek());
        Assert.Equal(PageLook.Paper, preferences.Look.Peek());
        Assert.True(preferences.Justify.Peek());
        Assert.Equal(BookFace.Serif, preferences.Face.Peek());

        // Another family, without the family saved, can't be: the face stays.
        preferences.Load(new Dictionary<string, string> { ["face"] = "Other", ["other-family"] = " " });
        Assert.Equal(BookFace.Serif, preferences.Face.Peek());
        Assert.Null(preferences.OtherFamily.Peek());

        // A size out of bounds is brought within them.
        preferences.Load(new Dictionary<string, string> { ["text-size"] = "400", ["page-look"] = "Night" });
        Assert.Equal(ReadingPreferences.MaxTextSize, preferences.TextSize.Peek());
        Assert.Equal(PageLook.Night, preferences.Look.Peek());
    }

    [Theory]
    [InlineData(PageLook.Sepia)]
    [InlineData(PageLook.Night)]
    public void The_page_takes_the_look_chosen(PageLook look)
    {
        using var ui = Open();
        ui.Click("Reading Settings", AccessibilityRole.Button);
        ui.Click(look.ToString());
        Snapshot.Match(ui.View.Pixels, ui.View.PixelWidth, ui.View.PixelHeight, $"reader-{look.ToString().ToLowerInvariant()}");
    }

    [Theory]
    [InlineData(ColorScheme.Light, PageLook.Night, ColorScheme.Dark)]
    [InlineData(ColorScheme.Dark, PageLook.Sepia, ColorScheme.Light)]
    [InlineData(ColorScheme.Dark, PageLook.Paper, ColorScheme.Dark)]
    public void While_a_book_is_read_the_windows_buttons_are_drawn_as_its_page_is_light_or_dark(ColorScheme system, PageLook look,
        ColorScheme buttons)
    {
        using var ui = Open(system);
        ui.Click("Reading Settings", AccessibilityRole.Button);
        ui.Click(look.ToString());
        ui.Frames();
        Assert.Equal(buttons, ui.View.Appearance);
        Assert.Equal(system, ui.App.MainWindow!.ColorScheme);

        // Back in the library they are drawn in the system's appearance again.
        ui.State.CloseBook();
        ui.Frames();
        Assert.Equal(system, ui.View.Appearance);
    }

    public void Dispose() => _folder.Delete(recursive: true);
}

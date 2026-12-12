using Cis.Platform;
using Cis.Platform.Headless;
using Cis.Testing;
using Cis.UI;
using Cis.UI.Testing;

namespace Cis.Form.Tests;

/// <summary>
/// The form launched on the headless platform in the repository's test fonts, every frame checked (damage against a
/// full redraw, the scene before left alone, every accessibility change told, the layout), and used as its user uses
/// it: through what assistive technology reads and the view's input.
/// </summary>
public sealed class FormTests
{
    private sealed class Harness : IDisposable
    {
        public Harness(ColorScheme colorScheme = ColorScheme.Light)
        {
            Platform = new HeadlessPlatform(TestSystemFonts.With(new HeadlessOptions
            {
                ColorScheme = colorScheme,
                CheckDamage = true,
                CheckSceneLifetime = true,
                CheckAccessibility = true,
            }));
            App = new FormApp();
            Platform.Launch(App);
            View = Platform.Views[^1];
            View.SetFocus(true);
            Session = new WindowSession(Platform, View, App.MainWindow!, FramePacing.SameTime, auditLayout: true);
            Session.Frames();
        }

        public HeadlessPlatform Platform { get; }

        public FormApp App { get; }

        public SignUpForm Form => App.Form;

        public HeadlessView View { get; }

        public WindowSession Session { get; }

        public WindowDriver Driver => Session.Driver;

        public void Click(string label, AccessibilityRole? role = null)
        {
            Driver.Click(label, role);
            Session.Frames();
        }

        public void Type(string text)
        {
            Driver.Type(text);
            Session.Frames();
        }

        public void Press(Key key, KeyModifiers modifiers = KeyModifiers.None)
        {
            Driver.Press(key, modifiers);
            Session.Frames();
        }

        public string? Focused => Driver.Focused()?.Label;

        /// <summary>The errors the window shows, in order.</summary>
        public List<string?> Errors => Driver.Labels(AccessibilityRole.Text).Where(l => l is not null && s_errors.Contains(l)).ToList();

        public void Dispose()
        {
            if (!View.IsClosed) App.MainWindow!.Close();
        }
    }

    private static readonly HashSet<string> s_errors =
    [
        "Enter your name.", "Enter your email address.", "That doesn't look like an email address.", "Use at least 8 characters.",
        "The passwords don't match.", "Choose your country.", "Accept the terms to create the account.",
    ];

    [Fact]
    public void It_opens_with_the_keyboard_in_the_name_and_nothing_said_wrong_yet()
    {
        using var ui = new Harness();
        Assert.Equal("Name", ui.Focused);
        Assert.Empty(ui.Errors);
    }

    [Fact]
    public void Enter_with_the_form_empty_shows_every_error_and_keeps_the_keyboard_in_the_first_field_that_is_wrong()
    {
        using var ui = new Harness();
        ui.Press(Key.Enter);
        Assert.Equal(["Enter your name.", "Enter your email address.", "Use at least 8 characters.", "Choose your country.",
            "Accept the terms to create the account."], ui.Errors);
        Assert.Equal("Name", ui.Focused);

        // Put right, the name's goes; Enter again takes the keyboard on to the email.
        ui.Type("Ada");
        Assert.DoesNotContain("Enter your name.", ui.Errors);
        ui.Press(Key.Enter);
        Assert.Equal("Email", ui.Focused);
    }

    [Fact]
    public void A_field_left_wrong_says_so_and_only_that_field()
    {
        using var ui = new Harness();
        ui.Press(Key.Tab);
        Assert.Equal("Email", ui.Focused);
        // Leaving the name empty says so as the keyboard moves on.
        Assert.Equal(["Enter your name."], ui.Errors);
        ui.Type("ada@");
        Assert.Equal(["Enter your name."], ui.Errors);
        ui.Press(Key.Tab);
        Assert.Equal(["Enter your name.", "That doesn't look like an email address."], ui.Errors);
    }

    [Fact]
    public void Opening_the_country_list_on_a_fresh_form_doesnt_count_as_leaving_the_country_but_leaving_it_does()
    {
        using var ui = new Harness();
        for (var i = 0; i < 4; i++) ui.Press(Key.Tab);
        Assert.Equal("Country", ui.Focused);
        ui.Press(Key.ArrowDown);
        Assert.True(ui.Driver.Has("Japan", AccessibilityRole.MenuItem));
        ui.Press(Key.Escape);
        Assert.Equal("Country", ui.Focused);
        Assert.DoesNotContain("Choose your country.", ui.Errors);

        // Chosen from the list, it is right; emptied again and left, it says so.
        ui.Press(Key.ArrowDown);
        ui.Click("Japan", AccessibilityRole.MenuItem);
        Assert.Equal("Japan", ui.Form.Country.Peek());
        ui.Form.Country.Value = "";
        ui.Press(Key.Tab);
        Assert.Contains("Choose your country.", ui.Errors);
    }

    [Fact]
    public void Sent_from_the_bottom_of_a_small_window_the_form_scrolls_back_to_the_first_field_that_is_wrong()
    {
        using var ui = new Harness();
        ui.View.Resize(new Size(340, 420));
        ui.Session.Frames();
        for (var i = 0; i < 8; i++) ui.Press(Key.Tab);
        Assert.Equal("Create Account", ui.Focused);
        // The button was scrolled to; the name is out of sight above.
        Assert.Throws<InvalidOperationException>(() => ui.Driver.Click("Name", AccessibilityRole.TextField));
        ui.Press(Key.Space);
        Assert.Equal("Name", ui.Focused);
        // In sight again: a click reaches it.
        ui.Click("Name", AccessibilityRole.TextField);
        Assert.Equal("Name", ui.Focused);
    }

    [Fact]
    public void Every_control_is_named_and_reached_with_Tab_in_order()
    {
        using var ui = new Harness();
        var reached = new List<string?> { ui.Focused };
        for (var i = 0; i < 10; i++)
        {
            ui.Press(Key.Tab);
            reached.Add(ui.Focused);
        }
        // The plan's choices are one stop, at the chosen one.
        Assert.Equal(["Name", "Email", "Password", "Confirm Password", "Country", "Free", "Send me the monthly newsletter",
            "I accept the terms of service", "Create Account", "Name", "Email"], reached);
    }

    [Fact]
    public void The_password_shows_how_strong_it_is_as_it_is_typed()
    {
        using var ui = new Harness();
        Assert.False(ui.Driver.Has("Password strength", AccessibilityRole.ProgressIndicator));
        ui.Press(Key.Tab);
        ui.Press(Key.Tab);
        ui.Type("longenough");
        Assert.Equal("Weak", ui.Driver.Find("Password strength", AccessibilityRole.ProgressIndicator).Value);
        Assert.True(ui.Driver.Has("Weak", AccessibilityRole.Text));
        ui.Type(" Too 7!");
        Assert.Equal("Strong", ui.Driver.Find("Password strength", AccessibilityRole.ProgressIndicator).Value);
        // The password itself is never read out.
        Assert.DoesNotContain(ui.Driver.Nodes(), n => n.Value?.Contains("longenough", StringComparison.Ordinal) == true);
    }

    [Fact]
    public void A_form_sent_right_shows_the_account_made_and_another_starts_from_an_empty_form()
    {
        using var ui = new Harness();
        ui.Form.Name.Value = "Ada Lovelace";
        ui.Form.Email.Value = "ada@example.com";
        ui.Form.Password.Value = ui.Form.Confirm.Value = "Correct horse 7!";
        ui.Form.Country.Value = "Kenya";
        ui.Session.Frames();
        ui.Click("Team", AccessibilityRole.RadioButton);
        ui.Click("I accept the terms of service", AccessibilityRole.CheckBox);
        ui.Press(Key.Tab);
        Assert.Equal("Create Account", ui.Focused);
        ui.Press(Key.Space);

        Assert.True(ui.Form.Sent.Value);
        Assert.True(ui.Driver.Has("Welcome, Ada Lovelace!", AccessibilityRole.Text));
        Assert.True(ui.Driver.Has("Kenya", AccessibilityRole.Text));
        Assert.True(ui.Driver.Has("Team", AccessibilityRole.Text));
        Assert.True(ui.Driver.Has("Off", AccessibilityRole.Text));
        Assert.Equal("Create Another Account", ui.Focused);

        ui.Press(Key.Enter);
        Assert.False(ui.Form.Sent.Value);
        Assert.Equal("", ui.Form.Name.Value);
        Assert.Equal("Name", ui.Focused);
        Assert.Empty(ui.Errors);
    }

    [Fact]
    public void It_shows_its_icon_while_it_runs_and_its_icon_files_read_as_macOS_reads_them()
    {
        using var ui = new Harness();
        var icon = Assert.IsType<Graphics.Bitmap>(ui.Platform.ApplicationIcon);
        var png = Path.Combine(AppContext.BaseDirectory, "AppIcon.png");
        Assert.Equal(Graphics.PngDecoder.Decode(File.ReadAllBytes(png)).Pixels.ToArray(), icon.Pixels.ToArray());
        AppIconFiles.Check(Path.Combine(AppContext.BaseDirectory, "AppIcon.icns"), png);
    }

    [Fact]
    public void The_walk_script_runs_through_the_automation_server()
    {
        using var ui = new Harness();
        var output = Directory.CreateTempSubdirectory("cis-form-walk-").FullName;
        try
        {
            var replies = AutomationWalk.Run(ui.Platform, ui.App, Path.Combine(AppContext.BaseDirectory, "walk.cis-automate"),
                new Dictionary<string, string> { ["OUT"] = output });
            Assert.Equal("close", replies[^1].Step.Words[0]);
            ui.Platform.RunUntil(() => ui.View.IsClosed);
            Assert.Equal(5, Directory.GetFiles(output, "*.png").Length);
        }
        finally
        {
            Directory.Delete(output, recursive: true);
        }
    }

    [Theory]
    [InlineData(ColorScheme.Light)]
    [InlineData(ColorScheme.Dark)]
    public void It_looks_right_in_light_and_dark_with_what_is_wrong_showing(ColorScheme scheme)
    {
        using var ui = new Harness(scheme);
        ui.Type("Ada Lovelace");
        ui.Press(Key.Tab);
        ui.Type("ada@example");
        ui.Press(Key.Tab);
        ui.Type("Correct7");
        ui.Press(Key.Tab);
        ui.Press(Key.Tab);
        Snapshot.Match(ui.View.Pixels, ui.View.PixelWidth, ui.View.PixelHeight, $"form-{scheme.ToString().ToLowerInvariant()}");
    }

    [Theory]
    [InlineData(ColorScheme.Light)]
    [InlineData(ColorScheme.Dark)]
    public void The_account_made_looks_right_in_light_and_dark(ColorScheme scheme)
    {
        using var ui = new Harness(scheme);
        ui.Form.Name.Value = "Ada Lovelace";
        ui.Form.Email.Value = "ada@example.com";
        ui.Form.Password.Value = ui.Form.Confirm.Value = "Correct horse 7!";
        ui.Form.Country.Value = "United Kingdom";
        ui.Form.Plan.Value = Plan.Pro;
        ui.Form.Newsletter.Value = true;
        ui.Form.AcceptTerms.Value = true;
        Assert.Null(ui.Form.Submit());
        ui.Session.Frames();
        Snapshot.Match(ui.View.Pixels, ui.View.PixelWidth, ui.View.PixelHeight, $"form-sent-{scheme.ToString().ToLowerInvariant()}");
    }
}

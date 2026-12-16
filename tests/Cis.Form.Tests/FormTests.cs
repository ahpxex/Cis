using Cis.Platform;
using Cis.Platform.Headless;
using Cis.Testing;
using Cis.UI.Testing;
using Cis.UI.Testing.Xunit;
using static Cis.UI.Testing.Expectations;

[assembly: CisSessions]

namespace Cis.Form.Tests;

/// <summary>
/// The form launched on the headless platform in the repository's test fonts, every frame checked (damage against a
/// full redraw, the scene before left alone, every accessibility change told, the layout), and used as its user uses
/// it: through what assistive technology reads and the view's input, with locators and expectations that wait.
/// </summary>
public sealed class FormTests
{
    private static AppSession Launch(ColorScheme colorScheme = ColorScheme.Light) =>
        AppSession.Launch(new FormApp(), new AppSessionOptions { Platform = TestSystemFonts.With(new HeadlessOptions { ColorScheme = colorScheme }) });

    private static SignUpForm Form(AppSession ui) => ((FormApp)ui.Application!).Form;

    private static string? Focused(AppSession ui) => ui.Focused?.Label;

    /// <summary>The errors the window shows, in order.</summary>
    private static List<string?> Errors(AppSession ui) =>
        [.. ui.GetByRole(AccessibilityRole.Text).All().Select(n => n.Label).Where(l => l is not null && s_errors.Contains(l))];

    private static readonly HashSet<string> s_errors =
    [
        "Enter your name.", "Enter your email address.", "That doesn't look like an email address.", "Use at least 8 characters.",
        "The passwords don't match.", "Choose your country.", "Accept the terms to create the account.",
    ];

    [Fact]
    public void It_opens_with_the_keyboard_in_the_name_and_nothing_said_wrong_yet()
    {
        using var ui = Launch();
        Assert.Equal("Name", Focused(ui));
        Assert.Empty(Errors(ui));
    }

    [Fact]
    public void Enter_with_the_form_empty_shows_every_error_and_keeps_the_keyboard_in_the_first_field_that_is_wrong()
    {
        using var ui = Launch();
        ui.Press(Key.Enter);
        Assert.Equal(["Enter your name.", "Enter your email address.", "Use at least 8 characters.", "Choose your country.",
            "Accept the terms to create the account."], Errors(ui));
        Assert.Equal("Name", Focused(ui));

        // Put right, the name's goes; Enter again takes the keyboard on to the email.
        ui.Type("Ada");
        Assert.DoesNotContain("Enter your name.", Errors(ui));
        ui.Press(Key.Enter);
        Assert.Equal("Email", Focused(ui));
    }

    [Fact]
    public void A_field_left_wrong_says_so_and_only_that_field()
    {
        using var ui = Launch();
        ui.Press(Key.Tab);
        Assert.Equal("Email", Focused(ui));
        // Leaving the name empty says so as the keyboard moves on.
        Assert.Equal(["Enter your name."], Errors(ui));
        ui.Type("ada@");
        Assert.Equal(["Enter your name."], Errors(ui));
        ui.Press(Key.Tab);
        Assert.Equal(["Enter your name.", "That doesn't look like an email address."], Errors(ui));
    }

    [Fact]
    public void Opening_the_country_list_on_a_fresh_form_doesnt_count_as_leaving_the_country_but_leaving_it_does()
    {
        using var ui = Launch();
        for (var i = 0; i < 4; i++) ui.Press(Key.Tab);
        Assert.Equal("Country", Focused(ui));
        ui.Press(Key.ArrowDown);
        Expect(ui.GetByRole(AccessibilityRole.MenuItem, "Japan")).ToBeVisible();
        ui.Press(Key.Escape);
        Assert.Equal("Country", Focused(ui));
        Assert.DoesNotContain("Choose your country.", Errors(ui));

        // Chosen from the list, it is right; emptied again and left, it says so.
        ui.Press(Key.ArrowDown);
        ui.GetByRole(AccessibilityRole.MenuItem, "Japan").Click();
        Assert.Equal("Japan", Form(ui).Country.Peek());
        Form(ui).Country.Value = "";
        ui.Press(Key.Tab);
        Assert.Contains("Choose your country.", Errors(ui));
    }

    [Fact]
    public void Sent_from_the_bottom_of_a_small_window_the_form_scrolls_back_to_the_first_field_that_is_wrong()
    {
        using var ui = Launch();
        ui.Resize(new Size(340, 420));
        var name = ui.GetByRole(AccessibilityRole.TextField, "Name");
        for (var i = 0; i < 8; i++) ui.Press(Key.Tab);
        Expect(ui.GetByRole(AccessibilityRole.Button, "Create Account")).ToBeFocused();
        // The button was scrolled to; the name is out of sight above, and the driver's click, which doesn't scroll, is refused.
        Expect(name).ToBeHidden();
        Assert.Throws<InvalidOperationException>(() => ui.Driver.Click("Name", AccessibilityRole.TextField));
        ui.Press(Key.Space);
        Expect(name).ToBeFocused();
        // In sight again: a click reaches it.
        Expect(name).ToBeVisible();
        name.Click();
        Expect(name).ToBeFocused();
    }

    [Fact]
    public void Every_control_is_named_and_reached_with_Tab_in_order()
    {
        using var ui = Launch();
        var reached = new List<string?> { Focused(ui) };
        for (var i = 0; i < 10; i++)
        {
            ui.Press(Key.Tab);
            reached.Add(Focused(ui));
        }
        // The plan's choices are one stop, at the chosen one.
        Assert.Equal(["Name", "Email", "Password", "Confirm Password", "Country", "Free", "Send me the monthly newsletter",
            "I accept the terms of service", "Create Account", "Name", "Email"], reached);
    }

    [Fact]
    public void The_password_shows_how_strong_it_is_as_it_is_typed()
    {
        using var ui = Launch();
        var strength = ui.GetByRole(AccessibilityRole.ProgressIndicator, "Password strength");
        Expect(strength).ToHaveCount(0);
        ui.GetByRole(AccessibilityRole.TextField, "Password").Type("longenough");
        Expect(strength).ToHaveValue("Weak");
        Expect(ui.GetByText("Weak")).ToBeVisible();
        ui.Type(" Too 7!");
        Expect(strength).ToHaveValue("Strong");
        // The password itself is never read out.
        Assert.DoesNotContain(ui.Driver.Nodes(), n => n.Value?.Contains("longenough", StringComparison.Ordinal) == true);
    }

    [Fact]
    public void A_form_sent_right_shows_the_account_made_and_another_starts_from_an_empty_form()
    {
        using var ui = Launch();
        Form(ui).Name.Value = "Ada Lovelace";
        Form(ui).Email.Value = "ada@example.com";
        Form(ui).Password.Value = Form(ui).Confirm.Value = "Correct horse 7!";
        Form(ui).Country.Value = "Kenya";
        ui.Frames();
        ui.GetByRole(AccessibilityRole.RadioButton, "Team").Click();
        ui.GetByRole(AccessibilityRole.CheckBox, "I accept the terms of service").Check();
        ui.Press(Key.Tab);
        Expect(ui.GetByRole(AccessibilityRole.Button, "Create Account")).ToBeFocused();
        ui.Press(Key.Space);

        Assert.True(Form(ui).Sent.Value);
        foreach (var shown in (string[])["Welcome, Ada Lovelace!", "Kenya", "Team", "Off"]) Expect(ui.GetByText(shown)).ToBeVisible();
        Expect(ui.GetByRole(AccessibilityRole.Button, "Create Another Account")).ToBeFocused();

        ui.Press(Key.Enter);
        Assert.False(Form(ui).Sent.Value);
        Assert.Equal("", Form(ui).Name.Value);
        Assert.Equal("Name", Focused(ui));
        Assert.Empty(Errors(ui));
    }

    [Fact]
    public void It_shows_its_icon_while_it_runs_and_its_icon_files_read_as_macOS_reads_them()
    {
        using var ui = Launch();
        var icon = Assert.IsType<Graphics.Bitmap>(ui.Platform.ApplicationIcon);
        var png = Path.Combine(AppContext.BaseDirectory, "AppIcon.png");
        Assert.Equal(Graphics.PngDecoder.Decode(File.ReadAllBytes(png)).Pixels.ToArray(), icon.Pixels.ToArray());
        AppIconFiles.Check(Path.Combine(AppContext.BaseDirectory, "AppIcon.icns"), png);
    }

    [Fact]
    public void Its_icon_file_for_Windows_reads_as_Windows_reads_it() => AppIconFiles.CheckIco(Path.Combine(AppContext.BaseDirectory, "AppIcon.ico"));

    [Fact]
    public void The_walk_script_runs_through_the_automation_server()
    {
        using var ui = Launch();
        var output = Directory.CreateTempSubdirectory("cis-form-walk-").FullName;
        try
        {
            var replies = ui.RunScript(Path.Combine(AppContext.BaseDirectory, "walk.cis-automate"), new Dictionary<string, string> { ["OUT"] = output });
            Assert.Equal("close", replies[^1].Step.Words[0]);
            ui.WaitUntil(() => ui.View.IsClosed);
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
        using var ui = Launch(scheme);
        ui.Type("Ada Lovelace");
        ui.Press(Key.Tab);
        ui.Type("ada@example");
        ui.Press(Key.Tab);
        ui.Type("Correct7");
        ui.Press(Key.Tab);
        ui.Press(Key.Tab);
        Expect(ui).ToMatchScreenshot($"form-{scheme.ToString().ToLowerInvariant()}");
    }

    [Theory]
    [InlineData(ColorScheme.Light)]
    [InlineData(ColorScheme.Dark)]
    public void The_account_made_looks_right_in_light_and_dark(ColorScheme scheme)
    {
        using var ui = Launch(scheme);
        Form(ui).Name.Value = "Ada Lovelace";
        Form(ui).Email.Value = "ada@example.com";
        Form(ui).Password.Value = Form(ui).Confirm.Value = "Correct horse 7!";
        Form(ui).Country.Value = "United Kingdom";
        Form(ui).Plan.Value = Plan.Pro;
        Form(ui).Newsletter.Value = true;
        Form(ui).AcceptTerms.Value = true;
        Assert.Null(Form(ui).Submit());
        ui.Frames();
        Expect(ui).ToMatchScreenshot($"form-sent-{scheme.ToString().ToLowerInvariant()}");
    }
}

using Cis.Platform;
using Cis.Platform.Headless;
using Cis.Testing;
using Cis.UI;
using Cis.UI.Testing;
using Cis.UI.Testing.Xunit;
using Bitmap = Cis.Graphics.Bitmap;

[assembly: CisSessions]

namespace Cis.Settings.Tests;

/// <summary>
/// The app launched on the headless platform in the repository's test fonts, every frame checked (damage against a
/// full redraw, the scene before left alone, every accessibility change told, the layout), and used as its user uses
/// it: through what assistive technology reads and the view's input.
/// </summary>
public sealed class SettingsTests
{
    private sealed class Harness : IDisposable
    {
        public Harness(ColorScheme colorScheme = ColorScheme.Light, Preferences? preferences = null, PreferencesStorage? storage = null,
            bool hasLaunchAtLogin = true, bool loginNeedsApproval = false, bool refusesLogin = false,
            PermissionKind[]? usageDescriptions = null, Biometry biometry = Biometry.TouchId, bool hasDevicePassword = true,
            PermissionStatus screenRecording = PermissionStatus.NotDetermined, SystemNames? names = null, ContrastPreference contrast = default)
        {
            App = new SettingsApp(preferences ?? new Preferences(), storage);
            Ui = AppSession.Launch(App, new AppSessionOptions
            {
                Platform = TestSystemFonts.With(new HeadlessOptions
                {
                    ColorScheme = colorScheme,
                    Contrast = contrast,
                    HasLaunchAtLogin = hasLaunchAtLogin,
                    LaunchAtLoginNeedsApproval = loginNeedsApproval,
                    RefusesLaunchAtLogin = refusesLogin,
                    // What the bundle says why it uses (Cis.Settings.csproj).
                    UsageDescriptions = usageDescriptions ?? [PermissionKind.Camera, PermissionKind.Microphone, PermissionKind.Location],
                    Biometry = biometry,
                    HasDevicePassword = hasDevicePassword,
                    PermissionStatuses = new Dictionary<PermissionKind, PermissionStatus> { [PermissionKind.ScreenRecording] = screenRecording },
                    // A Mac's, as the rest of this platform is (Touch ID, the permissions it asks for in its prompt).
                    SystemNames = names ?? SystemNames.MacOS,
                }),
            });
        }

        public AppSession Ui { get; }

        public HeadlessPlatform Platform => Ui.Platform;

        public SettingsApp App { get; }

        public Preferences Preferences => App.Preferences;

        public Window Window => App.MainWindow!;

        public HeadlessView View => Ui.View;

        public WindowSession Session => Ui.Session;

        public WindowDriver Driver => Ui.Driver;

        public void Click(string label, AccessibilityRole? role = null) => Ui.Locate(NodeQuery.For(label, role)).Click();

        public void Press(Key key, KeyModifiers modifiers = KeyModifiers.None) => Ui.Press(key, modifiers);

        public void Show(Section section)
        {
            Click(Sections.TitleOf(section), AccessibilityRole.ListItem);
            Assert.Equal(section, App.Section.Peek());
        }

        public bool IsEnabled(string label, AccessibilityRole role) =>
            (Driver.Find(label, role).States & AccessibilityStates.Disabled) == 0;

        public bool IsChecked(string label, AccessibilityRole role) =>
            (Driver.Find(label, role).States & AccessibilityStates.Checked) != 0;

        public bool IsSelected(string label, AccessibilityRole role) =>
            (Driver.Find(label, role).States & AccessibilityStates.Selected) != 0;

        public string? Focused => Driver.Focused()?.Label;

        public void Dispose() => Ui.Dispose();
    }

    [Fact]
    public void The_sidebar_shows_each_section_and_says_which_is_shown()
    {
        using var ui = new Harness();
        Assert.True(ui.IsSelected("General", AccessibilityRole.ListItem));
        Assert.True(ui.Driver.Has("Open at login", AccessibilityRole.Switch));
        foreach (var section in Enum.GetValues<Section>())
        {
            ui.Show(section);
            var title = Sections.TitleOf(section);
            Assert.True(ui.IsSelected(title, AccessibilityRole.ListItem));
            Assert.Single(Enum.GetValues<Section>(), s => ui.IsSelected(Sections.TitleOf(s), AccessibilityRole.ListItem));
            Assert.True(ui.Driver.Has(Sections.DescriptionOf(section), AccessibilityRole.Text));
        }
        // Each page has only its own settings.
        Assert.True(ui.Driver.Has("Share usage data", AccessibilityRole.Switch));
        Assert.False(ui.Driver.Has("Open at login", AccessibilityRole.Switch));
    }

    [Fact]
    public void How_the_app_looks_changes_as_it_is_chosen_and_follows_the_system_on_auto()
    {
        using var ui = new Harness();
        ui.Show(Section.Appearance);
        Assert.Equal(ColorScheme.Light, ui.Window.Theme.ColorScheme);
        Assert.True(ui.IsChecked("Auto", AccessibilityRole.RadioButton));

        // On auto, the system turning dark turns the app dark.
        ui.View.SetColorScheme(ColorScheme.Dark);
        ui.Session.Settle();
        Assert.Equal(ColorScheme.Dark, ui.Window.Theme.ColorScheme);
        ui.Click("Light", AccessibilityRole.RadioButton);
        Assert.Equal(Appearance.Light, ui.Preferences.Appearance.Peek());
        Assert.Equal(ColorScheme.Light, ui.Window.Theme.ColorScheme);
        ui.Click("Dark", AccessibilityRole.RadioButton);
        Assert.Equal(ColorScheme.Dark, ui.Window.Theme.ColorScheme);
        // Told dark, the system turning light leaves it dark.
        ui.View.SetColorScheme(ColorScheme.Light);
        ui.Session.Settle();
        Assert.Equal(ColorScheme.Dark, ui.Window.Theme.ColorScheme);

        // The accent: the swatch chosen is the one marked, and the theme's.
        ui.Click("Green", AccessibilityRole.RadioButton);
        Assert.True(ui.IsChecked("Green", AccessibilityRole.RadioButton));
        Assert.False(ui.IsChecked("Blue", AccessibilityRole.RadioButton));
        Assert.Equal(Preferences.ColorOf(AccentColor.Green, ColorScheme.Dark), ui.Window.Theme.Accent);

        // A custom accent, picked in the color panel: chosen as the panel opens, each pick the theme's at once.
        ui.Click("Pick a Custom Accent Color", AccessibilityRole.Button);
        Assert.True(ui.IsChecked("Custom", AccessibilityRole.RadioButton));
        Assert.True(ui.Platform.ColorPanel!.IsOpen);
        Assert.Equal(Preferences.DefaultCustomAccent, ui.Platform.ColorPanel.Value);
        ui.Platform.ColorPanel.Pick(Color.FromRgb(200, 40, 90));
        ui.Session.Settle();
        Assert.Equal(Color.FromRgb(200, 40, 90), ui.Preferences.CustomAccent.Peek());
        Assert.Equal(Preferences.ColorOf(AccentColor.Custom, ColorScheme.Dark, custom: Color.FromRgb(200, 40, 90)), ui.Window.Theme.Accent);
        ui.Platform.ColorPanel.Close();
        ui.Click("Green", AccessibilityRole.RadioButton);

        // The text size, from the slider's keys: the window's text grows with it.
        var title = ui.Driver.Find("Accent color", AccessibilityRole.Text).Bounds.Height;
        ui.Driver.Click("Text size", AccessibilityRole.Slider);
        ui.Press(Key.End);
        Assert.Equal(Preferences.MaxTextSize, ui.Preferences.TextSize.Peek());
        Assert.Equal("18 points", ui.Driver.Find("Text size", AccessibilityRole.Slider).Value);
        Assert.Equal((float)Preferences.MaxTextSize, ui.Window.Theme.FontSize);
        Assert.True(ui.Driver.Find("Accent color", AccessibilityRole.Text).Bounds.Height > title);
    }

    /// <summary>
    /// The window follows what the user asks the system of contrast as it changes: a high contrast theme's colors over
    /// the appearance and accent chosen (which the page says, and can't change meanwhile) in the text size chosen, then
    /// the theme chosen with more contrast, then as it was.
    /// </summary>
    [Fact]
    public void The_window_follows_the_contrast_the_user_asks_for_the_system_colors_over_the_appearance_and_accent_chosen()
    {
        using var ui = new Harness();
        ui.Preferences.Accent.Value = AccentColor.Purple;
        ui.Preferences.TextSize.Value = 16;
        ui.Show(Section.Appearance);
        var standard = ui.Window.Theme;
        Assert.Equal(ui.Preferences.ThemeFor(ColorScheme.Light), standard);
        Assert.False(ui.Driver.Has("A contrast theme is on", AccessibilityRole.Group));

        var black = ContrastThemes.Black;
        ui.View.SetContrast(ContrastPreference.HighContrast(black));
        ui.Session.Settle();
        Assert.Equal(black, ui.Window.Theme.HighContrastColors);
        Assert.Equal(black.Highlight, ui.Window.Theme.Accent);
        Assert.Equal(16, ui.Window.Theme.FontSize);
        Assert.True(ui.Driver.Has("A contrast theme is on", AccessibilityRole.Group));
        Assert.False(ui.IsEnabled("Dark", AccessibilityRole.RadioButton));
        Assert.False(ui.IsEnabled("Green", AccessibilityRole.RadioButton));
        Assert.True(ui.IsEnabled("Text size", AccessibilityRole.Slider));
        // The sidebar's icons are drawn in the system's colors too: the chosen row's in its highlight's text color.
        var content = ui.Window.Content!;
        Assert.DoesNotContain(Descendants(content).OfType<Icon>(), icon => icon.Background is not null);

        ui.View.SetContrast(ContrastPreference.Increased);
        ui.Session.Settle();
        Assert.Equal(standard.WithIncreasedContrast(), ui.Window.Theme);
        Assert.False(ui.Driver.Has("A contrast theme is on", AccessibilityRole.Group));
        Assert.True(ui.IsEnabled("Green", AccessibilityRole.RadioButton));
        Assert.Contains(Descendants(content).OfType<Icon>(), icon => icon.Background is not null);

        ui.View.SetContrast(ContrastPreference.Standard);
        ui.Session.Settle();
        Assert.Equal(standard, ui.Window.Theme);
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

    [Fact]
    public void What_depends_on_another_setting_can_be_changed_only_while_that_is_on()
    {
        using var ui = new Harness();
        Assert.True(ui.IsEnabled("Beta", AccessibilityRole.RadioButton));
        ui.Click("Automatic updates", AccessibilityRole.Switch);
        Assert.False(ui.IsEnabled("Stable", AccessibilityRole.RadioButton));
        Assert.False(ui.IsEnabled("Beta", AccessibilityRole.RadioButton));

        ui.Show(Section.Notifications);
        // Quiet hours' times wait for quiet hours.
        Assert.False(ui.IsEnabled("From", AccessibilityRole.PopUpButton));
        ui.Click("Quiet hours", AccessibilityRole.Switch);
        Assert.True(ui.IsEnabled("From", AccessibilityRole.PopUpButton));
        Assert.True(ui.IsEnabled("Until", AccessibilityRole.PopUpButton));
        // With notifications off, everything about them waits, whatever it is set to.
        ui.Click("Allow notifications", AccessibilityRole.Switch);
        foreach (var (label, role) in new[]
        {
            ("Show previews", AccessibilityRole.PopUpButton), ("Play sounds", AccessibilityRole.Switch),
            ("Badge app icon", AccessibilityRole.Switch), ("Quiet hours", AccessibilityRole.Switch),
            ("From", AccessibilityRole.PopUpButton), ("Until", AccessibilityRole.PopUpButton),
        })
        {
            Assert.False(ui.IsEnabled(label, role), label);
        }
        Assert.True(ui.Preferences.QuietHours.Peek());
        // Tab passes them by, round from the sidebar and back to it.
        var stops = new List<string?>();
        for (var i = 0; i < 8; i++)
        {
            ui.Press(Key.Tab);
            stops.Add(ui.Focused);
        }
        Assert.DoesNotContain("Play sounds", stops);
        Assert.DoesNotContain("From", stops);
        Assert.Contains("Allow notifications", stops);
    }

    [Fact]
    public void A_quiet_hour_is_chosen_from_the_list_and_reads_as_a_clock_does()
    {
        using var ui = new Harness();
        ui.Show(Section.Notifications);
        ui.Click("Quiet hours", AccessibilityRole.Switch);
        ui.Click("Until", AccessibilityRole.PopUpButton);
        // The list opens on the hour chosen.
        Assert.Equal("7 AM", ui.Focused);
        ui.Press(Key.ArrowDown);
        ui.Press(Key.Enter);
        Assert.Equal(8, ui.Preferences.QuietTo.Peek());
        Assert.Equal("8 AM", ui.Driver.Find("Until", AccessibilityRole.PopUpButton).Value);
        Assert.Equal("Until", ui.Focused);
    }

    [Fact]
    public void The_system_accent_follows_the_users_choice_kept_readable()
    {
        using var ui = new Harness();
        ui.Show(Section.Appearance);
        ui.Click("System", AccessibilityRole.RadioButton);
        Assert.Equal(AccentColor.System, ui.Preferences.Accent.Peek());
        // macOS's blue, a step darker so that white text reads on it.
        var blue = Theme.Light.WithAccent(Color.FromRgb(0x00, 0x7A, 0xFF)).Accent;
        Assert.Equal(blue, ui.Window.Theme.Accent);
        Assert.NotEqual(Color.FromRgb(0x00, 0x7A, 0xFF), blue);

        // The user picks another in the system's settings: the window follows at once.
        var purple = Color.FromRgb(0x95, 0x3D, 0x96);
        ui.Platform.SetSystemColors(new SystemColors(purple, purple), new SystemColors(purple, purple));
        ui.Session.Settle();
        Assert.Equal(purple, ui.Window.Theme.Accent);
    }

    [Fact]
    public void Starting_over_asks_once_more_and_can_be_called_off()
    {
        using var ui = new Harness();
        ui.Show(Section.Privacy);
        // As it started, there is nothing to reset.
        Assert.False(ui.IsEnabled("Reset…", AccessibilityRole.Button));
        ui.Click("Share usage data", AccessibilityRole.Switch);
        ui.Preferences.Accent.Value = AccentColor.Pink;
        ui.Session.Settle();
        Assert.True(ui.IsEnabled("Reset…", AccessibilityRole.Button));

        // Asked, it asks in an alert: the keyboard goes to calling it off, the safe choice, and Enter takes it.
        ui.Click("Reset…", AccessibilityRole.Button);
        Assert.True(ui.Driver.Has("Reset all settings?", AccessibilityRole.Dialog));
        Assert.Equal("Cancel", ui.Focused);
        ui.Press(Key.Enter);
        Assert.False(ui.Driver.Has("Reset all settings?", AccessibilityRole.Dialog));
        Assert.True(ui.Preferences.ShareUsage.Peek());
        // Focus is back on what asked.
        Assert.Equal("Reset…", ui.Focused);

        // Confirmed, every setting is as it started, and there is nothing to reset again.
        ui.Click("Reset…", AccessibilityRole.Button);
        ui.Click("Reset", AccessibilityRole.Button);
        Assert.True(ui.Preferences.IsDefault);
        Assert.False(ui.IsChecked("Share usage data", AccessibilityRole.Switch));
        Assert.False(ui.Driver.Has("Reset all settings?", AccessibilityRole.Dialog));
        Assert.False(ui.IsEnabled("Reset…", AccessibilityRole.Button));
        Assert.Equal(Theme.Light.Accent, ui.Window.Theme.Accent);
    }

    [Fact]
    public void Starting_over_can_first_ask_the_user_to_confirm_its_them_and_does_nothing_on_anything_else()
    {
        using var ui = new Harness();
        var authentication = Assert.IsType<HeadlessUserAuthentication>(ui.Platform.UserAuthentication);
        ui.Show(Section.Privacy);
        Assert.True(ui.Driver.Has("Ask for Touch ID or your password before resetting.", AccessibilityRole.Text));
        ui.Click("Confirm it's you", AccessibilityRole.Switch);
        Assert.True(ui.Preferences.ConfirmReset.Peek());
        ui.Preferences.Accent.Value = AccentColor.Pink;

        // Called off in the system's prompt: nothing changes, and nothing is said.
        ui.Click("Reset…", AccessibilityRole.Button);
        ui.Click("Reset", AccessibilityRole.Button);
        Assert.Equal(("reset all settings", false), authentication.Asking);
        authentication.Answer(AuthenticationResult.Cancelled);
        ui.Ui.WaitUntil(() => authentication.Asking is null);
        ui.Ui.Frames();
        Assert.Equal(AccentColor.Pink, ui.Preferences.Accent.Peek());
        Assert.Empty(ui.Window.Toasts);

        // Not the owner: nothing changes, and the window says why.
        ui.Click("Reset…", AccessibilityRole.Button);
        ui.Click("Reset", AccessibilityRole.Button);
        authentication.Answer(AuthenticationResult.Failed);
        ui.Ui.WaitUntil(() => ui.Window.Toasts.Count > 0);
        Assert.Equal("Couldn't confirm it's you, so nothing was reset.", Assert.Single(ui.Window.Toasts).Message);
        Assert.Equal(AccentColor.Pink, ui.Preferences.Accent.Peek());

        // Confirmed: every setting is as it started, asking first included.
        ui.Click("Reset…", AccessibilityRole.Button);
        ui.Click("Reset", AccessibilityRole.Button);
        authentication.Answer(AuthenticationResult.Succeeded);
        ui.Ui.WaitUntil(() => ui.Preferences.IsDefault);
        ui.Ui.Frames();
        Assert.False(ui.IsChecked("Confirm it's you", AccessibilityRole.Switch));
        Assert.Equal(3, authentication.Requests);
    }

    [Fact]
    public void Where_the_mac_has_no_password_confirming_is_off_and_one_carried_over_says_why_nothing_was_reset()
    {
        var preferences = new Preferences();
        preferences.ConfirmReset.Value = true;
        using var ui = new Harness(preferences: preferences, biometry: Biometry.None, hasDevicePassword: false);
        ui.Show(Section.Privacy);
        Assert.True(ui.Driver.Has("This Mac has no password to ask for.", AccessibilityRole.Text));
        Assert.False(ui.IsEnabled("Confirm it's you", AccessibilityRole.Switch));
        ui.Click("Reset…", AccessibilityRole.Button);
        ui.Click("Reset", AccessibilityRole.Button);
        ui.Ui.WaitUntil(() => ui.Window.Toasts.Count > 0);
        Assert.StartsWith("Couldn't ask you to confirm it's you", Assert.Single(ui.Window.Toasts).Message);
        Assert.True(preferences.ConfirmReset.Peek());

        // The user sets a password and Touch ID up in System Settings: the row says so and can be turned on.
        ui.Platform.UserAuthentication!.SetDevice(hasDevicePassword: true, Biometry.TouchId);
        ui.Ui.Frames();
        Assert.True(ui.Driver.Has("Ask for Touch ID or your password before resetting.", AccessibilityRole.Text));
        Assert.True(ui.IsEnabled("Confirm it's you", AccessibilityRole.Switch));
    }

    [Fact]
    public void On_windows_the_rows_name_the_pc_and_its_settings_app()
    {
        using var ui = new Harness(names: SystemNames.Windows, loginNeedsApproval: true, biometry: Biometry.None, hasDevicePassword: false);
        Assert.True(ui.Driver.Has("Start the app when you log in to your PC.", AccessibilityRole.Text));
        ui.Click("Open at login", AccessibilityRole.Switch);
        Assert.True(ui.Driver.Has("Allow it in Settings.", AccessibilityRole.Text));
        Assert.True(ui.Driver.Has("Open Settings for login items", AccessibilityRole.Button));
        ui.Show(Section.Privacy);
        Assert.True(ui.Driver.Has("This PC has no Windows Hello PIN to ask for.", AccessibilityRole.Text));
        Assert.True(ui.Driver.Has("Open Settings for Screen recording", AccessibilityRole.Button));
        Assert.True(ui.Driver.Has("Needs screen recording: allow it in Settings first.", AccessibilityRole.Text));
        Assert.DoesNotContain("System Settings", ui.Driver.DescribeTree(), StringComparison.Ordinal);
        Assert.DoesNotContain("Mac", ui.Driver.DescribeTree(), StringComparison.Ordinal);
    }

    [Fact]
    public void On_windows_confirming_its_you_names_windows_hello()
    {
        using var ui = new Harness(names: SystemNames.Windows, biometry: Biometry.WindowsHelloFingerprint);
        ui.Show(Section.Privacy);
        Assert.True(ui.Driver.Has("Ask for your fingerprint or your Windows Hello PIN before resetting.", AccessibilityRole.Text));
    }

    [Fact]
    public void Each_permission_says_whether_the_user_allowed_it_and_leads_to_where_they_can()
    {
        using var ui = new Harness(usageDescriptions: [PermissionKind.Camera]);
        var permissions = Assert.IsType<HeadlessPermissions>(ui.Platform.Permissions);
        ui.Show(Section.Privacy);
        // The camera, microphone and location are asked for in the system's prompt; screen recording only in System Settings.
        Assert.True(ui.Driver.Has("Allow Camera", AccessibilityRole.Button));
        Assert.True(ui.Driver.Has("Allow Microphone", AccessibilityRole.Button));
        Assert.True(ui.Driver.Has("Allow Location", AccessibilityRole.Button));
        Assert.False(ui.Driver.Has("Allow Screen recording", AccessibilityRole.Button));
        Assert.True(ui.Driver.Has("Open System Settings for Screen recording", AccessibilityRole.Button));
        Assert.True(ui.Driver.Has("Open System Settings for Accessibility", AccessibilityRole.Button));

        ui.Click("Allow Camera", AccessibilityRole.Button);
        Assert.Equal([PermissionKind.Camera], permissions.Asking);
        permissions.Answer(PermissionKind.Camera, allow: false);
        ui.Ui.WaitUntil(() => ui.Driver.Has("Open System Settings for Camera", AccessibilityRole.Button));
        Assert.False(ui.Driver.Has("Allow Camera", AccessibilityRole.Button));
        ui.Click("Open System Settings for Camera", AccessibilityRole.Button);
        Assert.Equal([PermissionKind.Camera], permissions.SettingsOpened);

        // Allowed there: read as the app comes back.
        ui.Platform.SetActive(false);
        permissions.SetStatus(PermissionKind.Camera, PermissionStatus.Granted);
        ui.Platform.SetActive(true);
        ui.Ui.Frames();
        Assert.False(ui.Driver.Has("Open System Settings for Camera", AccessibilityRole.Button));
        Assert.True(ui.Driver.Has("Allowed", AccessibilityRole.Text));

        // The microphone isn't declared here: the app can't ask, and says so.
        ui.Click("Allow Microphone", AccessibilityRole.Button);
        ui.Ui.WaitUntil(() => ui.Window.Toasts.Count > 0);
        Assert.StartsWith("Couldn't ask for the microphone.", Assert.Single(ui.Window.Toasts).Message);
        Assert.Empty(permissions.Asking);
    }

    [Fact]
    public void Without_screen_recording_allowed_a_screenshot_says_what_it_needs_and_leads_there_never_asking()
    {
        using var ui = new Harness();
        var permissions = Assert.IsType<HeadlessPermissions>(ui.Platform.Permissions);
        var capture = ui.Platform.ScreenCapture!;
        ui.Show(Section.Privacy);
        Assert.True(ui.Driver.Has("Needs screen recording: allow it in System Settings first.", AccessibilityRole.Text));

        ui.Click("Take a Screenshot", AccessibilityRole.Button);
        ui.Ui.WaitUntil(() => ui.Window.Toasts.Count > 0);
        Assert.StartsWith("Taking a screenshot needs screen recording.", Assert.Single(ui.Window.Toasts).Message);
        Assert.False(ui.Driver.Has("Screenshot of the main display", AccessibilityRole.Image));
        ui.Click("Open System Settings", AccessibilityRole.Button);
        Assert.Equal([PermissionKind.ScreenRecording], permissions.SettingsOpened);
        // Nothing was captured, and the system never asked the user.
        Assert.Equal(0, capture.Captures);
        Assert.Empty(permissions.Prompts);
        Assert.Empty(permissions.Asking);
        Assert.Equal(PermissionStatus.NotDetermined, permissions.Status(PermissionKind.ScreenRecording));
    }

    [Fact]
    public void With_screen_recording_allowed_a_screenshot_of_the_main_display_shows_on_the_page_scaled_down()
    {
        using var ui = new Harness(screenRecording: PermissionStatus.Granted);
        var capture = ui.Platform.ScreenCapture!;
        var screen = ui.Platform.Options.MainScreen;
        // The main display (1440 × 900): its left half black, its right half white.
        var width = (int)screen.Width;
        var content = Bitmap.Create(width, (int)screen.Height, width, static (pixels, width) =>
        {
            for (var i = 0; i < pixels.Length; i += 4)
            {
                pixels[i] = pixels[i + 1] = pixels[i + 2] = (byte)(i / 4 % width < width / 2 ? 0 : 255);
                pixels[i + 3] = 255;
            }
        });
        capture.SetSource(new CaptureDisplay("main", screen, ui.Platform.Options.Scale, "main", IsMain: true), content);
        ui.Show(Section.Privacy);
        Assert.True(ui.Driver.Has("Capture the main display and show it here, scaled down. It isn't saved.", AccessibilityRole.Text));

        ui.Click("Take a Screenshot", AccessibilityRole.Button);
        ui.Ui.WaitUntil(() => ui.Driver.Has("Screenshot of the main display", AccessibilityRole.Image));
        Assert.Equal(1, capture.Captures);
        Assert.Empty(ui.Window.Toasts);
        // Fitted within 320 × 240 points: 320 × 200 in a one-point frame, its halves as the display's.
        ui.Ui.Locate(NodeQuery.For("Screenshot of the main display", AccessibilityRole.Image)).ScrollIntoView();
        var shot = ui.Driver.Find("Screenshot of the main display", AccessibilityRole.Image).Bounds;
        Assert.Equal(new Size(322, 202), shot.Size);
        Assert.Equal(0, Gray(ui, shot.X + 40, shot.Y + 100));
        Assert.Equal(255, Gray(ui, shot.X + 280, shot.Y + 100));
        Assert.Empty(ui.Platform.Permissions!.Prompts);
        Snapshot.Match(ui.View.Pixels, ui.View.PixelWidth, ui.View.PixelHeight, "settings-privacy-screenshot");
    }

    // The gray the window shows at a point.
    private static byte Gray(Harness ui, float x, float y)
    {
        var scale = ui.Window.Scale;
        return ui.View.Pixels[(((int)(y * scale) * ui.View.PixelWidth) + (int)(x * scale)) * 4];
    }

    [Fact]
    public void Opening_at_login_is_the_systems_setting_the_switch_shows_and_asks_to_change()
    {
        using var ui = new Harness();
        var login = Assert.IsType<HeadlessLaunchAtLogin>(ui.Platform.LaunchAtLogin);
        Assert.False(ui.IsChecked("Open at login", AccessibilityRole.Switch));
        Assert.False(ui.Driver.Has("Open System Settings for login items", AccessibilityRole.Button));

        ui.Click("Open at login", AccessibilityRole.Switch);
        Assert.Equal(LaunchAtLoginStatus.On, login.Status);
        Assert.True(ui.IsChecked("Open at login", AccessibilityRole.Switch));

        // The user turns it off in System Settings, which macOS then reports as waiting for them; the app reads it as
        // it comes back to the front, and offers the way there.
        login.TurnOffInSettings();
        ui.Platform.SetActive(false);
        ui.Platform.SetActive(true);
        ui.Ui.Frames();
        Assert.True(ui.Driver.Has("Allow it in System Settings.", AccessibilityRole.Text));
        ui.Click("Open System Settings for login items", AccessibilityRole.Button);
        Assert.Equal(1, login.SettingsOpened);

        ui.Click("Open at login", AccessibilityRole.Switch);
        Assert.Equal(LaunchAtLoginStatus.Off, login.Status);
        Assert.False(ui.IsChecked("Open at login", AccessibilityRole.Switch));
        Assert.False(ui.Driver.Has("Open System Settings for login items", AccessibilityRole.Button));
        // It isn't one of the app's own settings: starting over leaves it alone.
        Assert.True(ui.Preferences.IsDefault);
    }

    [Fact]
    public void Opening_at_login_waits_for_the_user_says_a_refusal_and_is_off_where_the_app_cant_ask()
    {
        using (var ui = new Harness(loginNeedsApproval: true))
        {
            ui.Click("Open at login", AccessibilityRole.Switch);
            Assert.True(ui.IsChecked("Open at login", AccessibilityRole.Switch));
            Assert.True(ui.Driver.Has("Open System Settings for login items", AccessibilityRole.Button));
            Assert.IsType<HeadlessLaunchAtLogin>(ui.Platform.LaunchAtLogin).Approve();
            ui.Platform.SetActive(false);
            ui.Platform.SetActive(true);
            ui.Ui.Frames();
            Assert.False(ui.Driver.Has("Open System Settings for login items", AccessibilityRole.Button));
            Assert.True(ui.IsChecked("Open at login", AccessibilityRole.Switch));
        }

        using (var ui = new Harness(refusesLogin: true))
        {
            ui.Click("Open at login", AccessibilityRole.Switch);
            var toast = Assert.Single(ui.Window.Toasts);
            Assert.StartsWith("Couldn't change opening at login.", toast.Message);
            Assert.False(ui.IsChecked("Open at login", AccessibilityRole.Switch));
        }

        using (var ui = new Harness(hasLaunchAtLogin: false))
        {
            Assert.True(ui.Driver.Has("Only the installed app can open at login.", AccessibilityRole.Text));
            Assert.Equal(AccessibilityStates.Disabled, ui.Driver.Find("Open at login", AccessibilityRole.Switch).States & AccessibilityStates.Disabled);
        }
    }

    [Fact]
    public void Started_again_the_app_brings_its_window_forward()
    {
        using var ui = new Harness();
        var activations = ui.View.Activations;
        ui.Platform.StartSecondInstance([]);
        ui.Ui.Frames();
        Assert.Equal(activations + 1, ui.View.Activations);
    }

    [Fact]
    public void A_save_that_fails_is_told_in_the_window_and_can_be_tried_again()
    {
        var folder = Directory.CreateTempSubdirectory("cis-settings-app-").FullName;
        try
        {
            // A file where the settings' folder should be: no write can make it.
            var blocker = Path.Combine(folder, "blocked");
            File.WriteAllText(blocker, "");
            var storage = new PreferencesStorage(Path.Combine(blocker, "settings.json"));
            using var ui = new Harness(storage: storage);
            ui.Click("Automatic updates", AccessibilityRole.Switch);
            ui.Platform.AdvanceTime(SettingsApp.SaveDelay);
            ui.Session.WaitUntil(() => ui.Window.Toasts.Count > 0);
            var toast = Assert.Single(ui.Window.Toasts);
            Assert.StartsWith("Couldn't save your settings.", toast.Message, StringComparison.Ordinal);
            Assert.Equal(NoticeStyle.Error, toast.Style);

            File.Delete(blocker);
            ui.Click("Try Again", AccessibilityRole.Button);
            Assert.Empty(ui.Window.Toasts);
            var saved = new Preferences();
            storage.Load(saved);
            Assert.False(saved.AutomaticUpdates.Peek());
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void The_window_opens_where_it_last_was_and_keeps_where_it_goes_with_the_settings()
    {
        var folder = Directory.CreateTempSubdirectory("cis-settings-app-").FullName;
        try
        {
            var storage = new PreferencesStorage(Path.Combine(folder, "settings.json"));
            var kept = new WindowPlacement(new Rect(100, 80, 700, 500), false);
            var preferences = new Preferences();
            preferences.Placement.Value = kept;
            using var ui = new Harness(preferences: preferences, storage: storage);
            Assert.Equal(kept, ui.View.Placement);

            ui.View.Move(new Point(200, 90));
            ui.View.Resize(new Size(100, 100));
            var moved = new WindowPlacement(new Rect(new Point(200, 90), SettingsWindow.MinSize), false);
            Assert.Equal(moved, ui.Preferences.Placement.Peek());
            ui.Window.SetFullScreen(true);
            ui.Session.Settle();
            Assert.Equal(moved with { IsFullScreen = true }, ui.Preferences.Placement.Peek());
            ui.Platform.AdvanceTime(SettingsApp.SaveDelay);
            Assert.True(SpinWait.SpinUntil(() => storage.Exists, HeadlessPlatform.DefaultWait), "The placement was never written.");
            Assert.Equal(moved with { IsFullScreen = true }, Read(storage).Placement.Peek());
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void Changes_are_saved_a_moment_after_and_when_the_window_closes()
    {
        var folder = Directory.CreateTempSubdirectory("cis-settings-app-").FullName;
        try
        {
            var storage = new PreferencesStorage(Path.Combine(folder, "settings.json"));
            using var ui = new Harness(storage: storage);
            ui.Click("Automatic updates", AccessibilityRole.Switch);
            Assert.False(storage.Exists);
            ui.Platform.AdvanceTime(SettingsApp.SaveDelay);
            // Written off the UI thread, which hears nothing of a write that went well.
            Assert.True(SpinWait.SpinUntil(() => storage.Exists, HeadlessPlatform.DefaultWait), "The change was never written.");
            Assert.False(Read(storage).AutomaticUpdates.Peek());

            ui.Show(Section.Privacy);
            ui.Click("Send crash reports", AccessibilityRole.Switch);
            ui.Window.Close();
            ui.Platform.RunUntil(() => ui.View.IsClosed);
            Assert.False(Read(storage).CrashReports.Peek());

            // Opened again on what was saved.
            var reopened = new Preferences();
            storage.Load(reopened);
            using var again = new Harness(preferences: reopened, storage: storage);
            Assert.False(again.IsChecked("Automatic updates", AccessibilityRole.Switch));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private static Preferences Read(PreferencesStorage storage)
    {
        var p = new Preferences();
        storage.Load(p);
        return p;
    }

    [Fact]
    public void A_small_window_scrolls_each_page_and_still_holds_everything()
    {
        using var ui = new Harness();
        // As small as it goes.
        ui.View.Resize(new Size(100, 100));
        Assert.Equal(SettingsWindow.MinSize, ui.View.Metrics.Size);
        ui.Session.Settle();
        // Every frame's layout is audited: nothing runs past where it is put, on any page.
        foreach (var section in Enum.GetValues<Section>()) ui.Show(section);
        ui.Show(Section.Notifications);
        // Below the fold, the quiet hours are brought into view to be used.
        foreach (var (label, role) in new[] { ("Quiet hours", AccessibilityRole.Switch), ("Until", AccessibilityRole.PopUpButton) })
        {
            var node = ui.Driver.Find(label, role);
            Assert.True(node.Actions.HasFlag(AccessibilityActions.ScrollIntoView));
            node.Perform(AccessibilityActions.ScrollIntoView);
            ui.Session.Settle();
            ui.Click(label, role);
        }
        Assert.Equal("7 AM", ui.Focused);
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
    public void Its_icon_file_for_Windows_reads_as_Windows_reads_it() => AppIconFiles.CheckIco(Path.Combine(AppContext.BaseDirectory, "AppIcon.ico"));

    [Fact]
    public void The_walk_script_runs_through_the_automation_server()
    {
        using var ui = new Harness();
        var output = Directory.CreateTempSubdirectory("cis-settings-walk-").FullName;
        try
        {
            var replies = ui.Ui.RunScript(Path.Combine(AppContext.BaseDirectory, "walk.cis-automate"), new Dictionary<string, string> { ["OUT"] = output });
            Assert.Equal("close", replies[^1].Step.Words[0]);
            ui.Platform.RunUntil(() => ui.View.IsClosed);
            Assert.Equal(6, Directory.GetFiles(output, "*.png").Length);
        }
        finally
        {
            Directory.Delete(output, recursive: true);
        }
    }

    [Theory]
    [InlineData(ColorScheme.Light)]
    [InlineData(ColorScheme.Dark)]
    public void The_general_page_looks_right_in_light_and_dark(ColorScheme scheme)
    {
        using var ui = new Harness(scheme);
        ui.Preferences.DisplayName.Value = "Ada Lovelace";
        ui.Preferences.AutomaticUpdates.Value = false;
        ui.Session.Settle();
        Snapshot.Match(ui.View.Pixels, ui.View.PixelWidth, ui.View.PixelHeight, $"settings-general-{scheme.ToString().ToLowerInvariant()}");
    }

    [Theory]
    [InlineData(Appearance.Light)]
    [InlineData(Appearance.Dark)]
    public void The_appearance_page_looks_right_in_another_accent_and_size(Appearance appearance)
    {
        using var ui = new Harness();
        ui.Preferences.Appearance.Value = appearance;
        ui.Preferences.Accent.Value = AccentColor.Purple;
        ui.Preferences.TextSize.Value = 16;
        ui.Show(Section.Appearance);
        Snapshot.Match(ui.View.Pixels, ui.View.PixelWidth, ui.View.PixelHeight, $"settings-appearance-{appearance.ToString().ToLowerInvariant()}");
    }

    /// <summary>
    /// The appearance page in a high contrast theme of the system's (High Contrast Black), told light and purple at 16
    /// points: the system's colors, the notice saying so over the rows it disables, the text in the size chosen, and the
    /// sidebar's icons in the system's colors.
    /// </summary>
    [Fact]
    public void The_appearance_page_looks_right_in_a_high_contrast_theme()
    {
        using var ui = new Harness(contrast: ContrastPreference.HighContrast(ContrastThemes.Black));
        ui.Preferences.Appearance.Value = Appearance.Light;
        ui.Preferences.Accent.Value = AccentColor.Purple;
        ui.Preferences.TextSize.Value = 16;
        ui.Show(Section.Appearance);
        Snapshot.Match(ui.View.Pixels, ui.View.PixelWidth, ui.View.PixelHeight, "settings-appearance-high-contrast");
    }

    /// <summary>The appearance page with more contrast (macOS's Increase contrast), light and purple: the theme chosen, made stronger.</summary>
    [Fact]
    public void The_appearance_page_looks_right_with_increased_contrast()
    {
        using var ui = new Harness(contrast: ContrastPreference.Increased);
        ui.Preferences.Appearance.Value = Appearance.Light;
        ui.Preferences.Accent.Value = AccentColor.Purple;
        ui.Show(Section.Appearance);
        Snapshot.Match(ui.View.Pixels, ui.View.PixelWidth, ui.View.PixelHeight, "settings-appearance-increased-contrast");
    }

    [Fact]
    public void The_notifications_page_looks_right_with_them_off()
    {
        using var ui = new Harness();
        ui.Preferences.Notifications.Value = false;
        ui.Show(Section.Notifications);
        Snapshot.Match(ui.View.Pixels, ui.View.PixelWidth, ui.View.PixelHeight, "settings-notifications-off");
    }

    [Fact]
    public void The_privacy_page_looks_right_with_each_kind_of_permission()
    {
        using var ui = new Harness();
        var permissions = Assert.IsType<HeadlessPermissions>(ui.Platform.Permissions);
        permissions.SetStatus(PermissionKind.Camera, PermissionStatus.Granted);
        permissions.SetStatus(PermissionKind.Microphone, PermissionStatus.Denied);
        ui.Show(Section.Privacy);
        Snapshot.Match(ui.View.Pixels, ui.View.PixelWidth, ui.View.PixelHeight, "settings-privacy");
    }
}

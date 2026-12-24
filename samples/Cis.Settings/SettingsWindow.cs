using Cis.Graphics;
using Cis.Platform;
using Cis.Reactive;
using Cis.UI;
using static Cis.UI.Markup;

namespace Cis.Settings;

/// <summary>
/// The window: the sections in a sidebar and the chosen one beside it, its settings in groups of rows, each row saying
/// what it is on the left and holding its control on the right. The window's theme is worked out from the settings, so
/// choosing how the app looks changes it at once.
/// </summary>
public static class SettingsWindow
{
    public static readonly Size DefaultSize = new(780, 580);

    private static readonly int[] s_hours = [.. Enumerable.Range(0, 24)];

    /// <summary>The smallest the window goes: the sidebar beside a page that scrolls each way, the rows on it still usable.</summary>
    public static readonly Size MinSize = new(420, 360);

    /// <summary>
    /// Opens the window where it last was (<see cref="Preferences.Placement"/>), which it keeps up to date; the custom
    /// accent is picked in <paramref name="app"/>'s color panel, where the system has one.
    /// </summary>
    public static Window Create(Preferences preferences, Signal<Section> section, Application app, Action? onClosed = null) =>
        Window("Settings", theme: (scheme, contrast) => preferences.ThemeFor(scheme, contrast), size: DefaultSize, minSize: MinSize, placement: preferences.Placement.Peek(), onClosed: onClosed, content: () =>
            Grid(columns: [Auto, Fill()], content: () =>
            {
                var window = UseWindow();
                // Saved with the settings as the user moves the window, resizes it, takes it into full screen and out.
                _ = new Effect(() =>
                {
                    if (window.Placement is { } placement) preferences.Placement.Value = placement;
                });
                Sidebar(section);
                Box(column: 1, content: () => Switch(() => section.Value, shown =>
                {
                    switch (shown)
                    {
                        case Section.General:
                            General(preferences, app);
                            break;
                        case Section.Appearance:
                            Looks(preferences, app);
                            break;
                        case Section.Notifications:
                            Notifications(preferences);
                            break;
                        case Section.Privacy:
                            Privacy(preferences, app);
                            break;
                    }
                }));
            }));

    // ---- The sidebar ------------------------------------------------------------------------------------------------

    private static void Sidebar(Signal<Section> section) =>
        Box(width: 210, background: Themed(t => t.Muted), content: () =>
            ScrollView(content: () => NavigationList(margin: new Thickness(10, 14), accessibilityLabel: "Sections", content: () =>
            {
                foreach (var each in Enum.GetValues<Section>()) NavigationItem(section, each, Sections.TitleOf(each), content: () => Tile(each));
            })));

    /// <summary>
    /// The section's icon in white on its colored tile, 24 points across: the icon fills the middle two thirds. In a
    /// high contrast theme of the system's, whose colors are the only ones drawn, the icon alone in the row's text color
    /// (the selection's text color on the chosen row), as the system's own sidebars show theirs then.
    /// </summary>
    private static void Tile(Section section)
    {
        var theme = UseTheme();
        Switch(() => theme.Value.HighContrastColors is null, tiled =>
        {
            if (tiled) Icon(Sections.IconOf(section), padding: 4, cornerRadius: 6, background: Sections.TileOf(section), foreground: Colors.White);
            else Icon(Sections.IconOf(section), padding: 4);
        });
    }

    // ---- The parts of a page ----------------------------------------------------------------------------------------

    /// <summary>A section's page: its title and what it is for, then its groups, scrolling when the window is short.</summary>
    private static void Page(Section section, Content groups) =>
        ScrollView(horizontal: true, minContentWidth: 460, content: () =>
            StackPanel(maxWidth: 600, spacing: 22, padding: new Thickness(32, 26, 32, 32), content: () =>
            {
                PageHeader(Sections.TitleOf(section), subtitle: Sections.DescriptionOf(section));
                groups();
            }));

    /// <summary>A row whose control is a switch, named as the row is.</summary>
    private static void SwitchRow(string title, Prop<string>? description, Signal<bool> value, Prop<bool>? enabled = null) =>
        FormRow(title, description: description ?? "", enabled: enabled, content: () => CheckBox(value, style: CheckBoxStyle.Switch, accessibilityLabel: title));

    // ---- The pages --------------------------------------------------------------------------------------------------

    private static void General(Preferences p, Application app) =>
        Page(Section.General, () =>
        {
            Group(header: "Profile", content: () =>
            {
                FormRow("Name", description: "Shown to the people you share with.", content: () =>
                    TextBox(p.DisplayName, placeholder: "Your name", width: 220, selectAllOnFocus: true, accessibilityLabel: "Name"));
                FormRow("Language", description: "The language the app is shown in.", content: () =>
                    ComboBox(p.Language, Preferences.Languages, accessibilityLabel: "Language"));
            });
            Startup(app);
            Group(header: "Updates", content: () =>
            {
                SwitchRow("Automatic updates", "Download and install new versions as they come out.", p.AutomaticUpdates);
                FormRow("Update channel", description: "Beta versions come sooner, and may have problems.", enabled: p.AutomaticUpdates, content: () =>
                    Flex(spacing: 16, content: () =>
                    {
                        RadioButton(p.Channel, UpdateChannel.Stable, text: "Stable");
                        RadioButton(p.Channel, UpdateChannel.Beta, text: "Beta");
                    }));
            });
        });

    /// <summary>
    /// Whether the system opens the app at login: the system's own setting, which the switch shows and asks to change
    /// (it isn't kept with the app's settings, as the user can change it in the system's settings too). Where the user
    /// has to allow it there first, the row says so and a button takes them there.
    /// </summary>
    private static void Startup(Application app) =>
        Group(header: "Startup", content: () =>
        {
            var window = UseWindow();
            var names = app.Platform.SystemNames;
            FormRow("Open at login",
                description: Bind(() => app.LaunchAtLogin switch
                {
                    null => "Only the installed app can open at login.",
                    LaunchAtLoginStatus.NeedsApproval => $"Allow it in {names.Settings}.",
                    _ => $"Start the app when you log in to your {names.Device}.",
                }),
                enabled: Bind(() => app.LaunchAtLogin is not null),
                content: () => CheckBox(
                    new Binding<bool>(() => app.LaunchAtLogin is LaunchAtLoginStatus.On or LaunchAtLoginStatus.NeedsApproval, on => OpenAtLogin(app, window, on)),
                    style: CheckBoxStyle.Switch, accessibilityLabel: "Open at login"));
            FormRow("Login items", description: "Where the system keeps the apps that open at login.",
                visible: Bind(() => app.LaunchAtLogin == LaunchAtLoginStatus.NeedsApproval), content: () =>
                    Button($"Open {names.Settings}…", accessibilityLabel: $"Open {names.Settings} for login items", onClick: app.OpenLoginItemsSettings));
        });

    /// <summary>Asks the system to open the app at login or not; a refusal is said in the window.</summary>
    private static void OpenAtLogin(Application app, Window? window, bool on)
    {
        try
        {
            app.SetLaunchAtLogin(on);
        }
        catch (InvalidOperationException e)
        {
            window?.ShowToast(new Toast($"Couldn't change opening at login. {e.Message}") { Style = NoticeStyle.Error });
        }
    }

    /// <summary>
    /// How the app looks: light, dark or as the system, the accent, and the text size, over a preview. While a high
    /// contrast theme of the system's is on, its colors are the app's whatever is chosen here, so the page says so and
    /// the appearance and accent can't be changed until it is off (as the system's own settings have it); the text size
    /// still applies.
    /// </summary>
    private static void Looks(Preferences p, Application app) =>
        Page(Section.Appearance, () =>
        {
            var window = UseWindow();
            var ownColors = Bind(() => window.Contrast.Colors is null);
            InfoBar(title: "A contrast theme is on", message: "The app shows its colors: the appearance and accent chosen here apply once it is off.",
                visible: Bind(() => !ownColors.Value));
            Group(content: () =>
            {
                FormRow("Appearance", enabled: ownColors, content: () =>
                    Flex(spacing: 16, content: () =>
                    {
                        RadioButton(p.Appearance, Appearance.System, text: "Auto");
                        RadioButton(p.Appearance, Appearance.Light, text: "Light");
                        RadioButton(p.Appearance, Appearance.Dark, text: "Dark");
                    }));
                FormRow("Accent color", enabled: ownColors, content: () =>
                    SwatchPicker(p.Accent, Enum.GetValues<AccentColor>(), (accent, theme) => p.AccentColorOf(accent, theme.ColorScheme),
                        swatchSize: 26, spacing: 6, accessibilityLabel: "Accent color"));
                // The color panel, beside the window (the system's, or the one Cis draws): each color picked is the accent at once.
                FormRow("Custom color", description: "Any color, picked in the color panel.", visible: app.HasColorPanel, enabled: ownColors, content: () =>
                    Button("Pick…", accessibilityLabel: "Pick a Custom Accent Color", onClick: () =>
                    {
                        p.Accent.Value = AccentColor.Custom;
                        app.ShowColorPanel(p.CustomAccent);
                    }));
                FormRow("Text size", content: () =>
                    Flex(spacing: 10, alignItems: Alignment.Center, content: () =>
                    {
                        Label("A", fontSize: 11, accessibilityHidden: true);
                        Slider(p.TextSize, minimum: Preferences.MinTextSize, maximum: Preferences.MaxTextSize, step: 1, width: 150,
                            valueText: size => $"{size:0} points", accessibilityLabel: "Text size");
                        Label("A", fontSize: 18, accessibilityHidden: true);
                    }));
            });
            // What the choices look like, on controls of every kind.
            Group(header: "Preview", content: () =>
                Flex(wrap: true, spacing: 12, lineSpacing: 12, alignItems: Alignment.Center, padding: 16, content: () =>
                {
                    Button("Continue", style: ButtonStyle.Accent);
                    Button("Cancel");
                    CheckBox(true, text: "Remember me");
                    ProgressBar(value: 0.6, width: 120, accessibilityLabel: "Progress");
                    TextBox("", placeholder: "Type something", width: 150, accessibilityLabel: "Sample text");
                }));
        });

    private static void Notifications(Preferences p) =>
        Page(Section.Notifications, () =>
        {
            Group(content: () =>
                SwitchRow("Allow notifications", "Let the app tell you when something happens.", p.Notifications));
            Group(header: "Alerts", enabled: p.Notifications, content: () =>
            {
                FormRow("Show previews", description: "What a notification shows of what it is about.", content: () =>
                    ComboBox(p.Previews, Enum.GetValues<Previews>(), itemText: PreviewsText, accessibilityLabel: "Show previews"));
                SwitchRow("Play sounds", null, p.Sounds);
                SwitchRow("Badge app icon", "Show how many are waiting on the app's icon.", p.Badges);
            });
            Group(header: "Quiet hours", enabled: p.Notifications, content: () =>
            {
                SwitchRow("Quiet hours", "Hold notifications back every night.", p.QuietHours);
                FormRow("From", enabled: p.QuietHours, content: () =>
                    ComboBox(p.QuietFrom, s_hours, itemText: Preferences.HourText, accessibilityLabel: "From"));
                FormRow("Until", enabled: p.QuietHours, content: () =>
                    ComboBox(p.QuietTo, s_hours, itemText: Preferences.HourText, accessibilityLabel: "Until"));
            });
        });

    private static string PreviewsText(Previews previews) => previews switch
    {
        Previews.Always => "Always",
        Previews.WhenUnlocked => "When Unlocked",
        Previews.Never => "Never",
        _ => throw new ArgumentOutOfRangeException(nameof(previews), previews, null),
    };

    private static void Privacy(Preferences p, Application app)
    {
        // Asked to reset, it asks once more before doing it, in an alert: Cancel is the default, as resetting can't be undone.
        var confirming = new Signal<bool>(false);
        Page(Section.Privacy, () =>
        {
            var window = UseWindow();
            Group(header: "Sharing", content: () =>
            {
                SwitchRow("Share usage data", "Help make the app better by sending anonymous statistics about how it is used.", p.ShareUsage);
                SwitchRow("Send crash reports", "When the app crashes, send what it was doing so it can be fixed.", p.CrashReports);
            });
            Permissions(app, window);
            Screenshot(app, window);
            Group(header: "Start over", content: () =>
            {
                // Whether the user can be asked, and with what, can change as the app runs (set up in the system's settings).
                SwitchRow("Confirm it's you", Bind(() => ConfirmResetText(app)), p.ConfirmReset, enabled: Bind(() => app.CanAuthenticateUser));
                FormRow("Reset all settings", description: "Put every setting back as it was when the app was installed.", content: () =>
                    Button("Reset…", enabled: Bind(() => !p.IsDefault), onClick: () => confirming.Value = true));
            });
            Confirm(confirming, "Reset all settings?", message: "Every setting goes back as it was when the app was installed. This can't be undone.",
                confirm: "Reset", destructive: true, onConfirm: () => window.Dispatcher.Observe(ResetAsync(p, app, window)));
        });
    }

    private static string ConfirmResetText(Application app)
    {
        var names = app.Platform.SystemNames;
        if (!app.CanAuthenticateUser) return $"This {names.Device} has no {names.Password} to ask for.";
        var biometry = app.Biometry switch
        {
            Biometry.TouchId => "Touch ID",
            Biometry.FaceId => "Face ID",
            Biometry.OpticId => "Optic ID",
            Biometry.WindowsHelloFace => "your face",
            Biometry.WindowsHelloFingerprint or Biometry.Fingerprint => "your fingerprint",
            _ => null,
        };
        return biometry is null
            ? $"Ask for your {names.Password} before resetting."
            : $"Ask for {biometry} or your {names.Password} before resetting.";
    }

    /// <summary>
    /// Resets the settings, first asking the user to prove they own the computer where they chose so; anything but their
    /// say-so leaves the settings as they are, and a failure is said in the window.
    /// </summary>
    private static async Task ResetAsync(Preferences p, Application app, Window window)
    {
        if (p.ConfirmReset.Peek())
        {
            var result = await app.AuthenticateUserAsync("reset all settings");
            if (result != AuthenticationResult.Succeeded)
            {
                var message = result switch
                {
                    AuthenticationResult.Failed => "Couldn't confirm it's you, so nothing was reset.",
                    AuthenticationResult.Unavailable => "Couldn't ask you to confirm it's you, so nothing was reset. Turn off Confirm it's you to reset.",
                    _ => null, // Cancelled: the user called it off.
                };
                if (message is not null && window.IsOpen) window.ShowToast(new Toast(message) { Style = NoticeStyle.Error });
                return;
            }
        }
        p.Reset();
    }

    /// <summary>
    /// What the system lets the app use once the user allows it, each with whether they have: the camera, the
    /// microphone and the location are asked for in the system's prompt; screen recording and accessibility, and anything
    /// the user said no to, are allowed in the system's settings, which a button opens. The statuses are read again as the
    /// app comes back from there.
    /// </summary>
    private static void Permissions(Application app, Window window) =>
        Group(header: "Permissions", footer: $"The system keeps your answers in {app.Platform.SystemNames.Settings}.",
            visible: app.Permissions.AsksPermissions, content: () =>
            {
                PermissionRow(app, window, PermissionKind.Camera, "Camera");
                PermissionRow(app, window, PermissionKind.Microphone, "Microphone");
                PermissionRow(app, window, PermissionKind.ScreenRecording, "Screen recording");
                PermissionRow(app, window, PermissionKind.Accessibility, "Accessibility");
                // Where nothing tells the location there is nothing to allow.
                if (app.SupportsLocation) PermissionRow(app, window, PermissionKind.Location, "Location");
            });

    /// <summary>The largest a screenshot shows on the page, in points.</summary>
    private static readonly Size s_screenshotSize = new(320, 240);

    /// <summary>
    /// A screenshot of the main display, scaled down to the page and kept only while the page shows it, never saved:
    /// once the user allowed screen recording in the system's settings, as the app never asks for it itself. Until then the
    /// row says what it needs, and pressing the button says so too and leads there.
    /// </summary>
    private static void Screenshot(Application app, Window window)
    {
        var shot = new Signal<Bitmap?>(null);
        var settings = app.Platform.SystemNames.Settings;
        Group(header: "Screenshot", visible: app.ScreenCapture.IsAvailable, content: () =>
        {
            FormRow("Take a screenshot",
                description: Bind(() => app.ScreenCapture.IsAllowed
                    ? "Capture the main display and show it here, scaled down. It isn't saved."
                    : $"Needs screen recording: allow it in {settings} first."),
                content: () => Button("Take a Screenshot",
                    toolTip: Bind(() => app.ScreenCapture.IsAllowed ? "" : $"Needs screen recording, allowed in {settings}"),
                    onClick: () => window.Dispatcher.Observe(TakeScreenshotAsync(app, window, shot))));
            Show(() => shot.Value is not null, () =>
                Box(padding: 16, content: () =>
                    Image(source: shot, density: Bind(() => window.Scale), horizontalAlignment: Alignment.Center,
                        cornerRadius: 6, clipToBounds: true, borderWidth: 1, borderBrush: Themed(t => t.Border),
                        accessibilityLabel: "Screenshot of the main display")));
        });
    }

    /// <summary>
    /// Captures the main display, fitted within <see cref="s_screenshotSize"/> at the window's scale, into
    /// <paramref name="shot"/>; without screen recording allowed it says what is needed and offers the system's settings.
    /// </summary>
    private static async Task TakeScreenshotAsync(Application app, Window window, Signal<Bitmap?> shot)
    {
        if (!app.ScreenCapture.IsAllowed)
        {
            NeedsScreenRecording(app, window);
            return;
        }
        var scale = window.Scale;
        try
        {
            var image = await app.ScreenCapture.CaptureMainDisplayAsync(new CaptureOptions
            {
                MaxWidth = (int)MathF.Ceiling(s_screenshotSize.Width * scale),
                MaxHeight = (int)MathF.Ceiling(s_screenshotSize.Height * scale),
                ShowsCursor = false,
            });
            shot.Value = image.Bitmap;
        }
        catch (PermissionRequiredException)
        {
            // Taken away since the button was pressed.
            NeedsScreenRecording(app, window);
        }
        catch (InvalidOperationException e)
        {
            if (window.IsOpen) window.ShowToast(new Toast($"Couldn't take a screenshot. {e.Message}") { Style = NoticeStyle.Error });
        }
    }

    private static void NeedsScreenRecording(Application app, Window window)
    {
        if (!window.IsOpen) return;
        var settings = app.Platform.SystemNames.Settings;
        window.ShowToast(new Toast($"Taking a screenshot needs screen recording. Allow it in {settings}.")
        {
            Style = NoticeStyle.Warning,
            ActionText = $"Open {settings}",
            Action = () => app.Permissions.OpenSettings(PermissionKind.ScreenRecording),
        });
    }

    private static void PermissionRow(Application app, Window window, PermissionKind kind, string title)
    {
        // The system's prompt asks for these; for the others it only points to the system's settings.
        var asksInPrompt = kind is PermissionKind.Camera or PermissionKind.Microphone or PermissionKind.Location;
        var names = app.Platform.SystemNames;
        FormRow(title, description: Bind(() => app.Permissions.Status(kind) switch
        {
            PermissionStatus.Granted => "The app may use it.",
            PermissionStatus.Denied => $"Not allowed. Allow it in {names.Settings}.",
            PermissionStatus.Restricted => $"Not allowed on this {names.Device}: the person who manages it decides.",
            _ => asksInPrompt ? "Not asked yet." : $"Not allowed. Allow it in {names.Settings}.",
        }), content: () =>
            Flex(spacing: 8, alignItems: Alignment.Center, content: () =>
            {
                Badge("Allowed", style: BadgeStyle.Accent, visible: Bind(() => app.Permissions.Status(kind) == PermissionStatus.Granted));
                Button("Allow…", accessibilityLabel: $"Allow {title}",
                    visible: Bind(() => asksInPrompt && app.Permissions.Status(kind) == PermissionStatus.NotDetermined),
                    onClick: () => window.Dispatcher.Observe(RequestAsync(app, window, kind, title)));
                Button($"Open {names.Settings}…", accessibilityLabel: $"Open {names.Settings} for {title}",
                    visible: Bind(() => app.Permissions.Status(kind) is PermissionStatus.Denied
                        || (!asksInPrompt && app.Permissions.Status(kind) == PermissionStatus.NotDetermined)),
                    onClick: () => app.Permissions.OpenSettings(kind));
            }));
    }

    /// <summary>Asks for the permission; where the app can't (it isn't run as its bundle, which says why it asks), the window says so.</summary>
    private static async Task RequestAsync(Application app, Window window, PermissionKind kind, string title)
    {
        try
        {
            _ = await app.Permissions.RequestAsync(kind);
        }
        catch (InvalidOperationException e)
        {
            if (window.IsOpen) window.ShowToast(new Toast($"Couldn't ask for the {title.ToLowerInvariant()}. {e.Message}") { Style = NoticeStyle.Error });
        }
    }
}

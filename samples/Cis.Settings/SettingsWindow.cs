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

    public static Window Create(Preferences preferences, Signal<Section> section, Action? onClosed = null) =>
        Window("Settings", theme: preferences.ThemeFor, size: DefaultSize, onClosed: onClosed, content: () =>
            Grid(columns: [Auto, Fill()], content: () =>
            {
                Sidebar(section);
                Box(column: 1, content: () => Switch(() => section.Value, shown =>
                {
                    switch (shown)
                    {
                        case Section.General:
                            General(preferences);
                            break;
                        case Section.Appearance:
                            Looks(preferences);
                            break;
                        case Section.Notifications:
                            Notifications(preferences);
                            break;
                        case Section.Privacy:
                            Privacy(preferences);
                            break;
                    }
                }));
            }));

    // ---- The sidebar ------------------------------------------------------------------------------------------------

    private static void Sidebar(Signal<Section> section) =>
        Box(width: 210, background: Themed(t => t.Surface), content: () =>
            ScrollView(content: () => StackPanel(spacing: 2, margin: new Thickness(10, 14), content: () =>
            {
                foreach (var each in Enum.GetValues<Section>())
                {
                    var shown = Bind(() => section.Value == each);
                    Button(onClick: () => section.Value = each, style: Bind(() => shown.Value ? ButtonStyle.Accent : ButtonStyle.Borderless),
                        padding: new Thickness(8, 6), accessibilitySelected: shown, accessibilityLabel: Sections.TitleOf(each), content: () =>
                        Flex(spacing: 10, alignItems: Alignment.Center, content: () =>
                        {
                            Tile(each);
                            Label(Sections.TitleOf(each));
                        }));
                }
            })));

    /// <summary>The section's icon in white on its colored tile, 24 points across: the icon fills the middle two thirds.</summary>
    private static void Tile(Section section) =>
        Icon(Sections.IconOf(section), padding: 4, cornerRadius: 6, background: Sections.TileOf(section), foreground: Colors.White);

    // ---- The parts of a page ----------------------------------------------------------------------------------------

    /// <summary>A section's page: its title and what it is for, then its groups, scrolling when the window is short.</summary>
    private static void Page(Section section, Content groups) =>
        ScrollView(horizontal: true, minContentWidth: 460, content: () =>
            StackPanel(maxWidth: 600, spacing: 22, padding: new Thickness(32, 26, 32, 32), content: () =>
            {
                StackPanel(spacing: 4, content: () =>
                {
                    Label(Sections.TitleOf(section), fontSize: Themed(t => t.TitleFontSize + 2), fontWeight: 700);
                    Label(Sections.DescriptionOf(section), style: LabelStyle.Secondary, wrapping: TextWrapping.Wrap);
                });
                groups();
            }));

    /// <summary>A row whose control is a switch, named as the row is.</summary>
    private static void SwitchRow(string title, string? description, Signal<bool> value, Prop<bool>? enabled = null) =>
        FormRow(title, description: description ?? "", enabled: enabled, content: () => CheckBox(value, style: CheckBoxStyle.Switch, accessibilityLabel: title));

    // ---- The pages --------------------------------------------------------------------------------------------------

    private static void General(Preferences p) =>
        Page(Section.General, () =>
        {
            Group(header: "Profile", content: () =>
            {
                FormRow("Name", description: "Shown to the people you share with.", content: () =>
                    TextBox(p.DisplayName, placeholder: "Your name", width: 220, selectAllOnFocus: true, accessibilityLabel: "Name"));
                FormRow("Language", description: "The language the app is shown in.", content: () =>
                    ComboBox(p.Language, Preferences.Languages, accessibilityLabel: "Language"));
            });
            Group(header: "Startup", content: () =>
                SwitchRow("Open at login", "Start the app when you log in to your Mac.", p.OpenAtLogin));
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

    private static void Looks(Preferences p) =>
        Page(Section.Appearance, () =>
        {
            Group(content: () =>
            {
                FormRow("Appearance", content: () =>
                    Flex(spacing: 16, content: () =>
                    {
                        RadioButton(p.Appearance, Appearance.System, text: "Auto");
                        RadioButton(p.Appearance, Appearance.Light, text: "Light");
                        RadioButton(p.Appearance, Appearance.Dark, text: "Dark");
                    }));
                FormRow("Accent color", content: () =>
                    Flex(spacing: 6, content: () =>
                    {
                        foreach (var accent in Enum.GetValues<AccentColor>()) Swatch(p, accent);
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

    /// <summary>A disc of an accent color, ringed while chosen; choosing it makes it the accent.</summary>
    private static void Swatch(Preferences p, AccentColor accent)
    {
        var chosen = Bind(() => p.Accent.Value == accent);
        Button(onClick: () => p.Accent.Value = accent, style: ButtonStyle.Plain, cornerRadius: 13, accessibilitySelected: chosen,
            accessibilityLabel: accent.ToString(), content: () =>
            Box(width: 26, height: 26, cornerRadius: 13, padding: 3, borderWidth: 2,
                borderBrush: Themed(t => chosen.Value ? Preferences.ColorOf(accent, t.ColorScheme) : Colors.Transparent), content: () =>
                Box(cornerRadius: 8, background: Themed(t => Preferences.ColorOf(accent, t.ColorScheme)))));
    }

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

    private static void Privacy(Preferences p)
    {
        // Asked to reset, the group asks once more before doing it.
        var confirming = new Signal<bool>(false);
        Page(Section.Privacy, () =>
        {
            Group(header: "Sharing", content: () =>
            {
                SwitchRow("Share usage data", "Help make the app better by sending anonymous statistics about how it is used.", p.ShareUsage);
                SwitchRow("Send crash reports", "When the app crashes, send what it was doing so it can be fixed.", p.CrashReports);
            });
            Group(header: "Start over", content: () =>
            {
                FormRow("Reset all settings", description: "Put every setting back as it was when the app was installed.", content: () =>
                    Button("Reset…", enabled: Bind(() => !p.IsDefault && !confirming.Value), onClick: () => confirming.Value = true));
                // The question, a row of its own under the one that asked it.
                Show(() => confirming.Value, () =>
                    Flex(spacing: 10, alignItems: Alignment.Center, padding: new Thickness(16, 10), content: () =>
                    {
                        Label("Reset every setting? This can't be undone.", foreground: Themed(t => t.Error), wrapping: TextWrapping.Wrap,
                            grow: 1, shrink: 1, minWidth: 0);
                        Button("Cancel", autoFocus: true, onClick: () => confirming.Value = false);
                        // Destructive: in the error color rather than the accent.
                        Button("Reset", style: ButtonStyle.Accent, theme: Themed(t => t with { Accent = t.Error }), onClick: () =>
                        {
                            p.Reset();
                            confirming.Value = false;
                        });
                    }));
            });
        });
    }
}

using System.Numerics;
using Cis.Graphics;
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

    /// <summary>The section's glyph in white on its colored tile.</summary>
    private static void Tile(Section section)
    {
        const float Size = 24;
        Paint((context, _) =>
        {
            // The glyph fills the middle two thirds of the tile.
            const float Scale = Size * 2 / 3 / 16;
            using (context.PushTransform(Matrix3x2.CreateScale(Scale) * Matrix3x2.CreateTranslation(Size / 6, Size / 6)))
            {
                Sections.DrawGlyph(context, section, Brush.Solid(Colors.White));
            }
        }, width: Size, height: Size, cornerRadius: 6, background: Sections.TileOf(section), accessibilityHidden: true);
    }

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

    /// <summary>Rows that belong together, in a card with a line between each, under a heading if it has one.</summary>
    private static void Group(string? heading, Prop<bool>? enabled, params Content[] rows) =>
        StackPanel(spacing: 8, enabled: enabled, content: () =>
        {
            if (heading is not null)
                Label(heading, fontSize: Themed(t => t.FontSize - 1), fontWeight: 600, style: LabelStyle.Secondary, margin: new Thickness(4, 0));
            Box(background: Themed(t => t.Surface), borderBrush: Themed(t => t.Border), borderWidth: 1, cornerRadius: 10, content: () =>
                StackPanel(spacing: 0, content: () =>
                {
                    for (var i = 0; i < rows.Length; i++)
                    {
                        if (i > 0) Box(height: 1, background: Themed(t => t.Border), margin: new Thickness(16, 0, 0, 0));
                        rows[i]();
                    }
                }));
        });

    /// <summary>A setting: what it is (and what it does, smaller) on the left, its control on the right.</summary>
    private static void Row(string title, string? description, Content control, Prop<bool>? enabled = null) =>
        Flex(spacing: 16, alignItems: Alignment.Center, padding: new Thickness(16, 11), enabled: enabled, content: () =>
        {
            StackPanel(spacing: 2, grow: 1, shrink: 1, minWidth: 0, content: () =>
            {
                Label(title);
                if (description is not null)
                    Label(description, fontSize: Themed(t => t.FontSize - 2), style: LabelStyle.Secondary, wrapping: TextWrapping.Wrap);
            });
            control();
        });

    /// <summary>A row whose control is a switch, named as the row is.</summary>
    private static void SwitchRow(string title, string? description, Signal<bool> value, Prop<bool>? enabled = null) =>
        Row(title, description, () => CheckBox(value, style: CheckBoxStyle.Switch, accessibilityLabel: title), enabled);

    // ---- The pages --------------------------------------------------------------------------------------------------

    private static void General(Preferences p) =>
        Page(Section.General, () =>
        {
            Group("Profile", null,
                () => Row("Name", "Shown to the people you share with.", () =>
                    TextBox(p.DisplayName, placeholder: "Your name", width: 220, selectAllOnFocus: true, accessibilityLabel: "Name")),
                () => Row("Language", "The language the app is shown in.", () =>
                    ComboBox(p.Language, Preferences.Languages, accessibilityLabel: "Language")));
            Group("Startup", null,
                () => SwitchRow("Open at login", "Start the app when you log in to your Mac.", p.OpenAtLogin));
            Group("Updates", null,
                () => SwitchRow("Automatic updates", "Download and install new versions as they come out.", p.AutomaticUpdates),
                () => Row("Update channel", "Beta versions come sooner, and may have problems.", () =>
                    Flex(spacing: 16, content: () =>
                    {
                        RadioButton(p.Channel, UpdateChannel.Stable, text: "Stable");
                        RadioButton(p.Channel, UpdateChannel.Beta, text: "Beta");
                    }), enabled: p.AutomaticUpdates));
        });

    private static void Looks(Preferences p) =>
        Page(Section.Appearance, () =>
        {
            Group(null, null,
                () => Row("Appearance", null, () =>
                    Flex(spacing: 16, content: () =>
                    {
                        RadioButton(p.Appearance, Appearance.System, text: "Auto");
                        RadioButton(p.Appearance, Appearance.Light, text: "Light");
                        RadioButton(p.Appearance, Appearance.Dark, text: "Dark");
                    })),
                () => Row("Accent color", null, () =>
                    Flex(spacing: 6, content: () =>
                    {
                        foreach (var accent in Enum.GetValues<AccentColor>()) Swatch(p, accent);
                    })),
                () => Row("Text size", null, () =>
                    Flex(spacing: 10, alignItems: Alignment.Center, content: () =>
                    {
                        Label("A", fontSize: 11, accessibilityHidden: true);
                        Slider(p.TextSize, minimum: Preferences.MinTextSize, maximum: Preferences.MaxTextSize, step: 1, width: 150,
                            valueText: size => $"{size:0} points", accessibilityLabel: "Text size");
                        Label("A", fontSize: 18, accessibilityHidden: true);
                    })));
            // What the choices look like, on controls of every kind.
            Group("Preview", null, () =>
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
            Group(null, null,
                () => SwitchRow("Allow notifications", "Let the app tell you when something happens.", p.Notifications));
            Group("Alerts", p.Notifications,
                () => Row("Show previews", "What a notification shows of what it is about.", () =>
                    ComboBox(p.Previews, Enum.GetValues<Previews>(), itemText: PreviewsText, accessibilityLabel: "Show previews")),
                () => SwitchRow("Play sounds", null, p.Sounds),
                () => SwitchRow("Badge app icon", "Show how many are waiting on the app's icon.", p.Badges));
            Group("Quiet hours", p.Notifications,
                () => SwitchRow("Quiet hours", "Hold notifications back every night.", p.QuietHours),
                () => Row("From", null, () => ComboBox(p.QuietFrom, s_hours, itemText: Preferences.HourText, accessibilityLabel: "From"),
                    enabled: p.QuietHours),
                () => Row("Until", null, () => ComboBox(p.QuietTo, s_hours, itemText: Preferences.HourText, accessibilityLabel: "Until"),
                    enabled: p.QuietHours));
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
            Group("Sharing", null,
                () => SwitchRow("Share usage data", "Help make the app better by sending anonymous statistics about how it is used.", p.ShareUsage),
                () => SwitchRow("Send crash reports", "When the app crashes, send what it was doing so it can be fixed.", p.CrashReports));
            Group("Start over", null, () =>
            {
                Row("Reset all settings", "Put every setting back as it was when the app was installed.", () =>
                    Button("Reset…", enabled: Bind(() => !p.IsDefault && !confirming.Value), onClick: () => confirming.Value = true));
                Show(() => confirming.Value, () =>
                    Flex(spacing: 10, alignItems: Alignment.Center, padding: new Thickness(16, 0, 16, 12), content: () =>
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

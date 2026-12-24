using Cis.Platform;
using Cis.Reactive;
using Cis.UI;
using static Cis.UI.Markup;

namespace Cis.Gallery;

/// <summary>
/// What the gallery's pages are made of: a page with its header, examples on cards, how a control is used with the
/// keyboard and how assistive technology reads it.
/// </summary>
public static class Components
{
    /// <summary>The least width a page is laid out at: in a narrower window, it scrolls across.</summary>
    public const float PageMinWidth = 380;

    /// <summary>The widest a page's column gets: in a wider window it keeps to this, in the middle.</summary>
    public const float PageMaxWidth = 860;

    /// <summary>
    /// A page: its header (the title and what it shows, from <see cref="Catalog"/>) over the sections
    /// <paramref name="content"/> builds, scrolling when they are taller than the window, and across when the window is
    /// too narrow for them (<see cref="PageMinWidth"/>).
    /// </summary>
    public static void Page(GalleryPage page, Content content) =>
        ScrollView(horizontal: true, minContentWidth: PageMinWidth, content: () =>
        {
            StackPanel(spacing: 28, padding: new Thickness(32, 12, 32, 40), maxWidth: PageMaxWidth, content: () =>
            {
                var info = Catalog.Of(page);
                PageHeader(info.Title, info.Summary);
                content();
            });
        });

    /// <summary>
    /// An example: its title over a stage in the muted tone holding what <paramref name="content"/> builds. What runs
    /// past the stage's edge (text that doesn't wrap, a row of buttons in a narrow window) is cut there.
    /// </summary>
    public static void Example(string title, Content content) =>
        StackPanel(spacing: 10, content: () =>
        {
            SectionTitle(title);
            StackPanel(spacing: 14, padding: 20, cornerRadius: 12, background: Themed(t => t.Muted), clipToBounds: true, content: content);
        });

    /// <summary>A section's title on a page: an example's, or the keyboard's and screen readers' notes.</summary>
    private static void SectionTitle(string title) => Label(title, fontSize: 14, fontWeight: 600);

    /// <summary>
    /// A row of an example's variants (styles, states, sizes), each built by <see cref="Variant"/>: on as many lines
    /// as the width needs, their captions lined up along the bottom.
    /// </summary>
    public static void Variants(Content content) =>
        Flex(wrap: true, spacing: 24, lineSpacing: 16, alignItems: Alignment.End, content: content);

    /// <summary>One variant of a control: what <paramref name="content"/> builds, over a caption naming it.</summary>
    public static void Variant(string caption, Content content) =>
        StackPanel(spacing: 8, content: () =>
        {
            content();
            Label(caption, fontSize: 12, style: LabelStyle.Secondary);
        });

    /// <summary>Words under an example's controls: what using them did, or what to try.</summary>
    public static void Note(Prop<string> text) => Label(text, style: LabelStyle.Secondary, wrapping: TextWrapping.Wrap);

    /// <summary>Words under an example's controls that follow what using them did.</summary>
    public static void Note(Func<string> text) => Label(text, style: LabelStyle.Secondary, wrapping: TextWrapping.Wrap);

    /// <summary>
    /// Asks for <paramref name="kind"/> and goes on (<paramref name="allowed"/>) once allowed; refused before, opens
    /// the system's settings. macOS asks only for an app run as its bundle, which says why it uses the camera, the
    /// microphone and the location: run otherwise, the page says so (<paramref name="problem"/>).
    /// </summary>
    public static async Task AllowAsync(PermissionCenter permissions, PermissionKind kind, string what, Action allowed, Signal<string?> problem)
    {
        if (permissions.Status(kind) == PermissionStatus.Denied)
        {
            permissions.OpenSettings(kind);
            return;
        }
        try
        {
            if (await permissions.RequestAsync(kind) == PermissionStatus.Granted) allowed();
        }
        catch (InvalidOperationException e)
        {
            problem.Value = $"Couldn't ask for {what}. {e.Message}";
        }
    }

    /// <summary>How the page's controls are used with the keyboard: each key or keys, and what it does.</summary>
    public static void Keyboard(params (string Keys, string Does)[] keys) =>
        StackPanel(spacing: 10, content: () =>
        {
            SectionTitle("Keyboard");
            KeyValueList(content: () =>
            {
                foreach (var (what, does) in keys) KeyValue(what, does);
            });
        });

    /// <summary>
    /// How assistive technology reads the page's controls, and what it can do with them: VoiceOver on a Mac, Narrator as
    /// <paramref name="windows"/> says and Orca as <paramref name="linux"/> says where they differ (control types and
    /// commands have other names there).
    /// </summary>
    public static void ScreenReader(string text, string? windows = null, string? linux = null)
    {
        var said = Described() switch
        {
            DescribedSystem.Windows when windows is not null => windows,
            DescribedSystem.Linux when linux is not null => linux,
            _ => text,
        };
        StackPanel(spacing: 10, content: () =>
        {
            SectionTitle("Screen readers");
            Label(said, wrapping: TextWrapping.Wrap);
        });
    }

    /// <summary>
    /// The system the page describes: the one the gallery runs on; a Mac where it isn't known yet (built before the
    /// window opens, outside an app).
    /// </summary>
    public static DescribedSystem Described() => UseWindow().Application?.Platform?.SystemNames switch
    {
        null => DescribedSystem.Mac,
        { System: "Linux" } => DescribedSystem.Linux,
        var names when names == SystemNames.Windows => DescribedSystem.Windows,
        _ => DescribedSystem.Mac,
    };

    /// <summary>Whether shortcuts take Ctrl where the gallery runs (a PC's key bindings), else ⌘.</summary>
    public static bool UsesCtrl() => UseWindow().Application?.Platform?.KeyBindings == KeyBindingStyle.Pc;

    /// <summary>
    /// A tile tinted with a color, edged in a stronger tint of it, its text in the theme's: what the layout page arranges.
    /// The tint is mixed into the theme's surface rather than laid over it, so a tile drawn over another hides it.
    /// </summary>
    public static void Swatch(
        string text,
        Color color,
        int? row = null,
        int? column = null,
        int? columnSpan = null,
        Alignment? horizontalAlignment = null,
        Alignment? verticalAlignment = null,
        float? grow = null) =>
        Box(background: Themed(t => Color.Lerp(t.Surface, color, 0.16f)), borderBrush: Themed(t => Color.Lerp(t.Surface, color, 0.5f)),
            borderWidth: 1, cornerRadius: 6, padding: new Thickness(12, 8), row: row, column: column, columnSpan: columnSpan,
            horizontalAlignment: horizontalAlignment, verticalAlignment: verticalAlignment, grow: grow, content: () =>
            {
                Label(text, horizontalAlignment: Alignment.Center, verticalAlignment: Alignment.Center);
            });
}

/// <summary>The system a page's notes describe (<see cref="Components.Described"/>).</summary>
public enum DescribedSystem
{
    Mac,
    Windows,
    Linux,
}

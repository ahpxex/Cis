namespace Cis.Platform;

/// <summary>How an alert looks (<see cref="AlertOptions.Style"/>): the icon and urgency the system gives it.</summary>
public enum AlertStyle : byte
{
    /// <summary>Something to know or decide, no harm either way.</summary>
    Informational,

    /// <summary>A choice with a cost: the system shows a caution sign (on macOS, a badge over the app's icon).</summary>
    Warning,

    /// <summary>Something that can't be undone or lose the user's work.</summary>
    Critical,
}

/// <summary>A button of an alert (<see cref="AlertOptions.Buttons"/>).</summary>
/// <param name="Text">What the button says: a verb for what it does ("Delete", "Save"), not "Yes".</param>
public sealed record AlertButton(string Text)
{
    /// <summary>Whether Escape presses it (and Command-Period on macOS): the button that leaves things as they are.</summary>
    public bool IsCancel { get; init; }

    /// <summary>Whether it destroys something: the system marks it (red on macOS) and never makes it the default.</summary>
    public bool IsDestructive { get; init; }
}

/// <summary>What the system's message box asks (<see cref="IPlatformView.ShowAlertAsync"/>, <see cref="IPlatform.ShowAlertAsync"/>).</summary>
public sealed record AlertOptions
{
    /// <summary>The question or the news, in a few words: "Delete “Groceries”?".</summary>
    public required string Title { get; init; }

    /// <summary>More about it, below the title: what will happen, what can't be undone.</summary>
    public string? Message { get; init; }

    /// <summary>
    /// The buttons, the default first (Return presses it unless it is destructive), the rest in the order the system
    /// lays them out after it (on macOS, right to left, or top to bottom when they don't fit). One "OK" unless set.
    /// </summary>
    public IReadOnlyList<AlertButton> Buttons { get; init; } = [new AlertButton("OK")];

    /// <summary>How it looks: the icon and urgency.</summary>
    public AlertStyle Style { get; init; }

    /// <summary>
    /// The text of a check box under the message ("Don't ask again"), whose state comes back with the answer
    /// (<see cref="AlertResult.Suppressed"/>); none unless set. Remembering it is the app's.
    /// </summary>
    public string? SuppressionText { get; init; }

    /// <summary>Throws unless the options are an alert the contract allows.</summary>
    /// <exception cref="ArgumentException">No title, no button, an empty button, or more than one cancel button.</exception>
    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(Title)) throw new ArgumentException("An alert says something: give it a title.");
        if (Buttons.Count == 0) throw new ArgumentException("An alert has a button to answer it with.");
        var cancels = 0;
        foreach (var button in Buttons)
        {
            if (string.IsNullOrWhiteSpace(button.Text)) throw new ArgumentException("An alert's button says what it does.");
            if (button.IsCancel) cancels++;
        }
        if (cancels > 1) throw new ArgumentException("An alert has one button that cancels.");
    }
}

/// <summary>How the user answered an alert.</summary>
/// <param name="Button">
/// The index in <see cref="AlertOptions.Buttons"/> of the button pressed, or -1 when nothing was: the view closed with the
/// alert up.
/// </param>
/// <param name="Suppressed">Whether the suppression check box (<see cref="AlertOptions.SuppressionText"/>) was checked.</param>
public readonly record struct AlertResult(int Button, bool Suppressed);

/// <summary>What the window telling of the app says (<see cref="IPlatform.AboutPanel"/>), beside its icon.</summary>
public sealed record AboutInfo
{
    /// <summary>The app's name; empty for the one the system knows it by (<see cref="IPlatform.Identity"/>).</summary>
    public string Name { get; init; } = "";

    /// <summary>Its version, as the user would quote it ("1.2"); empty for the one the system knows, if it knows one.</summary>
    public string Version { get; init; } = "";

    /// <summary>What the app is, who made it, whose work is in it: a few lines; empty for none.</summary>
    public string Credits { get; init; } = "";

    /// <summary>The copyright line ("© 2026 Example"); empty for none (on macOS, the bundle's <c>NSHumanReadableCopyright</c>).</summary>
    public string Copyright { get; init; } = "";

    /// <summary>The app's page, shown as a link of <see cref="WebsiteText"/>; null for none.</summary>
    /// <exception cref="ArgumentException">The URL is relative.</exception>
    public Uri? Website
    {
        get;
        init
        {
            if (value is { IsAbsoluteUri: false }) throw new ArgumentException($"'{value}' is not an absolute URL.", nameof(value));
            field = value;
        }
    }

    /// <summary>The words of the link to <see cref="Website"/>: its address without what goes without saying ("example.com/app"); empty without one.</summary>
    public string WebsiteText => Website is not { } url ? ""
        : url.Host.Length > 0 ? (url.Host + url.PathAndQuery).TrimEnd('/')
        : url.OriginalString;
}

/// <summary>
/// The system's window telling of the app (<see cref="IPlatform.AboutPanel"/>), which its own About command opens too.
/// Called on the UI thread.
/// </summary>
public interface IAboutPanel
{
    /// <summary>What it says, from the next time it opens.</summary>
    AboutInfo Info { get; set; }

    /// <summary>Opens it, or brings it forward.</summary>
    void Show();
}

/// <summary>
/// The system's color panel (<see cref="IPlatform.ColorPanel"/>): one for the app, a window of its own beside the app's,
/// which tells each color the user picks while it is open, as they drag through them. Called on the UI thread.
/// </summary>
public interface IColorPanel
{
    /// <summary>Whether the panel is open.</summary>
    bool IsOpen { get; }

    /// <summary>
    /// Opens the panel on <paramref name="color"/> (or, open already, turns it to that color and to this caller):
    /// <paramref name="changed"/> hears each color the user picks after, in sRGB, until the panel closes or is shown
    /// for another; <paramref name="closed"/> once it closes, by the user or <see cref="Close"/>, or is shown for another.
    /// </summary>
    /// <param name="showsAlpha">Whether the user may pick a color's opacity; colors without it come opaque.</param>
    void Show(Color color, bool showsAlpha, Action<Color> changed, Action? closed = null);

    /// <summary>Closes the panel, if open.</summary>
    void Close();
}

/// <summary>A font as the user picks it in the font panel: what <c>Cis.Text</c>'s font library matches.</summary>
/// <param name="Family">The family's name, as the system lists it ("Helvetica Neue").</param>
/// <param name="Weight">The weight, from 100 (thin) to 900 (black), 400 regular, 700 bold, as CSS has it.</param>
/// <param name="Italic">Whether it slants: italic or oblique.</param>
/// <param name="Size">The size in points.</param>
public readonly record struct FontChoice(string Family, int Weight, bool Italic, float Size);

/// <summary>
/// The system's font panel (<see cref="IPlatform.FontPanel"/>): one for the app, a window of its own, which tells each
/// font the user picks while it is open. The family comes as the system names it; matching it to a typeface is the
/// app's, through <c>Cis.Text</c>. Called on the UI thread.
/// </summary>
public interface IFontPanel
{
    /// <summary>Whether the panel is open.</summary>
    bool IsOpen { get; }

    /// <summary>
    /// Opens the panel on <paramref name="font"/> (or, open already, turns it to that font and to this caller):
    /// <paramref name="changed"/> hears each font the user picks after, the whole of it, until the panel closes or is
    /// shown for another; <paramref name="closed"/> once it closes or is shown for another.
    /// </summary>
    void Show(FontChoice font, Action<FontChoice> changed, Action? closed = null);

    /// <summary>Closes the panel, if open.</summary>
    void Close();
}

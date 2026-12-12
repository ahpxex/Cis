using Cis.Platform;

namespace Cis.UI;

/// <summary>
/// A key and the modifiers held with it, as a menu shows the keys that do what an item does: ⌘N on Apple platforms,
/// Ctrl+N elsewhere, for <c>KeyGesture.Shortcut(Key.N)</c>.
/// </summary>
/// <param name="Key">The key pressed, by what it means in the active layout.</param>
/// <param name="Modifiers">The modifiers held with it, besides the platform's shortcut modifier if it takes one.</param>
/// <param name="WithShortcutModifier">
/// Whether the platform's shortcut modifier is held too: Command on Apple platforms, Control elsewhere
/// (<see cref="KeyBindingStyleExtensions.ShortcutModifier"/>).
/// </param>
public readonly record struct KeyGesture(Key Key, KeyModifiers Modifiers = KeyModifiers.None, bool WithShortcutModifier = false)
{
    /// <summary>
    /// <paramref name="key"/> with the platform's shortcut modifier and <paramref name="others"/>: an app shortcut, as
    /// <see cref="KeyEventArgs.IsShortcut"/> tells one.
    /// </summary>
    public static KeyGesture Shortcut(Key key, KeyModifiers others = KeyModifiers.None) => new(key, others, true);

    /// <summary>The modifiers held, on a platform following <paramref name="style"/>.</summary>
    public KeyModifiers ModifiersFor(KeyBindingStyle style) => Modifiers | (WithShortcutModifier ? style.ShortcutModifier() : KeyModifiers.None);

    /// <summary>Whether <paramref name="e"/> is this gesture going down, with no other modifiers.</summary>
    public bool Matches(KeyEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        return e.Kind == KeyEventKind.Down && e.Key == Key && e.Modifiers == ModifiersFor(e.KeyBindings);
    }

    /// <summary>
    /// The gesture as the platform writes it: the modifier symbols then the key on Apple platforms (⌃⌥⇧⌘N), the
    /// modifiers' names joined to the key's by plus signs elsewhere (Ctrl+Alt+Shift+N).
    /// </summary>
    public string Describe(KeyBindingStyle style)
    {
        var modifiers = ModifiersFor(style);
        if (style == KeyBindingStyle.Apple)
        {
            var symbols = string.Concat(
                (modifiers & KeyModifiers.Control) != 0 ? "⌃" : "",
                (modifiers & KeyModifiers.Alt) != 0 ? "⌥" : "",
                (modifiers & KeyModifiers.Shift) != 0 ? "⇧" : "",
                (modifiers & KeyModifiers.Meta) != 0 ? "⌘" : "");
            return symbols + AppleName(Key);
        }
        var names = string.Concat(
            (modifiers & KeyModifiers.Control) != 0 ? "Ctrl+" : "",
            (modifiers & KeyModifiers.Alt) != 0 ? "Alt+" : "",
            (modifiers & KeyModifiers.Shift) != 0 ? "Shift+" : "",
            (modifiers & KeyModifiers.Meta) != 0 ? "Win+" : "");
        return names + PcName(Key);
    }

    /// <summary>How Apple's menus write a key: its symbol where it has one.</summary>
    private static string AppleName(Key key) => key switch
    {
        Key.Enter or Key.NumpadEnter => "↩",
        Key.Tab => "⇥",
        Key.Space => "Space",
        Key.Backspace => "⌫",
        Key.Delete => "⌦",
        Key.Escape => "⎋",
        Key.ArrowLeft => "←",
        Key.ArrowRight => "→",
        Key.ArrowUp => "↑",
        Key.ArrowDown => "↓",
        Key.Home => "↖",
        Key.End => "↘",
        Key.PageUp => "⇞",
        Key.PageDown => "⇟",
        _ => CommonName(key),
    };

    /// <summary>How Windows and Linux menus write a key: its name.</summary>
    private static string PcName(Key key) => key switch
    {
        Key.Enter or Key.NumpadEnter => "Enter",
        Key.Escape => "Esc",
        Key.Delete => "Del",
        Key.Insert => "Ins",
        Key.ArrowLeft => "Left",
        Key.ArrowRight => "Right",
        Key.ArrowUp => "Up",
        Key.ArrowDown => "Down",
        Key.PageUp => "PgUp",
        Key.PageDown => "PgDn",
        _ => CommonName(key),
    };

    /// <summary>The name both write alike: the letter, the digit, the punctuation the key types (on a US layout), or the key's own name.</summary>
    private static string CommonName(Key key) => key switch
    {
        >= Key.A and <= Key.Z => ((char)('A' + (key - Key.A))).ToString(),
        >= Key.Digit0 and <= Key.Digit9 => ((char)('0' + (key - Key.Digit0))).ToString(),
        >= Key.Numpad0 and <= Key.Numpad9 => ((char)('0' + (key - Key.Numpad0))).ToString(),
        Key.Minus or Key.NumpadSubtract => "-",
        Key.Equal or Key.NumpadEqual => "=",
        Key.NumpadAdd => "+",
        Key.NumpadMultiply => "*",
        Key.NumpadDivide => "/",
        Key.NumpadDecimal => ".",
        Key.BracketLeft => "[",
        Key.BracketRight => "]",
        Key.Backslash => "\\",
        Key.Semicolon => ";",
        Key.Quote => "'",
        Key.Backquote => "`",
        Key.Comma or Key.NumpadComma => ",",
        Key.Period => ".",
        Key.Slash => "/",
        _ => key.ToString(),
    };
}

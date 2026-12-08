using Cis.Reactive;
using Cis.Text;

namespace Cis.UI;

/// <summary>
/// Fluent setters for text boxes (see <see cref="Modifiers"/>), kept apart from the label's of the same names, which
/// overload resolution tells apart by their constraints.
/// </summary>
/// <example>
/// <code>
/// var name = new Signal&lt;string&gt;("");
/// new TextBox().Text(name).Placeholder("Your name").OnSubmitted(() => Save(name.Value))
/// </code>
/// </example>
public static class TextBoxModifiers
{
    public static T Text<T>(this T box, string text) where T : TextBox
    {
        box.Text = text;
        return box;
    }

    /// <summary>Sets the text from <paramref name="text"/> whenever the values it reads change (one way: edits don't flow back).</summary>
    public static T Text<T>(this T box, Func<string> text) where T : TextBox
    {
        box.Bind(text, value => box.Text = value);
        return box;
    }

    /// <summary>
    /// Binds the text to <paramref name="text"/> both ways: the box shows the signal's value, and every edit sets it.
    /// The signal setting back what the box reported changes nothing, so the caret and the undo history stay.
    /// </summary>
    public static T Text<T>(this T box, Signal<string> text) where T : TextBox
    {
        ArgumentNullException.ThrowIfNull(text);
        box.Bind(() => text.Value, value => box.Text = value);
        box.TextChanged += value => text.Value = value;
        return box;
    }

    public static T Placeholder<T>(this T box, string placeholder) where T : TextBox
    {
        box.Placeholder = placeholder;
        return box;
    }

    public static T Font<T>(this T box, FontDescription? font) where T : TextBox
    {
        box.Font = font;
        return box;
    }

    public static T FontSize<T>(this T box, float size) where T : TextBox
    {
        box.FontSize = size;
        return box;
    }

    public static T Multiline<T>(this T box, bool multiline = true) where T : TextBox
    {
        box.IsMultiline = multiline;
        return box;
    }

    public static T Password<T>(this T box, bool password = true) where T : TextBox
    {
        box.IsPassword = password;
        return box;
    }

    public static T ReadOnly<T>(this T box, bool readOnly = true) where T : TextBox
    {
        box.IsReadOnly = readOnly;
        return box;
    }

    public static T ReadOnly<T>(this T box, Func<bool> readOnly) where T : TextBox
    {
        box.Bind(readOnly, value => box.IsReadOnly = value);
        return box;
    }

    public static T OnTextChanged<T>(this T box, Action<string> changed) where T : TextBox
    {
        box.TextChanged += changed;
        return box;
    }

    public static T OnSubmitted<T>(this T box, Action submitted) where T : TextBox
    {
        box.Submitted += submitted;
        return box;
    }
}

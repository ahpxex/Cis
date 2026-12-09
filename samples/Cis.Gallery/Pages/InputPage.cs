using Cis.Reactive;
using static Cis.Gallery.Components;
using static Cis.UI.Markup;

namespace Cis.Gallery;

/// <summary>Text boxes: one line bound to state, a password, several lines, and read-only text.</summary>
public static class InputPage
{
    /// <param name="name">The name typed in the first box, which the greeting under it follows.</param>
    public static void Build(Signal<string> name) =>
        Page("Text input", "Boxes the user types in, with input methods, selection, the clipboard and undo.", () =>
        {
            Section("One line", () =>
                StackPanel(spacing: 10, content: () =>
                {
                    TextBox(name, placeholder: "Your name");
                    Label(() => name.Value.Length == 0 ? "Type a name; input methods (pinyin, kana) compose in place." : $"Hello, {name.Value}!");
                    TextBox("", password: true, placeholder: "Password");
                }));
            Section("Several lines", () =>
                TextBox("Several lines of text wrap at the box's width, and Enter starts a new line.", multiline: true, placeholder: "Notes"));
            Section("Read only", () =>
                TextBox("Read-only text can be selected and copied, but not changed.", readOnly: true, accessibilityLabel: "Read-only example"));
        });
}

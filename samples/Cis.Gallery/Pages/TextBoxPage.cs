using Cis.Reactive;
using Cis.UI;
using static Cis.Gallery.Components;
using static Cis.UI.Markup;

namespace Cis.Gallery;

/// <summary>Text boxes: one line bound to state, a password, several lines, read-only and invalid text, and the plain style.</summary>
public static class TextBoxPage
{
    /// <summary>The name of the box the name is typed in, which the scripted runs find it by.</summary>
    public const string NameBox = "Your name";

    /// <param name="name">The name typed in the first box, which the greeting under it follows.</param>
    public static void Build(Signal<string> name) =>
        Page(GalleryPage.TextBox, () =>
        {
            Example("One line", () =>
                StackPanel(spacing: 10, content: () =>
                {
                    TextBox(name, placeholder: NameBox, accessibilityLabel: NameBox);
                    Label(() => name.Value.Length == 0 ? "Type a name; input methods (pinyin, kana) compose in place." : $"Hello, {name.Value}!");
                    TextBox("", password: true, placeholder: "Password");
                }));
            Example("Several lines", () =>
                TextBox("Several lines of text wrap at the box's width, and Enter starts a new line.", multiline: true, placeholder: "Notes"));
            Example("Emoji", Emoji);
            Example("States", () =>
            {
                var email = new Signal<string>("ada@");
                StackPanel(spacing: 10, content: () =>
                {
                    TextBox("Read-only text can be selected and copied, but not changed.", readOnly: true, accessibilityLabel: "Read-only example");
                    // Marked while what is typed isn't an address, as a form marks a field it can't send.
                    TextBox(email, placeholder: "Email", invalid: Bind(() => !IsAddress(email.Value)), accessibilityLabel: "Email");
                    Note(() => IsAddress(email.Value) ? "That looks like an address." : "Not an address yet: the box is marked in the error color.");
                    TextBox("Disabled", enabled: false, accessibilityLabel: "Disabled example");
                    TextBox("", placeholder: "The plain style: no border, for a box inside something drawn already", style: TextBoxStyle.Plain,
                        accessibilityLabel: "Plain example");
                });
            });
            Keyboard(
                (UsesCtrl() ? "Arrow keys, alone or with Ctrl" : "Arrow keys, alone or with Option", "Move by character, or by word."),
                ("Shift with a move", "Selects as it goes."),
                (UsesCtrl() ? "Ctrl with A, C, X, V, Z" : "⌘ with A, C, X, V, Z", "Select all, copy, cut, paste, undo (with Shift, redo)."),
                ("Enter", "Starts a new line in a box of several lines."),
                ("Double, triple click", "Select a word, or a paragraph."));
            ScreenReader("A one-line box reads as a text field of its name, a box of several lines as a text area; VoiceOver " +
                "reads and moves through the text, and its selection. A password box reads its length, not its text.",
                windows: "A one-line box reads as an edit field of its name, a box of several lines as a document " +
                    "to edit; Narrator reads and moves through the text, and its selection. A password box never " +
                    "gives its text away.",
                linux: "A one-line box reads as a text entry of its name, a box of several lines as multi-line text; Orca " +
                    "reads and moves through the text, and its selection. A password box reads as password text and never " +
                    "gives its text away.");
        });

    /// <summary>
    /// A button that opens the system's panel of emoji for the box beside it, which keeps the keyboard as it is pressed;
    /// where an app can't open one, how the user does.
    /// </summary>
    private static void Emoji()
    {
        var window = UseWindow();
        var focus = new Signal<string>("");
        StackPanel(spacing: 10, content: () =>
        {
            Grid(columns: [Fill(), Auto], columnSpacing: 8, content: () =>
            {
                TextBox("Well done ", placeholder: "A message", focused: focus.Is("message"), accessibilityLabel: "Message");
                Button("Emoji…", column: 1, focusOnPress: false, visible: Bind(() => window.HasEmojiPanel), onClick: () =>
                {
                    focus.Value = "message";
                    // Once the box has focus, which it gets after this.
                    window.Dispatcher.Post(() => window.ShowEmojiPanel());
                });
            });
            Note(() => window.HasEmojiPanel
                ? "The system's panel types what is picked where the caret is."
                : "The system's panel of emoji is the input method's here, opened with its own key: an app can't open it.");
        });
    }

    private static bool IsAddress(string text) => text.IndexOf('@') is > 0 and var at && at < text.Length - 1 && text.IndexOf('.', at) > at + 1;
}

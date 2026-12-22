using Cis.Reactive;
using Cis.UI;
using static Cis.Gallery.Components;
using static Cis.UI.Markup;

namespace Cis.Gallery;

/// <summary>Dialogs: asking for a name over the dimmed window, and confirming something that destroys work.</summary>
public static class DialogPage
{
    /// <summary>The rename dialog's title, which the walk and the tests find it by.</summary>
    public const string RenameTitle = "Rename the document";

    /// <summary>The confirmation's title, which the walk and the tests find it by.</summary>
    public const string DeleteTitle = "Delete “Old drafts”?";

    public static void Build() =>
        Page(GalleryPage.Dialog, () =>
        {
            var name = new Signal<string>("Budget");
            Example("Asking for something", () =>
            {
                var open = new Signal<bool>(false);
                var typed = new Signal<string>("");
                StackPanel(spacing: 10, content: () =>
                {
                    Button("Rename…", horizontalAlignment: Alignment.Start, onClick: () =>
                    {
                        typed.Value = name.Peek();
                        open.Value = true;
                    });
                    // Built each time it opens: the box takes the keyboard first, with what it holds chosen.
                    Dialog(open, RenameTitle, message: "The name shows in the window's title and in the list of documents.",
                        confirm: "Rename", confirmEnabled: Bind(() => typed.Value.Trim().Length > 0), onConfirm: () => name.Value = typed.Peek().Trim(),
                        content: () => TextBox(typed, selectAllOnFocus: true, accessibilityLabel: "Name"));
                    Note(() => $"The document is called “{name.Value}”.");
                });
            });
            Example("Confirming what can't be undone", () =>
            {
                var open = new Signal<bool>(false);
                var deleted = new Signal<bool>(false);
                StackPanel(spacing: 10, content: () =>
                {
                    Flex(wrap: true, spacing: 8, lineSpacing: 8, content: () =>
                    {
                        Button("Delete…", style: ButtonStyle.Destructive, enabled: Bind(() => !deleted.Value), onClick: () => open.Value = true);
                        Button("Restore", enabled: deleted, onClick: () => deleted.Value = false);
                    });
                    // Destructive: Enter takes the default button, which is Cancel here, so Enter never destroys anything.
                    Confirm(open, DeleteTitle, message: "It goes from every device, and its history with it. This can't be undone.",
                        confirm: "Delete", destructive: true, onConfirm: () => deleted.Value = true);
                    Note(() => deleted.Value ? "Deleted." : "Nothing deleted.");
                });
            });
            Keyboard(
                ("Tab", "Moves through the dialog, staying in it while it is open."),
                ("Enter", "Presses the default button: Continue, or Cancel when continuing destroys something."),
                ("Escape", "Cancels; the keyboard goes back to where it was before the dialog opened."));
            ScreenReader("A dialog reads as a dialog named by its title, and VoiceOver reads only it while it is open; its message " +
                "and buttons follow in order. Answering it closes it before the app hears the answer.",
                windows: "A dialog reads as a dialog named by its title, and Narrator reads only it while it is " +
                    "open; its message and buttons follow in order. Answering it closes it before the app hears " +
                    "the answer.",
                linux: "A dialog reads as a dialog named by its title, and Orca reads only it while it is open; its message " +
                    "and buttons follow in order. Answering it closes it before the app hears the answer.");
        });
}

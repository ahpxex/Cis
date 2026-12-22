using Cis.Reactive;
using Cis.UI;
using static Cis.Gallery.Components;
using static Cis.UI.Markup;

namespace Cis.Gallery;

/// <summary>Tool tips: a few words on what a control does, shown once the mouse rests on it, on icon buttons, a disabled one and text.</summary>
public static class ToolTipPage
{
    /// <summary>The name of the first button with a tip, which the tests rest the pointer on.</summary>
    public const string FirstName = "New folder";

    /// <summary>What the first button's tip says.</summary>
    public const string FirstTip = "Make a folder in the one open";

    public static void Build() =>
        Page(GalleryPage.ToolTip, () =>
        {
            Example("Resting the mouse on a button", () =>
            {
                var last = new Signal<string>("Nothing done yet.");
                StackPanel(spacing: 10, content: () =>
                {
                    // An icon alone needs a name for screen readers and a tip for everyone else; the tip is read as its help.
                    Toolbar(accessibilityLabel: "Folder", content: () =>
                    {
                        TipButton(FirstName, Icons.Folder, FirstTip, last);
                        TipButton("Refresh", Icons.Refresh, "Show what changed on disk", last);
                        TipButton("Share", Icons.Share, "Send the folder to someone", last);
                        TipButton("Delete", Icons.Trash, "Move the folder to the trash", last);
                    });
                    Note(last);
                    Note("Rest the mouse on a button: its tip shows after a moment, under the pointer. Moving along the row then shows the next one at once.");
                });
            });
            Example("Disabled controls and text", () =>
                Variants(() =>
                {
                    // A disabled control can still say why.
                    Variant("Disabled, still telling why", () => Button("Publish", enabled: false, toolTip: "Add a title before publishing"));
                    Variant("Text", () => Label("3 conflicts", style: LabelStyle.Secondary, toolTip: "Files changed here and on the server"));
                }));
            Keyboard(("Tab", "Doesn't show tips, as on macOS and Windows: what a tip says is read as the control's help instead."));
            ScreenReader("A tip is read as the help of the control it belongs to (VoiceOver reads it after a pause), unless it only " +
                "repeats the control's name. The tip itself isn't read and doesn't take the pointer: what is under it stays where it is.",
                windows: "A tip is read as the help text of the control it belongs to (Narrator reads it after the " +
                    "control), unless it only repeats the control's name. The tip itself isn't read and doesn't " +
                    "take the pointer: what is under it stays where it is.",
                linux: "A tip is read as the description of the control it belongs to (Orca speaks it after the control), " +
                    "unless it only repeats the control's name. The tip itself isn't read and doesn't take the pointer: " +
                    "what is under it stays where it is.");
        });

    private static void TipButton(string name, VectorIcon icon, string tip, Signal<string> last) =>
        Button(style: ButtonStyle.Borderless, toolTip: tip, accessibilityLabel: name, onClick: () => last.Value = $"{name}: done.",
            content: () => Icon(icon));
}

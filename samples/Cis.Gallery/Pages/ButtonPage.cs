using Cis.Reactive;
using Cis.UI;
using static Cis.Gallery.Components;
using static Cis.UI.Markup;

namespace Cis.Gallery;

/// <summary>Buttons: each style, with an icon or only one, disabled, and a counter they change.</summary>
public static class ButtonPage
{
    public static void Build() =>
        Page(GalleryPage.Button, () =>
        {
            Example("Pressing", () =>
            {
                var clicks = new Signal<int>(0);
                StackPanel(spacing: 10, content: () =>
                {
                    Flex(wrap: true, spacing: 8, lineSpacing: 8, content: () =>
                    {
                        Button("Click me", onClick: () => clicks.Value++);
                        Button("Accent", style: ButtonStyle.Accent, onClick: () => clicks.Value += 10);
                        Button("Disabled", enabled: false);
                        Button("Reset", enabled: Bind(() => clicks.Value > 0), onClick: () => clicks.Value = 0);
                    });
                    Label(() => clicks.Value == 0 ? "Click a button, or Tab to one and press Space." : $"{clicks.Value} clicks");
                });
            });
            Example("Styles", () =>
                Variants(() =>
                {
                    Variant("Standard", () => Button("Save"));
                    Variant("Accent: the one to press", () => Button("Continue", style: ButtonStyle.Accent));
                    Variant("Destructive", () => Button("Delete", style: ButtonStyle.Destructive));
                    Variant("Borderless", () => Button("Details", style: ButtonStyle.Borderless));
                    Variant("Plain", () => Button("Learn more", style: ButtonStyle.Plain));
                }));
            Example("With icons", () =>
                Variants(() =>
                {
                    Variant("Icon and words", () => Button(content: () =>
                    {
                        StackPanel(Orientation.Horizontal, spacing: 6, content: () =>
                        {
                            Icon(Icons.Download);
                            Label("Download");
                        });
                    }));
                    // Named, since it has no words: its name is read, and shown as its tool tip.
                    Variant("Only an icon", () => Button(style: ButtonStyle.Borderless, accessibilityLabel: "Share", toolTip: "Share",
                        content: () => Icon(Icons.Share)));
                    Variant("Disabled", () => Button(enabled: false, accessibilityLabel: "Delete", toolTip: "Delete",
                        content: () => Icon(Icons.Trash)));
                }));
            Keyboard(("Tab", "Moves to the next button."), ("Space", "Presses the button, as it is let go."), ("Enter", "Presses the button."));
            ScreenReader("A button reads as a button, named by its words, or by its name when it shows only an icon; a " +
                "disabled one reads as dimmed. VoiceOver's press clicks it, and a tool tip is read as its help.",
                windows: "A button reads as a button, named by its words, or by its name when it shows only an " +
                    "icon; a disabled one reads as unavailable. Narrator's primary action (Caps Lock+Enter) clicks " +
                    "it, and a tool tip is read as its help text.",
                linux: "A button reads as a push button, named by its words, or by its name when it shows only an icon; a " +
                    "disabled one reads as grayed. Its click action presses it, and a tool tip is read as its " +
                    "description.");
        });
}

using Cis.Reactive;
using Cis.UI;
using static Cis.Gallery.Components;
using static Cis.UI.Markup;

namespace Cis.Gallery;

/// <summary>Asking first: a button that, pressed, gives way to its question in place, for something destroyed and something not.</summary>
public static class AskFirstPage
{
    /// <summary>The trash question, which the walk and the tests find it by.</summary>
    public const string EmptyQuestion = "Empty the trash? Its 14 items go for good.";

    public static void Build() =>
        Page(GalleryPage.AskFirst, () =>
        {
            Example("Asking in place", () =>
            {
                var asking = new Signal<bool>(false);
                var items = new Signal<int>(14);
                StackPanel(spacing: 10, content: () =>
                {
                    // Destructive: the keyboard goes to Cancel, the default button.
                    AskFirst(asking, Bind(() => $"Empty the trash? Its {items.Value} items go for good."), confirm: "Empty Trash", destructive: true,
                        onConfirm: () => items.Value = 0, horizontalAlignment: Alignment.Start,
                        content: () => Button("Empty Trash…", enabled: Bind(() => items.Value > 0), onClick: () => asking.Value = true));
                    Flex(wrap: true, spacing: 8, lineSpacing: 8, alignItems: Alignment.Center, content: () =>
                    {
                        Label(() => items.Value == 0 ? "The trash is empty." : $"{items.Value} items in the trash.");
                        Button("Fill it again", enabled: Bind(() => items.Value == 0), onClick: () => items.Value = 14);
                    });
                });
            });
            Example("Nothing destroyed", () =>
            {
                var asking = new Signal<bool>(false);
                var signedIn = new Signal<bool>(true);
                StackPanel(spacing: 10, content: () =>
                {
                    // Not destructive: the keyboard goes to the button that continues.
                    AskFirst(asking, "Sign out of your account?", confirm: "Sign Out", onConfirm: () => signedIn.Value = false,
                        horizontalAlignment: Alignment.Start,
                        content: () => Button(() => signedIn.Value ? "Sign Out…" : "Sign In", onClick: () =>
                        {
                            if (signedIn.Peek()) asking.Value = true;
                            else signedIn.Value = true;
                        }));
                    Note(() => signedIn.Value ? "Signed in." : "Signed out.");
                });
            });
            Keyboard(
                ("Space or Enter", "On the button, asks: the keyboard goes to the question's default button."),
                ("Tab", "Moves between Cancel and the button that continues."),
                ("Escape", "Cancels while the keyboard is in the question; the keyboard goes back to the button."));
            ScreenReader("The question reads as a group named by it, holding its two buttons; answering it puts VoiceOver back " +
                "on the button that asked, before the app hears the answer.",
                windows: "The question reads as a group named by it, holding its two buttons; answering it puts " +
                    "Narrator back on the button that asked, before the app hears the answer.",
                linux: "The question reads as a panel named by it, holding its two buttons; answering it puts Orca back on " +
                    "the button that asked, before the app hears the answer.");
        });
}

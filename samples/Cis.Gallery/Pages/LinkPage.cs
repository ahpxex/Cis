using Cis.Reactive;
using Cis.UI;
using static Cis.Gallery.Components;
using static Cis.UI.Markup;

namespace Cis.Gallery;

/// <summary>Links: words that take the user somewhere, on their own, in a sentence, and disabled.</summary>
public static class LinkPage
{
    private static readonly Uri s_repository = new("https://github.com/ahpxex/Cis");

    public static void Build() =>
        Page(GalleryPage.Link, () =>
        {
            Example("On their own", () =>
            {
                var followed = new Signal<int>(0);
                StackPanel(spacing: 10, content: () =>
                {
                    Variants(() =>
                    {
                        // Somewhere in the app: a handler, no address.
                        Variant("Goes somewhere in the app", () => Link("Show the release notes", onClick: () => followed.Value++));
                        // An address: opened in the browser after the handler runs.
                        Variant("Opens a web page", () => Link("Cis on GitHub", url: s_repository));
                        Variant("Disabled", () => Link("Not available", enabled: false));
                    });
                    Note(() => followed.Value == 0 ? "A link in the app runs its handler; one with an address opens it in the browser." :
                        $"Release notes shown {followed.Value} {(followed.Value == 1 ? "time" : "times")}.");
                });
            });
            Example("In a sentence", () =>
                // Underlined, so it isn't told from the words around it by its color alone; a space's width apart, since
                // a label's own spaces at its ends take no room.
                Flex(wrap: true, spacing: 4, alignItems: Alignment.Center, content: () =>
                {
                    Label("Read the");
                    Link("getting started guide", onClick: static () => { }, underlined: true);
                    Label("before you build your first window.");
                }));
            Keyboard(("Tab", "Moves to the next link."), ("Space or Enter", "Follows the link."));
            ScreenReader("A link reads as a link, named by its words; VoiceOver's press follows it. The pointer turns to the pointing hand over it.",
                windows: "A link reads as a link, named by its words; Narrator's primary action follows it. The " +
                    "pointer turns to the pointing hand over it.",
                linux: "A link reads as a link, named by its words; its jump action follows it, as Enter does. The pointer " +
                    "turns to the pointing hand over it.");
        });
}

using Cis.Reactive;
using Cis.UI;
using static Cis.Gallery.Components;
using static Cis.UI.Markup;

namespace Cis.Gallery;

/// <summary>Expanders: a heading that shows or hides what is under it, with something after the heading, and disabled.</summary>
public static class ExpanderPage
{
    public static void Build() =>
        Page(GalleryPage.Expander, () =>
        {
            Example("Showing more", () =>
            {
                var details = new Signal<bool>(false);
                var advanced = new Signal<bool>(true);
                StackPanel(spacing: 10, content: () =>
                {
                    // Built the first time it opens, and kept while closed.
                    Expander(details, "Shipping details", content: () =>
                        StackPanel(spacing: 6, content: () =>
                        {
                            Label("Ships in two to three days from the nearest warehouse.");
                            Label("Free returns within 30 days.", style: LabelStyle.Secondary);
                        }));
                    // Something after the heading's words: a count, here.
                    Expander(advanced, "Advanced", headerContent: () => Badge("3 settings"), content: () =>
                        StackPanel(spacing: 8, content: () =>
                        {
                            CheckBox(true, text: "Keep a log");
                            CheckBox(false, text: "Send crash reports");
                            CheckBox(false, text: "Use the beta channel");
                        }));
                    Expander(false, "Not available", enabled: false, content: () => Label("Never shown."));
                    Note(() => $"Shipping details {(details.Value ? "shown" : "hidden")}; advanced {(advanced.Value ? "shown" : "hidden")}.");
                });
            });
            Keyboard(("Tab", "Moves to the heading."), ("Space or Enter", "Shows or hides what is under it."));
            ScreenReader("The heading reads as a disclosure triangle named by its words, open or closed, which VoiceOver can " +
                "open and close. What it shows lines up with the heading's words.",
                windows: "The heading reads as a button named by its words, expanded or collapsed, which Narrator " +
                    "can expand and collapse. What it shows lines up with the heading's words.",
                linux: "The heading reads as a push button named by its words, expanded or collapsed, which its expand and " +
                    "collapse actions open and close. What it shows lines up with the heading's words.");
        });
}

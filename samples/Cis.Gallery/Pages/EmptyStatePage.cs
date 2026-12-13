using Cis.Reactive;
using Cis.UI;
using static Cis.Gallery.Components;
using static Cis.UI.Markup;

namespace Cis.Gallery;

/// <summary>Empty states: what a page shows with nothing to show, with an icon, a message and an action, and in a short space.</summary>
public static class EmptyStatePage
{
    public static void Build() =>
        Page(GalleryPage.EmptyState, () =>
        {
            Example("Nothing yet", () =>
            {
                var notes = new Signal<int>(0);
                Card(minHeight: 200, content: () =>
                {
                    Show(() => notes.Value == 0,
                        () => EmptyState("No notes", "Notes you write show here.", Icons.Edit, content: () =>
                            Button("New note", style: ButtonStyle.Accent, onClick: () => notes.Value++)),
                        () => StackPanel(spacing: 10, content: () =>
                        {
                            Label(() => notes.Value == 1 ? "1 note" : $"{notes.Value} notes", fontWeight: 600);
                            Flex(spacing: 8, content: () =>
                            {
                                Button("Another", onClick: () => notes.Value++);
                                Button("Delete all", style: ButtonStyle.Destructive, onClick: () => notes.Value = 0);
                            });
                        }));
                });
            });
            Example("Nothing found", () =>
                Card(content: () => EmptyState("No results", "Nothing matches “zebra”. Check the spelling, or try fewer words.", Icons.Search)));
            Keyboard(("Tab", "Stops at the empty state's action, if it has one."));
            ScreenReader("The title and message are read as text, then the action. The icon is decoration and isn't read.");
        });
}

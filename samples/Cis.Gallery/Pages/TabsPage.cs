using Cis.Reactive;
using Cis.UI;
using static Cis.Gallery.Components;
using static Cis.UI.Markup;

namespace Cis.Gallery;

/// <summary>Tabs: a tab view of pages, and a bar of documents that close, open and run past its width.</summary>
public static class TabsPage
{
    private enum Pane
    {
        General,
        Appearance,
        Advanced,
    }

    public static void Build() =>
        Page(GalleryPage.Tabs, () =>
        {
            Example("A tab view", () =>
            {
                var pane = new Signal<Pane>(Pane.General);
                var name = new Signal<string>("");
                // Each tab's page is built the first time it is chosen and kept while another shows.
                Card(padding: 0, minHeight: 170, clipToBounds: true, content: () =>
                    TabView(accessibilityLabel: "Settings", content: () =>
                    {
                        TabItem(pane, Pane.General, "General", icon: Icons.Settings, content: () =>
                            StackPanel(padding: 16, spacing: 8, content: () =>
                            {
                                Label("Typed text stays while another tab shows:");
                                TextBox(name, placeholder: "Device name", accessibilityLabel: "Device name");
                            }));
                        TabItem(pane, Pane.Appearance, "Appearance", icon: Icons.Sun, content: () =>
                            Label("Colors and fonts.", margin: 16));
                        TabItem(pane, Pane.Advanced, "Advanced", icon: Icons.Lock, count: 2, content: () =>
                            Label("Logs and caches.", margin: 16));
                    }));
            });
            Example("Documents that close", () =>
            {
                var documents = new ReactiveList<string>(["Report.md", "Notes.txt", "Budget.numbers"]);
                var open = new Signal<string>("Notes.txt");
                var made = 0;
                StackPanel(spacing: 10, content: () =>
                {
                    // Too many to fit, the tabs shrink to their least width, then scroll, keeping the chosen one in view.
                    TabBar(accessibilityLabel: "Documents", content: () =>
                        For(documents, document => TabItem(open, document, document, icon: Icons.Document,
                            onClose: () => documents.Remove(document))));
                    Flex(wrap: true, spacing: 10, lineSpacing: 8, alignItems: Alignment.Center, content: () =>
                    {
                        Button("New document", onClick: () =>
                        {
                            var document = $"Untitled {++made}";
                            documents.Add(document);
                            open.Value = document;
                        });
                        Label(() => documents.Count == 0 ? "No documents open." : $"Showing {open.Value}.");
                    });
                });
            });
            Keyboard(
                ("Tab", "Moves to the tab bar: it is one stop, on the chosen tab; then into its page."),
                ("Left, Right, Home, End", "Choose another tab."),
                ("Delete or Backspace", "Closes the chosen tab, where tabs close (the next one is chosen first)."));
            ScreenReader("A tab bar reads as a tab group of its name; each tab reads as a tab, the chosen one as selected. A " +
                "closable tab shows its close button when chosen or under the pointer; the middle button closes it too.");
        });
}

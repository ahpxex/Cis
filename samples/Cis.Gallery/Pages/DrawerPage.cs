using Cis.Reactive;
using Cis.UI;
using static Cis.Gallery.Components;
using static Cis.UI.Markup;

namespace Cis.Gallery;

/// <summary>Drawers: a console along the bottom of a document, and an inspector along its end, opened, closed and dragged.</summary>
public static class DrawerPage
{
    private static readonly Color s_document = Color.FromRgba(128, 128, 128, 22);

    public static void Build() =>
        Page(GalleryPage.Drawer, () =>
        {
            Example("Along the bottom", () =>
            {
                var open = new Signal<bool>(true);
                var length = new Signal<float>(90);
                StackPanel(spacing: 10, content: () =>
                {
                    Card(padding: 0, height: 240, clipToBounds: true, content: () =>
                        Drawer(open, length: length, minLength: 60, minContentLength: 60, accessibilityLabel: "Console",
                            header: () => Label("Console", fontWeight: 600, verticalAlignment: Alignment.Center, margin: new Thickness(10, 0)),
                            // A console's lines scroll in what the drawer is given, however long it is dragged to.
                            drawer: () => ScrollView(accessibilityLabel: "Console output", content: () =>
                                StackPanel(padding: 10, spacing: 4, content: () =>
                                {
                                    Label("Build started.", fontSize: 12);
                                    Label("Build finished in 2.4 s, no warnings.", fontSize: 12);
                                })),
                            content: () => Document("The document: drag the line above the console, or press the button at its end.")));
                    Note(() => open.Value ? $"Open, {length.Value:0} points tall: it keeps that as the window grows." : "Closed: only its header shows.");
                });
            });
            Example("Along the end", () =>
                Card(padding: 0, height: 180, clipToBounds: true, content: () =>
                    Drawer(false, length: 160, edge: DrawerEdge.End, minLength: 120, minContentLength: 100, accessibilityLabel: "Inspector",
                        header: () => Icon(Icons.Info, size: 16, horizontalAlignment: Alignment.Center, margin: new Thickness(0, 10)),
                        drawer: () => StackPanel(padding: 10, spacing: 6, content: () =>
                        {
                            Label("Inspector", fontWeight: 600);
                            Label("Size: 12 KB", fontSize: 12, style: LabelStyle.Secondary);
                        }),
                        content: () => Document("An inspector comes out of the end; its header runs down the side."))));
            Keyboard(
                ("Tab", "Moves to the divider and the open button."),
                ("Arrow keys on the divider", "Make the drawer longer or shorter; from closed, open it."),
                ("Space or Enter on the button", "Opens or closes the drawer; closed with the keyboard in it, the keyboard stays on the button."));
            ScreenReader("The divider and the button read with the drawer's name (“Console”): the divider as a splitter whose " +
                "value is the drawer's length, the button as a button that opens or closes it.");
        });

    private static void Document(string text) =>
        Box(background: s_document, content: () => Label(text, wrapping: TextWrapping.Wrap, margin: 12, verticalAlignment: Alignment.Start));
}

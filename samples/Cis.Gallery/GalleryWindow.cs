using Cis.UI;
using static Cis.Gallery.Components;
using static Cis.UI.Markup;

namespace Cis.Gallery;

/// <summary>
/// The gallery's window: a header with the theme switch, a sidebar listing the pages, and the page chosen beside it.
/// Each page is a component in its own file under Pages/; only the page shown exists, and switching disposes the one
/// before with everything it made.
/// </summary>
public static class GalleryWindow
{
    /// <summary>A gallery window showing <paramref name="state"/> (a fresh one, on the text page, without one).</summary>
    /// <param name="topmost">Whether the window stays above other apps' windows.</param>
    public static Window Create(GalleryState? state = null, string title = "Cis Gallery", Size? size = null, bool topmost = false)
    {
        state ??= new GalleryState();
        return Window(title, size: size ?? new Size(1000, 680), topmost: topmost,
            theme: Bind(() => state.Dark.Value ? Theme.Dark : Theme.Light),
            content: () => Shell(state));
    }

    private static void Shell(GalleryState state) =>
        Grid(rows: [Auto, Fill()], content: () =>
        {
            Header(state);
            Grid(row: 1, columns: [Auto, Fill()], content: () =>
            {
                Sidebar(state);
                // Each page fills what is left; those taller than it scroll themselves (the list page mustn't: in
                // unlimited height a list makes every row).
                Box(column: 1, content: () => Switch(() => state.Page.Value, page =>
                {
                    switch (page)
                    {
                        case GalleryPage.Text:
                            TextPage.Build();
                            break;
                        case GalleryPage.Buttons:
                            ButtonsPage.Build();
                            break;
                        case GalleryPage.Sliders:
                            SlidersPage.Build(state.Level, state.Busy);
                            break;
                        case GalleryPage.Input:
                            InputPage.Build(state.Name);
                            break;
                        case GalleryPage.Layout:
                            LayoutPage.Build();
                            break;
                        case GalleryPage.Drawing:
                            DrawingPage.Build(state.Animating);
                            break;
                        case GalleryPage.Changes:
                            ChangesPage.Build(state.Tasks);
                            break;
                        case GalleryPage.List:
                            ListPage.Build();
                            break;
                    }
                }));
            });
        });

    private static void Header(GalleryState state) =>
        Card(cornerRadius: 0, padding: new Thickness(20, 12), content: () =>
        {
            Label("Cis Gallery", fontSize: 22, fontWeight: 700,
                horizontalAlignment: Alignment.Start, verticalAlignment: Alignment.Center);
            Button(() => state.Dark.Value ? "Light theme" : "Dark theme", onClick: () => state.Dark.Value = !state.Dark.Value,
                horizontalAlignment: Alignment.End, verticalAlignment: Alignment.Center);
        });

    /// <summary>A button for each page; the one shown stands out in the accent. In a window too short for them all, they scroll.</summary>
    private static void Sidebar(GalleryState state)
    {
        Box(width: 184, background: Themed(t => t.Surface), content: () =>
        {
            ScrollView(content: () => StackPanel(spacing: 4, margin: 12, content: () =>
            {
                foreach (var page in Enum.GetValues<GalleryPage>())
                {
                    var shown = Bind(() => state.Page.Value == page);
                    Button(onClick: () => state.Page.Value = page, style: Bind(() => shown.Value ? ButtonStyle.Accent : ButtonStyle.Standard),
                        accessibilitySelected: shown, content: () => Label(GalleryState.TitleOf(page), horizontalAlignment: Alignment.Start));
                }
            }));
        });
    }
}

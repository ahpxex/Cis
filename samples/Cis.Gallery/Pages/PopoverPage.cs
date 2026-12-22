using Cis.Reactive;
using Cis.UI;
using static Cis.Gallery.Components;
using static Cis.UI.Markup;

namespace Cis.Gallery;

/// <summary>Pop-overs: a panel hanging from its button, with controls in it, closed by a press outside or Escape.</summary>
public static class PopoverPage
{
    /// <summary>The name of the filters pop-over, which the walk and the tests find it by.</summary>
    public const string FiltersName = "Filters";

    public static void Build() =>
        Page(GalleryPage.Popover, () =>
        {
            Example("Controls on a panel", () =>
            {
                var open = new Signal<bool>(false);
                var photos = new Signal<bool>(true);
                var videos = new Signal<bool>(true);
                var favorites = new Signal<bool>(false);
                StackPanel(spacing: 10, content: () =>
                {
                    var button = Button("Filters…", horizontalAlignment: Alignment.Start, onClick: () => open.Value = !open.Peek());
                    // Made each time it opens and disposed as it closes; the check boxes' signals are the page's, so what
                    // was ticked stays.
                    Popover(open, button, alignment: PopupAlignment.Start, width: 220, accessibilityLabel: FiltersName, content: () =>
                    {
                        Label("Show", fontWeight: 650);
                        CheckBox(photos, text: "Photos");
                        CheckBox(videos, text: "Videos");
                        CheckBox(favorites, text: "Only favorites");
                        Button("Done", horizontalAlignment: Alignment.End, onClick: () => open.Value = false);
                    });
                    Note(() =>
                    {
                        var kinds = (photos.Value, videos.Value) switch
                        {
                            (true, true) => "photos and videos",
                            (true, false) => "photos",
                            (false, true) => "videos",
                            _ => "nothing",
                        };
                        return $"{(open.Value ? "Open" : "Closed")}: showing {kinds}{(favorites.Value ? ", favorites only" : "")}.";
                    });
                });
            });
            Example("Placed by the room there is", () =>
            {
                var open = new Signal<bool>(false);
                StackPanel(spacing: 10, content: () =>
                {
                    var button = Button("About this file", horizontalAlignment: Alignment.Start, onClick: () => open.Value = !open.Peek());
                    // Above the button: below, as pop-overs go, where there isn't room.
                    Popover(open, button, placement: PopupPlacement.Above, alignment: PopupAlignment.Start, width: 240,
                        accessibilityLabel: "About this file", content: () =>
                        {
                            KeyValueList(content: () =>
                            {
                                KeyValue("Kind", "PDF document");
                                KeyValue("Size", "2.4 MB");
                                KeyValue("Pages", "18");
                            });
                        });
                    Note("This one opens above its button; one with no room on its side goes to the other, cut to the room there is.");
                });
            });
            Keyboard(
                ("Space or Enter", "On the button, opens the pop-over; the keyboard goes into it."),
                ("Tab", "Moves through what is in it, staying in it while it is open."),
                ("Escape", "Closes it; the keyboard goes back to the button. A press outside or another window closes it too."));
            ScreenReader("A pop-over reads as a group of its name, in front of the window's content while it is open; closing it " +
                "puts VoiceOver back on the button that opened it.",
                windows: "A pop-over reads as a group of its name, in front of the window's content while it is " +
                    "open; closing it puts Narrator back on the button that opened it.",
                linux: "A pop-over reads as a panel of its name, in front of the window's content while it is open; closing " +
                    "it puts Orca back on the button that opened it.");
        });
}

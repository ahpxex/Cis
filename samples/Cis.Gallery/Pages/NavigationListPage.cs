using Cis.Reactive;
using Cis.UI;
using static Cis.Gallery.Components;
using static Cis.UI.Markup;

namespace Cis.Gallery;

/// <summary>Navigation lists: a sidebar's places under headings, with icons and counts, one disabled, the chosen one shown.</summary>
public static class NavigationListPage
{
    private enum Place
    {
        Inbox,
        Drafts,
        Sent,
        Archive,
        Junk,
        Family,
        Work,
    }

    public static void Build() =>
        Page(GalleryPage.NavigationList, () =>
        {
            Example("A sidebar", () =>
            {
                var place = new Signal<Place>(Place.Inbox);
                var unread = new Signal<int>(12);
                // Beside the list where there is room for what it chose (its note wrapping at its width), under it where not.
                Flex(wrap: true, spacing: 16, lineSpacing: 12, content: () =>
                {
                    Card(padding: 8, width: 220, content: () =>
                        NavigationList(accessibilityLabel: "Mailboxes", content: () =>
                        {
                            NavigationHeader("Mailboxes");
                            NavigationItem(place, Place.Inbox, "Inbox", icon: Icons.Download, count: Bind(() => unread.Value == 0 ? (int?)null : unread.Value));
                            NavigationItem(place, Place.Drafts, "Drafts", icon: Icons.Edit, count: 2);
                            NavigationItem(place, Place.Sent, "Sent", icon: Icons.Share);
                            NavigationItem(place, Place.Archive, "Archive", icon: Icons.Folder);
                            // Disabled: the keys and the pointer pass it by.
                            NavigationItem(place, Place.Junk, "Junk", icon: Icons.Trash, enabled: false);
                            NavigationHeader("Folders");
                            NavigationItem(place, Place.Family, "Family", icon: Icons.Person);
                            NavigationItem(place, Place.Work, "Work", icon: Icons.Document, count: 5);
                        }));
                    StackPanel(spacing: 10, maxWidth: 360, content: () =>
                    {
                        Label(() => $"Showing {place.Value}.", fontSize: 17, fontWeight: 600);
                        Button("Read everything", horizontalAlignment: Alignment.Start, enabled: Bind(() => unread.Value > 0), onClick: () => unread.Value = 0);
                        Note("The chosen place takes the selection color while the list has the keyboard, and a quieter one when it doesn't.");
                    });
                });
            });
            Keyboard(
                ("Tab", "Moves to the list: it is one stop, on the place chosen."),
                ("Up, Down, Home, End", "Choose another place, passing headings and disabled places by."));
            ScreenReader("A navigation list reads as a list of its name; each place reads as a list item, the chosen one as " +
                "selected, its count after its name. Headings read as text.");
        });
}

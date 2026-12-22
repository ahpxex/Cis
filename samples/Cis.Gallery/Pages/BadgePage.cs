using Cis.Reactive;
using Cis.UI;
using static Cis.Gallery.Components;
using static Cis.UI.Markup;

namespace Cis.Gallery;

/// <summary>Badges: a few words in a capsule, in each style, beside what they tell of, and following a count.</summary>
public static class BadgePage
{
    public static void Build() =>
        Page(GalleryPage.Badge, () =>
        {
            Example("Styles", () =>
                Variants(() =>
                {
                    Variant("Neutral", () => Badge("Draft"));
                    Variant("Accent", () => Badge("New", style: BadgeStyle.Accent));
                    Variant("Error", () => Badge("Failed", style: BadgeStyle.Error));
                }));
            Example("Beside what they tell of", () =>
                StackPanel(spacing: 10, content: () =>
                {
                    foreach (var (name, status, style) in new[]
                    {
                        ("Quarterly report", "Shared", BadgeStyle.Neutral),
                        ("Release checklist", "Due today", BadgeStyle.Accent),
                        ("Backup of the photo library", "Stopped", BadgeStyle.Error),
                    })
                    {
                        Flex(spacing: 8, alignItems: Alignment.Center, content: () =>
                        {
                            Label(name, maxLines: 1, shrink: 1);
                            Badge(status, style: style);
                        });
                    }
                }));
            Example("Following a count", () =>
            {
                var unread = new Signal<int>(3);
                Flex(wrap: true, spacing: 10, lineSpacing: 8, alignItems: Alignment.Center, content: () =>
                {
                    Label("Inbox");
                    Badge(() => unread.Value == 0 ? "None" : $"{unread.Value} unread",
                        style: Bind(() => unread.Value == 0 ? BadgeStyle.Neutral : BadgeStyle.Accent));
                    Button("Another message", onClick: () => unread.Value++);
                    Button("Read all", enabled: Bind(() => unread.Value > 0), onClick: () => unread.Value = 0);
                });
            });
            Example("Too little room", () =>
                // One line always: given less room than its words, the badge ends them in an ellipsis.
                Badge("Waiting for the other reviewers to approve", width: 160, horizontalAlignment: Alignment.Start));
            Keyboard(("Tab", "Passes badges by: they can't take the keyboard."));
            ScreenReader("A badge reads as static text, its words its name, so put it after what it tells of: VoiceOver reads " +
                "“Release checklist, Due today”. Its color isn't read, so the words carry the meaning on their own.",
                windows: "A badge reads as text, its words its name, so put it after what it tells of: Narrator " +
                    "reads “Release checklist, Due today”. Its color isn't read, so the words carry the meaning on " +
                    "their own.",
                linux: "A badge reads as a label, its words its name, so put it after what it tells of: Orca reads “Release " +
                    "checklist, Due today”. Its color isn't read, so the words carry the meaning on their own.");
        });
}

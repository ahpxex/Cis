using Cis.Reactive;
using Cis.UI;
using static Cis.Gallery.Components;
using static Cis.UI.Markup;

namespace Cis.Gallery;

/// <summary>Info bars: a banner in the page in each style, one that closes and comes back, and one with actions of its own.</summary>
public static class InfoBarPage
{
    public static void Build() =>
        Page(GalleryPage.InfoBar, () =>
        {
            Example("Styles", () =>
                StackPanel(spacing: 10, content: () =>
                {
                    InfoBar(title: "Heads up", message: "A new version is ready; it installs when you quit.");
                    InfoBar(title: "Saved", message: "Every change is in the file.", style: NoticeStyle.Success);
                    InfoBar(title: "Running low", message: "Less than a gigabyte of the disk is free.", style: NoticeStyle.Warning);
                    InfoBar(title: "Couldn't sync", message: "The server didn't answer. Your changes stay on this device until it does.",
                        style: NoticeStyle.Error);
                }));
            Example("Closing", () =>
            {
                var open = new Signal<bool>(true);
                StackPanel(spacing: 10, content: () =>
                {
                    // Closed, it hides and takes no room; the signal goes back to false.
                    InfoBar(title: "Tip", message: "Drag a file onto the window to open it.", isOpen: open, closable: true);
                    Flex(wrap: true, spacing: 8, lineSpacing: 8, alignItems: Alignment.Center, content: () =>
                    {
                        Label(() => open.Value ? "Showing the tip." : "The tip is closed.");
                        Button("Show it again", enabled: Bind(() => !open.Value), onClick: () => open.Value = true);
                    });
                });
            });
            Example("With actions", () =>
            {
                var updated = new Signal<bool>(false);
                StackPanel(spacing: 10, content: () =>
                {
                    InfoBar(title: "Update available", message: "Version 2.1 fixes printing and speeds up opening large files.",
                        style: NoticeStyle.Neutral, visible: Bind(() => !updated.Value), content: () =>
                            Flex(spacing: 8, content: () =>
                            {
                                Button("Update now", style: ButtonStyle.Accent, onClick: () => updated.Value = true);
                                Button("What's new");
                            }));
                    Note(() => updated.Value ? "Updating." : "The bar's actions are its own buttons, under its message.");
                });
            });
            Keyboard(
                ("Tab", "Stops at the bar's actions and its close button, in order."),
                ("Space or Enter", "On the close button, closes the bar; the keyboard goes on to what follows it."));
            ScreenReader("An info bar reads its title and message where it shows; opened where the user is, it is announced, " +
                "an error at once. Its style is told by its icon and color, and its title, so say in words what kind of news it is.");
        });
}

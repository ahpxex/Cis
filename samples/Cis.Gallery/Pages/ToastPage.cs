using Cis.Reactive;
using Cis.UI;
using static Cis.Gallery.Components;
using static Cis.UI.Markup;

namespace Cis.Gallery;

/// <summary>Toasts: short news at the bottom of the window in each style, and one with an action that undoes what was done.</summary>
public static class ToastPage
{
    /// <summary>The message of the toast with an action, which the walk and the tests find it by.</summary>
    public const string DeletedMessage = "Deleted “Notes.txt”.";

    public static void Build() =>
        Page(GalleryPage.Toast, () =>
        {
            var window = UseWindow();
            // The page's toasts go with it: one still showing when another page is chosen closes, as its action (undoing
            // a delete on this page) means nothing on the next.
            var shown = new List<Toast>();
            OnCleanup(() =>
            {
                foreach (var toast in shown) toast.Close();
            });
            void ShowToast(Toast toast)
            {
                shown.RemoveAll(static toast => toast.IsClosed);
                shown.Add(window.ShowToast(toast));
            }
            Example("Styles", () =>
                Flex(wrap: true, spacing: 8, lineSpacing: 8, content: () =>
                {
                    Button("Neutral", onClick: () => ShowToast(new Toast("Copied the link.")));
                    Button("Success", onClick: () => ShowToast(new Toast("Exported 12 photos.") { Style = NoticeStyle.Success }));
                    Button("Warning", onClick: () => ShowToast(new Toast("The battery is low.") { Style = NoticeStyle.Warning }));
                    Button("Error", onClick: () => ShowToast(new Toast("Couldn't save: the disk is full.") { Style = NoticeStyle.Error }));
                }));
            Example("With an action", () =>
            {
                var deleted = new Signal<bool>(false);
                StackPanel(spacing: 10, content: () =>
                {
                    Flex(wrap: true, spacing: 8, lineSpacing: 8, alignItems: Alignment.Center, content: () =>
                    {
                        Label(() => deleted.Value ? "Notes.txt is in the trash." : "Notes.txt is in the folder.");
                        Button("Delete Notes.txt", enabled: Bind(() => !deleted.Value), onClick: () =>
                        {
                            deleted.Value = true;
                            ShowToast(new Toast(DeletedMessage) { ActionText = "Undo", Action = () => deleted.Value = false });
                        });
                    });
                    Note("A toast with an action stays longer, long enough to reach it, and doesn't go by itself while a screen reader reads the window.");
                });
            });
            Keyboard(
                ("Tab", "Reaches the toasts after the page's last stop: a toast doesn't take the keyboard as it shows."),
                ("Space or Enter", "On its action, runs it; the toast closes first."),
                ("Escape", "Closes the toast with the keyboard; the keyboard goes back where it was."));
            ScreenReader("A toast reads as a group named by its message, and is announced as it shows (an error at once). " +
                "At most three show at a time, the newest at the bottom; the others wait. The pointer or the keyboard on one, or " +
                "the window in the background, holds its time.");
        });
}

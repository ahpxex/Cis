namespace Cis.Platform.Linux.WindowTests;

internal sealed partial class WindowScript
{
    /// <summary>
    /// A utility panel owned by a window: shown with it, hidden as it hides and shown again as it shows, waiting for it
    /// when opened while it is hidden, staying hidden when hidden as asked, and closed before it closes.
    /// </summary>
    private async Task OwnedWindows()
    {
        Step("owned windows");
        var owner = new FramedWindow();
        var ownerView = (LinuxView)_platform!.CreateView(new ViewOptions { Title = Title + ": owner", Size = new Size(240, 160) }, owner);
        owner.View = ownerView;
        var panel = new FramedWindow();
        var panelView = (LinuxView)_platform.CreateView(new ViewOptions
        {
            Title = Title + ": panel",
            Size = new Size(160, 120),
            Kind = WindowKind.Utility,
            Owner = ownerView,
        }, panel);
        panel.View = panelView;
        try
        {
            Check(ownerView.Owned is [var only] && only == panelView, "the owner lists the panel it owns");
            await Until(() => owner.Visible && panel.Visible && owner.Frames > 0 && panel.Frames > 0);
            Check(owner.Visible && panel.Visible, "the owner and its panel show and draw");
            Check(panelView.IsMapped && panelView.Toplevel != 0, "the panel is a toplevel of its own, the owner's child");

            Step("bringing a window forward");
            // A press on the owner, as a user's: the token the app makes is for that input.
            var at = await SwayRect(Title + ": owner", _ => true);
            if (at is { } rect)
            {
                // Its corner: sway centers both, the panel over the middle of the owner.
                devices.MoveTo((uint)rect.X + 10, (uint)rect.Y + 10, 1280, 800);
                devices.Button(BTN_LEFT, down: true);
                devices.Button(BTN_LEFT, down: false);
                await Until(() => owner.Focused);
                Check(owner.Focused && !panel.Focused, "the owner took the keyboard as it was pressed");
                Check(panelView.TryActivate(), "the app asks to bring the panel forward");
                await Until(() => panel.Focused);
                Check(panel.Focused, "the compositor gave the panel the keyboard, with the token made for the press");
                Check(ownerView.TryActivate(), "the app asks to bring the owner forward");
                await Until(() => owner.Focused);
                Check(owner.Focused, "the owner has the keyboard again");
            }
            else
            {
                NotChecked("bringing a window forward: sway didn't say where the owner is (no SWAYSOCK)");
            }

            Step("owned windows: hiding the owner");
            Check(ownerView.TrySetHidden(true), "the owner hides");
            Check(!panelView.IsMapped && panelView.IsHiddenWithOwner && !panel.Visible, "the panel hid with its owner");
            Check(!panelView.IsHidden, "hidden with its owner, the panel isn't hidden as asked");
            Check(ownerView.TrySetHidden(false), "the owner shows again");
            await Until(() => owner.Visible && panel.Visible);
            Check(panel.Visible && panelView.IsMapped && !panelView.IsHiddenWithOwner, "the panel came back with its owner");

            Step("owned windows: hidden as asked");
            Check(panelView.TrySetHidden(true), "the panel hides");
            Check(ownerView.TrySetHidden(true) && ownerView.TrySetHidden(false), "the owner hides and shows again");
            await Until(() => owner.Visible);
            Check(!panelView.IsMapped && !panel.Visible && !panelView.IsHiddenWithOwner, "a panel hidden as asked stays hidden as its owner comes back");

            Step("owned windows: shown while the owner is hidden");
            Check(ownerView.TrySetHidden(true), "the owner hides");
            Check(panelView.TrySetHidden(false), "the panel is asked to show");
            Check(!panelView.IsMapped && panelView.IsHiddenWithOwner, "the panel waits for its owner");
            Check(ownerView.TrySetHidden(false), "the owner shows");
            await Until(() => owner.Visible && panel.Visible);
            Check(panel.Visible, "the panel showed with its owner");

            Step("owned windows: closing the owner");
            panel.Told.Clear();
            owner.Told.Clear();
            ownerView.Dispose();
            Check(panel.Closed && owner.Closed, "closing the owner closed its panel too");
            Check(panel.Told is [.., "closed"] && !panel.Told.Contains("hidden"), $"the panel was told it closed: {string.Join(", ", panel.Told)}");
            Check(ownerView.Owned.Count == 0, "the owner no longer lists the panel");
        }
        finally
        {
            panelView.Dispose();
            ownerView.Dispose();
        }
    }
}

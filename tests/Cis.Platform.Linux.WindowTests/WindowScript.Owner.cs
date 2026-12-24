using System.Text.Json;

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
            if (Environment.GetEnvironmentVariable("SWAYSOCK") is null)
            {
                NotChecked("bringing a window forward: no SWAYSOCK to ask sway where the windows are");
            }
            else
            {
                // Apart, at known places: sway centers both, the panel over the owner, wherever the output has room.
                _ = await RunTool("swaymsg", $"[title=\"{Title}: owner\"] move position 40 300");
                _ = await RunTool("swaymsg", $"[title=\"{Title}: panel\"] move position 400 300");
                // The window's own rectangle: below its title bar where sway draws one (CI's sway does, 25 points).
                static bool Placed(Rect r) => r.X is >= 40 and < 50 && r.Y is >= 300 and < 340;
                var at = await SwayRect(Title + ": owner", Placed);
                Check(at is { } placed && Placed(placed), $"sway put the owner at (40, 300): {at}");
                if (at is { } rect)
                {
                    // A press on the owner's content, as a user's: the token the app makes is for that input. Sway tells
                    // the new place before it has the window there (once the app took the configure), and a press before
                    // that lands on the workspace: so the pointer moves until the owner has it, and only then presses.
                    var spot = new Point(rect.X + rect.Width / 2, rect.Y + rect.Height - 30);
                    owner.Pointers.Clear();
                    var nudge = 0;
                    await Until(() =>
                    {
                        devices.MoveTo((uint)spot.X + (uint)(nudge++ % 2), (uint)spot.Y, 1280, 800);
                        return owner.Pointers.Count > 0;
                    });
                    Check(owner.Pointers.Count > 0, $"the pointer came over the owner at {spot} (sway has it at {rect})");
                    await Delay(s_handTime);
                    devices.Button(BTN_LEFT, down: true);
                    await Delay(s_handTime);
                    devices.Button(BTN_LEFT, down: false);
                    await Until(() => owner.Focused);
                    Check(owner.Focused && !panel.Focused, $"the owner took the keyboard as it was pressed (sway's focus: {await SwayFocused()})");
                    Check(panelView.TryActivate(), "the app asks to bring the panel forward");
                    await Until(() => panel.Focused);
                    Check(panel.Focused, $"the compositor gave the panel the keyboard, with the token made for the press (sway's focus: {await SwayFocused()})");
                    Check(ownerView.TryActivate(), "the app asks to bring the owner forward");
                    await Until(() => owner.Focused);
                    Check(owner.Focused, $"the owner has the keyboard again (sway's focus: {await SwayFocused()})");
                    devices.MoveTo(0, 0, 1, 1);
                }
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

    /// <summary>The title of the window sway has focused, for failures' messages; "?" where it can't say.</summary>
    private static async Task<string> SwayFocused()
    {
        var (output, error) = await RunTool("swaymsg", "-r", "-t", "get_tree");
        if (error is not null) return "?";
        using var tree = JsonDocument.Parse(output);
        return Find(tree.RootElement) ?? "none";

        static string? Find(JsonElement node)
        {
            if (node.TryGetProperty("focused", out var focused) && focused.ValueKind == JsonValueKind.True)
                return node.TryGetProperty("name", out var name) ? name.ToString() : "?";
            foreach (var children in new[] { "nodes", "floating_nodes" })
            {
                if (!node.TryGetProperty(children, out var list)) continue;
                foreach (var child in list.EnumerateArray())
                {
                    if (Find(child) is { } found) return found;
                }
            }
            return null;
        }
    }
}

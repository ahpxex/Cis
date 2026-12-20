using System.Text.Json;
using Cis.Graphics;
using static Cis.Interop.Linux.WlDataDeviceManager;

namespace Cis.Platform.Linux.WindowTests;

/// <summary>The primary selection, and drags into the window, out of it and within it.</summary>
internal sealed partial class WindowScript
{
    private readonly List<DragEvent> _drags = [];
    // What the handler answers drags with, and what it does with a pointer event besides recording it (start a drag).
    private DropEffects _dropAnswer;
    private Action<PointerEvent>? _onPointer;
    // The output layout's extent, which the virtual pointer's positions are in.
    private Rect _layout;

    // ---- the primary selection -------------------------------------------------------------------------------

    private async Task PrimarySelection()
    {
        Step("selecting for another client");
        var primary = _platform!.PrimarySelection;
        Check(primary is not null, "sway has a primary selection (zwp_primary_selection_device_manager_v1), so the platform has one");
        if (primary is null) return;
        primary.SetText("selected in Cis ✓");
        Check(await primary.GetTextAsync() == "selected in Cis ✓", "the app reads its own selection back");
        Check(await _platform.Clipboard.GetTextAsync() != "selected in Cis ✓", "selecting put nothing on the clipboard");
        var (pasted, pasteError) = await RunTool("wl-paste", "--primary", "--no-newline");
        if (pasteError is not null)
        {
            NotChecked($"another client pasting the app's selection: {pasteError}");
        }
        else
        {
            Check(pasted == "selected in Cis ✓", $"wl-paste --primary pasted the app's selection: \"{pasted}\"");
        }

        Step("pasting another client's selection");
        var (_, copyError) = await RunTool("wl-copy", "--primary", "selected elsewhere ✓");
        if (copyError is not null)
        {
            NotChecked($"pasting another client's selection: {copyError}");
            return;
        }
        string? text = null;
        var waited = System.Diagnostics.Stopwatch.StartNew();
        while (waited.Elapsed < s_patience && (text = await primary.GetTextAsync()) != "selected elsewhere ✓") await Delay(TimeSpan.FromMilliseconds(20));
        Check(text == "selected elsewhere ✓", $"the app read wl-copy's selection: \"{text}\"");
        Check(primary.Formats == ClipboardFormats.Text, $"the selection holds text: {primary.Formats}");
        Check(await _platform.Clipboard.GetTextAsync() != "selected elsewhere ✓", "another client's selection isn't the clipboard");
        _ = await RunTool("wl-copy", "--primary", "--clear");
    }

    // ---- drag and drop ---------------------------------------------------------------------------------------

    private async Task DragAndDrop(LinuxView view)
    {
        Step("another client's window beside the app's");
        Check(view.SupportsDragOut, "sway has drag-and-drop actions (wl_data_device_manager 3), so the view drags out");
        if (Environment.GetEnvironmentVariable("SWAYSOCK") is null)
        {
            NotChecked("drag and drop: no SWAYSOCK to ask sway where the windows are");
            return;
        }
        using var peer = DragPeer.Create(out var missing);
        if (peer is null)
        {
            NotChecked($"drag and drop with another client: {missing}");
            return;
        }
        await UntilRead(peer, () => peer.IsMapped);
        Check(peer.IsMapped, "the helper's window is shown");
        // Apart, both whole on the output: sway's rule floats the helper's at the right.
        _ = await RunTool("swaymsg", $"[title=\"{Title}\"] move position 40 60");
        await Frames(2);
        var (appRect, helperRect) = await WindowsOnScreen();
        if (appRect is not { } app || helperRect is not { } helper)
        {
            Fail($"sway knows where both windows are: the app's {appRect?.ToString() ?? "unknown"}, the helper's {helperRect?.ToString() ?? "unknown"}");
            return;
        }
        Console.WriteLine($"windows: the app's at {app}, the helper's at {helper}, the layout {_layout}");
        Check(!app.Intersects(helper), $"the windows are apart: {app} and {helper}");
        Check(helper.Width == DragPeer.Width && helper.Height == DragPeer.Height, $"the helper's window has its size: {helper}");

        Step("the pointer finds the app's window where sway has it");
        // Twice, apart enough not to be taken as one: the window already has a pointer on it (automation's mouse was
        // last there), so the seat's coming in is no enter for it, but the second is a move whatever the first was.
        PointerTo(app, new Point(29, 39));
        await Delay(TimeSpan.FromMilliseconds(300));
        _pointers.Clear();
        PointerTo(app, new Point(30, 40));
        await Until(() => _pointers.Any(p => p is { Kind: PointerEventKind.Enter or PointerEventKind.Move } && p.Position == new Point(30, 40)));
        Check(_pointers.Any(p => p is { Kind: PointerEventKind.Enter or PointerEventKind.Move } && p.Position == new Point(30, 40)),
            $"the pointer came over the window at (30, 40): {Describe(_pointers)}");

        _platform!.RegisterDataTypes(["com.example.note"]);
        try
        {
            await DragWithin(view, app);
            await DropFromAnotherClient(peer, app, helper);
            await RefusedDrop(peer, app, helper);
            await DragOut(view, peer, app, helper);
            await DragOutDroppedNowhere(view, app);
            await AutomationDrag(view);
        }
        finally
        {
            _onPointer = null;
            _dropAnswer = DropEffects.None;
        }
        peer.Dispose();
        // Clicking the helper's window gave it the keyboard: the app's window has it back for the steps after.
        _ = await RunTool("swaymsg", $"[title=\"{Title}\"] focus");
        await Until(() => _focused);
    }

    /// <summary>A drag the app starts on its window and drops there: its own object comes, and the keys held as it started narrow it.</summary>
    private async Task DragWithin(LinuxView view, Rect app)
    {
        Step("a drag within the app, Control and Shift held");
        var token = new object();
        IDragSession? session = null;
        Exception? refused = null;
        _drags.Clear();
        _pointers.Clear();
        _dropAnswer = DropEffects.Copy | DropEffects.Move | DropEffects.Link;
        _onPointer = e =>
        {
            if (e is not { Kind: PointerEventKind.Down, ChangedButton: PointerButtons.Primary }) return;
            try
            {
                session = view.StartDrag(new DragStart
                {
                    Content = new ClipboardContent { Text = "within ✓" },
                    LocalData = token,
                    Allowed = DropEffects.Copy,
                    AllowedWithin = DropEffects.Copy | DropEffects.Move | DropEffects.Link,
                    ImageBounds = new Rect(e.Position.X - 16, e.Position.Y - 16, 32, 32),
                    Image = DragImage(),
                });
            }
            catch (Exception ex)
            {
                refused = ex;
            }
        };
        PointerTo(app, new Point(60, 60));
        await Until(() => _pointers.Any(p => p.Kind is PointerEventKind.Enter or PointerEventKind.Move && p.Position == new Point(60, 60)));
        // Held before the press: wlroots keeps keys from the windows while a drag runs, so the app knows what was held as it started.
        devices.Key(KEY_LEFTCTRL, down: true);
        devices.Key(KEY_LEFTSHIFT, down: true);
        devices.Hold(KeyModifiers.Control | KeyModifiers.Shift);
        await Delay(TimeSpan.FromMilliseconds(50));
        devices.Button(BTN_LEFT, down: true);
        await Until(() => session is not null || refused is not null);
        _onPointer = null;
        Check(session is not null, $"the press started a drag: {refused?.Message}");
        await Until(() => _pointers.Any(p => p.Kind == PointerEventKind.Cancel));
        Check(_pointers.Any(p => p.Kind == PointerEventKind.Cancel), $"the press was let go as the drag started: {Describe(_pointers)}");

        PointerTo(app, new Point(200, 150));
        await Until(() => _drags.Any(d => d.Kind == DragEventKind.Over && d.Position == new Point(200, 150)));
        var over = _drags.LastOrDefault(d => d.Kind == DragEventKind.Over);
        Check(over.Position == new Point(200, 150) && ReferenceEquals(over.LocalData, token),
            $"the drag came over the window with the app's object: {Describe(_drags)}");
        Check(over.Allowed == DropEffects.Link, $"Control and Shift ask a drop within the app for a link: {over.Allowed}");
        Check((over.Formats & ClipboardFormats.Text) != 0, $"its content's kinds are seen: {over.Formats}");

        devices.Button(BTN_LEFT, down: false);
        await Until(() => _drags.Any(d => d.Kind == DragEventKind.Drop) && session!.Completion.IsCompleted);
        devices.Hold(KeyModifiers.None);
        devices.Key(KEY_LEFTSHIFT, down: false);
        devices.Key(KEY_LEFTCTRL, down: false);
        var drop = _drags.LastOrDefault(d => d.Kind == DragEventKind.Drop);
        Check(drop.Kind == DragEventKind.Drop && ReferenceEquals(drop.LocalData, token) && drop.Content?.Text == "within ✓" && drop.Position == new Point(200, 150),
            $"the drop brought its object and content, read from the app's memory: {Describe(_drags)}");
        Check(_drags[^1].Kind == DragEventKind.Drop, $"nothing came after the drop (the compositor's leave): {Describe(_drags)}");
        Check(session!.Completion is { IsCompletedSuccessfully: true, Result: DropEffects.Link },
            $"the drag ended as the drop answered, a link the compositor has no action for: {Describe(session.Completion)}");
    }

    /// <summary>Another client's drag dropped on the window: its kinds and the app's registered data, read on the drop.</summary>
    private async Task DropFromAnotherClient(DragPeer peer, Rect app, Rect helper)
    {
        Step("a drop from another client");
        var file = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"cis-drop-{Environment.ProcessId}.txt");
        File.WriteAllText(file, "dropped");
        try
        {
            _drags.Clear();
            _dropAnswer = DropEffects.Move;
            peer.DragOnPress(
            [
                ("text/plain;charset=utf-8", "dropped ✓"),
                ("text/uri-list", new Uri(file).AbsoluteUri + "\r\n"),
                ("application/x-com.example.note", "a note"),
                ("application/x-com.example.unregistered", "not asked for"),
            ], DndAction.Copy | DndAction.Move);
            PointerTo(helper, new Point(100, 75));
            await UntilRead(peer, () => peer.PointerInside);
            devices.Button(BTN_LEFT, down: true);
            await UntilRead(peer, () => peer.Dragging);
            Check(peer.Dragging, "the helper started its drag from the press");

            PointerTo(app, new Point(100, 100));
            await UntilRead(peer, () => _drags.Any(d => d.Kind == DragEventKind.Over && d.Position == new Point(100, 100)) && peer.Action != DndAction.None);
            var over = _drags.LastOrDefault(d => d.Kind == DragEventKind.Over);
            Check(over.Kind == DragEventKind.Over && over.Position == new Point(100, 100) && over.LocalData is null,
                $"the drag came over the window: {Describe(_drags)}; the helper's {Describe(peer)}");
            if (over.Kind != DragEventKind.Over)
            {
                devices.Button(BTN_LEFT, down: false);
                return;
            }
            Check(over.Allowed == (DropEffects.Copy | DropEffects.Move), $"it allows what its source does, a copy or a move: {over.Allowed}");
            Check((over.Formats & (ClipboardFormats.Text | ClipboardFormats.Files)) == (ClipboardFormats.Text | ClipboardFormats.Files),
                $"its kinds are seen before the drop: {over.Formats}");
            Check(over.DataTypes is ["com.example.note"], $"of the app's own kinds, only the registered one comes: {string.Join(", ", over.DataTypes)}");
            Check(over.Content is null, "nothing is read before the drop");
            Check(peer.Target is not null, "the window accepted a type of it");
            Check(peer.Action == DndAction.Move, $"the compositor chose the move the app answered: {peer.Action}");

            Step("the drag leaves and comes back");
            PointerTo(helper, new Point(60, 60));
            await UntilRead(peer, () => _drags.Any(d => d.Kind == DragEventKind.Leave));
            Check(_drags.Any(d => d.Kind == DragEventKind.Leave), $"the window heard the drag leave: {Describe(_drags)}");
            PointerTo(app, new Point(120, 110));
            await UntilRead(peer, () => _drags.LastOrDefault().Kind == DragEventKind.Over && _drags[^1].Position == new Point(120, 110) && peer.Action != DndAction.None);

            Step("the drop");
            devices.Button(BTN_LEFT, down: false);
            await UntilRead(peer, () => _drags.Any(d => d.Kind == DragEventKind.Drop) && peer.Finished);
            var drop = _drags.LastOrDefault(d => d.Kind == DragEventKind.Drop);
            Check(drop.Kind == DragEventKind.Drop && drop.Position == new Point(120, 110), $"the window took the drop where it was let go: {Describe(_drags)}");
            Check(drop.Content?.Text == "dropped ✓", $"the drop's text was read: \"{drop.Content?.Text}\"");
            Check(drop.Content?.Files is [var path] && path == file, $"its file was read: {string.Join(", ", drop.Content?.Files ?? [])}");
            Check(drop.Content?.Data is { Count: 1 } data && data.TryGetValue("com.example.note", out var note) && System.Text.Encoding.UTF8.GetString(note) == "a note",
                $"the registered kind of data was read, and only it: {string.Join(", ", drop.Content?.Data.Keys ?? [])}");
            Check(_drags[^1].Kind == DragEventKind.Drop, $"nothing came after the drop: {Describe(_drags)}");
            Check(peer is { DropPerformed: true, Finished: true, Cancelled: false, Action: DndAction.Move },
                $"the helper heard the drop performed and finished, as a move: {peer.Action}, cancelled {peer.Cancelled}");
        }
        finally
        {
            File.Delete(file);
        }
    }

    /// <summary>Another client's drag the window answers nothing to: let go there, it is given up and the handler never hears a drop.</summary>
    private async Task RefusedDrop(DragPeer peer, Rect app, Rect helper)
    {
        Step("a drop the window refuses");
        _drags.Clear();
        _dropAnswer = DropEffects.None;
        peer.DragOnPress([("text/plain;charset=utf-8", "refused")], DndAction.Copy);
        PointerTo(helper, new Point(100, 75));
        await UntilRead(peer, () => peer.PointerInside);
        devices.Button(BTN_LEFT, down: true);
        await UntilRead(peer, () => peer.Dragging);
        PointerTo(app, new Point(150, 150));
        await UntilRead(peer, () => _drags.Any(d => d.Kind == DragEventKind.Over));
        await Delay(TimeSpan.FromMilliseconds(100));
        peer.Dispatch();
        Check(peer.Target is null && peer.Action == DndAction.None, $"the window accepted nothing of it: {peer.Target}, {peer.Action}");
        devices.Button(BTN_LEFT, down: false);
        await UntilRead(peer, () => peer.Cancelled);
        Check(peer is { Cancelled: true, DropPerformed: false }, "the helper's drag was given up");
        Check(!_drags.Any(d => d.Kind == DragEventKind.Drop), $"the handler heard no drop: {Describe(_drags)}");
    }

    /// <summary>A drag the app starts, dropped on another client's window: it reads what the app offers, and the app hears what the drop did.</summary>
    private async Task DragOut(LinuxView view, DragPeer peer, Rect app, Rect helper)
    {
        Step("a drag out to another client");
        var session = await StartDragAt(view, app, new Point(80, 200), new DragStart
        {
            Content = new ClipboardContent { Text = "dragged out ✓" },
            Allowed = DropEffects.Copy | DropEffects.Move,
            ImageBounds = new Rect(64, 184, 32, 32),
            Image = DragImage(),
        });
        if (session is null) return;
        peer.TakeDrops("text/plain;charset=utf-8", DndAction.Copy | DndAction.Move, DndAction.Copy);
        PointerTo(helper, new Point(50, 50));
        await UntilRead(peer, () => peer.Offered.Count > 0 && peer.OfferAction != DndAction.None);
        Check(peer.Offered.Contains("text/plain;charset=utf-8") && peer.Offered.Contains("text/plain"),
            $"the drag offers its text as other clients read it: {string.Join(", ", peer.Offered)}");
        Check(peer.SourceActions == (DndAction.Copy | DndAction.Move), $"the drag allows a copy or a move: {peer.SourceActions}");
        Check(peer.OfferAction == DndAction.Copy, $"the compositor chose the copy the helper prefers: {peer.OfferAction}");
        await DragIconFollows(new Point(helper.X + 50, helper.Y + 50), new Point(16, 16));

        devices.Button(BTN_LEFT, down: false);
        await UntilRead(peer, () => peer.Received is { IsCompleted: true });
        var received = peer.Received is { IsCompletedSuccessfully: true } read ? read.Result : null;
        Check(received is not null && System.Text.Encoding.UTF8.GetString(received) == "dragged out ✓",
            $"the helper read the drag's text: \"{(received is null ? null : System.Text.Encoding.UTF8.GetString(received))}\"");
        peer.FinishDrop();
        await UntilRead(peer, () => session.Completion.IsCompleted);
        Check(session.Completion is { IsCompletedSuccessfully: true, Result: DropEffects.Copy }, $"the app heard the drop copied: {Describe(session.Completion)}");
        Check(!_drags.Any(d => d.Kind == DragEventKind.Drop), $"the app's window heard no drop of its own drag: {Describe(_drags)}");
    }

    /// <summary>
    /// The drag's image (<see cref="DragImage"/>, 32 points square, red) is on the screen where the pointer is, the
    /// pointer at <paramref name="hotspot"/> in it as where it was pressed in the start's image bounds: read back with
    /// <c>grim</c> around <paramref name="pointer"/>, on the output layout.
    /// </summary>
    private async Task DragIconFollows(Point pointer, Point hotspot)
    {
        Step("the drag's image follows the pointer");
        const int Margin = 24;
        var (x, y) = ((int)pointer.X - Margin, (int)pointer.Y - Margin);
        var file = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"cis-drag-icon-{Environment.ProcessId}.png");
        try
        {
            var (_, error) = await RunTool("grim", "-g", $"{x},{y} {2 * Margin}x{2 * Margin}", file);
            if (error is not null)
            {
                NotChecked($"the drag's image on the screen: {error}");
                return;
            }
            var shot = PngDecoder.Decode(File.ReadAllBytes(file));
            // The image's corners, from the pointer: its top left is the hotspot up and left of it.
            var (left, top) = (Margin - (int)hotspot.X, Margin - (int)hotspot.Y);
            bool Red(int px, int py) => shot.GetPixel(px, py) is var c && c.R > 0.7f && c.G < 0.35f && c.B < 0.35f;
            // Its corners away from the pointer's own image, which the compositor may draw over it below and right of the tip.
            Check(Red(left + 1, top + 1) && Red(left + 30, top + 1) && Red(left + 1, top + 30),
                $"the image is drawn with the pointer {hotspot} into it: {shot.GetPixel(left + 1, top + 1)}, {shot.GetPixel(left + 30, top + 1)}, {shot.GetPixel(left + 1, top + 30)}");
            Check(!Red(left - 2, top - 2) && !Red(left + 34, top + 1) && !Red(left + 1, top + 34),
                $"and no further: {shot.GetPixel(left - 2, top - 2)}, {shot.GetPixel(left + 34, top + 1)}, {shot.GetPixel(left + 1, top + 34)}");
        }
        finally
        {
            File.Delete(file);
        }
    }

    /// <summary>A drag the app starts and lets go where no window is: given up, which the app hears.</summary>
    private async Task DragOutDroppedNowhere(LinuxView view, Rect app)
    {
        Step("a drag out let go where no window is");
        var session = await StartDragAt(view, app, new Point(80, 200), new DragStart
        {
            Content = new ClipboardContent { Text = "nowhere" },
            ImageBounds = new Rect(64, 184, 32, 32),
        });
        if (session is null) return;
        devices.MoveTo((uint)(_layout.Width / 2), (uint)(_layout.Height - 40), (uint)_layout.Width, (uint)_layout.Height);
        await Delay(TimeSpan.FromMilliseconds(100));
        devices.Button(BTN_LEFT, down: false);
        await Until(() => session.Completion.IsCompleted);
        Check(session.Completion is { IsCompletedSuccessfully: true, Result: DropEffects.None }, $"the drag was given up: {Describe(session.Completion)}");
    }

    /// <summary>Presses the primary button at <paramref name="at"/> on the window, which starts <paramref name="drag"/>: the session, or null when it didn't start.</summary>
    private async Task<IDragSession?> StartDragAt(LinuxView view, Rect app, Point at, DragStart drag)
    {
        IDragSession? session = null;
        Exception? refused = null;
        _drags.Clear();
        _pointers.Clear();
        _onPointer = e =>
        {
            if (e is not { Kind: PointerEventKind.Down, ChangedButton: PointerButtons.Primary }) return;
            try
            {
                session = view.StartDrag(drag);
            }
            catch (Exception ex)
            {
                refused = ex;
            }
        };
        PointerTo(app, at);
        await Until(() => _pointers.Any(p => p.Kind is PointerEventKind.Enter or PointerEventKind.Move && p.Position == at));
        devices.Button(BTN_LEFT, down: true);
        await Until(() => session is not null || refused is not null);
        _onPointer = null;
        Check(session is not null, $"the press started a drag: {refused?.Message}");
        if (session is null) devices.Button(BTN_LEFT, down: false);
        return session;
    }

    /// <summary>A drag started from automation's mouse: it follows the mouse within the app, as on the Headless platform, and Escape gives it up.</summary>
    private async Task AutomationDrag(LinuxView view)
    {
        Step("automation drags within the app");
        var token = new object();
        IDragSession? session = null;
        _drags.Clear();
        _dropAnswer = DropEffects.Copy | DropEffects.Move;
        _onPointer = e =>
        {
            if (e is { Kind: PointerEventKind.Down, ChangedButton: PointerButtons.Primary })
            {
                session = view.StartDrag(new DragStart
                {
                    LocalData = token,
                    Allowed = DropEffects.None,
                    AllowedWithin = DropEffects.Move,
                    ImageBounds = new Rect(e.Position.X - 8, e.Position.Y - 8, 16, 16),
                });
            }
        };
        view.SendMouse(PointerEventKind.Down, new Point(50, 60), PointerButtons.Primary, KeyModifiers.None, 1);
        _onPointer = null;
        Check(session is not null, "automation's press started a drag");
        if (session is null) return;
        view.SendMouse(PointerEventKind.Move, new Point(150, 120), PointerButtons.Primary, KeyModifiers.None, 0);
        var over = _drags.LastOrDefault();
        Check(over is { Kind: DragEventKind.Over, Allowed: DropEffects.Move } && over.Position == new Point(150, 120) && ReferenceEquals(over.LocalData, token),
            $"the drag followed automation's mouse over the window: {Describe(_drags)}");
        view.SendMouse(PointerEventKind.Up, new Point(150, 120), PointerButtons.Primary, KeyModifiers.None, 1);
        Check(_drags.LastOrDefault() is { Kind: DragEventKind.Drop } drop && ReferenceEquals(drop.LocalData, token), $"the release dropped it: {Describe(_drags)}");
        await Until(() => session.Completion.IsCompleted);
        Check(session.Completion is { IsCompletedSuccessfully: true, Result: DropEffects.Move }, $"the drag ended as the drop answered: {Describe(session.Completion)}");

        Step("Escape gives automation's drag up");
        session = null;
        _drags.Clear();
        _onPointer = e =>
        {
            if (e is { Kind: PointerEventKind.Down, ChangedButton: PointerButtons.Primary })
                session = view.StartDrag(new DragStart { LocalData = token, Allowed = DropEffects.None, ImageBounds = new Rect(0, 0, 16, 16) });
        };
        view.SendMouse(PointerEventKind.Down, new Point(50, 60), PointerButtons.Primary, KeyModifiers.None, 1);
        _onPointer = null;
        if (session is null)
        {
            Fail("automation's second press started no drag");
            return;
        }
        view.SendMouse(PointerEventKind.Move, new Point(120, 90), PointerButtons.Primary, KeyModifiers.None, 0);
        _ = view.SendKey(KeyEventKind.Down, Key.Escape, KeyModifiers.None);
        _ = view.SendKey(KeyEventKind.Up, Key.Escape, KeyModifiers.None);
        view.SendMouse(PointerEventKind.Up, new Point(120, 90), PointerButtons.Primary, KeyModifiers.None, 1);
        await Until(() => session.Completion.IsCompleted);
        Check(session.Completion is { IsCompletedSuccessfully: true, Result: DropEffects.None }, $"Escape gave the drag up: {Describe(session.Completion)}");
        Check(!_drags.Any(d => d.Kind == DragEventKind.Drop) && _drags.LastOrDefault().Kind == DragEventKind.Leave,
            $"the window heard it leave and no drop: {Describe(_drags)}");
    }

    // ---- helpers ---------------------------------------------------------------------------------------------

    /// <summary>Moves the pointer to <paramref name="at"/> in a window whose content is at <paramref name="window"/> on the output layout.</summary>
    private void PointerTo(Rect window, Point at) =>
        devices.MoveTo((uint)(window.X + at.X), (uint)(window.Y + at.Y), (uint)_layout.Width, (uint)_layout.Height);

    /// <summary>Where sway has the app's window's content and the helper's, on the output layout (<see cref="_layout"/>, which this sets).</summary>
    private async Task<(Rect? App, Rect? Helper)> WindowsOnScreen()
    {
        var (json, error) = await RunTool("swaymsg", "-t", "get_tree", "-r");
        if (error is not null)
        {
            Fail($"swaymsg can't say where the windows are: {error}");
            return (null, null);
        }
        using var tree = JsonDocument.Parse(json);
        _layout = RectOf(tree.RootElement.GetProperty("rect"));
        return (Find(tree.RootElement, Title), Find(tree.RootElement, DragPeer.Title));

        static Rect? Find(JsonElement node, string name)
        {
            // A view's rect is its container's, with its border and title; its window_rect is its content's within that.
            if (node.TryGetProperty("name", out var named) && named.ValueKind == JsonValueKind.String && named.GetString() == name
                && node.TryGetProperty("window_rect", out var window))
            {
                var container = RectOf(node.GetProperty("rect"));
                var content = RectOf(window);
                return new Rect(container.X + content.X, container.Y + content.Y, content.Width, content.Height);
            }
            foreach (var children in (ReadOnlySpan<string>)["nodes", "floating_nodes"])
            {
                if (!node.TryGetProperty(children, out var list)) continue;
                foreach (var child in list.EnumerateArray())
                {
                    if (Find(child, name) is { } found) return found;
                }
            }
            return null;
        }

        static Rect RectOf(JsonElement rect) =>
            new(rect.GetProperty("x").GetInt32(), rect.GetProperty("y").GetInt32(), rect.GetProperty("width").GetInt32(), rect.GetProperty("height").GetInt32());
    }

    /// <summary>Waits as <see cref="Until"/> does, the helper reading what the compositor sends meanwhile.</summary>
    private Task UntilRead(DragPeer peer, Func<bool> condition) => Until(() =>
    {
        peer.Dispatch();
        return condition();
    });

    private static Bitmap DragImage()
    {
        var pixels = new byte[32 * 32 * 4];
        for (var i = 0; i < pixels.Length; i += 4) (pixels[i], pixels[i + 1], pixels[i + 2], pixels[i + 3]) = (200, 60, 60, 255);
        return new Bitmap(32, 32, pixels);
    }

    private static string Describe(List<DragEvent> drags) =>
        drags.Count == 0 ? "none" : string.Join(", ", drags.Select(d => $"{d.Kind} ({d.Position.X}, {d.Position.Y}) {d.Allowed} {d.Formats}{(d.LocalData is null ? "" : " local")}"));

    private static string Describe(DragPeer peer) =>
        $"drag {(peer.Dragging ? "started" : "not started")}, target {peer.Target ?? "none"}, action {peer.Action}, dropped {peer.DropPerformed}, finished {peer.Finished}, cancelled {peer.Cancelled}";

    private static string Describe(Task<DropEffects> completion) =>
        completion.IsCompletedSuccessfully ? completion.Result.ToString() : completion.IsCompleted ? $"failed: {completion.Exception?.GetBaseException().Message}" : "not ended";
}

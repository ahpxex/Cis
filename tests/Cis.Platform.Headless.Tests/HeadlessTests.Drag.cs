using Cis.Graphics;
using Cis.Testing;

namespace Cis.Platform.Headless.Tests;

/// <summary>
/// Drags onto a view (<see cref="IViewHandler.OnDrag"/>), with the headless view standing in for the app dragging them,
/// and drags the app starts (<see cref="IPlatformView.StartDrag"/>), which the test moves as the user would.
/// </summary>
public partial class HeadlessTests
{
    [Fact]
    public void A_drag_moves_over_the_view_with_no_files_and_hands_them_over_when_dropped()
    {
        var (_, view, handler) = Open();
        var drag = view.DragFiles([TestPaths.Rooted("/tmp/Emma.epub"), TestPaths.Rooted("/tmp/notes 中文.txt")], DropEffects.Copy | DropEffects.Move);
        Assert.Empty(handler.Drags);

        handler.DropAnswer = DropEffects.Copy;
        Assert.Equal(DropEffects.Copy, drag.MoveTo(new Point(10, 20), KeyModifiers.Alt));
        var over = Assert.Single(handler.Drags);
        Assert.Equal((DragEventKind.Over, new Point(10, 20), DropEffects.Copy | DropEffects.Move, KeyModifiers.Alt), (over.Kind, over.Position, over.Allowed, over.Modifiers));
        Assert.Empty(over.Files);

        Assert.Equal(DropEffects.Copy, drag.Drop());
        var drop = handler.Drags[^1];
        Assert.Equal((DragEventKind.Drop, new Point(10, 20)), (drop.Kind, drop.Position));
        Assert.Equal([TestPaths.Rooted("/tmp/Emma.epub"), TestPaths.Rooted("/tmp/notes 中文.txt")], drop.Files.Select(file => file.Path));
        Assert.True(drag.IsOver);
        Assert.Throws<InvalidOperationException>(() => drag.MoveTo(new Point(1, 1)));
    }

    [Fact]
    public void A_drag_that_leaves_says_so_where_it_was_and_one_never_over_the_view_tells_nothing()
    {
        var (_, view, handler) = Open();
        var drag = view.DragFiles([TestPaths.Rooted("/tmp/Emma.epub")]);
        drag.MoveTo(new Point(30, 40));
        drag.Leave();
        Assert.Equal([DragEventKind.Over, DragEventKind.Leave], handler.Drags.Select(e => e.Kind));
        Assert.Equal(new Point(30, 40), handler.Drags[^1].Position);

        handler.Drags.Clear();
        view.DragFiles([TestPaths.Rooted("/tmp/Emma.epub")]).Leave();
        Assert.Empty(handler.Drags);
        // Dropped before it is over the view: not something a system does.
        Assert.Throws<InvalidOperationException>(() => view.DragFiles([TestPaths.Rooted("/tmp/Emma.epub")]).Drop());
    }

    [Fact]
    public void A_drag_refuses_answers_the_source_doesnt_allow_paths_that_arent_full_and_input_while_a_dialog_is_up()
    {
        var (_, view, handler) = Open();
        handler.DropAnswer = DropEffects.Move;
        Assert.Throws<InvalidOperationException>(() => view.DragFiles([TestPaths.Rooted("/tmp/Emma.epub")], DropEffects.Copy).MoveTo(new Point(5, 5)));
        handler.DropAnswer = DropEffects.Copy | DropEffects.Link;
        Assert.Throws<InvalidOperationException>(() => view.DragFiles([TestPaths.Rooted("/tmp/Emma.epub")]).MoveTo(new Point(5, 5)));
        Assert.Throws<ArgumentException>(() => view.DragFiles(["Emma.epub"]));
        Assert.Throws<ArgumentException>(() => view.DragFiles([]));

        handler.DropAnswer = DropEffects.Copy;
        _ = view.OpenFilesAsync(new OpenFileOptions());
        Assert.Throws<InvalidOperationException>(() => view.DragFiles([TestPaths.Rooted("/tmp/Emma.epub")]).MoveTo(new Point(5, 5)));
        view.CancelDialog();
    }

    [Fact]
    public void A_drag_of_text_and_the_apps_own_kind_tells_its_kinds_as_it_moves_and_its_content_once_dropped()
    {
        var (platform, view, handler) = Open();
        platform.RegisterDataTypes(["com.example.todo.reminder"]);
        handler.DropAnswer = DropEffects.Copy;
        var drag = view.DragContent(new ClipboardContent
        {
            Text = "Milk",
            Html = "<b>Milk</b>",
            Data = new Dictionary<string, byte[]> { ["com.example.todo.reminder"] = [1], ["com.example.todo.secret"] = [2] },
        });
        drag.MoveTo(new Point(4, 5));
        var over = Assert.Single(handler.Drags);
        Assert.Equal(ClipboardFormats.Text | ClipboardFormats.Html, over.Formats);
        // The kind the app didn't register doesn't come, as the system leaves it out.
        Assert.Equal(["com.example.todo.reminder"], over.DataTypes);
        Assert.True(over.HasData("com.example.todo.reminder"));
        Assert.False(over.HasData("com.example.todo.secret"));
        Assert.Null(over.Content);
        Assert.Null(over.LocalData);
        Assert.Empty(over.Files);

        drag.Drop();
        var content = handler.Drags[^1].Content!;
        Assert.Equal(("Milk", "<b>Milk</b>"), (content.Text, content.Html));
        Assert.Equal(["com.example.todo.reminder"], content.Data.Keys);

        // One that carries only kinds the app didn't register never comes to the view.
        handler.Drags.Clear();
        var hidden = view.DragContent(new ClipboardContent { Data = new Dictionary<string, byte[]> { ["com.example.other.thing"] = [1] } });
        Assert.Equal(DropEffects.None, hidden.MoveTo(new Point(1, 1)));
        Assert.Equal(DropEffects.None, hidden.Drop());
        Assert.Empty(handler.Drags);
        Assert.Throws<ArgumentException>(() => platform.RegisterDataTypes(["public.text"]));
    }

    private static DragStart Reminder(object? local = null) => new()
    {
        Content = new ClipboardContent { Text = "Milk" },
        LocalData = local,
        ImageBounds = new Rect(0, 0, 10, 4),
    };

    private static PointerEvent Mouse(PointerEventKind kind, Point at, PointerButtons buttons, PointerButtons changed = PointerButtons.None) =>
        new(kind, PointerType.Mouse, 1, at, buttons, changed, KeyModifiers.None, 0, TimeSpan.Zero, kind is PointerEventKind.Down or PointerEventKind.Up ? 1 : 0);

    [Fact]
    public async Task A_drag_the_app_starts_takes_the_pointer_follows_the_mouse_over_its_views_and_completes_with_the_drop()
    {
        var (platform, view, handler) = Open();
        var other = new RecordingHandler();
        var second = (HeadlessView)platform.CreateView(new ViewOptions { Title = "second", Size = new Size(20, 10) }, other);
        var reminder = new object();
        IDragSession? session = null;
        handler.DuringPointer = e =>
        {
            if (e.Kind == PointerEventKind.Move && session is null) session = view.StartDrag(Reminder(reminder));
        };

        view.SendPointer(Mouse(PointerEventKind.Down, new Point(2, 2), PointerButtons.Primary, PointerButtons.Primary));
        view.SendPointer(Mouse(PointerEventKind.Move, new Point(6, 2), PointerButtons.Primary));
        Assert.NotNull(session);
        Assert.Same(session, platform.DragSession);
        // The system has the pointer now: the handler hears it is gone, and no more of it.
        Assert.Equal([PointerEventKind.Down, PointerEventKind.Move, PointerEventKind.Cancel], handler.Pointers.Select(e => e.Kind));
        Assert.Equal(PointerButtons.None, handler.Pointers[^1].Buttons);

        handler.DropAnswer = DropEffects.Move;
        view.SendPointer(Mouse(PointerEventKind.Move, new Point(8, 3), PointerButtons.Primary));
        Assert.Equal(3, handler.Pointers.Count);
        var over = Assert.Single(handler.Drags);
        Assert.Equal((DragEventKind.Over, new Point(8, 3), DropEffects.Copy | DropEffects.Move), (over.Kind, over.Position, over.Allowed));
        Assert.Same(reminder, over.LocalData);
        Assert.Equal(ClipboardFormats.Text, over.Formats);

        // Over another of the app's views: the first hears it left.
        other.DropAnswer = DropEffects.Copy;
        Assert.Equal(DropEffects.Copy, platform.DragSession!.MoveTo(second, new Point(3, 3)));
        Assert.Equal(DragEventKind.Leave, handler.Drags[^1].Kind);
        Assert.Same(reminder, Assert.Single(other.Drags).LocalData);

        // Back over the first and released there: dropped, the content and the object with it.
        view.SendPointer(Mouse(PointerEventKind.Move, new Point(9, 3), PointerButtons.Primary));
        Assert.Equal(DragEventKind.Leave, other.Drags[^1].Kind);
        view.SendPointer(Mouse(PointerEventKind.Up, new Point(9, 3), PointerButtons.None, PointerButtons.Primary));
        var drop = handler.Drags[^1];
        Assert.Equal((DragEventKind.Drop, "Milk"), (drop.Kind, drop.Content!.Text));
        Assert.Same(reminder, drop.LocalData);
        Assert.True(platform.DragSession.IsEnded);
        Assert.False(session!.Completion.IsCompleted); // told in posted work, not from inside the drop
        platform.RunPending();
        Assert.Equal(DropEffects.Move, await session.Completion);

        // The mouse is the view's again.
        view.SendPointer(Mouse(PointerEventKind.Move, new Point(1, 1), PointerButtons.None));
        Assert.Equal(PointerEventKind.Move, handler.Pointers[^1].Kind);
    }

    [Fact]
    public async Task A_drag_out_of_the_app_completes_with_what_the_other_app_did_or_nothing_when_given_up()
    {
        var (platform, view, handler) = Open();
        IDragSession? session = null;
        handler.DuringPointer = e =>
        {
            if (e.Kind == PointerEventKind.Down) session = view.StartDrag(Reminder() with { Image = Bitmap.FromStraightRgba(1, 1, [0, 0, 0, 255]) });
        };
        view.SendPointer(Mouse(PointerEventKind.Down, new Point(2, 2), PointerButtons.Primary, PointerButtons.Primary));
        var drag = platform.DragSession!;
        var image = Bitmap.FromStraightRgba(1, 1, [255, 0, 0, 255]);
        session!.SetImage(image);
        Assert.Same(image, drag.Image);

        // The drag allows only a copy outside the app (the default): another app can't move it.
        Assert.Throws<ArgumentException>(() => drag.DropElsewhere(DropEffects.Move));
        Assert.Throws<ArgumentException>(() => drag.DropElsewhere(DropEffects.Copy | DropEffects.Move));
        drag.DropElsewhere(DropEffects.Copy);
        platform.RunPending();
        Assert.Equal(DropEffects.Copy, await session!.Completion);
        Assert.Throws<InvalidOperationException>(drag.Cancel);

        // Released over none of the app's views: given up.
        session = null;
        handler.Pointers.Clear();
        view.SendPointer(Mouse(PointerEventKind.Down, new Point(2, 2), PointerButtons.Primary, PointerButtons.Primary));
        view.SendPointer(Mouse(PointerEventKind.Up, new Point(2, 2), PointerButtons.None, PointerButtons.Primary));
        Assert.Equal([PointerEventKind.Down, PointerEventKind.Cancel], handler.Pointers.Select(e => e.Kind));
        platform.RunPending();
        Assert.Equal(DropEffects.None, await session!.Completion);
    }

    [Fact]
    public async Task Escape_gives_up_a_drag_the_app_started_and_goes_no_further()
    {
        var (platform, view, handler) = Open();
        IDragSession? session = null;
        handler.DuringPointer = e =>
        {
            if (e.Kind == PointerEventKind.Down) session = view.StartDrag(Reminder());
        };
        view.SetFocus(true);
        handler.DropAnswer = DropEffects.Copy;
        view.SendPointer(Mouse(PointerEventKind.Down, new Point(2, 2), PointerButtons.Primary, PointerButtons.Primary));
        view.SendPointer(Mouse(PointerEventKind.Move, new Point(8, 3), PointerButtons.Primary));
        Assert.Equal(DragEventKind.Over, handler.Drags[^1].Kind);
        var calls = handler.Calls.Count;

        Assert.True(view.SendKey(new KeyEvent(KeyEventKind.Down, Key.Escape, Key.Escape, KeyModifiers.None, false, TimeSpan.Zero)));
        Assert.Equal(DragEventKind.Leave, handler.Drags[^1].Kind);
        Assert.DoesNotContain(handler.Calls.Skip(calls), call => call.StartsWith("key", StringComparison.Ordinal));
        Assert.True(platform.DragSession!.IsEnded);
        platform.RunPending();
        Assert.Equal(DropEffects.None, await session!.Completion);
    }

    [Fact]
    public void A_drag_starts_only_while_the_primary_button_pressed_on_the_view_is_held_and_one_at_a_time()
    {
        var (platform, view, handler) = Open();
        Assert.True(view.SupportsDragOut);
        Assert.Throws<InvalidOperationException>(() => view.StartDrag(Reminder()));
        Exception? during = null;
        handler.DuringPointer = e =>
        {
            during = Record.Exception(() => view.StartDrag(Reminder()));
        };
        view.SendPointer(Mouse(PointerEventKind.Move, new Point(2, 2), PointerButtons.None));
        Assert.IsType<InvalidOperationException>(during);

        // What a drag carries is checked: something, and an image with an area.
        handler.DuringPointer = e => during = Record.Exception(() => view.StartDrag(new DragStart { ImageBounds = new Rect(0, 0, 1, 1) }));
        view.SendPointer(Mouse(PointerEventKind.Down, new Point(2, 2), PointerButtons.Primary, PointerButtons.Primary));
        Assert.IsType<ArgumentException>(during);
        handler.DuringPointer = e => during = Record.Exception(() => view.StartDrag(Reminder() with { ImageBounds = default }));
        view.SendPointer(Mouse(PointerEventKind.Move, new Point(3, 2), PointerButtons.Primary));
        Assert.IsType<ArgumentException>(during);
        // An object of the app's alone stays within it.
        handler.DuringPointer = e => during = Record.Exception(() => view.StartDrag(new DragStart { LocalData = 1, ImageBounds = new Rect(0, 0, 1, 1) }));
        view.SendPointer(Mouse(PointerEventKind.Move, new Point(4, 2), PointerButtons.Primary));
        Assert.IsType<ArgumentException>(during);
        handler.DuringPointer = e => during = Record.Exception(() =>
        {
            view.StartDrag(new DragStart { LocalData = 1, Allowed = DropEffects.None, ImageBounds = new Rect(0, 0, 1, 1) });
            view.StartDrag(Reminder());
        });
        view.SendPointer(Mouse(PointerEventKind.Move, new Point(5, 2), PointerButtons.Primary));
        Assert.IsType<InvalidOperationException>(during);
        Assert.NotNull(platform.DragSession);

        var (_, without, other) = Open(new HeadlessOptions { SupportsDragOut = false });
        Assert.False(without.SupportsDragOut);
        other.DuringPointer = e => during = Record.Exception(() => without.StartDrag(Reminder()));
        without.SendPointer(Mouse(PointerEventKind.Down, new Point(2, 2), PointerButtons.Primary, PointerButtons.Primary));
        Assert.IsType<InvalidOperationException>(during);
    }
}

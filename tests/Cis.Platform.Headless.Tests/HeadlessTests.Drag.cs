namespace Cis.Platform.Headless.Tests;

/// <summary>Files dragged onto a view (<see cref="IViewHandler.OnDrag"/>), with the headless view standing in for the app dragging them.</summary>
public partial class HeadlessTests
{
    [Fact]
    public void A_drag_moves_over_the_view_with_no_files_and_hands_them_over_when_dropped()
    {
        var (_, view, handler) = Open();
        var drag = view.DragFiles(["/tmp/Emma.epub", "/tmp/notes 中文.txt"], DropEffects.Copy | DropEffects.Move);
        Assert.Empty(handler.Drags);

        handler.DropAnswer = DropEffects.Copy;
        Assert.Equal(DropEffects.Copy, drag.MoveTo(new Point(10, 20), KeyModifiers.Alt));
        var over = Assert.Single(handler.Drags);
        Assert.Equal((DragEventKind.Over, new Point(10, 20), DropEffects.Copy | DropEffects.Move, KeyModifiers.Alt), (over.Kind, over.Position, over.Allowed, over.Modifiers));
        Assert.Empty(over.Files);

        Assert.Equal(DropEffects.Copy, drag.Drop());
        var drop = handler.Drags[^1];
        Assert.Equal((DragEventKind.Drop, new Point(10, 20)), (drop.Kind, drop.Position));
        Assert.Equal(["/tmp/Emma.epub", "/tmp/notes 中文.txt"], drop.Files.Select(file => file.Path));
        Assert.True(drag.IsOver);
        Assert.Throws<InvalidOperationException>(() => drag.MoveTo(new Point(1, 1)));
    }

    [Fact]
    public void A_drag_that_leaves_says_so_where_it_was_and_one_never_over_the_view_tells_nothing()
    {
        var (_, view, handler) = Open();
        var drag = view.DragFiles(["/tmp/Emma.epub"]);
        drag.MoveTo(new Point(30, 40));
        drag.Leave();
        Assert.Equal([DragEventKind.Over, DragEventKind.Leave], handler.Drags.Select(e => e.Kind));
        Assert.Equal(new Point(30, 40), handler.Drags[^1].Position);

        handler.Drags.Clear();
        view.DragFiles(["/tmp/Emma.epub"]).Leave();
        Assert.Empty(handler.Drags);
        // Dropped before it is over the view: not something a system does.
        Assert.Throws<InvalidOperationException>(() => view.DragFiles(["/tmp/Emma.epub"]).Drop());
    }

    [Fact]
    public void A_drag_refuses_answers_the_source_doesnt_allow_paths_that_arent_full_and_input_while_a_dialog_is_up()
    {
        var (_, view, handler) = Open();
        handler.DropAnswer = DropEffects.Move;
        Assert.Throws<InvalidOperationException>(() => view.DragFiles(["/tmp/Emma.epub"], DropEffects.Copy).MoveTo(new Point(5, 5)));
        handler.DropAnswer = DropEffects.Copy | DropEffects.Link;
        Assert.Throws<InvalidOperationException>(() => view.DragFiles(["/tmp/Emma.epub"]).MoveTo(new Point(5, 5)));
        Assert.Throws<ArgumentException>(() => view.DragFiles(["Emma.epub"]));
        Assert.Throws<ArgumentException>(() => view.DragFiles([]));

        handler.DropAnswer = DropEffects.Copy;
        _ = view.OpenFilesAsync(new OpenFileOptions());
        Assert.Throws<InvalidOperationException>(() => view.DragFiles(["/tmp/Emma.epub"]).MoveTo(new Point(5, 5)));
        view.CancelDialog();
    }
}

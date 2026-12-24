namespace Cis.Platform.Headless.Tests;

public partial class HeadlessTests
{
    private static readonly PrintRequest s_print = new()
    {
        Document = "%PDF-1.7\n%%EOF\n"u8.ToArray(),
        Title = "Groceries",
        Orientation = PrintOrientation.Portrait,
    };

    [Fact]
    public void The_print_panel_is_one_of_the_views_dialogs_and_answers_printed_or_cancelled()
    {
        var platform = new HeadlessPlatform();
        platform.Launch(new RecordingApplication());
        var view = platform.Views[0];
        view.SetFocus(true);
        Assert.True(view.SupportsPrinting);

        var printed = view.PrintAsync(s_print);
        Assert.Same(s_print, view.PrintRequest);
        Assert.True(view.IsDialogUp);
        Assert.False(view.IsFocused);
        Assert.Throws<InvalidOperationException>(() => { _ = view.PrintAsync(s_print); });
        Assert.Throws<InvalidOperationException>(() => { _ = view.SaveFileAsync(new SaveFileOptions()); });
        Assert.Throws<InvalidOperationException>(() => view.AnswerAlert(0));
        view.AnswerPrint();
        Assert.Null(view.PrintRequest);
        Assert.True(view.IsFocused);
        // Posted, as on a real backend.
        Assert.False(printed.IsCompleted);
        platform.RunPending();
        Assert.Equal(PrintResult.Printed, Completed(printed));

        var cancelled = view.PrintAsync(s_print);
        view.CancelPrint();
        platform.RunPending();
        Assert.Equal(PrintResult.Cancelled, Completed(cancelled));

        // Escape (CancelDialog) cancels it as any dialog; a failure says why.
        var escaped = view.PrintAsync(s_print);
        view.CancelDialog();
        var failed = view.PrintAsync(s_print);
        view.FailPrint("The printer is out of paper.");
        platform.RunPending();
        Assert.Equal(PrintResult.Cancelled, Completed(escaped));
        Assert.Equal(PrintResult.Failed("The printer is out of paper."), Completed(failed));

        // Answering a panel that isn't up, or another dialog, is refused.
        Assert.Throws<InvalidOperationException>(view.AnswerPrint);
        _ = view.OpenFoldersAsync(new OpenFolderOptions());
        var refused = Assert.Throws<InvalidOperationException>(view.CancelPrint);
        Assert.Contains("folder dialog", refused.Message, StringComparison.Ordinal);
        view.CancelDialog();

        // The view closing with the panel up cancels it.
        var closed = view.PrintAsync(s_print);
        view.Dispose();
        platform.RunPending();
        Assert.Equal(PrintResult.Cancelled, Completed(closed));
        Assert.Throws<ObjectDisposedException>(() => { _ = view.PrintAsync(s_print); });
    }

    [Fact]
    public void Only_a_PDF_is_printed()
    {
        var platform = new HeadlessPlatform();
        platform.Launch(new RecordingApplication());
        var view = platform.Views[0];
        Assert.Throws<ArgumentException>(() => { _ = view.PrintAsync(new PrintRequest { Document = Array.Empty<byte>() }); });
        Assert.Throws<ArgumentException>(() => { _ = view.PrintAsync(new PrintRequest { Document = "<html>"u8.ToArray() }); });
        Assert.False(view.IsDialogUp);
    }

    [Fact]
    public void Where_the_system_cant_print_a_print_fails_without_a_panel()
    {
        var platform = new HeadlessPlatform(new HeadlessOptions { SupportsPrinting = false });
        platform.Launch(new RecordingApplication());
        var view = platform.Views[0];
        Assert.False(view.SupportsPrinting);
        var result = view.PrintAsync(s_print);
        Assert.False(view.IsDialogUp);
        Assert.Null(view.PrintRequest);
        platform.RunPending();
        Assert.Equal(PrintOutcome.Failed, Completed(result).Outcome);
        Assert.NotNull(Completed(result).Reason);
    }
}

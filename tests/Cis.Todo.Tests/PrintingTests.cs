using Cis.Platform;
using Cis.Testing;
using Cis.UI;

namespace Cis.Todo.Tests;

/// <summary>What the window shows, saved as a PDF and printed, through the dialogs and the panel Headless plays.</summary>
public sealed class PrintingTests
{
    [Fact]
    public void The_list_shown_is_saved_as_a_pdf_where_the_user_names_and_the_window_says_so_and_can_show_it()
    {
        var folder = Path.Combine(Path.GetTempPath(), $"cis-todo-{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        try
        {
            using var ui = new TodoHarness();
            var window = ui.App.MainWindow!;
            ui.ShowList("Groceries");
            ui.Click("Show Completed", AccessibilityRole.Button);
            ui.Platform.MenuBar!.Find("File", "Export as PDF…")!.Choose();
            var request = ui.View.SaveFileRequest;
            Assert.NotNull(request);
            Assert.Equal("Groceries.pdf", request.SuggestedName);
            Assert.Equal(["pdf"], Assert.Single(request.FileTypes).Extensions);

            var path = Path.Combine(folder, "Shopping.pdf");
            ui.View.AnswerSaveFile(path);
            ui.Session.WaitUntil(() => window.Toasts.Count > 0);
            var toast = Assert.Single(window.Toasts);
            Assert.Equal(NoticeStyle.Success, toast.Style);
            Assert.Equal("Saved “Groceries” as “Shopping.pdf”.", toast.Message);
            Assert.Equal([path], Directory.GetFiles(folder));

            // The list as it is shown: its title, its reminders in order (the done ones too, as they are shown), their
            // notes, and the foot of the page.
            var page = Assert.Single(PdfStructure.Read(File.ReadAllBytes(path)).PageTexts());
            Assert.Equal(
            [
                "Groceries", "Oat milk", "Eggs", "Sourdough loaf", "Lemons", "Three, for the tart.", "Coffee beans", "Olive oil",
                "Groceries · Page 1 of 1",
            ], page.Split('\n'));

            ui.Click("Show in File Explorer", AccessibilityRole.Button);
            Assert.Equal([path], ui.Platform.RevealedFiles);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void Print_shows_the_panel_with_the_list_shown_and_nothing_more_happens_however_the_user_answers()
    {
        using var ui = new TodoHarness();
        var window = ui.App.MainWindow!;
        var print = ui.Platform.MenuBar!.Find("File", "Print…")!;
        Assert.True(print.IsEnabled);

        Assert.True(ui.Press(Key.P, ui.Shortcut));
        ui.Session.WaitUntil(() => ui.View.PrintRequest is not null);
        var request = ui.View.PrintRequest!;
        Assert.Equal("Today", request.Title);
        var text = string.Join('\n', PdfStructure.Read(request.Document.ToArray()).PageTexts());
        // What is due today and before, with the marks of its priority, when it is due, its list, and its notes.
        Assert.StartsWith("Today\n", text, StringComparison.Ordinal);
        Assert.Contains("!!! Renew passport\nMon, Dec 7 · Reminders\nPhotos are in the top drawer; the form wants the old passport too.", text, StringComparison.Ordinal);
        Assert.Contains("Call the dentist about the cleaning\nToday · Flagged · Reminders", text, StringComparison.Ordinal);
        Assert.Contains("!! Review the layout pull request\nToday · Flagged · Work", text, StringComparison.Ordinal);
        Assert.Contains("Water the plants\nToday · Home", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Oat milk", text, StringComparison.Ordinal);
        ui.View.CancelPrint();
        ui.Frames();

        print.Choose();
        ui.Session.WaitUntil(() => ui.View.PrintRequest is not null);
        ui.View.AnswerPrint();
        ui.Frames();
        Assert.Empty(window.Toasts);
    }

    [Fact]
    public void A_long_list_is_paginated_between_reminders_every_page_saying_which_it_is()
    {
        var store = TodoHarness.NewStore();
        var list = store.AddList("Chores", ListColor.Blue);
        for (var i = 1; i <= 60; i++) store.AddReminder(list, $"Chore {i}").Notes.Value = i % 3 == 0 ? $"Note for chore {i}" : "";
        using var ui = new TodoHarness(store);
        ui.ShowList("Chores");
        var window = ui.App.MainWindow!;

        using var stream = new MemoryStream();
        Task? export = null;
        window.Dispatcher.Post(() => export = window.ExportPdfAsync(stream, PrintedList.Document(ui.App.View!, PaperSizes.A4)));
        ui.Session.WaitUntil(() => export is { IsCompleted: true });
        Assert.True(export!.IsCompletedSuccessfully);

        var pages = PdfStructure.Read(stream.ToArray()).PageTexts();
        Assert.True(pages.Count > 1, $"60 reminders take more than a page: {pages.Count}");
        var lines = new List<string>();
        for (var i = 0; i < pages.Count; i++)
        {
            var page = pages[i].Split('\n');
            Assert.Equal($"Chores · Page {i + 1} of {pages.Count}", page[^1]);
            lines.AddRange(page[..^1]);
        }
        // Every reminder once, in order, its note with it: none cut between pages.
        var expected = new List<string> { "Chores" };
        for (var i = 1; i <= 60; i++)
        {
            expected.Add($"Chore {i}");
            if (i % 3 == 0) expected.Add($"Note for chore {i}");
        }
        Assert.Equal(expected, lines);
        foreach (var page in pages.Skip(1)) Assert.StartsWith("Chore ", page, StringComparison.Ordinal);
    }

    [Fact]
    public void Where_the_system_cant_print_printing_says_so_and_saving_a_pdf_still_works()
    {
        using var ui = new TodoHarness(supportsPrinting: false);
        var window = ui.App.MainWindow!;
        Assert.True(ui.Press(Key.P, ui.Shortcut));
        ui.Session.WaitUntil(() => window.Toasts.Count > 0);
        var toast = Assert.Single(window.Toasts);
        Assert.Equal(NoticeStyle.Error, toast.Style);
        Assert.Equal("Couldn't print “Today”. This system can't print.", toast.Message);
        Assert.Null(ui.View.PrintRequest);
        Assert.True(ui.Platform.MenuBar!.Find("File", "Export as PDF…")!.IsEnabled);
    }
}

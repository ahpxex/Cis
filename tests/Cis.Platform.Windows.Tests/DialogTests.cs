namespace Cis.Platform.Windows.Tests;

/// <summary>
/// What the system's dialogs are given, decided before any is shown: the message box's buttons (which one Return
/// presses, the ids the dialog answers) and the kinds of file the file dialogs offer.
/// </summary>
public sealed class DialogTests
{
    private static AlertButton Plain(string text) => new(text);

    private static AlertButton Destructive(string text) => new(text) { IsDestructive = true };

    private static AlertButton Cancel(string text) => new(text) { IsCancel = true };

    [Fact]
    public void Return_presses_the_first_button_unless_it_destroys_something()
    {
        Assert.Equal(0, WinAlert.DefaultButton([Plain("Save"), Cancel("Cancel")]));
        Assert.Equal(0, WinAlert.DefaultButton([Plain("OK")]));
        // A destructive first button gives Return to the cancel button, wherever it is.
        Assert.Equal(2, WinAlert.DefaultButton([Destructive("Delete"), Plain("Keep"), Cancel("Cancel")]));
        // Without one, to the first button that destroys nothing.
        Assert.Equal(2, WinAlert.DefaultButton([Destructive("Delete"), Destructive("Erase"), Plain("Keep")]));
        // Where every button destroys something, a task dialog still gives one the keyboard: the first.
        Assert.Equal(0, WinAlert.DefaultButton([Destructive("Delete"), Destructive("Erase")]));
    }

    [Fact]
    public void The_cancel_button_is_the_dialogs_cancel_and_the_others_count_from_one_hundred()
    {
        AlertButton[] buttons = [Destructive("Delete"), Cancel("Cancel"), Plain("Keep")];
        Assert.Equal(100, WinAlert.ButtonId(buttons, 0));
        Assert.Equal(Interop.Windows.Comctl32.IDCANCEL, WinAlert.ButtonId(buttons, 1));
        Assert.Equal(102, WinAlert.ButtonId(buttons, 2));
        for (var i = 0; i < buttons.Length; i++) Assert.Equal(i, WinAlert.ButtonIndex(buttons, WinAlert.ButtonId(buttons, i)));
        // Cancelled without a cancel button (the system shutting down): no button.
        Assert.Equal(-1, WinAlert.ButtonIndex([Plain("OK")], Interop.Windows.Comctl32.IDCANCEL));
    }

    [Fact]
    public void The_open_dialog_offers_every_kind_together_first_then_each()
    {
        FileType[] types = [new("Text", ["txt"]), new("Image", ["png", "JPG"]), new("Picture", ["jpg"])];
        Assert.Equal(
            [
                ("Text, Image, Picture (*.txt;*.png;*.JPG)", "*.txt;*.png;*.JPG"),
                ("Text (*.txt)", "*.txt"),
                ("Image (*.png;*.JPG)", "*.png;*.JPG"),
                ("Picture (*.jpg)", "*.jpg"),
            ],
            WinFileDialog.Filters(types, allTogether: true));
    }

    [Fact]
    public void One_kind_or_the_save_dialogs_kinds_come_alone_and_none_offers_any_file()
    {
        Assert.Equal([("JSON (*.json)", "*.json")], WinFileDialog.Filters([new FileType("JSON", ["json"])], allTogether: true));
        Assert.Equal([("JSON (*.json)", "*.json"), ("Text (*.txt)", "*.txt")],
            WinFileDialog.Filters([new FileType("JSON", ["json"]), new FileType("Text", ["txt"])], allTogether: false));
        Assert.Empty(WinFileDialog.Filters([], allTogether: true));
    }
}

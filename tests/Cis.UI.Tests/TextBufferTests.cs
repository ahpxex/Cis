using Cis.Platform;
using Cis.Text;

namespace Cis.UI.Tests;

/// <summary>An editable's model: replacing text, the selection, compositions, and undo steps that merge.</summary>
public class TextBufferTests
{
    private static TextBuffer Buffer(string text)
    {
        var buffer = new TextBuffer();
        buffer.SetText(text);
        return buffer;
    }

    private static void Type(TextBuffer buffer, string text)
    {
        foreach (var c in text) buffer.Replace(buffer.Selection, c.ToString(), EditKind.Typing);
    }

    [Fact]
    public void Setting_the_text_puts_the_caret_at_the_end_and_clears_the_history()
    {
        var buffer = Buffer("hello");
        Assert.Equal(new TextRange(5, 5), buffer.Selection);
        Type(buffer, "!");
        buffer.SetText("new");
        Assert.False(buffer.CanUndo);
        Assert.Equal(new TextPosition(3), buffer.Active);
        var version = buffer.Version;
        buffer.Select(1, new TextPosition(3, CaretAffinity.Upstream));
        Assert.Equal(version, buffer.Version);
        Assert.Equal(new TextRange(1, 3), buffer.Selection);
        Assert.True(buffer.HasSelection);
        buffer.Select(-4, new TextPosition(99));
        Assert.Equal(new TextRange(0, 3), buffer.Selection);
    }

    [Fact]
    public void Typing_merges_into_one_step_until_the_caret_moves_and_undo_restores_the_selection()
    {
        var buffer = Buffer("ab");
        buffer.Select(new TextPosition(1));
        Type(buffer, "xyz");
        Assert.Equal("axyzb", buffer.Text);
        buffer.Select(new TextPosition(5));
        Type(buffer, "!!");
        Assert.Equal("axyzb!!", buffer.Text);

        Assert.True(buffer.Undo());
        Assert.Equal("axyzb", buffer.Text);
        Assert.Equal(new TextRange(5, 5), buffer.Selection);
        Assert.True(buffer.Undo());
        Assert.Equal("ab", buffer.Text);
        Assert.Equal(new TextRange(1, 1), buffer.Selection);
        Assert.False(buffer.Undo());

        Assert.True(buffer.Redo());
        Assert.Equal("axyzb", buffer.Text);
        Assert.Equal(new TextRange(4, 4), buffer.Selection);
        Assert.True(buffer.Redo());
        Assert.False(buffer.Redo());
        Assert.Equal("axyzb!!", buffer.Text);

        // A new edit drops what could be redone.
        buffer.Undo();
        Type(buffer, "?");
        Assert.False(buffer.CanRedo);
    }

    [Fact]
    public void Typing_over_a_selection_is_undone_to_the_selection()
    {
        var buffer = Buffer("hello world");
        buffer.Select(6, new TextPosition(11));
        Type(buffer, "you");
        Assert.Equal("hello you", buffer.Text);
        buffer.Undo();
        Assert.Equal("hello world", buffer.Text);
        Assert.Equal(new TextRange(6, 11), buffer.Selection);
    }

    [Fact]
    public void Deleting_backward_or_forward_merges_and_kinds_do_not_mix()
    {
        var buffer = Buffer("abcdef");
        buffer.Select(new TextPosition(4));
        buffer.Replace(new TextRange(3, 4), "", EditKind.DeleteBackward);
        buffer.Replace(new TextRange(2, 3), "", EditKind.DeleteBackward);
        Assert.Equal("abef", buffer.Text);
        buffer.Replace(new TextRange(2, 3), "", EditKind.DeleteForward);
        buffer.Replace(new TextRange(2, 3), "", EditKind.DeleteForward);
        Assert.Equal("ab", buffer.Text);
        Type(buffer, "Z");

        buffer.Undo();
        Assert.Equal("ab", buffer.Text);
        buffer.Undo();
        Assert.Equal("abef", buffer.Text);
        buffer.Undo();
        Assert.Equal("abcdef", buffer.Text);
        Assert.Equal(new TextRange(4, 4), buffer.Selection);
    }

    [Fact]
    public void Other_edits_are_steps_of_their_own()
    {
        var buffer = Buffer("");
        buffer.Replace(buffer.Selection, "pasted", EditKind.Other);
        buffer.Replace(buffer.Selection, "again", EditKind.Other);
        Type(buffer, "x");
        buffer.Undo();
        Assert.Equal("pastedagain", buffer.Text);
        buffer.Undo();
        Assert.Equal("pasted", buffer.Text);
    }

    [Fact]
    public void A_composition_is_one_typing_edit_from_what_it_replaced_to_what_was_committed()
    {
        var buffer = Buffer("say hi");
        buffer.Select(4, new TextPosition(6));
        buffer.SetComposition(buffer.Selection, "n", TextRange.Caret(1));
        buffer.SetComposition(buffer.Composition!.Value, "ni", TextRange.Caret(2));
        buffer.SetComposition(buffer.Composition!.Value, "你好", new TextRange(0, 2));
        Assert.Equal("say 你好", buffer.Text);
        Assert.Equal(new TextRange(4, 6), buffer.Composition);
        Assert.Equal(new TextRange(4, 6), buffer.Selection);
        Assert.True(buffer.CanUndo);
        buffer.FinishComposition();
        Assert.Null(buffer.Composition);
        Assert.Equal(new TextRange(6, 6), buffer.Selection);

        buffer.Undo();
        Assert.Equal("say hi", buffer.Text);
        Assert.Equal(new TextRange(4, 6), buffer.Selection);
        buffer.Redo();
        Assert.Equal("say 你好", buffer.Text);
    }

    [Fact]
    public void Emptying_a_composition_keeps_what_it_replaced_removed_and_undo_mid_composition_commits_it_first()
    {
        var buffer = Buffer("abc");
        buffer.Select(1, new TextPosition(2));
        buffer.SetComposition(buffer.Selection, "x", TextRange.Caret(1));
        buffer.SetComposition(buffer.Composition!.Value, "", TextRange.Caret(0));
        Assert.Equal("ac", buffer.Text);
        Assert.Null(buffer.Composition);
        buffer.Undo();
        Assert.Equal("abc", buffer.Text);

        buffer.Select(new TextPosition(3));
        buffer.SetComposition(buffer.Selection, "zz", TextRange.Caret(2));
        Assert.True(buffer.Undo());
        Assert.Equal("abc", buffer.Text);
        Assert.Null(buffer.Composition);
    }

    [Fact]
    public void An_input_method_reaching_past_its_composition_records_what_it_took()
    {
        var buffer = Buffer("ab");
        buffer.SetComposition(buffer.Selection, "c", TextRange.Caret(1));
        // It replaces the "b" before the composition along with it.
        buffer.SetComposition(new TextRange(1, 3), "ĉ", TextRange.Caret(1));
        buffer.FinishComposition();
        Assert.Equal("aĉ", buffer.Text);
        buffer.Undo();
        Assert.Equal("ab", buffer.Text);
    }

    [Fact]
    public void The_history_keeps_the_latest_steps_and_ranges_outside_the_text_are_refused()
    {
        var buffer = Buffer("");
        for (var i = 0; i < TextBuffer.UndoLimit + 10; i++) buffer.Replace(buffer.Selection, "x", EditKind.Other);
        var undone = 0;
        while (buffer.Undo()) undone++;
        Assert.Equal(TextBuffer.UndoLimit, undone);
        Assert.Equal(10, buffer.Length);
        Assert.Throws<ArgumentOutOfRangeException>(() => buffer.Replace(new TextRange(0, 99), "", EditKind.Other));
    }
}

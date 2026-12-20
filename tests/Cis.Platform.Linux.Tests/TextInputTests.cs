using System.Text;
using Cis.Interop.Linux;

namespace Cis.Platform.Linux.Tests;

/// <summary>What the input method is told of an editable, and how its UTF-8 offsets become the editable's (<see cref="LinuxView"/>).</summary>
public class TextInputTests
{
    [Fact]
    public void Short_text_is_sent_whole_with_the_selection_in_UTF8_offsets()
    {
        var (text, cursor, anchor) = LinuxView.Surrounding(new Field("añb你c", new TextRange(1, 4)));
        Assert.Equal("añb你c", text);
        Assert.Equal(1, anchor);
        Assert.Equal(1 + 2 + 1 + 3, cursor);
    }

    [Fact]
    public void The_composition_is_left_out_and_the_caret_is_where_it_starts()
    {
        var field = new Field("hello ni there", TextRange.Caret(8)) { Composition = new TextRange(6, 8) };
        var (text, cursor, anchor) = LinuxView.Surrounding(field);
        Assert.Equal("hello  there", text);
        Assert.Equal(6, cursor);
        Assert.Equal(6, anchor);
    }

    [Fact]
    public void Long_text_is_cut_around_the_caret_within_the_limit_and_never_within_a_pair()
    {
        // Emoji are surrogate pairs, four bytes each: a cut at any byte count must fall between them.
        var before = string.Concat(Enumerable.Repeat("😀", 3000));
        var after = string.Concat(Enumerable.Repeat("é", 5000));
        var field = new Field(before + "|" + after, TextRange.Caret(before.Length + 1));
        var (text, cursor, anchor) = LinuxView.Surrounding(field);
        var bytes = Encoding.UTF8.GetBytes(text);
        Assert.True(bytes.Length <= LinuxView.SurroundingLimit, $"{bytes.Length} bytes");
        Assert.Equal(cursor, anchor);
        Assert.Equal("|", Encoding.UTF8.GetString(bytes, cursor - 1, 1));
        Assert.DoesNotContain('\uFFFD', text);
        Assert.True(text.StartsWith("😀", StringComparison.Ordinal) && text.EndsWith('é'));
        Assert.True(cursor > LinuxView.SurroundingLimit / 2 - 8 && bytes.Length - cursor > LinuxView.SurroundingLimit / 2 - 8, "half the limit each way");
    }

    [Fact]
    public void A_selection_too_long_to_send_is_sent_as_its_end()
    {
        var long1 = new string('x', LinuxView.SurroundingLimit + 10);
        var field = new Field("ab" + long1 + "cd", new TextRange(2, 2 + long1.Length));
        var (text, cursor, anchor) = LinuxView.Surrounding(field);
        Assert.Equal(cursor, anchor);
        Assert.Equal("cd", text[^2..]);
        Assert.True(Encoding.UTF8.GetByteCount(text) <= LinuxView.SurroundingLimit);
    }

    [Fact]
    public void A_nul_is_sent_as_a_space_of_the_same_length()
    {
        var (text, cursor, _) = LinuxView.Surrounding(new Field("a\0b", TextRange.Caret(3)));
        Assert.Equal("a b", text);
        Assert.Equal(3, cursor);
    }

    [Theory]
    [InlineData("你好", 3, false, 1)]
    [InlineData("你好", 4, false, 2)] // within a character: all of it
    [InlineData("a😀b", 5, false, 3)]
    [InlineData("a😀b", 5, true, 3)]
    [InlineData("a😀b", 1, true, 1)]
    [InlineData("ab", 10, false, 2)] // past the end: all of it
    public void UTF8_lengths_become_UTF16_lengths(string text, int bytes, bool fromEnd, int units) =>
        Assert.Equal(units, LinuxView.Utf16Length(text, bytes, fromEnd));

    [Fact]
    public void The_composition_caret_follows_folded_line_breaks()
    {
        const string Preedit = "a\r\nbc";
        var folded = TextInputOptions.ToSingleLine(Preedit);
        Assert.Equal("a bc", folded);
        // Byte 4 is after "a\r\nb": offset 3 once the pair is one space.
        Assert.Equal(new TextRange(3, 3), LinuxView.PreeditSelection(Preedit, folded, 4, 4));
        Assert.Equal(TextRange.Caret(folded.Length), LinuxView.PreeditSelection(Preedit, folded, -1, -1));
    }

    [Fact]
    public void Each_kind_of_text_is_told_as_its_purpose()
    {
        Assert.Equal((ZwpTextInputV3.ContentHint.Completion | ZwpTextInputV3.ContentHint.Spellcheck, ZwpTextInputV3.ContentPurpose.Normal),
            LinuxView.ContentType(default));
        Assert.Equal(ZwpTextInputV3.ContentPurpose.Phone, LinuxView.ContentType(new TextInputOptions(TextInputKind.Telephone, false, false)).Purpose);
        Assert.Equal(ZwpTextInputV3.ContentPurpose.Number, LinuxView.ContentType(new TextInputOptions(TextInputKind.Number, false, false)).Purpose);
        Assert.Equal((ZwpTextInputV3.ContentHint.Latin, ZwpTextInputV3.ContentPurpose.Url), LinuxView.ContentType(new TextInputOptions(TextInputKind.Url, false, false)));
        Assert.True(LinuxView.ContentType(new TextInputOptions(TextInputKind.Text, true, false)).Hint.HasFlag(ZwpTextInputV3.ContentHint.Multiline));
    }

    private sealed class Field(string text, TextRange selection) : ITextInputClient
    {
        public int Length => text.Length;

        public TextRange Selection => selection;

        public TextRange? Composition { get; init; }

        public string GetText(TextRange range) => text[range.Start..range.End];

        public void SetSelection(TextRange selection)
        {
        }

        public void CommitText(string text, TextRange? replace = null)
        {
        }

        public void SetComposition(string text, TextRange selection, TextRange? replace = null)
        {
        }

        public void FinishComposition()
        {
        }

        public bool OnCommand(TextInputCommand command) => false;

        public Rect GetBounds(TextRange range) => default;

        public Rect GetUnionBounds(TextRange range) => default;

        public Rect VisibleBounds => default;

        public int? GetOffsetAt(Point point) => null;
    }
}

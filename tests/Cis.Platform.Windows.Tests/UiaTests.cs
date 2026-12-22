using static Cis.Interop.Windows.UIAutomation;

namespace Cis.Platform.Windows.Tests;

/// <summary>
/// The parts of the view's UI Automation that need no window: where text units start and end as ranges move by them,
/// a node's control type and patterns by its role, and a name worked out from a node's content.
/// </summary>
public class UiaTests
{
    // ---- text units -------------------------------------------------------------------------------------------

    [Fact]
    public void A_character_is_a_code_point_a_surrogate_pair_one()
    {
        var units = Units("a😀b");
        Assert.Equal(1, units.Next(TextUnit_Character, 0));
        Assert.Equal(3, units.Next(TextUnit_Character, 1));
        Assert.Equal(4, units.Next(TextUnit_Character, 3));
        Assert.False(units.IsStart(TextUnit_Character, 2));
        Assert.Equal(1, units.Previous(TextUnit_Character, 3));
        // Within the pair, its start.
        Assert.Equal(new TextRange(1, 3), units.Enclosing(TextUnit_Character, 2));
    }

    [Fact]
    public void A_word_runs_up_to_the_next_with_the_spaces_after_it()
    {
        var units = Units("  Hello,  brave world ");
        // The spaces before the first word are a unit of their own, as nothing else holds them.
        Assert.Equal(new TextRange(0, 2), units.Enclosing(TextUnit_Word, 0));
        Assert.Equal(new TextRange(2, 7), units.Enclosing(TextUnit_Word, 4));
        // Punctuation is a word, its spaces with it.
        Assert.Equal(new TextRange(7, 10), units.Enclosing(TextUnit_Word, 7));
        Assert.Equal(new TextRange(10, 16), units.Enclosing(TextUnit_Word, 12));
        Assert.Equal(new TextRange(10, 16), units.Enclosing(TextUnit_Word, 15));
        Assert.Equal(new TextRange(16, 22), units.Enclosing(TextUnit_Word, 21));
        // Backwards from within a word, its own start; from a word's start, the one before.
        Assert.Equal(10, units.Previous(TextUnit_Word, 13));
        Assert.Equal(7, units.Previous(TextUnit_Word, 10));
        Assert.Equal(2, units.Previous(TextUnit_Word, 7));
        Assert.Equal(0, units.Previous(TextUnit_Word, 2));
        // At the end, the last word.
        Assert.Equal(16, units.StartOf(TextUnit_Word, 22));
    }

    [Fact]
    public void A_line_is_a_laid_out_line_and_a_paragraph_runs_through_its_break()
    {
        // Two paragraphs, the first laid out as two lines.
        var units = Units("one two\nthree", lines: [new(0, 4), new(4, 8), new(8, 13)]);
        Assert.Equal(new TextRange(0, 4), units.Enclosing(TextUnit_Line, 2));
        Assert.Equal(new TextRange(4, 8), units.Enclosing(TextUnit_Line, 4));
        Assert.Equal(4, units.Previous(TextUnit_Line, 6));
        Assert.Equal(0, units.Previous(TextUnit_Line, 4));
        Assert.Equal(new TextRange(0, 8), units.Enclosing(TextUnit_Paragraph, 5));
        Assert.Equal(new TextRange(8, 13), units.Enclosing(TextUnit_Paragraph, 8));
        Assert.True(units.IsStart(TextUnit_Paragraph, 8));
        Assert.False(units.IsStart(TextUnit_Paragraph, 4));
        Assert.Equal(0, units.Previous(TextUnit_Paragraph, 8));
        Assert.Equal(new TextRange(0, 13), units.Enclosing(TextUnit_Document, 9));
    }

    [Fact]
    public void Units_are_found_reading_the_text_around_them_not_all_of_it()
    {
        // A long chapter, its paragraphs a thousand characters apart.
        var paragraph = string.Concat(Enumerable.Repeat("word ", 199)) + "last\n";
        var text = new FakeText(string.Concat(Enumerable.Repeat(paragraph, 100)));
        var units = UiaTextUnits.Of(text);
        var middle = paragraph.Length * 50;
        Assert.Equal(new TextRange(middle + 5, middle + 10), units.Enclosing(TextUnit_Word, middle + 7));
        Assert.Equal(new TextRange(middle, middle + paragraph.Length), units.Enclosing(TextUnit_Paragraph, middle + 7));
        // A paragraph's ends found a chunk at a time: a few chunks, not the 100 000 characters.
        Assert.InRange(text.Read, 1, 8 * UiaTextUnits.ChunkLength);
        // Its start found from its end, reading backwards as far.
        var fromEnd = new FakeText(string.Concat(Enumerable.Repeat(paragraph, 100)));
        Assert.Equal(middle, UiaTextUnits.Of(fromEnd).StartOf(TextUnit_Paragraph, middle + paragraph.Length - 2));
        Assert.InRange(fromEnd.Read, 1, 8 * UiaTextUnits.ChunkLength);
    }

    private static UiaTextUnits Units(string value, TextRange[]? lines = null) => UiaTextUnits.Of(new FakeText(value, lines));

    // ---- roles, patterns and names -------------------------------------------------------------------------------

    [Theory]
    [InlineData(AccessibilityRole.Button, UIA_ButtonControlTypeId)]
    [InlineData(AccessibilityRole.TextField, UIA_EditControlTypeId)]
    [InlineData(AccessibilityRole.Splitter, UIA_ThumbControlTypeId)]
    [InlineData(AccessibilityRole.PopUpButton, UIA_ComboBoxControlTypeId)]
    [InlineData(AccessibilityRole.MenuButton, UIA_ButtonControlTypeId)]
    [InlineData(AccessibilityRole.TableRow, UIA_DataItemControlTypeId)]
    [InlineData(AccessibilityRole.ColumnHeader, UIA_HeaderItemControlTypeId)]
    [InlineData(AccessibilityRole.Switch, UIA_ButtonControlTypeId)]
    public void A_role_reads_as_the_control_type_of_the_systems_control_of_its_kind(AccessibilityRole role, int controlType) =>
        Assert.Equal(controlType, UiaNode.ControlTypeOf(new FakeNode(role)));

    [Fact]
    public void A_read_only_text_area_is_a_document_an_editable_one_an_edit()
    {
        Assert.Equal(UIA_DocumentControlTypeId, UiaNode.ControlTypeOf(new FakeNode(AccessibilityRole.TextArea) { States = AccessibilityStates.ReadOnly }));
        Assert.Equal(UIA_EditControlTypeId, UiaNode.ControlTypeOf(new FakeNode(AccessibilityRole.TextArea)));
        // A document's text is read through its text pattern, not copied out whole as its value.
        Assert.False(UiaNode.HasValuePattern(new FakeNode(AccessibilityRole.TextArea) { States = AccessibilityStates.ReadOnly }));
        Assert.True(UiaNode.HasValuePattern(new FakeNode(AccessibilityRole.TextArea)));
    }

    [Fact]
    public void A_role_whose_control_type_is_called_something_else_is_read_by_its_own_name()
    {
        // Narrator reads the name of the control type: a dialog would be a "pane", a switch a "button".
        Assert.Equal(UIA_PaneControlTypeId, UiaNode.ControlTypeOf(new FakeNode(AccessibilityRole.Dialog)));
        Assert.Equal("dialog", UiaNode.ControlTypeNameOf(AccessibilityRole.Dialog));
        Assert.Equal("toggle switch", UiaNode.ControlTypeNameOf(AccessibilityRole.Switch));
        Assert.Null(UiaNode.ControlTypeNameOf(AccessibilityRole.Button));
    }

    [Fact]
    public void A_node_does_what_its_role_does()
    {
        // A check box toggles rather than invokes; a switch and a toggle button too.
        var box = new FakeNode(AccessibilityRole.CheckBox) { Actions = AccessibilityActions.Press };
        Assert.True(UiaNode.HasTogglePattern(box));
        Assert.False(UiaNode.Supports(box, UIA_InvokePatternId));
        Assert.True(UiaNode.HasTogglePattern(new FakeNode(AccessibilityRole.ToggleButton) { Actions = AccessibilityActions.Press }));
        // A button invokes.
        Assert.True(UiaNode.Supports(new FakeNode(AccessibilityRole.Button) { Actions = AccessibilityActions.Press }, UIA_InvokePatternId));
        // A pop-up button expands, and shows its choice as its value.
        var popUp = new FakeNode(AccessibilityRole.PopUpButton) { Actions = AccessibilityActions.Press };
        Assert.True(UiaNode.HasExpandCollapsePattern(popUp));
        Assert.True(UiaNode.HasValuePattern(popUp));
        Assert.False(UiaNode.Supports(popUp, UIA_InvokePatternId));
        // A menu button is a button that expands, with no choice to show.
        var menu = new FakeNode(AccessibilityRole.MenuButton) { Actions = AccessibilityActions.Press };
        Assert.Equal(UIA_ButtonControlTypeId, UiaNode.ControlTypeOf(menu));
        Assert.True(UiaNode.HasExpandCollapsePattern(menu));
        Assert.False(UiaNode.HasValuePattern(menu));
        Assert.True(UiaNode.Supports(menu, UIA_InvokePatternId));
        // A list's item is chosen, not invoked; a tree's item also opens.
        Assert.True(UiaNode.HasSelectionItemPattern(new FakeNode(AccessibilityRole.ListItem) { Actions = AccessibilityActions.Press }));
        Assert.True(UiaNode.HasExpandCollapsePattern(new FakeNode(AccessibilityRole.TreeItem)));
    }

    [Fact]
    public void A_node_with_no_label_whose_role_takes_its_name_from_its_content_reads_the_names_of_what_it_holds()
    {
        // A table's row of cells, each holding a text; one cell's text in a group of its own.
        var row = new FakeNode(AccessibilityRole.TableRow);
        var name = row.Add(new FakeNode(AccessibilityRole.Cell)).Add(new FakeNode(AccessibilityRole.Text) { Label = "Budget.numbers" });
        row.Add(new FakeNode(AccessibilityRole.Cell)).Add(new FakeNode(AccessibilityRole.Group)).Add(new FakeNode(AccessibilityRole.Text) { Label = "284 KB" });
        Assert.Equal("Budget.numbers 284 KB", UiaNode.NameOf(row));
        Assert.Equal("Budget.numbers", UiaNode.NameOf(name.Parent!));
        Assert.True(UiaNode.IsNamedByContent(row));
        // A node's own label wins, and it doesn't read through it: a labeled cell gives the row its label.
        var labeled = new FakeNode(AccessibilityRole.Cell) { Label = "Shared" };
        labeled.Add(new FakeNode(AccessibilityRole.Text) { Label = "ignored" });
        row.Add(labeled);
        Assert.Equal("Budget.numbers 284 KB Shared", UiaNode.NameOf(row));
        Assert.Equal("Shared", UiaNode.NameOf(labeled));
        Assert.False(UiaNode.IsNamedByContent(labeled));
        // A group's name doesn't come from what it holds.
        var group = new FakeNode(AccessibilityRole.Group);
        group.Add(new FakeNode(AccessibilityRole.Text) { Label = "inside" });
        Assert.Equal("", UiaNode.NameOf(group));
    }

    [Fact]
    public void A_name_from_content_reads_no_deeper_or_wider_than_its_bounds()
    {
        var item = new FakeNode(AccessibilityRole.ListItem);
        var at = item;
        for (var i = 0; i < 10; i++) at = at.Add(new FakeNode(AccessibilityRole.Group));
        at.Add(new FakeNode(AccessibilityRole.Text) { Label = "too deep" });
        Assert.Equal("", UiaNode.NameOf(item));
        var wide = new FakeNode(AccessibilityRole.ListItem);
        for (var i = 0; i < 1000; i++) wide.Add(new FakeNode(AccessibilityRole.Text) { Label = "w" });
        Assert.InRange(UiaNode.NameOf(wide).Length, 1, 200);
    }

    // ---- fakes -------------------------------------------------------------------------------------------------

    /// <summary>A text that counts how much of it is read; words by letters and digits, spaces, or a mark each.</summary>
    private sealed class FakeText(string value, TextRange[]? lines = null) : IAccessibilityText
    {
        private readonly TextRange[] _lines = lines ?? [new(0, value.Length)];

        public int Read { get; private set; }

        public int Length => value.Length;

        public TextRange Selection => default;

        public string GetText(TextRange range)
        {
            Read += range.End - range.Start;
            return value[range.Start..range.End];
        }

        public Rect GetBounds(TextRange range) => default;

        public int GetLineAt(int offset)
        {
            for (var i = 0; i < _lines.Length - 1; i++)
            {
                if (offset < _lines[i].End) return i;
            }
            return _lines.Length - 1;
        }

        public TextRange GetLine(int line) => _lines[line];

        public TextRange GetWord(int offset)
        {
            if (offset >= Length) return new TextRange(Length, Length);
            static int Kind(char c) => char.IsLetterOrDigit(c) || char.IsSurrogate(c) ? 0 : char.IsWhiteSpace(c) ? 1 : 2;
            var kind = Kind(value[offset]);
            if (kind == 2) return new TextRange(offset, offset + 1);
            var start = offset;
            while (start > 0 && Kind(value[start - 1]) == kind) start--;
            var end = offset + 1;
            while (end < Length && Kind(value[end]) == kind) end++;
            return new TextRange(start, end);
        }

        public int? GetOffsetAt(Point point) => null;

        public void SetSelection(TextRange selection)
        {
        }
    }

    private sealed class FakeNode(AccessibilityRole role) : IAccessibilityNode
    {
        private readonly List<IAccessibilityNode> _children = [];

        public bool IsAlive => true;

        public AccessibilityRole Role => role;

        public string? Label { get; init; }

        public string? Value => null;

        public string? Help => null;

        public AccessibilityStates States { get; init; }

        public AccessibilityActions Actions { get; init; }

        public Rect Bounds => default;

        public IAccessibilityNode? Parent { get; private set; }

        public int ItemIndex => -1;

        public int ItemCount => -1;

        public int Level => -1;

        public int ColumnIndex => -1;

        public int ColumnCount => -1;

        public AccessibilitySortDirection SortDirection => AccessibilitySortDirection.None;

        public AccessibilityRange? Range => null;

        public IAccessibilityText? Text => null;

        public FakeNode Add(FakeNode child)
        {
            child.Parent = this;
            _children.Add(child);
            return child;
        }

        public void GetChildren(List<IAccessibilityNode> children) => children.AddRange(_children);

        public bool Perform(AccessibilityActions action) => false;

        public bool SetValue(string value) => false;

        public bool SetValue(double value) => false;
    }
}

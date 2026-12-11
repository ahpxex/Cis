namespace Cis.UI;

/// <summary>
/// A <see cref="Flex"/> set up as a stack: its children one after another, top to bottom (or left to right), with
/// <see cref="Flex.Spacing"/> between them, each at the length it asks for. Across, each child is placed by its own
/// alignment.
/// </summary>
/// <remarks>
/// <para>
/// It differs from a flex panel only in where it starts: a column rather than a row, and children that keep their
/// lengths when there isn't room for them all (their shrink factor is 0 rather than 1), so a stack in a scroll view
/// grows with its content and one in too little room overflows rather than squeezing a list or a scroll view in it to
/// nothing. Everything else is the flex panel's: a child's <c>grow:</c> takes room left over, its <c>shrink:</c> lets
/// it give way, and a <see cref="Spacer"/> pushes what follows it to the far end.
/// </para>
/// <para>
/// A stack places its children exactly where the stack panel did before it was a flex panel (checked against that
/// layout on random trees).
/// </para>
/// </remarks>
public class StackPanel : Flex
{
    public StackPanel()
        : base(Orientation.Vertical)
    {
    }

    public StackPanel(Orientation orientation)
        : base(orientation)
    {
    }

    private protected override float DefaultShrink => 0;
}

using Cis.Graphics;

namespace Cis.UI;

/// <summary>
/// A setting or a field in a row: what it is (and, smaller, what it does) on the left, its control on the right, as the
/// rows of a <see cref="Group"/> are. The title and description take the room left and wrap the description; the
/// controls keep their own size, side by side 8 points apart and centered down the row. Name a control for assistive
/// technology as the row is titled.
/// </summary>
public sealed class FormRow : Element
{
    private readonly Flex _row = new() { Spacing = 16, AlignItems = Alignment.Center };
    private readonly StackPanel _text = new() { Spacing = 2, MinWidth = 0 };
    private readonly Label _title = new();
    private readonly DescriptionLabel _description = new() { Wrapping = TextWrapping.Wrap, IsVisible = false };
    private readonly StackPanel _controls = new(Orientation.Horizontal) { Spacing = 8, AlignItems = Alignment.Center, VerticalAlignment = Alignment.Center };

    public FormRow()
    {
        _text.Add(_title);
        _text.Add(_description);
        _row.Add(_text);
        _row.Add(_controls);
        _row.SetGrow(_text, 1);
        _row.SetShrink(_text, 1);
        _row.SetShrink(_controls, 0);
        AddChild(_row);
    }

    /// <summary>What the setting is.</summary>
    public string Title
    {
        get => _title.Text;
        set => _title.Text = value;
    }

    /// <summary>What it does, under the title in smaller secondary text; empty (the default) for nothing.</summary>
    public string Description
    {
        get => _description.Text;
        set
        {
            _description.Text = value;
            _description.IsVisible = value.Length > 0;
        }
    }

    /// <summary>The panel the controls go in, at the row's trailing end, side by side.</summary>
    public Panel Controls => _controls;

    protected override Thickness DefaultPadding => new(16, 11);

    /// <summary>The description: smaller than the theme's text, in the secondary color.</summary>
    private sealed class DescriptionLabel : Label
    {
        private protected override float DefaultFontSize(Theme theme) => theme.FontSize - 2;

        protected internal override Brush? ContentForeground => base.ContentForeground ?? Theme.SecondaryForeground;
    }
}

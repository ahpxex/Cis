using Cis.Graphics;
using Cis.Text;

namespace Cis.UI;

/// <summary>
/// The top of a page: its title, large and bold, what the page is for under it in the secondary color and wrapped,
/// and at the trailing end what acts on the whole page (<see cref="Actions"/>: a button, a search box), side by side.
/// </summary>
public sealed class PageHeader : Element
{
    private readonly Flex _row = new() { Spacing = 16, AlignItems = Alignment.Start };
    private readonly StackPanel _text = new() { Spacing = 4, MinWidth = 0 };
    private readonly TitleText _title = new() { Wrapping = TextWrapping.Wrap };
    private readonly SubtitleText _subtitle = new() { Wrapping = TextWrapping.Wrap, IsVisible = false };
    private readonly StackPanel _actions = new(Orientation.Horizontal) { Spacing = 8, AlignItems = Alignment.Center };

    public PageHeader()
    {
        _text.Add(_title);
        _text.Add(_subtitle);
        _row.Add(_text);
        _row.Add(_actions);
        _row.SetGrow(_text, 1);
        _row.SetShrink(_text, 1);
        _row.SetShrink(_actions, 0);
        AddChild(_row);
    }

    /// <summary>The page's title.</summary>
    public string Title
    {
        get => _title.Text;
        set => _title.Text = value;
    }

    /// <summary>What the page is for, under the title; empty (the default) for nothing.</summary>
    public string Subtitle
    {
        get => _subtitle.Text;
        set
        {
            _subtitle.Text = value;
            _subtitle.IsVisible = value.Length > 0;
        }
    }

    /// <summary>The panel at the trailing end, for what acts on the whole page, side by side.</summary>
    public Panel Actions => _actions;

    /// <summary>The title: two points larger than the theme's title size, and bold.</summary>
    private sealed class TitleText : Label
    {
        private protected override float DefaultFontSize(Theme theme) => theme.TitleFontSize + 2;

        private protected override float DefaultFontWeight(FontDescription font) => 700;
    }

    /// <summary>The subtitle: in the secondary color.</summary>
    private sealed class SubtitleText : Label
    {
        protected internal override Brush? ContentForeground => base.ContentForeground ?? Theme.SecondaryForeground;
    }
}

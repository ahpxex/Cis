using Cis.Graphics;
using Cis.Text;

namespace Cis.UI;

/// <summary>
/// What a view says when it has nothing to show (no books yet, no results, nothing selected): centered in the room it
/// is given, an icon in the secondary color if it has one, a title, a message in the secondary color kept to a
/// readable width, and under them what gets the view going (<see cref="Actions"/>: a button), all wrapped and centered.
/// </summary>
public sealed class EmptyState : Element
{
    /// <summary>The widest the title and message are set, so their lines stay short enough to read.</summary>
    public const float TextWidth = 360;

    private readonly StackPanel _stack = new()
    {
        Spacing = 6,
        AlignItems = Alignment.Center,
        HorizontalAlignment = Alignment.Center,
        VerticalAlignment = Alignment.Center,
        MaxWidth = TextWidth,
    };
    private readonly SecondaryBox _iconBox = new() { IsVisible = false, Margin = new Thickness(0, 0, 0, 6) };
    private readonly Icon _icon = new() { Size = 40 };
    private readonly TitleText _title = new() { Wrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, IsVisible = false };
    private readonly MessageText _message = new() { Wrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, IsVisible = false };
    private readonly ActionsRow _actions = new();

    public EmptyState()
    {
        _iconBox.Add(_icon);
        _stack.Add(_iconBox);
        _stack.Add(_title);
        _stack.Add(_message);
        _stack.Add(_actions);
        AddChild(_stack);
    }

    /// <summary>The icon over the title, 40 points across in the secondary color; null (the default) for none.</summary>
    public VectorIcon? Icon
    {
        get => _icon.Source;
        set
        {
            _icon.Source = value;
            _iconBox.IsVisible = value is not null;
        }
    }

    /// <summary>What is empty, in a word or a few: "No books yet"; empty (the default) for none.</summary>
    public string Title
    {
        get => _title.Text;
        set
        {
            _title.Text = value;
            _title.IsVisible = value.Length > 0;
        }
    }

    /// <summary>What to do about it, or why it is so; empty (the default) for none.</summary>
    public string Message
    {
        get => _message.Text;
        set
        {
            _message.Text = value;
            _message.IsVisible = value.Length > 0;
        }
    }

    /// <summary>The panel under the message, for what gets the view going, side by side; its space shows only with something in it.</summary>
    public Panel Actions => _actions;

    protected override Thickness DefaultPadding => new(24);

    /// <summary>The title: two points larger than the theme's text, and semibold.</summary>
    private sealed class TitleText : Label
    {
        private protected override float DefaultFontSize(Theme theme) => theme.FontSize + 2;

        private protected override float DefaultFontWeight(FontDescription font) => 600;
    }

    /// <summary>The message: in the secondary color.</summary>
    private sealed class MessageText : Label
    {
        protected internal override Brush? ContentForeground => base.ContentForeground ?? Theme.SecondaryForeground;
    }

    /// <summary>The actions, side by side, a little further from the message than the lines above are from each other; shown only with something in it.</summary>
    private sealed class ActionsRow : StackPanel
    {
        public ActionsRow()
            : base(Orientation.Horizontal)
        {
            Spacing = 8;
            Margin = new Thickness(0, 10, 0, 0);
            IsVisible = false;
        }

        protected override void OnChildAdded(int index, Element child)
        {
            base.OnChildAdded(index, child);
            IsVisible = true;
        }

        protected override void OnChildRemoved(int index, Element child)
        {
            base.OnChildRemoved(index, child);
            IsVisible = Children.Length > 0;
        }
    }

    /// <summary>Holds the icon, drawing it in the secondary color.</summary>
    private sealed class SecondaryBox : Box
    {
        protected internal override Brush? ContentForeground => base.ContentForeground ?? Theme.SecondaryForeground;
    }
}

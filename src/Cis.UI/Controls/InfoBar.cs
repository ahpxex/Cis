using Cis.Graphics;
using Cis.Platform;
using Cis.Text;

namespace Cis.UI;

/// <summary>
/// A notice in the page, for as long as it holds ("You're offline", "A new version is ready"): a bar tinted by its
/// <see cref="Style"/>, with its icon, a title in semibold, a message folded to the width it is given, under them what
/// gets the user going about it (<see cref="Actions"/>: a button), and at its end a button that closes it if it may be
/// closed.
/// </summary>
/// <remarks>
/// <para>
/// Where a <see cref="Toast"/> says something happened and goes, a bar says how things stand and stays where it is put,
/// at the top of what it is about, until the app closes it or the user does (<see cref="IsClosable"/>). Closed
/// (<see cref="IsOpen"/> false), it is hidden and takes no room.
/// </para>
/// <para>
/// It reads as a group named by its title (or, with none, its message), holding its message and its buttons. When it
/// opens in a window, assistive technology reads it out (<see cref="Window.Announce"/>): at once for an error, else once
/// it has read what it is reading. Closed by its button, focus goes on to what comes after it.
/// </para>
/// </remarks>
public sealed class InfoBar : Element
{
    private readonly Flex _row = new() { Orientation = Orientation.Horizontal, AlignItems = Alignment.Start, Spacing = 10 };
    private readonly Tinted _iconBox;
    private readonly Icon _icon = new() { Size = 16 };
    private readonly StackPanel _text = new() { Spacing = 2 };
    private readonly TitleText _title = new() { Wrapping = TextWrapping.Wrap, IsVisible = false, IsAccessibilityHidden = true };
    private readonly Label _message = new() { Wrapping = TextWrapping.Wrap, IsVisible = false };
    private readonly ActionsRow _actions = new();
    private readonly Button _close;
    private NoticeStyle _style;
    private bool _isOpen = true;

    public InfoBar()
    {
        _iconBox = new Tinted(this) { Margin = new Thickness(0, 2, 0, 0) };
        _iconBox.Add(_icon);
        _icon.Source = IconFor(_style);
        _text.Add(_title);
        _text.Add(_message);
        _text.Add(_actions);
        // Untitled, it is named by its message, which isn't read again as its text.
        _message.IsAccessibilityHidden = true;
        _close = new Button(new Secondary { new Icon { Source = Icons.Close, Size = 10 } })
        {
            Style = ButtonStyle.Plain,
            FocusOnPress = false,
            Padding = new Thickness(5),
            CornerRadius = new CornerRadius(10),
            AccessibilityLabel = "Close",
            IsVisible = false,
        };
        _close.Click += Close;
        _row.Add(_iconBox);
        _row.Add(_text);
        _row.Add(_close);
        _row.SetGrow(_text, 1);
        _row.SetShrink(_text, 1);
        AddChild(_row);
    }

    /// <summary>What it is about, in a few words, in semibold over the message; empty (the default) for none.</summary>
    public string Title
    {
        get => _title.Text;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            if (_title.Text == value) return;
            _title.Text = value;
            _title.IsVisible = value.Length > 0;
            Named();
        }
    }

    /// <summary>How things stand, or what to do about it; empty (the default) for none.</summary>
    public string Message
    {
        get => _message.Text;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            if (_message.Text == value) return;
            _message.Text = value;
            _message.IsVisible = value.Length > 0;
            Named();
        }
    }

    /// <summary>What kind of notice it is, which picks its icon and tint: <see cref="NoticeStyle.Neutral"/> (the default) is in the accent color.</summary>
    public NoticeStyle Style
    {
        get => _style;
        set
        {
            if (_style == value) return;
            _style = value;
            _icon.Source = IconFor(value);
            InvalidateVisualTree();
        }
    }

    /// <summary>
    /// Whether it shows: closed, it is hidden (<see cref="Element.IsVisible"/> reads false, whatever the app set it to)
    /// and takes no room. Opened where it shows in a window, assistive technology reads it out.
    /// </summary>
    public bool IsOpen
    {
        get => _isOpen;
        set
        {
            if (_isOpen == value) return;
            _isOpen = value;
            HidesItself = !value;
            // Read out only where it shows: not on a page kept hidden, nor in a part collapsed.
            if (value && Window is { IsOpen: true } window && Window.IsShownInTree(this) && Announcement is { Length: > 0 } words)
            {
                window.Announce(words, _style == NoticeStyle.Error ? AnnouncementPriority.Assertive : AnnouncementPriority.Polite);
            }
            OpenChanged?.Invoke(value);
        }
    }

    /// <summary>Whether it ends in a button that closes it (<see cref="Close"/>): false by default.</summary>
    public bool IsClosable
    {
        get => _close.IsVisible;
        set => _close.IsVisible = value;
    }

    /// <summary>The panel under the message, for what gets the user going about it, side by side; its space shows only with something in it.</summary>
    public Panel Actions => _actions;

    /// <summary>Raised with <see cref="IsOpen"/> whenever it changes, by the user or not.</summary>
    public event Action<bool>? OpenChanged;

    /// <summary>Raised when it was closed as its close button closes it (<see cref="Close"/>), after it closed.</summary>
    public event Action? Closed;

    /// <summary>
    /// Closes it, as its close button does: focus in it goes on to what comes after it, it closes, then
    /// <see cref="Closed"/> is raised. Nothing if it is closed already.
    /// </summary>
    public void Close()
    {
        if (!_isOpen) return;
        if (Window is { } window && window.FocusedElement is { } focused && Holds(focused)) window.MoveFocus(forward: true);
        IsOpen = false;
        Closed?.Invoke();
    }

    private bool Holds(Element element)
    {
        for (var each = element; each is not null; each = each.Parent)
        {
            if (each == this) return true;
        }
        return false;
    }

    /// <summary>What assistive technology reads out as it opens: its title and message.</summary>
    private string? Announcement =>
        _title.Text.Length > 0 && _message.Text.Length > 0 ? $"{_title.Text}: {_message.Text}" : _title.Text.Length > 0 ? _title.Text : _message.Text;

    /// <summary>Its name changed: the title, or with none the message, which then isn't read again as its text.</summary>
    private void Named()
    {
        _message.IsAccessibilityHidden = _title.Text.Length == 0;
        NotifyAccessibilityChanged(AccessibilityChanges.Label);
    }

    private static VectorIcon IconFor(NoticeStyle style) => style switch
    {
        NoticeStyle.Success => Icons.Check,
        NoticeStyle.Warning => Icons.Warning,
        NoticeStyle.Error => Icons.Error,
        _ => Icons.Info,
    };

    /// <summary>The color of its style in <paramref name="theme"/>.</summary>
    private Color Tint(Theme theme) => _style switch
    {
        NoticeStyle.Success => theme.Success,
        NoticeStyle.Warning => theme.Warning,
        NoticeStyle.Error => theme.Error,
        _ => theme.Accent,
    };

    protected override Thickness DefaultPadding => new(12, 10, 8, 10);

    protected override CornerRadius DefaultCornerRadius => new(Theme.ControlCornerRadius + 2);

    protected internal override AccessibilityRole? DefaultAccessibilityRole => Platform.AccessibilityRole.Group;

    protected internal override string? DefaultAccessibilityLabel => _title.Text.Length > 0 ? _title.Text : _message.Text.Length > 0 ? _message.Text : null;

    protected override void OnRender(DrawingContext context)
    {
        var theme = Theme;
        var bounds = new Rect(0, 0, Bounds.Width, Bounds.Height);
        if (theme.HighContrastColors is not null)
        {
            // A high contrast theme of the system's has no tints: the window's color, edged in its text's, as the system's
            // own notices are; the icon and words say which kind it is.
            if (Background is null) context.FillRectangle(bounds, theme.Surface, CornerRadius);
            if (BorderBrush is null || BorderWidth == 0) context.DrawBorder(bounds, 1, theme.Border, CornerRadius);
            base.OnRender(context);
            return;
        }
        var tint = Tint(theme);
        if (Background is null)
        {
            context.FillRectangle(bounds, theme.Surface, CornerRadius);
            context.FillRectangle(bounds, tint.WithAlpha(theme.ColorScheme == ColorScheme.Dark ? 0.16f : 0.08f), CornerRadius);
        }
        // A faint edge in the tint: the tone tells the bar apart, the line only firms its shape.
        if (BorderBrush is null || BorderWidth == 0) context.DrawBorder(bounds, 1, tint.WithAlpha(theme.ColorScheme == ColorScheme.Dark ? 0.3f : 0.22f), CornerRadius);
        base.OnRender(context);
    }

    internal override void AddDetails(ElementDetails details)
    {
        details.Add("Title", ElementDetails.Quote(Title));
        details.Add("Message", ElementDetails.Quote(Message));
        details.Add("Style", _style.ToString());
        details.Add("Open", ElementDetails.Bool(_isOpen));
        details.Add("Closable", ElementDetails.Bool(IsClosable));
    }

    /// <summary>The title: semibold.</summary>
    private sealed class TitleText : Label
    {
        private protected override float DefaultFontWeight(FontDescription font) => 600;
    }

    /// <summary>Holds the icon, drawing it in the bar's tint.</summary>
    private sealed class Tinted(InfoBar bar) : Box
    {
        protected internal override Brush? ContentForeground => base.ContentForeground ?? bar.Tint(Theme);
    }

    /// <summary>The close button's cross, in the secondary color.</summary>
    private sealed class Secondary : Box
    {
        protected internal override Brush? ContentForeground => base.ContentForeground ?? Theme.SecondaryForeground;
    }

    /// <summary>The actions, side by side, a little further from the message than its lines are from the title; shown only with something in it.</summary>
    private sealed class ActionsRow : StackPanel
    {
        public ActionsRow()
            : base(Orientation.Horizontal)
        {
            Spacing = 8;
            Margin = new Thickness(0, 6, 0, 0);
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
}

using Cis.Graphics;
using Cis.Platform;

namespace Cis.UI;

/// <summary>
/// A control the user presses to act: with the pointer (released over it), or with the keyboard while it has focus
/// (Space, released; Enter, at once). It shows when the pointer is over it, while it is pressed, when it is disabled,
/// and a focus ring when it has focus from the keyboard.
/// </summary>
/// <remarks>
/// Its content is any element, usually a <see cref="Label"/>; text and icons in it draw in the foreground the button
/// suggests (the theme's, or its accent foreground). Its padding and corners come from the theme.
/// </remarks>
public class Button : Element
{
    private Element? _content;
    private bool _isAccent;
    private bool _pointerPressed;
    private bool _pointerInside;
    private long _pointerId;
    private bool _keyPressed;

    public Button()
    {
        Focusable = true;
    }

    /// <summary>A button showing <paramref name="text"/>.</summary>
    public Button(string text)
        : this()
    {
        Content = new Label(text);
    }

    public Button(Element content)
        : this()
    {
        Content = content;
    }

    /// <summary>Raised when the button is pressed and released (or activated from the keyboard).</summary>
    public event Action? Click;

    /// <summary>What the button shows.</summary>
    /// <exception cref="InvalidOperationException">The element is already in a tree.</exception>
    public Element? Content
    {
        get => _content;
        set
        {
            if (ReferenceEquals(_content, value)) return;
            if (_content is not null) RemoveChild(_content);
            _content = value;
            if (value is not null) AddChild(value);
        }
    }

    /// <summary>Whether the button stands out in the theme's accent: the default action of a form or a dialog.</summary>
    public bool IsAccent
    {
        get => _isAccent;
        set
        {
            if (_isAccent == value) return;
            _isAccent = value;
            InvalidateVisualTree();
        }
    }

    /// <summary>Whether the button shows as pressed: held by a pointer that is over it, or by the Space key.</summary>
    public bool IsPressed => (_pointerPressed && _pointerInside) || _keyPressed;

    protected override Thickness DefaultPadding => Theme.ControlPadding;

    protected internal override Brush? ContentForeground => base.ContentForeground ?? (_isAccent ? Theme.AccentForeground : null);

    /// <summary>Raises <see cref="Click"/>.</summary>
    protected virtual void OnClick() => Click?.Invoke();

    /// <summary>A button reads as one: its content is its label (give an icon-only one an <see cref="Element.AccessibilityLabel"/>).</summary>
    protected internal override AccessibilityRole? DefaultAccessibilityRole => Platform.AccessibilityRole.Button;

    protected internal override AccessibilityActions DefaultAccessibilityActions => AccessibilityActions.Press;

    protected internal override bool OnAccessibilityAction(AccessibilityActions action)
    {
        if (action != AccessibilityActions.Press) return false;
        OnClick();
        return true;
    }

    protected override void OnRender(DrawingContext context)
    {
        var theme = Theme;
        var bounds = new Rect(0, 0, Bounds.Width, Bounds.Height);
        var radius = new CornerRadius(theme.ControlCornerRadius);
        if (!IsEffectivelyEnabled)
        {
            context.FillRectangle(bounds, theme.ControlFillDisabled, radius);
            context.DrawBorder(bounds, 1, theme.Border, radius);
            return;
        }
        var pressed = IsPressed;
        var over = IsPointerOver;
        if (_isAccent)
        {
            context.FillRectangle(bounds, theme.Accent, radius);
            // Lighter under the pointer, darker pressed.
            if (pressed) context.FillRectangle(bounds, new Color(0, 0, 0, 0.18f), radius);
            else if (over) context.FillRectangle(bounds, new Color(1, 1, 1, 0.14f), radius);
        }
        else
        {
            context.FillRectangle(bounds, pressed ? theme.ControlFillPressed : over ? theme.ControlFillHover : theme.ControlFill, radius);
            context.DrawBorder(bounds, 1, theme.Border, radius);
        }
        if (IsFocusVisible)
        {
            // Just outside the button.
            var width = theme.FocusRingWidth;
            context.DrawBorder(bounds.Inflate(width), width, theme.FocusRing, new CornerRadius(radius.TopLeft + width));
        }
    }

    protected internal override bool HitTestCore(Point point) => true;

    protected internal override void OnPointerDown(PointerEventArgs e)
    {
        base.OnPointerDown(e);
        if (e.Handled || e.ChangedButton != PointerButtons.Primary || _pointerPressed) return;
        // Taking the capture, so that the button sees the pointer go up (or be lost) wherever it goes.
        e.Capture(this);
        _pointerPressed = true;
        _pointerInside = true;
        _pointerId = e.PointerId;
        InvalidateVisual();
        e.Handled = true;
    }

    protected internal override void OnPointerMove(PointerEventArgs e)
    {
        base.OnPointerMove(e);
        if (!_pointerPressed || e.PointerId != _pointerId) return;
        var inside = Contains(e);
        if (inside != _pointerInside)
        {
            _pointerInside = inside;
            InvalidateVisual();
        }
        e.Handled = true;
    }

    protected internal override void OnPointerUp(PointerEventArgs e)
    {
        base.OnPointerUp(e);
        if (!_pointerPressed || e.PointerId != _pointerId || e.ChangedButton != PointerButtons.Primary) return;
        _pointerPressed = false;
        InvalidateVisual();
        e.Handled = true;
        if (Contains(e)) OnClick();
    }

    protected internal override void OnPointerCancel(PointerEventArgs e)
    {
        base.OnPointerCancel(e);
        if (!_pointerPressed || e.PointerId != _pointerId) return;
        _pointerPressed = false;
        InvalidateVisual();
    }

    protected internal override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || e.Modifiers != KeyModifiers.None) return;
        switch (e.Key)
        {
            case Key.Space:
                if (!_keyPressed)
                {
                    _keyPressed = true;
                    InvalidateVisual();
                }
                e.Handled = true;
                break;
            case Key.Enter:
                e.Handled = true;
                if (!e.IsRepeat) OnClick();
                break;
        }
    }

    protected internal override void OnKeyUp(KeyEventArgs e)
    {
        base.OnKeyUp(e);
        if (e.Handled || e.Key != Key.Space || !_keyPressed) return;
        _keyPressed = false;
        InvalidateVisual();
        e.Handled = true;
        OnClick();
    }

    protected internal override void OnLostFocus()
    {
        base.OnLostFocus();
        // A Space held down won't send its key up now: let go without clicking.
        if (!_keyPressed) return;
        _keyPressed = false;
        InvalidateVisual();
    }

    protected override void OnChildRemoved(int index, Element child)
    {
        base.OnChildRemoved(index, child);
        if (ReferenceEquals(child, _content)) _content = null;
    }

    private bool Contains(PointerEventArgs e)
    {
        var p = e.GetPosition(this);
        return p.X >= 0 && p.Y >= 0 && p.X < Bounds.Width && p.Y < Bounds.Height;
    }
}

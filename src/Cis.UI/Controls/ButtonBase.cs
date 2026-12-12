using Cis.Platform;

namespace Cis.UI;

/// <summary>
/// What every control the user presses shares: it is pressed with the pointer (released over it), or with the keyboard
/// while it has focus (Space, released; Enter, at once), and then <see cref="OnClick"/> runs. It holds one element as
/// its content, reads as one node to assistive technology, and takes focus.
/// </summary>
/// <remarks>
/// A press that disposes the control (a click that removes the row it is in) is fine: nothing of the control is used
/// after <see cref="OnClick"/> returns.
/// </remarks>
public abstract class ButtonBase : Element
{
    private Element? _content;
    private bool _pointerPressed;
    private bool _pointerInside;
    private long _pointerId;
    private bool _keyPressed;

    protected ButtonBase()
    {
        Focusable = true;
    }

    /// <summary>Raised when the control is pressed and released (or activated from the keyboard).</summary>
    public event Action? Click;

    /// <summary>What the control shows.</summary>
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

    /// <summary>Whether the control shows as pressed: held by a pointer that is over it, or by the Space key.</summary>
    public bool IsPressed => (_pointerPressed && _pointerInside) || _keyPressed;

    /// <summary>In a toolbar, a press leaves focus where it is, as the Mac's toolbar buttons do: with the document.</summary>
    private protected override bool DefaultFocusOnPress => !Toolbar.IsWithinToolbar(this);

    /// <summary>Raises <see cref="Click"/>.</summary>
    protected virtual void OnClick() => Click?.Invoke();

    /// <summary>A control reads as one: its content is its label (give an icon-only one an <see cref="Element.AccessibilityLabel"/>).</summary>
    protected internal override AccessibilityRole? DefaultAccessibilityRole => Platform.AccessibilityRole.Button;

    protected internal override AccessibilityActions DefaultAccessibilityActions => AccessibilityActions.Press;

    protected internal override bool OnAccessibilityAction(AccessibilityActions action)
    {
        if (action != AccessibilityActions.Press) return false;
        OnClick();
        return true;
    }

    protected internal override bool HitTestCore(Point point) => true;

    protected internal override bool UsesPresses => true;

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

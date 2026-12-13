using Cis.Graphics;
using Cis.Platform;

namespace Cis.UI;

/// <summary>
/// One of a set of choices of which one is chosen, with what it is beside it: pressing it (anywhere, its content
/// included) with the pointer, Space or Enter chooses it, and choosing one clears the others of its set. Assistive
/// technology reads it as a radio button, chosen or not, labeled by its content.
/// </summary>
/// <remarks>
/// <para>
/// The radio buttons of a set are those of the window with the same <see cref="Group"/>, or, without one, its
/// parent's other radio buttons without one. The set is one stop for Tab, as on every platform: the chosen one, or the
/// first while none is; the arrow keys move to the next or previous one of the set (around from the last to the
/// first) and choose it.
/// </para>
/// <para>
/// A radio button only chooses itself: clearing the others is the app's (the markup function binds the set to one
/// signal, so they follow it). The circle is drawn at the start of the control, centered across its height; the
/// content follows it after a gap.
/// </para>
/// </remarks>
public class RadioButton : ButtonBase
{
    /// <summary>The diameter of the circle, in logical units.</summary>
    public const float CircleSize = 16;

    /// <summary>The space between the circle and the content.</summary>
    public const float Gap = 8;

    private bool _isChecked;
    private object? _group;

    public RadioButton()
    {
    }

    /// <summary>A radio button labeled <paramref name="text"/>.</summary>
    public RadioButton(string text)
    {
        Content = new Label(text);
    }

    /// <summary>Whether it is the chosen one of its set.</summary>
    public bool IsChecked
    {
        get => _isChecked;
        set
        {
            if (_isChecked == value) return;
            _isChecked = value;
            InvalidateVisual();
            NotifyAccessibilityChanged(AccessibilityChanges.States);
            CheckedChanged?.Invoke(value);
        }
    }

    /// <summary>Raised with the new state whenever <see cref="IsChecked"/> changes, by the user or by the app.</summary>
    public event Action<bool>? CheckedChanged;

    /// <summary>
    /// What the set it is one of is known by (compared by reference): the radio buttons of the window with the same
    /// group are one set. Null (the default) makes it one set with its parent's other radio buttons without one.
    /// </summary>
    public object? Group
    {
        get => _group;
        set => _group = value;
    }

    /// <summary>Chooses it (a chosen one stays chosen), then raises <see cref="ButtonBase.Click"/>.</summary>
    protected override void OnClick()
    {
        IsChecked = true;
        base.OnClick();
    }

    /// <summary>The set's one stop for Tab: the chosen one, or the first one that can take focus while none is chosen.</summary>
    protected internal override bool IsTabStop
    {
        get
        {
            if (_isChecked) return true;
            RadioButton? first = null;
            foreach (var member in Set())
            {
                if (member._isChecked && member.CanTakeFocus) return false;
                if (first is null && member.CanTakeFocus) first = member;
            }
            return first == this;
        }
    }

    protected internal override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || e.Modifiers != KeyModifiers.None) return;
        var forward = e.Key switch
        {
            Key.ArrowDown or Key.ArrowRight => true,
            Key.ArrowUp or Key.ArrowLeft => false,
            _ => (bool?)null,
        };
        if (forward is not { } direction) return;
        e.Handled = true;
        if (Neighbor(direction) is not { } next) return;
        next.Focus();
        // Unless focus moving ran something that took it elsewhere.
        if (next.Window?.FocusedElement == next) next.OnClick();
    }

    /// <summary>The next (or previous) radio button of the set that can take focus, around the ends; null if there is no other.</summary>
    private RadioButton? Neighbor(bool forward)
    {
        var members = new List<RadioButton>();
        foreach (var member in Set())
        {
            if (member == this || member.CanTakeFocus) members.Add(member);
        }
        if (members.Count < 2) return null;
        var index = members.IndexOf(this);
        return members[(index + (forward ? 1 : members.Count - 1)) % members.Count];
    }

    /// <summary>Whether focus can come to it now: in a window, shown, enabled and focusable.</summary>
    private bool CanTakeFocus => Window is { } window && window.CanFocus(this);

    /// <summary>The radio buttons of its set, itself included, in tree order.</summary>
    private IEnumerable<RadioButton> Set()
    {
        if (_group is null)
        {
            if (Parent is not { } parent)
            {
                yield return this;
                yield break;
            }
            for (var i = 0; i < parent.ChildCount; i++)
            {
                if (parent.GetChild(i) is RadioButton { _group: null } sibling) yield return sibling;
            }
            yield break;
        }
        if (Window?.Content is not { } root)
        {
            yield return this;
            yield break;
        }
        var stack = new Stack<Element>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var element = stack.Pop();
            if (element is RadioButton radio && ReferenceEquals(radio._group, _group)) yield return radio;
            for (var i = element.ChildCount - 1; i >= 0; i--) stack.Push(element.GetChild(i));
        }
    }

    // The circle takes the start of the content area.
    protected override Thickness DefaultPadding => new(Content is null ? CircleSize : CircleSize + Gap, 0, 0, 0);

    protected override Size MeasureOverride(Size available)
    {
        var content = base.MeasureOverride(available);
        return new Size(content.Width, MathF.Max(content.Height, CircleSize));
    }

    protected internal override AccessibilityRole? DefaultAccessibilityRole => Platform.AccessibilityRole.RadioButton;

    protected internal override AccessibilityStates DefaultAccessibilityStates => _isChecked ? AccessibilityStates.Checked : AccessibilityStates.None;

    /// <summary>
    /// A circle: filled with the accent and a dot in the accent's foreground once chosen, as the platforms draw theirs;
    /// the control's fill and a border otherwise, lighter under the pointer and darker while pressed.
    /// </summary>
    protected override void OnRender(DrawingContext context)
    {
        var theme = Theme;
        const float Radius = CircleSize / 2;
        var center = new Point(Radius, MathF.Round(Bounds.Height / 2));
        var enabled = IsEffectivelyEnabled;
        if (_isChecked)
        {
            // Faded while disabled, the dot with it.
            context.FillCircle(center, Radius, enabled ? theme.Accent : theme.Disabled(theme.Accent));
            if (enabled && IsPressed) context.FillCircle(center, Radius, new Color(0, 0, 0, 0.16f));
            else if (enabled && IsPointerOver) context.FillCircle(center, Radius, new Color(1, 1, 1, 0.12f));
            context.FillCircle(center, 3, enabled ? theme.AccentForeground : theme.Disabled(theme.AccentForeground));
        }
        else
        {
            context.FillCircle(center, Radius, enabled ? theme.ControlFill : theme.ControlFillDisabled);
            if (enabled && (IsPressed || IsPointerOver)) context.FillCircle(center, Radius, IsPressed ? theme.ControlFillPressed : theme.ControlFillHover);
            context.DrawCircleOutline(center, Radius - 0.5f, 1, enabled ? theme.ControlBorder : theme.Border);
        }
        if (IsFocusVisible)
        {
            // Just outside the circle.
            var width = theme.FocusRingWidth;
            context.DrawCircleOutline(center, Radius + width / 2, width, theme.FocusRing);
        }
    }

    internal override void AddDetails(ElementDetails details) => details.Add("Checked", ElementDetails.Bool(IsChecked));
}

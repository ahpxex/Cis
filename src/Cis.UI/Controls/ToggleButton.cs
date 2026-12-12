using Cis.Platform;

namespace Cis.UI;

/// <summary>
/// A button that stays in or out, as a toolbar's bold button or a sidebar's show-and-hide does: pressing it switches
/// <see cref="IsChecked"/>. While in it is drawn as held down, its text and icons in the accent color (an accent
/// button stays darker). It reads as a toggle button, in or out.
/// </summary>
public class ToggleButton : Button
{
    private bool _isChecked;

    public ToggleButton()
    {
    }

    public ToggleButton(string text)
        : base(text)
    {
    }

    public ToggleButton(Element content)
        : base(content)
    {
    }

    /// <summary>Whether the button is in.</summary>
    public bool IsChecked
    {
        get => _isChecked;
        set
        {
            if (_isChecked == value) return;
            _isChecked = value;
            // The content's color follows it.
            InvalidateVisualTree();
            NotifyAccessibilityChanged(AccessibilityChanges.States);
            CheckedChanged?.Invoke(value);
        }
    }

    /// <summary>Raised when <see cref="IsChecked"/> changes, whoever changed it, with the new state.</summary>
    public event Action<bool>? CheckedChanged;

    private protected override bool IsHeldIn => _isChecked;

    /// <summary>Switches the button, then raises <see cref="ButtonBase.Click"/>.</summary>
    protected override void OnClick()
    {
        IsChecked = !_isChecked;
        base.OnClick();
    }

    protected internal override AccessibilityRole? DefaultAccessibilityRole => Platform.AccessibilityRole.ToggleButton;

    protected internal override AccessibilityStates DefaultAccessibilityStates => _isChecked ? AccessibilityStates.Checked : AccessibilityStates.None;

    internal override void AddDetails(ElementDetails details)
    {
        base.AddDetails(details);
        details.Add("IsChecked", ElementDetails.Bool(_isChecked));
    }
}

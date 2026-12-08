using Cis.Graphics;
using Cis.Platform;
using Cis.Text;

namespace Cis.UI;

/// <summary>
/// Fluent setters for building element trees in one expression: each sets a property and returns the element.
/// Overloads taking a function bind the property to it: it is set now, and again whenever the reactive values the
/// function reads change, for as long as the element lives.
/// </summary>
/// <example>
/// <code>
/// new StackPanel
/// {
///     new Label("Count").FontSize(20),
///     new Label().Text(() => $"{count.Value} clicks").Foreground(() => count.Value > 9 ? Colors.Red : null),
/// }.Spacing(8).Padding(16)
/// </code>
/// </example>
public static class Modifiers
{
    // ---- Layout ----------------------------------------------------------------------------------------------

    public static T Margin<T>(this T element, Thickness margin) where T : Element
    {
        element.Margin = margin;
        return element;
    }

    public static T Margin<T>(this T element, float uniform) where T : Element => element.Margin(new Thickness(uniform));

    public static T Margin<T>(this T element, float horizontal, float vertical) where T : Element =>
        element.Margin(new Thickness(horizontal, vertical));

    public static T Padding<T>(this T element, Thickness padding) where T : Element
    {
        element.Padding = padding;
        return element;
    }

    public static T Padding<T>(this T element, float uniform) where T : Element => element.Padding(new Thickness(uniform));

    public static T Padding<T>(this T element, float horizontal, float vertical) where T : Element =>
        element.Padding(new Thickness(horizontal, vertical));

    public static T Width<T>(this T element, float width) where T : Element
    {
        element.Width = width;
        return element;
    }

    public static T Height<T>(this T element, float height) where T : Element
    {
        element.Height = height;
        return element;
    }

    /// <summary>Sets a fixed width and height.</summary>
    public static T Size<T>(this T element, float width, float height) where T : Element
    {
        element.Width = width;
        element.Height = height;
        return element;
    }

    /// <summary>Sets the limits of the width; NaN leaves one as it is.</summary>
    public static T WidthLimits<T>(this T element, float min, float max = float.NaN) where T : Element
    {
        if (!float.IsNaN(min)) element.MinWidth = min;
        if (!float.IsNaN(max)) element.MaxWidth = max;
        return element;
    }

    /// <summary>Sets the limits of the height; NaN leaves one as it is.</summary>
    public static T HeightLimits<T>(this T element, float min, float max = float.NaN) where T : Element
    {
        if (!float.IsNaN(min)) element.MinHeight = min;
        if (!float.IsNaN(max)) element.MaxHeight = max;
        return element;
    }

    /// <summary>Sets where the element sits in its slot, across and down.</summary>
    public static T Align<T>(this T element, Alignment horizontal, Alignment vertical) where T : Element
    {
        element.HorizontalAlignment = horizontal;
        element.VerticalAlignment = vertical;
        return element;
    }

    public static T HorizontalAlignment<T>(this T element, Alignment alignment) where T : Element
    {
        element.HorizontalAlignment = alignment;
        return element;
    }

    public static T VerticalAlignment<T>(this T element, Alignment alignment) where T : Element
    {
        element.VerticalAlignment = alignment;
        return element;
    }

    // ---- Appearance and state --------------------------------------------------------------------------------

    public static T Background<T>(this T element, Brush? brush) where T : Element
    {
        element.Background = brush;
        return element;
    }

    public static T Background<T>(this T element, Func<Brush?> brush) where T : Element
    {
        element.Bind(brush, value => element.Background = value);
        return element;
    }

    /// <summary>Sets the border's brush and width.</summary>
    public static T Border<T>(this T element, Brush? brush, float width = 1) where T : Element
    {
        element.BorderBrush = brush;
        element.BorderWidth = width;
        return element;
    }

    public static T CornerRadius<T>(this T element, CornerRadius radius) where T : Element
    {
        element.CornerRadius = radius;
        return element;
    }

    public static T Opacity<T>(this T element, float opacity) where T : Element
    {
        element.Opacity = opacity;
        return element;
    }

    public static T Opacity<T>(this T element, Func<float> opacity) where T : Element
    {
        element.Bind(opacity, value => element.Opacity = value);
        return element;
    }

    public static T ClipToBounds<T>(this T element, bool clip = true) where T : Element
    {
        element.ClipToBounds = clip;
        return element;
    }

    public static T Visible<T>(this T element, bool visible) where T : Element
    {
        element.IsVisible = visible;
        return element;
    }

    public static T Visible<T>(this T element, Func<bool> visible) where T : Element
    {
        element.Bind(visible, value => element.IsVisible = value);
        return element;
    }

    public static T Enabled<T>(this T element, bool enabled) where T : Element
    {
        element.IsEnabled = enabled;
        return element;
    }

    public static T Enabled<T>(this T element, Func<bool> enabled) where T : Element
    {
        element.Bind(enabled, value => element.IsEnabled = value);
        return element;
    }

    public static T Focusable<T>(this T element, bool focusable = true) where T : Element
    {
        element.Focusable = focusable;
        return element;
    }

    /// <summary>Sets what assistive technology reads the element as (see <see cref="Element.AccessibilityLabel"/>).</summary>
    public static T Accessible<T>(this T element, string? label) where T : Element
    {
        element.AccessibilityLabel = label;
        return element;
    }

    /// <summary>Makes the element a node of the given role, read as <paramref name="label"/> (see <see cref="Element.AccessibilityRole"/>).</summary>
    public static T Accessible<T>(this T element, AccessibilityRole role, string? label) where T : Element
    {
        element.AccessibilityRole = role;
        element.AccessibilityLabel = label;
        return element;
    }

    public static T Accessible<T>(this T element, Func<string?> label) where T : Element
    {
        element.Bind(label, value => element.AccessibilityLabel = value);
        return element;
    }

    /// <summary>Hides the element and its subtree from assistive technology: for what only decorates.</summary>
    public static T AccessibilityHidden<T>(this T element, bool hidden = true) where T : Element
    {
        element.IsAccessibilityHidden = hidden;
        return element;
    }

    public static T Theme<T>(this T element, Theme theme) where T : Element
    {
        element.Theme = theme;
        return element;
    }

    // ---- Panels ----------------------------------------------------------------------------------------------

    public static T Spacing<T>(this T panel, float spacing) where T : StackPanel
    {
        panel.Spacing = spacing;
        return panel;
    }

    public static T Orientation<T>(this T panel, Orientation orientation) where T : StackPanel
    {
        panel.Orientation = orientation;
        return panel;
    }

    // ---- Text ------------------------------------------------------------------------------------------------

    public static T Text<T>(this T label, string text) where T : Label
    {
        label.Text = text;
        return label;
    }

    public static T Text<T>(this T label, Func<string> text) where T : Label
    {
        label.Bind(text, value => label.Text = value);
        return label;
    }

    public static T Font<T>(this T label, FontDescription? font) where T : Label
    {
        label.Font = font;
        return label;
    }

    public static T FontSize<T>(this T label, float size) where T : Label
    {
        label.FontSize = size;
        return label;
    }

    public static T FontWeight<T>(this T label, float weight) where T : Label
    {
        label.FontWeight = weight;
        return label;
    }

    public static T Foreground<T>(this T label, Brush? brush) where T : Label
    {
        label.Foreground = brush;
        return label;
    }

    public static T Foreground<T>(this T label, Func<Brush?> brush) where T : Label
    {
        label.Bind(brush, value => label.Foreground = value);
        return label;
    }

    public static T TextAlignment<T>(this T label, TextAlignment alignment) where T : Label
    {
        label.TextAlignment = alignment;
        return label;
    }

    public static T Wrapping<T>(this T label, TextWrapping wrapping) where T : Label
    {
        label.Wrapping = wrapping;
        return label;
    }
}

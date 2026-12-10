using System.Globalization;
using Cis.Graphics;

namespace Cis.UI;

/// <summary>
/// What is known about one element, as names and values in groups, for the automation channel's <c>element</c>
/// command: the element's own properties (from <see cref="Element.AddDetails"/>), then its layout, look, state and
/// accessibility, all as it has them now. Values are written for people to read, numbers in invariant culture.
/// </summary>
internal sealed class ElementDetails
{
    private readonly List<(string Group, string Name, string Value)> _items = new();
    private string _group = "";

    public IReadOnlyList<(string Group, string Name, string Value)> Items => _items;

    /// <summary>Adds a property to the group being written.</summary>
    public void Add(string name, string value) => _items.Add((_group, name, value));

    public void Group(string group) => _group = group;

    public static string Number(double value) =>
        double.IsNaN(value) ? "auto" : double.IsPositiveInfinity(value) ? "none" : Math.Round(value, 2).ToString("0.##", CultureInfo.InvariantCulture);

    public static string Bool(bool value) => value ? "yes" : "no";

    public static string Quote(string text) => "\"" + text.ReplaceLineEndings("\\n") + "\"";

    public static string Point(Point point) => $"{Number(point.X)}, {Number(point.Y)}";

    public static string Size(Size size) => $"{Number(size.Width)}×{Number(size.Height)}";

    public static string Rect(Rect rect) => $"({Number(rect.X)}, {Number(rect.Y)}) {Number(rect.Width)}×{Number(rect.Height)}";

    public static string Thickness(Thickness t) =>
        t.Left == t.Top && t.Top == t.Right && t.Right == t.Bottom
            ? Number(t.Left)
            : $"{Number(t.Left)} {Number(t.Top)} {Number(t.Right)} {Number(t.Bottom)} (left top right bottom)";

    public static string Corners(CornerRadius r) =>
        r.TopLeft == r.TopRight && r.TopRight == r.BottomRight && r.BottomRight == r.BottomLeft
            ? Number(r.TopLeft)
            : $"{Number(r.TopLeft)} {Number(r.TopRight)} {Number(r.BottomRight)} {Number(r.BottomLeft)} (clockwise from top left)";

    public static string Brush(Brush? brush) => brush switch
    {
        null => "none",
        { Kind: BrushKind.Solid } solid => solid.Color0.ToString(),
        { } gradient => $"{gradient.Kind} {gradient.Color0} to {gradient.Color1}",
    };

    public static string Length(GridLength length) => length.Unit switch
    {
        GridUnit.Auto => "auto",
        GridUnit.Fill => length.Value == 1 ? "fill" : $"fill {Number(length.Value)}",
        _ => Number(length.Value),
    };
}

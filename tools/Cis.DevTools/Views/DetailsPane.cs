using System.Globalization;
using Cis.Platform;
using Cis.Reactive;
using Cis.Text;
using Cis.UI;
using static Cis.UI.Markup;

namespace Cis.DevTools;

/// <summary>
/// The details of the element selected: what it is and where, its box (margin, border, padding, content) as browsers'
/// developer tools draw it, its bindings, and its properties in groups; each part under a heading that shows or hides
/// it, the bindings before the long list of properties.
/// </summary>
/// <remarks>
/// The details are fetched again whenever the app's tree changes (as often as five times a second in an app that never
/// settles), so the pane is built for the element selected and its values follow each fetch in place: a property or
/// binding keeps its row while it is there, and what the user scrolled to stays.
/// </remarks>
public static class DetailsPane
{
    public static void Build(Inspector inspector, ViewState view)
    {
        var window = UseWindow();
        Grid(rows: [Auto, Fill()], content: () =>
        {
            PaneHeader.Build("Details", () => inspector.Details.Value is { } details ? $"{details.Type} #{details.Id}" : "", row: 0,
                actions: () => Button("Copy", style: ButtonStyle.Borderless, enabled: Bind(() => inspector.Details.Value is not null),
                    onClick: () =>
                    {
                        if (inspector.Details.Peek() is { } details) window.Clipboard?.SetText(details.Text);
                    }));
            Box(row: 1, content: () =>
                Show(() => inspector.Details.Value is not null,
                    then: () => ScrollView(content: () => Body(inspector, view)),
                    otherwise: () => PaneHeader.EmptyMessage("Select an element in the tree, or pick one in the app's window.")));
        });
    }

    private static void Body(Inspector inspector, ViewState view)
    {
        var details = inspector.Details;
        StackPanel(spacing: 14, padding: new Thickness(14, 12, 14, 16), content: () =>
        {
            StackPanel(spacing: 4, content: () =>
            {
                // The element as the tree shows it: its type as a tag, its name as a string; read as one line.
                Flex(wrap: true, spacing: 6, accessibilityRole: AccessibilityRole.Text,
                    accessibilityLabel: Bind(() => details.Value is { } d ? d.Name is { } name ? $"{d.Type} \"{name}\"" : d.Type : ""), content: () =>
                {
                    Label(() => details.Value?.Type ?? "", font: Palette.Code, fontSize: 13, fontWeight: 600, foreground: Themed(Palette.TypeName),
                        maxLines: 1);
                    Label(() => details.Value?.Name is { } name ? $"\"{name}\"" : "", font: Palette.Code, fontSize: 13,
                        foreground: Themed(Palette.NameText), wrapping: TextWrapping.Wrap, shrink: 1, minWidth: 0,
                        visible: Bind(() => details.Value?.Name is not null));
                });
                Label(() => details.Value?.Path ?? "", font: Palette.Code, fontSize: Palette.SmallSize, wrapping: TextWrapping.Wrap,
                    foreground: Themed(t => t.SecondaryForeground));
            });
            Section("Box", view.BoxOpen, null, () =>
            {
                BoxModel(inspector);
                Label(() => details.Value is { } d ? $"At {Number(d.Bounds.X)}, {Number(d.Bounds.Y)}, {Number(d.Bounds.Width)} × {Number(d.Bounds.Height)}" : "",
                    font: Palette.Code, fontSize: Palette.SmallSize, foreground: Themed(t => t.SecondaryForeground));
            });
            Section("Bindings", view.BindingsOpen, () => details.Value?.Bindings.Count ?? 0, () => Bindings(inspector));
            Section("Properties", view.PropertiesOpen, () => details.Value?.Properties.Count ?? 0, () => Properties(inspector));
        });
    }

    /// <summary>
    /// A part of the details: a heading (a chevron, its title, how many it holds, a line to the right edge) that shows or
    /// hides what it holds as <paramref name="open"/> says. Hidden, what it holds stays built, so its rows keep following
    /// the fetches and are there at once when it opens again.
    /// </summary>
    private static void Section(string title, Signal<bool> open, Func<int>? count, Content content)
    {
        StackPanel(spacing: 6, content: () =>
        {
            Button(style: ButtonStyle.Plain, focusOnPress: false, onClick: () => open.Value = !open.Peek(), accessibilityLabel: title,
                content: () => Flex(alignItems: Alignment.Center, spacing: 6, padding: new Thickness(0, 2), content: () =>
                {
                    Icons.Disclosure(() => open.Value);
                    Label(title, fontWeight: 600, maxLines: 1, shrink: 0);
                    if (count is not null)
                    {
                        Label(() => count().ToString(CultureInfo.InvariantCulture), font: Palette.Code, fontSize: Palette.SmallSize,
                            foreground: Themed(t => t.SecondaryForeground), maxLines: 1, shrink: 0);
                    }
                    Box(height: 1, grow: 1, margin: new Thickness(2, 0, 0, 0), background: Themed(Palette.Separator), accessibilityHidden: true);
                }));
            StackPanel(spacing: 8, visible: open, content: content);
        });
    }

    // ---- The box -------------------------------------------------------------------------------------------------

    /// <summary>The element's box: its margin around its border around its padding around its content, with their sizes.</summary>
    private static void BoxModel(Inspector inspector)
    {
        var details = inspector.Details;
        Layer("margin", Palette.MarginBox, () => details.Value?.Box.Margin ?? default, () =>
            Layer("border", Palette.BorderBox, () => details.Value is { } d ? new Thickness(d.Box.Border) : default, () =>
                Layer("padding", Palette.PaddingBox, () => details.Value?.Box.Padding ?? default, () =>
                    Label(() => details.Value is { Box.Content: var content } ? $"{Number(content.Width)} × {Number(content.Height)}" : "",
                        font: Palette.Code, fontSize: Palette.SmallSize, foreground: Themed(Palette.OnBox), background: Themed(Palette.ContentBox),
                        padding: new Thickness(10, 5), cornerRadius: 2, textAlignment: TextAlignment.Center, accessibilityLabel: Bind(() =>
                            details.Value is { Box.Content: var content } ? $"Content {Number(content.Width)} by {Number(content.Height)}" : "Content")))),
            horizontalAlignment: Alignment.Start, maxWidth: 380);
    }

    /// <summary>A layer of the box: its name in its corner, its four sides' widths around what it holds.</summary>
    private static void Layer(string name, Func<Theme, Color> color, Func<Thickness> sides, Content inner, Alignment? horizontalAlignment = null,
        float? maxWidth = null)
    {
        Grid(columns: [Auto, Fill(), Auto], rows: [Auto, Fill(), Auto], columnSpacing: 6, rowSpacing: 1, padding: new Thickness(6, 3),
            background: Themed(color), borderBrush: Themed(Palette.BoxEdge), borderWidth: 1, cornerRadius: 3,
            horizontalAlignment: horizontalAlignment ?? Alignment.Stretch, maxWidth: maxWidth ?? float.PositiveInfinity, accessibilityLabel: name,
            content: () =>
            {
                var text = Themed(Palette.OnBox);
                Label(name, fontSize: 9.5f, foreground: text, opacity: 0.75f, row: 0, column: 0);
                Label(() => Side(sides().Top), font: Palette.Code, fontSize: 10.5f, foreground: text, row: 0, column: 1,
                    horizontalAlignment: Alignment.Center, accessibilityLabel: Bind(() => $"{name} top {Number(sides().Top)}"));
                Label(() => Side(sides().Left), font: Palette.Code, fontSize: 10.5f, foreground: text, row: 1, column: 0,
                    verticalAlignment: Alignment.Center, accessibilityLabel: Bind(() => $"{name} left {Number(sides().Left)}"));
                Box(row: 1, column: 1, content: inner);
                Label(() => Side(sides().Right), font: Palette.Code, fontSize: 10.5f, foreground: text, row: 1, column: 2,
                    verticalAlignment: Alignment.Center, accessibilityLabel: Bind(() => $"{name} right {Number(sides().Right)}"));
                Label(() => Side(sides().Bottom), font: Palette.Code, fontSize: 10.5f, foreground: text, row: 2, column: 1,
                    horizontalAlignment: Alignment.Center, accessibilityLabel: Bind(() => $"{name} bottom {Number(sides().Bottom)}"));
            });
    }

    /// <summary>A side's width as the box shows it: a dash for none, as browsers' tools do.</summary>
    private static string Side(float width) => width == 0 ? "–" : Number(width);

    private static string Number(float value) => value.ToString("0.##", CultureInfo.InvariantCulture);

    // ---- Properties and bindings -----------------------------------------------------------------------------------

    /// <summary>A line of the properties: a group's heading (no name), or a property of the group.</summary>
    private sealed record PropertyLine(string Key, string Group, string? Name);

    private static void Properties(Inspector inspector)
    {
        var details = inspector.Details;
        StackPanel(spacing: 3, content: () =>
            For(() => LinesOf(details.Value), line =>
            {
                if (line.Name is not { } name)
                {
                    Label(line.Group, fontSize: Palette.SmallSize, fontWeight: 600, foreground: Themed(t => t.SecondaryForeground),
                        margin: new Thickness(0, 6, 0, 1));
                    return;
                }
                Grid(columns: [GridLength.Pixels(130), Fill()], columnSpacing: 10, padding: new Thickness(8, 0, 0, 0), content: () =>
                {
                    Label(name, fontSize: Palette.SmallSize, foreground: Themed(t => t.SecondaryForeground), maxLines: 1, column: 0);
                    // The value as the last fetch gave it, in the same row while the property is there.
                    Label(() => ValueOf(details.Value, line.Group, name), font: Palette.Code, fontSize: Palette.SmallSize,
                        wrapping: TextWrapping.Wrap, column: 1);
                });
            }, key: line => line.Key));
    }

    private static List<PropertyLine> LinesOf(ElementDetails? details)
    {
        var lines = new List<PropertyLine>();
        if (details is null) return lines;
        string? group = null;
        foreach (var property in details.Properties)
        {
            if (property.Group != group)
            {
                group = property.Group;
                lines.Add(new PropertyLine("group:" + group, group, null));
            }
            lines.Add(new PropertyLine(group + ":" + property.Name, group, property.Name));
        }
        return lines;
    }

    private static string ValueOf(ElementDetails? details, string group, string name)
    {
        if (details is null) return "";
        foreach (var property in details.Properties)
        {
            if (property.Group == group && property.Name == name) return property.Value;
        }
        return "";
    }

    private static void Bindings(Inspector inspector)
    {
        var details = inspector.Details;
        Show(() => details.Value is { Bindings.Count: > 0 },
            then: () => StackPanel(spacing: 2, content: () =>
                For(() => KeysOf(details.Value), key =>
                    Grid(columns: [Fill(), Auto], columnSpacing: 10, content: () =>
                    {
                        Label(() => BindingAt(details.Value, key)?.Sets ?? "", fontSize: Palette.SmallSize, wrapping: TextWrapping.Wrap, column: 0);
                        Label(() => BindingAt(details.Value, key) is { } binding
                                ? $"ran {binding.Runs}× · reads {binding.Reads}"
                                : "",
                            font: Palette.Code, fontSize: Palette.SmallSize, foreground: Themed(t => t.SecondaryForeground), column: 1);
                    }), key: key => key)),
            otherwise: () => Label("None: nothing of it follows a signal.", fontSize: Palette.SmallSize, foreground: Themed(t => t.SecondaryForeground)));
    }

    /// <summary>A key for each binding: what it sets, and which of those setting the same it is.</summary>
    private static List<string> KeysOf(ElementDetails? details)
    {
        var keys = new List<string>();
        if (details is null) return keys;
        var seen = new Dictionary<string, int>();
        foreach (var binding in details.Bindings)
        {
            var n = seen.GetValueOrDefault(binding.Sets);
            seen[binding.Sets] = n + 1;
            keys.Add(n.ToString(CultureInfo.InvariantCulture) + ":" + binding.Sets);
        }
        return keys;
    }

    private static ElementBinding? BindingAt(ElementDetails? details, string key)
    {
        if (details is null) return null;
        var colon = key.IndexOf(':', StringComparison.Ordinal);
        var n = int.Parse(key.AsSpan(0, colon), CultureInfo.InvariantCulture);
        var sets = key[(colon + 1)..];
        foreach (var binding in details.Bindings)
        {
            if (binding.Sets == sets && n-- == 0) return binding;
        }
        return null;
    }
}

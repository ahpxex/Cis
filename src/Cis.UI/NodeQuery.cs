using System.Globalization;
using System.Text;
using Cis.Platform;

namespace Cis.UI;

/// <summary>How a <see cref="NodeQuery"/>'s label is compared with a node's.</summary>
public enum LabelMatch
{
    /// <summary>The node's label is the label sought, character for character.</summary>
    Exact,

    /// <summary>The node's label starts with the label sought.</summary>
    Prefix,

    /// <summary>The node's label has the label sought in it.</summary>
    Contains,
}

/// <summary>
/// What is sought in a window's accessibility tree, as assistive technology reads it: a node read as
/// <see cref="Label"/> (compared as <see cref="Match"/> says), with <see cref="Role"/>, reading as <see cref="Value"/>
/// (its text, or a range's number as <see cref="FormatRangeValue"/> writes it), and checked, selected, expanded or at
/// a level as those say. Each is sought only if given; one with none of them accepts every node.
/// </summary>
/// <remarks>
/// The automation commands (<c>find</c>, <c>wait</c>, <c>click</c> and the rest) and the testing library's locators
/// both seek with it, so a script and a test agree on what a node is and say the same when none is: what is sought
/// (<see cref="ToString"/>), and the nodes close to it with how each differs (<see cref="Near"/>).
/// </remarks>
public sealed record NodeQuery
{
    /// <summary>The label sought, or null for any.</summary>
    public string? Label { get; init; }

    /// <summary>How <see cref="Label"/> is compared with a node's label.</summary>
    public LabelMatch Match { get; init; }

    /// <summary>The role sought, or null for any.</summary>
    public AccessibilityRole? Role { get; init; }

    /// <summary>
    /// The value sought, or null for any: a node's text value, or for one with a range (a slider, a progress bar) its
    /// number as <see cref="FormatRangeValue"/> writes it.
    /// </summary>
    public string? Value { get; init; }

    /// <summary>Whether the node sought is checked, or null for either.</summary>
    public bool? Checked { get; init; }

    /// <summary>Whether the node sought is selected, or null for either.</summary>
    public bool? Selected { get; init; }

    /// <summary>Whether the node sought is expanded (true) or collapsed (false); either is only one that can expand. Null for any.</summary>
    public bool? Expanded { get; init; }

    /// <summary>The level sought (an outline's row), or null for any.</summary>
    public int? Level { get; init; }

    /// <summary>A query for nodes read as <paramref name="label"/>, with <paramref name="role"/> if given.</summary>
    public static NodeQuery For(string? label, AccessibilityRole? role = null) => new() { Label = label, Role = role };

    /// <summary>A range's value as a query's <see cref="Value"/> is compared with it: at most three decimals, invariant.</summary>
    public static string FormatRangeValue(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);

    /// <summary>Whether <paramref name="node"/> is what is sought.</summary>
    public bool Accepts(IAccessibilityNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        return RoleMatches(node) && LabelMatches(node) && Differs(node) is null;
    }

    /// <summary>
    /// The nodes close to what is sought, when none is it, each described (<see cref="WindowDriver.DescribeNode(IAccessibilityNode)"/>)
    /// with how it differs: read as sought but in another state or with another role; or, by its label, read as it but
    /// for case, valued as it (a combo box shows its choice, but is read as its own name), with it in its label, or with
    /// its label part of it. At most <paramref name="limit"/>, in the order given.
    /// </summary>
    public List<string> Near(IEnumerable<IAccessibilityNode> nodes, int limit = 8)
    {
        ArgumentNullException.ThrowIfNull(nodes);
        var near = new List<string>();
        foreach (var node in nodes)
        {
            if (near.Count == limit) break;
            if (Why(node) is not { } why) continue;
            near.Add($"{WindowDriver.DescribeNode(node)}: {why}");
        }
        return near;
    }

    /// <summary>What is sought, in words: <c>read as "Save" with role Button, not checked</c>.</summary>
    public override string ToString()
    {
        var text = new StringBuilder();
        if (Label is not null)
        {
            text.Append("read as ");
            text.Append(Describe(Match));
            text.Append('"').Append(Label).Append('"');
            if (Role is { } r) text.Append(" with role ").Append(r);
        }
        else if (Role is { } r)
        {
            text.Append("with role ").Append(r);
        }
        else
        {
            text.Append("any node");
        }
        if (Value is not null) text.Append(" valued \"").Append(Value).Append('"');
        if (Checked is { } c) text.Append(c ? ", checked" : ", not checked");
        if (Selected is { } chosen) text.Append(chosen ? ", selected" : ", not selected");
        if (Expanded is { } open) text.Append(open ? ", expanded" : ", collapsed");
        if (Level is { } level) text.Append(CultureInfo.InvariantCulture, $", at level {level}");
        return text.ToString();
    }

    private bool RoleMatches(IAccessibilityNode node) => Role is not { } role || node.Role == role;

    private bool LabelMatches(IAccessibilityNode node) => Label is null || Matches(node.Label, Label, Match);

    /// <summary>Whether <paramref name="text"/> (a label, a value; none is empty) is <paramref name="sought"/> as <paramref name="match"/> says.</summary>
    public static bool Matches(string? text, string sought, LabelMatch match)
    {
        ArgumentNullException.ThrowIfNull(sought);
        text ??= "";
        return match switch
        {
            LabelMatch.Prefix => text.StartsWith(sought, StringComparison.Ordinal),
            LabelMatch.Contains => text.Contains(sought, StringComparison.Ordinal),
            _ => text == sought,
        };
    }

    /// <summary>How <paramref name="match"/> reads before what is sought: "starting with ", "containing ", or nothing.</summary>
    public static string Describe(LabelMatch match) =>
        match switch { LabelMatch.Prefix => "starting with ", LabelMatch.Contains => "containing ", _ => "" };

    /// <summary>How <paramref name="node"/> differs from the state sought (value, checked, selected, expanded, level), or null if it doesn't.</summary>
    private string? Differs(IAccessibilityNode node)
    {
        if (Checked is { } c && ((node.States & AccessibilityStates.Checked) != 0) != c) return c ? "not checked" : "checked";
        if (Selected is { } chosen && ((node.States & AccessibilityStates.Selected) != 0) != chosen) return chosen ? "not selected" : "selected";
        // Expanded or collapsed: only an item with items under it is either.
        if (Expanded is { } open)
        {
            if ((node.States & AccessibilityStates.Expandable) == 0) return "not expandable";
            if (((node.States & AccessibilityStates.Expanded) != 0) != open) return open ? "collapsed" : "expanded";
        }
        if (Level is { } level && node.Level != level) return string.Create(CultureInfo.InvariantCulture, $"at level {node.Level}, not {level}");
        if (Value is null || node.Value == Value) return null;
        if (node.Range is { } range && FormatRangeValue(range.Value) == Value) return null;
        var shown = node.Range is { } r ? FormatRangeValue(r.Value) : node.Value ?? "";
        return $"valued \"{shown}\", not \"{Value}\"";
    }

    private string? Why(IAccessibilityNode node)
    {
        if (LabelMatches(node))
        {
            // A role alone matches every node's label: only the role's own nodes are close.
            if (!RoleMatches(node)) return Label is null ? null : $"role {node.Role}, not {Role}";
            return Differs(node);
        }
        if (Label is not { Length: > 0 } sought || !RoleMatches(node)) return null;
        var label = node.Label ?? "";
        return label.Equals(sought, StringComparison.OrdinalIgnoreCase) ? "the label but for case"
            : node.Value == sought ? $"valued \"{sought}\": find it by its label, or add value=\"{sought}\" to a role"
            : Match != LabelMatch.Contains && label.Length > 0 && label.Contains(sought, StringComparison.OrdinalIgnoreCase) ? "has it in its label (match=contains)"
            : label.Length >= 3 && sought.Contains(label, StringComparison.OrdinalIgnoreCase) ? "its label is part of it"
            : null;
    }
}

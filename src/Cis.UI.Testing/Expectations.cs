using System.Globalization;
using System.Runtime.CompilerServices;
using Cis.Platform;

namespace Cis.UI.Testing;

/// <summary>
/// Expectations of what a window shows, which wait until they hold: <c>Expect(locator).ToHaveValue("2")</c>. Bring
/// them in with <c>using static Cis.UI.Testing.Expectations;</c>.
/// </summary>
public static class Expectations
{
    /// <summary>Expectations of what <paramref name="locator"/> finds.</summary>
    public static LocatorExpectations Expect(Locator locator)
    {
        ArgumentNullException.ThrowIfNull(locator);
        return new LocatorExpectations(locator, negated: false);
    }

    /// <summary>Expectations of the session's window as a whole: its layout, its pixels.</summary>
    public static SessionExpectations Expect(AppSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        return new SessionExpectations(session);
    }
}

/// <summary>
/// Expectations of what a locator finds. Each waits, running the app's work and the frames that follow, until it holds
/// (<see cref="AppSessionOptions.Timeout"/> unless given), then fails naming what it expected and what there was. One
/// about a node's state expects exactly one node, as an action does; <see cref="Not"/> expects the opposite state of
/// that one node, and the opposite of being shown or of a count.
/// </summary>
public sealed class LocatorExpectations
{
    private readonly Locator _locator;
    private readonly bool _negated;

    internal LocatorExpectations(Locator locator, bool negated)
    {
        _locator = locator;
        _negated = negated;
    }

    /// <summary>The opposite expectations: <c>Expect(box).Not.ToBeChecked()</c>.</summary>
    public LocatorExpectations Not => new(_locator, !_negated);

    private AppSession Session => _locator.Session;

    /// <summary>Expects one node, shown in the window (<see cref="Locator.IsShown"/>); negated, none shown.</summary>
    public void ToBeVisible(TimeSpan? timeout = null) => Shown(!_negated, timeout);

    /// <summary>Expects nothing shown: no node found, or none of those found shown; negated, one shown.</summary>
    public void ToBeHidden(TimeSpan? timeout = null) => Shown(_negated, timeout);

    private void Shown(bool shown, TimeSpan? timeout) =>
        Wait(shown ? "to be visible" : "to be hidden", () =>
        {
            var nodes = _locator.All();
            var showing = nodes.Where(node => Locator.IsShown(node, Session.Window)).ToList();
            if (shown)
            {
                if (nodes.Count == 0) return _locator.FindOne().Missing;
                if (nodes.Count > 1) return _locator.FindOne().Missing;
                return showing.Count == 1 ? null : $"it isn't shown: {WindowDriver.DescribeNode(nodes[0])} is outside the window, or scrolled out of sight.";
            }
            return showing.Count == 0 ? null : $"{(showing.Count == 1 ? "it is" : $"{showing.Count} are")} shown: {string.Join("; ", showing.Select(WindowDriver.DescribeNode))}";
        }, timeout);

    /// <summary>Expects <paramref name="count"/> nodes found; negated, any other number.</summary>
    public void ToHaveCount(int count, TimeSpan? timeout = null) =>
        Wait(string.Create(CultureInfo.InvariantCulture, $"to number {count}"), () =>
        {
            var nodes = _locator.All();
            return (nodes.Count == count) != _negated
                ? null
                : string.Create(CultureInfo.InvariantCulture, $"there are {nodes.Count}{(nodes.Count == 0 ? "" : $":\n  {string.Join("\n  ", nodes.Select(WindowDriver.DescribeNode))}")}");
        }, timeout);

    /// <summary>
    /// Expects the nodes found, in reading order, to be read as <paramref name="labels"/>, one each: a list's rows, a
    /// shelf's books, the matches of a search. Negated, read as anything else (other labels, more, fewer, another order).
    /// </summary>
    public void ToHaveLabels(params string?[] labels)
    {
        ArgumentNullException.ThrowIfNull(labels);
        Wait($"to be read as {DescribeLabels(labels)}", () =>
        {
            var nodes = _locator.All();
            return nodes.Select(node => node.Label).SequenceEqual(labels) != _negated
                ? null
                : nodes.Count == 0 ? "there are none" : $"they are read as {DescribeLabels([.. nodes.Select(node => node.Label)])}";
        }, null);
    }

    private static string DescribeLabels(string?[] labels) =>
        labels.Length == 0 ? "nothing" : string.Join(", ", labels.Select(label => label is null ? "(no name)" : $"\"{label}\""));

    /// <summary>
    /// Expects the node's value to be <paramref name="value"/>: a field's text, a pop-up button's choice, a progress
    /// bar's words for where it is, or a range's number as <see cref="NodeQuery.FormatRangeValue"/> writes it (as a
    /// query's <see cref="NodeQuery.Value"/> is compared).
    /// </summary>
    public void ToHaveValue(string? value, TimeSpan? timeout = null) =>
        Node($"to have the value {(value is null ? "none" : WindowDriver.DescribeValue(value))}", node => HasValue(node, value),
            node => $"its value is {DescribeValue(node, value)}", timeout);

    /// <summary>
    /// Expects the node's value (a field's text, a text area's whole text) to start with or contain
    /// <paramref name="value"/>, as <paramref name="match"/> says: for a long text, the part that matters.
    /// </summary>
    public void ToHaveValue(string value, LabelMatch match, TimeSpan? timeout = null)
    {
        ArgumentNullException.ThrowIfNull(value);
        Node($"to have a value {NodeQuery.Describe(match)}{WindowDriver.DescribeValue(value)}", node => NodeQuery.Matches(node.Value, value, match),
            node => $"its value is {DescribeValue(node, match == LabelMatch.Contains ? null : value)}", timeout);
    }

    /// <summary>Expects the node's range (a slider's, a progress bar's) to be at <paramref name="value"/>, to three decimals.</summary>
    public void ToHaveValue(double value, TimeSpan? timeout = null)
    {
        var sought = NodeQuery.FormatRangeValue(value);
        Node($"to have the range value {sought}", node => node.Range is { } range && NodeQuery.FormatRangeValue(range.Value) == sought,
            node => node.Range is null ? "it has no range" : $"its value is {DescribeValue(node)}", timeout);
    }

    /// <summary>Expects the node to be read as <paramref name="label"/> (its accessible name).</summary>
    public void ToHaveLabel(string? label, TimeSpan? timeout = null) =>
        Node($"to be read as \"{label}\"", node => node.Label == label, node => $"it is read as \"{node.Label}\"", timeout);

    /// <summary>Expects the node to be read as starting with or containing <paramref name="label"/>, as <paramref name="match"/> says.</summary>
    public void ToHaveLabel(string label, LabelMatch match, TimeSpan? timeout = null)
    {
        ArgumentNullException.ThrowIfNull(label);
        Node($"to be read as {NodeQuery.Describe(match)}\"{label}\"", node => NodeQuery.Matches(node.Label, label, match),
            node => $"it is read as \"{node.Label}\"", timeout);
    }

    /// <summary>Expects the node to be checked (a check box, a switch, a toggle button, a menu item's tick).</summary>
    public void ToBeChecked(TimeSpan? timeout = null) => State("to be checked", AccessibilityStates.Checked, timeout);

    /// <summary>Expects the node to be selected (a list's item, a tab, a radio button).</summary>
    public void ToBeSelected(TimeSpan? timeout = null) => State("to be selected", AccessibilityStates.Selected, timeout);

    /// <summary>Expects the node to be expanded (a disclosure, a tree's item, a pop-up button with its menu open).</summary>
    public void ToBeExpanded(TimeSpan? timeout = null) => State("to be expanded", AccessibilityStates.Expanded, timeout);

    /// <summary>Expects the node to have the keyboard.</summary>
    public void ToBeFocused(TimeSpan? timeout = null) => State("to have the keyboard", AccessibilityStates.Focused, timeout);

    /// <summary>Expects the node to be disabled.</summary>
    public void ToBeDisabled(TimeSpan? timeout = null) => State("to be disabled", AccessibilityStates.Disabled, timeout);

    /// <summary>Expects the node to be enabled.</summary>
    public void ToBeEnabled(TimeSpan? timeout = null) =>
        Node("to be enabled", node => (node.States & AccessibilityStates.Disabled) == 0,
            node => (node.States & AccessibilityStates.Disabled) == 0 ? "it is enabled" : "it is disabled", timeout);

    /// <summary>
    /// Expects the node, as the window draws it, to match the baseline <c>name.png</c> in the <c>Snapshots</c> folder
    /// beside the test's source file (see <see cref="Screenshots"/>): the window's pixels under its bounds.
    /// </summary>
    public void ToMatchScreenshot(string name, int tolerance = 1, [CallerFilePath] string callerFile = "")
    {
        ArgumentNullException.ThrowIfNull(name);
        if (_negated) throw new InvalidOperationException("A screenshot is expected to match its baseline, not to differ from it.");
        Session.Step($"Expect {_locator} to match the screenshot \"{name}\"", () =>
        {
            Session.Frames();
            var node = _locator.Node;
            var view = Session.View;
            var scale = Session.Window.Scale;
            var bounds = node.Bounds;
            var area = new PixelRect((int)MathF.Floor(bounds.X * scale), (int)MathF.Floor(bounds.Y * scale),
                (int)MathF.Ceiling(bounds.Right * scale) - (int)MathF.Floor(bounds.X * scale), (int)MathF.Ceiling(bounds.Bottom * scale) - (int)MathF.Floor(bounds.Y * scale));
            var (pixels, width, height) = Screenshots.Crop(view.Pixels, view.PixelWidth, view.PixelHeight, area);
            if (width == 0 || height == 0) throw new ExpectationException($"{WindowDriver.DescribeNode(node)} isn't in the window: there is nothing of it to compare.");
            Screenshots.Match(SnapshotFolder(callerFile), name, pixels, width, height, tolerance);
        });
    }

    internal static string SnapshotFolder(string callerFile) => Path.Combine(Path.GetDirectoryName(callerFile) ?? "", "Snapshots");

    private static bool HasValue(IAccessibilityNode node, string? value) =>
        node.Value == value || (value is not null && node.Range is { } range && NodeQuery.FormatRangeValue(range.Value) == value);

    /// <summary>
    /// The node's value in a failure: quoted on one line, and if long, the part around where it first differs from
    /// <paramref name="expected"/> (when given), with what was expected there, rather than its start.
    /// </summary>
    private static string DescribeValue(IAccessibilityNode node, string? expected = null)
    {
        if (node.Range is { } range)
            return node.Value is null ? NodeQuery.FormatRangeValue(range.Value) : $"{WindowDriver.DescribeValue(node.Value)} ({NodeQuery.FormatRangeValue(range.Value)})";
        if (node.Value is not { } value) return "none";
        if (expected is null || (value.Length <= WindowDriver.ValueShown && expected.Length <= WindowDriver.ValueShown))
            return WindowDriver.DescribeValue(value);
        var at = 0;
        while (at < value.Length && at < expected.Length && value[at] == expected[at]) at++;
        // A little of what is the same before it, so the difference is seen in its place.
        var from = Math.Max(0, at - 20);
        return string.Create(CultureInfo.InvariantCulture,
            $"{WindowDriver.DescribeValue(value, from)}, which differs from what is expected at character {at}: {WindowDriver.DescribeValue(expected, from)}");
    }

    private void State(string expectation, AccessibilityStates state, TimeSpan? timeout) =>
        Node(expectation, node => (node.States & state) != 0, node => $"it is{((node.States & state) != 0 ? "" : " not")}", timeout);

    /// <summary>Waits for one node found, of which <paramref name="holds"/> says what is expected (or, negated, isn't).</summary>
    private void Node(string expectation, Func<IAccessibilityNode, bool> holds, Func<IAccessibilityNode, string> actual, TimeSpan? timeout) =>
        Wait(expectation, () =>
        {
            var (node, missing) = _locator.FindOne();
            if (node is null) return missing;
            return holds(node) != _negated ? null : $"{actual(node)}: {WindowDriver.DescribeNode(node)}";
        }, timeout);

    private void Wait(string expectation, Func<string?> attempt, TimeSpan? timeout)
    {
        var what = $"Expecting {_locator} {(_negated ? "not " : "")}{expectation}";
        Session.Step(what, () => Session.Await(attempt, timeout, what));
    }
}

/// <summary>Expectations of a session's window as a whole.</summary>
public sealed class SessionExpectations
{
    private readonly AppSession _session;

    internal SessionExpectations(AppSession session) => _session = session;

    /// <summary>Expects the window's layout to have no problems (<see cref="Window.AuditLayout"/>), as laid out once its frames are done.</summary>
    public void ToHaveNoLayoutProblems() =>
        _session.Step("Expect the layout to have no problems", () =>
        {
            _session.Frames();
            var problems = _session.Window.AuditLayout();
            if (problems.Count > 0)
            {
                throw new ExpectationException(string.Create(CultureInfo.InvariantCulture,
                    $"The window's layout has {problems.Count} problem{(problems.Count == 1 ? "" : "s")}:\n{string.Join("\n", problems)}\n{_session.Window.DescribeLayout()}"));
            }
        });

    /// <summary>
    /// Expects the window, as drawn once its frames are done, to match the baseline <c>name.png</c> in the
    /// <c>Snapshots</c> folder beside the test's source file (see <see cref="Screenshots"/>).
    /// </summary>
    public void ToMatchScreenshot(string name, int tolerance = 1, [CallerFilePath] string callerFile = "")
    {
        ArgumentNullException.ThrowIfNull(name);
        _session.Step($"Expect the window to match the screenshot \"{name}\"", () =>
        {
            _session.Frames();
            var view = _session.View;
            Screenshots.Match(LocatorExpectations.SnapshotFolder(callerFile), name, view.Pixels, view.PixelWidth, view.PixelHeight, tolerance);
        });
    }
}

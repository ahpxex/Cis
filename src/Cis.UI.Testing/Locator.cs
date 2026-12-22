using System.Globalization;
using Cis.Platform;

namespace Cis.UI.Testing;

/// <summary>
/// What a test means in the window, by what assistive technology reads it as: a <see cref="NodeQuery"/>, perhaps
/// within what another locator finds, perhaps the nth of what it finds. It holds no node: every use finds anew, so a
/// node removed and built again (a row given another item, a page shown again) is found as it is now.
/// </summary>
/// <remarks>
/// <para>
/// An action (<see cref="Click"/>, <see cref="Fill"/>, …) first waits for what it acts on: exactly one node, enabled,
/// and the thing at its middle (scrolled into view first, as its user would, if it is scrolled away). Then it sends the
/// input the user's would, and produces the frames that follow. Reading (<see cref="Count"/>, <see cref="Value"/>, …)
/// doesn't wait; an expectation (<see cref="Expectations.Expect(Locator)"/>) does.
/// </para>
/// <para>Like the session, use it on the test's thread, the app's UI thread.</para>
/// </remarks>
public sealed class Locator
{
    /// <summary>The roles whose nodes clip what they hold to their own bounds: what is outside them isn't shown.</summary>
    private static readonly AccessibilityRole[] s_clipping =
        [AccessibilityRole.ScrollArea, AccessibilityRole.List, AccessibilityRole.Tree, AccessibilityRole.Table, AccessibilityRole.Menu];

    private readonly Locator? _scope;
    private readonly int? _index;
    private readonly Locator[] _has;

    internal Locator(AppSession session, NodeQuery query, Locator? scope, int? index, Locator[]? has = null)
    {
        Session = session;
        Query = query;
        _scope = scope;
        _index = index;
        _has = has ?? [];
    }

    public AppSession Session { get; }

    /// <summary>What the locator seeks, before its scope and index.</summary>
    public NodeQuery Query { get; }

    // ---- Narrowing ---------------------------------------------------------------------------------------------

    /// <summary>What is read with <paramref name="role"/> (and as <paramref name="label"/>, in the state, if given) inside what this locator finds.</summary>
    public Locator GetByRole(AccessibilityRole role, string? label = null, LabelMatch match = LabelMatch.Exact, string? value = null,
        bool? @checked = null, bool? selected = null, bool? expanded = null, int? level = null) =>
        Locate(new NodeQuery { Role = role, Label = label, Match = match, Value = value, Checked = @checked, Selected = selected, Expanded = expanded, Level = level });

    /// <summary>What is read as <paramref name="label"/> inside what this locator finds.</summary>
    public Locator GetByLabel(string label, LabelMatch match = LabelMatch.Exact)
    {
        ArgumentNullException.ThrowIfNull(label);
        return Locate(new NodeQuery { Label = label, Match = match });
    }

    /// <summary>The text that reads <paramref name="text"/> inside what this locator finds.</summary>
    public Locator GetByText(string text, LabelMatch match = LabelMatch.Exact)
    {
        ArgumentNullException.ThrowIfNull(text);
        return Locate(new NodeQuery { Role = AccessibilityRole.Text, Label = text, Match = match });
    }

    /// <summary>What <paramref name="query"/> accepts inside what this locator finds.</summary>
    public Locator Locate(NodeQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);
        return new Locator(Session, query, this, null);
    }

    /// <summary>
    /// The <paramref name="index"/>th of what this locator finds, in reading order, from 0; a negative one counts from
    /// the end (-1 is the last).
    /// </summary>
    public Locator Nth(int index) => new(Session, Query, _scope, index, _has);

    /// <summary>
    /// Those of what this locator finds that hold something <paramref name="inner"/> finds: the row holding the text
    /// "Pears" is <c>list.GetByRole(AccessibilityRole.ListItem).Has(session.GetByText("Pears"))</c>, for a row read by
    /// what is in it rather than by a name of its own.
    /// </summary>
    public Locator Has(Locator inner)
    {
        ArgumentNullException.ThrowIfNull(inner);
        if (!ReferenceEquals(inner.Session, Session)) throw new ArgumentException("The inner locator is another session's.", nameof(inner));
        if (_index is not null) throw new InvalidOperationException("Narrow by what a node holds before picking one by its index (Has, then Nth).");
        return new Locator(Session, Query, _scope, null, [.. _has, inner]);
    }

    /// <summary>The first of what this locator finds.</summary>
    public Locator First => Nth(0);

    /// <summary>The last of what this locator finds.</summary>
    public Locator Last => Nth(-1);

    /// <summary>What the locator finds, in words: <c>read as "Save" with role Button inside read as "Toolbar"</c>.</summary>
    public override string ToString()
    {
        var text = Query.ToString();
        foreach (var inner in _has) text += $", holding {inner}";
        if (_index is { } index)
        {
            text = index switch
            {
                0 => $"the first {text}",
                -1 => $"the last {text}",
                < 0 => string.Create(CultureInfo.InvariantCulture, $"number {-index} from the end of those {text}"),
                _ => string.Create(CultureInfo.InvariantCulture, $"number {index} (from 0) of those {text}"),
            };
        }
        return _scope is null ? text : $"{text}, inside {_scope}";
    }

    // ---- Finding -----------------------------------------------------------------------------------------------

    /// <summary>The nodes it finds among <paramref name="nodes"/> (the window's, in reading order).</summary>
    internal List<IAccessibilityNode> Resolve(List<IAccessibilityNode> nodes)
    {
        var found = nodes.Where(Query.Accepts);
        if (_scope is not null)
        {
            var scopes = _scope.Resolve(nodes);
            found = found.Where(node => scopes.Any(scope => Inside(node, scope)));
        }
        foreach (var inner in _has)
        {
            var held = inner.Resolve(nodes);
            found = found.Where(node => held.Any(each => Inside(each, node)));
        }
        var list = found.ToList();
        if (_index is not { } index) return list;
        var at = index < 0 ? list.Count + index : index;
        return at >= 0 && at < list.Count ? [list[at]] : [];
    }

    private static bool Inside(IAccessibilityNode node, IAccessibilityNode scope)
    {
        for (var each = node.Parent; each is not null; each = each.Parent)
        {
            if (ReferenceEquals(each, scope)) return true;
        }
        return false;
    }

    /// <summary>The one node it finds now, or why there isn't one: none (with what is close and the tree) or several.</summary>
    internal (IAccessibilityNode? Node, string? Missing) FindOne()
    {
        var driver = Session.Driver;
        var nodes = driver.Nodes();
        var found = Resolve(nodes);
        if (found.Count == 1) return (found[0], null);
        if (found.Count > 1)
        {
            return (null, string.Create(CultureInfo.InvariantCulture,
                $"{found.Count} nodes are {this}:\n  {string.Join("\n  ", found.Select(WindowDriver.DescribeNode))}\nNarrow it: a role, a state, a locator it is inside (outer.GetByRole(...)), what it holds (Has), or Nth."));
        }
        if (_scope is null && _index is null && _has.Length == 0) return (null, driver.DescribeSearch(Query, found, nodes));
        // What it is inside missing is the thing to say: what is near it, not near what is looked for inside it.
        if (_scope is not null && _scope.Resolve(nodes).Count == 0)
            return (null, $"What it is inside isn't there. {_scope.FindOne().Missing}");
        // Picked by index, there may be some, just fewer than the index needs.
        var all = _index is null ? this : new Locator(Session, Query, _scope, null, _has);
        var count = _index is null ? 0 : all.Resolve(nodes).Count;
        var what = count == 0
            ? $"Nothing is {all}."
            : string.Create(CultureInfo.InvariantCulture,
                $"Only {count} {(count == 1 ? "node is" : "nodes are")} {all}, so none is {(_index < 0 ? $"number {-_index} from the end" : $"number {_index} (from 0)")}.");
        var near = Query.Near(nodes);
        return (null, $"{what}{(near.Count > 0 ? $"\nClose to it:\n  {string.Join("\n  ", near)}" : "")}{driver.DescribeModal()}\nThe window has:\n{driver.DescribeTree()}");
    }

    /// <summary>The one node it finds now, without waiting.</summary>
    /// <exception cref="ExpectationException">None is found, or more than one is.</exception>
    public IAccessibilityNode Node => FindOne() is ({ } node, _) ? node : throw new ExpectationException(FindOne().Missing!);

    /// <summary>How many nodes it finds now.</summary>
    public int Count => Resolve(Session.Driver.Nodes()).Count;

    /// <summary>The nodes it finds now, in reading order.</summary>
    public IReadOnlyList<IAccessibilityNode> All() => Resolve(Session.Driver.Nodes());

    /// <summary>The one node's label (its accessible name), now.</summary>
    public string? Label => Node.Label;

    /// <summary>
    /// The one node's value, now: a field's text, a pop-up button's choice, a progress bar's words for where it is; for a
    /// range without words, its number as <see cref="NodeQuery.FormatRangeValue"/> writes it.
    /// </summary>
    public string? Value => Node is var node && node.Value is null && node.Range is { } range ? NodeQuery.FormatRangeValue(range.Value) : node.Value;

    /// <summary>The one node's range value (a slider's, a progress bar's), now; null when it has no range.</summary>
    public double? RangeValue => Node.Range?.Value;

    /// <summary>Whether it finds one node, shown in the window (see <see cref="IsShown"/>), now.</summary>
    public bool IsVisible => FindOne().Node is { } node && IsShown(node, Session.Window);

    /// <summary>Whether the one node is checked, now.</summary>
    public bool IsChecked => InState(AccessibilityStates.Checked);

    /// <summary>Whether the one node is enabled, now.</summary>
    public bool IsEnabled => !InState(AccessibilityStates.Disabled);

    /// <summary>Whether the one node has the keyboard, now.</summary>
    public bool IsFocused => InState(AccessibilityStates.Focused);

    /// <summary>Whether the one node is selected, now.</summary>
    public bool IsSelected => InState(AccessibilityStates.Selected);

    /// <summary>Whether the one node is expanded, now.</summary>
    public bool IsExpanded => InState(AccessibilityStates.Expanded);

    private bool InState(AccessibilityStates state) => (Node.States & state) != 0;

    /// <summary>
    /// Whether <paramref name="node"/> shows in <paramref name="window"/>: alive, with some of its bounds inside the
    /// window and inside every scrolling area, list, tree, table and menu it is in (what scrolls out of them isn't shown).
    /// </summary>
    public static bool IsShown(IAccessibilityNode node, Window window)
    {
        ArgumentNullException.ThrowIfNull(node);
        ArgumentNullException.ThrowIfNull(window);
        if (!node.IsAlive || !window.IsOpen) return false;
        var size = window.Metrics.Size;
        var shown = node.Bounds.Intersect(new Rect(0, 0, size.Width, size.Height));
        for (var each = node.Parent; each is not null && !shown.IsEmpty; each = each.Parent)
        {
            if (Array.IndexOf(s_clipping, each.Role) >= 0) shown = shown.Intersect(each.Bounds);
        }
        return !shown.IsEmpty;
    }

    // ---- Acting ------------------------------------------------------------------------------------------------

    /// <summary>
    /// Waits for the one node to act on: found, enabled unless <paramref name="disabledToo"/>, and, when
    /// <paramref name="pointer"/>, the thing at its middle (scrolled into view first if it can be). Returns it, with
    /// the point to aim at.
    /// </summary>
    private (IAccessibilityNode Node, Point Point) Actionable(string verb, bool pointer, bool disabledToo = false, TimeSpan? timeout = null)
    {
        IAccessibilityNode? node = null;
        var point = default(Point);
        Session.Await(() =>
        {
            var (found, missing) = FindOne();
            if (found is null) return missing;
            if (!disabledToo && (found.States & AccessibilityStates.Disabled) != 0) return $"{WindowDriver.DescribeNode(found)} is disabled.";
            if (pointer)
            {
                if (!TryPoint(found, out point, out var why))
                {
                    if ((found.Actions & AccessibilityActions.ScrollIntoView) == 0) return why;
                    // Scrolled into view as its user would, then found again: scrolling may build the rows around it anew.
                    found.Perform(AccessibilityActions.ScrollIntoView);
                    Session.Frames();
                    (found, missing) = FindOne();
                    if (found is null) return missing;
                    if (!TryPoint(found, out point, out why)) return why;
                }
            }
            node = found;
            return null;
        }, timeout, $"{verb} {this}");
        return (node!, point);
    }

    private bool TryPoint(IAccessibilityNode node, out Point point, out string? why)
    {
        try
        {
            point = Session.Driver.PointOn(node);
            why = null;
            return true;
        }
        catch (InvalidOperationException ex)
        {
            point = default;
            why = ex.Message;
            return false;
        }
    }

    /// <summary>Moves the mouse to the one node's middle and clicks there, once it can be clicked.</summary>
    /// <param name="force">Clicks it even disabled: to check that clicking it does nothing.</param>
    public void Click(KeyModifiers modifiers = KeyModifiers.None, int clickCount = 1, bool force = false, TimeSpan? timeout = null) =>
        Session.Step(Describe(clickCount == 2 ? "Double-click" : "Click", modifiers), () =>
        {
            var (_, point) = Actionable("Clicking", pointer: true, disabledToo: force, timeout);
            var driver = Session.Driver;
            driver.MoveTo(point, modifiers);
            for (var click = 1; click <= clickCount && Session.Window.IsOpen; click++) driver.Click(point, modifiers, click);
            Session.Frames();
        });

    /// <summary>Clicks the one node twice, the second click counted as a double click's.</summary>
    public void DoubleClick(KeyModifiers modifiers = KeyModifiers.None, TimeSpan? timeout = null) => Click(modifiers, 2, timeout: timeout);

    /// <summary>Clicks the one node with the secondary button, as a right click opens its context menu.</summary>
    public void RightClick(KeyModifiers modifiers = KeyModifiers.None, TimeSpan? timeout = null) =>
        Session.Step(Describe("Right-click", modifiers), () =>
        {
            var (_, point) = Actionable("Right-clicking", pointer: true, disabledToo: true, timeout);
            Session.Driver.MoveTo(point, modifiers);
            Session.Driver.Click(point, modifiers, 1, PointerButtons.Secondary);
            Session.Frames();
        });

    /// <summary>Moves the mouse to the one node's middle, with no button down.</summary>
    public void Hover(TimeSpan? timeout = null) =>
        Session.Step($"Hover over {this}", () =>
        {
            var (_, point) = Actionable("Hovering over", pointer: true, disabledToo: true, timeout);
            Session.Driver.MoveTo(point);
            Session.Frames();
        });

    /// <summary>
    /// Gives the one node the keyboard: as assistive technology does (its focus action) when it has one, otherwise by
    /// clicking it.
    /// </summary>
    public void Focus(TimeSpan? timeout = null) => Session.Step($"Focus {this}", () => FocusNow(timeout));

    private void FocusNow(TimeSpan? timeout)
    {
        var (node, _) = Actionable("Focusing", pointer: false, timeout: timeout);
        if ((node.States & AccessibilityStates.Focused) != 0) return;
        if ((node.Actions & AccessibilityActions.Focus) != 0 && node.Perform(AccessibilityActions.Focus))
        {
            Session.Frames();
            return;
        }
        var (_, point) = Actionable("Focusing", pointer: true, timeout: timeout);
        Session.Driver.MoveTo(point);
        Session.Driver.Click(point);
        Session.Frames();
    }

    /// <summary>
    /// Replaces the text of the one field with <paramref name="text"/>: gives it the keyboard, selects all its text
    /// with the shortcut, and types (or, for none, deletes the selection).
    /// </summary>
    public void Fill(string text, TimeSpan? timeout = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        Session.Step($"Fill {this} with \"{text}\"", () =>
        {
            var (node, _) = Actionable("Filling", pointer: false, timeout: timeout);
            if ((node.States & AccessibilityStates.ReadOnly) != 0) throw new ExpectationException($"{WindowDriver.DescribeNode(node)} is read-only: it can't be filled.");
            FocusNow(timeout);
            var driver = Session.Driver;
            driver.PressShortcut(Key.A);
            if (text.Length > 0) driver.Type(text);
            else driver.Press(Key.Backspace);
            Session.Frames();
        });
    }

    /// <summary>Gives the one node the keyboard, then types <paramref name="text"/> where its caret is, as an input method commits it.</summary>
    public void Type(string text, TimeSpan? timeout = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        Session.Step($"Type \"{text}\" into {this}", () =>
        {
            FocusNow(timeout);
            Session.Driver.Type(text);
            Session.Frames();
        });
    }

    /// <summary>Gives the one node the keyboard, then presses and releases <paramref name="key"/>; returns whether the window used it.</summary>
    public bool Press(Key key, KeyModifiers modifiers = KeyModifiers.None, TimeSpan? timeout = null) =>
        Session.Step($"Press {AppSession.DescribeKey(key, modifiers)} in {this}", () =>
        {
            FocusNow(timeout);
            var used = Session.Driver.Press(key, modifiers);
            Session.Frames();
            return used;
        });

    /// <summary>Scrolls by <paramref name="dy"/> (logical units, positive down) with the pointer over the one node, as a wheel does.</summary>
    public void Scroll(float dy, TimeSpan? timeout = null) =>
        Session.Step(string.Create(CultureInfo.InvariantCulture, $"Scroll {dy:0.##} over {this}"), () =>
        {
            var (_, point) = Actionable("Scrolling over", pointer: true, disabledToo: true, timeout);
            Session.Driver.Scroll(point, 0, dy);
            Session.Frames();
        });

    /// <summary>
    /// Drags <paramref name="paths"/> in from outside the window, as files from the Finder, over the one node's middle,
    /// and drops them there; returns what the window did with them (<see cref="DropEffects.None"/> when it refused them).
    /// </summary>
    public DropEffects DropFiles(params string[] paths) => DropFiles(paths, DropEffects.Copy | DropEffects.Link | DropEffects.Move);

    /// <inheritdoc cref="DropFiles(string[])"/>
    /// <param name="allowed">What the source of the drag allows the drop to do with the files.</param>
    public DropEffects DropFiles(IReadOnlyList<string> paths, DropEffects allowed, TimeSpan? timeout = null)
    {
        ArgumentNullException.ThrowIfNull(paths);
        return Session.Step($"Drop {string.Join(", ", paths.Select(Path.GetFileName))} on {this}", () =>
        {
            var (_, point) = Actionable("Dropping files on", pointer: true, disabledToo: true, timeout);
            var drag = Session.View.DragFiles(paths, allowed);
            drag.MoveTo(point);
            Session.Frames();
            var effect = drag.Drop();
            Session.Frames();
            return effect;
        });
    }

    /// <summary>
    /// Selects <paramref name="words"/> in the one node's text (the <paramref name="occurrence"/>th time they come,
    /// from 0), as assistive technology moving through the text selects; null selects all of it. Waits until the text
    /// holds them.
    /// </summary>
    /// <exception cref="ExpectationException">The node has no text to select in, or the words don't come that often.</exception>
    public void SelectText(string? words = null, int occurrence = 0, TimeSpan? timeout = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(occurrence);
        Session.Step(words is null ? $"Select all the text of {this}" : $"Select \"{words}\" in {this}", () =>
        {
            var range = default(TextRange);
            Session.Await(() =>
            {
                var (node, missing) = FindOne();
                if (node is null) return missing;
                if (node.Text is not { } text) return $"{WindowDriver.DescribeNode(node)} has no text to select in.";
                var all = text.GetText(new TextRange(0, text.Length));
                if (words is null)
                {
                    range = new TextRange(0, text.Length);
                    return null;
                }
                var at = -1;
                for (var i = 0; i <= occurrence; i++)
                {
                    at = all.IndexOf(words, at + 1, StringComparison.Ordinal);
                    if (at < 0) return string.Create(CultureInfo.InvariantCulture, $"its text holds \"{words}\" {i} time{(i == 1 ? "" : "s")}, not {occurrence + 1}: {WindowDriver.DescribeNode(node)}");
                }
                range = new TextRange(at, at + words.Length);
                return null;
            }, timeout, words is null ? $"Selecting all the text of {this}" : $"Selecting \"{words}\" in {this}");
            Node.Text!.SetSelection(range);
            Session.Frames();
        });
    }

    /// <summary>The text selected in the one node now, or null when it has no text; empty with only a caret.</summary>
    public string? SelectedText => Node.Text is { } text ? text.GetText(text.Selection) : null;

    /// <summary>Scrolls whatever holds the one node until it is in view (its scroll-into-view action), as its user scrolls to it.</summary>
    public void ScrollIntoView(TimeSpan? timeout = null) =>
        Session.Step($"Scroll {this} into view", () =>
        {
            var (node, _) = Actionable("Scrolling into view", pointer: false, disabledToo: true, timeout);
            if ((node.Actions & AccessibilityActions.ScrollIntoView) != 0) node.Perform(AccessibilityActions.ScrollIntoView);
            Session.Frames();
        });

    /// <summary>Ticks the one check box, switch or toggle button if it isn't already, by clicking it; fails if the click doesn't.</summary>
    public void Check(TimeSpan? timeout = null) => SetChecked(true, timeout);

    /// <summary>Clears the one check box, switch or toggle button if it is ticked, by clicking it; fails if the click doesn't.</summary>
    public void Uncheck(TimeSpan? timeout = null) => SetChecked(false, timeout);

    private void SetChecked(bool on, TimeSpan? timeout) =>
        Session.Step($"{(on ? "Check" : "Uncheck")} {this}", () =>
        {
            var (node, _) = Actionable(on ? "Checking" : "Unchecking", pointer: false, timeout: timeout);
            if (((node.States & AccessibilityStates.Checked) != 0) == on) return;
            Click(timeout: timeout);
            Session.Await(() => FindOne().Node is { } now && ((now.States & AccessibilityStates.Checked) != 0) == on
                ? null
                : $"clicking it didn't {(on ? "check" : "uncheck")} it: {Describe(FindOne().Node)}", timeout, $"{(on ? "Checking" : "Unchecking")} {this}");
        });

    /// <summary>
    /// Chooses <paramref name="option"/> in the one node: a pop-up button (a combo box) or a menu button is opened and its
    /// menu item read as the option clicked; in a list, a radio group, a tab group, a tree or a table, the item read as it is
    /// clicked.
    /// </summary>
    /// <exception cref="ExpectationException">The node is none of those, or has no such option.</exception>
    public void SelectOption(string option, TimeSpan? timeout = null)
    {
        ArgumentNullException.ThrowIfNull(option);
        Session.Step($"Choose \"{option}\" in {this}", () =>
        {
            var (node, _) = Actionable("Choosing in", pointer: false, timeout: timeout);
            switch (node.Role)
            {
                case AccessibilityRole.PopUpButton or AccessibilityRole.MenuButton:
                    Click(timeout: timeout);
                    Session.GetByRole(AccessibilityRole.MenuItem, option).Click(timeout: timeout);
                    return;
                case AccessibilityRole.List or AccessibilityRole.RadioGroup or AccessibilityRole.TabGroup or AccessibilityRole.Tree or AccessibilityRole.Table:
                    GetByLabel(option).Click(timeout: timeout);
                    return;
                default:
                    throw new ExpectationException($"{WindowDriver.DescribeNode(node)} has no options to choose: choose in a pop-up button, menu button, list, radio group, tab group, tree or table.");
            }
        });
    }

    /// <summary>Performs the one node's <paramref name="action"/> as assistive technology does (increment, expand, show its menu, …).</summary>
    /// <exception cref="ExpectationException">The node doesn't offer the action, or refused it.</exception>
    public void Perform(AccessibilityActions action, TimeSpan? timeout = null) =>
        Session.Step($"Perform {action} on {this}", () =>
        {
            var (node, _) = Actionable($"Performing {action} on", pointer: false, disabledToo: true, timeout);
            if ((node.Actions & action) != action) throw new ExpectationException($"{WindowDriver.DescribeNode(node)} doesn't offer {action}: it offers {node.Actions}.");
            if (!node.Perform(action)) throw new ExpectationException($"{WindowDriver.DescribeNode(node)} refused {action}.");
            Session.Frames();
        });

    private string Describe(string verb, KeyModifiers modifiers) =>
        modifiers == KeyModifiers.None ? $"{verb} {this}" : $"{modifiers.ToString().Replace(", ", "+", StringComparison.Ordinal)}+{verb} {this}";

    private static string Describe(IAccessibilityNode? node) => node is null ? "it is gone" : WindowDriver.DescribeNode(node);
}

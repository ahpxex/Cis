using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Cis.Platform;

namespace Cis.UI.Automation;

// Waiting: for something to show or go, and for the window to settle.
internal sealed partial class AutomationCommands
{
    // ---- Waiting -------------------------------------------------------------------------------------------

    private async Task WaitAsync(JsonElement request, Reply reply, CancellationToken cancellation)
    {
        var query = NodeQuery.From(request, "wait for");
        var gone = Bool(request, "gone") ?? false;
        var timeout = Seconds(request, "timeout", 10);
        var window = await Ui(() => SelectWindow(request), cancellation).ConfigureAwait(false);
        var clock = Stopwatch.StartNew();
        while (true)
        {
            await SettleAsync(window, timeout - clock.Elapsed, reply, cancellation).ConfigureAwait(false);
            var found = await Ui(() => window.IsOpen
                    ? new WindowDriver(Current(window)).FindAll().Where(query.Accepts).Select(WindowDriver.DescribeNode).ToList()
                    : [],
                cancellation).ConfigureAwait(false);
            if (gone ? found.Count == 0 : found.Count > 0)
            {
                reply.Text = gone ? $"Nothing is {query.Sought}." : string.Join("\n", found);
                return;
            }
            if (clock.Elapsed >= timeout)
            {
                var tree = await Ui(() => window.IsOpen ? new WindowDriver(Current(window)).DescribeTree() : "(the window closed)", cancellation).ConfigureAwait(false);
                throw new AutomationException(string.Create(CultureInfo.InvariantCulture,
                    $"After {timeout.TotalSeconds:0.#} s, {(gone ? "something is still" : "nothing is")} {query.Sought}. The window has:\n{tree}"));
            }
            await Task.Delay(50, cancellation).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// What a request seeks in the accessibility tree: a node read as <c>label</c> (exactly, or as <c>match</c> says:
    /// "prefix" or "contains"), with <c>role</c>, reading as <c>value</c> (its text, or a slider's number as the tree
    /// writes it), and checked or selected or not as <c>checked</c> and <c>selected</c> say; each but the label only if
    /// given.
    /// </summary>
    private sealed class NodeQuery
    {
        private readonly string? _label;
        private readonly string _match;
        private readonly AccessibilityRole? _role;
        private readonly string? _value;
        private readonly bool? _checked;
        private readonly bool? _selected;
        private readonly bool? _expanded;
        private readonly int? _level;

        private NodeQuery(string? label, string match, AccessibilityRole? role, string? value, bool? isChecked, bool? selected, bool? expanded, int? level)
        {
            _selected = selected;
            _expanded = expanded;
            _level = level;
            _label = label;
            _match = match;
            _role = role;
            _value = value;
            _checked = isChecked;
        }

        public static NodeQuery From(JsonElement request, string verb)
        {
            var label = String(request, "label");
            var role = Role(request);
            if (label is null && role is null) throw new AutomationException($"Say what to {verb}: a \"label\", a \"role\", or both.");
            var match = String(request, "match") ?? "exact";
            if (match is not ("exact" or "prefix" or "contains"))
                throw new AutomationException($"A label matches \"exact\", \"prefix\" or \"contains\", not \"{match}\".");
            return new NodeQuery(label, match, role, String(request, "value"), Bool(request, "checked"), Bool(request, "selected"),
                Bool(request, "expanded"), Int(request, "level"));
        }

        public bool Accepts(IAccessibilityNode node) => RoleMatches(node) && LabelMatches(node) && Differs(node) is null;

        private bool RoleMatches(IAccessibilityNode node) => _role is not { } role || node.Role == role;

        private bool LabelMatches(IAccessibilityNode node)
        {
            if (_label is null) return true;
            var label = node.Label ?? "";
            return _match switch
            {
                "prefix" => label.StartsWith(_label, StringComparison.Ordinal),
                "contains" => label.Contains(_label, StringComparison.Ordinal),
                _ => label == _label,
            };
        }

        /// <summary>How <paramref name="node"/> differs from the state sought (value, checked, selected, expanded, level), or null if it doesn't.</summary>
        private string? Differs(IAccessibilityNode node)
        {
            if (_checked is { } c && ((node.States & AccessibilityStates.Checked) != 0) != c) return c ? "not checked" : "checked";
            if (_selected is { } chosen && ((node.States & AccessibilityStates.Selected) != 0) != chosen) return chosen ? "not selected" : "selected";
            // Expanded or collapsed: only an item with items under it is either.
            if (_expanded is { } open)
            {
                if ((node.States & AccessibilityStates.Expandable) == 0) return "not expandable";
                if (((node.States & AccessibilityStates.Expanded) != 0) != open) return open ? "collapsed" : "expanded";
            }
            if (_level is { } level && node.Level != level) return string.Create(CultureInfo.InvariantCulture, $"at level {node.Level}, not {level}");
            if (_value is null || node.Value == _value) return null;
            if (node.Range is { } range && range.Value.ToString("0.###", CultureInfo.InvariantCulture) == _value) return null;
            var shown = node.Range is { } r ? r.Value.ToString("0.###", CultureInfo.InvariantCulture) : node.Value ?? "";
            return $"valued \"{shown}\", not \"{_value}\"";
        }

        /// <summary>
        /// The nodes close to what is sought, when none is it, each described with how it differs: read as sought but
        /// in another state or with another role; or, by its label, read as it but for case, valued as it (a combo box
        /// shows its choice, but is read as its own name), with it in its label, or with its label part of it. At most
        /// eight.
        /// </summary>
        public List<string> Near(IEnumerable<IAccessibilityNode> nodes)
        {
            var near = new List<string>();
            foreach (var node in nodes)
            {
                var why = Why(node);
                if (why is null) continue;
                near.Add($"{WindowDriver.DescribeNode(node)}: {why}");
                if (near.Count == 8) break;
            }
            return near;
        }

        private string? Why(IAccessibilityNode node)
        {
            if (LabelMatches(node))
            {
                // A role alone matches every node's label: only the role's own nodes are close.
                if (!RoleMatches(node)) return _label is null ? null : $"role {node.Role}, not {_role}";
                return Differs(node);
            }
            if (_label is not { Length: > 0 } sought || !RoleMatches(node)) return null;
            var label = node.Label ?? "";
            return label.Equals(sought, StringComparison.OrdinalIgnoreCase) ? "the label but for case"
                : node.Value == sought ? $"valued \"{sought}\": find it by its label, or add value=\"{sought}\" to a role"
                : _match != "contains" && label.Length > 0 && label.Contains(sought, StringComparison.OrdinalIgnoreCase) ? "has it in its label (match=contains)"
                : label.Length >= 3 && sought.Contains(label, StringComparison.OrdinalIgnoreCase) ? "its label is part of it"
                : null;
        }

        /// <summary>What is sought, in words: "read as "Save" with role Button".</summary>
        public string Sought
        {
            get
            {
                var text = new StringBuilder();
                if (_label is not null)
                {
                    text.Append("read as ");
                    text.Append(_match switch { "prefix" => "starting with ", "contains" => "containing ", _ => "" });
                    text.Append('"').Append(_label).Append('"');
                    if (_role is { } r) text.Append(" with role ").Append(r);
                }
                else
                {
                    text.Append("with role ").Append(_role);
                }
                if (_value is not null) text.Append(" valued \"").Append(_value).Append('"');
                if (_checked is { } c) text.Append(c ? ", checked" : ", not checked");
                if (_selected is { } chosen) text.Append(chosen ? ", selected" : ", not selected");
                if (_expanded is { } open) text.Append(open ? ", expanded" : ", collapsed");
                if (_level is { } level) text.Append(CultureInfo.InvariantCulture, $", at level {level}");
                return text.ToString();
            }
        }
    }

    /// <summary>
    /// Lets the window show everything it was told: draws a frame whenever it asks for one (even while hidden) and
    /// lets the app's posted work run between, until three checks in a row find it asking for none, or asking only
    /// because something animates (which asks for every frame); or for up to <paramref name="timeout"/>.
    /// </summary>
    private async Task SettleAsync(Window window, TimeSpan timeout, Reply reply, CancellationToken cancellation)
    {
        if (timeout <= TimeSpan.Zero) return;
        var clock = Stopwatch.StartNew();
        var quiet = 0;
        while (clock.Elapsed < timeout)
        {
            var state = await Ui(() =>
            {
                if (!window.IsOpen) return (Closed: true, Busy: false, Animating: false);
                var requested = window.IsFrameRequested;
                var animating = window.IsAnimating;
                if (requested) Capture(window).DrawFrame();
                // What animates for good doesn't keep it from settling; an animation moving to a target does, until it
                // arrives, even beside one that animates for good.
                return (Closed: false, Busy: requested && (!animating || window.IsTransitioning), Animating: animating);
            }, cancellation).ConfigureAwait(false);
            if (state.Closed)
            {
                reply.Settled = true;
                return;
            }
            reply.Animating = state.Animating;
            quiet = state.Busy ? 0 : quiet + 1;
            if (quiet == 3)
            {
                reply.Settled = true;
                return;
            }
            // Work the app posted, or a reply from another thread, may still ask for a frame.
            await Task.Delay(15, cancellation).ConfigureAwait(false);
        }
        reply.Settled = false;
        reply.FrameRequests = await Ui(() => window.IsOpen ? window.DescribeFrameRequests() : null, cancellation).ConfigureAwait(false);
    }

    /// <summary>
    /// <paramref name="window"/>, laid out for what it was told last: a frame it asks for is drawn first, so what is
    /// read from it is current even right after input, or while something animates. Call on the UI thread.
    /// </summary>
    private static Window Current(Window window)
    {
        if (!window.IsOpen) throw new AutomationException("The window closed.");
        if (window.IsFrameRequested) Capture(window).DrawFrame();
        if (!window.IsOpen) throw new AutomationException("The window closed.");
        return window;
    }

    private static IViewCapture Capture(Window window) =>
        window.View as IViewCapture ?? throw new AutomationException("The window's platform doesn't draw frames for automation.");

    /// <summary>Runs <paramref name="func"/> on the UI thread.</summary>
    private Task<T> Ui<T>(Func<T> func, CancellationToken cancellation)
    {
        var dispatcher = _app.Dispatcher;
        if (dispatcher.HasShutDown) throw new AutomationException("The app stopped.");
        return dispatcher.InvokeAsync(func).WaitAsync(s_uiPatience, cancellation);
    }
}

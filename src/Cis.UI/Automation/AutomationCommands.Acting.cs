using System.Diagnostics;
using System.Globalization;
using System.Runtime.ExceptionServices;
using System.Text.Json;
using Cis.Platform;

namespace Cis.UI.Automation;

// Acting: the commands that use a window as a user would, clicking, typing, scrolling and performing actions.
internal sealed partial class AutomationCommands
{
    // ---- Acting --------------------------------------------------------------------------------------------

    /// <summary>Gives a command's input to <paramref name="window"/>, on the UI thread, and says what it did.</summary>
    private Task<string> Act(string command, Window window, JsonElement request, CancellationToken cancellation) => command switch
    {
        "perform" => Perform(window, request, cancellation),
        _ => Ui(() =>
        {
            var driver = new WindowDriver(Current(window));
            switch (command)
            {
                case "click":
                    {
                        var (point, what) = Target(window, request);
                        var button = String(request, "button") switch
                        {
                            null or "primary" or "left" => PointerButtons.Primary,
                            "secondary" or "right" => PointerButtons.Secondary,
                            var other => throw new AutomationException($"A mouse has a \"primary\" and a \"secondary\" button, not \"{other}\"."),
                        };
                        var count = Int(request, "count") ?? 1;
                        if (count is not (1 or 2)) throw new AutomationException("A click is single (count 1) or double (count 2).");
                        var modifiers = Modifiers(window, String(request, "modifiers"));
                        driver.MoveTo(point, modifiers);
                        for (var i = 1; i <= count && window.IsOpen; i++)
                        {
                            driver.Down(point, button, modifiers, i);
                            if (window.IsOpen) driver.Up(point, button, modifiers, i);
                        }
                        return $"Clicked{(count == 2 ? " twice" : "")} {what}.";
                    }
                case "move":
                    {
                        var (point, what) = Target(window, request);
                        driver.MoveTo(point, Modifiers(window, String(request, "modifiers")));
                        return $"Moved the mouse to {what}.";
                    }
                case "drag":
                    {
                        var (from, fromWhat) = Target(window, Object(request, "from"));
                        var (to, toWhat) = Target(window, Object(request, "to"));
                        driver.Drag(from, to, Int(request, "steps") ?? 8, Modifiers(window, String(request, "modifiers")));
                        return $"Dragged from {fromWhat} to {toWhat}.";
                    }
                case "scroll":
                    {
                        var (point, what) = Target(window, request);
                        var unit = String(request, "unit") switch
                        {
                            null or "points" => ScrollUnit.Logical,
                            "lines" => ScrollUnit.Line,
                            var other => throw new AutomationException($"A scroll is in \"points\" or \"lines\", not \"{other}\"."),
                        };
                        var dx = (float)(Double(request, "dx") ?? 0);
                        var dy = (float)(Double(request, "dy") ?? 0);
                        driver.Scroll(point, dx, dy, unit, Modifiers(window, String(request, "modifiers")));
                        return string.Create(CultureInfo.InvariantCulture, $"Scrolled by ({dx:0.##}, {dy:0.##}) {(unit == ScrollUnit.Line ? "lines" : "points")} over {what}.");
                    }
                case "focus":
                    {
                        var keyboard = TakeKeyboard(window);
                        if (!Names(request)) return $"The window has the keyboard ({keyboard}).";
                        // What it names, or the nearest around it that takes focus (a label in a button: the button).
                        var named = Revealed(window, request, ElementTargeted(window, request));
                        var element = named;
                        while (element is not null && !window.CanFocus(element)) element = element.Parent;
                        if (element is null)
                        {
                            throw new AutomationException($"Neither {LayoutDescription.NameOf(named)} nor anything around it can take focus now (focusable, enabled, shown, inside the dialog showing).");
                        }
                        if (!window.FocusAsKeyboard(element))
                        {
                            throw new AutomationException($"{LayoutDescription.NameOf(element)} took focus, but what that ran moved it on: {(window.FocusedElement is { } f ? LayoutDescription.NameOf(f) : "nothing")} has it.");
                        }
                        return $"Focused {LayoutDescription.NameOf(element)} #{_ids.IdOf(element)} as the keyboard does: its focus shows.";
                    }
                case "press":
                    {
                        var spec = String(request, "key") ?? throw new AutomationException("Say which key to press: \"key\", as \"Enter\" or \"Shortcut+S\".");
                        var (key, modifiers) = ParseKey(window, spec);
                        TakeKeyboard(window);
                        var used = driver.Press(key, modifiers);
                        return used ? $"Pressed {spec}." : $"Pressed {spec}; nothing used it.";
                    }
                case "type":
                    {
                        var text = String(request, "text") ?? throw new AutomationException("Say what to type: \"text\".");
                        TakeKeyboard(window);
                        if (!window.IsTextInputActive)
                        {
                            throw new AutomationException(
                                $"Nothing that takes text has the keyboard: click or focus a text box first. It has: {(driver.Focused() is { } f ? WindowDriver.DescribeNode(f) : "nothing")}.");
                        }
                        driver.Type(text);
                        return $"Typed {text.Length} characters.";
                    }
                case "resize":
                    {
                        var width = Double(request, "width") ?? throw new AutomationException("Say the size: \"width\" and \"height\".");
                        var height = Double(request, "height") ?? throw new AutomationException("Say the size: \"width\" and \"height\".");
                        if (width < 1 || height < 1) throw new AutomationException("A window is at least 1 by 1.");
                        if (!window.TryResizeContent(new Size((float)width, (float)height))) return "The platform doesn't resize windows.";
                        var size = window.ContentSize;
                        return string.Create(CultureInfo.InvariantCulture, $"The window's content is {size.Width:0.##}×{size.Height:0.##}.");
                    }
                default:
                    throw new UnreachableException();
            }
        }, cancellation),
    };

    /// <summary>
    /// Does an accessibility action on a node. That runs the app's code directly, not as input the platform delivers:
    /// what it throws is answered to the client, and then thrown on the UI thread, where it takes the platform's
    /// failure path as it would from the platform's own call.
    /// </summary>
    private Task<string> Perform(Window window, JsonElement request, CancellationToken cancellation)
    {
        var name = String(request, "action") ?? throw new AutomationException("Say which action: \"action\", as \"Press\" or \"Increment\".");
        if (!Enum.TryParse<AccessibilityActions>(name, ignoreCase: true, out var action) || action == AccessibilityActions.None ||
            !Enum.IsDefined(action))
        {
            throw new AutomationException($"There is no action \"{name}\": {string.Join(", ", Enum.GetNames<AccessibilityActions>().Skip(1))}.");
        }
        var hasTo = request.TryGetProperty("to", out var to);
        if (action == AccessibilityActions.SetValue && !hasTo) throw new AutomationException("Say what to set it to: \"to\", a field's text or a slider's number.");
        if (action != AccessibilityActions.SetValue && hasTo) throw new AutomationException($"\"to\" goes with SetValue only, not {action}.");
        var result = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        _app.Dispatcher.Post(() =>
        {
            IAccessibilityNode node;
            Func<IAccessibilityNode, bool> act;
            try
            {
                node = FindNode(Current(window), request);
                if ((node.Actions & action) == 0)
                    throw new AutomationException($"{WindowDriver.DescribeNode(node)} doesn't take {action}.");
                act = action == AccessibilityActions.SetValue ? Setting(node, to) : n => n.Perform(action);
            }
            catch (Exception ex)
            {
                result.TrySetException(ex);
                return;
            }
            bool done;
            try
            {
                done = act(node);
            }
            catch (Exception ex)
            {
                result.TrySetException(new AutomationException($"The app threw {ex.GetType().Name} doing {action}: {ex.Message}"));
                ExceptionDispatchInfo.Throw(ex);
                return;
            }
            result.TrySetResult(done ? $"Did {action} on {WindowDriver.DescribeNode(node)}." : $"{action} did nothing on {WindowDriver.DescribeNode(node)}.");
        });
        return result.Task.WaitAsync(s_uiPatience, cancellation);
    }

    /// <summary>
    /// What setting <paramref name="node"/> to <paramref name="to"/> does: a slider's or splitter's number (a JSON number,
    /// or a string written as numbers are in JSON), anything else's text (a string, or a number as written).
    /// </summary>
    private static Func<IAccessibilityNode, bool> Setting(IAccessibilityNode node, JsonElement to)
    {
        if (node.Role is AccessibilityRole.Slider or AccessibilityRole.Splitter)
        {
            var number = to.ValueKind switch
            {
                JsonValueKind.Number => to.GetDouble(),
                JsonValueKind.String when double.TryParse(to.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) => parsed,
                _ => throw new AutomationException($"{WindowDriver.DescribeNode(node)} is set to a number: \"to\" is {to.GetRawText()}."),
            };
            return n => n.SetValue(number);
        }
        var text = to.ValueKind switch
        {
            JsonValueKind.String => to.GetString()!,
            JsonValueKind.Number => to.GetRawText(),
            _ => throw new AutomationException($"{WindowDriver.DescribeNode(node)} is set to text: \"to\" is {to.GetRawText()}."),
        };
        return n => n.SetValue(text);
    }

    private static InputFocus TakeKeyboard(Window window) =>
        window.View is IViewInput input
            ? input.TakeFocus()
            : throw new AutomationException("The window's platform doesn't take input for automation.");
}

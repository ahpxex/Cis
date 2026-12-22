using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using Cis.Interop.Windows;
using static Cis.Interop.Windows.UIAutomation;

namespace Cis.Platform.Windows.WindowTests;

/// <summary>
/// The view's accessibility as a UI Automation client reads it from another thread, as Narrator does from its own
/// process: the window's elements found from its handle and at a point, their names, control types and bounds, their
/// patterns carried out (invoking, toggling, setting a number and a text), a text read by words, the selection of a
/// list, the events of the handler's notices (focus, a name, a value, a selection) and an announcement, and a removed
/// node's element answering that it is gone.
/// </summary>
internal sealed partial class WindowScript
{
    private ScriptTree? _tree;

    private async Task UiAutomation(WinView view)
    {
        Step("UI Automation");
        // Nothing asks a window no client reads for its root: the bridge is made on the first question. Text services
        // and the shell may ask on their own, so this is reported rather than checked.
        if (view.AccessibilityBridge is { } early) NotChecked($"no client read the window before its accessibility step (one had, {early.Count} providers made)");
        var tree = new ScriptTree(view);
        _tree = tree;
        view.NotifyAccessibilityChanged(null, AccessibilityChanges.Children);

        var events = new UiaEvents();
        var found = await Task.Run(() => ReadWindow(view.Handle, events));
        Check(found.Failure is null, $"a client reads the window: {found.Failure}");
        Check(found.Names.SequenceEqual(["Save", "Bold", "Size", "Name", "Files"]),
            $"the handler's top-level nodes are the window's elements, in order, after the window's own parts: {string.Join(", ", found.Names)}");
        Check(found.Types.SequenceEqual([UIA_ButtonControlTypeId, UIA_CheckBoxControlTypeId, UIA_SliderControlTypeId, UIA_EditControlTypeId, UIA_ListControlTypeId]),
            $"each reads as its role's control type: {string.Join(", ", found.Types)}");
        var save = view.ToScreen(tree.Save.Bounds);
        Check(Math.Abs(found.SaveBounds.Left - save.Left) <= 1 && Math.Abs(found.SaveBounds.Top - save.Top) <= 1 &&
            Math.Abs(found.SaveBounds.Width - save.Width) <= 1 && Math.Abs(found.SaveBounds.Height - save.Height) <= 1,
            $"an element's bounds are its node's on the screen: {found.SaveBounds.Left},{found.SaveBounds.Top} {found.SaveBounds.Width}x{found.SaveBounds.Height}, not {save.Left},{save.Top} {save.Width}x{save.Height}");
        Check(found.AtPoint == "Save", $"the element at a point is the node there: {found.AtPoint}");
        Check(found.FileItems.SequenceEqual(["a.txt", "b.txt"]) && found.Selected == "b.txt",
            $"a list's items are its children, the selected one its selection: {string.Join(", ", found.FileItems)}; {found.Selected}");
        Check(found.ItemPosition == "2 of 2", $"a list's item says where it is among how many: {found.ItemPosition}");

        Step("UI Automation's patterns");
        Check(found.Invoked == 0, $"invoking the button is accepted: 0x{found.Invoked:X8}");
        await Until(() => tree.Save.Performed.Contains(AccessibilityActions.Press));
        Check(tree.Save.Performed.Contains(AccessibilityActions.Press), "and presses it, posted to the UI thread");
        Check(found.Toggled == ToggleState_On && (tree.Bold.States & AccessibilityStates.Checked) != 0,
            $"toggling the check box checks it: {found.Toggled}, {tree.Bold.States}");
        Check(found.SmallChange == 2 && found.LargeChange == 4, $"a slider steps by its steps: {found.SmallChange}, {found.LargeChange}");
        Check(found.SetNumber == 0 && tree.Size.Range!.Value.Value == 20, $"setting the slider's number sets it: 0x{found.SetNumber:X8}, {tree.Size.Range}");
        CheckText(found.Text, "");
        Check(tree.Name.Text!.Selection == new TextRange(6, 12), $"selecting a range selects it in the text: {tree.Name.Text!.Selection}");
        Check(found.SetText == 0 && tree.Name.TextValue == "Ada", $"setting the field's value replaces its text: 0x{found.SetText:X8}, '{tree.Name.TextValue}'");
        Check(found.Value == "Ada", $"and it reads back: '{found.Value}'");

        Step("UI Automation's events");
        var listening = await Task.Run(() => Listen(found.Automation, found.Window, events));
        Check(listening.Failure is null, $"a client listens to the window: {listening.Failure}");
        // As the window has the keyboard, the focus moving is told.
        _ = User32.SendMessageW(view.Handle, User32.WM_SETFOCUS, 0, 0);
        tree.Focus(tree.Bold);
        tree.Save.Label = "Save all";
        view.NotifyAccessibilityChanged(tree.Save, AccessibilityChanges.Label);
        tree.Size.Range = tree.Size.Range!.Value with { Value = 24 };
        view.NotifyAccessibilityChanged(tree.Size, AccessibilityChanges.Value);
        tree.Files.Select(tree.FileA, view);
        view.Announce("Saved", AnnouncementPriority.Assertive);
        await Until(() => events.Heard.Count >= 6, TimeSpan.FromSeconds(5));
        var heard = events.Heard.ToArray();
        Check(heard.Contains("focus Bold"), $"the focus moving is heard: {string.Join("; ", heard)}");
        Check(heard.Contains($"property {UIA_NamePropertyId} of Save all: Save all"), $"a name changing is heard: {string.Join("; ", heard)}");
        Check(heard.Contains($"property {UIA_RangeValueValuePropertyId} of Size: 24"), $"a number changing is heard: {string.Join("; ", heard)}");
        Check(heard.Contains($"event {UIA_SelectionItem_ElementSelectedEventId} of a.txt"), $"an item selected is heard: {string.Join("; ", heard)}");
        if (CanRaiseNotifications)
        {
            Check(heard.Contains($"notification {NotificationKind_Other} {NotificationProcessing_ImportantAll} Saved (Cis.Announce)"),
                $"an announcement is heard as a notification: {string.Join("; ", heard)}");
        }
        else
        {
            NotChecked("announcements: this Windows has no notification events (before Windows 10 1709)");
        }

        // A list keeps the focus while the keys move in it: clients hear, and find, the item they act on as the one with it.
        events.Heard.Clear();
        tree.Focus(tree.Files, tree.FileA);
        tree.Focus(tree.Files, tree.FileB);
        await Until(() => events.Heard.Contains("focus b.txt"), TimeSpan.FromSeconds(5));
        heard = events.Heard.ToArray();
        Check(heard.Contains("focus a.txt") && heard.Contains("focus b.txt") && !heard.Contains("focus Files"),
            $"moving in a list is heard as its items getting the focus: {string.Join("; ", heard)}");
        var focused = await Task.Run(() => (Item: HasFocus(found.FileB), Window: FocusedName(found.Automation)));
        Check(focused.Item, "the item says it has the keyboard focus");
        Check(focused.Window == "b.txt" || User32.GetFocus() != view.Handle, $"and is the focused element: {focused.Window}");

        Step("UI Automation from another process");
        // As Narrator reads it: a client in a process of its own, its calls and the events carried between the two.
        tree.Name.TextValue = "Hello brave world";
        view.NotifyAccessibilityChanged(tree.Name, AccessibilityChanges.Value);
        var other = await FromAnotherProcess(view, tree);
        Check(!other.ContainsKey("failure") && other.GetValueOrDefault("exit") == "0",
            $"a client in another process reads the window: {other.GetValueOrDefault("failure")} (exit {other.GetValueOrDefault("exit")}) {other.GetValueOrDefault("stderr")}");
        Check(other.GetValueOrDefault("names") == "Save all|Bold|Size|Name|Files", $"it finds the handler's nodes, in order: {other.GetValueOrDefault("names")}");
        Check(other.GetValueOrDefault("types") == string.Join("|", found.Types), $"with their control types: {other.GetValueOrDefault("types")}");
        Check(other.GetValueOrDefault("atPoint") == "Save all", $"and the one at a point: {other.GetValueOrDefault("atPoint")}");
        Check(other.GetValueOrDefault("items") == "a.txt|b.txt" && other.GetValueOrDefault("selected") == "a.txt",
            $"a list's items and selection: {other.GetValueOrDefault("items")}; {other.GetValueOrDefault("selected")}");
        Check(other.GetValueOrDefault("text-document") == "Hello brave world" && other.GetValueOrDefault("text-words") == "Hello |brave |world",
            $"a text read by words: '{other.GetValueOrDefault("text-document")}', {other.GetValueOrDefault("text-words")}");
        Check(other.GetValueOrDefault("text-problems") == "", $"its ranges taken back, compared and moved by an endpoint: {other.GetValueOrDefault("text-problems")}");
        Check(other.GetValueOrDefault("toggled") == ToggleState_Off.ToString(System.Globalization.CultureInfo.InvariantCulture) && (tree.Bold.States & AccessibilityStates.Checked) == 0,
            $"toggling the check box back: {other.GetValueOrDefault("toggled")}, {tree.Bold.States}");
        var heardThere = other.GetValueOrDefault("heard") ?? "";
        Check(heardThere.Contains($"property {UIA_NamePropertyId} of Font size: Font size", StringComparison.Ordinal),
            $"a name changing is heard there: {heardThere}");
        Check(heardThere.Contains($"property {UIA_NamePropertyId} of a2.txt: a2.txt", StringComparison.Ordinal),
            $"an item named by the text in it is renamed with the text: {heardThere}");
        Check(heardThere.Contains($"property {UIA_IsEnabledPropertyId} of Bold: False", StringComparison.Ordinal),
            $"the check box disabled is heard there: {heardThere}");
        Check(!heardThere.Contains($"property {UIA_ToggleToggleStatePropertyId} ", StringComparison.Ordinal),
            $"and only that: the check state, which didn't change, isn't told again: {heardThere}");

        Step("UI Automation and removed nodes");
        var itemB = found.FileB;
        tree.Files.Remove(tree.FileB);
        tree.FileB.Kill();
        view.NotifyAccessibilityChanged(tree.FileB, AccessibilityChanges.Removed);
        view.NotifyAccessibilityChanged(tree.Files, AccessibilityChanges.Children);
        var gone = await Task.Run(() => ReadName(itemB));
        Check(gone == UIA_E_ELEMENTNOTAVAILABLE, $"a removed node's element says it is no longer there: 0x{gone:X8}");
        // UI Automation calls the providers on the UI thread, as they follow COM's threading; one called directly from
        // another thread carries the call there.
        var bridge = view.AccessibilityBridge!;
        Check(bridge.CallsFromOtherThreads == 0, $"UI Automation called the providers on the UI thread alone: {bridge.CallsFromOtherThreads} calls came on other threads");
        var carried = await Task.Run(() => FirstChildFromAnotherThread(bridge));
        Check(carried == "Save all" && bridge.CallsFromOtherThreads == 2,
            $"a provider called on another thread reads the tree on the UI thread: '{carried}', {bridge.CallsFromOtherThreads} calls carried");

        await Task.Run(() => Release(found, listening));
        _tree = null;
        view.NotifyAccessibilityChanged(null, AccessibilityChanges.Children);
    }

    /// <summary>Checks a text field's "Hello brave world" as a client read it, <paramref name="where"/> saying which client.</summary>
    private void CheckText(UiaTextRead text, string where)
    {
        Check(text.Document == "Hello brave world", $"the text field's text is its document{where}: '{text.Document}'");
        Check(text.Words.SequenceEqual(["Hello ", "brave ", "world"]), $"read by words, each with the spaces after it{where}: {string.Join(" | ", text.Words.Select(w => $"'{w}'"))}");
        Check(text.WordBounds.Length == 4 && text.WordBounds[2] > 0, $"a word has its place on the screen{where}: {string.Join(", ", text.WordBounds)}");
        Check(text.Problems.Count == 0, $"its ranges are taken back, compared and moved by an endpoint{where}: {string.Join("; ", text.Problems)}");
    }

    private sealed class WindowRead
    {
        public string? Failure;
        public nint Automation;
        public nint Window;
        public nint FileB;
        public List<string> Names = [];
        public List<int> Types = [];
        public User32.RECT SaveBounds;
        public string? AtPoint;
        public List<string> FileItems = [];
        public string? Selected;
        public string? ItemPosition;
        public int Invoked = -1;
        public int Toggled = -1;
        public double SmallChange;
        public double LargeChange;
        public int SetNumber = -1;
        public UiaTextRead Text = new();
        public int SetText = -1;
        public string? Value;
    }

    private sealed class Listening
    {
        public string? Failure;
    }

    /// <summary>Reads and drives the window as a client, on a thread of the pool (a multithreaded apartment).</summary>
    private static unsafe WindowRead ReadWindow(nint hwnd, UiaEvents events)
    {
        _ = events;
        var read = new WindowRead();
        try
        {
            var automation = UiaClient.Create();
            read.Automation = (nint)automation;
            var window = UiaClient.ElementFromHandle(automation, hwnd);
            read.Window = (nint)window;
            var walker = UiaClient.RawViewWalker(automation);
            var ours = new List<nint>();
            foreach (var child in UiaClient.Children(walker, window))
            {
                // The window's own parts (its title bar) come first and aren't the handler's.
                if (UiaClient.ControlType((void*)child) == UIA_TitleBarControlTypeId) UiaClient.Release((void*)child);
                else ours.Add(child);
            }
            foreach (var element in ours)
            {
                read.Names.Add(UiaClient.Name((void*)element));
                read.Types.Add(UiaClient.ControlType((void*)element));
            }
            if (ours.Count < 5) throw new InvalidOperationException($"found {ours.Count} elements: {string.Join(", ", read.Names)}");
            var save = (void*)ours[0];
            var bold = (void*)ours[1];
            var size = (void*)ours[2];
            var name = (void*)ours[3];
            var files = (void*)ours[4];
            read.SaveBounds = UiaClient.Bounds(save);
            var center = new User32.POINT { X = read.SaveBounds.Left + (read.SaveBounds.Width / 2), Y = read.SaveBounds.Top + (read.SaveBounds.Height / 2) };
            var atPoint = UiaClient.ElementFromPoint(automation, center);
            read.AtPoint = atPoint is null ? "(none)" : UiaClient.Name(atPoint);
            UiaClient.Release(atPoint);

            foreach (var item in UiaClient.Children(walker, files))
            {
                read.FileItems.Add(UiaClient.Name((void*)item));
                if (read.FileItems.Count == 2)
                {
                    read.FileB = item;
                    _ = UiaClient.Property((void*)item, UIA_PositionInSetPropertyId, out var position);
                    _ = UiaClient.Property((void*)item, UIA_SizeOfSetPropertyId, out var count);
                    read.ItemPosition = $"{(position.VarType == VarEnum.VT_I4 ? position.As<int>() : -1)} of {(count.VarType == VarEnum.VT_I4 ? count.As<int>() : -1)}";
                }
                else
                {
                    UiaClient.Release((void*)item);
                }
            }
            var selection = UiaClient.Pattern(files, UIA_SelectionPatternId, UiaClient.IidSelection);
            if (selection is not null)
            {
                var chosen = UiaClient.ReadObject(selection, 3);
                if (chosen is not null && UiaClient.Length(chosen) == 1)
                {
                    var first = UiaClient.Element(chosen, 0);
                    read.Selected = UiaClient.Name(first);
                    UiaClient.Release(first);
                }
                UiaClient.Release(chosen);
                UiaClient.Release(selection);
            }

            var invoke = UiaClient.Pattern(save, UIA_InvokePatternId, UiaClient.IidInvoke);
            if (invoke is not null) read.Invoked = UiaClient.Call(invoke, 3);
            UiaClient.Release(invoke);
            var toggle = UiaClient.Pattern(bold, UIA_TogglePatternId, UiaClient.IidToggle);
            if (toggle is not null && UiaClient.Call(toggle, 3) >= 0) read.Toggled = UiaClient.ReadInt(toggle, 4);
            UiaClient.Release(toggle);
            var range = UiaClient.Pattern(size, UIA_RangeValuePatternId, UiaClient.IidRangeValue);
            if (range is not null)
            {
                read.SmallChange = UiaClient.ReadDouble(range, 9);
                read.LargeChange = UiaClient.ReadDouble(range, 8);
                read.SetNumber = UiaClient.SetValue(range, 20.0);
            }
            UiaClient.Release(range);

            var text = UiaClient.Pattern(name, UIA_TextPatternId, UiaClient.IidText);
            if (text is not null) read.Text = UiaTextRead.Of(text);
            UiaClient.Release(text);
            var value = UiaClient.Pattern(name, UIA_ValuePatternId, UiaClient.IidValue);
            if (value is not null)
            {
                read.SetText = UiaClient.SetValue(value, "Ada");
                read.Value = UiaClient.ReadString(value, 4);
            }
            UiaClient.Release(value);

            foreach (var element in ours) UiaClient.Release((void*)element);
            UiaClient.Release(walker);
        }
        catch (Exception ex)
        {
            read.Failure = ex.Message;
        }
        return read;
    }

    /// <summary>Starts listening to the window's events, on a thread of the pool.</summary>
    private static unsafe Listening Listen(nint automation, nint window, UiaEvents events)
    {
        var listening = new Listening();
        try
        {
            var client = (void*)automation;
            Com.ThrowIfFailed(UiaClient.AddFocusChangedHandler(client, events), "AddFocusChangedEventHandler");
            Com.ThrowIfFailed(UiaClient.AddPropertyChangedHandler(client, (void*)window, UiaClient.TreeScope_Subtree, events,
                [UIA_NamePropertyId, UIA_RangeValueValuePropertyId]), "AddPropertyChangedEventHandler");
            Com.ThrowIfFailed(UiaClient.AddAutomationEventHandler(client, UIA_SelectionItem_ElementSelectedEventId, (void*)window, UiaClient.TreeScope_Subtree, events),
                "AddAutomationEventHandler");
            if (CanRaiseNotifications) Com.ThrowIfFailed(UiaClient.AddNotificationHandler(client, (void*)window, UiaClient.TreeScope_Subtree, events), "AddNotificationEventHandler");
        }
        catch (Exception ex)
        {
            listening.Failure = ex.Message;
        }
        return listening;
    }

    /// <summary>
    /// Runs this program as a UI Automation client of <paramref name="view"/>'s window in a process of its own
    /// (<see cref="UiaChild"/>) and gathers what it says; when it listens, disables the check box and renames the slider
    /// and the first file's text.
    /// </summary>
    private static async Task<Dictionary<string, string>> FromAnotherProcess(WinView view, ScriptTree tree)
    {
        var self = Environment.ProcessPath!;
        var start = new System.Diagnostics.ProcessStartInfo(self)
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        // Run by the dotnet host, as the tests are, or as its own executable.
        if (string.Equals(System.IO.Path.GetFileNameWithoutExtension(self), "dotnet", StringComparison.OrdinalIgnoreCase))
        {
            start.ArgumentList.Add(System.IO.Path.Combine(AppContext.BaseDirectory, "Cis.Platform.Windows.WindowTests.dll"));
        }
        start.ArgumentList.Add("--uia-client");
        start.ArgumentList.Add(view.Handle.ToString(System.Globalization.CultureInfo.InvariantCulture));
        var said = new Dictionary<string, string>();
        using var process = System.Diagnostics.Process.Start(start)!;
        var errors = process.StandardError.ReadToEndAsync();
        var timeout = TimeSpan.FromSeconds(60);
        try
        {
            while (await process.StandardOutput.ReadLineAsync().WaitAsync(timeout) is { } line)
            {
                if (line == "listening")
                {
                    tree.Bold.States |= AccessibilityStates.Disabled;
                    view.NotifyAccessibilityChanged(tree.Bold, AccessibilityChanges.States);
                    tree.Size.Label = "Font size";
                    view.NotifyAccessibilityChanged(tree.Size, AccessibilityChanges.Label);
                    tree.FileAText.Label = "a2.txt";
                    view.NotifyAccessibilityChanged(tree.FileAText, AccessibilityChanges.Label);
                    await process.StandardInput.WriteLineAsync("told");
                    await process.StandardInput.FlushAsync();
                    continue;
                }
                var equals = line.IndexOf('=', StringComparison.Ordinal);
                if (equals > 0) said[line[..equals]] = line[(equals + 1)..];
            }
            await process.WaitForExitAsync().WaitAsync(timeout);
            said["exit"] = process.ExitCode.ToString(System.Globalization.CultureInfo.InvariantCulture);
            said["stderr"] = await errors;
        }
        catch (TimeoutException)
        {
            process.Kill();
            said["failure"] = $"no answer in {timeout.TotalSeconds} s";
        }
        return said;
    }

    /// <summary>The name of the root's first child, read by calling its providers directly on the calling thread.</summary>
    private static unsafe string FirstChildFromAnotherThread(UiaBridge bridge)
    {
        void* first = null;
        var hr = ((IRawElementProviderFragment)bridge.Root).Navigate(NavigateDirection_FirstChild, &first);
        if (hr < 0 || first is null) return $"(navigating: 0x{hr:X8})";
        // Our own provider, unwrapped from the pointer.
        var child = ComInterfaceMarshaller<IRawElementProviderSimple>.ConvertToManaged(first);
        UiaClient.Release(first);
        if (child is null) return "(no provider)";
        ComVariant name;
        hr = child.GetPropertyValue(UIA_NamePropertyId, &name);
        if (hr < 0) return $"(reading: 0x{hr:X8})";
        try
        {
            return name.VarType == VarEnum.VT_BSTR ? name.As<string>() ?? "" : $"({name.VarType})";
        }
        finally
        {
            name.Dispose();
        }
    }

    /// <summary>The HRESULT of reading an element's name.</summary>
    private static unsafe int ReadName(nint element) => UiaClient.Property((void*)element, UIA_NamePropertyId, out _);

    /// <summary>Whether an element says it has the keyboard focus.</summary>
    private static unsafe bool HasFocus(nint element)
    {
        if (UiaClient.Property((void*)element, UIA_HasKeyboardFocusPropertyId, out var value) < 0) return false;
        try
        {
            return value.VarType == VarEnum.VT_BOOL && value.As<bool>();
        }
        finally
        {
            value.Dispose();
        }
    }

    /// <summary>The name of the element UI Automation says is focused.</summary>
    private static unsafe string FocusedName(nint automation)
    {
        var element = UiaClient.FocusedElement((void*)automation);
        try
        {
            return UiaClient.Name(element);
        }
        finally
        {
            UiaClient.Release(element);
        }
    }

    private static unsafe void Release(WindowRead read, Listening listening)
    {
        _ = listening;
        if (read.Automation != 0) _ = UiaClient.RemoveAllEventHandlers((void*)read.Automation);
        UiaClient.Release((void*)read.FileB);
        UiaClient.Release((void*)read.Window);
        UiaClient.Release((void*)read.Automation);
    }

    // ---- the tree the step reads ------------------------------------------------------------------------------

    /// <summary>A small tree of the script's own: a button, a check box, a slider, a text field and a list of two files.</summary>
    private sealed class ScriptTree : IAccessibilityTree
    {
        private readonly WinView _view;
        private ScriptNode? _focused;

        public ScriptTree(WinView view)
        {
            _view = view;
            Save = new ScriptNode(null, AccessibilityRole.Button, "Save", new Rect(10, 10, 80, 30)) { Actions = AccessibilityActions.Press | AccessibilityActions.Focus };
            Bold = new ScriptNode(null, AccessibilityRole.CheckBox, "Bold", new Rect(100, 10, 80, 30)) { Actions = AccessibilityActions.Press | AccessibilityActions.Focus };
            Size = new ScriptNode(null, AccessibilityRole.Slider, "Size", new Rect(10, 50, 180, 30))
            {
                Actions = AccessibilityActions.Increment | AccessibilityActions.Decrement | AccessibilityActions.SetValue | AccessibilityActions.Focus,
                Range = new AccessibilityRange(16, 10, 30) { SmallChange = 2, LargeChange = 4 },
            };
            Name = new ScriptNode(null, AccessibilityRole.TextField, "Name", new Rect(10, 90, 200, 30))
            {
                Actions = AccessibilityActions.SetValue | AccessibilityActions.Focus,
                TextValue = "Hello brave world",
            };
            Files = new ScriptNode(null, AccessibilityRole.List, "Files", new Rect(10, 130, 200, 60)) { ItemCount = 2 };
            // An item with no label of its own, as a list's row of a picture and a text is: its name is the text's.
            FileA = Files.Add(new ScriptNode(Files, AccessibilityRole.ListItem, null, new Rect(10, 130, 200, 30)) { ItemIndex = 0, Actions = AccessibilityActions.Press });
            FileAText = FileA.Add(new ScriptNode(FileA, AccessibilityRole.Text, "a.txt", new Rect(40, 135, 100, 20)));
            FileB = Files.Add(new ScriptNode(Files, AccessibilityRole.ListItem, "b.txt", new Rect(10, 160, 200, 30))
            {
                ItemIndex = 1,
                Actions = AccessibilityActions.Press,
                States = AccessibilityStates.Selected,
            });
            foreach (var node in (ReadOnlySpan<ScriptNode>)[Bold, Size, Name]) node.Changed = view.NotifyAccessibilityChanged;
        }

        public ScriptNode Save { get; }

        public ScriptNode Bold { get; }

        public ScriptNode Size { get; }

        public ScriptNode Name { get; }

        public ScriptNode Files { get; }

        public ScriptNode FileA { get; }

        public ScriptNode FileAText { get; }

        public ScriptNode FileB { get; }

        private ScriptNode[] Top => [Save, Bold, Size, Name, Files];

        public void GetChildren(List<IAccessibilityNode> children) => children.AddRange(Top);

        public IAccessibilityNode? NodeAt(Point point)
        {
            foreach (var node in Top)
            {
                if (!node.Bounds.Contains(point)) continue;
                var children = new List<IAccessibilityNode>();
                node.GetChildren(children);
                return children.FirstOrDefault(c => c.Bounds.Contains(point)) ?? node;
            }
            return null;
        }

        public IAccessibilityNode? Focused => _focused;

        public IAccessibilityNode? FocusedItem { get; private set; }

        /// <summary>Moves the focus to <paramref name="node"/>, the keys acting on <paramref name="item"/> in it, and tells the view.</summary>
        public void Focus(ScriptNode node, ScriptNode? item = null)
        {
            _focused = node;
            FocusedItem = item;
            _view.NotifyAccessibilityChanged(node, AccessibilityChanges.Focus);
        }
    }
}

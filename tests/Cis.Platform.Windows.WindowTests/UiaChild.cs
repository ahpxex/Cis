using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using Cis.Interop.Windows;
using static Cis.Interop.Windows.UIAutomation;

namespace Cis.Platform.Windows.WindowTests;

/// <summary>
/// The window tests' program run as a UI Automation client in a process of its own, as Narrator and NVDA are: the
/// script starts it with <c>--uia-client &lt;window&gt;</c> and reads what it writes, a <c>key=value</c> line for each
/// thing it found, then <c>listening</c>; the script then changes its tree, writes a line back, and this writes the
/// events it heard as <c>heard=</c> and ends. <c>--uia-dump &lt;window&gt;</c> instead writes the window's whole tree
/// as UI Automation shows it, an element a line with its control type, name, value and patterns (a tool for looking
/// at an app's window by hand, the window given by its handle or its exact title).
/// </summary>
internal static unsafe class UiaChild
{
    /// <summary>The program's entry for these modes: the exit code, or null when <paramref name="args"/> asks for neither.</summary>
    public static int? Run(string[] args)
    {
        if (args.Length != 2 || args[0] is not ("--uia-client" or "--uia-dump")) return null;
        var window = WindowOf(args[1]);
        if (window == 0)
        {
            Console.Error.WriteLine($"no window {args[1]}");
            return 1;
        }
        // A thread of the pool, a multithreaded apartment as clients' are (UI Automation calls handlers on its own threads).
        return Task.Run(() => args[0] == "--uia-client" ? Client(window) : Dump(window)).GetAwaiter().GetResult();
    }

    /// <summary>What starts this program so, its output and input to be read and written.</summary>
    public static ProcessStartInfo StartInfo(string mode, nint window)
    {
        var self = Environment.ProcessPath!;
        var start = new ProcessStartInfo(self)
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
        start.ArgumentList.Add(mode);
        start.ArgumentList.Add(window.ToString(CultureInfo.InvariantCulture));
        return start;
    }

    private static nint WindowOf(string given)
    {
        if (long.TryParse(given, NumberStyles.Integer, CultureInfo.InvariantCulture, out var handle)) return (nint)handle;
        fixed (char* title = given) return Native.FindWindowW(null, title);
    }

    // ---- the script's client ------------------------------------------------------------------------------------

    private static int Client(nint hwnd)
    {
        void* automation = null;
        void* window = null;
        void* walker = null;
        var ours = new List<nint>();
        var events = new UiaEvents();
        try
        {
            automation = UiaClient.Create();
            window = UiaClient.ElementFromHandle(automation, hwnd);
            walker = UiaClient.RawViewWalker(automation);
            foreach (var child in UiaClient.Children(walker, window))
            {
                if (UiaClient.ControlType((void*)child) == UIA_TitleBarControlTypeId) UiaClient.Release((void*)child);
                else ours.Add(child);
            }
            Write("names", string.Join("|", ours.Select(e => UiaClient.Name((void*)e))));
            Write("types", string.Join("|", ours.Select(e => UiaClient.ControlType((void*)e).ToString(CultureInfo.InvariantCulture))));
            if (ours.Count < 5) return 1;
            var save = (void*)ours[0];
            var bold = (void*)ours[1];
            var name = (void*)ours[3];
            var files = (void*)ours[4];

            var bounds = UiaClient.Bounds(save);
            var center = new User32.POINT { X = bounds.Left + (bounds.Width / 2), Y = bounds.Top + (bounds.Height / 2) };
            var atPoint = UiaClient.ElementFromPoint(automation, center);
            Write("atPoint", atPoint is null ? "(none)" : UiaClient.Name(atPoint));
            UiaClient.Release(atPoint);

            var items = UiaClient.Children(walker, files);
            Write("items", string.Join("|", items.Select(e => UiaClient.Name((void*)e))));
            foreach (var item in items) UiaClient.Release((void*)item);
            var selection = UiaClient.Pattern(files, UIA_SelectionPatternId, UiaClient.IidSelection);
            var selected = "(none)";
            if (selection is not null)
            {
                var chosen = UiaClient.ReadObject(selection, 3);
                if (chosen is not null && UiaClient.Length(chosen) == 1)
                {
                    var first = UiaClient.Element(chosen, 0);
                    selected = UiaClient.Name(first);
                    UiaClient.Release(first);
                }
                UiaClient.Release(chosen);
                UiaClient.Release(selection);
            }
            Write("selected", selected);

            var textPattern = UiaClient.Pattern(name, UIA_TextPatternId, UiaClient.IidText);
            if (textPattern is not null)
            {
                var text = UiaTextRead.Of(textPattern);
                UiaClient.Release(textPattern);
                Write("text-document", text.Document ?? "");
                Write("text-words", string.Join("|", text.Words));
                Write("text-bounds", string.Join(",", text.WordBounds.Select(b => b.ToString(CultureInfo.InvariantCulture))));
                Write("text-problems", string.Join("; ", text.Problems));
            }

            var toggle = UiaClient.Pattern(bold, UIA_TogglePatternId, UiaClient.IidToggle);
            var toggled = -1;
            if (toggle is not null && UiaClient.Call(toggle, 3) >= 0) toggled = UiaClient.ReadInt(toggle, 4);
            UiaClient.Release(toggle);
            Write("toggled", toggled.ToString(CultureInfo.InvariantCulture));

            Com.ThrowIfFailed(UiaClient.AddPropertyChangedHandler(automation, window, UiaClient.TreeScope_Subtree, events,
                [UIA_NamePropertyId, UIA_IsEnabledPropertyId, UIA_ToggleToggleStatePropertyId, UIA_ExpandCollapseExpandCollapseStatePropertyId]),
                "AddPropertyChangedEventHandler");
            Console.WriteLine("listening");
            // The script changes its tree and answers.
            _ = Console.ReadLine();
            var waited = System.Diagnostics.Stopwatch.StartNew();
            while (events.Heard.Count < 3 && waited.Elapsed < TimeSpan.FromSeconds(10)) Thread.Sleep(20);
            // A while longer, for an event that shouldn't come.
            Thread.Sleep(500);
            Write("heard", string.Join(" ; ", events.Heard));
            _ = UiaClient.RemoveAllEventHandlers(automation);
            return 0;
        }
        catch (Exception ex)
        {
            Write("failure", ex.Message);
            return 1;
        }
        finally
        {
            foreach (var element in ours) UiaClient.Release((void*)element);
            UiaClient.Release(walker);
            UiaClient.Release(window);
            UiaClient.Release(automation);
        }
    }

    private static void Write(string key, string value) => Console.WriteLine($"{key}={value.Replace('\n', ' ')}");

    // ---- a window's whole tree ----------------------------------------------------------------------------------

    private static readonly (int Property, string Name)[] s_patterns =
    [
        (30031, "Invoke"), (30041, "Toggle"), (30043, "Value"), (30033, "RangeValue"), (30028, "ExpandCollapse"),
        (30037, "Selection"), (30036, "SelectionItem"), (30035, "ScrollItem"), (30030, "Grid"), (30029, "GridItem"),
        (30038, "Table"), (30039, "TableItem"), (30040, "Text"),
    ];

    private static int Dump(nint hwnd)
    {
        var automation = UiaClient.Create();
        var window = UiaClient.ElementFromHandle(automation, hwnd);
        var walker = UiaClient.RawViewWalker(automation);
        var output = new StringBuilder();
        var count = 0;
        try
        {
            DumpElement(walker, window, 0, output, ref count);
        }
        finally
        {
            UiaClient.Release(window);
            UiaClient.Release(walker);
            UiaClient.Release(automation);
        }
        Console.Write(output.ToString());
        Console.WriteLine($"{count} elements");
        return 0;
    }

    private static void DumpElement(void* walker, void* element, int depth, StringBuilder output, ref int count)
    {
        if (++count > 5000) return;
        output.Append(' ', depth * 2).Append(UiaClient.ControlType(element)).Append(" \"").Append(UiaClient.Name(element)).Append('"');
        var bounds = UiaClient.Bounds(element);
        output.Append(CultureInfo.InvariantCulture, $" @{bounds.Left},{bounds.Top} {bounds.Width}x{bounds.Height}");
        if (StringOf(element, UIA_LocalizedControlTypePropertyId) is { Length: > 0 } localized) output.Append(" (").Append(localized).Append(')');
        if (StringOf(element, UIA_ValueValuePropertyId) is { Length: > 0 } value) output.Append(" value=\"").Append(value.Length > 60 ? value[..60] + "…" : value).Append('"');
        var patterns = s_patterns.Where(p => BoolOf(element, p.Property)).Select(p => p.Name).ToList();
        if (patterns.Count > 0) output.Append(" [").Append(string.Join(", ", patterns)).Append(']');
        if (!BoolOf(element, UIA_IsEnabledPropertyId)) output.Append(" disabled");
        if (BoolOf(element, UIA_HasKeyboardFocusPropertyId)) output.Append(" focused");
        output.AppendLine();
        foreach (var child in UiaClient.Children(walker, element))
        {
            DumpElement(walker, (void*)child, depth + 1, output, ref count);
            UiaClient.Release((void*)child);
        }
    }

    private static string? StringOf(void* element, int property)
    {
        if (UiaClient.Property(element, property, out var value) < 0) return null;
        try
        {
            return value.VarType == VarEnum.VT_BSTR ? value.As<string>() : null;
        }
        finally
        {
            value.Dispose();
        }
    }

    private static bool BoolOf(void* element, int property)
    {
        if (UiaClient.Property(element, property, out var value) < 0) return false;
        try
        {
            return value.VarType == VarEnum.VT_BOOL && value.As<bool>();
        }
        finally
        {
            value.Dispose();
        }
    }
}

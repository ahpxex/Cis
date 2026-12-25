using Cis.Interop.ObjC;

namespace Cis.Platform.MacOS.WindowTests;

internal sealed partial class WindowScript
{
    /// <summary>The standard about panel, opened by the application menu's own item, saying what the app gave it.</summary>
    private async Task AboutPanel()
    {
        var about = (MacAboutPanel)_platform!.AboutPanel!;
        about.Info = new AboutInfo
        {
            Name = "Cis About Test",
            Version = "4.2",
            Credits = "Made by a test.",
            Copyright = "© 2026 Nobody",
            Website = new Uri("https://example.com/about"),
        };
        using (AutoreleasePool.Push())
        {
            var menu = Msg.Send(Msg.Send(Msg.Send(App, Sel.Get("mainMenu")), Sel.Get("itemAtIndex:"), (nint)0), Sel.Get("submenu"));
            Msg.SendVoid(menu, Sel.Get("performActionForItemAtIndex:"), (nint)0);
        }
        await Frames(2);
        Check(about.Panel != 0 && Msg.SendBool(about.Panel, Sel.Get("isVisible")), "the About item opens the about panel");
        if (about.Panel == 0) return;
        var texts = new List<string>();
        using (AutoreleasePool.Push()) CollectTexts(Msg.Send(about.Panel, Sel.Get("contentView")), texts);
        var said = string.Join(" | ", texts);
        foreach (var text in (ReadOnlySpan<string>)["Cis About Test", "4.2", "Made by a test.", "example.com/about", "© 2026 Nobody"])
        {
            Check(said.Contains(text, StringComparison.Ordinal), $"the about panel says “{text}”: {said}");
        }
        Msg.SendVoid(about.Panel, Sel.Get("performClose:"), 0);
        await Frames(2);
        Check(!Msg.SendBool(about.Panel, Sel.Get("isVisible")), "the about panel closes");
        about.Info = new AboutInfo();
    }

    /// <summary>The words of the text fields and text views in <paramref name="view"/>, however deep.</summary>
    private static void CollectTexts(nint view, List<string> texts)
    {
        if (view == 0) return;
        if (Msg.SendBool(view, Sel.Get("isKindOfClass:"), ObjCRuntime.GetClass("NSTextField"))) texts.Add(NSString.ToManaged(Msg.Send(view, Sel.Get("stringValue"))));
        else if (Msg.SendBool(view, Sel.Get("isKindOfClass:"), ObjCRuntime.GetClass("NSTextView"))) texts.Add(NSString.ToManaged(Msg.Send(view, Sel.Get("string"))));
        var children = Msg.Send(view, Sel.Get("subviews"));
        var count = Msg.Send(children, Sel.Get("count"));
        for (nint i = 0; i < count; i++) CollectTexts(Msg.Send(children, Sel.Get("objectAtIndex:"), i), texts);
    }

    /// <summary>
    /// The system's alert, as a sheet on a window of its own and run modally for the app, answered by pressing its
    /// buttons (<c>performClick:</c>, what a click does); then the color and font panels: shown on a value, a pick
    /// made in them heard, closed by the user and by the app.
    /// </summary>
    private async Task SystemDialogs()
    {
        Step("alert sheet");
        var handler = new RecordingApp(_ => { });
        var window = (MacView)_platform!.CreateView(new ViewOptions { Title = "Cis window tests (alert)", Size = new Size(320, 200) }, handler);
        try
        {
            // In the screen's top left corner, off the script's own window, as for the open panel.
            var screen = Msg.SendRect(Msg.Send(window.Window, Sel.Get("screen")), Sel.Get("visibleFrame"));
            Msg.SendVoid(window.Window, Sel.Get("setFrameTopLeftPoint:"), new CGPoint(screen.X, screen.Y + screen.Height));
            await Frames(2);

            var options = new AlertOptions
            {
                Title = "Delete “Groceries”?",
                Message = "Its 12 reminders are deleted with it.",
                Buttons = [new AlertButton("Delete") { IsDestructive = true }, new AlertButton("Keep") { IsCancel = true }],
                Style = AlertStyle.Critical,
                SuppressionText = "Don't ask again",
            };
            var answer = window.ShowAlertAsync(options);
            var sheet = Msg.Send(window.Window, Sel.Get("attachedSheet"));
            Check(sheet != 0, "the alert is attached to the window as a sheet");
            if (sheet == 0) return;
            var buttons = ButtonsIn(sheet);
            var delete = buttons.FirstOrDefault(b => b.Title == "Delete");
            var keep = buttons.FirstOrDefault(b => b.Title == "Keep");
            var suppression = buttons.FirstOrDefault(b => b.Title == "Don't ask again");
            Check(delete.Handle != 0 && keep.Handle != 0 && suppression.Handle != 0,
                $"the sheet has the buttons asked for and the suppression check box: {string.Join(", ", buttons.Select(b => $"“{b.Title}” {Escape(b.KeyEquivalent)}"))}");
            if (delete.Handle == 0 || keep.Handle == 0 || suppression.Handle == 0) return;
            // A destructive first button doesn't answer Return, so Return never destroys; the cancel button answers Escape.
            Check(delete.KeyEquivalent == "" && keep.KeyEquivalent == "\u001b", $"Return presses nothing destructive and Escape is the cancel button: Delete {Escape(delete.KeyEquivalent)}, Keep {Escape(keep.KeyEquivalent)}");
            Check(Msg.SendBool(delete.Handle, Sel.Get("hasDestructiveAction")), "the destructive button says so");
            var refused = false;
            try
            {
                _ = window.ShowAlertAsync(options);
            }
            catch (InvalidOperationException)
            {
                refused = true;
            }
            Check(refused, "a second alert while one is up on the window is refused");
            await Frames(2);

            Msg.SendVoid(suppression.Handle, Sel.Get("performClick:"), 0);
            Msg.SendVoid(delete.Handle, Sel.Get("performClick:"), 0);
            var result = await Completes(answer, "the answered alert's task") ? answer.Result : default;
            Check(result == new AlertResult(0, true), $"pressing Delete with the box checked answers its button, suppressed: {result}");
            Check(Msg.Send(window.Window, Sel.Get("attachedSheet")) == 0, "answering takes the alert off the window");
            await Frames(2);

            // The window closes with one up: the alert goes with it, answering no button.
            var abandoned = window.ShowAlertAsync(new AlertOptions { Title = "Closing" });
            await Frames(2);
            window.Dispose();
            result = await Completes(abandoned, "the alert of a closed window's task") ? abandoned.Result : default;
            Check(result.Button == -1, $"the alert of a window that closed answers no button: {result}");
            await Frames(3);
        }
        finally
        {
            window.Dispose();
        }

        Step("about panel");
        await AboutPanel();

        Step("app alert");
        // Run modally: AppKit's modal loop runs the dispatcher's work, so the press is posted after the alert's own work.
        var pressed = "";
        var secondRefused = false;
        var appAnswer = _platform.ShowAlertAsync(new AlertOptions
        {
            Title = "Quit while 2 books download?",
            Buttons = [new AlertButton("Quit"), new AlertButton("Cancel") { IsCancel = true }],
        });
        _platform.Dispatcher.Post(() =>
        {
            var modal = Msg.Send(App, Sel.Get("modalWindow"));
            try
            {
                _ = _platform.ShowAlertAsync(new AlertOptions { Title = "A second one" });
            }
            catch (InvalidOperationException)
            {
                secondRefused = true;
            }
            var cancel = modal == 0 ? default : ButtonsIn(modal).FirstOrDefault(b => b.Title == "Cancel");
            pressed = modal == 0 ? "no modal window" : cancel.Handle == 0 ? $"no Cancel in {Describe(modal)}" : "Cancel";
            if (cancel.Handle != 0)
            {
                Msg.SendVoid(cancel.Handle, Sel.Get("performClick:"), 0);
                // The button stops the modal loop as the event it handles ends; pressed from posted work, not an
                // event, the loop ends with the next one, which a click would have been.
                Msg.SendVoid(App, Sel.Get("postEvent:atStart:"), AppKitMsg.WakeUpEvent(), false);
            }
            else if (modal != 0)
            {
                Msg.SendVoid(App, Sel.Get("abortModal"));
            }
        });
        var appResult = await Completes(appAnswer, "the app's alert's task") ? appAnswer.Result : default;
        Check(pressed == "Cancel" && appResult == new AlertResult(1, false), $"the app's alert runs modally and answers the button pressed: {pressed}, {appResult}");
        Check(Msg.Send(App, Sel.Get("modalWindow")) == 0, "the app's alert is gone once answered");
        Check(secondRefused, "a second app alert while one is up is refused");
        await Frames(2);

        await ColorPanel();
        await FontPanel();
    }

    private async Task ColorPanel()
    {
        Step("color panel");
        var panel = _platform!.ColorPanel;
        Check(panel is not null, "the platform has a color panel while it runs");
        if (panel is null) return;
        var shared = Msg.Send(ObjCRuntime.GetClass("NSColorPanel"), Sel.Get("sharedColorPanel"));
        var picked = new List<Color>();
        var closed = new List<string>();
        panel.Show(new Color(0.2f, 0.4f, 0.8f, 0.5f), showsAlpha: false, picked.Add, () => closed.Add("first"));
        MoveOffScript(shared);
        Check(panel.IsOpen && Msg.SendBool(shared, Sel.Get("isVisible")) && !Msg.SendBool(shared, Sel.Get("showsAlpha")) &&
            Msg.SendBool(shared, Sel.Get("isContinuous")), "the color panel shows, continuous, without opacity as asked");
        await Frames(2);

        // The user picks a color: the panel's color set, which sends its target the action, as the user's pick does.
        SetPanelColor(shared, 1.0, 0.5, 0.0, 0.25);
        Check(picked is [var color] && Near(color, new Color(1, 0.5f, 0)), $"the pick is heard at once, in sRGB, opaque as no opacity was offered: {string.Join(", ", picked)}");

        // Shown for another caller: the first hears it is no longer its own; the user closes it.
        panel.Show(new Color(0, 0, 0), showsAlpha: true, picked.Add, () => closed.Add("second"));
        Check(closed is ["first"] && Msg.SendBool(shared, Sel.Get("showsAlpha")), $"shown for another, the first caller is told it closed: {string.Join(", ", closed)}");
        Msg.SendVoid(shared, Sel.Get("performClose:"), 0);
        Check(closed is ["first", "second"] && !panel.IsOpen, $"the user closing the panel is heard: {string.Join(", ", closed)}");

        // Closed by the app: told, and a pick after it isn't.
        panel.Show(new Color(0, 0, 0), showsAlpha: false, picked.Add, () => closed.Add("third"));
        panel.Close();
        var before = picked.Count;
        SetPanelColor(shared, 0.0, 1.0, 0.0, 1.0);
        Msg.SendBool(App, Sel.Get("sendAction:to:from:"), Sel.Get("cisColorChanged:"), AppDelegate, shared);
        Check(closed is ["first", "second", "third"] && !Msg.SendBool(shared, Sel.Get("isVisible")) && picked.Count == before,
            $"the app closing the panel hides it, is heard, and nothing picked after: {string.Join(", ", closed)}");
        await Frames(2);
    }

    private async Task FontPanel()
    {
        Step("font panel");
        var panel = _platform!.FontPanel;
        Check(panel is not null, "the platform has a font panel while it runs");
        if (panel is null) return;
        var manager = Msg.Send(ObjCRuntime.GetClass("NSFontManager"), Sel.Get("sharedFontManager"));
        var picked = new List<FontChoice>();
        var closed = 0;
        panel.Show(new FontChoice("Helvetica", 400, false, 17), picked.Add, () => closed++);
        var shared = Msg.Send(manager, Sel.Get("fontPanel:"), false);
        MoveOffScript(shared);
        Check(panel.IsOpen && shared != 0 && Msg.SendBool(shared, Sel.Get("isVisible")), "the font panel shows");
        await Frames(2);

        using (var pool = AutoreleasePool.Push())
        {
            var selected = Msg.Send(manager, Sel.Get("selectedFont"));
            Check(selected != 0 && NSString.ToManaged(Msg.Send(selected, Sel.Get("familyName"))) == "Helvetica" && Msg.SendDouble(selected, Sel.Get("pointSize")) == 17,
                $"the panel starts on the font given: {(selected == 0 ? "none" : NSString.ToManaged(Msg.Send(selected, Sel.Get("displayName"))))}");

            // The user picks Helvetica Bold Oblique at 21 in the panel, which tells the manager to convert by it.
            var bold = Msg.Send(manager, Sel.Get("fontWithFamily:traits:weight:size:"), NSString.Create("Helvetica"), (nint)(1 | 2), (nint)9, 21.0);
            Msg.SendVoid(shared, Sel.Get("setPanelFont:isMultiple:"), bold, false);
            Msg.SendVoid(manager, Sel.Get("modifyFontViaPanel:"), shared);
        }
        Check(picked is [{ Family: "Helvetica", Italic: true, Size: 21, Weight: >= 600 }],
            $"the pick is heard as a family, weight, slant and size: {string.Join(", ", picked)}");

        panel.Close();
        Check(closed == 1 && !panel.IsOpen && !Msg.SendBool(shared, Sel.Get("isVisible")), $"the app closing the panel hides it and is heard ({closed})");
        await Frames(2);
    }

    /// <summary>Puts a panel in the screen's top right corner, off the script's window, whose frames the script waits for.</summary>
    private static void MoveOffScript(nint panel)
    {
        if (panel == 0) return;
        var screen = Msg.SendRect(Msg.Send(panel, Sel.Get("screen")), Sel.Get("visibleFrame"));
        var frame = Msg.SendRect(panel, Sel.Get("frame"));
        Msg.SendVoid(panel, Sel.Get("setFrameTopLeftPoint:"), new CGPoint(screen.X + screen.Width - frame.Width, screen.Y + screen.Height));
    }

    private static void SetPanelColor(nint panel, double r, double g, double b, double a)
    {
        using var pool = AutoreleasePool.Push();
        Msg.SendVoid(panel, Sel.Get("setColor:"), Msg.Send(ObjCRuntime.GetClass("NSColor"), Sel.Get("colorWithSRGBRed:green:blue:alpha:"), r, g, b, a));
    }

    private static bool Near(Color a, Color b) =>
        Math.Abs(a.R - b.R) < 0.01 && Math.Abs(a.G - b.G) < 0.01 && Math.Abs(a.B - b.B) < 0.01 && Math.Abs(a.A - b.A) < 0.01;

    private static string Escape(string keyEquivalent) => keyEquivalent switch
    {
        "" => "(no key)",
        "\r" => "Return",
        "\u001b" => "Escape",
        _ => keyEquivalent,
    };

    /// <summary>The buttons in a window's views, in the order the view tree holds them.</summary>
    private static List<(nint Handle, string Title, string KeyEquivalent)> ButtonsIn(nint window)
    {
        var buttons = new List<(nint, string, string)>();
        var buttonClass = ObjCRuntime.GetClass("NSButton");
        void Walk(nint view)
        {
            if (Msg.SendBool(view, Sel.Get("isKindOfClass:"), buttonClass))
                buttons.Add((view, NSString.ToManaged(Msg.Send(view, Sel.Get("title"))), NSString.ToManaged(Msg.Send(view, Sel.Get("keyEquivalent")))));
            var subviews = Msg.Send(view, Sel.Get("subviews"));
            var count = subviews == 0 ? 0 : Msg.Send(subviews, Sel.Get("count"));
            for (nint i = 0; i < count; i++) Walk(Msg.Send(subviews, Sel.Get("objectAtIndex:"), i));
        }
        using var pool = AutoreleasePool.Push();
        var content = Msg.Send(window, Sel.Get("contentView"));
        if (content != 0) Walk(Msg.Send(content, Sel.Get("superview")) is var frame and not 0 ? frame : content);
        return buttons;
    }
}

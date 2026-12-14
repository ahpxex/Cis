using Cis.Interop.ObjC;

namespace Cis.Platform.MacOS.WindowTests;

internal sealed partial class WindowScript
{
    private readonly List<GestureEvent> _gestures = [];

    /// <summary>
    /// The Services menu served from the editable (through a private pasteboard: nothing the user copied is touched),
    /// the trackpad's look-up gesture, and the system's spell checker checking text, suggesting and ignoring words in
    /// a document of its own. Nothing is learned, which would write the user's own dictionary; the dictionary's popover
    /// (<see cref="IPlatformView.TryLookUp"/>) isn't shown, as it would stay up over the window.
    /// </summary>
    private async Task TextServices(MacView view)
    {
        Step("services");
        var content = view.ContentView;
        var stringType = MacView.StringType;
        using (AutoreleasePool.Push())
        {
            var pngType = Frameworks.ReadPointerConstant(Frameworks.AppKitHandle, "NSPasteboardTypePNG");
            bool Serves(nint send, nint returned) => Msg.Send(content, Sel.Get("validRequestorForSendType:returnType:"), send, returned) == content;

            var editable = new Editable();
            editable.Text.Append("hello world");
            view.SetTextInput(editable);
            Check(!Serves(stringType, 0), "nothing selected: no service is offered the selection");
            Check(Serves(0, stringType), "a service giving text is offered where text can be typed");
            editable.Selection = new TextRange(6, 11);
            Check(Serves(stringType, 0) && Serves(stringType, stringType), "selected text is offered to services, and they may replace it");
            Check(!Serves(pngType, 0), "the view offers services only text");
            var oldName = Frameworks.ReadPointerConstant(Frameworks.AppKitHandle, "NSStringPboardType");
            Check(Serves(oldName, oldName), "a service asking for text by its name before macOS 10.6 is served too");

            var pasteboard = Msg.Send(ObjCRuntime.GetClass("NSPasteboard"), Sel.Get("pasteboardWithUniqueName"));
            try
            {
                var types = Msg.Send(ObjCRuntime.GetClass("NSArray"), Sel.Get("arrayWithObject:"), stringType);
                Check(Msg.SendBool(content, Sel.Get("writeSelectionToPasteboard:types:"), pasteboard, types), "the selection is written for the service");
                var written = NSString.ToManaged(Msg.Send(pasteboard, Sel.Get("stringForType:"), stringType));
                Check(written == "world", $"the service reads the selected text: '{written}'");
                _ = Msg.Send(pasteboard, Sel.Get("clearContents"));
                _ = Msg.SendBool(pasteboard, Sel.Get("setString:forType:"), NSString.Create("WORLD"), stringType);
                Check(Msg.SendBool(content, Sel.Get("readSelectionFromPasteboard:"), pasteboard), "what the service gives back is read");
                Check(editable.Text.ToString() == "hello WORLD" && editable.Selection == TextRange.Caret(11),
                    $"it replaces the selection as typed text would: '{editable.Text}' {editable.Selection}");

                editable.Selection = new TextRange(0, 5);
                view.SetTextInput(editable, new TextInputOptions(IsReadOnly: true));
                Check(Serves(stringType, 0) && !Serves(stringType, stringType) && !Serves(0, stringType),
                    "read-only text is offered to services that read it, not to those that would change it");
                Check(!Msg.SendBool(content, Sel.Get("readSelectionFromPasteboard:"), pasteboard) && editable.Text.ToString() == "hello WORLD",
                    "read-only text isn't replaced");
                view.SetTextInput(editable, new TextInputOptions(TextInputKind.Password));
                Check(!Serves(stringType, 0) && !Serves(0, stringType), "a password is never offered to services");
                Check(!Msg.SendBool(content, Sel.Get("writeSelectionToPasteboard:types:"), pasteboard, types), "nor written for one");
                view.SetTextInput(null);
                Check(!Serves(stringType, 0) && !Serves(0, stringType), "without an editable the view serves no service");
            }
            finally
            {
                Msg.SendVoid(pasteboard, Sel.Get("releaseGlobally"));
            }
        }

        Step("look up");
        _gestures.Clear();
        var height = view.Metrics.Size.Height;
        using (AutoreleasePool.Push()) Msg.SendVoid(content, Sel.Get("quickLookWithEvent:"), MouseEvent(LeftMouseDown, 120, height - 40));
        Check(_gestures is [{ Kind: GestureKind.LookUp, Position.X: 120, Position.Y: 40, Delta: 0 }],
            $"a three-finger tap or force click asks the handler to look up what is under it: {string.Join(", ", _gestures)}");
        Check(view.SupportsLookUp && Msg.SendBool(content, Sel.Get("respondsToSelector:"), Sel.Get("showDefinitionForAttributedString:atPoint:")),
            "the view can show the dictionary's definition of a word");

        Step("spelling");
        if (_platform!.SpellChecker is not { } checker)
        {
            Check(false, "macOS has a spell checker");
            return;
        }
        var available = MacSpellChecker.ReadLanguages(available: true);
        Check(checker.Languages.All(available.Contains), $"the user's languages are ones the system checks: {string.Join(", ", checker.Languages)}");
        var english = available.Contains("en") ? "en" : available.FirstOrDefault(l => l.StartsWith("en", StringComparison.Ordinal));
        if (english is null)
        {
            NotChecked($"checking English: the system has no English dictionary ({string.Join(", ", available)})");
            return;
        }
        const string Text = "Ths sentence has a mispelled word.";
        string Words(IReadOnlyList<TextRange> ranges) => string.Join(" ", ranges.Select(r => Text[r.Start..r.End]));
        using (var document = checker.OpenDocument())
        {
            var misspelled = await document.CheckAsync(Text, english);
            Check(Words(misspelled) == "Ths mispelled", $"the words the checker doesn't know, in {english}: {Words(misspelled)}");
            var told = await document.CheckAsync(Text, null);
            Check(Words(told) == "Ths mispelled", $"the same in the language the system tells: {Words(told)}");
            if (misspelled.Count == 2)
            {
                var guesses = document.Suggest(Text, misspelled[1], english);
                Check(guesses.Contains("misspelled"), $"what the word may be meant as: {string.Join(", ", guesses)}");
            }
            document.Ignore("Ths");
            var ignored = await document.CheckAsync(Text, english);
            Check(Words(ignored) == "mispelled", $"an ignored word is no longer marked in its document: {Words(ignored)}");
            using var other = checker.OpenDocument();
            var elsewhere = await other.CheckAsync(Text, english);
            Check(Words(elsewhere) == "Ths mispelled", $"but still is in another: {Words(elsewhere)}");
            var unknown = await other.CheckAsync(Text, "xx-no-such-language");
            Check(unknown.Count == 0, "a language the system doesn't check marks nothing");
        }
        Check(!checker.HasLearned("Ths"), "ignoring a word didn't teach it to the user's dictionary");
    }
}

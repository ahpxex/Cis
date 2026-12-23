using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using Cis.Interop.Windows;

namespace Cis.Platform.Windows.WindowTests;

/// <summary>
/// The text services framework's input methods editing the view's text through its store, as an input method does:
/// edit sessions on the view's context, made with the platform's client id (an input method's own is no different to
/// the store), inserting text, starting a composition, composing in it, committing its first part, ending it, saying
/// which clause it converts, taking committed text back into a composition, and where the candidates go; a read-only
/// editable and a password, which refuse compositions, the password's window having the document with the keyboard's
/// input methods off instead; and no editable, for which the window has the document with no text.
/// </summary>
internal sealed unsafe partial class WindowScript
{
    private void TextServicesInput(WinView view)
    {
        Step("text services");
        if (((WinPlatform)_platform!).TextServices is not { } services || view.TextStore is not { } store)
        {
            Fail("the text services framework started and the view has a text store");
            return;
        }
        var editable = new Editable();
        view.SetTextInput(editable);
        var context = store.Context;

        var inserted = Edit(services, context, cookie =>
        {
            var insert = Query<ITfInsertAtSelection>(context, ITfContext.IID_ITfInsertAtSelection);
            ITfRange* range = null;
            fixed (char* text = "ab")
            {
                Check(insert->InsertTextAtSelection(cookie, 0, text, 2, &range) >= 0, "an input method inserts text at the selection");
            }
            Com.Release(ref range);
            Com.Release(ref insert);
        });
        Check(inserted && editable.Text.ToString() == "ab" && editable.Composition is null && editable.Selection == TextRange.Caret(2),
            $"text inserted with no composition is committed, the caret after it: '{editable.Text}', {editable.Selection}, {editable.Composition}");

        var composed = new List<string>();
        _ = Edit(services, context, cookie =>
        {
            var insert = Query<ITfInsertAtSelection>(context, ITfContext.IID_ITfInsertAtSelection);
            var compositions = Query<ITfContextComposition>(context, ITfContext.IID_ITfContextComposition);
            ITfRange* at = null;
            ITfComposition* composition = null;
            ITfRange* range = null;
            ITfRange* rest = null;
            try
            {
                var queried = insert->InsertTextAtSelection(cookie, TextServices.TF_IAS_QUERYONLY, null, 0, &at);
                var started = at is null ? 0 : compositions->StartComposition(cookie, at, s_compositionSink, &composition);
                Check(composition is not null, $"a composition starts at the selection: the query 0x{queried:X8}, the start 0x{started:X8}");
                if (composition is null) return;
                _ = composition->GetRange(&range);
                fixed (char* kana = "にほ")
                {
                    _ = range->SetText(cookie, 0, kana, 2);
                }
                composed.Add($"{editable.Text}|{editable.Composition}");
                fixed (char* kanji = "日本")
                {
                    _ = range->SetText(cookie, 0, kanji, 2);
                }
                composed.Add($"{editable.Text}|{editable.Composition}");
                // The first character committed: the composition's start moves past it.
                _ = range->Clone(&rest);
                int moved;
                _ = rest->ShiftStart(cookie, 1, &moved, null);
                _ = composition->ShiftStart(cookie, rest);
                composed.Add($"{editable.Text}|{editable.Composition}");
                _ = composition->EndComposition(cookie);
                composed.Add($"{editable.Text}|{editable.Composition}");
            }
            finally
            {
                Com.Release(ref rest);
                Com.Release(ref range);
                Com.Release(ref composition);
                Com.Release(ref at);
                Com.Release(ref compositions);
                Com.Release(ref insert);
            }
        });
        Check(composed.SequenceEqual(["abにほ|[2, 4)", "ab日本|[2, 4)", "ab日本|[3, 4)", "ab日本|"]),
            $"what is composed is the client's composition, converted in place, its first part committed, then all of it: {string.Join(", ", composed)}");

        TargetClause(services, context, editable);

        var reconverted = "";
        var candidates = new User32.RECT();
        _ = Edit(services, context, cookie =>
        {
            var compositions = Query<ITfContextComposition>(context, ITfContext.IID_ITfContextComposition);
            ITfRange* range = null;
            ITfComposition* composition = null;
            ITfContextView* shown = null;
            try
            {
                // The range over "日本": the selection's (the caret after it) moved back over two characters.
                range = Selection(context, cookie);
                if (range is null) return;
                int moved;
                _ = range->ShiftStart(cookie, -2, &moved, null);
                if (compositions->StartComposition(cookie, range, s_compositionSink, &composition) >= 0 && composition is not null)
                {
                    reconverted = $"{editable.Text}|{editable.Composition}";
                    _ = composition->EndComposition(cookie);
                }
                int clipped;
                User32.RECT shownAt;
                if (context->GetActiveView(&shown) >= 0 && shown is not null && shown->GetTextExt(cookie, range, &shownAt, &clipped) >= 0) candidates = shownAt;
            }
            finally
            {
                Com.Release(ref shown);
                Com.Release(ref composition);
                Com.Release(ref range);
                Com.Release(ref compositions);
            }
        });
        Check(reconverted == "ab日本|[2, 4)", $"a composition started over committed text takes it back as composed (reconversion): {reconverted}");
        var expected = ScreenRect(view, editable.Bounds);
        Check(candidates.Left == expected.Left && candidates.Top == expected.Top && candidates.Right == expected.Right && candidates.Bottom == expected.Bottom,
            $"the text's place, which candidates are shown beside, is the client's on the screen, in pixels: {Describe(candidates)}, the client's {Describe(expected)}");

        view.SetTextInput(editable, new TextInputOptions(IsReadOnly: true));
        Check(!StartsComposition(services, context) && !Inserts(services, context, "x") && editable.Text.ToString() == "ab日本",
            $"a read-only editable takes no composition and no text: '{editable.Text}'");

        view.SetTextInput(editable, new TextInputOptions(TextInputKind.Password));
        Check(KeyboardDisabled(services.DisabledContext) == 1, "the disabled document's context has the keyboard's input methods turned off");
        if (FocusedDocument(view, services) is { } secret) Check(secret == (nint)services.Disabled, "a password's window has the disabled document: its keys type as characters");
        else NotChecked("the document a password's window has: the view hasn't the keyboard");
        Check(!StartsComposition(services, context), "and the store takes no composition for it");
        view.SetTextInput(editable);
        if (FocusedDocument(view, services) is { } plain) Check(plain != (nint)services.Disabled && plain != (nint)services.Empty, "a plain editable's window has the store's document again");

        view.SetTextInput(null);
        if (FocusedDocument(view, services) is { } none)
            Check(none == (nint)services.Empty, "with no editable, the window's document is the one with no text: input methods are off");
        else
            NotChecked("the document with the keyboard: the view hasn't the keyboard");
    }

    /// <summary>
    /// The clause an input method converts, which it says in the text's display attributes with only a caret selected: the
    /// client selects it, as text input's contract asks, while the input method is still given its own caret. The
    /// attributes are those of an input method installed; with none that has them, this isn't checked.
    /// </summary>
    private void TargetClause(WinTextServices services, ITfContext* context, Editable editable)
    {
        if (DisplayAttribute(services, TextServices.TF_ATTR_TARGET_CONVERTED) is not { } target
            || DisplayAttribute(services, TextServices.TF_ATTR_CONVERTED) is not { } converted)
        {
            NotChecked("the clause an input method converts: none installed has display attributes for it");
            return;
        }
        var start = editable.Length;
        ITfComposition* composition = null;
        ITfRange* range = null;
        var carets = new List<TextRange>();
        var shown = new List<string>();
        try
        {
            _ = Edit(services, context, cookie =>
            {
                var compositions = Query<ITfContextComposition>(context, ITfContext.IID_ITfContextComposition);
                var at = Selection(context, cookie);
                ITfComposition* made = null;
                ITfRange* all = null;
                _ = compositions->StartComposition(cookie, at, s_compositionSink, &made);
                if (made is not null)
                {
                    _ = made->GetRange(&all);
                    fixed (char* text = "私は日本語を")
                    {
                        _ = all->SetText(cookie, 0, text, 6);
                    }
                }
                composition = made;
                range = all;
                Com.Release(ref at);
                Com.Release(ref compositions);
            });
            if (composition is null || range is null)
            {
                Fail("a composition starts for its clauses");
                return;
            }
            // The first clause, then the second, then none (back to typing).
            foreach (var (first, second) in new[] { (target, converted), (converted, target), (converted, converted) })
            {
                _ = Edit(services, context, cookie =>
                {
                    Attribute(context, cookie, range, 0, 2, first);
                    Attribute(context, cookie, range, 2, 6, second);
                    Caret(context, cookie, range);
                });
                shown.Add($"{editable.Selection.Start - start}..{editable.Selection.End - start}");
                _ = Edit(services, context, cookie =>
                {
                    var selected = Selection(context, cookie);
                    if (ITfRange.Extent(selected, out var from, out var length)) carets.Add(new TextRange(from - start, from - start + length));
                    Com.Release(ref selected);
                });
            }
            _ = Edit(services, context, cookie => _ = composition->EndComposition(cookie));
        }
        finally
        {
            Com.Release(ref range);
            Com.Release(ref composition);
        }
        Check(shown.SequenceEqual(["0..2", "2..6", "6..6"]), $"the client selects the clause being converted, then the caret with none: {string.Join(", ", shown)}");
        Check(carets.Count == 3 && carets.TrueForAll(static c => c == TextRange.Caret(6)), $"while the input method is given its own caret: {string.Join(", ", carets)}");
        Check(editable.Composition is null && editable.Selection == TextRange.Caret(start + 6), $"and the caret follows the text once it is committed: {editable.Selection}");
        editable.CommitText("", new TextRange(start, start + 6));
        _view!.NotifyTextInputChanged(TextInputChanges.Text | TextInputChanges.Selection);
    }

    /// <summary>The atom of a display attribute of an installed input method that says text is <paramref name="kind"/> (<c>TF_DA_ATTR_INFO</c>); null if none does.</summary>
    private static uint? DisplayAttribute(WinTextServices services, int kind)
    {
        IEnumTfDisplayAttributeInfo* all = null;
        if (services.DisplayAttributes is null || services.Categories is null || services.DisplayAttributes->EnumDisplayAttributeInfo(&all) < 0 || all is null) return null;
        uint? found = null;
        ITfDisplayAttributeInfo* info = null;
        while (found is null && all->Next(&info))
        {
            TextServices.TF_DISPLAYATTRIBUTE attribute;
            Guid id;
            uint atom;
            if (info->GetAttributeInfo(&attribute) >= 0 && attribute.bAttr == kind && info->GetGuid(&id) >= 0 && services.Categories->RegisterGuid(&id, &atom) >= 0) found = atom;
            Com.Release(ref info);
        }
        Com.Release(ref all);
        return found;
    }

    /// <summary>Gives <paramref name="from"/> to <paramref name="to"/> of <paramref name="range"/> a display attribute, as its input method does.</summary>
    private static void Attribute(ITfContext* context, uint cookie, ITfRange* range, int from, int to, uint atom)
    {
        var id = TextServices.GUID_PROP_ATTRIBUTE;
        ITfProperty* property = null;
        ITfRange* part = null;
        int moved;
        if (context->GetProperty(&id, &property) >= 0 && range->Clone(&part) >= 0)
        {
            _ = part->Collapse(cookie, TextServices.TF_ANCHOR_START);
            _ = part->ShiftEnd(cookie, to, &moved, null);
            _ = part->ShiftStart(cookie, from, &moved, null);
            var value = TextServices.Variant.Int32((int)atom);
            _ = property->SetValue(cookie, part, &value);
        }
        Com.Release(ref part);
        Com.Release(ref property);
    }

    /// <summary>Puts the caret at the end of <paramref name="range"/>.</summary>
    private static void Caret(ITfContext* context, uint cookie, ITfRange* range)
    {
        ITfRange* end = null;
        _ = range->Clone(&end);
        _ = end->Collapse(cookie, TextServices.TF_ANCHOR_END);
        var selection = new TextServices.TF_SELECTION { range = end, ase = TextServices.TS_AE_END };
        _ = context->SetSelection(cookie, 1, &selection);
        Com.Release(ref end);
    }

    // What an input method hears of its compositions ended by others (the test's never are): one for all of them.
    private static readonly void* s_compositionSink = ComObjects.InterfaceOf<ITfCompositionSink>(new CompositionSink());

    /// <summary>The document TSF gives the keyboard, where the view has it; null where it hasn't.</summary>
    private static nint? FocusedDocument(WinView view, WinTextServices services)
    {
        if (User32.GetFocus() != view.Handle) return null;
        ITfDocumentMgr* focused = null;
        _ = services.Manager->GetFocus(&focused);
        var found = (nint)focused;
        Com.Release(ref focused);
        return found;
    }

    /// <summary>Runs <paramref name="session"/> as an edit session on <paramref name="context"/>, read and write, at once; whether it ran.</summary>
    private static bool Edit(WinTextServices services, ITfContext* context, Action<uint> session)
    {
        var unknown = ComObjects.InterfaceOf<ITfEditSession>(new EditSession(session));
        try
        {
            int result;
            return context->RequestEditSession(services.ClientId, unknown, TextServices.TF_ES_SYNC | TextServices.TF_ES_READWRITE, &result) >= 0 && result >= 0;
        }
        finally
        {
            var held = (IUnknown*)unknown;
            Com.Release(ref held);
        }
    }

    private bool StartsComposition(WinTextServices services, ITfContext* context)
    {
        var started = false;
        _ = Edit(services, context, cookie =>
        {
            var compositions = Query<ITfContextComposition>(context, ITfContext.IID_ITfContextComposition);
            var range = Selection(context, cookie);
            ITfComposition* composition = null;
            if (range is not null && compositions->StartComposition(cookie, range, s_compositionSink, &composition) >= 0 && composition is not null)
            {
                started = true;
                _ = composition->EndComposition(cookie);
            }
            Com.Release(ref composition);
            Com.Release(ref range);
            Com.Release(ref compositions);
        });
        return started;
    }

    private static bool Inserts(WinTextServices services, ITfContext* context, string text)
    {
        var done = false;
        _ = Edit(services, context, cookie =>
        {
            var insert = Query<ITfInsertAtSelection>(context, ITfContext.IID_ITfInsertAtSelection);
            ITfRange* range = null;
            fixed (char* chars = text)
            {
                done = insert->InsertTextAtSelection(cookie, 0, chars, text.Length, &range) >= 0;
            }
            Com.Release(ref range);
            Com.Release(ref insert);
        });
        return done;
    }

    /// <summary>The context's selection as a range, owned; null if it has none.</summary>
    private static ITfRange* Selection(ITfContext* context, uint cookie)
    {
        var selection = new TextServices.TF_SELECTION();
        uint fetched;
        return context->GetSelection(cookie, TextServices.TS_DEFAULT_SELECTION, 1, &selection, &fetched) >= 0 && fetched == 1 ? selection.range : null;
    }

    /// <summary>The value of the context's keyboard-disabled compartment; -1 if it couldn't be read.</summary>
    private static int KeyboardDisabled(ITfContext* context)
    {
        var compartments = Query<ITfCompartmentMgr>(context, ITfContext.IID_ITfCompartmentMgr);
        ITfCompartment* compartment = null;
        try
        {
            var id = TextServices.GUID_COMPARTMENT_KEYBOARD_DISABLED;
            var value = new TextServices.Variant();
            if (compartments is null || compartments->GetCompartment(&id, &compartment) < 0 || compartment->GetValue(&value) < 0) return -1;
            return value.vt == TextServices.Variant.VT_I4 ? (int)value.value : 0;
        }
        finally
        {
            Com.Release(ref compartment);
            Com.Release(ref compartments);
        }
    }

    /// <summary>The <typeparamref name="T"/> interface of <paramref name="context"/>, owned; null if it has none.</summary>
    private static T* Query<T>(ITfContext* context, Guid iid)
        where T : unmanaged
    {
        T* found = null;
        _ = ((IUnknown*)context)->QueryInterface(&iid, (void**)&found);
        return found;
    }

    /// <summary>A rectangle in the view's logical units on the screen, in pixels, rounded outward.</summary>
    private static User32.RECT ScreenRect(WinView view, Rect rect)
    {
        var scale = view.Scale;
        var origin = new User32.POINT();
        _ = User32.ClientToScreen(view.Handle, &origin);
        return new User32.RECT
        {
            Left = origin.X + (int)MathF.Floor(rect.X * scale),
            Top = origin.Y + (int)MathF.Floor(rect.Y * scale),
            Right = origin.X + (int)MathF.Ceiling(rect.Right * scale),
            Bottom = origin.Y + (int)MathF.Ceiling(rect.Bottom * scale),
        };
    }

    private static string Describe(User32.RECT r) => $"({r.Left}, {r.Top})–({r.Right}, {r.Bottom})";

    /// <summary>An input method's edit session (<c>ITfEditSession</c>): runs the test's code with the session's cookie.</summary>
    [GeneratedComClass]
    private sealed partial class EditSession(Action<uint> session) : ITfEditSession
    {
        public int DoEditSession(uint cookie)
        {
            session(cookie);
            return 0;
        }
    }
}

/// <summary>What an input method hears when another ends its composition (<c>ITfCompositionSink</c>).</summary>
[GeneratedComInterface]
[Guid("A781718C-579A-4B15-A280-32B8577ACC5E")]
internal unsafe partial interface ITfCompositionSink
{
    [PreserveSig]
    int OnCompositionTerminated(uint cookie, void* composition);
}

/// <summary>An input method's composition sink, which hears nothing it needs.</summary>
[GeneratedComClass]
internal sealed unsafe partial class CompositionSink : ITfCompositionSink
{
    public int OnCompositionTerminated(uint cookie, void* composition) => 0;
}

/// <summary>An edit session (<c>ITfEditSession</c>), which TSF runs under the lock it was asked with.</summary>
[GeneratedComInterface]
[Guid("AA80E803-2021-11D2-93E0-0060B067B86E")]
internal partial interface ITfEditSession
{
    [PreserveSig]
    int DoEditSession(uint cookie);
}

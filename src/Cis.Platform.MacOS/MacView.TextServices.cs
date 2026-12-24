using Cis.Interop.ObjC;

namespace Cis.Platform.MacOS;

/// <summary>
/// What the system offers for the text the view edits: the Services menu (<c>NSServicesMenuRequestor</c>), served from
/// the active <see cref="ITextInputClient"/>, and Look Up (<see cref="TryLookUp"/>, and the trackpad's gesture for it,
/// <c>quickLookWithEvent:</c>).
/// </summary>
/// <remarks>
/// A service is offered plain text: the selection, when there is one and it isn't a password's; one that returns text
/// only where the text can be edited, and what it returns replaces the selection as typed text would. The types are
/// registered with <c>-[NSApplication registerServicesMenuSendTypes:returnTypes:]</c> when the menu is built.
/// </remarks>
internal sealed partial class MacView
{
    /// <summary>The pasteboard type services exchange text as: <c>NSPasteboardTypeString</c>.</summary>
    internal static nint StringType => Frameworks.ReadPointerConstant(Frameworks.AppKitHandle, "NSPasteboardTypeString");

    // What services may ask for plain text as: the type, or its name before macOS 10.6, which services that declare
    // it still use.
    private static bool IsStringType(nint type) =>
        type != 0 && (Msg.SendBool(type, Sel.Get("isEqualToString:"), StringType) ||
            Msg.SendBool(type, Sel.Get("isEqualToString:"), Frameworks.ReadPointerConstant(Frameworks.AppKitHandle, "NSStringPboardType")));

    /// <summary>
    /// <c>validRequestorForSendType:returnType:</c>: whether the view serves a service taking <paramref name="sendType"/>
    /// and giving <paramref name="returnType"/> (either may be nil, not both). AppKit asks whenever it updates the menu.
    /// </summary>
    internal bool ServesService(nint sendType, nint returnType)
    {
        if (_closed || TextInput is not { } client || TextInputOptions.Kind == TextInputKind.Password) return false;
        if (sendType == 0 && returnType == 0) return false;
        if (sendType != 0 && (!IsStringType(sendType) || client.Selection.IsEmpty)) return false;
        if (returnType != 0 && (!IsStringType(returnType) || TextInputOptions.IsReadOnly)) return false;
        return true;
    }

    /// <summary>
    /// <c>writeSelectionToPasteboard:types:</c>: the selected text, as plain text, for the service chosen, under each
    /// plain-text type it asks for (so that one asking by the old name finds it too).
    /// </summary>
    internal bool WriteSelection(nint pasteboard, nint types)
    {
        if (!ServesService(StringType, 0) || TextInput is not { } client) return false;
        using var pool = AutoreleasePool.Push();
        var asked = Msg.Send(ObjCRuntime.GetClass("NSMutableArray"), Sel.Get("array"));
        var count = Msg.Send(types, Sel.Get("count"));
        for (nint i = 0; i < count; i++)
        {
            var type = Msg.Send(types, Sel.Get("objectAtIndex:"), i);
            if (IsStringType(type)) Msg.SendVoid(asked, Sel.Get("addObject:"), type);
        }
        if (Msg.Send(asked, Sel.Get("count")) == 0) return false;
        _ = Msg.Send(pasteboard, Sel.Get("declareTypes:owner:"), asked, 0);
        var text = NSString.Create(client.GetText(client.Selection));
        var written = true;
        for (nint i = 0; i < Msg.Send(asked, Sel.Get("count")); i++)
        {
            written &= Msg.SendBool(pasteboard, Sel.Get("setString:forType:"), text, Msg.Send(asked, Sel.Get("objectAtIndex:"), i));
        }
        return written;
    }

    /// <summary><c>readSelectionFromPasteboard:</c>: the text the service gave back replaces the selection.</summary>
    internal bool ReadSelection(nint pasteboard)
    {
        if (!ServesService(0, StringType) || TextInput is not { } client) return false;
        using var pool = AutoreleasePool.Push();
        var text = Msg.Send(pasteboard, Sel.Get("stringForType:"), StringType);
        if (text == 0) text = Msg.Send(pasteboard, Sel.Get("stringForType:"), Frameworks.ReadPointerConstant(Frameworks.AppKitHandle, "NSStringPboardType"));
        if (text == 0) return false;
        Router.InsertText(NSString.ToManaged(text), TextInputRouter.ToNSRange(client.Selection));
        return true;
    }

    /// <summary><c>quickLookWithEvent:</c>: a three-finger tap or a force click, looking up what is under it.</summary>
    internal void OnLookUpGesture(nint e)
    {
        if (_closed) return;
        var position = EventTranslation.Position(e, _view);
        _handler.OnGesture(new GestureEvent(GestureKind.LookUp, position, 0, GesturePhase.None,
            EventTranslation.Modifiers(Msg.Send(e, Sel.Get("modifierFlags"))), EventTranslation.Timestamp(e)));
    }

    /// <inheritdoc/>
    public bool SupportsLookUp => true;

    /// <inheritdoc/>
    public bool SupportsEmojiPanel => true;

    /// <inheritdoc/>
    /// <remarks>
    /// AppKit's <c>orderFrontCharacterPalette:</c>, which the Edit menu's Emoji &amp; Symbols sends too: the panel shows
    /// beside the caret, asks where that is as an input method does, and inserts through the view's text input.
    /// </remarks>
    public bool TryShowEmojiPanel()
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        _platform.Dispatcher.VerifyAccess();
        if (!Msg.SendBool(_window, Sel.Get("isKeyWindow")) || TextInput is null || TextInputOptions.IsReadOnly) return false;
        Msg.SendVoid(Msg.Send(ObjCRuntime.GetClass("NSApplication"), Sel.Get("sharedApplication")), Sel.Get("orderFrontCharacterPalette:"), 0);
        return true;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// <c>-[NSView showDefinitionForAttributedString:atPoint:]</c>, with the text in its font, so that the system draws
    /// the word again highlighted over where the view shows it (the view is flipped: the point is the baseline's start
    /// in its own coordinates).
    /// </remarks>
    public bool TryLookUp(LookUpText text)
    {
        ArgumentException.ThrowIfNullOrEmpty(text.Text);
        if (!(text.FontSize > 0)) throw new ArgumentOutOfRangeException(nameof(text), "The font's size is positive.");
        ObjectDisposedException.ThrowIf(_closed, this);
        _platform.Dispatcher.VerifyAccess();
        using var pool = AutoreleasePool.Push();
        var fontClass = ObjCRuntime.GetClass("NSFont");
        var font = text.FontName is { } name ? Msg.Send(fontClass, Sel.Get("fontWithName:size:"), NSString.Create(name), (double)text.FontSize) : 0;
        if (font == 0) font = Msg.Send(fontClass, Sel.Get("systemFontOfSize:"), (double)text.FontSize);
        var attributes = Msg.Send(ObjCRuntime.GetClass("NSDictionary"), Sel.Get("dictionaryWithObject:forKey:"), font,
            Frameworks.ReadPointerConstant(Frameworks.AppKitHandle, "NSFontAttributeName"));
        var attributed = Msg.Send(Msg.Send(ObjCRuntime.GetClass("NSAttributedString"), Sel.Get("alloc")),
            Sel.Get("initWithString:attributes:"), NSString.Create(text.Text), attributes);
        Msg.SendVoid(_view, Sel.Get("showDefinitionForAttributedString:atPoint:"), attributed,
            new CGPoint(text.BaselineOrigin.X, text.BaselineOrigin.Y));
        ObjCRuntime.objc_release(attributed);
        return true;
    }
}

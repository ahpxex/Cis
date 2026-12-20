using Cis.Interop.Linux;

namespace Cis.Platform.Linux;

// Text, EditableText, Hypertext and Hyperlink. Offsets are characters (code points), as AT-SPI counts them; each is
// converted to the node's UTF-16 offsets through the object's copy of its text (AtspiText), and kept within it.
internal sealed partial class AtspiBridge
{
    private sealed class TextInterface(AtspiBridge bridge) : AtspiInterface(bridge, s_info)
    {
        private static readonly DBusInterfaceInfo s_info = new(Atspi.TextInterface,
            [
                new("GetStringAtOffset", [Arg("offset", "i"), Arg("granularity", "u")], [Arg("text", "s"), Arg("start", "i"), Arg("end", "i")]),
                new("GetText", [Arg("start", "i"), Arg("end", "i")], [Arg("text", "s")]),
                new("SetCaretOffset", [Arg("offset", "i")], [Arg("done", "b")]),
                new("GetTextBeforeOffset", [Arg("offset", "i"), Arg("type", "u")], [Arg("text", "s"), Arg("start", "i"), Arg("end", "i")]),
                new("GetTextAtOffset", [Arg("offset", "i"), Arg("type", "u")], [Arg("text", "s"), Arg("start", "i"), Arg("end", "i")]),
                new("GetTextAfterOffset", [Arg("offset", "i"), Arg("type", "u")], [Arg("text", "s"), Arg("start", "i"), Arg("end", "i")]),
                new("GetCharacterAtOffset", [Arg("offset", "i")], [Arg("character", "i")]),
                new("GetAttributeValue", [Arg("offset", "i"), Arg("name", "s")], [Arg("value", "s")]),
                new("GetAttributes", [Arg("offset", "i")], [Arg("attributes", "a{ss}"), Arg("start", "i"), Arg("end", "i")]),
                new("GetDefaultAttributes", outArgs: [Arg("attributes", "a{ss}")]),
                new("GetCharacterExtents", [Arg("offset", "i"), Arg("coord_type", "u")], [Arg("x", "i"), Arg("y", "i"), Arg("width", "i"), Arg("height", "i")]),
                new("GetOffsetAtPoint", [Arg("x", "i"), Arg("y", "i"), Arg("coord_type", "u")], [Arg("offset", "i")]),
                new("GetNSelections", outArgs: [Arg("count", "i")]),
                new("GetSelection", [Arg("index", "i")], [Arg("start", "i"), Arg("end", "i")]),
                new("AddSelection", [Arg("start", "i"), Arg("end", "i")], [Arg("done", "b")]),
                new("RemoveSelection", [Arg("index", "i")], [Arg("done", "b")]),
                new("SetSelection", [Arg("index", "i"), Arg("start", "i"), Arg("end", "i")], [Arg("done", "b")]),
                new("GetRangeExtents", [Arg("start", "i"), Arg("end", "i"), Arg("coord_type", "u")], [Arg("x", "i"), Arg("y", "i"), Arg("width", "i"), Arg("height", "i")]),
                new("GetBoundedRanges",
                    [Arg("x", "i"), Arg("y", "i"), Arg("width", "i"), Arg("height", "i"), Arg("coord_type", "u"), Arg("x_clip", "u"), Arg("y_clip", "u")],
                    [Arg("ranges", "a(iisv)")]),
                new("GetAttributeRun", [Arg("offset", "i"), Arg("include_defaults", "b")], [Arg("attributes", "a{ss}"), Arg("start", "i"), Arg("end", "i")]),
                new("GetDefaultAttributeSet", outArgs: [Arg("attributes", "a{ss}")]),
                new("ScrollSubstringTo", [Arg("start", "i"), Arg("end", "i"), Arg("type", "u")], [Arg("done", "b")]),
                new("ScrollSubstringToPoint", [Arg("start", "i"), Arg("end", "i"), Arg("coord_type", "u"), Arg("x", "i"), Arg("y", "i")], [Arg("done", "b")]),
            ],
            properties: [new("CharacterCount", "i"), new("CaretOffset", "i")]);

        public override bool HandleCall(DBusMethodCall call)
        {
            var obj = NodeAt(call.Path);
            var text = obj.Text!;
            text.EnsureCurrent();
            var reader = call.GetReader();
            switch (call.Member)
            {
                case "GetStringAtOffset":
                    {
                        var offset = reader.ReadInt32();
                        var granularity = reader.ReadUInt32();
                        if (granularity > (uint)AtspiGranularity.Paragraph) throw new DBusException(DBusErrors.InvalidArgs, $"There is no granularity {granularity}.");
                        ReplyUnit(call, text, text.UnitAt((AtspiGranularity)granularity, text.ToUtf16(offset)));
                        return true;
                    }
                case "GetTextBeforeOffset":
                case "GetTextAtOffset":
                case "GetTextAfterOffset":
                    {
                        var offset = text.ToUtf16(reader.ReadInt32());
                        var type = reader.ReadUInt32();
                        if (type > (uint)AtspiBoundary.LineEnd) throw new DBusException(DBusErrors.InvalidArgs, $"There is no boundary type {type}.");
                        var boundary = (AtspiBoundary)type;
                        ReplyUnit(call, text, call.Member switch
                        {
                            "GetTextBeforeOffset" => text.BoundaryBefore(boundary, offset),
                            "GetTextAtOffset" => text.BoundaryAt(boundary, offset),
                            _ => text.BoundaryAfter(boundary, offset),
                        });
                        return true;
                    }
                case "GetText":
                    {
                        var start = reader.ReadInt32();
                        var end = reader.ReadInt32();
                        // An end of -1 (or any before the start) is the text's end.
                        Reply(call, text.Slice(text.ToUtf16(start, end < 0 ? text.CharacterCount : Math.Max(start, end))));
                        return true;
                    }
                case "SetCaretOffset":
                    {
                        var offset = text.ToUtf16(reader.ReadInt32());
                        Reply(call, Select(obj, new TextRange(offset, offset)));
                        return true;
                    }
                case "GetCharacterAtOffset":
                    {
                        var offset = reader.ReadInt32();
                        var at = text.ToUtf16(offset);
                        Reply(call, offset < 0 || at >= text.Value.Length ? 0 : char.ConvertToUtf32(text.Value, at));
                        return true;
                    }
                case "GetAttributeValue":
                    // Text has no attributes of its own: its runs all read alike.
                    Reply(call, "");
                    return true;
                case "GetAttributes":
                case "GetAttributeRun":
                    {
                        var reply = call.CreateReply("a{ss}ii");
                        reply.BeginArray();
                        reply.EndArray();
                        reply.WriteInt32(0);
                        reply.WriteInt32(text.CharacterCount);
                        call.Reply(reply);
                        return true;
                    }
                case "GetDefaultAttributes":
                case "GetDefaultAttributeSet":
                    {
                        var reply = call.CreateReply("a{ss}");
                        reply.BeginArray();
                        reply.EndArray();
                        call.Reply(reply);
                        return true;
                    }
                case "GetCharacterExtents":
                    {
                        var offset = reader.ReadInt32();
                        var origin = OriginFor(obj, reader.ReadUInt32());
                        var at = text.ToUtf16(offset);
                        var inText = offset >= 0 && at < text.Value.Length;
                        ReplyExtents(call, inText ? text.Source.GetBounds(text.UnitAt(AtspiGranularity.Char, at)) : null, origin);
                        return true;
                    }
                case "GetRangeExtents":
                    {
                        var range = text.ToUtf16(reader.ReadInt32(), reader.ReadInt32());
                        var origin = OriginFor(obj, reader.ReadUInt32());
                        ReplyExtents(call, text.Source.GetBounds(range), origin);
                        return true;
                    }
                case "GetOffsetAtPoint":
                    {
                        int x = reader.ReadInt32(), y = reader.ReadInt32();
                        var origin = OriginFor(obj, reader.ReadUInt32());
                        var offset = text.Source.GetOffsetAt(new Point(x + origin.X, y + origin.Y));
                        Reply(call, offset is { } found ? text.ToChars(found) : -1);
                        return true;
                    }
                case "GetNSelections":
                    Reply(call, text.Source.Selection.Start != text.Source.Selection.End ? 1 : 0);
                    return true;
                case "GetSelection":
                    {
                        var index = reader.ReadInt32();
                        var selection = text.Source.Selection;
                        var has = index == 0 && selection.Start != selection.End;
                        var reply = call.CreateReply("ii");
                        reply.WriteInt32(has ? text.ToChars(selection.Start) : 0);
                        reply.WriteInt32(has ? text.ToChars(selection.End) : 0);
                        call.Reply(reply);
                        return true;
                    }
                case "AddSelection":
                    {
                        var range = text.ToUtf16(reader.ReadInt32(), reader.ReadInt32());
                        // One selection at most: another can't be added to it.
                        var selection = text.Source.Selection;
                        Reply(call, selection.Start == selection.End && Select(obj, range));
                        return true;
                    }
                case "RemoveSelection":
                    {
                        var index = reader.ReadInt32();
                        var selection = text.Source.Selection;
                        Reply(call, index == 0 && selection.Start != selection.End && Select(obj, new TextRange(selection.End, selection.End)));
                        return true;
                    }
                case "SetSelection":
                    {
                        var index = reader.ReadInt32();
                        var range = text.ToUtf16(reader.ReadInt32(), reader.ReadInt32());
                        Reply(call, index == 0 && Select(obj, range));
                        return true;
                    }
                case "GetBoundedRanges":
                    {
                        var reply = call.CreateReply("a(iisv)");
                        reply.BeginArray();
                        reply.EndArray();
                        call.Reply(reply);
                        return true;
                    }
                case "ScrollSubstringTo":
                case "ScrollSubstringToPoint":
                    // The node scrolls itself into view, not a part of its text.
                    Reply(call, false);
                    return true;
                default:
                    return false;
            }
        }

        public override void GetProperty(string path, DBusPropertyInfo property, DBusMessageWriter writer)
        {
            var text = NodeAt(path).Text!;
            text.EnsureCurrent();
            switch (property.Name)
            {
                case "CharacterCount":
                    writer.WriteInt32(text.CharacterCount);
                    break;
                case "CaretOffset":
                    writer.WriteInt32(text.ToChars(text.Source.Selection.End));
                    break;
                default:
                    base.GetProperty(path, property, writer);
                    break;
            }
        }

        /// <summary>Selects <paramref name="range"/> in a node whose text is its own (not a label's words, which can't be selected).</summary>
        private static bool Select(AtspiNodeObject obj, TextRange range)
        {
            if (obj.Node.Text is not { } own) return false;
            own.SetSelection(range);
            return true;
        }

        private static void ReplyUnit(DBusMethodCall call, AtspiText text, TextRange range)
        {
            var reply = call.CreateReply("sii");
            reply.WriteString(text.Slice(range));
            reply.WriteInt32(text.ToChars(range.Start));
            reply.WriteInt32(text.ToChars(range.End));
            call.Reply(reply);
        }

        /// <summary>Replies where text is, or zeros for none (an offset past the text).</summary>
        private static void ReplyExtents(DBusMethodCall call, Rect? bounds, Point origin)
        {
            var reply = call.CreateReply("iiii");
            WriteRect(reply, bounds ?? default, bounds is null ? default : origin);
            call.Reply(reply);
        }
    }

    // ---- EditableText -----------------------------------------------------------------------------------------

    /// <summary>
    /// Edits by assistive technology, each as the whole new text (<see cref="IAccessibilityNode.SetValue(string)"/>):
    /// one step to undo, as the user replacing the text would. A password's text reads as bullets, so only setting all
    /// of it works there (and pasting into an empty one); copying from it copies nothing.
    /// </summary>
    private sealed class EditableTextInterface(AtspiBridge bridge) : AtspiInterface(bridge, s_info)
    {
        private static readonly DBusInterfaceInfo s_info = new(Atspi.EditableTextInterface,
            [
                new("SetTextContents", [Arg("text", "s")], [Arg("done", "b")]),
                new("InsertText", [Arg("position", "i"), Arg("text", "s"), Arg("length", "i")], [Arg("done", "b")]),
                new("CopyText", [Arg("start", "i"), Arg("end", "i")]),
                new("CutText", [Arg("start", "i"), Arg("end", "i")], [Arg("done", "b")]),
                new("DeleteText", [Arg("start", "i"), Arg("end", "i")], [Arg("done", "b")]),
                new("PasteText", [Arg("position", "i")], [Arg("done", "b")]),
            ]);

        public override bool HandleCall(DBusMethodCall call)
        {
            var obj = NodeAt(call.Path);
            var node = obj.Node;
            var text = obj.Text!;
            text.EnsureCurrent();
            var hidden = (node.States & AccessibilityStates.Protected) != 0;
            var reader = call.GetReader();
            switch (call.Member)
            {
                case "SetTextContents":
                    Reply(call, node.SetValue(reader.ReadString()));
                    return true;
                case "InsertText":
                    {
                        var position = text.ToUtf16(reader.ReadInt32());
                        var inserted = reader.ReadString();
                        var length = reader.ReadInt32();
                        // A length within the text takes that many of its characters; -1 (or more than it has) all.
                        if (length >= 0 && length < inserted.Length) inserted = inserted[..CharactersLength(inserted, length)];
                        Reply(call, !hidden && node.SetValue(text.Value.Insert(position, inserted)));
                        return true;
                    }
                case "CopyText":
                    {
                        var range = text.ToUtf16(reader.ReadInt32(), reader.ReadInt32());
                        if (!hidden && range.Start != range.End) Bridge._app.Clipboard?.SetText(text.Slice(range));
                        call.ReplyEmpty();
                        return true;
                    }
                case "CutText":
                    {
                        var range = text.ToUtf16(reader.ReadInt32(), reader.ReadInt32());
                        if (hidden || Bridge._app.Clipboard is not { } clipboard)
                        {
                            Reply(call, false);
                            return true;
                        }
                        var removed = text.Slice(range);
                        var done = node.SetValue(text.Value.Remove(range.Start, range.End - range.Start));
                        if (done && removed.Length > 0) clipboard.SetText(removed);
                        Reply(call, done);
                        return true;
                    }
                case "DeleteText":
                    {
                        var range = text.ToUtf16(reader.ReadInt32(), reader.ReadInt32());
                        Reply(call, !hidden && node.SetValue(text.Value.Remove(range.Start, range.End - range.Start)));
                        return true;
                    }
                case "PasteText":
                    {
                        var position = text.ToUtf16(reader.ReadInt32());
                        if ((hidden && text.Value.Length > 0) || Bridge._app.Clipboard is not { } clipboard)
                        {
                            Reply(call, false);
                            return true;
                        }
                        _ = Bridge._dispatcher.Observe(PasteAsync(call, obj, clipboard, position));
                        return true;
                    }
                default:
                    return false;
            }
        }

        /// <summary>Reads the clipboard, then inserts what it holds where it was asked, if the node is still there.</summary>
        private async Task PasteAsync(DBusMethodCall call, AtspiNodeObject obj, IClipboard clipboard, int position)
        {
            try
            {
                var pasted = await clipboard.GetTextAsync().ConfigureAwait(true);
                if (pasted is null || Bridge.Resolve(obj.Path) != obj)
                {
                    Reply(call, false);
                    return;
                }
                var text = obj.Text!;
                text.EnsureCurrent();
                Reply(call, obj.Node.SetValue(text.Value.Insert(Math.Min(position, text.Value.Length), pasted)));
            }
            finally
            {
                // A failure (a bug, which goes on to the application) is answered as one, its message kept from the caller.
                if (!call.Replied) call.ReplyError(DBusErrors.Failed, "The method failed.");
            }
        }

        /// <summary>The UTF-16 length of the first <paramref name="characters"/> characters of <paramref name="text"/>.</summary>
        private static int CharactersLength(string text, int characters)
        {
            var at = 0;
            for (var i = 0; i < characters && at < text.Length; i++) at += char.IsSurrogatePair(text, at) ? 2 : 1;
            return at;
        }
    }

    // ---- Hypertext and Hyperlink ------------------------------------------------------------------------------

    /// <summary>A text's links: its children that are links, each placed in its text (<see cref="AtspiText.FindLink"/>).</summary>
    private sealed class HypertextInterface(AtspiBridge bridge) : AtspiInterface(bridge, s_info)
    {
        private static readonly DBusInterfaceInfo s_info = new(Atspi.HypertextInterface,
            [
                new("GetNLinks", outArgs: [Arg("count", "i")]),
                new("GetLink", [Arg("index", "i")], [Arg("link", "(so)")]),
                new("GetLinkIndex", [Arg("offset", "i")], [Arg("index", "i")]),
            ]);

        public override bool HandleCall(DBusMethodCall call)
        {
            var obj = NodeAt(call.Path);
            var links = LinksOf(obj);
            switch (call.Member)
            {
                case "GetNLinks":
                    Reply(call, links.Count);
                    return true;
                case "GetLink":
                    {
                        var index = call.GetReader().ReadInt32();
                        ReplyRef(call, index >= 0 && index < links.Count ? Bridge.Meet(obj.Window, links[index]) : null);
                        return true;
                    }
                case "GetLinkIndex":
                    {
                        var text = obj.Text!;
                        text.EnsureCurrent();
                        var offset = call.GetReader().ReadInt32();
                        var at = text.ToUtf16(offset);
                        var found = -1;
                        for (var i = 0; i < links.Count && found < 0 && offset >= 0; i++)
                        {
                            if (text.FindLink(links[i]) is { } range && at >= range.Start && at < range.End) found = i;
                        }
                        Reply(call, found);
                        return true;
                    }
                default:
                    return false;
            }
        }

        private static List<IAccessibilityNode> LinksOf(AtspiNodeObject obj)
        {
            var children = new List<IAccessibilityNode>();
            obj.Node.GetChildren(children);
            children.RemoveAll(static child => child.Role != AccessibilityRole.Link);
            return children;
        }
    }

    private sealed class HyperlinkInterface(AtspiBridge bridge) : AtspiInterface(bridge, s_info)
    {
        private static readonly DBusInterfaceInfo s_info = new(Atspi.HyperlinkInterface,
            [
                new("GetObject", [Arg("index", "i")], [Arg("object", "(so)")]),
                new("GetURI", [Arg("index", "i")], [Arg("uri", "s")]),
                new("IsValid", outArgs: [Arg("valid", "b")]),
            ],
            properties: [new("NAnchors", "n"), new("StartIndex", "i"), new("EndIndex", "i")]);

        public override bool HandleCall(DBusMethodCall call)
        {
            var obj = NodeAt(call.Path);
            switch (call.Member)
            {
                case "GetObject":
                    ReplyRef(call, call.GetReader().ReadInt32() == 0 ? obj : null);
                    return true;
                case "GetURI":
                    // The node says what the link reads as and does, not where it goes.
                    Reply(call, "");
                    return true;
                case "IsValid":
                    Reply(call, true);
                    return true;
                default:
                    return false;
            }
        }

        public override void GetProperty(string path, DBusPropertyInfo property, DBusMessageWriter writer)
        {
            var obj = NodeAt(path);
            switch (property.Name)
            {
                case "NAnchors":
                    writer.WriteInt16(1);
                    break;
                case "StartIndex":
                case "EndIndex":
                    {
                        var range = Bridge.LinkRange(obj);
                        writer.WriteInt32(range is { } found ? property.Name == "StartIndex" ? found.Start : found.End : -1);
                        break;
                    }
                default:
                    base.GetProperty(path, property, writer);
                    break;
            }
        }
    }

    /// <summary>Where the link <paramref name="obj"/> is in its parent's text, in characters; null when its words aren't there.</summary>
    private TextRange? LinkRange(AtspiNodeObject obj)
    {
        if (obj.Node.Parent is not { } parent || Meet(obj.Window, parent).Text is not { } text) return null;
        text.EnsureCurrent();
        return text.FindLink(obj.Node) is { } range ? new TextRange(text.ToChars(range.Start), text.ToChars(range.End)) : null;
    }
}

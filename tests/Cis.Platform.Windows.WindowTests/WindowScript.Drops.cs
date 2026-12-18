using Cis.Graphics;
using Cis.Interop.Windows;
using static Cis.Interop.Windows.Ole32;
using static Cis.Interop.Windows.User32;
using static Cis.Platform.Windows.WindowTests.DropTargetCalls;

namespace Cis.Platform.Windows.WindowTests;

/// <summary>
/// Drags onto the window, as OLE delivers them: the window's drop target is called as <c>DoDragDrop</c> calls it, with
/// a data object of the shell's carrying text, files, HTML, an image and the app's own kinds (registered and not). The
/// handler hears where the drag is and what it carries (the app's own kinds only where registered), what the source
/// allows narrowed by the keys held, and, dropped, the content; its answer is the effect OLE gets, one of those allowed.
/// A drag of nothing the app takes doesn't come to it, and one dropped with nothing readable is a leave. A real drag
/// (the mouse held over another app's window) isn't made: the system's modal drag loop would take the test's mouse.
/// </summary>
internal sealed partial class WindowScript
{
    private const string CardType = "com.example.cis-tests.card";
    private const string OddType = "com.example.cis-tests.odd";
    private const string UnregisteredType = "com.example.cis-tests.unregistered";

    private readonly List<DragEvent> _drags = [];
    // What the handler answers a drag.
    private DropEffects _dragAnswer;

    public DropEffects OnDrag(in DragEvent e)
    {
        _drags.Add(e);
        return _dragAnswer;
    }

    private unsafe void Drops(WinView view)
    {
        Step("drops");
        var target = view.DropTargetInterface;
        Check(target != null, "the window is a drop target (RegisterDragDrop took it)");
        if (target == null) return;
        _platform!.RegisterDataTypes([CardType, OddType]);

        var folder = Directory.CreateTempSubdirectory("cis-drops-");
        try
        {
            var first = System.IO.Path.Combine(folder.FullName, "first.txt");
            var second = System.IO.Path.Combine(folder.FullName, "second with spaces é.txt");
            File.WriteAllText(first, "1");
            File.WriteAllText(second, "2");
            var image = Bitmap.FromStraightRgba(2, 1, [255, 0, 0, 255, 0, 0, 255, 128]);
            var content = new ClipboardContent
            {
                Text = "dragged: é 中文",
                Files = [first, second],
                Html = "<p>dragged <b>HTML</b> 中文</p>",
                Image = image,
                Data = new Dictionary<string, byte[]> { [CardType] = [1, 2, 3], [OddType] = [.. Enumerable.Range(0, 4099).Select(i => (byte)i)], [UnregisteredType] = [9] },
            };
            var data = DataObjectWriter.Create(DataFormats.Offer(content, DROPEFFECT_COPY));
            try
            {
                DragAndDrop(target, data, content);
            }
            finally
            {
                Com.Release(ref data);
            }

            // Only a kind the app didn't register: nothing for it.
            var unregistered = DataObjectWriter.Create([(DataFormats.Register(UnregisteredType), [7])]);
            try
            {
                _drags.Clear();
                _dragAnswer = DropEffects.Copy;
                var effect = DROPEFFECT_COPY;
                var hr = DragEnter(target, unregistered, 0, Center(), &effect);
                Check(hr == NOERROR && effect == DROPEFFECT_NONE && _drags.Count == 0,
                    $"a drag of only a kind the app didn't register doesn't come to it: 0x{hr:X8}, effect {effect}, {Describe(_drags)}");
                effect = DROPEFFECT_COPY;
                hr = Drop(target, unregistered, 0, Center(), &effect);
                Check(hr == NOERROR && effect == DROPEFFECT_NONE && _drags.Count == 0, $"nor does its drop: effect {effect}, {Describe(_drags)}");
            }
            finally
            {
                Com.Release(ref unregistered);
            }

            // A URL that is a file's path reads as no URL: the drag carried a URL and nothing else readable.
            var onlyFileUrl = DataObjectWriter.Create([(DataFormats.UrlW, WideBytes("file:///C:/Windows/"))]);
            try
            {
                _drags.Clear();
                _dragAnswer = DropEffects.Copy;
                var effect = DROPEFFECT_COPY;
                _ = DragEnter(target, onlyFileUrl, 0, Center(), &effect);
                Check(_drags is [{ Kind: DragEventKind.Over, Formats: ClipboardFormats.Url }] && effect == DROPEFFECT_COPY,
                    $"a drag of a URL comes as one: effect {effect}, {Describe(_drags)}");
                effect = DROPEFFECT_COPY;
                _ = Drop(target, onlyFileUrl, 0, Center(), &effect);
                Check(_drags is [_, { Kind: DragEventKind.Leave }] && effect == DROPEFFECT_NONE,
                    $"dropped, the URL a file's path, it carried nothing: a leave, no effect: effect {effect}, {Describe(_drags)}");
            }
            finally
            {
                Com.Release(ref onlyFileUrl);
            }
        }
        finally
        {
            _dragAnswer = DropEffects.None;
            folder.Delete(recursive: true);
        }
    }

    private unsafe void DragAndDrop(void* target, IDataObject* data, ClipboardContent content)
    {
        var center = Center();
        var size = _view!.Metrics.Size;
        bool AtCenter(DragEvent e) => MathF.Abs(e.Position.X - (size.Width / 2)) <= 1 && MathF.Abs(e.Position.Y - (size.Height / 2)) <= 1;
        const ClipboardFormats Carried = ClipboardFormats.Text | ClipboardFormats.Files | ClipboardFormats.Html | ClipboardFormats.Image;

        _drags.Clear();
        _dragAnswer = DropEffects.Move;
        var effect = DROPEFFECT_COPY | DROPEFFECT_MOVE;
        var hr = DragEnter(target, data, 0, center, &effect);
        Check(hr == NOERROR && effect == DROPEFFECT_MOVE, $"coming over the window, the handler's move is OLE's effect: 0x{hr:X8}, effect {effect}");
        Check(_drags is [{ Kind: DragEventKind.Over, Content: null, Allowed: DropEffects.Copy | DropEffects.Move, Formats: Carried } over]
                && over.DataTypes.SequenceEqual([CardType, OddType]) && AtCenter(over),
            $"the handler hears where it is (the middle), what it carries (the app's own kinds only where registered) and what the source allows: {Describe(_drags)}");

        // The keys held narrow what is allowed: Control a copy, Shift a move, Control and Shift a link.
        _drags.Clear();
        effect = DROPEFFECT_COPY | DROPEFFECT_MOVE;
        _ = DragOver(target, MK_CONTROL, center, &effect);
        Check(effect == DROPEFFECT_NONE && _drags is [{ Allowed: DropEffects.Copy } control] && control.Modifiers.HasFlag(KeyModifiers.Control),
            $"Control held allows a copy alone, so the handler's move does nothing: effect {effect}, {Describe(_drags)}");
        _drags.Clear();
        _dragAnswer = DropEffects.Copy | DropEffects.Move | DropEffects.Link;
        effect = DROPEFFECT_COPY | DROPEFFECT_MOVE;
        _ = DragOver(target, MK_SHIFT, center, &effect);
        Check(effect == DROPEFFECT_MOVE && _drags is [{ Allowed: DropEffects.Move } shift] && shift.Modifiers.HasFlag(KeyModifiers.Shift),
            $"Shift a move, which is the one of the handler's answers OLE gets: effect {effect}, {Describe(_drags)}");
        _drags.Clear();
        effect = DROPEFFECT_COPY | DROPEFFECT_MOVE;
        _ = DragOver(target, MK_CONTROL | MK_SHIFT, center, &effect);
        Check(effect == DROPEFFECT_NONE && _drags is [{ Allowed: DropEffects.None }], $"Control and Shift a link, which this source doesn't allow: effect {effect}, {Describe(_drags)}");
        _drags.Clear();
        effect = DROPEFFECT_COPY | DROPEFFECT_MOVE;
        _ = DragOver(target, 0, center, &effect);
        Check(effect == DROPEFFECT_COPY, $"with no keys, of a copy and a move answered, a copy: effect {effect}");

        _drags.Clear();
        hr = DragLeave(target);
        Check(hr == NOERROR && _drags is [{ Kind: DragEventKind.Leave } leave] && AtCenter(leave), $"leaving, it says so, where it was last: {Describe(_drags)}");
        _drags.Clear();
        effect = DROPEFFECT_COPY;
        _ = DragOver(target, 0, center, &effect);
        Check(effect == DROPEFFECT_NONE && _drags.Count == 0, $"gone, it hears no more of it: effect {effect}, {Describe(_drags)}");

        // Again, and dropped.
        _drags.Clear();
        _dragAnswer = DropEffects.Copy;
        effect = DROPEFFECT_COPY | DROPEFFECT_MOVE;
        _ = DragEnter(target, data, 0, center, &effect);
        effect = DROPEFFECT_COPY | DROPEFFECT_MOVE;
        hr = Drop(target, data, 0, center, &effect);
        Check(hr == NOERROR && effect == DROPEFFECT_COPY, $"dropped, the handler's copy is OLE's effect: 0x{hr:X8}, effect {effect}");
        if (_drags is not [{ Kind: DragEventKind.Over }, { Kind: DragEventKind.Drop, Content: { } dropped } drop])
        {
            Fail($"a drop comes as one, with its content: {Describe(_drags)}");
            return;
        }
        Check(dropped.Text == content.Text && dropped.Files.SequenceEqual(content.Files) && dropped.Html == content.Html && AtCenter(drop),
            $"its text, files and HTML are what was dragged: {dropped.Text}, {string.Join(" | ", dropped.Files)}, {dropped.Html}");
        Check(dropped.Image is { Width: 2, Height: 1 } image && image.GetPixel(0, 0) == content.Image!.GetPixel(0, 0) && image.GetPixel(1, 0) == content.Image.GetPixel(1, 0),
            $"its image too, alpha and all (the PNG): {dropped.Image?.GetPixel(0, 0)}, {dropped.Image?.GetPixel(1, 0)}");
        Check(dropped.Data.Count == 2 && dropped.Data.TryGetValue(CardType, out var card) && card.SequenceEqual(content.Data[CardType])
                && dropped.Data.TryGetValue(OddType, out var odd) && odd.SequenceEqual(content.Data[OddType]),
            $"and of the app's own kinds those registered, as they were (one of an odd size to its last byte): {string.Join(", ", dropped.Data.Select(d => $"{d.Key} ({d.Value.Length} bytes)"))}");
    }

    /// <summary>The middle of the window's client area, in screen pixels, where OLE says a drag is.</summary>
    private unsafe POINTL Center()
    {
        var client = ClientRect();
        var point = new POINT { X = client.Width / 2, Y = client.Height / 2 };
        _ = ClientToScreen(Hwnd, &point);
        return new POINTL { x = point.X, y = point.Y };
    }

    private static byte[] WideBytes(string text) => [.. System.Text.Encoding.Unicode.GetBytes(text), 0, 0];

    private static string Describe(List<DragEvent> drags) =>
        drags.Count == 0 ? "(none)" : string.Join("; ", drags.Select(d => $"{d.Kind} at {d.Position}, allowed {d.Allowed}, {d.Modifiers}, {d.Formats} [{string.Join(", ", d.DataTypes)}]"));
}

/// <summary>A window's drop target (an <c>IDropTarget</c>) called as OLE's <c>DoDragDrop</c> calls it.</summary>
internal static class DropTargetCalls
{
    public static unsafe int DragEnter(void* target, IDataObject* data, uint keys, POINTL point, uint* effect) =>
        ((delegate* unmanaged[Stdcall]<void*, IDataObject*, uint, POINTL, uint*, int>)(*(void***)target)[3])(target, data, keys, point, effect);

    public static unsafe int DragOver(void* target, uint keys, POINTL point, uint* effect) =>
        ((delegate* unmanaged[Stdcall]<void*, uint, POINTL, uint*, int>)(*(void***)target)[4])(target, keys, point, effect);

    public static unsafe int DragLeave(void* target) =>
        ((delegate* unmanaged[Stdcall]<void*, int>)(*(void***)target)[5])(target);

    public static unsafe int Drop(void* target, IDataObject* data, uint keys, POINTL point, uint* effect) =>
        ((delegate* unmanaged[Stdcall]<void*, IDataObject*, uint, POINTL, uint*, int>)(*(void***)target)[6])(target, data, keys, point, effect);
}

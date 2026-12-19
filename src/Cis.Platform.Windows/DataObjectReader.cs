using Cis.Interop.Windows;

namespace Cis.Platform.Windows;

/// <summary>
/// What a data object another app (or the clipboard) offers carries, read as clipboard content: the kinds, known
/// without reading any of it, and then the content itself (see <see cref="DataFormats"/>).
/// </summary>
internal static unsafe class DataObjectReader
{
    /// <summary>
    /// The kinds <paramref name="data"/> offers: the standard ones, and the app's own (formats registered under a type
    /// identifier) that <paramref name="seen"/> accepts, in the order offered.
    /// </summary>
    public static DataKinds Kinds(IDataObject* data, Func<string, bool> seen)
    {
        var formats = ClipboardFormats.None;
        var types = new List<string>();
        IEnumFORMATETC* list = null;
        if (data->EnumFormatEtc(IDataObject.DATADIR_GET, &list) >= 0 && list is not null)
        {
            try
            {
                FORMATETC format;
                uint fetched;
                // A source offering formats without end is cut off: no drag carries thousands.
                for (var i = 0; i < 1024 && list->Next(1, &format, &fetched) == Ole32.NOERROR && fetched == 1; i++)
                {
                    if (format.ptd is not null) Ole32.CoTaskMemFree(format.ptd);
                    if ((format.tymed & (Ole32.TYMED_HGLOBAL | Ole32.TYMED_ISTREAM)) == 0) continue;
                    var kind = KindOf(format.cfFormat);
                    if (kind != ClipboardFormats.None)
                    {
                        formats |= kind;
                        continue;
                    }
                    if (DataFormats.NameOf(format.cfFormat) is { } name && ClipboardContent.IsDataType(name) && seen(name) && !types.Contains(name)) types.Add(name);
                }
            }
            finally
            {
                Com.Release(ref list);
            }
        }
        else
        {
            // A data object that lists nothing may still give what is asked for.
            foreach (var format in (ReadOnlySpan<ushort>)[DataFormats.CF_UNICODETEXT, DataFormats.CF_TEXT, DataFormats.CF_HDROP, DataFormats.Png,
                         DataFormats.CF_DIBV5, DataFormats.CF_DIB, DataFormats.Html, DataFormats.Rtf, DataFormats.UrlW, DataFormats.Url])
            {
                if (Has(data, format)) formats |= KindOf(format);
            }
        }
        // A file's path is a URL too, which some sources offer alongside: a link is one only where no file is (as on a Mac).
        if (formats.HasFlag(ClipboardFormats.Files)) formats &= ~ClipboardFormats.Url;
        return new DataKinds(formats, [.. types]);
    }

    /// <summary>The standard kind a clipboard format holds, or none.</summary>
    internal static ClipboardFormats KindOf(ushort format)
    {
        if (format is DataFormats.CF_UNICODETEXT or DataFormats.CF_TEXT) return ClipboardFormats.Text;
        if (format == DataFormats.CF_HDROP) return ClipboardFormats.Files;
        if (format is DataFormats.CF_DIB or DataFormats.CF_DIBV5 || format == DataFormats.Png) return ClipboardFormats.Image;
        if (format == DataFormats.Html) return ClipboardFormats.Html;
        if (format == DataFormats.Rtf) return ClipboardFormats.Rtf;
        if (format == DataFormats.UrlW || format == DataFormats.Url) return ClipboardFormats.Url;
        return ClipboardFormats.None;
    }

    /// <summary>Whether <paramref name="data"/> gives <paramref name="format"/> in global memory or a stream.</summary>
    public static bool Has(IDataObject* data, ushort format)
    {
        var wanted = Wanted(format);
        return data->QueryGetData(&wanted) == Ole32.NOERROR;
    }

    private static FORMATETC Wanted(ushort format) => FORMATETC.InGlobalMemory(format) with { tymed = Ole32.TYMED_HGLOBAL | Ole32.TYMED_ISTREAM };

    /// <summary>
    /// What <paramref name="data"/> carries of the kinds in <paramref name="kinds"/>: each read in the format it is best
    /// in; a kind that can't be read (too large, not well formed) is left out.
    /// </summary>
    public static ClipboardContent Read(IDataObject* data, in DataKinds kinds)
    {
        var formats = kinds.Formats;
        var content = new ClipboardContent
        {
            Text = formats.HasFlag(ClipboardFormats.Text) ? Text(data) : null,
            Files = formats.HasFlag(ClipboardFormats.Files) && Bytes(data, DataFormats.CF_HDROP) is { } drop ? DataFormats.ReadFileDrop(drop) : [],
            Image = formats.HasFlag(ClipboardFormats.Image) ? Image(data) : null,
            Html = formats.HasFlag(ClipboardFormats.Html) && Bytes(data, DataFormats.Html) is { } html ? HtmlClipboard.Decode(html) : null,
            Rtf = formats.HasFlag(ClipboardFormats.Rtf) && Bytes(data, DataFormats.Rtf) is { } rtf ? DataFormats.RtfText(rtf) : null,
            Url = formats.HasFlag(ClipboardFormats.Url) ? Url(data) : null,
        };
        if (kinds.DataTypes.Length == 0) return content;
        var own = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var type in kinds.DataTypes)
        {
            if (Bytes(data, DataFormats.Register(type)) is { } bytes) own[type] = bytes;
        }
        return content with { Data = own };
    }

    public static string? Text(IDataObject* data) =>
        Bytes(data, DataFormats.CF_UNICODETEXT) is { } wide ? DataFormats.WideText(wide)
        : Bytes(data, DataFormats.CF_TEXT) is { } ansi ? DataFormats.AnsiText(ansi)
        : null;

    public static Cis.Graphics.Bitmap? Image(IDataObject* data)
    {
        foreach (var format in (ReadOnlySpan<ushort>)[DataFormats.Png, DataFormats.CF_DIBV5, DataFormats.CF_DIB])
        {
            if (Bytes(data, format) is { } bytes && DataFormats.Image(format, bytes) is { } image) return image;
        }
        return null;
    }

    public static Uri? Url(IDataObject* data) =>
        (Bytes(data, DataFormats.UrlW) is { } wide ? DataFormats.WideText(wide) : Bytes(data, DataFormats.Url) is { } ansi ? DataFormats.AnsiText(ansi) : null) is { } text
            ? DataFormats.WebUrl(text)
            : null;

    /// <summary>
    /// The bytes <paramref name="data"/> gives for <paramref name="format"/>, from global memory or a stream; null when
    /// it gives none, or more than <see cref="ClipboardContent.MaxReadBytes"/>.
    /// </summary>
    public static byte[]? Bytes(IDataObject* data, ushort format)
    {
        var wanted = Wanted(format);
        STGMEDIUM medium;
        if (GetData(data, &wanted, &medium) < 0) return null;
        try
        {
            return medium.tymed switch
            {
                Ole32.TYMED_HGLOBAL => FromGlobal((nint)medium.handle),
                Ole32.TYMED_ISTREAM => FromStream((IStream*)medium.handle),
                _ => null,
            };
        }
        finally
        {
            Ole32.ReleaseStgMedium(&medium);
        }
    }

    // The clipboard's data object opens the clipboard for each read: while another app holds it (a clipboard manager
    // reading what was just copied) the read fails with CLIPBRD_E_CANT_OPEN, and is tried again for a moment. A drop's
    // data object never answers it.
    private static int GetData(IDataObject* data, FORMATETC* wanted, STGMEDIUM* medium)
    {
        var waited = System.Diagnostics.Stopwatch.StartNew();
        while (true)
        {
            var hr = data->GetData(wanted, medium);
            if (hr != Ole32.CLIPBRD_E_CANT_OPEN || waited.Elapsed >= WinClipboard.HeldWait) return hr;
            Thread.Sleep(1);
        }
    }

    private static byte[]? FromGlobal(nint memory)
    {
        if (memory == 0) return null;
        var size = Kernel32.GlobalSize(memory);
        if (size > ClipboardContent.MaxReadBytes) return null;
        // An empty block is a discarded one, which holds nothing and can't be locked.
        if (size == 0) return null;
        var bytes = (byte*)Kernel32.GlobalLock(memory);
        if (bytes is null) return null;
        try
        {
            return new ReadOnlySpan<byte>(bytes, (int)size).ToArray();
        }
        finally
        {
            _ = Kernel32.GlobalUnlock(memory);
        }
    }

    private static byte[]? FromStream(IStream* stream)
    {
        if (stream is null) return null;
        using var output = new MemoryStream();
        var buffer = new byte[64 * 1024];
        fixed (byte* chunk = buffer)
        {
            while (true)
            {
                uint read;
                var hr = stream->Read(chunk, (uint)buffer.Length, &read);
                if (hr < 0) return null;
                if (read > 0) output.Write(buffer, 0, (int)read);
                if (output.Length > ClipboardContent.MaxReadBytes) return null;
                if (hr == Ole32.FALSE_RESULT || read == 0) break;
            }
        }
        return output.ToArray();
    }
}

/// <summary>What a data object carries, worked out without reading it: its standard kinds, and the app's own it may see.</summary>
internal readonly record struct DataKinds(ClipboardFormats Formats, string[] DataTypes);

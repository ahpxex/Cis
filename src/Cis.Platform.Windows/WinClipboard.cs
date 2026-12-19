using Cis.Graphics;
using Cis.Interop.Windows;
using static Cis.Interop.Windows.User32;

namespace Cis.Platform.Windows;

/// <summary>The Windows clipboard, in the formats <see cref="DataFormats"/> describes, which drag and drop shares.</summary>
/// <remarks>
/// <para>
/// What is there is told from the formats offered alone (<c>IsClipboardFormatAvailable</c>), never by reading data, so
/// <see cref="Formats"/> can be asked whenever a Paste command's state is worked out. Content is read through the
/// clipboard's data object (<c>OleGetClipboard</c>), as a drop's is, so an app that renders a format only when asked
/// (delayed rendering) is asked, and the system's conversions (ANSI text to wide) are made.
/// </para>
/// <para>
/// Writing opens the clipboard, empties it, and puts every format at once: nothing is rendered later, so the content
/// stays after the app exits. Everything is rendered before the clipboard is emptied, so a failure leaves what was
/// there. The clipboard is held by one app at a time: opening it, and reading each format (the clipboard's data object opens it
/// for each), is tried again for a moment (<see cref="HeldWait"/>) while another app holds it, and writing needs an
/// owner window, the platform's message window.
/// </para>
/// <para>
/// An image is decoded off the UI thread, as a large screenshot can take a while; its bytes are read on it.
/// </para>
/// </remarks>
internal sealed unsafe class WinClipboard(nint owner) : IClipboard
{
    public ClipboardFormats Formats
    {
        get
        {
            var formats = ClipboardFormats.None;
            foreach (var format in (ReadOnlySpan<ushort>)[DataFormats.CF_UNICODETEXT, DataFormats.CF_TEXT, DataFormats.CF_HDROP, DataFormats.Png,
                         DataFormats.CF_DIBV5, DataFormats.CF_DIB, DataFormats.Html, DataFormats.Rtf, DataFormats.UrlW, DataFormats.Url])
            {
                if (IsClipboardFormatAvailable(format) != 0) formats |= DataObjectReader.KindOf(format);
            }
            // A file is a URL too: a link is one only where no file is, as the readers have it.
            return formats.HasFlag(ClipboardFormats.Files) ? formats & ~ClipboardFormats.Url : formats;
        }
    }

    public Task<string?> GetTextAsync() => Task.FromResult(Read(DataObjectReader.Text));

    public Task<Bitmap?> GetImageAsync()
    {
        if (Read(EncodedImage) is not var (format, bytes)) return Task.FromResult<Bitmap?>(null);
        return Task.Run(() => DataFormats.Image(format, bytes));
    }

    /// <summary>The bytes of the image <paramref name="data"/> holds, in the first format of those preferred that it has.</summary>
    private static (ushort Format, byte[] Bytes)? EncodedImage(IDataObject* data)
    {
        foreach (var format in (ReadOnlySpan<ushort>)[DataFormats.Png, DataFormats.CF_DIBV5, DataFormats.CF_DIB])
        {
            if (DataObjectReader.Bytes(data, format) is { } bytes) return (format, bytes);
        }
        return null;
    }

    public Task<IReadOnlyList<PickedFile>> GetFilesAsync()
    {
        var paths = Read(data => DataObjectReader.Bytes(data, DataFormats.CF_HDROP) is { } drop ? DataFormats.ReadFileDrop(drop) : null);
        return Task.FromResult<IReadOnlyList<PickedFile>>(paths is null ? [] : [.. paths.Select(path => new PickedFile(path))]);
    }

    public Task<string?> GetHtmlAsync() =>
        Task.FromResult(Read(data => DataObjectReader.Bytes(data, DataFormats.Html) is { } html ? HtmlClipboard.Decode(html) : null));

    public Task<string?> GetRtfAsync() =>
        Task.FromResult(Read(data => DataObjectReader.Bytes(data, DataFormats.Rtf) is { } rtf ? DataFormats.RtfText(rtf) : null));

    public Task<Uri?> GetUrlAsync() =>
        Task.FromResult(Formats.HasFlag(ClipboardFormats.Url) ? Read(DataObjectReader.Url) : null);

    public bool HasData(string type)
    {
        CheckType(type);
        return IsClipboardFormatAvailable(DataFormats.Register(type)) != 0;
    }

    public Task<byte[]?> GetDataAsync(string type)
    {
        CheckType(type);
        var format = DataFormats.Register(type);
        return Task.FromResult(Read(data => DataObjectReader.Bytes(data, format)));
    }

    private static void CheckType(string type)
    {
        ArgumentNullException.ThrowIfNull(type);
        if (!ClipboardContent.IsDataType(type)) throw new ArgumentException($"'{type}' isn't an app's own type of data (reverse-DNS, as com.example.app.kind).", nameof(type));
    }

    public void SetText(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        Set(new ClipboardContent { Text = text });
    }

    public void Set(ClipboardContent content)
    {
        ArgumentNullException.ThrowIfNull(content);
        content.Validate();
        var formats = DataFormats.Offer(content, Ole32.DROPEFFECT_COPY);
        var blocks = new List<(ushort Format, nint Memory)>(formats.Count);
        try
        {
            foreach (var (format, bytes) in formats) blocks.Add((format, DataObjectWriter.Global(bytes)));
            if (!Open()) throw new IOException("The clipboard is held by another app.");
            try
            {
                if (EmptyClipboard() == 0) throw new IOException("Windows didn't let the clipboard be emptied.");
                for (var i = 0; i < blocks.Count; i++)
                {
                    var (format, memory) = blocks[i];
                    if (SetClipboardData(format, memory) == 0) throw new IOException($"Windows didn't take the clipboard's {DataFormats.Describe(format)}.");
                    // The system owns the block once it took it.
                    blocks[i] = (format, 0);
                }
            }
            finally
            {
                _ = CloseClipboard();
            }
        }
        finally
        {
            foreach (var (_, memory) in blocks)
            {
                if (memory != 0) _ = Kernel32.GlobalFree(memory);
            }
        }
    }

    /// <summary>What <paramref name="read"/> reads from the clipboard's data object; default when the clipboard can't be opened.</summary>
    private static T? Read<T>(DataReader<T> read)
    {
        var data = DataObject();
        if (data is null) return default;
        try
        {
            return read(data);
        }
        finally
        {
            Com.Release(ref data);
        }
    }

    private delegate T? DataReader<T>(IDataObject* data);

    /// <summary>
    /// How long a read or write tries again while another app holds the clipboard: clipboard managers (the system's
    /// clipboard history, a remote desktop's sync) open it to read what was just copied, for a few milliseconds.
    /// </summary>
    internal static readonly TimeSpan HeldWait = TimeSpan.FromMilliseconds(250);

    /// <summary>The clipboard's data object, trying again for a moment while another app holds the clipboard; null when it can't be had.</summary>
    private static IDataObject* DataObject()
    {
        var waited = System.Diagnostics.Stopwatch.StartNew();
        while (true)
        {
            IDataObject* data;
            var hr = Ole32.OleGetClipboard(&data);
            if (hr >= 0) return data;
            if (hr != Ole32.CLIPBRD_E_CANT_OPEN || waited.Elapsed >= HeldWait) return null;
            Thread.Sleep(1);
        }
    }

    /// <summary>Opens the clipboard, trying again for a moment while another app holds it.</summary>
    private bool Open()
    {
        var waited = System.Diagnostics.Stopwatch.StartNew();
        while (OpenClipboard(owner) == 0)
        {
            if (waited.Elapsed >= HeldWait) return false;
            Thread.Sleep(1);
        }
        return true;
    }
}

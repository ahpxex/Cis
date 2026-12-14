using System.Globalization;
using Cis.Graphics;

namespace Cis.Pdf;

/// <summary>
/// Writes scenes as the pages of a PDF 1.7 document: shapes as vectors, gradients as smooth shadings, images as their
/// original pixels, text as text in embedded subsets of its fonts (so it can be selected, copied and searched), and
/// opacity groups as transparency groups.
/// </summary>
/// <remarks>
/// <para>
/// A page is the scene in logical units: one unit is one PDF point (1/72 inch), y pointing down from the page's
/// top-left corner as in the scene. Colors are sRGB, written as DeviceRGB; each page is a transparency group in that
/// space, so translucent colors blend in sRGB as the renderers blend them.
/// </para>
/// <para>
/// Pages are written to the stream as they are added, and the fonts, the shared resources and the cross-reference
/// table when the document is finished, so a writer holds the fonts' glyphs, not the pages. The stream need not be
/// seekable. The same pages and information make the same bytes: nothing depends on the time, the machine or a
/// random number (the file's ID is a hash of its content).
/// </para>
/// <para>
/// What PDF can't say is drawn the way that looks the same: a blurred box shadow is an image (300 pixels an inch, or
/// finer for a small blur), and a color glyph (emoji) is an image of the glyph over invisible text, so it is still
/// found and copied as its characters.
/// </para>
/// </remarks>
public sealed class PdfWriter
{
    private readonly PdfFile _file;
    private readonly PdfResources _resources;
    private readonly SceneWriter _writer;
    private readonly PdfDocumentInfo _info;
    private readonly int _pages;
    private readonly List<int> _pageObjects = [];
    private bool _finished;

    /// <summary>Starts a document written to <paramref name="stream"/>, which the writer leaves open.</summary>
    public PdfWriter(Stream stream, PdfDocumentInfo? info = null)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (!stream.CanWrite) throw new ArgumentException("The stream can't be written.", nameof(stream));
        _info = info ?? new PdfDocumentInfo();
        _file = new PdfFile(stream);
        _pages = _file.Allocate();
        _resources = new PdfResources(_file);
        _writer = new SceneWriter(_resources);
    }

    /// <summary>How many pages were added.</summary>
    public int PageCount => _pageObjects.Count;

    /// <summary>
    /// Adds a page of <paramref name="size"/> (in points) showing <paramref name="scene"/>, its origin at the page's
    /// top-left corner. The scene is read now and can be reused once this returns.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The size isn't positive and finite.</exception>
    /// <exception cref="InvalidOperationException">The document is finished.</exception>
    public void AddPage(Scene scene, Size size)
    {
        ArgumentNullException.ThrowIfNull(scene);
        if (_finished) throw new InvalidOperationException("The document is finished.");
        if (!(size.Width > 0 && size.Height > 0 && float.IsFinite(size.Width) && float.IsFinite(size.Height)))
        {
            throw new ArgumentOutOfRangeException(nameof(size), size, "A page has a positive, finite size.");
        }

        var content = _writer.WritePage(scene, size);
        var contents = _file.Allocate();
        _file.WriteStream(contents, new PdfBytes(), content.Span);
        var page = _file.Allocate();
        var d = new PdfBytes();
        d.Open().Key("Type").Name("Page").Key("Parent").Ref(_pages)
            .Key("MediaBox").OpenArray().Int(0).Int(0).Real(size.Width).Real(size.Height).CloseArray()
            .Key("Resources").Ref(_resources.ObjectNumber)
            .Key("Contents").Ref(contents)
            .Key("Group").Open().Key("Type").Name("Group").Key("S").Name("Transparency").Key("CS").Name("DeviceRGB").Close()
            .Close();
        _file.WriteObject(page, d);
        _pageObjects.Add(page);
    }

    /// <summary>
    /// Writes what the pages share (fonts, images' resources), the page tree, the catalog and the cross-reference
    /// table, and flushes the stream. No pages can be added after.
    /// </summary>
    /// <exception cref="InvalidOperationException">No page was added (a PDF has at least one), or the document is already finished.</exception>
    public void Finish()
    {
        if (_finished) throw new InvalidOperationException("The document is finished.");
        if (_pageObjects.Count == 0) throw new InvalidOperationException("A PDF has at least one page.");
        _finished = true;
        _resources.Finish();

        var pages = new PdfBytes();
        pages.Open().Key("Type").Name("Pages").Key("Kids").OpenArray();
        foreach (var page in _pageObjects) pages.Ref(page);
        pages.CloseArray().Key("Count").Int(_pageObjects.Count).Close();
        _file.WriteObject(_pages, pages);

        var catalog = _file.Allocate();
        var c = new PdfBytes();
        c.Open().Key("Type").Name("Catalog").Key("Pages").Ref(_pages);
        if (!string.IsNullOrEmpty(_info.Language)) c.Key("Lang").TextString(_info.Language);
        c.Close();
        _file.WriteObject(catalog, c);

        var info = _file.Allocate();
        var i = new PdfBytes();
        i.Open();
        Text(i, "Title", _info.Title);
        Text(i, "Author", _info.Author);
        Text(i, "Subject", _info.Subject);
        Text(i, "Keywords", _info.Keywords);
        Text(i, "Creator", _info.Creator);
        Text(i, "Producer", _info.Producer);
        if (_info.CreationDate is { } date) i.Key("CreationDate").TextString(Date(date));
        i.Close();
        _file.WriteObject(info, i);

        _file.Finish(catalog, info);

        static void Text(PdfBytes d, string key, string? value)
        {
            if (value is not null) d.Key(key).TextString(value);
        }
    }

    /// <summary>A PDF date: <c>D:YYYYMMDDHHmmSS</c> and the offset from UTC as <c>+HH'mm'</c> (or <c>Z</c>).</summary>
    internal static string Date(DateTimeOffset date)
    {
        var text = "D:" + date.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture);
        var offset = date.Offset;
        if (offset == TimeSpan.Zero) return text + "Z";
        var sign = offset < TimeSpan.Zero ? '-' : '+';
        offset = offset.Duration();
        return string.Create(CultureInfo.InvariantCulture, $"{text}{sign}{offset.Hours:D2}'{offset.Minutes:D2}'");
    }
}

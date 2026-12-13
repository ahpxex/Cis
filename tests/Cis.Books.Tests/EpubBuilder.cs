using System.Globalization;
using System.IO.Compression;
using System.Security;
using System.Text;

namespace Cis.Books.Tests;

/// <summary>
/// Makes EPUB files for tests, as a publisher's tools would: an EPUB 3 with a navigation document by default, or an
/// EPUB 2 with an NCX. Chapters are XHTML bodies; the cover, if given, is an image file in the book.
/// </summary>
internal sealed class EpubBuilder
{
    public string Title { get; set; } = "A Test Book";
    public List<string> Authors { get; } = ["Ada Author"];
    public string Language { get; set; } = "en";
    public string Identifier { get; set; } = "urn:uuid:00000000-0000-0000-0000-000000000001";
    public string? Description { get; set; }
    public bool Epub2 { get; set; }

    /// <summary>The folder the package and the content sit in (EPUB doesn't fix it); empty for the archive's root.</summary>
    public string Folder { get; set; } = "OEBPS";

    /// <summary>Chapters: a title (for the table of contents) and the XHTML inside <c>body</c>.</summary>
    public List<(string Title, string Body)> Chapters { get; } = [];

    /// <summary>Markup put in every chapter's <c>head</c>, after its title (stylesheets, for one).</summary>
    public string Head { get; set; } = "";

    /// <summary>A cover image, its bytes and media type.</summary>
    public (byte[] Data, string MediaType)? Cover { get; set; }

    /// <summary>Changes the package document's text before it is written.</summary>
    public Func<string, string>? EditPackage { get; set; }

    /// <summary>Changes the text of every XML file (given its path in the archive) before it is written.</summary>
    public Func<string, string, string>? EditText { get; set; }

    /// <summary>The archive's comment (in its end record, after everything else; readers ignore it).</summary>
    public string? Comment { get; set; }

    /// <summary>More files, by their path in the archive (written as they are).</summary>
    public Dictionary<string, byte[]> Extra { get; } = new(StringComparer.Ordinal);

    public EpubBuilder Chapter(string title, string body)
    {
        Chapters.Add((title, body));
        return this;
    }

    public byte[] Build()
    {
        if (Chapters.Count == 0) Chapter("Chapter 1", "<p>It was a dark and stormy night.</p>");
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            if (Comment is { } comment) zip.Comment = comment;
            // The mimetype comes first, stored, as readers that sniff the file expect.
            Write(zip, "mimetype", "application/epub+zip", CompressionLevel.NoCompression);
            var opf = Path("content.opf");
            Write(zip, "META-INF/container.xml", $"""
                <?xml version="1.0"?>
                <container version="1.0" xmlns="urn:oasis:names:tc:opendocument:xmlns:container">
                  <rootfiles><rootfile full-path="{opf}" media-type="application/oebps-package+xml"/></rootfiles>
                </container>
                """);
            for (var i = 0; i < Chapters.Count; i++)
            {
                Write(zip, Path($"text/chapter{i + 1}.xhtml"), Xhtml(Chapters[i].Title, Chapters[i].Body, Head));
            }
            if (Cover is { } cover) Write(zip, Path($"images/cover{Extension(cover.MediaType)}"), cover.Data);
            if (Epub2) Write(zip, Path("toc.ncx"), Ncx());
            else Write(zip, Path("nav.xhtml"), Nav());
            Write(zip, opf, EditPackage is { } edit ? edit(Package()) : Package());
            foreach (var (path, data) in Extra) Write(zip, path, data);
        }
        return stream.ToArray();
    }

    public string BuildFile(string folder, string name = "book.epub")
    {
        var path = System.IO.Path.Combine(folder, name);
        File.WriteAllBytes(path, Build());
        return path;
    }

    private string Path(string inFolder) => Folder.Length == 0 ? inFolder : $"{Folder}/{inFolder}";

    private static string Extension(string mediaType) => mediaType switch
    {
        "image/png" => ".png",
        "image/gif" => ".gif",
        _ => ".jpg",
    };

    private string Package()
    {
        var authors = new StringBuilder();
        for (var i = 0; i < Authors.Count; i++)
        {
            authors.Append(Epub2
                ? $"""<dc:creator opf:role="aut">{Escape(Authors[i])}</dc:creator>"""
                : $"""<dc:creator id="creator{i}">{Escape(Authors[i])}</dc:creator><meta refines="#creator{i}" property="role" scheme="marc:relators">aut</meta>""");
        }
        var manifest = new StringBuilder();
        var spine = new StringBuilder();
        for (var i = 0; i < Chapters.Count; i++)
        {
            manifest.Append(CultureInfo.InvariantCulture, $"""<item id="ch{i + 1}" href="text/chapter{i + 1}.xhtml" media-type="application/xhtml+xml"/>""");
            spine.Append(CultureInfo.InvariantCulture, $"""<itemref idref="ch{i + 1}"/>""");
        }
        var coverMeta = "";
        if (Cover is { } cover)
        {
            manifest.Append(CultureInfo.InvariantCulture, $"""<item id="cover-img" href="images/cover{Extension(cover.MediaType)}" media-type="{cover.MediaType}"{(Epub2 ? "" : " properties=\"cover-image\"")}/>""");
            if (Epub2) coverMeta = """<meta name="cover" content="cover-img"/>""";
        }
        manifest.Append(Epub2
            ? """<item id="ncx" href="toc.ncx" media-type="application/x-dtbncx+xml"/>"""
            : """<item id="nav" href="nav.xhtml" media-type="application/xhtml+xml" properties="nav"/>""");
        var description = Description is null ? "" : $"<dc:description>{Escape(Description)}</dc:description>";
        return $"""
            <?xml version="1.0" encoding="utf-8"?>
            <package xmlns="http://www.idpf.org/2007/opf" xmlns:opf="http://www.idpf.org/2007/opf" version="{(Epub2 ? "2.0" : "3.0")}" unique-identifier="bookid">
              <metadata xmlns:dc="http://purl.org/dc/elements/1.1/">
                <dc:identifier id="bookid">{Escape(Identifier)}</dc:identifier>
                <dc:identifier>other-id</dc:identifier>
                <dc:title>{Escape(Title)}</dc:title>
                {authors}
                <dc:language>{Language}</dc:language>
                {description}
                {coverMeta}
              </metadata>
              <manifest>{manifest}</manifest>
              <spine{(Epub2 ? " toc=\"ncx\"" : "")}>{spine}</spine>
            </package>
            """;
    }

    private string Nav()
    {
        var items = new StringBuilder();
        for (var i = 0; i < Chapters.Count; i++) items.Append(CultureInfo.InvariantCulture, $"""<li><a href="text/chapter{i + 1}.xhtml">{Escape(Chapters[i].Title)}</a></li>""");
        return $"""
            <?xml version="1.0" encoding="utf-8"?>
            <html xmlns="http://www.w3.org/1999/xhtml" xmlns:epub="http://www.idpf.org/2007/ops">
              <head><title>Contents</title></head>
              <body><nav epub:type="toc"><h1>Contents</h1><ol>{items}</ol></nav></body>
            </html>
            """;
    }

    private string Ncx()
    {
        var points = new StringBuilder();
        for (var i = 0; i < Chapters.Count; i++)
        {
            points.Append(CultureInfo.InvariantCulture, $"""<navPoint id="p{i + 1}" playOrder="{i + 1}"><navLabel><text>{Escape(Chapters[i].Title)}</text></navLabel><content src="text/chapter{i + 1}.xhtml"/></navPoint>""");
        }
        return $"""
            <?xml version="1.0" encoding="utf-8"?>
            <ncx xmlns="http://www.daisy.org/z3986/2005/ncx/" version="2005-1">
              <head/><docTitle><text>{Escape(Title)}</text></docTitle>
              <navMap>{points}</navMap>
            </ncx>
            """;
    }

    public static string Xhtml(string title, string body, string head = "") => $"""
        <?xml version="1.0" encoding="utf-8"?>
        <html xmlns="http://www.w3.org/1999/xhtml"><head><title>{Escape(title)}</title>{head}</head><body>{body}</body></html>
        """;

    private static string Escape(string text) => SecurityElement.Escape(text);

    private void Write(ZipArchive zip, string path, string text, CompressionLevel level = CompressionLevel.Optimal) =>
        Write(zip, path, Encoding.UTF8.GetBytes(path == "mimetype" || EditText is not { } edit ? text : edit(path, text)), level);

    private static void Write(ZipArchive zip, string path, byte[] data, CompressionLevel level = CompressionLevel.Optimal)
    {
        var entry = zip.CreateEntry(path, level);
        using var stream = entry.Open();
        stream.Write(data);
    }
}

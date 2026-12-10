using System.Globalization;
using System.IO.Compression;
using System.Text;
using Cis.Books.Epub;

namespace Cis.Books.Tests;

/// <summary>Reading EPUB files: what they say of themselves, and refusing what isn't one.</summary>
public class EpubBookTests
{
    private static readonly byte[] s_png = [0x89, (byte)'P', (byte)'N', (byte)'G', 13, 10, 26, 10];

    private static EpubBook Open(byte[] data) => EpubBook.Open(new MemoryStream(data));

    [Fact]
    public void An_epub_3_gives_its_metadata_reading_order_contents_and_cover()
    {
        var builder = new EpubBuilder { Title = "  The   Voyage ", Description = "At sea.", Cover = (s_png, "image/png") };
        builder.Authors.Add("Bea Second");
        builder.Chapter("One", "<p>First.</p>").Chapter("Two", "<p>Second.</p>");
        using var book = Open(builder.Build());

        Assert.Equal("The Voyage", book.Metadata.Title);
        Assert.Equal(["Ada Author", "Bea Second"], book.Metadata.Authors);
        Assert.Equal(("en", "At sea."), (book.Metadata.Language, book.Metadata.Description));
        // The package's own identifier, not the first one listed.
        Assert.Equal("urn:uuid:00000000-0000-0000-0000-000000000001", book.Metadata.Identifier);
        Assert.Equal(["OEBPS/text/chapter1.xhtml", "OEBPS/text/chapter2.xhtml"], book.Spine.Select(part => part.Item.Path));
        Assert.All(book.Spine, part => Assert.True(part.Linear));
        Assert.Equal([("One", "OEBPS/text/chapter1.xhtml"), ("Two", "OEBPS/text/chapter2.xhtml")], book.Toc.Select(entry => (entry.Title, entry.Path)));
        Assert.Equal("OEBPS/images/cover.png", book.Cover?.Path);
        Assert.Equal(s_png, book.ReadBytes(book.Cover!.Path));
        Assert.Contains("Second.", Encoding.UTF8.GetString(book.ReadBytes(book.Spine[1].Item.Path)), StringComparison.Ordinal);
    }

    [Fact]
    public void An_epub_2_gives_the_same_from_its_ncx_roles_and_cover_meta()
    {
        var builder = new EpubBuilder { Epub2 = true, Folder = "", Cover = (s_png, "image/jpeg") };
        builder.Chapter("Prologue", "<p>Hi.</p>");
        using var book = Open(builder.Build());
        Assert.Equal(["Ada Author"], book.Metadata.Authors);
        Assert.Equal([("Prologue", "text/chapter1.xhtml")], book.Toc.Select(entry => (entry.Title, entry.Path)));
        Assert.Equal("images/cover.jpg", book.Cover?.Path);
    }

    [Fact]
    public void Creators_who_are_not_authors_are_left_out()
    {
        var builder = new EpubBuilder
        {
            EditPackage = package => package.Replace("</metadata>", """
                <dc:creator id="ill">Ivy Illustrator</dc:creator><meta refines="#ill" property="role">ill</meta>
                <dc:creator opf:role="trl">Tom Translator</dc:creator>
                </metadata>
                """, StringComparison.Ordinal),
        };
        using var book = Open(builder.Build());
        Assert.Equal(["Ada Author"], book.Metadata.Authors);
    }

    [Fact]
    public void Pages_turn_the_way_the_spine_says_or_else_the_way_the_language_is_written()
    {
        using (var told = Open(new EpubBuilder { EditPackage = package => package.Replace("<spine>", "<spine page-progression-direction=\"rtl\">") }.Build()))
        {
            Assert.Equal(PageDirection.RightToLeft, told.PageDirection);
        }
        using (var hebrew = Open(new EpubBuilder { Language = "he" }.Build()))
        {
            Assert.Equal(PageDirection.RightToLeft, hebrew.PageDirection);
        }
        using (var english = Open(new EpubBuilder().Build()))
        {
            Assert.Equal(PageDirection.LeftToRight, english.PageDirection);
        }
        // An EPUB 2 has no such attribute: its language decides.
        using (var arabic = Open(new EpubBuilder { Epub2 = true, Language = "ar-EG" }.Build()))
        {
            Assert.Equal(PageDirection.RightToLeft, arabic.PageDirection);
        }

        Assert.Equal(PageDirection.LeftToRight, EpubBook.PageDirectionOf("ltr", "ar"));
        Assert.Equal(PageDirection.RightToLeft, EpubBook.PageDirectionOf(" rtl ", "en"));
        // "default" leaves it to the reader, as does anything else.
        Assert.Equal(PageDirection.RightToLeft, EpubBook.PageDirectionOf("default", "fa"));
        Assert.Equal(PageDirection.LeftToRight, EpubBook.PageDirectionOf("RTL", "en"));
        Assert.Equal(PageDirection.LeftToRight, EpubBook.PageDirectionOf(null, null));
        Assert.Equal(PageDirection.LeftToRight, EpubBook.PageDirectionOf(null, " "));
        Assert.Equal(PageDirection.LeftToRight, EpubBook.PageDirectionOf(null, "zh-Hans"));
        Assert.Equal(PageDirection.RightToLeft, EpubBook.PageDirectionOf(null, "HE-il"));
        Assert.Equal(PageDirection.RightToLeft, EpubBook.PageDirectionOf(null, "yi_US"));
        // A script subtag says how the language is written here.
        Assert.Equal(PageDirection.LeftToRight, EpubBook.PageDirectionOf(null, "az-Latn"));
        Assert.Equal(PageDirection.RightToLeft, EpubBook.PageDirectionOf(null, "az-Arab-IR"));
        Assert.Equal(PageDirection.LeftToRight, EpubBook.PageDirectionOf(null, "sd-Deva"));
        Assert.Equal(PageDirection.RightToLeft, EpubBook.PageDirectionOf(null, "pa-Arab"));
        Assert.Equal(PageDirection.RightToLeft, EpubBook.PageDirectionOf(null, "zh-yue-Hebr"));
        Assert.Equal(PageDirection.RightToLeft, EpubBook.PageDirectionOf(null, "ar-1996"));
    }

    [Fact]
    public void Links_resolve_against_the_document_they_are_in_and_never_leave_the_archive()
    {
        Assert.Equal("OEBPS/text/a b.xhtml", EpubBook.ResolvePath("OEBPS/content.opf", "text/a%20b.xhtml#frag"));
        Assert.Equal("OEBPS/images/x.png", EpubBook.ResolvePath("OEBPS/text/ch.xhtml", "../images/./x.png"));
        Assert.Equal("top.xhtml", EpubBook.ResolvePath("OEBPS/content.opf", "/top.xhtml"));
        Assert.Equal("frag", EpubBook.FragmentOf("ch.xhtml#frag"));
        Assert.Null(EpubBook.FragmentOf("ch.xhtml"));
        // Out of the archive: names no file can have.
        Assert.StartsWith("\0", EpubBook.ResolvePath("OEBPS/content.opf", "../../etc/passwd"), StringComparison.Ordinal);
        Assert.StartsWith("\0", EpubBook.ResolvePath("OEBPS/content.opf", "https://example.com/x.css"), StringComparison.Ordinal);
        Assert.StartsWith("\0", EpubBook.ResolvePath("OEBPS/content.opf", "file:///etc/passwd"), StringComparison.Ordinal);
    }

    [Fact]
    public void What_is_not_a_book_is_refused_with_one_kind_of_exception()
    {
        Assert.Throws<InvalidBookException>(() => Open(Encoding.UTF8.GetBytes("<html>Not found</html>")));
        var good = new EpubBuilder().Build();
        // Cut short, as a download that stopped is.
        Assert.Throws<InvalidBookException>(() => Open(good[..(good.Length / 2)]));
        Assert.Throws<InvalidBookException>(() => Open(Zip(("mimetype", "application/epub+zip"))));
        Assert.Throws<InvalidBookException>(() => Open(Zip(("META-INF/container.xml", "<container><rootfiles/></container>"))));
        Assert.Throws<InvalidBookException>(() => Open(Zip(("META-INF/container.xml", "<container><rootfiles><rootfile full-path=\"x.opf\"/></rootfiles></container>"))));
        Assert.Throws<InvalidBookException>(() => Open(new EpubBuilder { EditPackage = package => package[..^20] }.Build()));
        Assert.Throws<InvalidBookException>(() => Open(new EpubBuilder { EditPackage = package => package.Replace("<itemref idref=\"ch1\"/>", "", StringComparison.Ordinal) }.Build()));
    }

    [Fact]
    public void Document_types_are_not_read_so_their_entities_are_not_expanded_and_read_as_nothing()
    {
        // "Billion laughs": entities defined in the document type, each ten of the one before.
        var laughs = new StringBuilder("<!DOCTYPE package [<!ENTITY lol \"lol\">");
        for (var i = 1; i < 10; i++) laughs.Append(CultureInfo.InvariantCulture, $"<!ENTITY lol{i} \"{string.Concat(Enumerable.Repeat($"&lol{(i == 1 ? "" : i - 1)};", 10))}\">");
        laughs.Append("]>");
        var builder = new EpubBuilder
        {
            EditPackage = package => package.Replace("<package", laughs + "<package", StringComparison.Ordinal)
                .Replace("A Test Book", "&lol9;", StringComparison.Ordinal),
        };
        using var book = Open(builder.Build());
        Assert.Equal("Untitled", book.Metadata.Title);
    }

    [Fact]
    public void The_start_of_a_file_is_read_without_the_rest()
    {
        var builder = new EpubBuilder();
        builder.Extra["OEBPS/big.bin"] = [.. Enumerable.Range(0, 3 << 20).Select(i => (byte)i)];
        builder.Extra["OEBPS/small.bin"] = [1, 2, 3];
        using var book = Open(builder.Build());
        Assert.Equal(Enumerable.Range(0, 1000).Select(i => (byte)i), book.ReadStart("OEBPS/big.bin", 1000));
        Assert.Equal([1, 2, 3], book.ReadStart("OEBPS/small.bin", 1 << 20));
        Assert.Empty(book.ReadStart("OEBPS/small.bin", 0));
        Assert.Throws<InvalidBookException>(() => book.ReadStart("OEBPS/missing.bin", 10));
    }

    [Fact]
    public void A_file_larger_than_its_limit_is_refused_even_when_the_archive_says_it_is_small()
    {
        var builder = new EpubBuilder();
        builder.Extra["OEBPS/big.bin"] = new byte[3 << 20];
        using var book = Open(builder.Build());
        Assert.Equal(3 << 20, book.ReadBytes("OEBPS/big.bin").Length);
        Assert.Throws<InvalidBookException>(() => book.ReadBytes("OEBPS/big.bin", limit: 1 << 20));
        Assert.Throws<InvalidBookException>(() => book.ReadBytes("OEBPS/missing.bin"));

        // An archive whose headers understate a file's size: what comes out never exceeds the limit (the archive's
        // reader stops at the size it claims, or the bytes no longer check out).
        var forged = ForgeSize(new EpubBuilder().Build(), "OEBPS/text/chapter1.xhtml", 1);
        using var forgedBook = Open(forged);
        try
        {
            Assert.True(forgedBook.ReadBytes("OEBPS/text/chapter1.xhtml", limit: 64).Length <= 64);
        }
        catch (InvalidBookException)
        {
        }
    }

    [Fact]
    public void A_files_length_is_what_the_archive_says_but_never_more_than_can_be_read()
    {
        var builder = new EpubBuilder();
        builder.Extra["OEBPS/data.bin"] = new byte[1000];
        using (var book = Open(builder.Build()))
        {
            Assert.Equal(1000, book.LengthOf("OEBPS/data.bin"));
            Assert.Equal(0, book.LengthOf("OEBPS/missing.bin"));
        }

        // Lengths are added up to weigh a book's parts, so one the archive overstates can't make that overflow.
        using var forged = Open(ForgeSize(builder.Build(), "OEBPS/data.bin", uint.MaxValue - 1));
        Assert.Equal(EpubBook.MaxFileBytes, forged.LengthOf("OEBPS/data.bin"));
    }

    [Fact]
    public void A_table_of_contents_that_cannot_be_read_leaves_the_book_readable_without_one()
    {
        var builder = new EpubBuilder();
        builder.Extra["OEBPS/nav.xhtml.bad"] = [];
        var data = new EpubBuilder { EditPackage = package => package.Replace("href=\"nav.xhtml\"", "href=\"missing-nav.xhtml\"", StringComparison.Ordinal) }.Build();
        using var book = Open(data);
        Assert.Empty(book.Toc);
        Assert.Single(book.Spine);
    }

    [Fact]
    public void Documents_nested_deeper_than_the_limit_are_refused_before_their_tree_is_walked()
    {
        // A table of contents of lists in lists, deep enough to overflow the stack if it were walked: the book still
        // opens, without one.
        var depth = 50_000;
        var nav = new StringBuilder("<?xml version=\"1.0\"?><html xmlns=\"http://www.w3.org/1999/xhtml\"><body><nav><ol>");
        for (var i = 0; i < depth; i++) nav.Append("<li><a href=\"text/chapter1.xhtml\">x</a><ol>");
        for (var i = 0; i < depth; i++) nav.Append("</ol></li>");
        nav.Append("</ol></nav></body></html>");
        var builder = new EpubBuilder { EditPackage = package => package.Replace("href=\"nav.xhtml\"", "href=\"deep.xhtml\"", StringComparison.Ordinal) };
        builder.Extra["OEBPS/deep.xhtml"] = Encoding.UTF8.GetBytes(nav.ToString());
        using var book = Open(builder.Build());
        Assert.Empty(book.Toc);
        Assert.Throws<InvalidBookException>(() => book.LoadXml("OEBPS/deep.xhtml"));

        // One just inside the limit is read.
        var shallow = new StringBuilder("<a>");
        for (var i = 0; i < EpubBook.MaxXmlDepth - 1; i++) shallow.Append("<b>");
        for (var i = 0; i < EpubBook.MaxXmlDepth - 1; i++) shallow.Append("</b>");
        shallow.Append("</a>");
        var ok = new EpubBuilder();
        ok.Extra["OEBPS/shallow.xml"] = Encoding.UTF8.GetBytes(shallow.ToString());
        using var okBook = Open(ok.Build());
        Assert.NotNull(okBook.LoadXml("OEBPS/shallow.xml").Root);
    }

    /// <summary>Loads <paramref name="bytes"/> as a file of a book.</summary>
    private static System.Xml.Linq.XDocument LoadFile(byte[] bytes)
    {
        var builder = new EpubBuilder();
        builder.Extra["OEBPS/x.xhtml"] = bytes;
        using var book = Open(builder.Build());
        return book.LoadXml("OEBPS/x.xhtml");
    }

    private static System.Xml.Linq.XDocument LoadFile(string text) => LoadFile(Encoding.UTF8.GetBytes(text));

    private static string Paragraph(System.Xml.Linq.XDocument document) => document.Descendants().First(element => element.Name.LocalName == "p").Value;

    [Theory]
    [InlineData("<?xml version=\"1.0\"?><!DOCTYPE html PUBLIC \"-//W3C//DTD XHTML 1.1//EN\" \"http://www.w3.org/TR/xhtml11/DTD/xhtml11.dtd\">")]
    [InlineData("<!DOCTYPE html>")]
    [InlineData("")]
    public void The_entities_xhtml_declares_read_as_their_characters_whatever_the_document_type(string prologue)
    {
        var document = LoadFile(prologue + "<html xmlns=\"http://www.w3.org/1999/xhtml\"><body><p title=\"caf&eacute; &amp; co\">a&nbsp;b&mdash;c&#233;&amp;&lt;&hellip;</p></body></html>");
        Assert.Equal("a\u00A0b\u2014c\u00E9&<\u2026", Paragraph(document));
        Assert.Equal("caf\u00E9 & co", (string?)document.Descendants().First(element => element.Name.LocalName == "p").Attribute("title"));
        Assert.Equal("http://www.w3.org/1999/xhtml", document.Root!.Name.NamespaceName);
    }

    [Fact]
    public void Space_between_elements_comments_and_other_encodings_read_as_a_browser_would()
    {
        Assert.Equal("a b", Paragraph(LoadFile("<html><body><p><i>a</i> <b>b</b><!-- note --></p></body></html>")));
        Assert.Equal("xz", Paragraph(LoadFile("<!DOCTYPE html [<!ENTITY y \"Y\">]><html><body><p>x&y;&unknown;z</p></body></html>")));
        Assert.Equal("one\ntwo", Paragraph(LoadFile("<html><body><p>one\r\ntwo</p></body></html>")));
        var utf16 = Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes("<?xml version=\"1.0\" encoding=\"UTF-16\"?><html><body><p>\u00E9t\u00E9&nbsp;!</p></body></html>")).ToArray();
        Assert.Equal("\u00E9t\u00E9\u00A0!", Paragraph(LoadFile(utf16)));
        Assert.Throws<InvalidBookException>(() => LoadFile("<html><body><p>open</body></html>"));
        Assert.Throws<InvalidBookException>(() => LoadFile("<!-- nothing -->"));
    }

    [Fact]
    public void Text_of_many_entities_reads_in_time_proportional_to_its_length()
    {
        var text = new StringBuilder("<html><body><p>");
        for (var i = 0; i < 400_000; i++) text.Append("&nbsp;x");
        text.Append("</p></body></html>");
        var watch = System.Diagnostics.Stopwatch.StartNew();
        Assert.Equal(800_000, Paragraph(LoadFile(text.ToString())).Length);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), $"Took {watch.Elapsed}.");
    }

    /// <summary>Books from the web, if a folder of them is given in CIS_BOOKS_CORPUS: each opens and reads through.</summary>
    [Fact]
    public void Real_books_open_if_a_folder_of_them_is_given()
    {
        var folder = Environment.GetEnvironmentVariable("CIS_BOOKS_CORPUS");
        Assert.SkipWhen(string.IsNullOrEmpty(folder), "CIS_BOOKS_CORPUS names no folder of books.");
        var files = Directory.GetFiles(folder!, "*.epub");
        Assert.NotEmpty(files);
        foreach (var file in files)
        {
            using var book = EpubBook.Open(file);
            Assert.NotEqual("Untitled", book.Metadata.Title);
            Assert.NotEmpty(book.Toc);
            foreach (var part in book.Spine) Assert.NotEmpty(book.ReadBytes(part.Item.Path));
        }
    }

    private static byte[] Zip(params (string Path, string Text)[] files)
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (path, text) in files)
            {
                using var entry = zip.CreateEntry(path).Open();
                entry.Write(Encoding.UTF8.GetBytes(text));
            }
        }
        return stream.ToArray();
    }

    /// <summary>Sets the uncompressed size <paramref name="path"/>'s entry claims, in both headers, to 1 byte.</summary>
    /// <summary>The archive with the uncompressed size its headers give for <paramref name="path"/> changed to <paramref name="size"/>.</summary>
    private static byte[] ForgeSize(byte[] zip, string path, uint size)
    {
        var data = (byte[])zip.Clone();
        var name = Encoding.UTF8.GetBytes(path);
        for (var i = 0; i + 46 < data.Length; i++)
        {
            var local = data[i] == 'P' && data[i + 1] == 'K' && data[i + 2] == 3 && data[i + 3] == 4;
            var central = data[i] == 'P' && data[i + 1] == 'K' && data[i + 2] == 1 && data[i + 3] == 2;
            if (local && data.AsSpan(i + 30, name.Length).SequenceEqual(name)) BitConverter.TryWriteBytes(data.AsSpan(i + 22, 4), size);
            if (central && data.AsSpan(i + 46, name.Length).SequenceEqual(name)) BitConverter.TryWriteBytes(data.AsSpan(i + 24, 4), size);
        }
        return data;
    }
}

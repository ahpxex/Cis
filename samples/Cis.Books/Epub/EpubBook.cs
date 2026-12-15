using System.Collections.Frozen;
using System.Collections.Immutable;
using System.IO.Compression;
using System.Xml.Linq;

namespace Cis.Books.Epub;

/// <summary>A book file that isn't one, or breaks a limit: the one exception reading a book throws.</summary>
public sealed class InvalidBookException : Exception
{
    public InvalidBookException(string message)
        : base(message)
    {
    }

    public InvalidBookException(string message, Exception inner)
        : base(message, inner)
    {
    }
}

/// <summary>What the package says about the book.</summary>
public sealed record EpubMetadata(
    string Title,
    ImmutableArray<string> Authors,
    string? Language,
    string? Identifier,
    string? Description,
    string? Publisher,
    string? Date);

/// <summary>A file of the book, as the package's manifest lists it.</summary>
/// <param name="Path">Where it is in the archive: a name to look up there, never a path on disk.</param>
public sealed record ManifestItem(string Id, string Path, string MediaType, ImmutableArray<string> Properties)
{
    public bool Has(string property) => Properties.Contains(property);
}

/// <summary>A part of the book in its reading order (the spine).</summary>
/// <param name="Linear">Whether it is read in order; a non-linear one (a footnote page) is reached by links.</param>
public sealed record SpineItem(ManifestItem Item, bool Linear);

/// <summary>Which way a book's pages turn, as it is bound.</summary>
public enum PageDirection
{
    /// <summary>The next page is to the right.</summary>
    LeftToRight,

    /// <summary>The next page is to the left, as in a book in Arabic or Hebrew.</summary>
    RightToLeft,
}

/// <summary>An entry of the table of contents, pointing at a part of the book and a place in it.</summary>
public sealed record TocEntry(string Title, string Path, string? Fragment, ImmutableArray<TocEntry> Children);

/// <summary>
/// An EPUB (2 or 3) opened for reading: its metadata, reading order, table of contents and cover, and its files on
/// request. Files are read from the archive when asked for, not up front.
/// </summary>
/// <remarks>
/// <para>
/// A book comes from anywhere, so nothing in it is trusted. Every failure to read one (not an archive, an archive cut
/// short, a package that is missing or malformed, a limit broken) is an <see cref="InvalidBookException"/>. Files are
/// held to size limits however large the archive says they are. Names in the archive are only ever looked up in it,
/// never used as paths on disk. XML is read without document types, so it expands no entities but those for characters and loads nothing.
/// </para>
/// <para>
/// Not thread-safe: one thread at a time reads a book (the archive reads from one stream).
/// </para>
/// </remarks>
public sealed class EpubBook : IDisposable
{
    /// <summary>The most files an archive may hold.</summary>
    public const int MaxFiles = 20_000;

    /// <summary>The largest a package, table of contents or other XML document of the book may be, unpacked.</summary>
    public const long MaxDocumentBytes = 16L << 20;

    /// <summary>The largest any file of the book may be, unpacked.</summary>
    public const long MaxFileBytes = 64L << 20;

    /// <summary>
    /// The deepest elements of an XML document may nest. Reading its tree (a table of contents of lists in lists)
    /// recurses, and a stack overflow ends the process, so the depth is checked as the document is read.
    /// </summary>
    public const int MaxXmlDepth = 256;

    private const string ContainerPath = "META-INF/container.xml";

    private readonly ZipArchive _archive;
    private readonly Dictionary<string, ZipArchiveEntry> _entries = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ManifestItem> _byPath = new(StringComparer.Ordinal);

    private EpubBook(ZipArchive archive)
    {
        _archive = archive;
        if (archive.Entries.Count > MaxFiles) throw new InvalidBookException($"The book has {archive.Entries.Count} files, more than {MaxFiles}.");
        foreach (var entry in archive.Entries) _entries.TryAdd(entry.FullName, entry);

        var packagePath = FindPackage();
        var package = LoadXml(packagePath);
        var root = package.Root;
        if (root is null || root.Name.LocalName != "package") throw new InvalidBookException($"'{packagePath}' isn't a package document.");

        var manifest = new Dictionary<string, ManifestItem>(StringComparer.Ordinal);
        foreach (var element in Children(Child(root, "manifest"), "item"))
        {
            var id = (string?)element.Attribute("id");
            var href = (string?)element.Attribute("href");
            if (id is null || href is null) continue;
            var properties = ((string?)element.Attribute("properties") ?? "")
                .Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var item = new ManifestItem(id, ResolvePath(packagePath, href), ((string?)element.Attribute("media-type") ?? "").Trim(),
                [.. properties]);
            if (manifest.TryAdd(id, item)) _byPath.TryAdd(item.Path, item);
        }
        Manifest = manifest;

        var spine = Child(root, "spine");
        Spine = [.. Children(spine, "itemref")
            .Select(itemref => (Item: manifest.GetValueOrDefault((string?)itemref.Attribute("idref") ?? ""), Linear: (string?)itemref.Attribute("linear") != "no"))
            .Where(entry => entry.Item is not null)
            .Select(entry => new SpineItem(entry.Item!, entry.Linear))];
        if (Spine.IsEmpty) throw new InvalidBookException("The book's spine lists nothing to read.");

        Metadata = ReadMetadata(root);
        PageDirection = PageDirectionOf((string?)spine?.Attribute("page-progression-direction"), Metadata.Language);
        Cover = FindCover(root, manifest);
        Toc = ReadToc(spine, manifest);
    }

    /// <summary>
    /// Opens the book at <paramref name="path"/>. The file is shared for deleting as well as reading, so a book open
    /// (being read, its cover or text being read) can still be taken out of the library or replaced, as on Unix; on
    /// Windows a file opened without it can't be deleted until it is closed.
    /// </summary>
    public static EpubBook Open(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        try
        {
            return Open(stream);
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    /// <summary>Opens the book in <paramref name="stream"/>, which must be seekable; the book disposes it.</summary>
    public static EpubBook Open(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (!stream.CanSeek) throw new ArgumentException("The stream must be seekable.", nameof(stream));
        ZipArchive archive;
        try
        {
            archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: false);
        }
        catch (Exception ex) when (IsDamage(ex))
        {
            throw new InvalidBookException("The file isn't a complete ZIP archive, as a book is.", ex);
        }
        try
        {
            return new EpubBook(archive);
        }
        catch (Exception ex) when (IsDamage(ex))
        {
            archive.Dispose();
            throw Wrap(ex);
        }
        catch
        {
            archive.Dispose();
            throw;
        }
    }

    public EpubMetadata Metadata { get; }

    /// <summary>The book's files by manifest id.</summary>
    public IReadOnlyDictionary<string, ManifestItem> Manifest { get; }

    /// <summary>The parts of the book in reading order.</summary>
    public ImmutableArray<SpineItem> Spine { get; }

    /// <summary>Which way the pages turn: as the spine says (EPUB 3), else the way the book's language is written.</summary>
    public PageDirection PageDirection { get; }

    /// <summary>The table of contents: from the navigation document (EPUB 3), else the NCX (EPUB 2), else empty.</summary>
    public ImmutableArray<TocEntry> Toc { get; }

    /// <summary>The cover image, if the package names one (or has an image that is evidently it).</summary>
    public ManifestItem? Cover { get; }

    /// <summary>The manifest item at <paramref name="path"/> in the archive, if there is one.</summary>
    public ManifestItem? ItemAt(string path) => _byPath.GetValueOrDefault(path);

    /// <summary>Whether the archive has a file at <paramref name="path"/>.</summary>
    public bool Contains(string path) => _entries.ContainsKey(path);

    /// <summary>
    /// How long the file at <paramref name="path"/> is, as the archive says (which can't be trusted for reading it, but
    /// does to weigh the parts of a book against each other), at most <see cref="MaxFileBytes"/> since no longer file can
    /// be read, so adding up the lengths of every file in a book can't overflow; 0 if there is no such file.
    /// </summary>
    public long LengthOf(string path) => _entries.TryGetValue(path, out var entry) ? Math.Clamp(entry.Length, 0, MaxFileBytes) : 0;

    /// <summary>The bytes of the file at <paramref name="path"/> in the archive, at most <paramref name="limit"/> of them.</summary>
    public byte[] ReadBytes(string path, long limit = MaxFileBytes)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (!_entries.TryGetValue(path, out var entry)) throw new InvalidBookException($"The book has no file '{path}'.");
        try
        {
            // The sizes in the archive's directory can't be trusted: the reading itself stops at the limit.
            if (entry.Length > limit) throw TooLarge(path, limit);
            using var stream = entry.Open();
            var buffer = new MemoryStream(entry.Length is > 0 and <= int.MaxValue ? (int)entry.Length : 0);
            var chunk = new byte[81920];
            int read;
            while ((read = stream.Read(chunk)) > 0)
            {
                if (buffer.Length + read > limit) throw TooLarge(path, limit);
                buffer.Write(chunk, 0, read);
            }
            return buffer.ToArray();
        }
        catch (Exception ex) when (IsDamage(ex))
        {
            throw Wrap(ex, $"Couldn't read '{path}' from the book");
        }
    }

    /// <summary>
    /// The first <paramref name="count"/> bytes of the file at <paramref name="path"/> (all of it, if the archive says
    /// it is shorter): for what a header says, without reading the rest.
    /// </summary>
    public byte[] ReadStart(string path, int count)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        if (!_entries.TryGetValue(path, out var entry)) throw new InvalidBookException($"The book has no file '{path}'.");
        try
        {
            using var stream = entry.Open();
            var buffer = new byte[(int)Math.Clamp(entry.Length, 0, count)];
            var total = 0;
            int read;
            while (total < buffer.Length && (read = stream.Read(buffer, total, buffer.Length - total)) > 0) total += read;
            return total == buffer.Length ? buffer : buffer[..total];
        }
        catch (Exception ex) when (IsDamage(ex))
        {
            throw Wrap(ex, $"Couldn't read '{path}' from the book");
        }
    }

    /// <summary>
    /// The XML document at <paramref name="path"/>, read without its document type (see <see cref="BookXml"/>) and no
    /// deeper than <see cref="MaxXmlDepth"/>.
    /// </summary>
    public XDocument LoadXml(string path) => BookXml.Load(ReadBytes(path, MaxDocumentBytes), path);

    /// <summary>
    /// Where <paramref name="href"/>, a link in the document at <paramref name="from"/>, points in the archive: its
    /// fragment dropped, percent escapes decoded, and <c>.</c> and <c>..</c> resolved. A link that leaves the archive
    /// (an absolute URL, or more <c>..</c> than there are folders) resolves to a name no file has.
    /// </summary>
    public static string ResolvePath(string from, string href)
    {
        ArgumentNullException.ThrowIfNull(from);
        ArgumentNullException.ThrowIfNull(href);
        var hash = href.IndexOf('#', StringComparison.Ordinal);
        if (hash >= 0) href = href[..hash];
        if (href.Contains(':', StringComparison.Ordinal)) return "\0" + href;
        href = Uri.UnescapeDataString(href.Replace('\\', '/'));
        var parts = new List<string>();
        if (!href.StartsWith('/'))
        {
            var folder = from.LastIndexOf('/');
            if (folder > 0) parts.AddRange(from[..folder].Split('/'));
        }
        foreach (var part in href.Split('/'))
        {
            if (part is "" or ".") continue;
            if (part == "..")
            {
                if (parts.Count == 0) return "\0" + href;
                parts.RemoveAt(parts.Count - 1);
            }
            else
            {
                parts.Add(part);
            }
        }
        return string.Join('/', parts);
    }

    /// <summary>The fragment of <paramref name="href"/> (after <c>#</c>), if it has one.</summary>
    public static string? FragmentOf(string href)
    {
        var hash = href.IndexOf('#', StringComparison.Ordinal);
        return hash >= 0 && hash < href.Length - 1 ? Uri.UnescapeDataString(href[(hash + 1)..]) : null;
    }

    private string FindPackage()
    {
        if (!_entries.ContainsKey(ContainerPath)) throw new InvalidBookException($"The archive has no {ContainerPath}: it isn't an EPUB.");
        var container = LoadXml(ContainerPath);
        var rootfiles = container.Descendants().Where(element => element.Name.LocalName == "rootfile").ToList();
        var package = rootfiles.FirstOrDefault(element => (string?)element.Attribute("media-type") == "application/oebps-package+xml")
            ?? rootfiles.FirstOrDefault();
        var path = (string?)package?.Attribute("full-path");
        if (string.IsNullOrWhiteSpace(path)) throw new InvalidBookException("The container names no package document.");
        path = ResolvePath("", path);
        if (!_entries.ContainsKey(path)) throw new InvalidBookException($"The package document '{path}' isn't in the archive.");
        return path;
    }

    private static EpubMetadata ReadMetadata(XElement package)
    {
        var metadata = Child(package, "metadata");
        var elements = metadata?.Descendants().ToList() ?? [];
        string? First(string name) => elements.Where(element => element.Name.LocalName == name)
            .Select(element => Clean(element.Value)).FirstOrDefault(value => value.Length > 0);

        // EPUB 3 says more of an element in <meta refines="#id" property="...">.
        var refinements = elements.Where(element => element.Name.LocalName == "meta" && element.Attribute("refines") is not null)
            .GroupBy(element => ((string)element.Attribute("refines")!).TrimStart('#'), StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.ToList(), StringComparer.Ordinal);
        string? Refined(XElement element, string property) =>
            (string?)element.Attribute("id") is { } id && refinements.TryGetValue(id, out var metas)
                ? metas.Where(meta => (string?)meta.Attribute("property") == property).Select(meta => Clean(meta.Value)).FirstOrDefault()
                : null;

        var titles = elements.Where(element => element.Name.LocalName == "title").ToList();
        var title = titles.FirstOrDefault(element => Refined(element, "title-type") == "main") ?? titles.FirstOrDefault();

        var authors = elements.Where(element => element.Name.LocalName == "creator")
            .Where(element =>
            {
                // EPUB 2 gives the role as opf:role, EPUB 3 in a refinement; a creator with none is taken as an author.
                var role = element.Attributes().FirstOrDefault(attribute => attribute.Name.LocalName == "role")?.Value ?? Refined(element, "role");
                return role is null or "aut";
            })
            .Select(element => Clean(element.Value))
            .Where(name => name.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .ToImmutableArray();

        var uniqueId = (string?)package.Attribute("unique-identifier");
        var identifiers = elements.Where(element => element.Name.LocalName == "identifier").ToList();
        var identifier = identifiers.FirstOrDefault(element => uniqueId is not null && (string?)element.Attribute("id") == uniqueId)
            ?? identifiers.FirstOrDefault();

        return new EpubMetadata(
            title is null ? "Untitled" : Clean(title.Value) is { Length: > 0 } text ? text : "Untitled",
            authors,
            First("language"),
            identifier is null ? null : Clean(identifier.Value),
            First("description"),
            First("publisher"),
            First("date"));
    }

    private static ManifestItem? FindCover(XElement package, Dictionary<string, ManifestItem> manifest)
    {
        var images = manifest.Values.Where(item => item.MediaType.StartsWith("image/", StringComparison.Ordinal)).ToList();
        // EPUB 3 marks it; EPUB 2 names it in <meta name="cover" content="id">; otherwise an image called a cover.
        var marked = images.FirstOrDefault(item => item.Has("cover-image"));
        if (marked is not null) return marked;
        var named = Child(package, "metadata")?.Descendants()
            .FirstOrDefault(element => element.Name.LocalName == "meta" && (string?)element.Attribute("name") == "cover");
        if ((string?)named?.Attribute("content") is { } id && manifest.TryGetValue(id, out var item) && images.Contains(item)) return item;
        return images.FirstOrDefault(image => image.Id.Contains("cover", StringComparison.OrdinalIgnoreCase)
            || image.Path.Contains("cover", StringComparison.OrdinalIgnoreCase));
    }

    // Languages written right to left by default, by their primary subtag (BCP 47): a script subtag says otherwise.
    private static readonly FrozenSet<string> s_rightToLeftLanguages = FrozenSet.Create(StringComparer.OrdinalIgnoreCase,
        "ar", "arc", "azb", "ckb", "dv", "fa", "he", "iw", "ji", "ks", "nqo", "pnb", "prs", "ps", "sd", "syr", "ug", "ur", "yi");

    // Scripts written right to left (ISO 15924), as a language tag's script subtag.
    private static readonly FrozenSet<string> s_rightToLeftScripts = FrozenSet.Create(StringComparer.OrdinalIgnoreCase,
        "Adlm", "Arab", "Hebr", "Mand", "Nkoo", "Rohg", "Samr", "Syrc", "Thaa");

    /// <summary>
    /// Which way pages turn, from the spine's <c>page-progression-direction</c>: <c>rtl</c> or <c>ltr</c> as it says.
    /// For <c>default</c>, which leaves it to the reader, for none (EPUB 2 has no such attribute) and for anything else,
    /// the way <paramref name="language"/> is written: its script subtag's direction, else its language's.
    /// </summary>
    internal static PageDirection PageDirectionOf(string? attribute, string? language)
    {
        switch (attribute?.Trim())
        {
            case "rtl":
                return PageDirection.RightToLeft;
            case "ltr":
                return PageDirection.LeftToRight;
        }
        if (string.IsNullOrWhiteSpace(language)) return PageDirection.LeftToRight;
        var subtags = language.Trim().Split('-', '_');
        // The script, if the tag names one: four letters after the language (and any extended language subtags).
        foreach (var subtag in subtags.AsSpan(1))
        {
            if (subtag.Length == 4 && subtag.All(char.IsAsciiLetter)) return s_rightToLeftScripts.Contains(subtag) ? PageDirection.RightToLeft : PageDirection.LeftToRight;
            if (subtag.Length != 3) break;
        }
        return s_rightToLeftLanguages.Contains(subtags[0]) ? PageDirection.RightToLeft : PageDirection.LeftToRight;
    }

    private ImmutableArray<TocEntry> ReadToc(XElement? spine, Dictionary<string, ManifestItem> manifest)
    {
        // A table of contents that can't be read leaves the book readable, without one.
        if (manifest.Values.FirstOrDefault(item => item.Has("nav")) is { } nav)
        {
            try
            {
                var toc = ReadNav(nav.Path);
                if (!toc.IsEmpty) return toc;
            }
            catch (InvalidBookException)
            {
            }
        }
        var ncx = (string?)spine?.Attribute("toc") is { } id && manifest.TryGetValue(id, out var named) ? named
            : manifest.Values.FirstOrDefault(item => item.MediaType == "application/x-dtbncx+xml");
        if (ncx is not null)
        {
            try
            {
                return ReadNcx(ncx.Path);
            }
            catch (InvalidBookException)
            {
            }
        }
        return [];
    }

    private ImmutableArray<TocEntry> ReadNav(string path)
    {
        var document = LoadXml(path);
        var navs = document.Descendants().Where(element => element.Name.LocalName == "nav").ToList();
        var toc = navs.FirstOrDefault(element => element.Attributes().Any(attribute => attribute.Name.LocalName == "type"
            && attribute.Value.Split(' ').Contains("toc"))) ?? navs.FirstOrDefault();
        var list = toc?.Elements().FirstOrDefault(element => element.Name.LocalName == "ol");
        return list is null ? [] : NavList(list, path);
    }

    private static ImmutableArray<TocEntry> NavList(XElement list, string path)
    {
        var entries = ImmutableArray.CreateBuilder<TocEntry>();
        foreach (var item in list.Elements().Where(element => element.Name.LocalName == "li"))
        {
            var link = item.Elements().FirstOrDefault(element => element.Name.LocalName is "a" or "span");
            var children = item.Elements().FirstOrDefault(element => element.Name.LocalName == "ol") is { } sublist ? NavList(sublist, path) : [];
            var href = (string?)link?.Attribute("href");
            var title = link is null ? "" : Clean(link.Value);
            if (href is null)
            {
                // A heading without a link of its own groups the entries under it.
                entries.AddRange(children);
                continue;
            }
            entries.Add(new TocEntry(title, ResolvePath(path, href), FragmentOf(href), children));
        }
        return entries.ToImmutable();
    }

    private ImmutableArray<TocEntry> ReadNcx(string path)
    {
        var document = LoadXml(path);
        var map = document.Descendants().FirstOrDefault(element => element.Name.LocalName == "navMap");
        return map is null ? [] : NcxPoints(map, path);
    }

    private static ImmutableArray<TocEntry> NcxPoints(XElement parent, string path) =>
        [.. parent.Elements().Where(element => element.Name.LocalName == "navPoint").Select(point =>
        {
            var label = point.Elements().FirstOrDefault(element => element.Name.LocalName == "navLabel");
            var src = (string?)point.Elements().FirstOrDefault(element => element.Name.LocalName == "content")?.Attribute("src") ?? "";
            return new TocEntry(label is null ? "" : Clean(label.Value), ResolvePath(path, src), FragmentOf(src), NcxPoints(point, path));
        })];

    private static XElement? Child(XElement? parent, string localName) =>
        parent?.Elements().FirstOrDefault(element => element.Name.LocalName == localName);

    private static IEnumerable<XElement> Children(XElement? parent, string localName) =>
        parent?.Elements().Where(element => element.Name.LocalName == localName) ?? [];

    /// <summary>Text with its runs of white space made single spaces, and trimmed.</summary>
    private static string Clean(string text) => string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    /// <summary>
    /// Whether <paramref name="ex"/> is what a damaged archive makes the reading throw: corrupt compressed data, an
    /// archive cut short, a compression method it doesn't support. Anything else is a bug here, and isn't disguised as
    /// a bad book.
    /// </summary>
    private static bool IsDamage(Exception ex) => ex is InvalidDataException or IOException or NotSupportedException;

    private static InvalidBookException TooLarge(string path, long limit) =>
        new($"'{path}' is larger than {limit >> 20} MB unpacked.");

    private static InvalidBookException Wrap(Exception ex, string? what = null) =>
        new($"{what ?? "Couldn't read the book"}: {ex.Message}", ex);

    public void Dispose() => _archive.Dispose();
}

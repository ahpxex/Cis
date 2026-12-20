using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using Cis.Storage;

namespace Cis.Platform.Linux;

/// <summary>
/// The documents the user opened with the app lately (<see cref="IRecentDocuments"/>), as the desktop keeps them for
/// every app: in the user's <c>recently-used.xbel</c> (<c>$XDG_DATA_HOME</c>), the Desktop Bookmark Specification's
/// file GTK's recent files, GNOME's Files and KDE's apps read and write, each document a bookmark naming the apps that
/// opened it.
/// </summary>
/// <remarks>
/// <para>
/// The app's documents are the bookmarks that name it (by its app id), the latest it opened first; adding one updates
/// the bookmark (or makes it, with the document's MIME type) and the app's count and time in it, and clearing takes the
/// app off every bookmark, dropping those no other app is left on, as GTK does: the file is the user's and the other
/// apps', so the rest of it is written back as read, and the whole file replaced at once, never half written. A file
/// that can't be read as one is left alone (nothing added, nothing cleared, none listed). The app's command in its
/// bookmarks starts it with <see cref="LinuxSystemRun.OpenSwitch"/>, as its desktop entry does.
/// </para>
/// <para>
/// Where the user turned recent files off (GNOME's privacy setting <c>remember-recent-files</c>, or a maximum age of
/// zero days), nothing is added and the list reads empty; a maximum age leaves older documents out. Documents no longer
/// there aren't listed. As many as ten are listed, which GTK's recent menus showed.
/// </para>
/// </remarks>
internal sealed class LinuxRecentDocuments : IRecentDocuments
{
    /// <summary>How many are listed.</summary>
    internal const int DefaultCapacity = 10;

    /// <summary>The portal's namespace for GNOME's privacy settings, and the keys read from it.</summary>
    internal const string PrivacyNamespace = "org.gnome.desktop.privacy";
    internal const string RememberKey = "remember-recent-files";
    internal const string MaxAgeKey = "recent-files-max-age";

    /// <summary>The largest file read: a bigger one is left alone.</summary>
    private const long MaxFileSize = 32 << 20;

    private static readonly XNamespace s_bookmark = "http://www.freedesktop.org/standards/desktop-bookmarks";
    private static readonly XNamespace s_mime = "http://www.freedesktop.org/standards/shared-mime-info";

    private readonly string _file;
    private readonly string _appName;
    private readonly string _exec;
    private readonly Func<string, string?> _mimeTypeOf;
    private readonly Func<RecentFilesSetting> _setting;
    private readonly TimeProvider _time;

    /// <param name="file">The bookmark file (<c>$XDG_DATA_HOME/recently-used.xbel</c>; the tests give their own).</param>
    /// <param name="appName">The name the app's bookmarks carry: its app id.</param>
    /// <param name="executable">The app's executable, which its command runs.</param>
    /// <param name="mimeTypeOf">The MIME type of a file, by its name; null where unknown.</param>
    /// <param name="setting">The user's setting for recent files, read each time.</param>
    /// <param name="time">The clock the times written come from.</param>
    public LinuxRecentDocuments(string file, string appName, string executable, Func<string, string?> mimeTypeOf, Func<RecentFilesSetting> setting, TimeProvider time)
    {
        _file = file;
        _appName = appName;
        _exec = ShellQuote(ShellQuote(executable) + " " + LinuxSystemRun.OpenSwitch + " %u");
        _mimeTypeOf = mimeTypeOf;
        _setting = setting;
        _time = time;
    }

    public int Capacity => DefaultCapacity;

    public IReadOnlyList<string> Paths
    {
        get
        {
            var setting = _setting();
            if (!setting.Remembers || Load() is not { } document) return [];
            var oldest = setting.MaxAgeDays > 0 ? _time.GetUtcNow().AddDays(-setting.MaxAgeDays) : DateTimeOffset.MinValue;
            var documents = new List<(string Path, DateTimeOffset Time)>();
            foreach (var bookmark in document.Root!.Elements("bookmark"))
            {
                if (OurApplication(bookmark) is not { } application || PathOf(bookmark) is not { } path) continue;
                var time = TimeOf(application.Attribute("modified")) ?? TimeOf(bookmark.Attribute("modified")) ?? DateTimeOffset.MinValue;
                if (time < oldest || (!File.Exists(path) && !Directory.Exists(path))) continue;
                documents.Add((path, time));
            }
            return [.. documents.OrderByDescending(document => document.Time).Select(document => document.Path).Distinct(StringComparer.Ordinal).Take(Capacity)];
        }
    }

    public void Add(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (!Path.IsPathFullyQualified(path)) throw new ArgumentException($"\"{path}\" is not a full path.", nameof(path));
        var isFolder = Directory.Exists(path);
        if (!isFolder && !File.Exists(path)) return;
        if (!_setting().Remembers) return;
        var document = File.Exists(_file) ? Load() : NewDocument();
        if (document is null) return;
        var now = Format(_time.GetUtcNow());
        var full = Path.GetFullPath(path);
        var bookmark = document.Root!.Elements("bookmark").FirstOrDefault(bookmark => PathOf(bookmark) == full);
        if (bookmark is null)
        {
            bookmark = new XElement("bookmark",
                new XAttribute("href", new Uri(full).AbsoluteUri),
                new XAttribute("added", now),
                new XAttribute("modified", now),
                new XAttribute("visited", now),
                new XElement("info",
                    new XElement("metadata", new XAttribute("owner", "http://freedesktop.org"),
                        new XElement(s_mime + "mime-type", new XAttribute("type", isFolder ? "inode/directory" : _mimeTypeOf(Path.GetFileName(full)) ?? "application/octet-stream")),
                        new XElement(s_bookmark + "applications"))));
            document.Root.Add(bookmark);
        }
        else
        {
            bookmark.SetAttributeValue("modified", now);
            bookmark.SetAttributeValue("visited", now);
        }
        var applications = EnsureApplications(bookmark);
        if (OurApplication(bookmark) is { } application)
        {
            var count = int.TryParse(application.Attribute("count")?.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : 0;
            application.SetAttributeValue("count", (count + 1).ToString(CultureInfo.InvariantCulture));
            application.SetAttributeValue("modified", now);
            application.SetAttributeValue("exec", _exec);
        }
        else
        {
            applications.Add(new XElement(s_bookmark + "application",
                new XAttribute("name", _appName), new XAttribute("exec", _exec), new XAttribute("modified", now), new XAttribute("count", "1")));
        }
        Save(document);
    }

    public void Clear()
    {
        if (!File.Exists(_file) || Load() is not { } document) return;
        var changed = false;
        foreach (var bookmark in document.Root!.Elements("bookmark").ToList())
        {
            if (OurApplication(bookmark) is not { } application) continue;
            var applications = application.Parent!;
            application.Remove();
            if (!applications.Elements(s_bookmark + "application").Any()) bookmark.Remove();
            changed = true;
        }
        if (changed) Save(document);
    }

    private XElement? OurApplication(XElement bookmark) =>
        Metadata(bookmark)?.Element(s_bookmark + "applications")?.Elements(s_bookmark + "application")
            .FirstOrDefault(application => application.Attribute("name")?.Value == _appName);

    /// <summary>The bookmark's freedesktop.org metadata, which lists its apps; null where it has none.</summary>
    private static XElement? Metadata(XElement bookmark) =>
        bookmark.Element("info")?.Elements("metadata").FirstOrDefault(metadata => metadata.Attribute("owner")?.Value == "http://freedesktop.org");

    /// <summary>The bookmark's list of apps, in the freedesktop.org metadata, made where it has none.</summary>
    private static XElement EnsureApplications(XElement bookmark)
    {
        var info = bookmark.Element("info");
        if (info is null)
        {
            info = new XElement("info");
            bookmark.Add(info);
        }
        var metadata = info.Elements("metadata").FirstOrDefault(metadata => metadata.Attribute("owner")?.Value == "http://freedesktop.org");
        if (metadata is null)
        {
            metadata = new XElement("metadata", new XAttribute("owner", "http://freedesktop.org"));
            info.Add(metadata);
        }
        var applications = metadata.Element(s_bookmark + "applications");
        if (applications is null)
        {
            applications = new XElement(s_bookmark + "applications");
            metadata.Add(applications);
        }
        return applications;
    }

    /// <summary>The local path a bookmark's <c>href</c> names; null for another machine's file or not a file.</summary>
    private static string? PathOf(XElement bookmark)
    {
        if (bookmark.Attribute("href")?.Value is not { } href || !Uri.TryCreate(href, UriKind.Absolute, out var uri) || !uri.IsFile) return null;
        return uri.Host.Length == 0 || uri.Host == "localhost" ? uri.LocalPath : null;
    }

    private XDocument? Load()
    {
        try
        {
            var info = new FileInfo(_file);
            if (!info.Exists) return NewDocument();
            if (info.Length > MaxFileSize) return null;
            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null, MaxCharactersInDocument = MaxFileSize };
            using var reader = XmlReader.Create(_file, settings);
            var document = XDocument.Load(reader);
            return document.Root?.Name == "xbel" ? document : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or XmlException)
        {
            return null;
        }
    }

    private static XDocument NewDocument() =>
        new(new XDeclaration("1.0", "UTF-8", null),
            new XElement("xbel", new XAttribute("version", "1.0"),
                new XAttribute(XNamespace.Xmlns + "bookmark", s_bookmark.NamespaceName),
                new XAttribute(XNamespace.Xmlns + "mime", s_mime.NamespaceName)));

    private void Save(XDocument document)
    {
        var text = new StringBuilder();
        var settings = new XmlWriterSettings { Indent = true, IndentChars = "  ", NewLineChars = "\n", Encoding = new UTF8Encoding(false) };
        using (var writer = XmlWriter.Create(new Utf8StringWriter(text), settings)) document.Save(writer);
        try
        {
            AtomicFile.Write(_file, Encoding.UTF8.GetBytes(text.Append('\n').ToString()));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"cis: the recently used files weren't written: {e.Message}");
        }
    }

    private static DateTimeOffset? TimeOf(XAttribute? attribute) =>
        attribute is not null && DateTimeOffset.TryParse(attribute.Value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var time) ? time : null;

    /// <summary>A time as GLib writes one: ISO 8601 in UTC, to the microsecond.</summary>
    internal static string Format(DateTimeOffset time) => time.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.ffffff'Z'", CultureInfo.InvariantCulture);

    /// <summary><paramref name="text"/> quoted for a POSIX shell as GLib's <c>g_shell_quote</c> does: in single quotes, each single quote as <c>'\''</c>.</summary>
    internal static string ShellQuote(string text) => "'" + text.Replace("'", @"'\''", StringComparison.Ordinal) + "'";

    private sealed class Utf8StringWriter(StringBuilder builder) : StringWriter(builder, CultureInfo.InvariantCulture)
    {
        public override Encoding Encoding => new UTF8Encoding(false);
    }
}

/// <summary>The user's setting for recent files: whether they are kept, and for how many days (zero or less: no limit).</summary>
internal readonly record struct RecentFilesSetting(bool Remembers, int MaxAgeDays);

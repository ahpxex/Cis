using System.Xml.Linq;

namespace Cis.Platform.Linux.Tests;

/// <summary>The documents the app opened lately, in the user's <c>recently-used.xbel</c> (<see cref="LinuxRecentDocuments"/>), here a file of the test's own.</summary>
public sealed class RecentDocumentsTests : IDisposable
{
    private static readonly XNamespace s_bookmark = "http://www.freedesktop.org/standards/desktop-bookmarks";
    private static readonly XNamespace s_mime = "http://www.freedesktop.org/standards/shared-mime-info";

    private readonly TempXdg _xdg = new();
    private readonly ManualTime _time = new(new DateTimeOffset(2026, 12, 21, 9, 30, 0, TimeSpan.Zero));
    private RecentFilesSetting _setting = new(true, -1);

    public void Dispose() => _xdg.Dispose();

    private string Xbel => Path.Combine(_xdg.Dirs.DataHome, "recently-used.xbel");

    private LinuxRecentDocuments Recent(string appName = "org.example.Notes", string executable = "/opt/My Notes/notes") =>
        new(Xbel, appName, executable, name => name.EndsWith(".note", StringComparison.Ordinal) ? "application/x-org.example.note" : null, () => _setting, _time);

    private string File(string name) => TempXdg.Write(Path.Combine(_xdg.Root, "docs", name), "");

    private XElement Bookmark(string path) =>
        XDocument.Load(Xbel).Root!.Elements("bookmark").Single(bookmark => new Uri(bookmark.Attribute("href")!.Value).LocalPath == path);

    [Fact]
    public void Added_documents_are_listed_the_latest_first_as_GLib_writes_them()
    {
        var recent = Recent();
        Assert.Empty(recent.Paths);
        Assert.Equal(10, recent.Capacity);
        var a = File("a #1.note");
        var b = File("b.txt");
        var folder = Path.Combine(_xdg.Root, "docs");
        recent.Add(a);
        _time.Advance(TimeSpan.FromSeconds(1));
        recent.Add(b);
        _time.Advance(TimeSpan.FromSeconds(1));
        recent.Add(folder);
        Assert.Equal([folder, b, a], recent.Paths);

        var bookmark = Bookmark(a);
        Assert.Equal(new Uri(a).AbsoluteUri, bookmark.Attribute("href")!.Value);
        Assert.Contains("%20%231.note", bookmark.Attribute("href")!.Value, StringComparison.Ordinal);
        Assert.Equal("2026-12-21T09:30:00.000000Z", bookmark.Attribute("added")!.Value);
        var metadata = bookmark.Element("info")!.Element("metadata")!;
        Assert.Equal("http://freedesktop.org", metadata.Attribute("owner")!.Value);
        Assert.Equal("application/x-org.example.note", metadata.Element(s_mime + "mime-type")!.Attribute("type")!.Value);
        var application = metadata.Element(s_bookmark + "applications")!.Element(s_bookmark + "application")!;
        Assert.Equal("org.example.Notes", application.Attribute("name")!.Value);
        // GLib's g_shell_quote of the command, whose program is quoted itself.
        Assert.Equal(@"''\''/opt/My Notes/notes'\'' --cis-open %u'", application.Attribute("exec")!.Value);
        Assert.Equal("1", application.Attribute("count")!.Value);
        Assert.Equal("application/octet-stream", Bookmark(b).Element("info")!.Element("metadata")!.Element(s_mime + "mime-type")!.Attribute("type")!.Value);
        Assert.Equal("inode/directory", Bookmark(folder).Element("info")!.Element("metadata")!.Element(s_mime + "mime-type")!.Attribute("type")!.Value);

        // Opened again: first, counted, the bookmark kept.
        _time.Advance(TimeSpan.FromSeconds(1));
        recent.Add(a);
        Assert.Equal([a, folder, b], recent.Paths);
        Assert.Equal("2", Bookmark(a).Descendants(s_bookmark + "application").Single().Attribute("count")!.Value);
        Assert.Equal("2026-12-21T09:30:00.000000Z", Bookmark(a).Attribute("added")!.Value);
        Assert.Equal("2026-12-21T09:30:03.000000Z", Bookmark(a).Attribute("modified")!.Value);
    }

    [Fact]
    public void The_list_holds_the_capacity_and_only_documents_still_there()
    {
        var recent = Recent();
        var files = Enumerable.Range(0, 12).Select(i => File($"{i}.note")).ToArray();
        foreach (var file in files)
        {
            recent.Add(file);
            _time.Advance(TimeSpan.FromMinutes(1));
        }
        Assert.Equal(files.Reverse().Take(10), recent.Paths);
        System.IO.File.Delete(files[11]);
        Assert.Equal(files.Reverse().Skip(1).Take(10), recent.Paths);
        // Missing ones aren't added.
        recent.Add(Path.Combine(_xdg.Root, "docs", "gone.note"));
        Assert.Equal(12, XDocument.Load(Xbel).Root!.Elements("bookmark").Count());
        Assert.Throws<ArgumentException>(() => recent.Add("docs/0.note"));
    }

    [Fact]
    public void Other_apps_bookmarks_are_kept_and_clearing_takes_only_the_app_off()
    {
        var shared = File("shared.note");
        var theirs = File("theirs.txt");
        TempXdg.Write(Xbel, $"""
            <?xml version="1.0" encoding="UTF-8"?>
            <xbel version="1.0"
                  xmlns:bookmark="http://www.freedesktop.org/standards/desktop-bookmarks"
                  xmlns:mime="http://www.freedesktop.org/standards/shared-mime-info"
            >
              <bookmark href="{new Uri(theirs).AbsoluteUri}" added="2026-01-01T00:00:00.000000Z" modified="2026-01-01T00:00:00.000000Z" visited="2026-01-01T00:00:00.000000Z">
                <title>Their file</title>
                <info>
                  <metadata owner="http://freedesktop.org">
                    <mime:mime-type type="text/plain"/>
                    <bookmark:groups><bookmark:group>Editors</bookmark:group></bookmark:groups>
                    <bookmark:applications>
                      <bookmark:application name="org.gnome.TextEditor" exec="&apos;gnome-text-editor %u&apos;" modified="2026-01-01T00:00:00.000000Z" count="3"/>
                    </bookmark:applications>
                  </metadata>
                </info>
              </bookmark>
              <bookmark href="{new Uri(shared).AbsoluteUri}" added="2026-01-01T00:00:00.000000Z" modified="2026-01-01T00:00:00.000000Z" visited="2026-01-01T00:00:00.000000Z">
                <info>
                  <metadata owner="http://freedesktop.org">
                    <mime:mime-type type="text/plain"/>
                    <bookmark:applications>
                      <bookmark:application name="org.gnome.TextEditor" exec="&apos;gnome-text-editor %u&apos;" modified="2026-01-01T00:00:00.000000Z" count="1"/>
                    </bookmark:applications>
                  </metadata>
                </info>
              </bookmark>
              <bookmark href="https://example.org/page" added="2026-01-01T00:00:00.000000Z" modified="2026-01-01T00:00:00.000000Z" visited="2026-01-01T00:00:00.000000Z"/>
            </xbel>
            """);
        var recent = Recent();
        Assert.Empty(recent.Paths);
        var mine = File("mine.note");
        recent.Add(shared);
        _time.Advance(TimeSpan.FromSeconds(1));
        recent.Add(mine);
        Assert.Equal([mine, shared], recent.Paths);

        var document = XDocument.Load(Xbel);
        Assert.Equal(4, document.Root!.Elements("bookmark").Count());
        // The shared bookmark has both apps, and keeps its MIME type.
        Assert.Equal(["org.gnome.TextEditor", "org.example.Notes"], Bookmark(shared).Descendants(s_bookmark + "application").Select(app => app.Attribute("name")!.Value));
        Assert.Equal("text/plain", Bookmark(shared).Descendants(s_mime + "mime-type").Single().Attribute("type")!.Value);
        var their = Bookmark(theirs);
        Assert.Equal("Their file", their.Element("title")!.Value);
        Assert.Equal("Editors", their.Descendants(s_bookmark + "group").Single().Value);
        Assert.Equal("'gnome-text-editor %u'", their.Descendants(s_bookmark + "application").Single().Attribute("exec")!.Value);
        // The prefixes stay the file's own.
        var text = System.IO.File.ReadAllText(Xbel);
        Assert.Contains("<bookmark:application name=\"org.example.Notes\"", text, StringComparison.Ordinal);
        Assert.DoesNotContain("p1:", text, StringComparison.Ordinal);

        // Another app's list is its own.
        Assert.Empty(Recent("org.example.Other").Paths);

        recent.Clear();
        Assert.Empty(recent.Paths);
        document = XDocument.Load(Xbel);
        Assert.Equal(3, document.Root!.Elements("bookmark").Count());
        Assert.Equal(["org.gnome.TextEditor"], Bookmark(shared).Descendants(s_bookmark + "application").Select(app => app.Attribute("name")!.Value));
        Assert.Null(document.Root.Elements("bookmark").FirstOrDefault(bookmark => bookmark.Attribute("href")!.Value == new Uri(mine).AbsoluteUri));
        // The bookmark without metadata wasn't given any.
        Assert.Empty(document.Root.Elements("bookmark").Single(bookmark => bookmark.Attribute("href")!.Value.StartsWith("https:", StringComparison.Ordinal)).Elements());
    }

    [Fact]
    public void A_file_that_isnt_a_bookmark_file_is_left_alone()
    {
        var a = File("a.note");
        foreach (var content in (string[])["<xbel><bookmark", "<other/>", "<!DOCTYPE xbel [<!ENTITY e \"x\">]><xbel>&e;</xbel>"])
        {
            TempXdg.Write(Xbel, content);
            var recent = Recent();
            recent.Add(a);
            recent.Clear();
            Assert.Empty(recent.Paths);
            Assert.Equal(content, System.IO.File.ReadAllText(Xbel));
        }
    }

    [Fact]
    public void Recent_files_follow_the_users_privacy_setting()
    {
        var recent = Recent();
        var a = File("a.note");
        _setting = new RecentFilesSetting(false, -1);
        recent.Add(a);
        Assert.False(System.IO.File.Exists(Xbel));

        _setting = new RecentFilesSetting(true, 7);
        recent.Add(a);
        Assert.Equal([a], recent.Paths);
        _time.Advance(TimeSpan.FromDays(8));
        Assert.Empty(recent.Paths);
        _setting = new RecentFilesSetting(true, -1);
        Assert.Equal([a], recent.Paths);
        _setting = new RecentFilesSetting(false, -1);
        Assert.Empty(recent.Paths);
    }

    [Fact]
    public void Shell_quoting_is_GLibs()
    {
        Assert.Equal("'a b'", LinuxRecentDocuments.ShellQuote("a b"));
        Assert.Equal(@"'it'\''s'", LinuxRecentDocuments.ShellQuote("it's"));
        Assert.Equal("2026-12-21T09:30:00.123456Z", LinuxRecentDocuments.Format(new DateTimeOffset(2026, 12, 21, 10, 30, 0, TimeSpan.FromHours(1)).AddTicks(1234567)));
    }
}

/// <summary>A clock that moves only when told.</summary>
internal sealed class ManualTime(DateTimeOffset now) : TimeProvider
{
    private DateTimeOffset _now = now;

    public override DateTimeOffset GetUtcNow() => _now;

    public void Advance(TimeSpan by) => _now += by;
}

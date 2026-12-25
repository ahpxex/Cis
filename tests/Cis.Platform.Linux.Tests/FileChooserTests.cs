using System.Text;
using Cis.Interop.Linux;
using Cis.Interop.Linux.Tests;

namespace Cis.Platform.Linux.Tests;

/// <summary>The file dialogs through the desktop portal's FileChooser (<see cref="PortalFileChooser"/>), against a portal of the tests' own.</summary>
public class FileChooserTests
{
    private static FakePortalInterface Chooser(uint version) => new(PortalInterfaces.FileChooser, version,
        new FakePortalMethod("OpenFile", "ssa{sv}"), new FakePortalMethod("SaveFile", "ssa{sv}"));

    private static KeyValuePair<string, DBusValue> Uris(params string[] uris) => KeyValuePair.Create("uris", DBusValue.StringArray(uris));

    private static string PathOf(DBusValue bytes)
    {
        var span = bytes.AsBytes();
        Assert.Equal(0, span[^1]);
        return Encoding.UTF8.GetString(span[..^1]);
    }

    [Fact]
    public async Task Opening_asks_with_the_kinds_the_folder_and_the_window_and_gives_the_files()
    {
        using var desktop = await DesktopFixture.StartAsync();
        using var portal = await FakeDesktopPortal.StartAsync(desktop.Bus, Chooser(4));
        var host = await desktop.HostAsync();
        var options = new OpenFileOptions
        {
            Title = "Add Books",
            AllowMultiple = true,
            StartFolder = "/home/u/Books",
            FileTypes = [new FileType("EPUB book", ["epub"]), new FileType("Text", ["txt", "md"])],
        };
        var files = desktop.Ui.Run(() => PortalFileChooser.OpenFilesAsync(host, "wayland:abc", options, CancellationToken.None));
        var call = await portal.NextCallAsync();
        Assert.Equal("OpenFile", call.Method);
        Assert.Equal("wayland:abc", call.Arguments[0].AsString());
        Assert.Equal("Add Books", call.Arguments[1].AsString());
        Assert.NotEmpty(call.Token);
        Assert.True(call.Options["modal"].AsBoolean());
        Assert.True(call.Options["multiple"].AsBoolean());
        Assert.Equal("/home/u/Books", PathOf(call.Options["current_folder"]));
        var filters = call.Options["filters"];
        Assert.Equal(2, filters.Count);
        Assert.Equal("EPUB book", filters[0][0].AsString());
        Assert.Equal(0u, filters[0][1][0][0].AsUInt32());
        Assert.Equal("*.[eE][pP][uU][bB]", filters[0][1][0][1].AsString());
        Assert.Equal("*.[tT][xX][tT]", filters[1][1][0][1].AsString());
        Assert.Equal("*.[mM][dD]", filters[1][1][1][1].AsString());
        Assert.Equal("EPUB book", call.Options["current_filter"][0].AsString());

        // A URI not of a file on this computer is left out, said in the log.
        portal.Respond(call, 0, Uris("file:///home/u/Books/A%20Tale.epub", "sftp://host/b.epub", "file:///home/u/c.txt"));
        var picked = await files;
        Assert.Equal(["/home/u/Books/A Tale.epub", "/home/u/c.txt"], picked.Select(f => f.Path));
        Assert.Equal("A Tale.epub", picked[0].Name);
        Assert.Contains(desktop.Logged, l => l.Exception.Message.Contains("sftp://host/b.epub", StringComparison.Ordinal));
    }

    [Fact]
    public async Task An_older_portal_isnt_given_a_start_folder_to_open_in_and_one_file_is_one()
    {
        using var desktop = await DesktopFixture.StartAsync();
        using var portal = await FakeDesktopPortal.StartAsync(desktop.Bus, Chooser(3));
        var host = await desktop.HostAsync();
        var files = desktop.Ui.Run(() => PortalFileChooser.OpenFilesAsync(host, "", new OpenFileOptions { StartFolder = "/tmp" }, CancellationToken.None));
        var call = await portal.NextCallAsync();
        Assert.False(call.Options.ContainsKey("current_folder"));
        Assert.False(call.Options.ContainsKey("filters"));
        Assert.False(call.Options["multiple"].AsBoolean());
        Assert.Equal("", call.Arguments[1].AsString());
        // A portal that gives several anyway: the first.
        portal.Respond(call, 0, Uris("file:///a", "file:///b"));
        Assert.Equal(["/a"], (await files).Select(f => f.Path));
    }

    [Fact]
    public async Task Cancelled_or_ended_is_none_and_a_closed_window_closes_the_dialog()
    {
        using var desktop = await DesktopFixture.StartAsync();
        using var portal = await FakeDesktopPortal.StartAsync(desktop.Bus, Chooser(4));
        var host = await desktop.HostAsync();

        var cancelled = desktop.Ui.Run(() => PortalFileChooser.OpenFilesAsync(host, "", new OpenFileOptions(), CancellationToken.None));
        portal.Respond(await portal.NextCallAsync(), 1);
        Assert.Empty(await cancelled);

        var ended = desktop.Ui.Run(() => PortalFileChooser.OpenFoldersAsync(host, "", new OpenFolderOptions(), CancellationToken.None));
        portal.Respond(await portal.NextCallAsync(), 2);
        Assert.Empty(await ended);
        Assert.Contains(desktop.Logged, l => l.What.Contains("ended without an answer", StringComparison.Ordinal));

        using var closing = new CancellationTokenSource();
        var closed = desktop.Ui.Run(() => PortalFileChooser.SaveFileAsync(host, "", new SaveFileOptions(), closing.Token));
        var call = await portal.NextCallAsync();
        await closing.CancelAsync();
        Assert.Null(await closed);
        await Waits.RoundTripAsync(desktop.App, portal.Connection);
        Assert.True(portal.WasClosed(call));
    }

    [Fact]
    public async Task A_folder_is_asked_for_as_a_directory()
    {
        using var desktop = await DesktopFixture.StartAsync();
        using var portal = await FakeDesktopPortal.StartAsync(desktop.Bus, Chooser(4));
        var host = await desktop.HostAsync();
        var folder = desktop.Ui.Run(() => PortalFileChooser.OpenFoldersAsync(host, "", new OpenFolderOptions { Title = "Add a Folder", StartFolder = "/srv" }, CancellationToken.None));
        var call = await portal.NextCallAsync();
        Assert.Equal("OpenFile", call.Method);
        Assert.True(call.Options["directory"].AsBoolean());
        Assert.Equal("/srv", PathOf(call.Options["current_folder"]));
        Assert.False(call.Options["multiple"].AsBoolean());
        Assert.False(call.Options.ContainsKey("accept_label"));
        portal.Respond(call, 0, Uris("file:///srv/books/"));
        var picked = Assert.Single(await folder);
        Assert.Equal("/srv/books", picked.Path);
        Assert.Equal("books", picked.Name);
    }

    [Fact]
    public async Task Several_folders_and_the_accept_buttons_text_are_asked_for_and_a_message_is_the_title_there_is_none_of()
    {
        using var desktop = await DesktopFixture.StartAsync();
        using var portal = await FakeDesktopPortal.StartAsync(desktop.Bus, Chooser(4));
        var host = await desktop.HostAsync();
        var options = new OpenFolderOptions { Message = "Books in them are added.", AcceptLabel = "Add_All", AllowMultiple = true };
        var folders = desktop.Ui.Run(() => PortalFileChooser.OpenFoldersAsync(host, "", options, CancellationToken.None));
        var call = await portal.NextCallAsync();
        Assert.Equal("Books in them are added.", call.Arguments[1].AsString());
        Assert.True(call.Options["multiple"].AsBoolean());
        // The underscore is the label's own, not an access key's mark.
        Assert.Equal("Add__All", call.Options["accept_label"].AsString());
        portal.Respond(call, 0, Uris("file:///srv/books/", "file:///srv/papers"));
        Assert.Equal(["/srv/books", "/srv/papers"], (await folders).Select(f => f.Path));
    }

    [Fact]
    public async Task Saving_gives_the_name_the_chosen_kinds_extension_and_asks_again_about_a_file_there_under_it()
    {
        using var desktop = await DesktopFixture.StartAsync();
        using var portal = await FakeDesktopPortal.StartAsync(desktop.Bus, Chooser(4));
        var host = await desktop.HostAsync();
        var folder = Directory.CreateTempSubdirectory("cis-save-").FullName;
        try
        {
            var options = new SaveFileOptions
            {
                Title = "Export",
                SuggestedName = "Reminders.json",
                StartFolder = folder,
                FileTypes = [new FileType("JSON", ["json"]), new FileType("Text", ["txt"])],
            };

            // The user's name has an extension of the kinds: as it is.
            var kept = desktop.Ui.Run(() => PortalFileChooser.SaveFileAsync(host, "", options, CancellationToken.None));
            var call = await portal.NextCallAsync();
            Assert.Equal("SaveFile", call.Method);
            Assert.Equal("Reminders.json", call.Options["current_name"].AsString());
            Assert.Equal(folder, PathOf(call.Options["current_folder"]));
            portal.Respond(call, 0, Uris(new Uri(Path.Join(folder, "R.TXT")).AbsoluteUri));
            Assert.Equal(Path.Join(folder, "R.TXT"), (await kept)!.Path);

            // None of them: the kind chosen in the dialog gives it.
            var named = desktop.Ui.Run(() => PortalFileChooser.SaveFileAsync(host, "", options, CancellationToken.None));
            call = await portal.NextCallAsync();
            portal.Respond(call, 0, Uris(new Uri(Path.Join(folder, "Notes")).AbsoluteUri),
                KeyValuePair.Create("current_filter", PortalFileChooser.Filter(options.FileTypes[1])));
            Assert.Equal(Path.Join(folder, "Notes.txt"), (await named)!.Path);

            // A file there under the full name: the dialog again, with it, and what the user says then.
            File.WriteAllText(Path.Join(folder, "Old.json"), "{}");
            var asked = desktop.Ui.Run(() => PortalFileChooser.SaveFileAsync(host, "", options, CancellationToken.None));
            call = await portal.NextCallAsync();
            portal.Respond(call, 0, Uris(new Uri(Path.Join(folder, "Old")).AbsoluteUri));
            var again = await portal.NextCallAsync();
            Assert.Equal(Path.Join(folder, "Old.json"), PathOf(again.Options["current_file"]));
            Assert.False(again.Options.ContainsKey("current_name"));
            portal.Respond(again, 0, Uris(new Uri(Path.Join(folder, "Old.json")).AbsoluteUri));
            Assert.Equal(Path.Join(folder, "Old.json"), (await asked)!.Path);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public async Task Without_the_portals_file_chooser_the_dialog_fails_saying_so()
    {
        using var desktop = await DesktopFixture.StartAsync();
        var host = await desktop.HostAsync();
        var failure = await Assert.ThrowsAsync<NotSupportedException>(() =>
            desktop.Ui.Run(() => PortalFileChooser.OpenFilesAsync(host, "", new OpenFileOptions(), CancellationToken.None)));
        Assert.Contains("file chooser", failure.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("epub", "[eE][pP][uU][bB]")]
    [InlineData("tar-gz", "[tT][aA][rR]-[gG][zZ]")]
    [InlineData("a*b?[c]", "[aA][*][bB][?][[][cC][]]")]
    [InlineData("7z", "7[zZ]")]
    public void An_extension_is_matched_in_any_case(string extension, string glob) => Assert.Equal(glob, PortalFileChooser.CaselessGlob(extension));
}

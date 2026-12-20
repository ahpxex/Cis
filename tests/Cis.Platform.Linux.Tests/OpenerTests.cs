using Cis.Interop.Linux;
using Cis.Interop.Linux.Tests;

namespace Cis.Platform.Linux.Tests;

/// <summary>
/// Opening URLs and files and showing files (<see cref="DesktopOpener"/>) through an xdg-open, a portal and a file
/// manager of the tests' own, and which apps open what (<see cref="LinuxMimeApps.DefaultFor"/>) from desktop entries of their own.
/// </summary>
public sealed class OpenerTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("cis-open-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private static FakePortalInterface OpenUri(uint version) => new(PortalInterfaces.OpenUri, version,
        new FakePortalMethod("OpenURI", "ssa{sv}"), new FakePortalMethod("OpenFile", "sha{sv}"), new FakePortalMethod("OpenDirectory", "sha{sv}"));

    /// <summary>The XDG folders of the test's own, the user's and the system's, under its folder.</summary>
    private XdgDirectories Dirs()
    {
        var variables = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["XDG_DATA_HOME"] = Path.Join(_root, "user"),
            ["XDG_DATA_DIRS"] = Path.Join(_root, "system"),
            ["XDG_CONFIG_HOME"] = Path.Join(_root, "config"),
            ["XDG_CONFIG_DIRS"] = Path.Join(_root, "etc"),
        };
        return new XdgDirectories(variables.GetValueOrDefault, Path.Join(_root, "home"));
    }

    /// <summary>The system's applications holding a browser for https and nothing for gopher.</summary>
    private XdgDirectories Entries()
    {
        var dirs = Dirs();
        var applications = Directory.CreateDirectory(Path.Join(dirs.DataDirs[0], "applications")).FullName;
        File.WriteAllText(Path.Join(applications, "browser.desktop"), "[Desktop Entry]\nType=Application\nName=Browser\nExec=browser %u\nMimeType=x-scheme-handler/https;x-scheme-handler/http;\n");
        return dirs;
    }

    /// <summary>A program at <paramref name="name"/> in the test's folder, executable or not.</summary>
    private string Program(string name, bool executable)
    {
        var path = Item(name);
        if (executable) File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return path;
    }

    private string Item(string name)
    {
        var path = Path.Join(_root, name);
        File.WriteAllText(path, "x");
        return path;
    }

    /// <summary>A stand-in for xdg-open that writes down what it was handed and the token in its environment, one line each.</summary>
    private string FakeXdgOpen(out string log)
    {
        log = Path.Join(_root, "xdg-open.log");
        var script = Path.Join(_root, "xdg-open");
        File.WriteAllText(script, $"#!/bin/sh\nprintf '%s %s\\n' \"$1\" \"$XDG_ACTIVATION_TOKEN\" >> '{log}'\n");
        File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return script;
    }

    /// <summary>The lines the stand-in wrote, once there are <paramref name="count"/>, in order.</summary>
    private static async Task<string[]> LinesAsync(string log, int count)
    {
        var deadline = DateTime.UtcNow + Waits.Timeout;
        while ((!File.Exists(log) || File.ReadAllLines(log).Length < count) && DateTime.UtcNow < deadline)
            await Task.Delay(20, TestContext.Current.CancellationToken);
        return File.Exists(log) ? [.. File.ReadAllLines(log).Order(StringComparer.Ordinal)] : [];
    }

    [Fact]
    public async Task Outside_a_sandbox_a_url_goes_to_xdg_open_with_the_token_and_one_no_app_opens_is_refused()
    {
        using var desktop = await DesktopFixture.StartAsync();
        using var portal = await FakeDesktopPortal.StartAsync(desktop.Bus, OpenUri(4));
        desktop.Token = "token-1";
        var xdgOpen = FakeXdgOpen(out var log);
        var opener = new DesktopOpener(await desktop.HostAsync(), Entries()) { XdgOpen = () => xdgOpen };
        Assert.True(await desktop.Ui.Run(() => opener.OpenUrl(new Uri("HTTPS://example.com/a b"))));
        Assert.Equal(["https://example.com/a%20b token-1"], await LinesAsync(log, 1));

        // No app opens gopher: false, and it goes nowhere.
        Assert.False(await desktop.Ui.Run(() => opener.OpenUrl(new Uri("gopher://example.com/"))));
        Assert.Throws<ArgumentException>(() => opener.OpenUrl(new Uri("relative", UriKind.Relative)));
        await Waits.RoundTripAsync(desktop.App, portal.Connection);
        Assert.Empty(portal.Calls);
        Assert.Single(File.ReadAllLines(log));
    }

    [Fact]
    public async Task Without_xdg_open_a_url_goes_to_the_portal_with_the_window_and_the_token()
    {
        using var desktop = await DesktopFixture.StartAsync();
        using var portal = await FakeDesktopPortal.StartAsync(desktop.Bus, OpenUri(4));
        desktop.Token = "token-1";
        var opener = new DesktopOpener(await desktop.HostAsync(), Entries()) { XdgOpen = () => null };
        Assert.True(await desktop.Ui.Run(() => opener.OpenUrl(new Uri("HTTPS://example.com/a b"))));
        var call = await portal.NextCallAsync();
        Assert.Equal("OpenURI", call.Method);
        Assert.Equal("wayland:test-window", call.Arguments[0].AsString());
        Assert.Equal("https://example.com/a%20b", call.Arguments[1].AsString());
        Assert.False(call.Options["writable"].AsBoolean());
        Assert.False(call.Options["ask"].AsBoolean());
        Assert.Equal("token-1", call.Options["activation_token"].AsString());
        portal.Respond(call, 0);
        Assert.False(await desktop.Ui.Run(() => opener.OpenUrl(new Uri("gopher://example.com/"))));
        await Waits.RoundTripAsync(desktop.App, portal.Connection);
        Assert.Single(portal.Calls);
    }

    [Fact]
    public async Task In_a_sandbox_the_url_goes_to_the_portal_unchecked_and_an_older_portal_gets_no_token()
    {
        using var desktop = await DesktopFixture.StartAsync();
        using var portal = await FakeDesktopPortal.StartAsync(desktop.Bus, OpenUri(3));
        desktop.Token = "token-1";
        var xdgOpen = FakeXdgOpen(out var log);
        var opener = new DesktopOpener(await desktop.HostAsync(sandboxed: true), Entries()) { XdgOpen = () => xdgOpen };
        Assert.True(await desktop.Ui.Run(() => opener.OpenUrl(new Uri("gopher://example.com/"))));
        var call = await portal.NextCallAsync();
        Assert.Equal("gopher://example.com/", call.Arguments[1].AsString());
        Assert.False(call.Options.ContainsKey("activation_token"));
        Assert.False(File.Exists(log));
    }

    [Fact]
    public async Task In_a_sandbox_a_file_goes_to_the_portal_as_a_descriptor_of_it_and_one_not_there_is_refused()
    {
        using var desktop = await DesktopFixture.StartAsync();
        using var portal = await FakeDesktopPortal.StartAsync(desktop.Bus, OpenUri(4));
        var opener = new DesktopOpener(await desktop.HostAsync(sandboxed: true), Entries()) { XdgOpen = () => null };
        var file = Item("a file.txt");
        Assert.True(await desktop.Ui.Run(() => opener.OpenUrl(new Uri(file))));
        var call = await portal.NextCallAsync();
        Assert.Equal("OpenFile", call.Method);
        using (var handle = call.Arguments[1].AsUnixFd())
        {
            // The descriptor names the file (O_PATH): /proc says which.
            Assert.Equal(file, new FileInfo($"/proc/self/fd/{handle.DangerousGetHandle()}").LinkTarget);
        }
        portal.Respond(call, 0);
        Assert.False(await desktop.Ui.Run(() => opener.OpenFile(Path.Join(_root, "missing"))));
        Assert.False(await desktop.Ui.Run(() => opener.OpenFile("relative/path")));
    }

    [Fact]
    public async Task A_file_is_shown_by_the_file_manager_outside_a_sandbox_and_by_the_portal_in_one()
    {
        using var desktop = await DesktopFixture.StartAsync();
        using var portal = await FakeDesktopPortal.StartAsync(desktop.Bus, OpenUri(4));
        using var manager = await FakeService.StartAsync(desktop.Bus, FreedesktopNames.FileManager, FreedesktopNames.FileManagerPath,
            new DBusInterfaceInfo(FreedesktopNames.FileManager, [new DBusMethodInfo("ShowItems", [new("uris", "as"), new("startup_id", "s")])]));
        desktop.Token = "token-2";
        var file = Item("shown file.txt");

        var opener = new DesktopOpener(await desktop.HostAsync(), Entries()) { XdgOpen = () => null };
        Assert.True(await desktop.Ui.Run(() => opener.RevealFile(file)));
        var (member, arguments) = manager.NextCall();
        Assert.Equal("ShowItems", member);
        Assert.Equal(new Uri(file).AbsoluteUri, arguments[0][0].AsString());
        Assert.Equal("token-2", arguments[1].AsString());

        var sandboxed = new DesktopOpener(await desktop.HostAsync(sandboxed: true), Entries()) { XdgOpen = () => null };
        Assert.True(await desktop.Ui.Run(() => sandboxed.RevealFile(file)));
        var call = await portal.NextCallAsync();
        Assert.Equal("OpenDirectory", call.Method);
        Assert.False(call.Options.ContainsKey("ask"));
        call.Arguments[1].AsUnixFd().Dispose();
        portal.Respond(call, 0);
        Assert.False(await desktop.Ui.Run(() => opener.RevealFile(Path.Join(_root, "missing"))));
    }

    [Fact]
    public async Task Outside_a_sandbox_xdg_open_opens_files_and_folders_and_without_it_or_the_portal_nothing_does()
    {
        using var desktop = await DesktopFixture.StartAsync();
        var host = await desktop.HostAsync();
        var file = Item("opened.txt");
        var none = new DesktopOpener(host, Entries()) { XdgOpen = () => null };
        Assert.False(await desktop.Ui.Run(() => none.OpenFile(file)));
        Assert.False(await desktop.Ui.Run(() => none.OpenUrl(new Uri("https://example.com/"))));
        Assert.False(await desktop.Ui.Run(() => none.RevealFile(file)));

        desktop.Token = "token-3";
        var xdgOpen = FakeXdgOpen(out var log);
        var opener = new DesktopOpener(host, Entries()) { XdgOpen = () => xdgOpen };
        Assert.True(await desktop.Ui.Run(() => opener.OpenFile(file)));
        // Without a file manager the folder that holds it opens.
        Assert.True(await desktop.Ui.Run(() => opener.RevealFile(file)));
        Assert.Equal([$"{_root} token-3", $"{file} token-3"], await LinesAsync(log, 2));
    }

    [Fact]
    public void Which_apps_open_what_follows_the_entries_and_the_associations()
    {
        var dirs = Dirs();
        var user = Directory.CreateDirectory(Path.Join(dirs.DataHome, "applications")).FullName;
        var system = Directory.CreateDirectory(Path.Join(dirs.DataDirs[0], "applications")).FullName;
        Directory.CreateDirectory(Path.Join(system, "kde"));
        File.WriteAllText(Path.Join(system, "mail.desktop"), "[Desktop Entry]\nName=Mail\nExec=mail\nMimeType=x-scheme-handler/mailto;\n");
        File.WriteAllText(Path.Join(system, "kde", "news.desktop"), "[Desktop Entry]\nName=News\nExec=news\nMimeType=x-scheme-handler/news;\n");
        File.WriteAllText(Path.Join(system, "irc.desktop"), "[Desktop Entry]\nName=IRC\nExec=irc\nTryExec=/nonexistent/irc\nMimeType=x-scheme-handler/irc;\n");
        // TryExec names a program: one that is there but can't be run isn't installed.
        File.WriteAllText(Path.Join(system, "telnet.desktop"), $"[Desktop Entry]\nName=Telnet\nExec=telnet\nTryExec={Program("telnet", executable: false)}\nMimeType=x-scheme-handler/telnet;\n");
        File.WriteAllText(Path.Join(system, "ssh.desktop"), $"[Desktop Entry]\nName=SSH\nExec=ssh\nTryExec={Program("ssh", executable: true)}\nMimeType=x-scheme-handler/ssh;\n");
        File.WriteAllText(Path.Join(system, "ftp.desktop"), "[Desktop Entry]\nName=FTP\nExec=ftp\nMimeType=x-scheme-handler/ftp;\n");
        File.WriteAllText(Path.Join(system, "maps.desktop"), "[Desktop Entry]\nName=Maps\nExec=maps\n");
        File.WriteAllText(Path.Join(system, "actions.desktop"), "[Desktop Entry]\nName=A\nExec=a\n\n[Desktop Action x]\nMimeType=x-scheme-handler/action;\n");
        // MIME types are matched whatever their case.
        File.WriteAllText(Path.Join(system, "wiki.desktop"), "[Desktop Entry]\nName=Wiki\nExec=wiki\nMimeType=X-Scheme-Handler/Wiki;\n");
        // The user's own entry of the same id hides the system's: FTP deleted.
        File.WriteAllText(Path.Join(user, "ftp.desktop"), "[Desktop Entry]\nName=FTP\nHidden=true\n");
        // A missing list file, as most of those looked at are, and the user's list.
        Directory.CreateDirectory(dirs.ConfigHome);
        File.WriteAllText(Path.Join(dirs.ConfigHome, "mimeapps.list"),
            "[Removed Associations]\nx-scheme-handler/mailto=mail.desktop;\n\n[Added Associations]\nX-Scheme-Handler/GEO=maps.desktop;\n");
        string? Handler(string scheme) => LinuxMimeApps.DefaultFor(LinuxMimeApps.SchemeType(scheme), dirs);
        Assert.Null(Handler("mailto"));
        Assert.Equal("kde-news.desktop", Handler("NEWS"));
        Assert.Null(Handler("irc"));
        Assert.Null(Handler("telnet"));
        Assert.Equal("ssh.desktop", Handler("ssh"));
        Assert.Null(Handler("ftp"));
        Assert.Equal("maps.desktop", Handler("geo"));
        Assert.Equal("wiki.desktop", Handler("wiki"));
        Assert.Null(Handler("action"));
        Assert.Null(Handler("gopher"));

        // The user's entry of an id hides the system's whatever it lists: the system's news entry no longer counts, nor
        // does a cache of the system's folder listing it.
        File.WriteAllText(Path.Join(user, "kde-news.desktop"), "[Desktop Entry]\nName=Not News\nExec=other\n");
        Assert.Null(Handler("news"));
        File.WriteAllText(Path.Join(system, "mimeinfo.cache"), "[MIME Cache]\nx-scheme-handler/news=kde-news.desktop;\nx-scheme-handler/ssh=ssh.desktop;\n");
        Assert.Null(Handler("news"));
        Assert.Equal("ssh.desktop", Handler("ssh"));
        // Deleting the program its TryExec names leaves it out, cache or none.
        File.Delete(Path.Join(_root, "ssh"));
        Assert.Null(Handler("ssh"));
    }
}

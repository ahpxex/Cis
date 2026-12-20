using System.Diagnostics;
using System.Text.Json;
using Cis.Interop.Linux;
using Cis.Interop.Linux.Tests;

namespace Cis.Platform.Linux.Tests;

/// <summary>
/// The desktop services against the real ones (xdg-desktop-portal with its GTK and wlroots backends, gnome-keyring,
/// systemd-logind), run only when <c>CIS_REAL_DESKTOP=1</c>: in a session of their own, never the user's.
/// </summary>
/// <remarks>
/// <para>
/// Run them inside <c>dbus-run-session</c> with <c>HOME</c>, <c>XDG_DATA_HOME</c>, <c>XDG_CONFIG_HOME</c>,
/// <c>XDG_CACHE_HOME</c> and <c>XDG_RUNTIME_DIR</c> pointing at a temporary folder (so that the portal, which the bus
/// starts, and the keyring keep their files there), <c>XDG_CURRENT_DESKTOP=sway</c>, a headless sway of their own
/// (<c>WAYLAND_DISPLAY</c> and <c>SWAYSOCK</c> its), and gnome-keyring started with a password of the run's own
/// (<c>gnome-keyring-daemon --unlock --components=secrets</c>, the password on its input), which makes and unlocks its
/// login keyring without a prompt.
/// </para>
/// <para>
/// The dialogs are seen to come up (a window in sway's tree) and closed by the app, as a window closing closes them;
/// nothing waits on a person. What each service did is written to the test's output.
/// </para>
/// </remarks>
public sealed class RealDesktopTests
{
    private static void RequireRealDesktop()
    {
        if (Environment.GetEnvironmentVariable("CIS_REAL_DESKTOP") != "1")
            Assert.Skip("Runs against the real desktop services in a session of its own: set CIS_REAL_DESKTOP=1 (see the class's remarks).");
        // Never the user's: the session's home is a temporary one.
        var home = Environment.GetEnvironmentVariable("HOME") ?? "";
        Assert.True(home.StartsWith(Path.GetTempPath(), StringComparison.Ordinal) || home.StartsWith("/tmp/", StringComparison.Ordinal), $"HOME ({home}) isn't a temporary folder: the real desktop tests run only in a session of their own.");
    }

    /// <summary>Writes <paramref name="line"/> to the test's output, and to <c>real-desktop.log</c> in the session's (temporary) home.</summary>
    private static void Say(string line)
    {
        TestContext.Current.TestOutputHelper?.WriteLine(line);
        if (Environment.GetEnvironmentVariable("HOME") is { Length: > 0 } home)
            File.AppendAllText(Path.Join(home, "real-desktop.log"), $"[{TestContext.Current.Test?.TestDisplayName}] {line}\n");
    }

    private sealed class RealDesktop : IDisposable
    {
        public UiThread Ui { get; } = new();

        public DBusConnection Bus { get; private set; } = null!;

        public DesktopServices Services { get; private set; } = null!;

        public List<(string What, Exception Exception)> Logged { get; } = [];

        public List<(NotificationResponse Response, string? Token)> Responses { get; } = [];

        public static async Task<RealDesktop> StartAsync()
        {
            var desktop = new RealDesktop();
            desktop.Bus = await DBusConnection.ConnectSessionBusAsync(new DBusConnectionOptions { Context = desktop.Ui.Context }).Within();
            desktop.Services = await desktop.Ui.Run(() => DesktopServices.ProbeAsync(desktop.Bus, desktop.Log));
            return desktop;
        }

        public DesktopHost Host(bool sandboxed) => new()
        {
            Dispatcher = Ui.Dispatcher,
            SessionBus = () => Bus,
            Services = () => Task.FromResult(Services),
            IsSandboxed = sandboxed,
            Logger = Log,
            NotificationResponded = (response, token) =>
            {
                lock (Responses) Responses.Add((response, token));
            },
            ActivationToken = () => Task.FromResult<string?>(null),
            ActiveParentWindow = () => Task.FromResult(""),
        };

        private void Log(string what, Exception e)
        {
            lock (Logged) Logged.Add((what, e));
            Say($"logged: {what}: {e.Message}");
        }

        public void Dispose()
        {
            Bus.Dispose();
            Ui.Dispose();
            Ui.ThrowIfFailed();
        }
    }

    /// <summary>The titles of the windows in sway's tree now.</summary>
    private static List<string> Windows()
    {
        var start = new ProcessStartInfo("swaymsg", ["-r", "-t", "get_tree"]) { RedirectStandardOutput = true };
        using var process = Process.Start(start)!;
        var json = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        var titles = new List<string>();
        Collect(JsonDocument.Parse(json).RootElement, titles);
        return titles;

        static void Collect(JsonElement node, List<string> titles)
        {
            if (node.TryGetProperty("pid", out _) && node.TryGetProperty("name", out var name) && name.ValueKind == JsonValueKind.String)
                titles.Add(name.GetString()!);
            foreach (var key in new[] { "nodes", "floating_nodes" })
            {
                if (!node.TryGetProperty(key, out var children)) continue;
                foreach (var child in children.EnumerateArray()) Collect(child, titles);
            }
        }
    }

    private static async Task<List<string>> WaitForWindowAsync(Func<string, bool> match)
    {
        var deadline = DateTime.UtcNow + Waits.Timeout * 2;
        while (true)
        {
            var titles = Windows();
            if (titles.Any(match)) return titles;
            if (DateTime.UtcNow > deadline) throw new TimeoutException("No such window came up; there are: " + string.Join(", ", titles));
            await Task.Delay(100, TestContext.Current.CancellationToken);
        }
    }

    [Fact]
    public async Task What_the_session_offers()
    {
        RequireRealDesktop();
        using var desktop = await RealDesktop.StartAsync();
        Say($"services: {desktop.Services}");
        Assert.NotNull(desktop.Services.FileChooser);
        Assert.NotNull(desktop.Services.OpenUri);
    }

    [Fact]
    public async Task The_file_dialogs_come_up_and_close_with_the_app()
    {
        RequireRealDesktop();
        using var desktop = await RealDesktop.StartAsync();
        var host = desktop.Host(sandboxed: false);

        using (var closing = new CancellationTokenSource())
        {
            var open = desktop.Ui.Run(() => PortalFileChooser.OpenFilesAsync(host, "", new OpenFileOptions
            {
                Title = "Open Cis Test Files",
                AllowMultiple = true,
                FileTypes = [new FileType("Books", ["epub"])],
                StartFolder = Path.GetTempPath(),
            }, closing.Token));
            Say("open: " + string.Join(", ", await WaitForWindowAsync(t => t.Contains("Open Cis Test Files", StringComparison.Ordinal))));
            await closing.CancelAsync();
            Assert.Empty(await open.Within());
        }
        await WaitForGoneAsync("Open Cis Test Files");

        using (var closing = new CancellationTokenSource())
        {
            var save = desktop.Ui.Run(() => PortalFileChooser.SaveFileAsync(host, "", new SaveFileOptions { Title = "Save Cis Test File", SuggestedName = "notes.txt" }, closing.Token));
            Say("save: " + string.Join(", ", await WaitForWindowAsync(t => t.Contains("Save Cis Test File", StringComparison.Ordinal))));
            await closing.CancelAsync();
            Assert.Null(await save.Within());
        }
        await WaitForGoneAsync("Save Cis Test File");

        using (var closing = new CancellationTokenSource())
        {
            var folder = desktop.Ui.Run(() => PortalFileChooser.OpenFolderAsync(host, "", new OpenFolderOptions { Title = "Choose Cis Test Folder" }, closing.Token));
            Say("folder: " + string.Join(", ", await WaitForWindowAsync(t => t.Contains("Choose Cis Test Folder", StringComparison.Ordinal))));
            await closing.CancelAsync();
            Assert.Null(await folder.Within());
        }
        await WaitForGoneAsync("Choose Cis Test Folder");
    }

    private static async Task WaitForGoneAsync(string title)
    {
        var deadline = DateTime.UtcNow + Waits.Timeout;
        while (Windows().Any(t => t.Contains(title, StringComparison.Ordinal)))
        {
            if (DateTime.UtcNow > deadline) throw new TimeoutException($"The dialog \"{title}\" stayed up after the app closed it.");
            await Task.Delay(100, TestContext.Current.CancellationToken);
        }
    }

    [Fact]
    public async Task The_print_dialog_comes_up_and_closes_with_the_app()
    {
        RequireRealDesktop();
        using var desktop = await RealDesktop.StartAsync();
        var host = desktop.Host(sandboxed: false);
        using var closing = new CancellationTokenSource();
        var document = "%PDF-1.4\n%%EOF\n"u8.ToArray();
        var printing = desktop.Ui.Run(() => PortalPrint.PrintAsync(host, "", new PrintRequest { Document = document }, "Cis Test Print", closing.Token));
        Say("print: " + string.Join(", ", await WaitForWindowAsync(t => t.Contains("Print", StringComparison.Ordinal))));
        await closing.CancelAsync();
        var result = await printing.Within();
        Say($"print result: {result}");
        Assert.Equal(PrintOutcome.Cancelled, result.Outcome);
    }

    [Fact]
    public async Task A_url_opens_in_the_app_the_desktop_has_for_its_scheme()
    {
        RequireRealDesktop();
        var data = Environment.GetEnvironmentVariable("XDG_DATA_HOME")!;
        var config = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME")!;
        var applications = Directory.CreateDirectory(Path.Join(data, "applications")).FullName;
        var opened = Path.Join(data, "opened.txt");
        File.Delete(opened);
        var handler = Path.Join(data, "cis-test-handler.sh");
        File.WriteAllText(handler, $"#!/bin/sh\nprintf '%s\\n' \"$@\" > '{opened}'\n");
        File.SetUnixFileMode(handler, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        File.WriteAllText(Path.Join(applications, "cis-test-handler.desktop"),
            $"[Desktop Entry]\nType=Application\nName=Cis Test Handler\nExec={handler} %u\nMimeType=x-scheme-handler/cis-test;\nNoDisplay=true\n");
        Directory.CreateDirectory(config);
        File.WriteAllText(Path.Join(config, "mimeapps.list"), "[Default Applications]\nx-scheme-handler/cis-test=cis-test-handler.desktop\n");

        using var desktop = await RealDesktop.StartAsync();
        var opener = new DesktopOpener(desktop.Host(sandboxed: false), DesktopEntries.ForUser(XdgDirectories.Current));
        Assert.True(await desktop.Ui.Run(() => opener.OpenUrl(new Uri("cis-test://open/this?x=1"))));
        var deadline = DateTime.UtcNow + Waits.Timeout * 2;
        while (!File.Exists(opened) || new FileInfo(opened).Length == 0)
        {
            Assert.True(DateTime.UtcNow < deadline, "The handler wasn't run.");
            await Task.Delay(100, TestContext.Current.CancellationToken);
        }
        Say("handler ran with: " + File.ReadAllText(opened).Trim());
        Assert.Equal("cis-test://open/this?x=1", File.ReadAllText(opened).Trim());
        Assert.False(await desktop.Ui.Run(() => opener.OpenUrl(new Uri("cis-nothing://here"))));
    }

    [Fact]
    public async Task Trashing_through_the_portal_and_directly_puts_the_file_in_the_homes_trash()
    {
        RequireRealDesktop();
        var data = Environment.GetEnvironmentVariable("XDG_DATA_HOME")!;
        using var desktop = await RealDesktop.StartAsync();
        var home = Environment.GetEnvironmentVariable("HOME")!;
        var viaPortal = Path.Join(home, "via-portal.txt");
        File.WriteAllText(viaPortal, "portal");
        var where = await desktop.Ui.Run(() => LinuxPlatform.TrashWithPortalAsync(desktop.Bus, viaPortal));
        Assert.False(File.Exists(viaPortal));
        // The portal names the item as it likes (via-portal.0.txt from GLib): its .trashinfo says where it was.
        var info = Directory.GetFiles(Path.Join(data, "Trash", "info"), "*.trashinfo")
            .Single(f => File.ReadAllLines(f).Contains("Path=" + Uri.EscapeDataString(viaPortal).Replace("%2F", "/", StringComparison.Ordinal)));
        var portalName = Path.GetFileNameWithoutExtension(info);
        Say($"portal trashed it (where: {where ?? "not said"}) as {portalName}, from {Path.GetFileName(info)}");
        Assert.Equal("portal", File.ReadAllText(Path.Join(data, "Trash", "files", portalName)));

        var direct = Path.Join(home, "direct.txt");
        File.WriteAllText(direct, "direct");
        var trashed = FreedesktopTrash.Trash(direct, FreedesktopTrash.HomeTrash, DateTime.Now);
        Say($"trashed directly to {trashed}");
        Assert.Equal(Path.Join(data, "Trash", "files", "direct.txt"), trashed);
        // The portal wrote its own item, the desktop's reference (without gvfs, gio can't list the trash): ours is laid
        // out as its is.
        var theirs = File.ReadAllLines(info);
        var ours = File.ReadAllLines(Path.Join(data, "Trash", "info", "direct.txt.trashinfo"));
        Say("the portal's: " + string.Join(" | ", theirs) + "; ours: " + string.Join(" | ", ours));
        Assert.Equal(theirs.Length, ours.Length);
        Assert.Equal(theirs[0], ours[0]);
        Assert.Equal("Path=" + direct, ours[1]);
        Assert.Matches(@"^DeletionDate=\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d$", theirs[2]);
        Assert.Matches(@"^DeletionDate=\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d$", ours[2]);
    }

    [Fact]
    public async Task Notifications_and_keeping_awake_say_what_the_desktop_did()
    {
        RequireRealDesktop();
        using var desktop = await RealDesktop.StartAsync();
        foreach (var sandboxed in new[] { false, true })
        {
            var notifications = new LinuxNotifications(desktop.Host(sandboxed));
            var access = await desktop.Ui.Run(notifications.GetAccessAsync);
            try
            {
                await desktop.Ui.Run(() => notifications.PostAsync(new Notification("real", "Cis test") { Body = "From the real desktop tests", Actions = [new NotificationAction("ok", "OK")] }));
                Say($"notification (sandboxed {sandboxed}): access {access}, posted");
            }
            catch (InvalidOperationException e)
            {
                Say($"notification (sandboxed {sandboxed}): access {access}, refused: {e.Message}");
            }
            await desktop.Ui.Run(() => notifications.Remove("real"));
            await desktop.Ui.Run(notifications.Dispose);
        }

        foreach (var sandboxed in new[] { true, false })
        {
            DBusConnection? system = null;
            try
            {
                system = await DBusConnection.ConnectSystemBusAsync(new DBusConnectionOptions { Context = null }, TestContext.Current.CancellationToken).Within();
            }
            catch (Exception e) when (e is DBusException or IOException)
            {
                Say("no system bus: " + e.Message);
            }
            var count = desktop.Logged.Count;
            var inhibition = await desktop.Ui.Run(() => SleepInhibition.Start(desktop.Host(sandboxed), () => Task.FromResult(system), SleepPrevention.Display, "Cis real desktop test"));
            await inhibition.Started.Within();
            if (!sandboxed && system is not null)
            {
                var start = new ProcessStartInfo("systemd-inhibit", ["--list", "--no-pager"]) { RedirectStandardOutput = true };
                using var list = Process.Start(start)!;
                Say("systemd-inhibit --list: " + (await list.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken)).Replace('\n', ' '));
            }
            Say($"inhibition (sandboxed {sandboxed}): {(desktop.Logged.Count == count ? "made, nothing refused" : "logged above")}");
            await desktop.Ui.Run(inhibition.Dispose);
            system?.Dispose();
        }
    }

    [Fact]
    public async Task Secrets_round_trip_through_the_keyring()
    {
        RequireRealDesktop();
        using var store = LinuxSecretStore.OnSessionBus();
        const string Service = "Cis real desktop test";
        await store.SetAsync(Service, "tester", "s3cret ✓").Within();
        Assert.Equal("s3cret ✓", await store.GetAsync(Service, "tester").Within());
        await store.SetAsync(Service, "tester", "again").Within();
        Assert.Equal("again", await store.GetAsync(Service, "tester").Within());
        // As another client of the keyring sees it.
        var start = new ProcessStartInfo("secret-tool", ["lookup", "service", Service, "account", "tester"]) { RedirectStandardOutput = true };
        try
        {
            using var tool = Process.Start(start)!;
            Say("secret-tool lookup → " + await tool.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken));
        }
        catch (System.ComponentModel.Win32Exception)
        {
            Say("secret-tool isn't installed");
        }
        Assert.True(await store.RemoveAsync(Service, "tester").Within());
        Assert.Null(await store.GetAsync(Service, "tester").Within());
    }
}

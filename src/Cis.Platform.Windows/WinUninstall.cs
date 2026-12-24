using System.Diagnostics;
using Cis.Interop.Windows;
using Microsoft.Win32;

namespace Cis.Platform.Windows;

/// <summary>
/// Where the app's registrations are, under the user's key: its classes, the programs opened at login (and which of them
/// the user turned off), the installed apps, and the software's settings, where its capabilities are
/// (<see cref="WinDefaultPrograms"/>). The tests give keys of their own.
/// </summary>
internal sealed record WinRegistrationKeys(string Classes, string Run, string StartupApproved, string Uninstall, string Software)
{
    /// <summary>The user's own, where the app writes.</summary>
    public static WinRegistrationKeys User { get; } =
        new(WinSystemRun.ClassesKey, WinLaunchAtLogin.RunKey, WinLaunchAtLogin.ApprovedKey, WinUninstall.UninstallKey, WinDefaultPrograms.SoftwareKey);
}

/// <summary>
/// The app's uninstall: its entry among the installed apps Settings lists (Apps &gt; Installed apps, and Control Panel's
/// Programs and Features), and the run that entry starts, which takes away everything the app registered with Windows,
/// then its folder.
/// </summary>
/// <remarks>
/// <para>
/// An app copied onto the machine (its folder, <see cref="WinAppFolder"/>) has no installer, so it writes its entry as it
/// starts, as it writes the keys of its schemes and document types (<see cref="WinSystemRun"/>): a key among the
/// installed apps named for its user model id, under the user's key (as an app installed for the user alone has, with no
/// administrator), which gives its name, version, publisher, icon, folder and size, and the command that uninstalls it,
/// <c>"app.exe" --cis-uninstall</c> (<see cref="WinSystemRun.UninstallSwitch"/>). Like the others it is marked as the
/// app's (<see cref="WinSystemRun.OwnerValue"/>), pointed at the folder the app runs from now, and left alone where
/// another program holds it. Only an app run from its own folder writes one: under the <c>dotnet</c> host, or from a
/// publish folder, there is nothing to uninstall.
/// </para>
/// <para>
/// Settings asks the user before it starts the command, so the run doesn't ask again. While the app runs (its folder
/// can't go then), it asks the user to quit it first. Then it takes away what the app wrote: its toasts (shown and
/// scheduled), its jump list and recent documents, while the keys they are found by are there; its keys among the user's
/// classes (every one marked as the app's: its schemes' and program ids', those an earlier version wrote too, its user
/// model id's and its toast activator's) and the toasts' icon; its program ids in the extensions' Open with lists and as
/// their default; its capabilities among the registered applications (<see cref="WinDefaultPrograms"/>); its value among
/// the programs opened at login, where it runs this app; its entry; and the shortcuts to it in the Start menu and on the
/// desktop. Once the run has
/// ended, its folder goes too (<see cref="WinAfterExit.RemoveFolder"/>), with what an update left beside it. The user's
/// own data stays (the app's settings and documents, its secrets in the credential manager), as Windows' uninstallers
/// leave it: installing the app again finds it.
/// </para>
/// </remarks>
internal sealed class WinUninstall
{
    /// <summary>The user's installed apps, each a key of the values Settings shows.</summary>
    internal const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall";

    private readonly string _owner;
    private readonly string? _appId;
    private readonly string _executable;
    private readonly WinAppFolder? _app;
    private readonly WinRegistrationKeys _keys;
    private readonly string _iconFolder;
    private readonly Func<IReadOnlyList<nint>> _otherRuns;
    private readonly Func<AlertOptions, int> _ask;
    private readonly Action<string> _clearShell;
    private readonly Action _changed;
    private readonly Action<string> _removeAfterExit;
    private readonly IReadOnlyList<string> _shortcuts;

    /// <param name="owner">The app's name, which its keys are marked with.</param>
    /// <param name="appId">Its user model id, which its entry, toasts, jump list and activator are under; null for none.</param>
    /// <param name="executable">Its executable, which its value among the programs opened at login runs.</param>
    /// <param name="app">Its folder, removed once the run has ended; null for none (the keys alone go).</param>
    /// <param name="keys">Where its keys are.</param>
    /// <param name="iconFolder">Where the toasts' icon is (<see cref="WinNotificationRegistration.IconFolder"/>).</param>
    /// <param name="otherRuns">The other runs of the app, which must end first.</param>
    /// <param name="ask">Asks the user, answering the index of the button pressed.</param>
    /// <param name="clearShell">Takes away the toasts, jump list and recent documents of the user model id given.</param>
    /// <param name="changed">Tells the shell the classes changed.</param>
    /// <param name="removeAfterExit">Removes the folder given once this process has ended.</param>
    /// <param name="shortcuts">The folders whose shortcuts to the app go: the user's Start menu and desktop, where the installer puts them (<see cref="WinSetup"/>).</param>
    internal WinUninstall(string owner, string? appId, string executable, WinAppFolder? app, WinRegistrationKeys keys, string iconFolder,
        Func<IReadOnlyList<nint>> otherRuns, Func<AlertOptions, int> ask, Action<string> clearShell, Action changed, Action<string> removeAfterExit, IReadOnlyList<string> shortcuts)
    {
        _owner = owner;
        _appId = appId;
        _executable = executable;
        _app = app;
        _keys = keys;
        _iconFolder = iconFolder;
        _otherRuns = otherRuns;
        _ask = ask;
        _clearShell = clearShell;
        _changed = changed;
        _removeAfterExit = removeAfterExit;
        _shortcuts = shortcuts;
    }

    /// <summary>The command that uninstalls the app whose executable is <paramref name="executable"/>.</summary>
    internal static string Command(string executable) => $"\"{executable}\" {WinSystemRun.UninstallSwitch}";

    /// <summary>The command that uninstalls it asking and showing nothing, for deployment tools: its exit code is 0 once done, 1 when it failed or the app is open.</summary>
    internal static string QuietCommand(string executable) => $"\"{executable}\" {WinSystemRun.QuietUninstallSwitch}";

    /// <summary>
    /// Uninstalls the app (see the remarks): true once done, false when the user cancelled while it ran.
    /// </summary>
    /// <exception cref="UnauthorizedAccessException">Windows refused a change.</exception>
    /// <exception cref="IOException">Windows refused a change.</exception>
    public bool Run()
    {
        while (_otherRuns().Count > 0)
        {
            var answer = _ask(new AlertOptions
            {
                Title = $"Quit {_owner} to uninstall it",
                Message = $"{_owner} is open, and it can't be uninstalled while it is. Quit it, then try again.",
                Buttons = [new AlertButton("Try Again"), new AlertButton("Cancel") { IsCancel = true }],
                Style = AlertStyle.Warning,
            });
            if (answer != 0) return false;
        }
        // While the user model id's key is there: the notification platform finds the app's toasts by it.
        if (_appId is not null) _clearShell(_appId);
        if (RemoveRegistrations(_owner, _appId, _executable, _keys, _iconFolder)) _changed();
        foreach (var folder in _shortcuts) WinShell.RemoveShortcuts(folder, _executable);
        if (_app is not null)
        {
            var installer = new WinUpdateInstaller(_app, () => CodeSignature.Unsigned);
            // What an update left beside the app, then the app: a current folder in it would keep it.
            installer.CleanUp();
            installer.LeaveAppFolder();
            _removeAfterExit(_app.Path);
        }
        return true;
    }

    /// <summary>
    /// Writes the entry of the app named <paramref name="owner"/> (whose user model id is <paramref name="appId"/>) run
    /// from <paramref name="app"/>, under <paramref name="uninstallKey"/> (the user's installed apps; the tests give a key
    /// of their own): missing, it is made; the app's own, it is pointed at the app as it is now; another program's, it
    /// stays as it is. True if a value changed.
    /// </summary>
    /// <param name="publisher">Who made the app, as Settings shows it under its name; null for nobody named.</param>
    /// <param name="size">The bytes of the app's files.</param>
    /// <exception cref="UnauthorizedAccessException">Windows refused the change.</exception>
    /// <exception cref="IOException">Windows refused the change.</exception>
    internal static bool Register(WinAppFolder app, string appId, string owner, string? publisher, long size, string uninstallKey = UninstallKey)
    {
        var path = $@"{uninstallKey}\{appId}";
        if (!WinSystemRun.IsOwnedOrMissing(path, owner)) return false;
        using var key = Registry.CurrentUser.CreateSubKey(path, writable: true);
        var executable = app.ExecutablePath;
        var changed = Set(key, "DisplayName", app.Name);
        changed |= Set(key, "DisplayVersion", app.Version);
        changed |= Set(key, "DisplayIcon", WinSystemRun.Icon(executable));
        changed |= Set(key, "InstallLocation", app.Path);
        changed |= Set(key, "UninstallString", Command(executable));
        changed |= Set(key, "QuietUninstallString", QuietCommand(executable));
        if (publisher is not null)
        {
            changed |= Set(key, "Publisher", publisher);
        }
        else if (key.GetValue("Publisher") is not null)
        {
            key.DeleteValue("Publisher");
            changed = true;
        }
        // Settings shows the size in kilobytes; neither changing nor repairing the app is a thing it does.
        changed |= Set(key, "EstimatedSize", (int)Math.Min((size + 1023) / 1024, int.MaxValue));
        changed |= Set(key, "NoModify", 1);
        changed |= Set(key, "NoRepair", 1);
        if (key.GetValue("InstallDate") is null)
        {
            key.SetValue("InstallDate", DateTime.Now.ToString("yyyyMMdd", System.Globalization.CultureInfo.InvariantCulture), RegistryValueKind.String);
            changed = true;
        }
        changed |= Set(key, WinSystemRun.OwnerValue, owner);
        return changed;
    }

    private static bool Set(RegistryKey key, string name, string value)
    {
        if (key.GetValue(name) is string existing && existing == value && key.GetValueKind(name) == RegistryValueKind.String) return false;
        key.SetValue(name, value, RegistryValueKind.String);
        return true;
    }

    private static bool Set(RegistryKey key, string name, int value)
    {
        if (key.GetValue(name) is int existing && existing == value && key.GetValueKind(name) == RegistryValueKind.DWord) return false;
        key.SetValue(name, value, RegistryValueKind.DWord);
        return true;
    }

    /// <summary>
    /// Takes away the registrations of the app named <paramref name="owner"/> (see the remarks) under
    /// <paramref name="keys"/>, and the toasts' icon in <paramref name="iconFolder"/>: what is marked as the app's, or
    /// names what was; what another program holds stays. True if anything changed.
    /// </summary>
    /// <exception cref="UnauthorizedAccessException">Windows refused a change.</exception>
    /// <exception cref="IOException">Windows refused a change.</exception>
    internal static bool RemoveRegistrations(string owner, string? appId, string executable, WinRegistrationKeys keys, string iconFolder)
    {
        var changed = false;
        using (var classes = Registry.CurrentUser.OpenSubKey(keys.Classes, writable: true))
        {
            if (classes is not null) changed |= RemoveClasses(classes, owner, appId, iconFolder);
        }
        using (var run = Registry.CurrentUser.OpenSubKey(keys.Run, writable: true))
        {
            // Only where it runs this app: a copy elsewhere opened at login is that copy's.
            if (run?.GetValue(owner) is string command && string.Equals(command, WinLaunchAtLogin.Command(executable), StringComparison.OrdinalIgnoreCase))
            {
                run.DeleteValue(owner, throwOnMissingValue: false);
                using var approved = Registry.CurrentUser.OpenSubKey(keys.StartupApproved, writable: true);
                approved?.DeleteValue(owner, throwOnMissingValue: false);
                changed = true;
            }
        }
        changed |= WinDefaultPrograms.Remove(owner, keys);
        if (appId is not null)
        {
            using var installed = Registry.CurrentUser.OpenSubKey(keys.Uninstall, writable: true);
            if (installed is not null) changed |= DeleteIfOwned(installed, appId, owner);
        }
        return changed;
    }

    private static bool RemoveClasses(RegistryKey classes, string owner, string? appId, string iconFolder)
    {
        // The app's keys directly among the classes: its schemes and program ids, whichever version wrote them.
        var removed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in classes.GetSubKeyNames())
        {
            // An extension is never the app's: only values in it are.
            if (name.StartsWith('.')) continue;
            if (DeleteIfOwned(classes, name, owner)) removed.Add(name);
        }
        var changed = removed.Count > 0;
        if (appId is not null)
        {
            var classId = WinNotificationActivator.ClassIdOf(appId).ToString("B").ToUpperInvariant();
            changed |= DeleteIfOwned(classes, $@"AppUserModelId\{appId}", owner);
            changed |= DeleteIfOwned(classes, $@"CLSID\{classId}", owner);
            var icon = Path.Combine(iconFolder, classId + ".ico");
            if (File.Exists(icon))
            {
                File.Delete(icon);
                changed = true;
            }
        }
        if (removed.Count == 0) return changed;
        foreach (var name in classes.GetSubKeyNames())
        {
            if (name.StartsWith('.')) changed |= RemoveFromExtension(classes, name, removed);
        }
        return changed;
    }

    /// <summary>
    /// Takes the program ids <paramref name="removed"/> out of the extension <paramref name="name"/>: its Open with list
    /// and its default; the list, and the extension, go when nothing else is left in them. True if anything changed.
    /// </summary>
    private static bool RemoveFromExtension(RegistryKey classes, string name, HashSet<string> removed)
    {
        using var extension = classes.OpenSubKey(name, writable: true);
        if (extension is null) return false;
        var changed = false;
        var listEmptied = false;
        using (var list = extension.OpenSubKey("OpenWithProgids", writable: true))
        {
            if (list is not null)
            {
                foreach (var value in list.GetValueNames())
                {
                    if (!removed.Contains(value)) continue;
                    list.DeleteValue(value, throwOnMissingValue: false);
                    changed = true;
                }
                listEmptied = changed && list.ValueCount == 0 && list.SubKeyCount == 0;
            }
        }
        if (listEmptied) extension.DeleteSubKey("OpenWithProgids", throwOnMissingSubKey: false);
        if (extension.GetValue("") is string id && removed.Contains(id))
        {
            extension.DeleteValue("", throwOnMissingValue: false);
            changed = true;
        }
        // An extension the app's keys alone were in (as its registration made it) goes with them.
        var empty = changed && extension.ValueCount == 0 && extension.SubKeyCount == 0;
        extension.Close();
        if (empty) classes.DeleteSubKey(name, throwOnMissingSubKey: false);
        return changed;
    }

    /// <summary>Deletes the key <paramref name="path"/> under <paramref name="parent"/>, with all in it, if <paramref name="owner"/> wrote it; true if it did.</summary>
    private static bool DeleteIfOwned(RegistryKey parent, string path, string owner)
    {
        using (var key = parent.OpenSubKey(path))
        {
            if (key?.GetValue(WinSystemRun.OwnerValue) as string != owner) return false;
        }
        parent.DeleteSubKeyTree(path, throwOnMissingSubKey: false);
        return true;
    }

    // ---- this process ----------------------------------------------------------------------------------------------

    /// <summary>
    /// Writes the entry of the app this process runs (see the remarks), off the UI thread (it reads the size of the app's
    /// files), when it runs from its folder and writes the user's keys; says on standard error what Windows refused.
    /// </summary>
    internal static void RegisterThisApp(string owner)
    {
        if (WinSystemRun.RegisteringExecutable() is not { } executable || WinPlatform.AppId is not { } appId) return;
        if (WinAppFolder.OfRunningApp() is not { } app || !string.Equals(app.ExecutablePath, executable, StringComparison.OrdinalIgnoreCase)) return;
        _ = Task.Run(() =>
        {
            try
            {
                _ = Register(app, appId, owner, PublisherOf(executable), SizeOf(app.Path));
            }
            catch (Exception e) when (e is UnauthorizedAccessException or IOException or System.Security.SecurityException)
            {
                Console.Error.WriteLine($"cis: the app's entry among the installed apps wasn't written: {e.Message}");
            }
        });
    }

    /// <summary>
    /// The company <paramref name="executable"/>'s version information names (the project's <c>Company</c>); null where
    /// it names none, or only the program's own name, as the SDK writes when the project sets none.
    /// </summary>
    internal static string? PublisherOf(string executable)
    {
        var company = FileVersionInfo.GetVersionInfo(executable).CompanyName?.Trim();
        return string.IsNullOrEmpty(company) || string.Equals(company, Path.GetFileNameWithoutExtension(executable), StringComparison.OrdinalIgnoreCase)
            ? null
            : company;
    }

    /// <summary>The bytes of the files in <paramref name="folder"/> and the folders in it, not through links.</summary>
    internal static long SizeOf(string folder)
    {
        var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true };
        long size = 0;
        foreach (var file in new DirectoryInfo(folder).EnumerateFiles("*", options)) size += file.Length;
        return size;
    }

    /// <summary>
    /// When Settings started this process to uninstall the app (<see cref="WinSystemRun.UninstallSwitch"/>), uninstalls
    /// it, on a thread of its own in a single-threaded apartment (the shell's objects and the task dialog want one), and
    /// says what went wrong in a message box: true for that run, which then ends without starting the app; false for
    /// any other run. Uninstalling quietly (<see cref="WinSystemRun.QuietUninstallSwitch"/>) asks and shows nothing, and
    /// ends the process with 1 when it wasn't done.
    /// </summary>
    internal static unsafe bool RunIfAsked()
    {
        if (WinSystemRun.ThisExecutable() is not { } executable) return false;
        if (WinSystemRun.Read(new string(Kernel32.GetCommandLineW())) is not { Switch: WinSystemRun.UninstallSwitch or WinSystemRun.QuietUninstallSwitch } run) return false;
        var quiet = run.Switch == WinSystemRun.QuietUninstallSwitch;
        var done = false;
        var thread = new Thread(() => done = UninstallThisApp(executable, quiet)) { Name = "Cis uninstall" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (quiet && !done) Environment.Exit(1);
        return true;
    }

    private static bool UninstallThisApp(string executable, bool quiet)
    {
        var cookie = WinPlatform.CommonControls?.Activate() ?? 0;
        var ole = Ole32.OleInitialize(0) >= 0;
        var owner = WinPlatform.Identity.Name;
        // Quietly, nobody is there to quit the app: as if they had cancelled.
        int Ask(AlertOptions options) => quiet ? -1 : WinAlert.Show(null, options, owner).Button;
        void Tell(string problem)
        {
            try
            {
                _ = Ask(new AlertOptions { Title = $"{owner} couldn't be uninstalled", Message = problem, Style = AlertStyle.Critical });
            }
            catch (InvalidOperationException)
            {
                // No task dialog (no common controls 6): standard error is all there is.
            }
            Console.Error.WriteLine($"cis: {owner} couldn't be uninstalled: {problem}");
        }
        try
        {
            var uninstall = new WinUninstall(owner, WinPlatform.AppId, executable, WinAppFolder.OfRunningApp(), WinRegistrationKeys.User,
                WinNotificationRegistration.IconFolder, () => WinPlatform.OtherRuns(executable), Ask, ClearShell,
                () => Shell32.SHChangeNotify(Shell32.SHCNE_ASSOCCHANGED, Shell32.SHCNF_IDLIST, 0, 0),
                folder => WinAfterExit.RemoveFolder(folder), SetupPlaces.User.Shortcuts);
            return uninstall.Run();
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException or System.Security.SecurityException or InvalidOperationException)
        {
            Tell(e.Message);
            return false;
        }
        finally
        {
            if (ole) Ole32.OleUninitialize();
            ActivationContext.Deactivate(cookie);
        }
    }

    /// <summary>
    /// Takes away the toasts, jump list and recent documents of the app <paramref name="appId"/>, as far as the shell
    /// lets it (what it refuses is said on standard error: the uninstall goes on without it).
    /// </summary>
    private static void ClearShell(string appId)
    {
        var toasts = new WinNotifications(appId, work => work());
        try
        {
            if (!toasts.Clear().Wait(TimeSpan.FromSeconds(10))) Console.Error.WriteLine("cis: the app's toasts weren't taken away: the notification platform didn't answer.");
        }
        catch (AggregateException e)
        {
            Console.Error.WriteLine($"cis: the app's toasts weren't taken away: {e.InnerException?.Message}");
        }
        finally
        {
            toasts.Stop();
        }
        var (result, call) = WinJumpList.DeleteListOf(appId);
        if (result < 0) Console.Error.WriteLine($"cis: the app's jump list wasn't deleted: {Com.Failure(result, call).Message}");
        new WinRecentDocuments(appId).Clear();
    }
}

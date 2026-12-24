using Microsoft.Win32;

namespace Cis.Platform.Windows;

/// <summary>
/// The app among those Settings offers as defaults (Apps &gt; Default apps, where only the user chooses, since Windows
/// 8): its capabilities, the program id each extension and scheme it declares would open with, and their place among the
/// user's registered applications, by which Settings opens at the app's own page (<see cref="SettingsPage"/>).
/// </summary>
/// <remarks>
/// Written as the app starts, with the keys of its schemes and types (<see cref="WinSystemRun"/>), and by the same rules:
/// marked as the app's, rewritten as they should be now, another program's of the same name left alone, and taken away by
/// its uninstall. An extension's program id is its document type's (<see cref="WinDocumentTypes"/>). A scheme's is one of
/// the app's own for all of them (<see cref="LinkProgId"/>), as the key of a scheme's name may be another program's.
/// </remarks>
internal static class WinDefaultPrograms
{
    /// <summary>The user's key the registrations are under.</summary>
    internal const string SoftwareKey = "Software";

    /// <summary>The program id the app's links open with, whatever their scheme.</summary>
    internal static string LinkProgId(string owner) => WinDocumentTypes.ProgId(owner, "Link");

    /// <summary>The key, under the user's, of the capabilities of the app named <paramref name="owner"/>.</summary>
    internal static string CapabilitiesKey(string owner, string softwareKey = SoftwareKey) => $@"{softwareKey}\Cis Apps\{owner.Replace('\\', '_')}\Capabilities";

    /// <summary>Settings' page of the app named <paramref name="owner"/> among the default apps; the list of apps on a Windows before 11's 2023 updates.</summary>
    internal static Uri SettingsPage(string owner) => new("ms-settings:defaultapps?registeredAppUser=" + Uri.EscapeDataString(owner));

    /// <summary>
    /// Writes the capabilities of the app named <paramref name="owner"/> run from <paramref name="executable"/> for
    /// <paramref name="schemes"/> and <paramref name="types"/>, under <paramref name="keys"/>. True if a key changed.
    /// </summary>
    /// <exception cref="UnauthorizedAccessException">Windows refused the change.</exception>
    /// <exception cref="IOException">Windows refused the change.</exception>
    internal static bool Register(IReadOnlyList<string> schemes, IReadOnlyList<WinDocumentTypes.DocumentType> types, string owner, string executable, WinRegistrationKeys keys)
    {
        var path = CapabilitiesKey(owner, keys.Software);
        var registered = $@"{keys.Software}\RegisteredApplications";
        using (var applications = Registry.CurrentUser.OpenSubKey(registered))
        {
            if (applications?.GetValue(owner) is string other && other != path) return false;
        }
        var changed = false;
        var link = LinkProgId(owner);
        var linkPath = $@"{keys.Classes}\{link}";
        var opensLinks = schemes.Count > 0 && WinSystemRun.IsOwnedOrMissing(linkPath, owner);
        if (opensLinks)
        {
            changed |= Set(linkPath, "", $"{owner} link");
            changed |= Set(linkPath, "URL Protocol", "");
            changed |= Set(linkPath, WinSystemRun.OwnerValue, owner);
            changed |= Set($@"{linkPath}\DefaultIcon", "", WinSystemRun.Icon(executable));
            changed |= Set($@"{linkPath}\shell\open\command", "", WinUrlSchemes.Command(executable));
        }
        changed |= Set(path, WinSystemRun.OwnerValue, owner);
        changed |= Set(path, "ApplicationName", owner);
        // Settings leaves out an app without one.
        changed |= Set(path, "ApplicationDescription", owner);
        changed |= Set(path, "ApplicationIcon", WinSystemRun.Icon(executable));
        changed |= SetAll($@"{path}\URLAssociations", opensLinks ? schemes.ToDictionary(scheme => scheme, _ => link) : []);
        var extensions = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var type in types)
        {
            // A program id another program holds opens its app, not this one.
            if (!WinSystemRun.IsOwnedOrMissing($@"{keys.Classes}\{type.ProgId}", owner)) continue;
            foreach (var extension in type.Extensions) extensions.TryAdd("." + extension, type.ProgId);
        }
        changed |= SetAll($@"{path}\FileAssociations", extensions);
        changed |= Set(registered, owner, path);
        return changed;
    }

    /// <summary>Takes the capabilities of the app named <paramref name="owner"/> away; true if there were any.</summary>
    /// <exception cref="UnauthorizedAccessException">Windows refused the change.</exception>
    /// <exception cref="IOException">Windows refused the change.</exception>
    internal static bool Remove(string owner, WinRegistrationKeys keys)
    {
        var path = CapabilitiesKey(owner, keys.Software);
        var changed = false;
        using (var applications = Registry.CurrentUser.OpenSubKey($@"{keys.Software}\RegisteredApplications", writable: true))
        {
            if (applications?.GetValue(owner) as string == path)
            {
                applications.DeleteValue(owner, throwOnMissingValue: false);
                changed = true;
            }
        }
        if (!WinSystemRun.Has(path, WinSystemRun.OwnerValue, owner)) return changed;
        var app = path[..path.LastIndexOf('\\')];
        Registry.CurrentUser.DeleteSubKeyTree(path, throwOnMissingSubKey: false);
        foreach (var emptied in (ReadOnlySpan<string>)[app, app[..app.LastIndexOf('\\')]])
        {
            using (var key = Registry.CurrentUser.OpenSubKey(emptied))
            {
                if (key is null || key.SubKeyCount > 0 || key.ValueCount > 0) break;
            }
            Registry.CurrentUser.DeleteSubKey(emptied, throwOnMissingSubKey: false);
        }
        return true;
    }

    private static bool Set(string path, string name, string value)
    {
        if (WinSystemRun.Has(path, name, value)) return false;
        WinSystemRun.Set(path, name, value);
        return true;
    }

    /// <summary>Has the key at <paramref name="path"/> hold <paramref name="values"/> and no others (what an earlier version declared goes).</summary>
    private static bool SetAll(string path, Dictionary<string, string> values)
    {
        var changed = false;
        using var key = Registry.CurrentUser.CreateSubKey(path, writable: true);
        foreach (var name in key.GetValueNames())
        {
            if (values.ContainsKey(name)) continue;
            key.DeleteValue(name, throwOnMissingValue: false);
            changed = true;
        }
        foreach (var (name, value) in values)
        {
            if (key.GetValue(name) as string == value) continue;
            key.SetValue(name, value, RegistryValueKind.String);
            changed = true;
        }
        return changed;
    }
}

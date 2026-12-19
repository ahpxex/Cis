using System.Text;
using Microsoft.Win32;

namespace Cis.Platform.Windows;

/// <summary>
/// The documents Windows opens with the app (<see cref="IApplication.OnOpenFiles"/>: a double-click in Explorer, its
/// Open with), as Windows opens a file with an unpackaged program: a program id among the classes whose <c>open</c>
/// command runs the program, named in the <c>OpenWithProgids</c> of each extension, which Windows starts for each file
/// opened (<see cref="WinSystemRun"/>).
/// </summary>
/// <remarks>
/// <para>
/// The types are those the app declares (its <c>CisDocumentType</c> items, with their extensions: their own
/// <c>Extensions</c> and those of the <c>CisImportedType</c> items of their content types, which <c>Cis.targets</c>
/// writes into the runtime options <see cref="DeclaredOption"/> and <see cref="ImportedOption"/>), as a bundle's
/// <c>Info.plist</c> does on macOS. A type without extensions, or whose role or rank is None, Windows isn't told of.
/// </para>
/// <para>
/// The app writes the keys among the user's classes as it starts (<see cref="Register"/>): its program id for each type
/// (one another program holds stays as it is), the id in each extension's Open with list, and, for a type of rank Owner
/// or Default (or none given), the id as the extension's own where it has none yet, so a file of a type no other app
/// opens opens with the app on a double-click. Where another app is the default, or the user chose one, Windows keeps
/// it: since Windows 8 only the user changes that, and the app is in the list Open with offers. A program id of an app
/// with its own user model id (<see cref="WinPlatform.AppId"/>) names it (<c>AppUserModelID</c>), which the shell files
/// the documents opened with it under: its jump list's Recent category (<see cref="WinRecentDocuments"/>) lists those
/// alone.
/// </para>
/// </remarks>
internal static class WinDocumentTypes
{
    /// <summary>
    /// The runtime option the app's declared types are in: separated by semicolons, each its content types (separated
    /// by commas), extensions (the same), role, rank and name, separated by vertical bars.
    /// </summary>
    internal const string DeclaredOption = "Cis.DocumentTypes";

    /// <summary>The runtime option the types the app imports are in: separated by semicolons, each its identifier and extensions (separated by commas), separated by a vertical bar.</summary>
    internal const string ImportedOption = "Cis.ImportedTypes";

    /// <summary>A type the app opens, as Windows is told of it: its program id, name, extensions (lower case, no dot) and whether it is the extensions' own where they have none.</summary>
    internal sealed record DocumentType(string ProgId, string Name, IReadOnlyList<string> Extensions, bool IsDefault);

    /// <summary>The types the app declares that Windows is told of (see the remarks), for the app named <paramref name="owner"/>.</summary>
    public static IReadOnlyList<DocumentType> Declared(Func<string, object?> runtimeOption, string owner)
    {
        if (runtimeOption(DeclaredOption) is not string declared) return [];
        var imported = new Dictionary<string, string[]>(StringComparer.Ordinal);
        if (runtimeOption(ImportedOption) is string importedTypes)
        {
            foreach (var entry in importedTypes.Split(';', StringSplitOptions.RemoveEmptyEntries))
            {
                var parts = entry.Split('|');
                if (parts.Length == 2) imported[parts[0].Trim()] = List(parts[1]);
            }
        }
        var types = new List<DocumentType>();
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in declared.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = entry.Split('|', 5);
            if (parts.Length != 5) continue;
            var (role, rank, name) = (parts[2].Trim(), parts[3].Trim(), parts[4].Trim());
            if (role == "None" || rank == "None" || name.Length == 0) continue;
            string[] extensions = [.. List(parts[1])
                .Concat(List(parts[0]).SelectMany(contentType => imported.GetValueOrDefault(contentType, [])))
                .Select(extension => extension.ToLowerInvariant())
                .Where(IsExtension)
                .Distinct()];
            if (extensions.Length == 0) continue;
            var id = ProgId(owner, name);
            for (var n = 2; !ids.Add(id); n++) id = ProgId(owner, name) + n;
            types.Add(new DocumentType(id, name, extensions, rank is "" or "Owner" or "Default"));
        }
        return types;
    }

    private static string[] List(string text) => text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static bool IsExtension(string extension) => extension.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '+');

    /// <summary>
    /// The program id of the type named <paramref name="name"/> of the app named <paramref name="owner"/>: the letters
    /// and digits of each, joined by a period (<c>Cis Books</c>'s <c>EPUB Book</c> is <c>CisBooks.EPUBBook</c>), within
    /// the 39 characters a program id has.
    /// </summary>
    internal static string ProgId(string owner, string name) => $"{Part(owner, "App")}.{Part(name, "Document")}";

    private static string Part(string text, string none)
    {
        var part = new StringBuilder();
        foreach (var c in text)
        {
            if (char.IsAsciiLetterOrDigit(c) && part.Length < 18) part.Append(c);
        }
        if (part.Length == 0) return none;
        return char.IsAsciiDigit(part[0]) ? "N" + part : part.ToString();
    }

    /// <summary>The command a type's program id runs, which starts <paramref name="executable"/> to open the file in <c>%1</c>.</summary>
    internal static string Command(string executable) => WinSystemRun.Command(executable, WinSystemRun.OpenFileSwitch);

    /// <summary>
    /// Writes the keys of <paramref name="types"/> under <paramref name="classesKey"/> (the user's classes; the tests
    /// give a key of their own) for <paramref name="executable"/> of the app named <paramref name="owner"/> (see the
    /// remarks), its user model id <paramref name="appId"/> (none for null): a program id another program holds, and all
    /// of its type, stays as it is. True if a key changed.
    /// </summary>
    /// <exception cref="UnauthorizedAccessException">Windows refused the change.</exception>
    /// <exception cref="IOException">Windows refused the change.</exception>
    internal static bool Register(IReadOnlyList<DocumentType> types, string owner, string executable, string? appId, string classesKey = WinSystemRun.ClassesKey)
    {
        var command = Command(executable);
        var icon = WinSystemRun.Icon(executable);
        var changed = false;
        foreach (var type in types)
        {
            var path = $@"{classesKey}\{type.ProgId}";
            if (!WinSystemRun.IsOwnedOrMissing(path, owner)) continue;
            changed |= SetIfNot(path, "", type.Name);
            changed |= SetIfNot(path, WinSystemRun.OwnerValue, owner);
            changed |= SetIfNot($@"{path}\DefaultIcon", "", icon);
            changed |= SetIfNot($@"{path}\shell\open\command", "", command);
            if (appId is not null) changed |= SetIfNot(path, "AppUserModelID", appId);
            foreach (var extension in type.Extensions)
            {
                var extensionPath = $@"{classesKey}\.{extension}";
                using (var list = Registry.CurrentUser.CreateSubKey($@"{extensionPath}\OpenWithProgids", writable: true))
                {
                    if (list.GetValue(type.ProgId) is null)
                    {
                        list.SetValue(type.ProgId, Array.Empty<byte>(), RegistryValueKind.None);
                        changed = true;
                    }
                }
                if (!type.IsDefault) continue;
                using var extensionKey = Registry.CurrentUser.CreateSubKey(extensionPath, writable: true);
                if (extensionKey.GetValue("") is string { Length: > 0 }) continue;
                extensionKey.SetValue("", type.ProgId, RegistryValueKind.String);
                changed = true;
            }
        }
        return changed;
    }

    private static bool SetIfNot(string path, string name, string value)
    {
        if (WinSystemRun.Has(path, name, value)) return false;
        WinSystemRun.Set(path, name, value);
        return true;
    }

    /// <summary>The file <paramref name="path"/> is, if it is one the app is asked to open: a full path of a file that is there; null otherwise.</summary>
    public static PickedFile? FileOf(string path) =>
        Path.IsPathFullyQualified(path) && File.Exists(path) ? new PickedFile(path) : null;
}

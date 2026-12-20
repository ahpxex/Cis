namespace Cis.Platform.Linux;

/// <summary>
/// The documents the desktop opens with the app (<see cref="IApplication.OnOpenFiles"/>: a double-click in the file
/// manager, its Open With), as the desktop knows files: by MIME type, which the shared MIME-info database gives a file
/// from its name (globs) or content, and which an app's desktop entry lists in its <c>MimeType</c> key.
/// </summary>
/// <remarks>
/// <para>
/// The types are those the app declares (its <c>CisDocumentType</c> items, whose role and rank aren't None), as a
/// bundle's <c>Info.plist</c> does on macOS. A type's MIME types are its own <c>MimeTypes</c> (for a type the system
/// declares, which the app doesn't import: <c>MimeTypes="text/plain"</c>), and those of the <c>CisImportedType</c> items
/// of its content types. An imported type with extensions but no MIME type is the app's own, so it gets one:
/// <c>application/x-</c> and its identifier in lower case (<c>com.example.todo-list</c> is
/// <c>application/x-com.example.todo-list</c>), which the app defines (<see cref="Definitions"/>). A type's own
/// <c>Extensions</c> are Windows': the desktop knows its files by their MIME types, so they count only through those.
/// </para>
/// <para>
/// <c>Cis.targets</c> writes the declarations into runtime options, read here as the app runs (the published desktop
/// entry and MIME package, written by <c>Cis.targets</c> from the same items by the same rules, are a package's):
/// <c>Cis.DocumentTypes</c> and <c>Cis.ImportedTypes</c> as Windows reads them, and <see cref="DocumentMimeOption"/>
/// and <see cref="ImportedMimeOption"/> for the MIME types.
/// </para>
/// </remarks>
internal sealed class LinuxDocumentTypes
{
    /// <summary>
    /// The runtime option the document types' own MIME types are in: separated by semicolons, each the type's name and
    /// its MIME types (separated by commas), separated by a vertical bar.
    /// </summary>
    internal const string DocumentMimeOption = "Cis.DocumentMimeTypes";

    /// <summary>
    /// The runtime option the imported types are in, for their MIME types: separated by semicolons, each the type's
    /// identifier, its MIME types (separated by commas, maybe none) and its description (percent-encoded: <c>%</c>,
    /// <c>;</c> and <c>|</c>), separated by vertical bars.
    /// </summary>
    internal const string ImportedMimeOption = "Cis.ImportedMimeTypes";

    private LinuxDocumentTypes(IReadOnlyList<string> mimeTypes, IReadOnlyList<MimeDefinition> definitions)
    {
        MimeTypes = mimeTypes;
        Definitions = definitions;
    }

    /// <summary>None: an app that declares no types.</summary>
    public static LinuxDocumentTypes None { get; } = new([], []);

    /// <summary>The MIME types of the documents the app opens, each once, in the order declared.</summary>
    public IReadOnlyList<string> MimeTypes { get; }

    /// <summary>
    /// What the app tells the MIME database of its imported types with extensions (see <see cref="LinuxMimePackage"/>):
    /// each MIME type's file name patterns, and the description of a MIME type of the app's own.
    /// </summary>
    public IReadOnlyList<MimeDefinition> Definitions { get; }

    /// <summary>The types the app declares, from its runtime options (<paramref name="runtimeOption"/>).</summary>
    public static LinuxDocumentTypes Declared(Func<string, object?> runtimeOption)
    {
        if (runtimeOption("Cis.DocumentTypes") is not string declared) return None;
        var ownMimeTypes = new Dictionary<string, string[]>(StringComparer.Ordinal);
        if (runtimeOption(DocumentMimeOption) is string documentMimeTypes)
        {
            foreach (var entry in documentMimeTypes.Split(';', StringSplitOptions.RemoveEmptyEntries))
            {
                var parts = entry.Split('|');
                if (parts.Length == 2) ownMimeTypes[parts[0].Trim()] = [.. List(parts[1]).Where(IsMimeType)];
            }
        }
        var extensions = new Dictionary<string, string[]>(StringComparer.Ordinal);
        if (runtimeOption("Cis.ImportedTypes") is string importedTypes)
        {
            foreach (var entry in importedTypes.Split(';', StringSplitOptions.RemoveEmptyEntries))
            {
                var parts = entry.Split('|');
                if (parts.Length == 2) extensions[parts[0].Trim()] = [.. List(parts[1]).Select(extension => extension.ToLowerInvariant()).Where(IsExtension).Distinct()];
            }
        }
        var imported = new Dictionary<string, (string[] MimeTypes, string Description)>(StringComparer.Ordinal);
        if (runtimeOption(ImportedMimeOption) is string importedMimeTypes)
        {
            foreach (var entry in importedMimeTypes.Split(';', StringSplitOptions.RemoveEmptyEntries))
            {
                var parts = entry.Split('|');
                if (parts.Length != 3) continue;
                imported[parts[0].Trim()] = ([.. List(parts[1]).Where(IsMimeType)], Uri.UnescapeDataString(parts[2].Trim()));
            }
        }

        var mimeTypes = new List<string>();
        var definitions = new List<MimeDefinition>();
        foreach (var entry in declared.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = entry.Split('|', 5);
            if (parts.Length != 5) continue;
            var (role, rank, name) = (parts[2].Trim(), parts[3].Trim(), parts[4].Trim());
            if (role == "None" || rank == "None" || name.Length == 0) continue;
            mimeTypes.AddRange(ownMimeTypes.GetValueOrDefault(name, []));
            foreach (var contentType in List(parts[0]))
            {
                var patterns = extensions.GetValueOrDefault(contentType, []);
                if (imported.TryGetValue(contentType, out var type) && type.MimeTypes.Length > 0)
                {
                    mimeTypes.AddRange(type.MimeTypes);
                    if (patterns.Length > 0) definitions.AddRange(type.MimeTypes.Select(mimeType => new MimeDefinition(mimeType, null, patterns)));
                }
                else if (patterns.Length > 0 && OwnMimeType(contentType) is { } own)
                {
                    mimeTypes.Add(own);
                    definitions.Add(new MimeDefinition(own, type.Description is { Length: > 0 } description ? description : contentType, patterns));
                }
            }
        }
        return new LinuxDocumentTypes([.. mimeTypes.Distinct(StringComparer.Ordinal)], Merge(definitions));
    }

    /// <summary>The MIME type an imported type with extensions but none of its own gets: <c>application/x-</c> and its identifier in lower case; null for an identifier that can't be one.</summary>
    internal static string? OwnMimeType(string identifier)
    {
        var mimeType = "application/x-" + identifier.ToLowerInvariant();
        return IsMimeType(mimeType) ? mimeType : null;
    }

    /// <summary>The MIME type the app declares for files named <paramref name="fileName"/> by their extension; null for none.</summary>
    public string? MimeTypeOf(string fileName)
    {
        foreach (var definition in Definitions)
        {
            foreach (var extension in definition.Extensions)
            {
                if (fileName.Length > extension.Length + 1 && fileName.EndsWith("." + extension, StringComparison.OrdinalIgnoreCase)) return definition.MimeType;
            }
        }
        return null;
    }

    private static List<MimeDefinition> Merge(List<MimeDefinition> definitions)
    {
        var merged = new List<MimeDefinition>();
        foreach (var group in definitions.GroupBy(definition => definition.MimeType, StringComparer.Ordinal))
        {
            merged.Add(new MimeDefinition(group.Key, group.Select(definition => definition.Comment).FirstOrDefault(comment => comment is not null),
                [.. group.SelectMany(definition => definition.Extensions).Distinct(StringComparer.Ordinal)]));
        }
        return merged;
    }

    private static string[] List(string text) => text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static bool IsExtension(string extension) => extension.Length > 0 && extension.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '+');

    /// <summary>Whether <paramref name="text"/> is a MIME type: a media type and a subtype of letters, digits and <c>.+-_</c>.</summary>
    internal static bool IsMimeType(string text)
    {
        var slash = text.IndexOf('/');
        if (slash <= 0 || slash == text.Length - 1 || text.IndexOf('/', slash + 1) >= 0) return false;
        foreach (var c in text)
        {
            if (!(char.IsAsciiLetterOrDigit(c) || c is '/' or '.' or '+' or '-' or '_')) return false;
        }
        return true;
    }
}

/// <summary>What the app tells the MIME database of a MIME type: its files' extensions, and for a type of the app's own its description (null for a type the system may know, whose descriptions stay the system's).</summary>
internal sealed record MimeDefinition(string MimeType, string? Comment, IReadOnlyList<string> Extensions);

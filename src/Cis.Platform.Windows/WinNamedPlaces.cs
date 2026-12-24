using System.Text;
using Path = System.IO.Path;

namespace Cis.Platform.Windows;

/// <summary>
/// The places a file names that the shell would look at to say what the file is: what a shortcut points at, where its
/// icon is, where a folder's <c>desktop.ini</c> says the folder's is. Such a file may come from anyone (a download, an
/// archive), and a place on another computer (<c>\\host\share\x.ico</c>) is asked for with the user's name and a hash of
/// their password (NTLM), so merely showing the file would send them to whoever wrote it. So a place a file names is
/// looked at only on this computer's own drives (<see cref="IsLocal"/>), and the shell is asked for the picture of a
/// file only where nothing in it names another place (<see cref="StaysLocal"/>).
/// </summary>
internal static class WinNamedPlaces
{
    // How deep a shortcut to a shortcut is followed, as opening one does (WinShell.Opens).
    private const int Depth = 4;

    // Shortcuts are a few kilobytes; one larger isn't read, and counts as naming anything.
    private const int LargestFile = 1 << 20;

    /// <summary>
    /// The types beside shortcuts whose files name the place of their icon, or of what they show: a Shell command file, a
    /// library, a search connector, a saved search, a pinned site, an MS-DOS program's shortcut, a page of Settings.
    /// </summary>
    private static readonly string[] s_naming =
        [".scf", ".library-ms", ".searchconnector-ms", ".search-ms", ".website", ".pif", ".settingcontent-ms"];

    /// <summary>
    /// Whether <paramref name="path"/>, which a file named, is on one of this computer's own drives, so that looking there
    /// asks no other computer: <c>C:\…</c> on a fixed, removable, optical or memory drive. Not a share
    /// (<c>\\host\share</c>, however its separators are written), a device's path (<c>\\?\</c>, <c>\\.\</c>, which name
    /// shares too), one without a drive, or one on a drive mapped to a share; the drive's kind is known without asking it.
    /// </summary>
    public static bool IsLocal(string path) =>
        path.Length > 2 && char.IsAsciiLetter(path[0]) && path[1] == ':' && IsSeparator(path[2]) && IsLocalDrive(path[0]);

    /// <summary>
    /// Whether the shell, asked for the icon or the thumbnail of the item at <paramref name="path"/>, looks at nothing but
    /// this computer's drives, as far as the item itself says. True for the types that name no place; for a shortcut
    /// (<c>.lnk</c>), a link to a page (<c>.url</c>) and a folder, their content is read, and anything that could be a
    /// place elsewhere makes it false; the other types that name places are never asked about.
    /// </summary>
    public static bool StaysLocal(string path) => ItemStaysLocal(path, 0);

    private static bool ItemStaysLocal(string path, int depth)
    {
        if (Directory.Exists(path)) return FolderStaysLocal(path);
        var extension = Path.GetExtension(path);
        if (extension.Equals(".lnk", StringComparison.OrdinalIgnoreCase)) return ShortcutStaysLocal(path, depth);
        if (extension.Equals(".url", StringComparison.OrdinalIgnoreCase)) return Read(path) is { } link && LinkStaysLocal(link);
        return !s_naming.Contains(extension, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Whether a shortcut and what it points at do. Its paths are in several places in several forms (an ID list, link
    /// information, strings, blocks with environment variables), any of which the shell may take, so all of its bytes are
    /// looked through; what it points at, whose icon is its own unless it says otherwise, is then asked the same.
    /// </summary>
    private static bool ShortcutStaysLocal(string path, int depth)
    {
        if (depth >= Depth || Read(path) is not { } content || NamesElsewhere(content)) return false;
        return WinShell.ShortcutTarget(path) switch
        {
            null => false,
            "" => true,
            var target => IsLocal(target) && ItemStaysLocal(target, depth + 1),
        };
    }

    /// <summary>
    /// Whether a folder does: what its <c>desktop.ini</c> says is looked through like a shortcut, and one that makes the
    /// folder another thing (a class, given there or as the end of the folder's name: a folder shortcut is one, and
    /// follows the <c>target.lnk</c> in it) isn't asked about.
    /// </summary>
    private static bool FolderStaysLocal(string path)
    {
        var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
        if (name.EndsWith('}') && name.Contains(".{", StringComparison.Ordinal)) return false;
        var about = Path.Combine(path, "desktop.ini");
        if (!File.Exists(about)) return true;
        return Read(about) is { } content && !NamesElsewhere(content) && !TextOf(content).Contains("CLSID", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Whether a link to a page (an INI file) does: its address is a page's, not a file's, whose icon would be shown; its
    /// icon, if it names one, is in a file on this computer; and nothing is written in the INI format's second encoding
    /// (UTF-7, in sections named <c>.W</c>), which would hide a path from this.
    /// </summary>
    internal static bool LinkStaysLocal(byte[] content)
    {
        foreach (var raw in TextOf(content).Split('\r', '\n'))
        {
            var line = raw.Trim();
            if (line.Contains('\0', StringComparison.Ordinal) || (line.StartsWith('[') && line.Contains(".W]", StringComparison.OrdinalIgnoreCase))) return false;
            var equals = line.IndexOf('=', StringComparison.Ordinal);
            var (key, value) = equals < 0 ? (line, "") : (line[..equals].TrimEnd(), line[(equals + 1)..].TrimStart());
            if (key.Equals("URL", StringComparison.OrdinalIgnoreCase) || key.Equals("BASEURL", StringComparison.OrdinalIgnoreCase))
            {
                if (!value.StartsWith("https://", StringComparison.OrdinalIgnoreCase) && !value.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) return false;
            }
            else if (key.Equals("IconFile", StringComparison.OrdinalIgnoreCase))
            {
                // A file's name alone is one of the system's libraries (url.dll).
                if (value.AsSpan().ContainsAny(@"\/:%""") && !IsLocal(Environment.ExpandEnvironmentVariables(value))) return false;
            }
            else if (NamesElsewhere(Encoding.Unicode.GetBytes(line)))
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>
    /// Whether <paramref name="content"/> has, in 8-bit or UTF-16 characters at any offset, what may be a path to another
    /// computer: two separators in a row (a share, a device's path, a URL), or a drive that isn't this computer's own.
    /// Bytes that only look like one count too: the file is then shown as its type.
    /// </summary>
    internal static bool NamesElsewhere(ReadOnlySpan<byte> content) => NamesElsewhere(content, 1) || NamesElsewhere(content, 2);

    private static bool NamesElsewhere(ReadOnlySpan<byte> content, int width)
    {
        for (var i = 0; i + (2 * width) <= content.Length; i++)
        {
            var next = At(content, i + width, width);
            if (!IsSeparator(next)) continue;
            var first = At(content, i, width);
            if (IsSeparator(first)) return true;
            if (first == ':' && i >= width && At(content, i - width, width) is var drive && char.IsAsciiLetter(drive) && !IsLocalDrive(drive)) return true;
        }
        return false;
    }

    /// <summary>The character of <paramref name="width"/> bytes at <paramref name="index"/>.</summary>
    private static char At(ReadOnlySpan<byte> content, int index, int width) =>
        (char)(width == 1 ? content[index] : content[index] | (content[index + 1] << 8));

    private static bool IsSeparator(char c) => c is '\\' or '/';

    private static bool IsLocalDrive(char letter) =>
        new DriveInfo(letter.ToString()).DriveType is DriveType.Fixed or DriveType.Removable or DriveType.CDRom or DriveType.Ram;

    /// <summary>The text of an INI file: UTF-16 or UTF-8 where it begins with their mark, else a character a byte, which leaves ASCII as it is.</summary>
    private static string TextOf(byte[] content)
    {
        using var reader = new StreamReader(new MemoryStream(content), Encoding.Latin1, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }

    /// <summary>The file's bytes; null where it can't be read or is larger than any such file is.</summary>
    private static byte[]? Read(string path)
    {
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (file.Length > LargestFile) return null;
            var content = new byte[file.Length];
            file.ReadExactly(content);
            return content;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}

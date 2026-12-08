using System.Runtime.InteropServices;
using System.Text;

namespace Cis.Platform.MacOS;

/// <summary>
/// Writes to the system log (the unified log: Console.app, <c>log show</c>), where an app's failure is kept when
/// nobody reads its standard error, as for an app opened from the Finder. AppKit logs the exceptions it reports there
/// too.
/// </summary>
/// <remarks>
/// <para>
/// Messages go through <c>vsyslog</c>: a public function with a fixed prototype, so it is called as declared (unlike
/// <c>os_log</c>, a macro over private functions, or the variadic <c>syslog</c> and <c>NSLog</c>). The message is the
/// format with its <c>%</c> doubled, so the argument list is never read.
/// </para>
/// <para>
/// The log keeps about a thousand bytes of an entry and cuts the rest, so a longer message (a stack trace) is written
/// as several entries numbered in order, split between lines where it can be.
/// </para>
/// </remarks>
internal static unsafe partial class SystemLog
{
    private const string LibSystem = "/usr/lib/libSystem.B.dylib";
    private const int LogErr = 3;

    /// <summary>The UTF-8 bytes of a message in one entry, numbering included: under what the log keeps.</summary>
    internal const int EntryBytes = 900;

    /// <summary>Room for the numbering of an entry of a split message.</summary>
    private const int NumberingBytes = 24;

    /// <summary>Writes <paramref name="message"/> as an error, in as many entries as it takes.</summary>
    public static void Write(string message)
    {
        foreach (var entry in Entries(message)) Send(entry);
    }

    /// <summary>
    /// The entries <paramref name="message"/> is written as: itself if it fits in one, else its parts numbered
    /// <c>(1/3)</c>, <c>(2/3)</c>, and so on, each at most <see cref="EntryBytes"/> long in UTF-8. A NUL, which would end
    /// an entry, is written <c>\0</c>.
    /// </summary>
    internal static List<string> Entries(string message)
    {
        ArgumentNullException.ThrowIfNull(message);
        message = message.Replace("\0", "\\0", StringComparison.Ordinal);
        var parts = Split(message, EntryBytes);
        if (parts.Count == 1) return parts;
        parts = Split(message, EntryBytes - NumberingBytes);
        for (var i = 0; i < parts.Count; i++) parts[i] = $"({i + 1}/{parts.Count}) {parts[i]}";
        return parts;
    }

    /// <summary>
    /// <paramref name="message"/> in parts of at most <paramref name="maxBytes"/> UTF-8 bytes: whole lines joined while
    /// they fit, a longer line cut between characters (never inside a surrogate pair).
    /// </summary>
    internal static List<string> Split(string message, int maxBytes)
    {
        var parts = new List<string>();
        var part = new StringBuilder();
        // The UTF-8 bytes in the part; -1 while it holds no line yet (an empty line is a line).
        var partBytes = -1;
        foreach (var line in message.Split('\n'))
        {
            var lineBytes = Encoding.UTF8.GetByteCount(line);
            if (partBytes >= 0 && partBytes + 1 + lineBytes > maxBytes) Flush();
            if (lineBytes <= maxBytes)
            {
                if (partBytes >= 0) part.Append('\n');
                part.Append(line);
                // The line and the newline before it; from -1, the line alone.
                partBytes += 1 + lineBytes;
                continue;
            }
            // Longer than a part (so the part is empty): cut it, each piece filling a part, the last staying open.
            var start = 0;
            while (true)
            {
                var end = start;
                var bytes = 0;
                while (end < line.Length)
                {
                    var length = char.IsHighSurrogate(line[end]) && end + 1 < line.Length && char.IsLowSurrogate(line[end + 1]) ? 2 : 1;
                    var size = Encoding.UTF8.GetByteCount(line.AsSpan(end, length));
                    if (bytes + size > maxBytes) break;
                    bytes += size;
                    end += length;
                }
                part.Append(line, start, end - start);
                partBytes = bytes;
                start = end;
                if (start == line.Length) break;
                Flush();
            }
        }
        Flush();
        return parts;

        void Flush()
        {
            parts.Add(part.ToString());
            part.Clear();
            partBytes = -1;
        }
    }

    private static void Send(string entry)
    {
        // No conversions in the format, so vsyslog reads no arguments; the list it is given still points at memory.
        var noArguments = stackalloc nint[4];
        new Span<nint>(noArguments, 4).Clear();
        vsyslog(LogErr, entry.Replace("%", "%%", StringComparison.Ordinal), (nint)noArguments);
    }

    [LibraryImport(LibSystem, StringMarshalling = StringMarshalling.Utf8)]
    private static partial void vsyslog(int priority, string format, nint arguments);
}

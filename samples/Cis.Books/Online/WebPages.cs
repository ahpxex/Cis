using System.Net;
using System.Net.Http.Headers;

namespace Cis.Books.Online;

/// <summary>
/// Web pages a server sends where a book was asked for: telling one, and the page's own way on to the file, which a
/// browser takes at once (a <c>refresh</c> in its head), as a download page that starts the download does.
/// </summary>
/// <remarks>
/// Standard Ebooks answers its feed's download links, for anyone not signed in to its Patrons Circle, with a page
/// thanking them that starts the download: a refresh to the same file with a short-lived token (its site's source,
/// <c>www/ebooks/download.php</c>, 2026-12). The page is XHTML (<c>application/xhtml+xml</c>), not
/// <c>text/html</c>, except to Safari.
/// </remarks>
internal static class WebPages
{
    /// <summary>The most of a page read to find its way on.</summary>
    public const int MaxPageBytes = 256 << 10;

    /// <summary>Whether a response of <paramref name="type"/> is a web page: HTML or XHTML.</summary>
    public static bool IsPage(MediaTypeHeaderValue? type) =>
        type?.MediaType is { } media
        && (media.Equals("text/html", StringComparison.OrdinalIgnoreCase) || media.Equals("application/xhtml+xml", StringComparison.OrdinalIgnoreCase));

    /// <summary>Whether a file starting with <paramref name="start"/> reads as markup: a <c>&lt;</c> after any byte order mark and white space.</summary>
    public static bool LooksLikeMarkup(ReadOnlySpan<byte> start)
    {
        if (start.StartsWith("﻿"u8)) start = start[3..];
        foreach (var b in start)
        {
            if (b is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n') continue;
            return b == '<';
        }
        return false;
    }

    /// <summary>
    /// Where the page <paramref name="page"/>, sent from <paramref name="address"/>, refreshes to: the address in the
    /// first <c>&lt;meta http-equiv="refresh"&gt;</c> it has, if that is on the same host as <paramref name="book"/>, over
    /// HTTPS; otherwise null. A page that sends the reader elsewhere isn't followed.
    /// </summary>
    public static Uri? Continuation(string page, Uri address, Uri book)
    {
        ArgumentNullException.ThrowIfNull(page);
        var at = 0;
        while ((at = page.IndexOf("<meta", at, StringComparison.OrdinalIgnoreCase)) >= 0)
        {
            var end = page.IndexOf('>', at);
            if (end < 0) return null;
            var tag = page.AsSpan(at + 5, end - at - 5);
            at = end;
            if (!string.Equals(Attribute(tag, "http-equiv")?.Trim(), "refresh", StringComparison.OrdinalIgnoreCase)) continue;
            if (Attribute(tag, "content") is not { } content) return null;
            // "0; url=…", the address after "url=", unquoted or quoted.
            var semicolon = content.IndexOf(';', StringComparison.Ordinal);
            if (semicolon < 0) return null;
            var rest = content.AsSpan(semicolon + 1).Trim();
            if (!rest.StartsWith("url", StringComparison.OrdinalIgnoreCase)) return null;
            rest = rest[3..].TrimStart();
            if (rest.IsEmpty || rest[0] != '=') return null;
            var href = rest[1..].Trim().Trim('"').Trim('\'').ToString();
            if (!Uri.TryCreate(address, href, out var next)) return null;
            return next.Scheme == Uri.UriSchemeHttps && string.Equals(next.Host, book.Host, StringComparison.OrdinalIgnoreCase) ? next : null;
        }
        return null;
    }

    /// <summary>The value of attribute <paramref name="name"/> in a tag's attributes, its character references read; null if it hasn't one.</summary>
    private static string? Attribute(ReadOnlySpan<char> tag, string name)
    {
        var i = 0;
        while (i < tag.Length)
        {
            while (i < tag.Length && (char.IsWhiteSpace(tag[i]) || tag[i] == '/')) i++;
            var start = i;
            while (i < tag.Length && !char.IsWhiteSpace(tag[i]) && tag[i] is not ('=' or '/')) i++;
            var attribute = tag[start..i];
            while (i < tag.Length && char.IsWhiteSpace(tag[i])) i++;
            string? value = null;
            if (i < tag.Length && tag[i] == '=')
            {
                i++;
                while (i < tag.Length && char.IsWhiteSpace(tag[i])) i++;
                if (i < tag.Length && tag[i] is '"' or '\'')
                {
                    var quote = tag[i++];
                    var close = tag[i..].IndexOf(quote);
                    if (close < 0) return null;
                    value = tag.Slice(i, close).ToString();
                    i += close + 1;
                }
                else
                {
                    start = i;
                    while (i < tag.Length && !char.IsWhiteSpace(tag[i])) i++;
                    value = tag[start..i].ToString();
                }
            }
            if (attribute.IsEmpty) return null;
            if (attribute.Equals(name, StringComparison.OrdinalIgnoreCase)) return value is null ? "" : WebUtility.HtmlDecode(value);
        }
        return null;
    }
}

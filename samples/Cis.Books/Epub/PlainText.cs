using System.Text;

namespace Cis.Books.Epub;

/// <summary>
/// Text from a book's metadata that may be markup (a description is often HTML, escaped into the package), made into
/// plain text to show: tags dropped, entities read, paragraphs kept apart, whitespace collapsed, and the length bounded.
/// </summary>
/// <remarks>
/// It is untrusted text, read once without backtracking: whatever it holds, the work is linear in its length and the
/// result no longer than asked. Nothing in it is followed (no links, no scripts); <c>script</c> and <c>style</c>
/// elements are dropped with what they hold.
/// </remarks>
public static class PlainText
{
    /// <summary>The longest text kept, in UTF-16 units, unless asked for less.</summary>
    public const int DefaultMaxLength = 4000;

    /// <summary>
    /// <paramref name="markup"/> as plain text: paragraphs (and line breaks) as line feeds, other runs of whitespace as
    /// one space; cut at a word with an ellipsis past <paramref name="maxLength"/>.
    /// </summary>
    public static string FromMarkup(string markup, int maxLength = DefaultMaxLength)
    {
        ArgumentNullException.ThrowIfNull(markup);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxLength, 2);
        var text = new StringBuilder(Math.Min(markup.Length, maxLength + 1));
        // What comes next: nothing, a space, or a paragraph break (written only before more text).
        var pending = Gap.None;
        string? skipping = null;
        var i = 0;
        while (i < markup.Length && text.Length <= maxLength)
        {
            var c = markup[i];
            if (c == '<')
            {
                var end = markup.IndexOf('>', i + 1);
                if (end < 0) break;
                var (name, closing) = TagName(markup.AsSpan(i + 1, end - i - 1));
                i = end + 1;
                if (skipping is not null)
                {
                    if (closing && name.Equals(skipping, StringComparison.OrdinalIgnoreCase)) skipping = null;
                    continue;
                }
                if (!closing && (name.Equals("script", StringComparison.OrdinalIgnoreCase) || name.Equals("style", StringComparison.OrdinalIgnoreCase)))
                {
                    skipping = name;
                    continue;
                }
                if (IsBreak(name)) pending = Gap.Paragraph;
                continue;
            }
            i++;
            if (skipping is not null) continue;
            if (c == '&')
            {
                var (decoded, length) = Entity(markup.AsSpan(i));
                if (decoded is not null)
                {
                    i += length;
                    Append(text, decoded, ref pending);
                    continue;
                }
            }
            if (char.IsWhiteSpace(c))
            {
                if (pending == Gap.None && text.Length > 0) pending = Gap.Space;
                continue;
            }
            Append(text, c.ToString(), ref pending);
        }
        return Cut(text, maxLength);
    }

    private enum Gap
    {
        None,
        Space,
        Paragraph,
    }

    private static void Append(StringBuilder text, string value, ref Gap pending)
    {
        foreach (var c in value)
        {
            if (char.IsWhiteSpace(c))
            {
                if (pending == Gap.None && text.Length > 0) pending = Gap.Space;
                continue;
            }
            if (text.Length > 0)
            {
                if (pending == Gap.Paragraph) text.Append('\n');
                else if (pending == Gap.Space) text.Append(' ');
            }
            pending = Gap.None;
            text.Append(c);
        }
    }

    /// <summary>Whether an element of this name begins or ends a paragraph of its own.</summary>
    private static bool IsBreak(string name) => name.ToLowerInvariant() is "p" or "br" or "div" or "li" or "blockquote" or "h1" or "h2"
        or "h3" or "h4" or "h5" or "h6" or "tr" or "section" or "ul" or "ol" or "hr" or "dd" or "dt";

    /// <summary>A tag's element name (without a namespace prefix), and whether it closes one.</summary>
    private static (string Name, bool Closing) TagName(ReadOnlySpan<char> tag)
    {
        var closing = tag.StartsWith("/");
        if (closing) tag = tag[1..];
        var length = 0;
        while (length < tag.Length && (char.IsLetterOrDigit(tag[length]) || tag[length] is ':' or '-' or '_')) length++;
        var name = tag[..length];
        var colon = name.LastIndexOf(':');
        return (new string(colon >= 0 ? name[(colon + 1)..] : name), closing);
    }

    /// <summary>The text an entity after an ampersand stands for, and how many characters it took (up to its ';'); null if none.</summary>
    private static (string? Text, int Length) Entity(ReadOnlySpan<char> rest)
    {
        var semicolon = rest[..Math.Min(rest.Length, 12)].IndexOf(';');
        if (semicolon <= 0) return (null, 0);
        var body = rest[..semicolon];
        if (body[0] == '#')
        {
            var hex = body.Length > 1 && body[1] is 'x' or 'X';
            var digits = body[(hex ? 2 : 1)..];
            if (!int.TryParse(digits, hex ? System.Globalization.NumberStyles.HexNumber : System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out var code) || code is <= 0 or > 0x10FFFF || code is >= 0xD800 and <= 0xDFFF)
            {
                return (null, 0);
            }
            return (char.ConvertFromUtf32(code), semicolon + 1);
        }
        var name = new string(body);
        var known = name switch
        {
            "amp" => '&',
            "lt" => '<',
            "gt" => '>',
            "quot" => '"',
            "apos" => '\'',
            _ => XhtmlEntities.Find(name),
        };
        return known is { } k ? (k.ToString(), semicolon + 1) : (null, 0);
    }

    /// <summary>The text, cut at the last space before <paramref name="maxLength"/> with an ellipsis if it is longer.</summary>
    private static string Cut(StringBuilder text, int maxLength)
    {
        if (text.Length <= maxLength) return text.ToString();
        var cut = maxLength - 1;
        // Not inside a surrogate pair; back to the end of a word when there is one in the last fifth.
        if (char.IsLowSurrogate(text[cut])) cut--;
        for (var j = cut; j > maxLength * 4 / 5; j--)
        {
            if (text[j] is ' ' or '\n')
            {
                cut = j;
                break;
            }
        }
        return text.ToString(0, cut).TrimEnd() + "…";
    }
}

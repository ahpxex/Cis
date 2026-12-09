using System.Globalization;
using System.Text;

namespace Cis.Books.Epub;

/// <summary>What a piece of a CSS value is.</summary>
internal enum CssTokenKind : byte
{
    Ident,
    Number,
    Percentage,

    /// <summary>A number with a unit (<c>1.5em</c>): <see cref="CssToken.Text"/> is the unit, lower case.</summary>
    Dimension,
    String,

    /// <summary>A function (<c>url(…)</c>, <c>calc(…)</c>): <see cref="CssToken.Text"/> is its name, lower case, and its arguments are left unread.</summary>
    Function,
    Hash,
    Comma,
    Slash,

    /// <summary>Any other character.</summary>
    Delim,
}

/// <summary>A piece of a CSS value: an identifier (lower case), a number, a string and so on.</summary>
internal readonly record struct CssToken(CssTokenKind Kind, string Text, float Number = 0);

/// <summary>
/// The lexical parts of CSS that the stylesheet reader shares: comments removed, text split where it isn't inside a
/// string or brackets, and values read into tokens. Lenient as CSS is: what can't be read is skipped, never thrown.
/// </summary>
internal static class CssSyntax
{
    /// <summary><paramref name="text"/> without its comments (those in strings stay).</summary>
    public static string StripComments(string text)
    {
        if (!text.Contains("/*", StringComparison.Ordinal)) return text;
        var result = new StringBuilder(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c is '"' or '\'')
            {
                var end = StringEnd(text, i);
                result.Append(text, i, end - i);
                i = end - 1;
            }
            else if (c == '/' && i + 1 < text.Length && text[i + 1] == '*')
            {
                var close = text.IndexOf("*/", i + 2, StringComparison.Ordinal);
                i = close < 0 ? text.Length : close + 1;
                // A comment separates what is either side of it, as white space does.
                result.Append(' ');
            }
            else
            {
                result.Append(c);
            }
        }
        return result.ToString();
    }

    /// <summary>The index just past the string that starts with the quote at <paramref name="start"/> (or the end of the line or text, if it isn't closed).</summary>
    public static int StringEnd(string text, int start)
    {
        var quote = text[start];
        for (var i = start + 1; i < text.Length; i++)
        {
            var c = text[i];
            if (c == '\\') i++;
            else if (c == quote) return i + 1;
            else if (c == '\n') return i;
        }
        return text.Length;
    }

    /// <summary>
    /// The index of the first of <paramref name="stops"/> at or after <paramref name="start"/> that isn't in a string or
    /// in brackets; the text's length if there is none.
    /// </summary>
    public static int FindTopLevel(string text, int start, ReadOnlySpan<char> stops)
    {
        var depth = 0;
        for (var i = start; i < text.Length; i++)
        {
            var c = text[i];
            if (c is '"' or '\'')
            {
                i = StringEnd(text, i) - 1;
                continue;
            }
            if (c == '\\')
            {
                i++;
                continue;
            }
            if (depth == 0 && stops.Contains(c)) return i;
            if (c is '(' or '[') depth++;
            else if (c is ')' or ']' && depth > 0) depth--;
        }
        return text.Length;
    }

    /// <summary>The index just past the <c>}</c> matching the <c>{</c> at <paramref name="open"/> (the text's length if it isn't closed).</summary>
    public static int BlockEnd(string text, int open)
    {
        var depth = 0;
        for (var i = open; i < text.Length; i++)
        {
            var c = text[i];
            if (c is '"' or '\'')
            {
                i = StringEnd(text, i) - 1;
                continue;
            }
            if (c == '\\')
            {
                i++;
                continue;
            }
            if (c == '{') depth++;
            else if (c == '}' && --depth == 0) return i + 1;
        }
        return text.Length;
    }

    /// <summary>Splits <paramref name="text"/> at the <paramref name="separator"/>s that aren't in strings or brackets, each part trimmed.</summary>
    public static List<string> SplitTopLevel(string text, char separator)
    {
        var parts = new List<string>();
        var start = 0;
        while (start <= text.Length)
        {
            var end = FindTopLevel(text, start, [separator]);
            parts.Add(text[start..end].Trim());
            start = end + 1;
        }
        return parts;
    }

    /// <summary>Reads a value into tokens; false if it has something no value of the properties read here has (an unclosed string, say).</summary>
    public static bool TryTokenize(string value, List<CssToken> tokens)
    {
        tokens.Clear();
        var i = 0;
        while (i < value.Length)
        {
            var c = value[i];
            if (IsWhite(c))
            {
                i++;
                continue;
            }
            if (c is '"' or '\'')
            {
                var end = StringEnd(value, i);
                if (end > value.Length || end == i + 1 || value[end - 1] != c) return false;
                tokens.Add(new CssToken(CssTokenKind.String, Unescape(value[(i + 1)..(end - 1)])));
                i = end;
            }
            else if (IsNumberStart(value, i))
            {
                var start = i;
                if (value[i] is '+' or '-') i++;
                while (i < value.Length && char.IsAsciiDigit(value[i])) i++;
                if (i < value.Length && value[i] == '.')
                {
                    i++;
                    while (i < value.Length && char.IsAsciiDigit(value[i])) i++;
                }
                if (!float.TryParse(value.AsSpan(start, i - start), NumberStyles.Float, CultureInfo.InvariantCulture, out var number) || !float.IsFinite(number))
                {
                    return false;
                }
                if (i < value.Length && value[i] == '%')
                {
                    tokens.Add(new CssToken(CssTokenKind.Percentage, "%", number));
                    i++;
                }
                else if (i < value.Length && IsNameStart(value[i]))
                {
                    var unitStart = i;
                    while (i < value.Length && IsName(value[i])) i++;
                    tokens.Add(new CssToken(CssTokenKind.Dimension, value[unitStart..i].ToLowerInvariant(), number));
                }
                else
                {
                    tokens.Add(new CssToken(CssTokenKind.Number, "", number));
                }
            }
            else if (IsNameStart(c) || (c == '-' && i + 1 < value.Length && (IsNameStart(value[i + 1]) || value[i + 1] == '-')))
            {
                var start = i;
                while (i < value.Length && IsName(value[i])) i++;
                var name = value[start..i].ToLowerInvariant();
                if (i < value.Length && value[i] == '(')
                {
                    var close = FindTopLevel(value, i + 1, [')']);
                    if (close >= value.Length) return false;
                    tokens.Add(new CssToken(CssTokenKind.Function, name));
                    i = close + 1;
                }
                else
                {
                    tokens.Add(new CssToken(CssTokenKind.Ident, name));
                }
            }
            else if (c == '#')
            {
                var start = ++i;
                while (i < value.Length && IsName(value[i])) i++;
                tokens.Add(new CssToken(CssTokenKind.Hash, value[start..i]));
            }
            else
            {
                tokens.Add(new CssToken(c switch { ',' => CssTokenKind.Comma, '/' => CssTokenKind.Slash, _ => CssTokenKind.Delim }, c.ToString()));
                i++;
            }
        }
        return true;
    }

    /// <summary>A string's or identifier's text with its escapes (<c>\"</c>, <c>\201C</c>) read.</summary>
    public static string Unescape(string text)
    {
        if (!text.Contains('\\', StringComparison.Ordinal)) return text;
        var result = new StringBuilder(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] != '\\' || i + 1 == text.Length)
            {
                result.Append(text[i]);
                continue;
            }
            var start = ++i;
            while (i < text.Length && i - start < 6 && char.IsAsciiHexDigit(text[i])) i++;
            if (i == start)
            {
                // An escaped line break continues the string; another character stands for itself.
                if (text[i] != '\n') result.Append(text[i]);
                continue;
            }
            var code = int.Parse(text.AsSpan(start, i - start), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            result.Append(code is > 0 and <= 0x10FFFF and not (>= 0xD800 and <= 0xDFFF) ? char.ConvertFromUtf32(code) : "\uFFFD");
            // One white space after a hexadecimal escape ends it, and is part of it; anything else is the next character.
            if (i >= text.Length || !IsWhite(text[i])) i--;
        }
        return result.ToString();
    }

    public static bool IsWhite(char c) => c is ' ' or '\t' or '\n' or '\r' or '\f';

    public static bool IsNameStart(char c) => char.IsAsciiLetter(c) || c == '_' || c >= 0x80;

    public static bool IsName(char c) => IsNameStart(c) || char.IsAsciiDigit(c) || c == '-';

    private static bool IsNumberStart(string text, int i)
    {
        var c = text[i];
        if (char.IsAsciiDigit(c)) return true;
        if (c == '.') return i + 1 < text.Length && char.IsAsciiDigit(text[i + 1]);
        if (c is '+' or '-' && i + 1 < text.Length) return char.IsAsciiDigit(text[i + 1]) || (text[i + 1] == '.' && i + 2 < text.Length && char.IsAsciiDigit(text[i + 2]));
        return false;
    }
}

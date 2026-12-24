using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;

namespace Cis.Graphics.Svg;

/// <summary>
/// Reads the XML of an SVG file into elements: tags, attributes, character and entity references (those a document
/// declares itself too, as Illustrator does), comments, CDATA sections. Nothing outside the file is ever read.
/// </summary>
/// <remarks>
/// A reader of its own rather than the runtime's, a large library that every app decoding an image would carry then. It
/// is as strict as browsers are with images: tags that don't match, a stray
/// <c>&lt;</c> or an unknown entity fail the whole file with <see cref="InvalidDataException"/>. Data is untrusted: how
/// deep elements nest, how many there are, and how much text entities make are limited.
/// </remarks>
internal ref struct SvgXml
{
    /// <summary>How deep elements may nest: as deep as what goes over them by calling itself may safely go.</summary>
    public const int MaxDepth = 128;

    /// <summary>How many elements a file may have.</summary>
    public const int MaxElements = 200_000;

    /// <summary>How many characters the entities a document declares may add up to where they are used.</summary>
    private const int MaxEntityText = 1 << 20;

    private const string SvgNamespace = "http://www.w3.org/2000/svg";

    private static readonly SearchValues<char> s_nameEnds = SearchValues.Create(" \t\r\n=/><\"'&?");

    private readonly ReadOnlySpan<char> _text;
    private readonly bool _rootOnly;
    private int _at;
    private int _entityText;
    private Dictionary<string, string>? _entities;

    /// <summary>Which prefixes stand for SVG's namespace and which for others; the empty one is SVG's until something else is said.</summary>
    private readonly Dictionary<string, bool> _prefixes = new() { [""] = true };

    /// <summary>What prefixes stood for before the elements around said otherwise, null for nothing: put back where those end.</summary>
    private readonly Stack<(string Prefix, bool? Before)> _hidden = new();

    private SvgXml(ReadOnlySpan<char> text, bool rootOnly)
    {
        _text = text;
        _rootOnly = rootOnly;
    }

    /// <summary>The root element, an <c>svg</c>, of a file's data; with nothing in it but its attributes if <paramref name="rootOnly"/>.</summary>
    /// <exception cref="InvalidDataException">The data isn't well formed or isn't an SVG.</exception>
    public static SvgElement Read(ReadOnlySpan<byte> data, bool rootOnly = false)
    {
        var reader = new SvgXml(Characters(data), rootOnly);
        return reader.ReadDocument();
    }

    /// <summary>The characters of the data, in the encoding its byte order mark or its declaration gives: UTF-8 if neither does.</summary>
    private static string Characters(ReadOnlySpan<byte> data)
    {
        if (data.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF])) return Encoding.UTF8.GetString(data[3..]);
        if (data.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xFE])) return Encoding.Unicode.GetString(data[2..]);
        if (data.StartsWith((ReadOnlySpan<byte>)[0xFE, 0xFF])) return Encoding.BigEndianUnicode.GetString(data[2..]);
        if (data.StartsWith("<?xml"u8))
        {
            var end = data.IndexOf("?>"u8);
            var declaration = Encoding.Latin1.GetString(data[..Math.Clamp(end, 0, 200)]);
            if (declaration.Contains("iso-8859-1", StringComparison.OrdinalIgnoreCase) || declaration.Contains("windows-1252", StringComparison.OrdinalIgnoreCase))
            {
                return Encoding.Latin1.GetString(data);
            }
        }
        return Encoding.UTF8.GetString(data);
    }

    private SvgElement ReadDocument()
    {
        SvgElement? root = null, current = null;
        var names = new Stack<(string Name, int Hidden)>();
        var text = new StringBuilder();
        var count = 0;
        while (true)
        {
            var next = _text[_at..].IndexOf('<');
            var characters = next < 0 ? _text[_at..] : _text.Slice(_at, next);
            if (current is null)
            {
                if (characters.ContainsAnyExcept(" \t\r\n\0")) Fail("The SVG has text outside its elements.");
            }
            else if (current.Name is "style" or "title")
            {
                AppendText(text, characters);
            }
            if (next < 0) break;
            _at += next;
            if (Skip("<!--"))
            {
                SkipPast("-->");
            }
            else if (Skip("<![CDATA["))
            {
                if (current is null) Fail("The SVG has text outside its elements.");
                var start = _at;
                SkipPast("]]>");
                if (current.Name is "style" or "title") text.Append(_text[start..(_at - 3)]);
            }
            else if (Skip("<!DOCTYPE"))
            {
                if (root is not null) Fail("The SVG's document type comes too late.");
                ReadDocumentType();
            }
            else if (Skip("<?"))
            {
                SkipPast("?>");
            }
            else if (Skip("</"))
            {
                var name = ReadName();
                SkipSpace();
                if (current is null || !Skip(">") || !name.SequenceEqual(names.Peek().Name)) Fail("The SVG's tags don't match.");
                Restore(names.Pop().Hidden);
                if (text.Length > 0)
                {
                    current.Text = text.ToString();
                    text.Clear();
                }
                current = current.Parent;
            }
            else
            {
                _at++;
                if (current is null && root is not null) Fail("The SVG has more than one root.");
                if (++count > MaxElements) Fail($"The SVG has more than {MaxElements} elements.");
                var hidden = _hidden.Count;
                var element = ReadTag(current, out var name, out var isEmpty);
                if (root is null)
                {
                    root = element;
                    if (root.Name != "svg") Fail("The data is not an SVG.");
                    if (_rootOnly) return root;
                }
                current?.Children.Add(element);
                if (isEmpty)
                {
                    Restore(hidden);
                    continue;
                }
                names.Push((name, hidden));
                if (names.Count > MaxDepth) Fail($"The SVG's elements nest more than {MaxDepth} deep.");
                current = element;
            }
        }
        if (root is null) Fail("The data is not an SVG.");
        if (current is not null) Fail("The SVG ends early.");
        return root;
    }

    /// <summary>Reads a tag past its <c>&lt;</c>.</summary>
    private SvgElement ReadTag(SvgElement? parent, out string qualified, out bool isEmpty)
    {
        qualified = ReadName().ToString();
        var attributes = new List<(string Name, string Value)>();
        while (true)
        {
            SkipSpace();
            if (Skip("/>"))
            {
                isEmpty = true;
                break;
            }
            if (Skip(">"))
            {
                isEmpty = false;
                break;
            }
            var attribute = ReadName().ToString();
            SkipSpace();
            if (!Skip("=")) Fail($"The SVG's attribute {attribute} has no value.");
            SkipSpace();
            var value = ReadQuoted();
            if (value.Contains('<')) Fail("The SVG has a < in an attribute.");
            var text = value.ContainsAny('&', '\n', '\t') ? Expand(value) : value.ToString();
            if (attribute == "xmlns") Declare("", text == SvgNamespace);
            else if (attribute.StartsWith("xmlns:", StringComparison.Ordinal)) Declare(attribute[6..], text == SvgNamespace);
            else attributes.Add((attribute, text));
        }
        var colon = qualified.IndexOf(':', StringComparison.Ordinal);
        var isSvg = _prefixes.TryGetValue(colon < 0 ? "" : qualified[..colon], out var known) && known;
        var element = new SvgElement(isSvg ? qualified[(colon + 1)..] : "", parent);
        foreach (var (name, value) in attributes)
        {
            colon = name.IndexOf(':', StringComparison.Ordinal);
            if (colon < 0) element.Add(name, value);
            else if (name.AsSpan(colon + 1).SequenceEqual("href") && element["href"] is null) element.Add("href", value);
        }
        return element;
    }

    private void Declare(string prefix, bool isSvg)
    {
        _hidden.Push((prefix, _prefixes.TryGetValue(prefix, out var before) ? before : null));
        _prefixes[prefix] = isSvg;
    }

    /// <summary>Lets prefixes stand for what they did when <paramref name="count"/> were hidden.</summary>
    private void Restore(int count)
    {
        while (_hidden.Count > count)
        {
            var (prefix, before) = _hidden.Pop();
            if (before is { } isSvg) _prefixes[prefix] = isSvg;
            else _prefixes.Remove(prefix);
        }
    }

    /// <summary>Reads a document type's own entities, and skips the rest of it.</summary>
    private void ReadDocumentType()
    {
        while (_at < _text.Length)
        {
            if (Skip(">")) return;
            if (Skip("<!--"))
            {
                SkipPast("-->");
            }
            else if (Skip("<!ENTITY"))
            {
                SkipSpace();
                var name = ReadName().ToString();
                SkipSpace();
                // One read from elsewhere (SYSTEM, PUBLIC) or for use in the document type (%) is not ours to know.
                if (_at < _text.Length && _text[_at] is '"' or '\'')
                {
                    var value = ReadQuoted();
                    if (!value.Contains('&')) (_entities ??= []).TryAdd(name, value.ToString());
                }
                SkipToTagEnd();
            }
            else if (_text[_at] is '"' or '\'')
            {
                ReadQuoted();
            }
            else if (Skip("<"))
            {
                SkipToTagEnd();
            }
            else
            {
                _at++;
            }
        }
        Fail("The SVG ends in its document type.");
    }

    private void SkipToTagEnd()
    {
        while (_at < _text.Length)
        {
            if (Skip(">")) return;
            if (_text[_at] is '"' or '\'') ReadQuoted();
            else _at++;
        }
    }

    private ReadOnlySpan<char> ReadName()
    {
        var rest = _text[_at..];
        var length = rest.IndexOfAny(s_nameEnds);
        if (length <= 0) Fail("The SVG has a name missing.");
        _at += length;
        return rest[..length];
    }

    private ReadOnlySpan<char> ReadQuoted()
    {
        if (_at >= _text.Length || _text[_at] is not ('"' or '\'')) Fail("The SVG has an attribute without quotes.");
        var quote = _text[_at++];
        var length = _text[_at..].IndexOf(quote);
        if (length < 0) Fail("The SVG ends in an attribute.");
        var value = _text.Slice(_at, length);
        _at += length + 1;
        return value;
    }

    private string Expand(ReadOnlySpan<char> value)
    {
        var text = new StringBuilder(value.Length);
        AppendText(text, value);
        // White space in an attribute is as good as a space.
        return text.Replace('\n', ' ').Replace('\t', ' ').Replace('\r', ' ').ToString();
    }

    private void AppendText(StringBuilder text, ReadOnlySpan<char> value)
    {
        while (true)
        {
            var at = value.IndexOf('&');
            if (at < 0)
            {
                text.Append(value);
                return;
            }
            text.Append(value[..at]);
            value = value[(at + 1)..];
            var end = value.IndexOf(';');
            if (end <= 0) Fail("The SVG has an & that starts no reference.");
            var name = value[..end];
            value = value[(end + 1)..];
            switch (name)
            {
                case "amp":
                    text.Append('&');
                    break;
                case "lt":
                    text.Append('<');
                    break;
                case "gt":
                    text.Append('>');
                    break;
                case "quot":
                    text.Append('"');
                    break;
                case "apos":
                    text.Append('\'');
                    break;
                default:
                    if (name[0] == '#')
                    {
                        var isHex = name.Length > 1 && name[1] == 'x';
                        if (!int.TryParse(name[(isHex ? 2 : 1)..], isHex ? NumberStyles.AllowHexSpecifier : NumberStyles.None, CultureInfo.InvariantCulture, out var code) || !Rune.IsValid(code))
                        {
                            Fail("The SVG refers to a character there is none of.");
                        }
                        text.Append(new Rune(code).ToString());
                        break;
                    }
                    var entity = _entities?.GetValueOrDefault(name.ToString());
                    if (entity is null) Fail($"The SVG refers to {name}, which it doesn't say.");
                    _entityText += entity.Length;
                    if (_entityText > MaxEntityText) Fail("The SVG's entities make too much text.");
                    text.Append(entity);
                    break;
            }
        }
    }

    private void SkipSpace()
    {
        while (_at < _text.Length && _text[_at] is ' ' or '\t' or '\r' or '\n') _at++;
    }

    private bool Skip(string expected)
    {
        if (!_text[_at..].StartsWith(expected, StringComparison.Ordinal)) return false;
        _at += expected.Length;
        return true;
    }

    private void SkipPast(string end)
    {
        var length = _text[_at..].IndexOf(end, StringComparison.Ordinal);
        if (length < 0) Fail("The SVG ends early.");
        _at += length + end.Length;
    }

    [DoesNotReturn]
    private static void Fail(string message) => throw new InvalidDataException(message);
}

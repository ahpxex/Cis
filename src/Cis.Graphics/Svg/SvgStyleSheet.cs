using System.Text;

namespace Cis.Graphics.Svg;

/// <summary>
/// The rules of an SVG's <c>style</c> elements: selectors of an element's name, classes, id and attributes, joined by
/// descent (a space), childhood (<c>&gt;</c>) and commas. Others, and at-rules, are passed over.
/// </summary>
internal sealed class SvgStyleSheet
{
    /// <summary>How many rules are taken.</summary>
    private const int MaxRules = 5_000;

    private readonly List<Rule> _rules = [];
    private readonly List<SvgElement> _ancestors = [];

    /// <summary>How many more times a rule may be tried on an element: each is tried on every one.</summary>
    private int _workLeft = 50_000_000;

    private sealed record Rule(List<Compound> Selector, int Specificity, List<(string Name, string Value, bool Important)> Declarations);

    /// <summary>What one element must be; <paramref name="IsParent"/> if it must be the parent of the one matched next.</summary>
    private sealed record Compound(string? Name, string? Id, List<string> Classes, List<(string Name, string? Value)> Attributes, bool IsRoot, bool IsParent);

    public bool IsEmpty => _rules.Count == 0;

    public void Add(string css)
    {
        var text = RemoveComments(css).AsSpan();
        while (true)
        {
            text = text.TrimStart();
            if (text.IsEmpty) return;
            var open = text.IndexOf('{');
            if (text[0] == '@')
            {
                var semicolon = text.IndexOf(';');
                if (semicolon >= 0 && (open < 0 || semicolon < open))
                {
                    text = text[(semicolon + 1)..];
                    continue;
                }
                if (open < 0) return;
                text = text[(open + BlockLength(text[open..]))..];
                continue;
            }
            if (open < 0) return;
            var length = BlockLength(text[open..]);
            var block = text.Slice(open + 1, length - 1).TrimEnd('}');
            var declarations = ParseDeclarations(block);
            foreach (var part in text[..open].Split(','))
            {
                if (_rules.Count == MaxRules) return;
                if (ParseSelector(text[..open][part].Trim()) is { } selector) _rules.Add(new Rule(selector, Specificity(selector), declarations));
            }
            text = text[(open + length)..];
        }
    }

    /// <summary>The declarations of an element's <c>style</c> attribute or of a rule's block.</summary>
    public static List<(string Name, string Value, bool Important)> ParseDeclarations(ReadOnlySpan<char> block)
    {
        var declarations = new List<(string Name, string Value, bool Important)>();
        while (!block.IsEmpty)
        {
            var end = DeclarationLength(block);
            var declaration = block[..end];
            block = end < block.Length ? block[(end + 1)..] : default;
            var colon = declaration.IndexOf(':');
            if (colon <= 0) continue;
            var value = declaration[(colon + 1)..].Trim();
            var important = value.EndsWith("!important", StringComparison.OrdinalIgnoreCase);
            if (important) value = value[..^10].TrimEnd();
            var name = declaration[..colon].Trim().ToString();
            declarations.Add((name.StartsWith("--", StringComparison.Ordinal) ? name : name.ToLowerInvariant(), value.ToString(), important));
        }
        return declarations;
    }

    /// <summary>What the rules an element matches declare, from the least specific to the most.</summary>
    /// <exception cref="InvalidDataException">Matching the file's elements with its rules takes more work than any picture needs.</exception>
    public IEnumerable<(string Name, string Value, bool Important)> Declarations(SvgElement element)
    {
        if (_rules.Count == 0) return [];
        return _rules.Where(r => Matches(r.Selector, element)).OrderBy(r => r.Specificity).SelectMany(r => r.Declarations);
    }

    private bool Matches(List<Compound> selector, SvgElement element)
    {
        if (--_workLeft < 0) throw new InvalidDataException("The SVG's style sheet has too many rules for its elements.");
        if (!Matches(selector[^1], element)) return false;
        if (selector.Count == 1) return true;
        // Down from the root: which beginnings of the selector end at the element looked at, and which at one above it.
        _ancestors.Clear();
        for (var parent = element; parent is not null; parent = parent.Parent) _ancestors.Add(parent);
        _workLeft -= _ancestors.Count * selector.Count;
        int here = 0, above = 0;
        for (var a = _ancestors.Count - 1; a >= 0; a--)
        {
            var parentHere = here;
            here = 0;
            for (var i = 0; i < selector.Count; i++)
            {
                if (i > 0 && ((selector[i - 1].IsParent ? parentHere : above) & (1 << (i - 1))) == 0) continue;
                if (Matches(selector[i], _ancestors[a])) here |= 1 << i;
            }
            above |= here;
        }
        return (here & (1 << (selector.Count - 1))) != 0;
    }

    private static bool Matches(Compound compound, SvgElement element)
    {
        if (compound.Name is not null && compound.Name != element.Name) return false;
        if (compound.IsRoot && element.Parent is not null) return false;
        if (compound.Id is not null && compound.Id != element["id"]) return false;
        if (compound.Classes.Count > 0)
        {
            var classes = element["class"];
            if (classes is null) return false;
            foreach (var name in compound.Classes)
            {
                var found = false;
                foreach (var part in classes.AsSpan().Split(' ')) found |= classes.AsSpan()[part].Trim().SequenceEqual(name);
                if (!found) return false;
            }
        }
        foreach (var (name, value) in compound.Attributes)
        {
            if (element[name] is not { } actual || (value is not null && value != actual)) return false;
        }
        return true;
    }

    private static int Specificity(List<Compound> selector) =>
        selector.Sum(c => (c.Id is null ? 0 : 10_000) + ((c.Classes.Count + c.Attributes.Count + (c.IsRoot ? 1 : 0)) * 100) + (c.Name is null ? 0 : 1));

    private static List<Compound>? ParseSelector(ReadOnlySpan<char> text)
    {
        var selector = new List<Compound>();
        while (!text.IsEmpty)
        {
            string? name = null, id = null;
            var classes = new List<string>();
            var attributes = new List<(string Name, string? Value)>();
            bool any = false, isRoot = false;
            while (!text.IsEmpty && !char.IsWhiteSpace(text[0]) && text[0] != '>')
            {
                any = true;
                var kind = text[0];
                if (kind == '*')
                {
                    text = text[1..];
                    continue;
                }
                if (text.StartsWith(":root", StringComparison.OrdinalIgnoreCase) && (text.Length == 5 || !IsName(text[5])))
                {
                    isRoot = true;
                    text = text[5..];
                    continue;
                }
                if (kind == '[')
                {
                    var end = text.IndexOf(']');
                    if (end < 0) return null;
                    var inside = text[1..end];
                    var equal = inside.IndexOf('=');
                    // Only presence and equality; ~= and the like end the name with their first character.
                    if (equal > 0 && !char.IsAsciiLetterOrDigit(inside[equal - 1])) return null;
                    attributes.Add(equal < 0 ? (inside.Trim().ToString(), null) : (inside[..equal].Trim().ToString(), inside[(equal + 1)..].Trim().Trim("\"'").ToString()));
                    text = text[(end + 1)..];
                    continue;
                }
                if (kind is '.' or '#') text = text[1..];
                else if (!IsName(kind)) return null;
                var length = 0;
                while (length < text.Length && IsName(text[length])) length++;
                if (length == 0) return null;
                var word = text[..length].ToString();
                text = text[length..];
                if (kind == '.') classes.Add(word);
                else if (kind == '#') id = word;
                else name = word;
            }
            if (!any || selector.Count == 16) return null;
            text = text.TrimStart();
            var isParent = !text.IsEmpty && text[0] == '>';
            if (isParent) text = text[1..].TrimStart();
            if (isParent && text.IsEmpty) return null;
            selector.Add(new Compound(name, id, classes, attributes, isRoot, isParent));
        }
        return selector.Count == 0 ? null : selector;

        static bool IsName(char c) => char.IsLetterOrDigit(c) || c is '-' or '_';
    }

    /// <summary>The length of a declaration: up to a semicolon that isn't in quotes or parentheses.</summary>
    private static int DeclarationLength(ReadOnlySpan<char> text)
    {
        var quote = '\0';
        var depth = 0;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (quote != '\0')
            {
                if (c == quote) quote = '\0';
            }
            else if (c is '"' or '\'')
            {
                quote = c;
            }
            else if (c == '(')
            {
                depth++;
            }
            else if (c == ')')
            {
                depth--;
            }
            else if (c == ';' && depth <= 0)
            {
                return i;
            }
        }
        return text.Length;
    }

    /// <summary>The length of a block with its braces, and the blocks in it.</summary>
    private static int BlockLength(ReadOnlySpan<char> text)
    {
        var depth = 0;
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '{') depth++;
            else if (text[i] == '}' && --depth == 0) return i + 1;
        }
        return text.Length;
    }

    private static string RemoveComments(string css)
    {
        var text = new StringBuilder(css.Length);
        var rest = css.AsSpan();
        while (true)
        {
            var start = rest.IndexOf("/*");
            if (start < 0) break;
            text.Append(rest[..start]).Append(' ');
            rest = rest[(start + 2)..];
            var end = rest.IndexOf("*/");
            rest = end < 0 ? default : rest[(end + 2)..];
        }
        // Style sheets were once hidden in comments of the markup's kind.
        return text.Append(rest).Replace("<!--", " ").Replace("-->", " ").ToString();
    }
}

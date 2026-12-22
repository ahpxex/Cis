using Cis.Graphics;

namespace Cis.Text;

/// <summary>
/// The fonts of a <see cref="IFontSource"/>, loaded as layout first needs them and kept: font files, faces, families,
/// the faces chosen for descriptions, and the typefaces they are drawn with at each size. Safe to use from any thread.
/// </summary>
/// <remarks>
/// Faces are found once per location and parsed once per face, however many locations name it (a family lists each
/// named instance of a variable font). Fonts to fall back on are loaded one at a time, only when text has characters
/// the fonts before them lack. Typefaces are kept per face and axis values (not per description: descriptions that
/// differ only in their families share them), up to a bound, least recently used first out, since a variable font
/// with an optical size axis has one per size. Chains are kept the same way, since text whose weight is animated has
/// one per description.
/// </remarks>
public sealed class FontLibrary
{
    /// <summary>How many typefaces are kept by default.</summary>
    public const int DefaultTypefaceCapacity = 256;

    /// <summary>How many chains (one per description and language) are kept.</summary>
    internal const int ChainCapacity = 256;

    private readonly Lock _lock = new();
    private readonly Dictionary<string, FontData> _files = new(StringComparer.Ordinal);
    private readonly Dictionary<FaceKey, FontFace> _faces = [];
    private readonly Dictionary<FontLocation, FontFace?> _locations = [];
    private readonly Dictionary<FontFace, FontLocation> _locationOf = [];
    private readonly Dictionary<string, FontFace[]> _families = new(StringComparer.OrdinalIgnoreCase);
    private readonly LruCache<(FontDescription Description, string Language), FontChain> _chains = new(ChainCapacity);
    private readonly LruCache<TypefaceKey, Typeface> _typefaces;
    private FontFace[]? _defaultFamily;
    private string[]? _familyNames;

    public FontLibrary(IFontSource source, int typefaceCapacity = DefaultTypefaceCapacity)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(typefaceCapacity);
        Source = source;
        _typefaces = new LruCache<TypefaceKey, Typeface>(typefaceCapacity);
    }

    public IFontSource Source { get; }

    /// <summary>
    /// The typeface text in <paramref name="description"/> at <paramref name="size"/> is drawn with where its font has
    /// the characters: the face matched in the first of the description's families that exists, or else in the
    /// default family. Null when the source has no fonts at all.
    /// </summary>
    public Typeface? GetTypeface(FontDescription description, float size)
    {
        ArgumentNullException.ThrowIfNull(description);
        return GetChain(description, "").TryGet(0, out var entry) ? GetTypeface(entry, description, size) : null;
    }

    /// <summary>
    /// The names of the source's families (<see cref="IFontSource.GetFamilyNames"/>), each once (compared without
    /// case), in order ignoring case: asked of the source the first time and kept. A system's source lists every
    /// installed face, which may take a while: an app asks first off its UI thread (see <see cref="KnownFamilyNames"/>).
    /// </summary>
    public IReadOnlyList<string> GetFamilyNames()
    {
        if (Volatile.Read(ref _familyNames) is { } known) return known;
        var names = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in Source.GetFamilyNames())
        {
            if (!string.IsNullOrWhiteSpace(name) && seen.Add(name)) names.Add(name);
        }
        // Ordinal within the same letters ignoring case, so the order is the same whatever the culture.
        names.Sort(static (a, b) => StringComparer.OrdinalIgnoreCase.Compare(a, b) is var c and not 0 ? c : string.CompareOrdinal(a, b));
        var list = names.ToArray();
        // Two threads asking at once each ask the source; the first to finish is kept.
        return Interlocked.CompareExchange(ref _familyNames, list, null) ?? list;
    }

    /// <summary>The family names if they were asked of the source already (<see cref="GetFamilyNames"/>), else null.</summary>
    public IReadOnlyList<string>? KnownFamilyNames => Volatile.Read(ref _familyNames);

    /// <summary>
    /// The faces of the family named <paramref name="familyName"/> (compared without case) that load, each once, in the
    /// source's order: the styles there are to choose from, as matching chooses among them. Empty when there are none.
    /// </summary>
    public IReadOnlyList<FontFace> GetFamily(string familyName)
    {
        ArgumentNullException.ThrowIfNull(familyName);
        lock (_lock) return Family(familyName);
    }

    /// <summary>The faces to draw text in <paramref name="description"/> with, in order of preference, for text in <paramref name="language"/>.</summary>
    internal FontChain GetChain(FontDescription description, string language)
    {
        lock (_lock)
        {
            if (!_chains.TryGet((description, language), out var chain))
            {
                // One that is dropped stays usable by whoever holds it; it is only no longer shared.
                chain = new FontChain(this, description, language);
                _chains.Add((description, language), chain, 1);
            }
            return chain;
        }
    }

    /// <summary>
    /// The typeface of a chain's face at a size: its axes set as matching chose, and <c>opsz</c> to the size where
    /// the description asks for optical sizing. Doesn't allocate once the typeface is kept.
    /// </summary>
    internal Typeface GetTypeface(in FontChainEntry entry, FontDescription description, float size)
    {
        var opticalSize = OpticalSize(entry.Face, description, size);
        // Only what sets the axes: descriptions that differ in their families, or matches in where the face stood in
        // its family, share the typeface.
        var key = new TypefaceKey(entry.Face, entry.Match with { Index = 0 }, new AxisSettings(description.Variations), opticalSize);
        lock (_lock)
        {
            if (_typefaces.TryGet(key, out var typeface)) return typeface;
            typeface = new Typeface(entry.Face, FontMatcher.Variations(entry.Face, entry.Match, description, opticalSize));
            _typefaces.Add(key, typeface, 1);
            return typeface;
        }
    }

    /// <summary>
    /// The value <c>opsz</c> takes from the size: the size clamped to the axis where the description asks for optical
    /// sizing and the size is positive, else the axis's default; 0 for a face without the axis, whose typeface is the
    /// same at every size.
    /// </summary>
    private static float OpticalSize(FontFace face, FontDescription description, float size)
    {
        // Indexed: a foreach over the interface would allocate its enumerator on every lookup.
        var axes = face.Axes;
        for (var i = 0; i < axes.Count; i++)
        {
            var axis = axes[i];
            if (axis.Tag != "opsz") continue;
            return description.OpticalSizing && size > 0 && float.IsFinite(size) ? Math.Clamp(size, axis.Minimum, axis.Maximum) : axis.Default;
        }
        return 0;
    }

    /// <summary>The faces of a family, each once, in the source's order; empty when it has none that load.</summary>
    private FontFace[] Family(string name)
    {
        if (_families.TryGetValue(name, out var family)) return family;
        var faces = new List<FontFace>();
        foreach (var location in Source.GetFamily(name))
        {
            if (Load(location) is { } face && !faces.Contains(face)) faces.Add(face);
        }
        family = [.. faces];
        _families[name] = family;
        return family;
    }

    /// <summary>The default face's family, or the default face alone where the source can't list its family.</summary>
    private FontFace[] DefaultFamily()
    {
        if (_defaultFamily is not null) return _defaultFamily;
        _defaultFamily = [];
        if (Source.GetDefault() is { } location && Load(location) is { } face)
        {
            var family = location.FamilyName.Length > 0 ? Family(location.FamilyName) : [];
            _defaultFamily = Array.IndexOf(family, face) >= 0 ? family : [face];
        }
        return _defaultFamily;
    }

    /// <summary>The face at a location; null when it can't be read, which is remembered.</summary>
    private FontFace? Load(FontLocation location)
    {
        if (_locations.TryGetValue(location, out var known)) return known;
        FontFace? face;
        try
        {
            var data = location.Path is { } path ? OpenFile(path, location.CanMap) : new MemoryFontData(location.Data);
            var index = FontFile.FindFace(data, location.PostScriptName, location.FamilyName.Length > 0 ? location.FamilyName : null);
            var key = new FaceKey(location.Path, location.Path is null ? location.Data : default, index);
            if (!_faces.TryGetValue(key, out face))
            {
                face = FontFile.LoadFace(data, index);
                _faces[key] = face;
                _locationOf[face] = location;
            }
        }
        catch (Exception e) when (e is InvalidFontException or IOException or UnauthorizedAccessException)
        {
            // A font that is missing, unreadable or malformed is as if the source hadn't listed it.
            face = null;
        }
        _locations[location] = face;
        return face;
    }

    /// <summary>
    /// The file at <paramref name="path"/>, opened once: mapped, or read a range at a time, so that the faces loaded
    /// from it share what was read and hold only their own tables (a CJK collection is several times one face).
    /// </summary>
    private FontData OpenFile(string path, bool map)
    {
        if (!_files.TryGetValue(path, out var data))
        {
            data = FontFile.Open(path, map);
            _files[path] = data;
        }
        return data;
    }

    private readonly record struct FaceKey(string? Path, ReadOnlyMemory<byte> Data, int Index);

    private readonly record struct TypefaceKey(FontFace Face, FontMatch Match, AxisSettings Settings, float OpticalSize);

    /// <summary>A description's axis values set directly, compared value by value.</summary>
    private readonly struct AxisSettings(IReadOnlyList<FontVariation> values) : IEquatable<AxisSettings>
    {
        private readonly IReadOnlyList<FontVariation> _values = values;

        public bool Equals(AxisSettings other)
        {
            if (_values.Count != other._values.Count) return false;
            for (var i = 0; i < _values.Count; i++)
            {
                if (_values[i] != other._values[i]) return false;
            }
            return true;
        }

        public override bool Equals(object? obj) => obj is AxisSettings other && Equals(other);

        public override int GetHashCode()
        {
            var hash = new HashCode();
            for (var i = 0; i < _values.Count; i++) hash.Add(_values[i]);
            return hash.ToHashCode();
        }
    }

    /// <summary>
    /// The faces for one description and language, in order of preference, found as text needs them: the face matched
    /// in each of the description's families that exists, then in the default family, then in each family the first
    /// face's fallback list names (or the listed face itself, where its family can't be listed), each face once.
    /// </summary>
    internal sealed class FontChain
    {
        private readonly FontLibrary _library;
        private readonly string _language;
        private readonly List<FontChainEntry> _entries = [];
        private Stage _stage;
        private int _next;
        private IReadOnlyList<FontLocation>? _fallback;

        public FontChain(FontLibrary library, FontDescription description, string language)
        {
            _library = library;
            Description = description;
            _language = language;
        }

        private enum Stage
        {
            Families,
            Default,
            Fallback,
            Done,
        }

        public FontDescription Description { get; }

        /// <summary>The face at <paramref name="index"/>, finding faces up to it; false past the last.</summary>
        public bool TryGet(int index, out FontChainEntry entry)
        {
            lock (_library._lock)
            {
                while (index >= _entries.Count && Extend())
                {
                }
                if (index < _entries.Count)
                {
                    entry = _entries[index];
                    return true;
                }
                entry = default;
                return false;
            }
        }

        /// <summary>Goes one step further along the chain; false once it is complete.</summary>
        private bool Extend()
        {
            var families = Description.Families;
            switch (_stage)
            {
                case Stage.Families:
                    if (_next < families.Count)
                    {
                        Add(_library.Family(families[_next++]));
                        return true;
                    }
                    (_stage, _next) = (Stage.Default, 0);
                    return true;
                case Stage.Default:
                    Add(_library.DefaultFamily());
                    _stage = Stage.Fallback;
                    return true;
                case Stage.Fallback:
                    if (_entries.Count == 0)
                    {
                        _stage = Stage.Done;
                        return false;
                    }
                    _fallback ??= _library.Source.GetFallback(_library._locationOf[_entries[0].Face], _language);
                    if (_next >= _fallback.Count)
                    {
                        _stage = Stage.Done;
                        return false;
                    }
                    var location = _fallback[_next++];
                    var family = location.FamilyName.Length > 0 ? _library.Family(location.FamilyName) : [];
                    if (family.Length == 0 && _library.Load(location) is { } face) family = [face];
                    Add(family);
                    return true;
                default:
                    return false;
            }
        }

        private void Add(FontFace[] faces)
        {
            if (faces.Length == 0) return;
            var match = FontMatcher.Match(faces, Description);
            var face = faces[match.Index];
            foreach (var entry in _entries)
            {
                if (entry.Face == face) return;
            }
            _entries.Add(new FontChainEntry(face, match));
        }

        /// <summary>
        /// The index of the face to draw a grapheme cluster with: the first face with a glyph for every character
        /// that needs one, preferring a color face (one with color glyphs) for an emoji presentation (asked for with
        /// U+FE0F, or the character's default) and a face that draws the cluster's first character plainly for text
        /// presentation (U+FE0E). For emoji, the face counts rather than the glyph: a keycap's base, such as #, is a
        /// plain glyph even in an emoji font, which makes the color keycap from the sequence. A cluster of only common
        /// characters (spaces, punctuation, digits, symbols) goes to the first face when that has them, as CoreText
        /// and CSS choose (a space between emoji, or between Arabic words, is the text font's), and otherwise stays in
        /// <paramref name="previous"/>'s face where that has them, so that punctuation of a script (an Arabic comma, a
        /// danda, CJK full-width punctuation) keeps to its run's face rather than the first fallback with it. A cluster
        /// with nothing to draw (a lone zero width space or filler) stays in <paramref name="previous"/>'s face. 0 (the
        /// first face, whose missing glyph shows) when no face has them; -1 when there are no faces at all.
        /// </summary>
        public int Find(ReadOnlySpan<char> cluster, int previous)
        {
            var presentation = Presentation(cluster, out var common, out var drawn);
            if (!drawn && previous >= 0 && TryGet(previous, out _)) return previous;
            if (common && presentation == 0 && previous > 0 && TryGet(0, out var first) && !Supports(first.Face, cluster) &&
                TryGet(previous, out var kept) && Supports(kept.Face, cluster))
            {
                return previous;
            }
            if (presentation != 0)
            {
                var color = presentation > 0;
                for (var i = 0; TryGet(i, out var entry); i++)
                {
                    if (Supports(entry.Face, cluster) && (color ? entry.Face.HasColorGlyphs : !IsColor(entry.Face, cluster))) return i;
                }
            }
            for (var i = 0; TryGet(i, out var entry); i++)
            {
                if (Supports(entry.Face, cluster)) return i;
            }
            return TryGet(0, out _) ? 0 : -1;
        }

        /// <summary>
        /// 1 for emoji presentation, -1 for text presentation, 0 for neither asked; whether every character that is
        /// drawn is of the common or inherited script; and whether any is drawn (isn't default ignorable).
        /// </summary>
        private static int Presentation(ReadOnlySpan<char> cluster, out bool common, out bool drawn)
        {
            var presentation = 0;
            var first = -1;
            common = true;
            for (var i = 0; i < cluster.Length;)
            {
                var c = Utf16.CodePointAt(cluster, i, out var units);
                i += units;
                if (c == 0xFE0F) presentation = 1;
                else if (c == 0xFE0E) presentation = -1;
                var properties = CharacterData.Get(c);
                if (properties.IsDefaultIgnorable) continue;
                if (first < 0) first = c;
                if (properties.Script is not (Script.Common or Script.Inherited)) common = false;
            }
            if (presentation == 0 && first >= 0 && CharacterData.Get(first).IsEmojiPresentation) presentation = 1;
            drawn = first >= 0;
            return presentation;
        }

        /// <summary>
        /// Whether the face has a glyph for every character of the cluster that is drawn (default ignorables, such
        /// as variation selectors and joiners, aren't), or has one for the composition of its first two (a base and a
        /// mark) and for the rest, as the shaper composes them where the face lacks one.
        /// </summary>
        private static bool Supports(FontFace face, ReadOnlySpan<char> cluster)
        {
            if (HasAll(face, cluster)) return true;
            var first = Utf16.CodePointAt(cluster, 0, out var start);
            if (start >= cluster.Length) return false;
            var second = Utf16.CodePointAt(cluster, start, out var units);
            return CharacterData.TryCompose(first, second, out var composite) && face.TryGetGlyph(composite, out _) &&
                HasAll(face, cluster[(start + units)..]);
        }

        private static bool HasAll(FontFace face, ReadOnlySpan<char> text)
        {
            for (var i = 0; i < text.Length;)
            {
                var c = Utf16.CodePointAt(text, i, out var units);
                i += units;
                if (!Has(face, c)) return false;
            }
            return true;
        }

        private static bool Has(FontFace face, int c) => CharacterData.Get(c).IsDefaultIgnorable || face.TryGetGlyph(c, out _);

        /// <summary>Whether the face draws the cluster's first drawn character in color.</summary>
        private static bool IsColor(FontFace face, ReadOnlySpan<char> cluster)
        {
            for (var i = 0; i < cluster.Length;)
            {
                var c = Utf16.CodePointAt(cluster, i, out var units);
                i += units;
                if (CharacterData.Get(c).IsDefaultIgnorable) continue;
                return face.TryGetGlyph(c, out var glyph) && face.IsColorGlyph(glyph);
            }
            return false;
        }
    }
}

/// <summary>A face of a <see cref="FontLibrary.FontChain"/>, and how its family's matching chose it.</summary>
internal readonly record struct FontChainEntry(FontFace Face, FontMatch Match);

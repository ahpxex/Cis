using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace Cis.Updates;

/// <summary>
/// A version as Semantic Versioning 2.0.0 writes it: <c>MAJOR.MINOR.PATCH</c>, then an optional prerelease
/// (<c>-preview.1</c>) and build metadata (<c>+sha.5114f85</c>). Versions are ordered by SemVer's precedence: the three
/// numbers, then a prerelease before its release, prereleases compared identifier by identifier (numbers as numbers,
/// numbers before words, a shorter list first when the rest is equal); build metadata doesn't count.
/// </summary>
/// <remarks>
/// Parsing is strict, as a feed is untrusted: no leading <c>v</c>, no missing parts, no leading zeros in numbers, only
/// <c>[0-9A-Za-z-]</c> in identifiers. Two versions that differ only in build metadata are equal.
/// </remarks>
public sealed class UpdateVersion : IComparable<UpdateVersion>, IEquatable<UpdateVersion>
{
    /// <summary>The longest version text read; anything longer is not a version.</summary>
    public const int MaxLength = 256;

    private readonly string[] _prerelease;

    private UpdateVersion(int major, int minor, int patch, string[] prerelease, string? build, string text)
    {
        Major = major;
        Minor = minor;
        Patch = patch;
        _prerelease = prerelease;
        Build = build;
        Text = text;
    }

    public int Major { get; }

    public int Minor { get; }

    public int Patch { get; }

    /// <summary>The prerelease's dot-separated identifiers (<c>["preview", "1"]</c>); empty for a release.</summary>
    public IReadOnlyList<string> Prerelease => _prerelease;

    /// <summary>The build metadata after <c>+</c>, or null.</summary>
    public string? Build { get; }

    /// <summary>Whether this is a prerelease (it has a prerelease part).</summary>
    public bool IsPrerelease => _prerelease.Length > 0;

    /// <summary>The version as it was written.</summary>
    public string Text { get; }

    /// <summary>Reads <paramref name="text"/> as a version.</summary>
    /// <exception cref="FormatException">It isn't one.</exception>
    public static UpdateVersion Parse(string text) =>
        TryParse(text, out var version) ? version : throw new FormatException($"'{Shorten(text)}' is not a version (MAJOR.MINOR.PATCH, as Semantic Versioning writes it).");

    /// <summary>Reads <paramref name="text"/> as a version; false if it isn't one.</summary>
    public static bool TryParse([NotNullWhen(true)] string? text, [NotNullWhen(true)] out UpdateVersion? version)
    {
        version = null;
        if (string.IsNullOrEmpty(text) || text.Length > MaxLength) return false;
        var span = text.AsSpan();
        string? build = null;
        var plus = span.IndexOf('+');
        if (plus >= 0)
        {
            var metadata = span[(plus + 1)..];
            if (!ValidIdentifiers(metadata, numericRule: false)) return false;
            build = metadata.ToString();
            span = span[..plus];
        }
        var prerelease = Array.Empty<string>();
        var dash = span.IndexOf('-');
        if (dash >= 0)
        {
            var part = span[(dash + 1)..];
            if (!ValidIdentifiers(part, numericRule: true)) return false;
            prerelease = part.ToString().Split('.');
            span = span[..dash];
        }
        Span<Range> parts = stackalloc Range[4];
        if (span.Split(parts, '.') != 3) return false;
        Span<int> numbers = stackalloc int[3];
        for (var i = 0; i < 3; i++)
        {
            if (!TryNumber(span[parts[i]], out numbers[i])) return false;
        }
        version = new UpdateVersion(numbers[0], numbers[1], numbers[2], prerelease, build, text);
        return true;
    }

    /// <summary>A number of the core: digits only, no leading zero unless it is 0, within <see cref="int"/>.</summary>
    private static bool TryNumber(ReadOnlySpan<char> digits, out int value)
    {
        value = 0;
        if (digits.IsEmpty || (digits.Length > 1 && digits[0] == '0')) return false;
        foreach (var c in digits)
        {
            if (!char.IsAsciiDigit(c)) return false;
        }
        return int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out value);
    }

    /// <summary>
    /// Dot-separated identifiers of <c>[0-9A-Za-z-]</c>, none empty; with <paramref name="numericRule"/> (a prerelease),
    /// an all-digit identifier has no leading zero.
    /// </summary>
    private static bool ValidIdentifiers(ReadOnlySpan<char> text, bool numericRule)
    {
        if (text.IsEmpty) return false;
        foreach (var range in text.Split('.'))
        {
            var identifier = text[range];
            if (identifier.IsEmpty) return false;
            var digits = true;
            foreach (var c in identifier)
            {
                if (!char.IsAsciiLetterOrDigit(c) && c != '-') return false;
                digits &= char.IsAsciiDigit(c);
            }
            if (numericRule && digits && identifier.Length > 1 && identifier[0] == '0') return false;
        }
        return true;
    }

    public int CompareTo(UpdateVersion? other)
    {
        if (other is null) return 1;
        var core = Major.CompareTo(other.Major);
        if (core == 0) core = Minor.CompareTo(other.Minor);
        if (core == 0) core = Patch.CompareTo(other.Patch);
        if (core != 0) return core;
        // A release comes after its prereleases.
        if (_prerelease.Length == 0) return other._prerelease.Length == 0 ? 0 : 1;
        if (other._prerelease.Length == 0) return -1;
        var count = Math.Min(_prerelease.Length, other._prerelease.Length);
        for (var i = 0; i < count; i++)
        {
            var order = CompareIdentifiers(_prerelease[i], other._prerelease[i]);
            if (order != 0) return order;
        }
        return _prerelease.Length.CompareTo(other._prerelease.Length);
    }

    /// <summary>Numbers compare as numbers (of any length) and come before words; words compare in ASCII order.</summary>
    private static int CompareIdentifiers(string a, string b)
    {
        var aNumber = IsNumeric(a);
        var bNumber = IsNumeric(b);
        if (aNumber && bNumber)
        {
            // Without leading zeros, a longer number is a larger one.
            return a.Length != b.Length ? a.Length.CompareTo(b.Length) : string.CompareOrdinal(a, b);
        }
        if (aNumber) return -1;
        if (bNumber) return 1;
        return Math.Sign(string.CompareOrdinal(a, b));
    }

    private static bool IsNumeric(string identifier)
    {
        foreach (var c in identifier)
        {
            if (!char.IsAsciiDigit(c)) return false;
        }
        return true;
    }

    public bool Equals(UpdateVersion? other) => CompareTo(other) == 0;

    public override bool Equals(object? obj) => obj is UpdateVersion other && Equals(other);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Major);
        hash.Add(Minor);
        hash.Add(Patch);
        foreach (var identifier in _prerelease) hash.Add(identifier, StringComparer.Ordinal);
        return hash.ToHashCode();
    }

    public override string ToString() => Text;

    public static bool operator ==(UpdateVersion? left, UpdateVersion? right) => left is null ? right is null : left.Equals(right);

    public static bool operator !=(UpdateVersion? left, UpdateVersion? right) => !(left == right);

    public static bool operator <(UpdateVersion? left, UpdateVersion? right) => left is null ? right is not null : left.CompareTo(right) < 0;

    public static bool operator <=(UpdateVersion? left, UpdateVersion? right) => left is null || left.CompareTo(right) <= 0;

    public static bool operator >(UpdateVersion? left, UpdateVersion? right) => left is not null && left.CompareTo(right) > 0;

    public static bool operator >=(UpdateVersion? left, UpdateVersion? right) => left is null ? right is null : left.CompareTo(right) >= 0;

    internal static string Shorten(string? text) => text is null ? "" : text.Length <= 40 ? text : string.Concat(text.AsSpan(0, 40), "…");
}

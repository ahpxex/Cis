using System.Diagnostics.CodeAnalysis;

namespace Cis.Text;

/// <summary>
/// The font data is malformed or uses a format this library does not read. Every problem found while parsing a font
/// or decoding a glyph surfaces as this exception: reads never go outside the data, and malformed input never causes
/// any other exception, a hang or an unbounded allocation.
/// </summary>
public sealed class InvalidFontException : Exception
{
    public InvalidFontException()
    {
    }

    public InvalidFontException(string message) : base(message)
    {
    }

    public InvalidFontException(string message, Exception innerException) : base(message, innerException)
    {
    }

    [DoesNotReturn]
    internal static void Throw(string message) => throw new InvalidFontException(message);
}

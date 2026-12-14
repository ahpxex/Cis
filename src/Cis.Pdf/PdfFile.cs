using System.IO.Compression;
using System.Security.Cryptography;

namespace Cis.Pdf;

/// <summary>
/// The objects of a PDF file as they are written to its stream, in order, and the cross-reference table that finds
/// them. Object numbers are handed out before the objects are written, so an object can refer to one written later;
/// the table is written when every number handed out has its object.
/// </summary>
/// <remarks>
/// The stream is only written forward, so it need not be seekable: offsets are counted as bytes go out. The file's
/// identifier is a hash of everything before the trailer, so the same document always comes out as the same bytes.
/// </remarks>
internal sealed class PdfFile
{
    private readonly Stream _stream;
    private readonly List<long> _offsets = [];
    private readonly IncrementalHash _hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    private readonly PdfBytes _scratch = new();
    private readonly PdfBytes _header = new(32);
    private long _position;

    public PdfFile(Stream stream)
    {
        _stream = stream;
        // A binary file, as the comment of high bytes after the header tells transfer programs.
        Write("%PDF-1.7\n%âãÏÓ\n"u8);
    }

    /// <summary>Hands out the number of an object to be written later.</summary>
    public int Allocate()
    {
        _offsets.Add(-1);
        return _offsets.Count;
    }

    /// <summary>Writes object <paramref name="number"/> holding <paramref name="body"/> (a dictionary, array or value).</summary>
    public void WriteObject(int number, PdfBytes body)
    {
        Begin(number);
        Write(body.Span);
        Write("\nendobj\n"u8);
    }

    /// <summary>
    /// Writes object <paramref name="number"/> as a stream of <paramref name="data"/>, Flate-compressed unless
    /// <paramref name="compress"/> is false. <paramref name="entries"/> holds the dictionary's other entries (no
    /// delimiters); <c>/Length</c> and <c>/Filter</c> are added.
    /// </summary>
    public void WriteStream(int number, PdfBytes entries, ReadOnlySpan<byte> data, bool compress = true)
    {
        var body = data;
        using var compressed = new MemoryStream(compress ? (data.Length / 2) + 64 : 0);
        if (compress)
        {
            using (var zlib = new ZLibStream(compressed, CompressionLevel.SmallestSize, leaveOpen: true)) zlib.Write(data);
            body = compressed.GetBuffer().AsSpan(0, (int)compressed.Length);
        }
        _scratch.Clear();
        _scratch.Open().Bytes(entries.Span);
        if (compress) _scratch.Key("Filter").Name("FlateDecode");
        _scratch.Key("Length").Int(body.Length).Close().Raw("\nstream\n");
        Begin(number);
        Write(_scratch.Span);
        Write(body);
        Write("\nendstream\nendobj\n"u8);
    }

    /// <summary>
    /// Writes the cross-reference table and the trailer naming <paramref name="root"/> and <paramref name="info"/>, and
    /// flushes the stream.
    /// </summary>
    /// <exception cref="InvalidOperationException">An object number handed out was never written.</exception>
    public void Finish(int root, int info)
    {
        var xref = _position;
        var table = new PdfBytes(32 + (20 * _offsets.Count));
        table.Raw("xref\n0 ").Int(_offsets.Count + 1).Raw("\n0000000000 65535 f\r\n");
        for (var i = 0; i < _offsets.Count; i++)
        {
            if (_offsets[i] < 0) throw new InvalidOperationException($"Object {i + 1} was handed out but never written.");
            table.Raw(_offsets[i].ToString("D10", System.Globalization.CultureInfo.InvariantCulture)).Raw(" 00000 n\r\n");
        }
        Write(table.Span);

        Span<byte> id = stackalloc byte[32];
        _hash.GetHashAndReset(id);
        var trailer = new PdfBytes();
        trailer.Raw("trailer\n").Open()
            .Key("Size").Int(_offsets.Count + 1)
            .Key("Root").Ref(root)
            .Key("Info").Ref(info)
            .Key("ID").OpenArray().HexString(id[..16]).HexString(id[..16]).CloseArray()
            .Close().Raw("\nstartxref\n").Int(xref).Raw("\n%%EOF\n");
        _stream.Write(trailer.Span);
        _stream.Flush();
    }

    private void Begin(int number)
    {
        if (number < 1 || number > _offsets.Count) throw new ArgumentOutOfRangeException(nameof(number), number, "The object number was not handed out.");
        if (_offsets[number - 1] >= 0) throw new InvalidOperationException($"Object {number} is already written.");
        _offsets[number - 1] = _position;
        _header.Clear();
        Write(_header.Int(number).Raw(" 0 obj\n").Span);
    }

    private void Write(ReadOnlySpan<byte> bytes)
    {
        _stream.Write(bytes);
        _hash.AppendData(bytes);
        _position += bytes.Length;
    }
}

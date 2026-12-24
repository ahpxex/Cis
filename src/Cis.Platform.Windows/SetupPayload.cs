using System.Buffers.Binary;
using System.Security.Cryptography;

namespace Cis.Platform.Windows;

/// <summary>
/// What makes the app's own executable its installer: the app's folder, zipped, behind the program's end, and a footer
/// saying so. <c>cis-package</c> writes it (this file is compiled into both), and the program, run, finds it in itself
/// (<c>WinSetup</c>).
/// </summary>
/// <remarks>
/// <para>
/// The footer is 64 bytes: <see cref="Magic"/>, the archive's offset in the file and its length (little-endian 64-bit),
/// and its SHA-256, which tells a download cut short or damaged from a whole one (a signature, where the installer has
/// one, says who made it). It ends at a multiple of eight bytes, where an Authenticode signature starts: signing
/// afterwards adds the signature behind it and names the place in the program's header, so the footer is what ends
/// there, or at the file's end when it isn't signed.
/// </para>
/// </remarks>
internal readonly record struct SetupPayload(long Offset, long Length, ReadOnlyMemory<byte> Sha256)
{
    public const int FooterLength = 64;

    /// <summary>The kind and version of the footer, 16 bytes.</summary>
    private static ReadOnlySpan<byte> Magic => "Cis setup app 1\0"u8;

    /// <summary>
    /// The place of a program's signature: its entry in the optional header's data directories
    /// (IMAGE_DIRECTORY_ENTRY_SECURITY) and what that says: the file offset and length of the signature, 0 for none.
    /// </summary>
    /// <exception cref="InvalidDataException"><paramref name="program"/> isn't a Windows program.</exception>
    public static (long Entry, long Offset, long Length) Signature(Stream program)
    {
        Span<byte> dos = stackalloc byte[64];
        program.Position = 0;
        if (program.ReadAtLeast(dos, dos.Length, throwOnEndOfStream: false) < dos.Length || dos[0] != 'M' || dos[1] != 'Z') throw NotAProgram();
        var start = BinaryPrimitives.ReadInt32LittleEndian(dos[60..]);
        if (start < 64) throw NotAProgram();
        // "PE\0\0", the 20-byte file header, and the optional header's magic and directories: 32-bit or 64-bit.
        Span<byte> header = stackalloc byte[24 + 2];
        program.Position = start;
        if (program.ReadAtLeast(header, header.Length, throwOnEndOfStream: false) < header.Length || !header.StartsWith("PE\0\0"u8)) throw NotAProgram();
        var directories = BinaryPrimitives.ReadUInt16LittleEndian(header[24..]) switch
        {
            0x10B => 96,
            0x20B => 112,
            _ => throw NotAProgram(),
        };
        var entry = start + 24L + directories + (4 * 8);
        if (BinaryPrimitives.ReadUInt16LittleEndian(header[20..]) < directories + (5 * 8)) throw NotAProgram();
        Span<byte> security = stackalloc byte[8];
        program.Position = entry;
        if (program.ReadAtLeast(security, security.Length, throwOnEndOfStream: false) < security.Length) throw NotAProgram();
        return (entry, BinaryPrimitives.ReadUInt32LittleEndian(security), BinaryPrimitives.ReadUInt32LittleEndian(security[4..]));
    }

    /// <summary>The app's archive in <paramref name="program"/>; null for a program without one.</summary>
    /// <exception cref="InvalidDataException"><paramref name="program"/> isn't a Windows program, or its footer names a place outside it.</exception>
    public static SetupPayload? Find(Stream program)
    {
        var (_, signature, _) = Signature(program);
        var end = signature != 0 ? signature : program.Length;
        if (end < FooterLength || end > program.Length) return null;
        Span<byte> footer = stackalloc byte[FooterLength];
        program.Position = end - FooterLength;
        program.ReadExactly(footer);
        if (!footer.StartsWith(Magic)) return null;
        var offset = BinaryPrimitives.ReadInt64LittleEndian(footer[16..]);
        var length = BinaryPrimitives.ReadInt64LittleEndian(footer[24..]);
        if (offset <= 0 || length <= 0 || offset > end - FooterLength || length > end - FooterLength - offset) throw new InvalidDataException("The installer is damaged: what it installs is outside it.");
        return new SetupPayload(offset, length, footer[32..].ToArray());
    }

    /// <summary>
    /// Adds <paramref name="archive"/> (read from where it is to its end) and the footer behind <paramref name="program"/>,
    /// a whole program without a signature. A signature it has is taken off first: it is of the program as it was.
    /// </summary>
    /// <exception cref="InvalidDataException"><paramref name="program"/> isn't a Windows program, or its signature isn't at its end.</exception>
    public static SetupPayload Append(Stream program, Stream archive)
    {
        var (entry, signature, signatureLength) = Signature(program);
        if (signature != 0)
        {
            if (signature + signatureLength != program.Length) throw new InvalidDataException("The program's signature isn't at its end.");
            program.SetLength(signature);
            program.Position = entry;
            program.Write(stackalloc byte[8]);
        }
        program.Position = program.Length;
        var offset = program.Position;
        var length = archive.Length - archive.Position;
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[1 << 16];
        for (int read; (read = archive.Read(buffer)) > 0;)
        {
            hash.AppendData(buffer, 0, read);
            program.Write(buffer, 0, read);
        }
        var padding = (8 - (int)(program.Position % 8)) % 8;
        program.Write(new byte[padding]);
        var sha256 = hash.GetHashAndReset();
        Span<byte> footer = stackalloc byte[FooterLength];
        Magic.CopyTo(footer);
        BinaryPrimitives.WriteInt64LittleEndian(footer[16..], offset);
        BinaryPrimitives.WriteInt64LittleEndian(footer[24..], length);
        sha256.CopyTo(footer[32..]);
        program.Write(footer);
        return new SetupPayload(offset, length, sha256);
    }

    private static InvalidDataException NotAProgram() => new("It isn't a Windows program.");
}

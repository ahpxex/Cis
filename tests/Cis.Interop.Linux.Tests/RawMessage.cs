using System.Buffers.Binary;
using System.Text;

namespace Cis.Interop.Linux.Tests;

/// <summary>
/// Writes messages byte by byte, independently of <see cref="DBusMessageWriter"/>, in either byte order: the bytes
/// can be anything, so tests build the malformed messages a peer could send.
/// </summary>
internal sealed class RawMessage
{
    private readonly List<byte> _bytes = [];

    public RawMessage(bool bigEndian = false) => BigEndian = bigEndian;

    public bool BigEndian { get; }

    public int Length => _bytes.Count;

    public RawMessage Byte(byte value)
    {
        _bytes.Add(value);
        return this;
    }

    public RawMessage Bytes(params ReadOnlySpan<byte> values)
    {
        foreach (var value in values) _bytes.Add(value);
        return this;
    }

    /// <summary>Pads with <paramref name="fill"/> (zeros unless a test wants bad padding) to a multiple of <paramref name="alignment"/>.</summary>
    public RawMessage Align(int alignment, byte fill = 0)
    {
        while (_bytes.Count % alignment != 0) _bytes.Add(fill);
        return this;
    }

    public RawMessage UInt32(uint value)
    {
        Align(4);
        Span<byte> bytes = stackalloc byte[4];
        if (BigEndian) BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
        else BinaryPrimitives.WriteUInt32LittleEndian(bytes, value);
        return Bytes(bytes);
    }

    public RawMessage UInt16(ushort value)
    {
        Align(2);
        Span<byte> bytes = stackalloc byte[2];
        if (BigEndian) BinaryPrimitives.WriteUInt16BigEndian(bytes, value);
        else BinaryPrimitives.WriteUInt16LittleEndian(bytes, value);
        return Bytes(bytes);
    }

    public RawMessage UInt64(ulong value)
    {
        Align(8);
        Span<byte> bytes = stackalloc byte[8];
        if (BigEndian) BinaryPrimitives.WriteUInt64BigEndian(bytes, value);
        else BinaryPrimitives.WriteUInt64LittleEndian(bytes, value);
        return Bytes(bytes);
    }

    /// <summary>Marshals <paramref name="value"/> as the specification lays it out, from the specification alone.</summary>
    public RawMessage Value(DBusValue value)
    {
        switch (value.Type)
        {
            case DBusType.Byte: return Byte(value.AsByte());
            case DBusType.Boolean: return UInt32(value.AsBoolean() ? 1u : 0u);
            case DBusType.Int16: return UInt16((ushort)value.AsInt16());
            case DBusType.UInt16: return UInt16(value.AsUInt16());
            case DBusType.Int32: return UInt32((uint)value.AsInt32());
            case DBusType.UInt32: return UInt32(value.AsUInt32());
            case DBusType.Int64: return UInt64((ulong)value.AsInt64());
            case DBusType.UInt64: return UInt64(value.AsUInt64());
            case DBusType.Double: return UInt64(BitConverter.DoubleToUInt64Bits(value.AsDouble()));
            case DBusType.String or DBusType.ObjectPath: return String(value.AsString());
            case DBusType.Signature: return Signature(value.AsString());
            case DBusType.Variant: return Signature(value.AsVariant().Signature).Value(value.AsVariant());
            case DBusType.Struct or DBusType.DictEntry:
                Align(8);
                for (var i = 0; i < value.Count; i++) Value(value[i]);
                return this;
            case DBusType.Array:
                UInt32(0);
                var lengthOffset = Length - 4;
                Align(DBusTypes.Alignment((byte)value.Signature[1]));
                var start = Length;
                for (var i = 0; i < value.Count; i++) Value(value[i]);
                PatchUInt32(lengthOffset, (uint)(Length - start));
                return this;
            default:
                throw new ArgumentException($"No raw layout for \"{value.Signature}\".", nameof(value));
        }
    }

    /// <summary>A string or object path: its length, its bytes as given, and a NUL.</summary>
    public RawMessage String(ReadOnlySpan<byte> utf8)
    {
        UInt32((uint)utf8.Length);
        return Bytes(utf8).Byte(0);
    }

    public RawMessage String(string text) => String(Encoding.UTF8.GetBytes(text));

    public RawMessage Signature(string signature) => Byte((byte)signature.Length).Bytes(Encoding.ASCII.GetBytes(signature)).Byte(0);

    /// <summary>A header field: its code, its variant's signature and a value written by <paramref name="value"/>.</summary>
    public RawMessage Field(byte code, string signature, Action<RawMessage> value)
    {
        Align(8).Byte(code).Signature(signature);
        value(this);
        return this;
    }

    public void PatchUInt32(int offset, uint value)
    {
        Span<byte> bytes = stackalloc byte[4];
        if (BigEndian) BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
        else BinaryPrimitives.WriteUInt32LittleEndian(bytes, value);
        for (var i = 0; i < 4; i++) _bytes[offset + i] = bytes[i];
    }

    public byte[] ToArray() => [.. _bytes];

    /// <summary>
    /// A whole message: the fixed header, the fields <paramref name="fields"/> writes, the padding to 8 and
    /// <paramref name="body"/>.
    /// </summary>
    public static byte[] Message(byte type, Action<RawMessage> fields, ReadOnlySpan<byte> body, bool bigEndian = false, uint serial = 1, byte flags = 0)
    {
        var message = new RawMessage(bigEndian);
        message.Byte(bigEndian ? (byte)'B' : (byte)'l').Byte(type).Byte(flags).Byte(1);
        message.UInt32((uint)body.Length).UInt32(serial);
        var fieldsLengthOffset = message.Length;
        message.UInt32(0);
        fields(message);
        message.PatchUInt32(fieldsLengthOffset, (uint)(message.Length - fieldsLengthOffset - 4));
        message.Align(8);
        return [.. message._bytes, .. body];
    }

    /// <summary>A signal from <c>/</c>, <c>a.b.C</c>, with <paramref name="signature"/> and <paramref name="body"/>.</summary>
    public static byte[] Signal(string signature, ReadOnlySpan<byte> body, bool bigEndian = false) =>
        Message(4, fields => SignalFields(fields, signature), body, bigEndian);

    public static void SignalFields(RawMessage fields, string signature)
    {
        fields.Field(1, "o", f => f.String("/"));
        fields.Field(2, "s", f => f.String("a.b"));
        fields.Field(3, "s", f => f.String("C"));
        if (signature.Length > 0) fields.Field(8, "g", f => f.Signature(signature));
    }

    /// <summary>A body (starting at an 8-aligned offset) written by <paramref name="write"/>.</summary>
    public static byte[] Body(Action<RawMessage> write, bool bigEndian = false)
    {
        var body = new RawMessage(bigEndian);
        write(body);
        return body.ToArray();
    }
}

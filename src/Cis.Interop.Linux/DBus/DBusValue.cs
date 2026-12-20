using System.Globalization;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Cis.Interop.Linux;

/// <summary>
/// A D-Bus value of any type, with its signature: what a variant holds, and what <see cref="DBusMessageReader.ReadValue(ReadOnlySpan{byte})"/>
/// reads when the reader doesn't know the type ahead (property maps, portal results).
/// </summary>
/// <remarks>
/// Numbers and booleans are stored in the value itself; strings, object paths and signatures as strings; an array of
/// bytes as a byte array; other arrays, structs and dictionary entries as an array of their items; a variant as the
/// value it holds; a Unix file descriptor as the handle that owns it. The accessors throw
/// <see cref="InvalidCastException"/> when the value isn't of their type: check <see cref="Signature"/> first when the
/// value came from a peer.
/// </remarks>
internal readonly struct DBusValue : IEquatable<DBusValue>
{
    private readonly string? _signature;
    private readonly ulong _bits;
    private readonly object? _object;

    private DBusValue(string signature, ulong bits, object? value)
    {
        _signature = signature;
        _bits = bits;
        _object = value;
    }

    /// <summary>The value's type as a signature of one complete type, such as <c>s</c>, <c>a{sv}</c> or <c>(ddd)</c>.</summary>
    public string Signature => _signature ?? throw new InvalidOperationException("The DBusValue is default: it holds no value.");

    /// <summary>The kind of value: the first character of its <see cref="Signature"/>.</summary>
    public DBusType Type => _signature is null ? DBusType.Invalid : (DBusType)_signature[0];

    /// <summary>Whether this is the default value, which holds nothing.</summary>
    public bool IsDefault => _signature is null;

    public static DBusValue Byte(byte value) => new("y", value, null);

    public static DBusValue Boolean(bool value) => new("b", value ? 1UL : 0UL, null);

    public static DBusValue Int16(short value) => new("n", (ushort)value, null);

    public static DBusValue UInt16(ushort value) => new("q", value, null);

    public static DBusValue Int32(int value) => new("i", (uint)value, null);

    public static DBusValue UInt32(uint value) => new("u", value, null);

    public static DBusValue Int64(long value) => new("x", (ulong)value, null);

    public static DBusValue UInt64(ulong value) => new("t", value, null);

    public static DBusValue Double(double value) => new("d", BitConverter.DoubleToUInt64Bits(value), null);

    /// <summary>A string: valid UTF-16 (it is sent as UTF-8) with no NUL character.</summary>
    public static DBusValue String(string value)
    {
        DBusMessageWriter.ValidateString(value, nameof(value));
        return new("s", 0, value);
    }

    public static DBusValue ObjectPath(string value)
    {
        DBusNames.ValidateObjectPath(value, nameof(value));
        return new("o", 0, value);
    }

    /// <summary>A value of type signature (<c>g</c>) holding <paramref name="value"/>.</summary>
    public static DBusValue SignatureValue(string value)
    {
        DBusSignature.Validate(value, nameof(value));
        return new("g", 0, value);
    }

    /// <summary>A Unix file descriptor; writing the value sends a duplicate, so <paramref name="handle"/> stays the caller's.</summary>
    public static DBusValue UnixFd(SafeFileHandle handle)
    {
        ArgumentNullException.ThrowIfNull(handle);
        return new("h", 0, handle);
    }

    /// <summary>A variant holding <paramref name="value"/>.</summary>
    public static DBusValue Variant(DBusValue value)
    {
        if (value.IsDefault) throw new ArgumentException("A variant can't hold the default DBusValue.", nameof(value));
        if (value.Depth >= DBusSignature.MaxValueDepth) throw new ArgumentException("The variant would nest containers too deeply.", nameof(value));
        return new("v", 0, new[] { value });
    }

    /// <summary>A struct of <paramref name="fields"/> (at least one).</summary>
    public static DBusValue Struct(params ReadOnlySpan<DBusValue> fields)
    {
        if (fields.IsEmpty) throw new ArgumentException("A struct has at least one field.", nameof(fields));
        var signature = new StringBuilder("(");
        foreach (var field in fields)
        {
            if (field.IsDefault) throw new ArgumentException("A struct's field can't be the default DBusValue.", nameof(fields));
            signature.Append(field.Signature);
        }
        signature.Append(')');
        return Checked(new DBusValue(signature.ToString(), 0, fields.ToArray()), nameof(fields));
    }

    /// <summary>A dictionary entry, to put in an array: a basic-typed key and any value.</summary>
    public static DBusValue DictEntry(DBusValue key, DBusValue value)
    {
        if (key.IsDefault || !DBusTypes.IsBasic((byte)key.Type)) throw new ArgumentException("A dictionary key is a basic type.", nameof(key));
        if (value.IsDefault) throw new ArgumentException("A dictionary value can't be the default DBusValue.", nameof(value));
        return Checked(new DBusValue("{" + key.Signature + value.Signature + "}", 0, new[] { key, value }), nameof(value));
    }

    /// <summary>An array of <paramref name="items"/>, each of type <paramref name="elementSignature"/>, which may be empty.</summary>
    public static DBusValue Array(string elementSignature, params ReadOnlySpan<DBusValue> items)
    {
        ArgumentNullException.ThrowIfNull(elementSignature);
        var signature = "a" + elementSignature;
        if (!DBusSignature.IsSingleCompleteType(signature)) throw new ArgumentException($"\"{elementSignature}\" isn't a valid element type.", nameof(elementSignature));
        foreach (var item in items)
            if (item.IsDefault || item.Signature != elementSignature) throw new ArgumentException($"Every item of an array of \"{elementSignature}\" is of that type.", nameof(items));
        if (elementSignature == "y")
        {
            var bytes = new byte[items.Length];
            for (var i = 0; i < bytes.Length; i++) bytes[i] = items[i].AsByte();
            return new(signature, 0, bytes);
        }
        return Checked(new DBusValue(signature, 0, items.ToArray()), nameof(items));
    }

    /// <summary>An array of bytes (<c>ay</c>).</summary>
    public static DBusValue Bytes(ReadOnlySpan<byte> bytes) => new("ay", 0, bytes.ToArray());

    /// <summary>An array of strings (<c>as</c>).</summary>
    public static DBusValue StringArray(params ReadOnlySpan<string> strings)
    {
        var items = new DBusValue[strings.Length];
        for (var i = 0; i < items.Length; i++) items[i] = String(strings[i]);
        return new("as", 0, items);
    }

    /// <summary>A dictionary of strings to variants (<c>a{sv}</c>), the usual shape of property maps and options.</summary>
    public static DBusValue Dictionary(params ReadOnlySpan<KeyValuePair<string, DBusValue>> entries)
    {
        var items = new DBusValue[entries.Length];
        for (var i = 0; i < items.Length; i++) items[i] = DictEntry(String(entries[i].Key), Variant(entries[i].Value));
        return new("a{sv}", 0, items);
    }

    internal static DBusValue FromRead(string signature, ulong bits, object? value) => new(signature, bits, value);

    public byte AsByte() => (byte)Bits(DBusType.Byte);

    public bool AsBoolean() => Bits(DBusType.Boolean) != 0;

    public short AsInt16() => (short)Bits(DBusType.Int16);

    public ushort AsUInt16() => (ushort)Bits(DBusType.UInt16);

    public int AsInt32() => (int)Bits(DBusType.Int32);

    public uint AsUInt32() => (uint)Bits(DBusType.UInt32);

    public long AsInt64() => (long)Bits(DBusType.Int64);

    public ulong AsUInt64() => Bits(DBusType.UInt64);

    public double AsDouble() => BitConverter.UInt64BitsToDouble(Bits(DBusType.Double));

    /// <summary>The text of a string, object path or signature.</summary>
    public string AsString() => Type is DBusType.String or DBusType.ObjectPath or DBusType.Signature
        ? (string)_object!
        : throw Mismatch("a string, object path or signature");

    /// <summary>The handle of a Unix file descriptor; it belongs to this value's owner.</summary>
    public SafeFileHandle AsUnixFd() => Type == DBusType.UnixFd ? (SafeFileHandle)_object! : throw Mismatch("a Unix file descriptor");

    /// <summary>The value a variant holds.</summary>
    public DBusValue AsVariant() => Type == DBusType.Variant ? ((DBusValue[])_object!)[0] : throw Mismatch("a variant");

    /// <summary>The value with any variants around it taken off.</summary>
    public DBusValue WithoutVariants()
    {
        var value = this;
        while (value.Type == DBusType.Variant) value = value.AsVariant();
        return value;
    }

    /// <summary>The bytes of an array of bytes.</summary>
    public ReadOnlySpan<byte> AsBytes() => _signature == "ay" ? (byte[])_object! : throw Mismatch("an array of bytes");

    /// <summary>The number of items of an array, or of fields of a struct or dictionary entry.</summary>
    public int Count => _object switch
    {
        byte[] bytes => bytes.Length,
        DBusValue[] items when Type is DBusType.Array or DBusType.Struct or DBusType.DictEntry => items.Length,
        _ => throw Mismatch("an array, struct or dictionary entry"),
    };

    /// <summary>An array's item, or a struct's or dictionary entry's field (0 the key, 1 the value).</summary>
    public DBusValue this[int index] => _object switch
    {
        byte[] bytes => Byte(bytes[index]),
        DBusValue[] items when Type is DBusType.Array or DBusType.Struct or DBusType.DictEntry => items[index],
        _ => throw Mismatch("an array, struct or dictionary entry"),
    };

    /// <summary>
    /// In a dictionary (an array of entries) keyed by strings, object paths or signatures, the value of
    /// <paramref name="key"/>: of an <c>a{sv}</c>, the variant, whose <see cref="AsVariant"/> is the value.
    /// </summary>
    public bool TryGetValue(string key, out DBusValue value)
    {
        if (Type != DBusType.Array || _signature!.Length < 2 || _signature[1] != '{' || _signature[2] is not ('s' or 'o' or 'g'))
            throw Mismatch("a dictionary keyed by strings");
        foreach (var entry in (DBusValue[])_object!)
        {
            var entryFields = (DBusValue[])entry._object!;
            if ((string)entryFields[0]._object! == key)
            {
                value = entryFields[1];
                return true;
            }
        }
        value = default;
        return false;
    }

    /// <summary>How deeply this value's containers nest (0 for a basic value).</summary>
    internal int Depth
    {
        get
        {
            if (_object is not DBusValue[] items) return Type == DBusType.Array ? 1 : 0;
            var deepest = 0;
            foreach (var item in items) deepest = Math.Max(deepest, item.Depth);
            return deepest + 1;
        }
    }

    public bool Equals(DBusValue other)
    {
        if (_signature != other._signature) return false;
        return _object switch
        {
            null => _bits == other._bits,
            string text => text == (string)other._object!,
            byte[] bytes => bytes.AsSpan().SequenceEqual((byte[])other._object!),
            DBusValue[] items => items.AsSpan().SequenceEqual((DBusValue[])other._object!),
            _ => ReferenceEquals(_object, other._object),
        };
    }

    public override bool Equals(object? obj) => obj is DBusValue other && Equals(other);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(_signature);
        switch (_object)
        {
            case null: hash.Add(_bits); break;
            case string text: hash.Add(text); break;
            case byte[] bytes: hash.AddBytes(bytes); break;
            case DBusValue[] items:
                foreach (var item in items) hash.Add(item);
                break;
            default: hash.Add(_object); break;
        }
        return hash.ToHashCode();
    }

    public static bool operator ==(DBusValue left, DBusValue right) => left.Equals(right);

    public static bool operator !=(DBusValue left, DBusValue right) => !left.Equals(right);

    /// <summary>The value written out as GLib prints a GVariant: <c>&lt;'dark'&gt;</c>, <c>[1, 2]</c>, <c>{'key': &lt;true&gt;}</c>.</summary>
    public override string ToString()
    {
        if (IsDefault) return "(default)";
        var text = new StringBuilder();
        Append(text);
        return text.ToString();
    }

    private void Append(StringBuilder text)
    {
        switch (Type)
        {
            case DBusType.Boolean: text.Append(AsBoolean() ? "true" : "false"); break;
            case DBusType.Byte or DBusType.UInt16 or DBusType.UInt32 or DBusType.UInt64:
                text.Append(_bits.ToString(CultureInfo.InvariantCulture));
                break;
            case DBusType.Int16: text.Append(AsInt16().ToString(CultureInfo.InvariantCulture)); break;
            case DBusType.Int32: text.Append(AsInt32().ToString(CultureInfo.InvariantCulture)); break;
            case DBusType.Int64: text.Append(AsInt64().ToString(CultureInfo.InvariantCulture)); break;
            case DBusType.Double: text.Append(AsDouble().ToString("R", CultureInfo.InvariantCulture)); break;
            case DBusType.String: text.Append('\'').Append((string)_object!).Append('\''); break;
            case DBusType.ObjectPath: text.Append("objectpath '").Append((string)_object!).Append('\''); break;
            case DBusType.Signature: text.Append("signature '").Append((string)_object!).Append('\''); break;
            case DBusType.UnixFd: text.Append("handle"); break;
            case DBusType.Variant:
                text.Append('<');
                AsVariant().Append(text);
                text.Append('>');
                break;
            case DBusType.Struct: AppendItems(text, '(', ')'); break;
            case DBusType.DictEntry:
                var fields = (DBusValue[])_object!;
                fields[0].Append(text);
                text.Append(": ");
                fields[1].Append(text);
                break;
            default:
                if (_object is byte[] bytes) text.Append("b'").Append(Convert.ToHexString(bytes)).Append('\'');
                else if (_signature![1] == '{') AppendItems(text, '{', '}');
                else AppendItems(text, '[', ']');
                break;
        }
    }

    private void AppendItems(StringBuilder text, char open, char close)
    {
        text.Append(open);
        var items = (DBusValue[])_object!;
        for (var i = 0; i < items.Length; i++)
        {
            if (i > 0) text.Append(", ");
            items[i].Append(text);
        }
        text.Append(close);
    }

    private ulong Bits(DBusType type) => Type == type && _object is null ? _bits : throw Mismatch(type.ToString());

    private InvalidCastException Mismatch(string expected) =>
        new($"The D-Bus value is of type \"{_signature ?? "(default)"}\", not {expected}.");

    /// <summary>Throws unless a container built from parts nests within the limits a signature allows.</summary>
    private static DBusValue Checked(DBusValue value, string parameterName)
    {
        // A dictionary entry only exists as an array's element, so its type is checked as the smallest array of it.
        var signature = value.Type == DBusType.DictEntry ? "a" + value.Signature : value.Signature;
        if (!DBusSignature.IsSingleCompleteType(signature))
            throw new ArgumentException($"The value's type, \"{value.Signature}\", isn't a valid D-Bus type (too long or nested too deeply).", parameterName);
        if (value.Depth > DBusSignature.MaxValueDepth) throw new ArgumentException("The value nests containers too deeply.", parameterName);
        return value;
    }
}

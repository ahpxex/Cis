using System.Text;

namespace Cis.Interop.Linux.Tests;

/// <summary>Random D-Bus types and values of them, every type but descriptors, nested within the limits.</summary>
internal sealed class RandomValues(Random random)
{
    private const string BasicTypes = "ybnqiuxtdsog";

    /// <summary>A random single complete type that leaves <paramref name="depthLeft"/> levels for its values.</summary>
    public string Signature(int depthLeft = 6)
    {
        var choice = random.Next(depthLeft <= 0 ? 12 : 17);
        if (choice < 12) return BasicTypes[choice].ToString();
        switch (choice)
        {
            case 12:
                return "v";
            case 13:
            case 14:
                return "a" + Signature(depthLeft - 1);
            case 15:
                return "a{" + BasicTypes[random.Next(BasicTypes.Length)] + Signature(depthLeft - 2) + "}";
            default:
                var fields = new StringBuilder("(");
                for (var i = random.Next(1, 4); i > 0; i--) fields.Append(Signature(depthLeft - 1));
                return fields.Append(')').ToString();
        }
    }

    /// <summary>A random value of <paramref name="signature"/>, one complete type.</summary>
    public DBusValue Value(string signature, int depthLeft = 8)
    {
        switch (signature[0])
        {
            case 'y': return DBusValue.Byte((byte)random.Next(256));
            case 'b': return DBusValue.Boolean(random.Next(2) == 1);
            case 'n': return DBusValue.Int16((short)random.Next(short.MinValue, short.MaxValue + 1));
            case 'q': return DBusValue.UInt16((ushort)random.Next(ushort.MaxValue + 1));
            case 'i': return DBusValue.Int32(random.Next(int.MinValue, int.MaxValue));
            case 'u': return DBusValue.UInt32((uint)random.NextInt64(uint.MaxValue + 1L));
            case 'x': return DBusValue.Int64(random.NextInt64(long.MinValue, long.MaxValue));
            case 't': return DBusValue.UInt64((ulong)random.NextInt64(long.MinValue, long.MaxValue));
            case 'd': return DBusValue.Double(BitConverter.Int64BitsToDouble(random.NextInt64(long.MinValue, long.MaxValue)));
            case 's': return DBusValue.String(Text());
            case 'o': return DBusValue.ObjectPath(ObjectPath());
            case 'g': return DBusValue.SignatureValue(random.Next(4) == 0 ? "" : Signature(3));
            case 'v':
                var inner = depthLeft <= 1 ? "y" : Signature(Math.Min(4, depthLeft - 2));
                return DBusValue.Variant(Value(inner, depthLeft - 1));
            case 'a':
                var element = signature[1..];
                if (element == "y")
                {
                    var bytes = new byte[random.Next(6)];
                    random.NextBytes(bytes);
                    return DBusValue.Bytes(bytes);
                }
                var items = new DBusValue[random.Next(depthLeft <= 1 ? 1 : 4)];
                for (var i = 0; i < items.Length; i++) items[i] = Value(element, depthLeft - 1);
                return DBusValue.Array(element, items);
            case '{':
                var keyEnd = 2;
                var valueSignature = signature[keyEnd..^1];
                return DBusValue.DictEntry(Value(signature[1].ToString(), depthLeft - 1), Value(valueSignature, depthLeft - 1));
            case '(':
                var fields = new List<DBusValue>();
                for (var start = 1; start < signature.Length - 1;)
                {
                    var end = DBusSignature.CompleteTypeEnd(signature, start);
                    fields.Add(Value(signature[start..end], depthLeft - 1));
                    start = end;
                }
                return DBusValue.Struct([.. fields]);
            default:
                throw new ArgumentException($"No random values of \"{signature}\".", nameof(signature));
        }
    }

    /// <summary>Text of random characters, from ASCII to astral, none NUL.</summary>
    private string Text()
    {
        var text = new StringBuilder();
        for (var i = random.Next(8); i > 0; i--)
        {
            var range = random.Next(4);
            var codePoint = range switch
            {
                0 => random.Next(1, 0x80),
                1 => random.Next(0x80, 0x800),
                2 => random.Next(0x800, 0xd800),
                _ => random.Next(0x10000, 0x110000),
            };
            text.Append(char.ConvertFromUtf32(codePoint));
        }
        return text.ToString();
    }

    private string ObjectPath()
    {
        if (random.Next(4) == 0) return "/";
        var path = new StringBuilder();
        const string Characters = "abcXYZ019_";
        for (var element = random.Next(1, 4); element > 0; element--)
        {
            path.Append('/');
            for (var i = random.Next(1, 5); i > 0; i--) path.Append(Characters[random.Next(Characters.Length)]);
        }
        return path.ToString();
    }
}

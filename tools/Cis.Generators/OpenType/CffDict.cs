namespace Cis.Generators.OpenType;

/// <summary>What a DICT operator's operands are, as fontTools' <c>cffLib</c> types them.</summary>
internal enum CffArgument
{
    /// <summary>One number (or, in CFF2, a blend list).</summary>
    Number,

    /// <summary>A string, written as its string id.</summary>
    Sid,

    /// <summary>Numbers, each written as itself.</summary>
    Array,

    /// <summary>Numbers, each written as the difference from the one before (or, in CFF2, blend lists).</summary>
    Delta,

    /// <summary>Two numbers (the private DICT's size and offset).</summary>
    NumberPair,

    /// <summary>The registry and ordering strings and the supplement number of a CID font.</summary>
    Ros,
}

/// <summary>A DICT operator: its name in fontTools, its opcode, its operands and its default.</summary>
internal sealed record CffOperator(string Name, byte[] Opcode, CffArgument Argument, object? Default);

/// <summary>
/// The DICTs of CFF and CFF2, their operators in the order fontTools 4.63 writes them (<c>topDictOperators</c>,
/// <c>privateDictOperators</c> and their CFF2 forms in <c>cffLib/__init__.py</c>), and how it writes their values
/// (<c>DictCompiler</c>): values equal to the default are left out, the rest written in that order.
/// </summary>
/// <remarks>
/// Values are boxed as fontTools holds them, since the type decides the bytes: <see cref="int"/> or
/// <see cref="double"/> for a number (an integer is written as one, a double as a real even when whole), a
/// <see cref="string"/> for a string, an <c>object[]</c> of numbers for an array or delta, an <c>object[][]</c> of blend
/// lists (each the default and a delta per region) for a blended delta, and an <c>int[]</c> for a pair.
/// </remarks>
internal static class CffDict
{
    private static readonly double[] s_defaultMatrix = [0.001, 0, 0, 0.001, 0, 0];

    public static readonly CffOperator[] Top =
    [
        new("maxstack", [25], CffArgument.Number, null),
        new("ROS", [12, 30], CffArgument.Ros, null),
        new("SyntheticBase", [12, 20], CffArgument.Number, null),
        new("version", [0], CffArgument.Sid, null),
        new("Notice", [1], CffArgument.Sid, null),
        new("Copyright", [12, 0], CffArgument.Sid, null),
        new("FullName", [2], CffArgument.Sid, null),
        new("FontName", [12, 38], CffArgument.Sid, null),
        new("FamilyName", [3], CffArgument.Sid, null),
        new("Weight", [4], CffArgument.Sid, null),
        new("isFixedPitch", [12, 1], CffArgument.Number, 0),
        new("ItalicAngle", [12, 2], CffArgument.Number, 0),
        new("UnderlinePosition", [12, 3], CffArgument.Number, -100),
        new("UnderlineThickness", [12, 4], CffArgument.Number, 50),
        new("PaintType", [12, 5], CffArgument.Number, 0),
        new("CharstringType", [12, 6], CffArgument.Number, 2),
        new("FontMatrix", [12, 7], CffArgument.Array, s_defaultMatrix),
        new("UniqueID", [13], CffArgument.Number, null),
        new("FontBBox", [5], CffArgument.Array, new[] { 0, 0, 0, 0 }),
        new("StrokeWidth", [12, 8], CffArgument.Number, 0),
        new("XUID", [14], CffArgument.Array, null),
        new("PostScript", [12, 21], CffArgument.Sid, null),
        new("BaseFontName", [12, 22], CffArgument.Sid, null),
        new("BaseFontBlend", [12, 23], CffArgument.Delta, null),
        new("CIDFontVersion", [12, 31], CffArgument.Number, 0),
        new("CIDFontRevision", [12, 32], CffArgument.Number, 0),
        new("CIDFontType", [12, 33], CffArgument.Number, 0),
        new("CIDCount", [12, 34], CffArgument.Number, 8720),
        new("charset", [15], CffArgument.Number, null),
        new("UIDBase", [12, 35], CffArgument.Number, null),
        new("Encoding", [16], CffArgument.Number, 0),
        new("Private", [18], CffArgument.NumberPair, null),
        new("FDSelect", [12, 37], CffArgument.Number, null),
        new("FDArray", [12, 36], CffArgument.Number, null),
        new("CharStrings", [17], CffArgument.Number, null),
        new("VarStore", [24], CffArgument.Number, null),
    ];

    public static readonly CffOperator[] Top2 =
    [
        .. Top.Where(o => o.Name is "maxstack" or "FontMatrix" or "FDSelect" or "FDArray" or "CharStrings" or "VarStore"),
    ];

    /// <summary>A CFF2 font DICT: only its private DICT is written (<c>FontDict.orderCFF2</c>).</summary>
    public static readonly CffOperator[] FontDict2 = [.. Top.Where(o => o.Name == "Private")];

    public static readonly CffOperator[] Private =
    [
        new("vsindex", [22], CffArgument.Number, null),
        new("BlueValues", [6], CffArgument.Delta, null),
        new("OtherBlues", [7], CffArgument.Delta, null),
        new("FamilyBlues", [8], CffArgument.Delta, null),
        new("FamilyOtherBlues", [9], CffArgument.Delta, null),
        new("BlueScale", [12, 9], CffArgument.Number, 0.039625),
        new("BlueShift", [12, 10], CffArgument.Number, 7),
        new("BlueFuzz", [12, 11], CffArgument.Number, 1),
        new("StdHW", [10], CffArgument.Number, null),
        new("StdVW", [11], CffArgument.Number, null),
        new("StemSnapH", [12, 12], CffArgument.Delta, null),
        new("StemSnapV", [12, 13], CffArgument.Delta, null),
        new("ForceBold", [12, 14], CffArgument.Number, 0),
        new("ForceBoldThreshold", [12, 15], CffArgument.Number, null),
        new("lenIV", [12, 16], CffArgument.Number, null),
        new("LanguageGroup", [12, 17], CffArgument.Number, 0),
        new("ExpansionFactor", [12, 18], CffArgument.Number, 0.06),
        new("initialRandomSeed", [12, 19], CffArgument.Number, 0),
        new("defaultWidthX", [20], CffArgument.Number, 0),
        new("nominalWidthX", [21], CffArgument.Number, 0),
        new("Subrs", [19], CffArgument.Number, null),
    ];

    public static readonly CffOperator[] Private2 =
    [
        .. Private.Where(o => o.Name is not ("ForceBold" or "ForceBoldThreshold" or "lenIV" or "initialRandomSeed" or "defaultWidthX" or "nominalWidthX")),
    ];

    /// <summary>The blend operator, which ends a blend list in a CFF2 DICT.</summary>
    private const byte BlendOperator = 23;

    /// <summary>How many operands a blend in a private DICT may put on the stack (<c>maxStackLimit</c>).</summary>
    private const int MaxBlendStack = 513;

    /// <summary>
    /// The values of <paramref name="values"/> that the DICT writes: those of its operators that differ from the
    /// default (<c>DictCompiler.__init__</c>).
    /// </summary>
    public static Dictionary<string, object> Raw(IReadOnlyList<CffOperator> operators, IReadOnlyDictionary<string, object> values)
    {
        foreach (var name in values.Keys)
            if (!operators.Any(o => o.Name == name)) throw new GeneratorException($"no DICT operator '{name}'");
        var raw = new Dictionary<string, object>(StringComparer.Ordinal);
        foreach (var op in operators)
        {
            if (!values.TryGetValue(op.Name, out var value)) continue;
            if (op.Default is not null && Same(value, op.Default)) continue;
            raw[op.Name] = value;
        }
        return raw;
    }

    /// <summary>The DICT's bytes: each value in <paramref name="raw"/>, in the operators' order.</summary>
    public static byte[] Compile(IReadOnlyList<CffOperator> operators, IReadOnlyDictionary<string, object> raw, Func<string, int>? sid, bool blends)
    {
        var data = new List<byte>();
        foreach (var op in operators)
        {
            if (!raw.TryGetValue(op.Name, out var value)) continue;
            switch (op.Argument)
            {
                case CffArgument.Number:
                    data.AddRange(NumberArgument(value));
                    break;
                case CffArgument.Sid:
                    data.AddRange(CffEncoding.IntDict(Sid(sid, (string)value)));
                    break;
                case CffArgument.Array:
                    foreach (var item in (System.Collections.IEnumerable)value) data.AddRange(NumberArgument(item));
                    break;
                case CffArgument.Delta:
                    data.AddRange(Delta(value, blends ? MaxBlendStack : 0));
                    break;
                case CffArgument.NumberPair:
                    var pair = (int[])value;
                    data.AddRange(CffEncoding.IntDict(pair[0]));
                    data.AddRange(CffEncoding.IntDict(pair[1]));
                    break;
                case CffArgument.Ros:
                    var ros = (object[])value;
                    data.AddRange(CffEncoding.IntDict(Sid(sid, (string)ros[0])));
                    data.AddRange(CffEncoding.IntDict(Sid(sid, (string)ros[1])));
                    data.AddRange(NumberArgument(ros[2]));
                    break;
            }
            data.AddRange(op.Opcode);
        }
        return [.. data];
    }

    private static int Sid(Func<string, int>? sid, string text) =>
        sid is null ? throw new GeneratorException($"a string in a CFF2 DICT: {text}") : sid(text);

    /// <summary>A number, or a blend list (the default, then a delta per region) followed by 1 and blend.</summary>
    private static byte[] NumberArgument(object value)
    {
        if (value is not object[] blend) return CffEncoding.Number(value);
        return [.. blend.SelectMany(CffEncoding.Number), .. CffEncoding.IntDict(1), BlendOperator];
    }

    private static byte[] Delta(object value, int maxBlendStack)
    {
        if (value is object[][] blends) return [.. DeltaBlend(blends, maxBlendStack)];
        var numbers = (object[])value;
        var data = new List<byte>();
        object last = 0;
        foreach (var v in numbers)
        {
            data.AddRange(CffEncoding.Number(Subtract(v, last)));
            last = v;
        }
        return [.. data];
    }

    /// <summary>
    /// Blend lists as <c>arg_delta_blend</c> writes them: the defaults relative to each other, then every list's
    /// deltas, the count and blend; split into runs when they would overflow the stack.
    /// </summary>
    private static List<byte> DeltaBlend(object[][] value, int maxBlendStack)
    {
        var masters = value[0].Length;
        var count = value.Length;
        var output = new List<byte>();
        if (count * masters + 1 > maxBlendStack)
        {
            var perRun = (maxBlendStack - 1) / masters;
            var rest = value;
            while (true)
            {
                var n = Math.Min(rest.Length, perRun);
                if (n == 0) break;
                output.AddRange(DeltaBlend(rest[..n], maxBlendStack));
                rest = rest[n..];
            }
            return output;
        }
        var relative = new List<object>();
        object previous = 0;
        foreach (var list in value)
        {
            relative.Add(Subtract(list[0], previous));
            previous = list[0];
        }
        foreach (var list in value) relative.AddRange(list.Skip(1));
        foreach (var number in relative) output.AddRange(CffEncoding.Number(number));
        output.AddRange(CffEncoding.Number(count));
        output.Add(BlendOperator);
        return output;
    }

    /// <summary>a - b, an integer when both are.</summary>
    private static object Subtract(object a, object b) => (a, b) switch
    {
        (int x, int y) => (object)(x - y),
        _ => Convert.ToDouble(a, System.Globalization.CultureInfo.InvariantCulture) - Convert.ToDouble(b, System.Globalization.CultureInfo.InvariantCulture),
    };

    /// <summary>Python's <c>==</c> between values: numbers by value, sequences item by item.</summary>
    public static bool Same(object a, object b)
    {
        if (a is string || b is string) return Equals(a, b);
        if (a is System.Collections.IEnumerable listA && b is System.Collections.IEnumerable listB)
        {
            var x = listA.Cast<object>().ToList();
            var y = listB.Cast<object>().ToList();
            return x.Count == y.Count && x.Zip(y).All(p => Same(p.First, p.Second));
        }
        if (a is System.Collections.IEnumerable || b is System.Collections.IEnumerable) return false;
        return Convert.ToDouble(a, System.Globalization.CultureInfo.InvariantCulture) == Convert.ToDouble(b, System.Globalization.CultureInfo.InvariantCulture);
    }
}

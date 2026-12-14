namespace Cis.Generators.OpenType;

/// <summary>A variation axis of fvar: its tag, range and default, and the id of its name.</summary>
internal readonly record struct VariationAxis(string Tag, double Minimum, double Default, double Maximum, int NameId);

/// <summary>A named instance of fvar: the ids of its style and PostScript names (0xFFFF for none), and where it is on each axis.</summary>
internal sealed record NamedInstance(int SubfamilyNameId, int PostScriptNameId, IReadOnlyDictionary<string, double> Coordinates);

/// <summary>The variation tables as fontTools 4.63 compiles them.</summary>
internal static class FontVariations
{
    /// <summary>
    /// fvar: the axes, then the instances, each with its coordinates in the order of the axes and its PostScript name
    /// id when any instance has one (fontTools' <c>table__f_v_a_r.compile</c>).
    /// </summary>
    public static byte[] Fvar(IReadOnlyList<VariationAxis> axes, IReadOnlyList<NamedInstance>? instances = null)
    {
        instances ??= [];
        var postScriptNames = instances.Any(i => i.PostScriptNameId != 0xFFFF);
        var data = new ByteWriter()
            .U32(0x00010000).U16(16).U16(2).U16(axes.Count).U16(20)
            .U16(instances.Count).U16(4 + 4 * axes.Count + (postScriptNames ? 2 : 0));
        foreach (var axis in axes)
            data.Tag(axis.Tag).Fixed(axis.Minimum).Fixed(axis.Default).Fixed(axis.Maximum).U16(0).U16(axis.NameId);
        foreach (var instance in instances)
        {
            data.U16(instance.SubfamilyNameId).U16(0);
            foreach (var axis in axes) data.Fixed(instance.Coordinates[axis.Tag]);
            if (postScriptNames) data.U16(instance.PostScriptNameId);
        }
        return data.ToArray();
    }
}

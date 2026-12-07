namespace Cis.Text;

/// <summary>Reads GPOS subtables. Ported from HarfBuzz's <c>OT/Layout/GPOS</c>, whose behavior the subtables keep.</summary>
internal static class PositioningSubtables
{
    /// <summary>Reads a subtable of lookup type <paramref name="type"/>; null for a type or format that is unknown.</summary>
    public static LookupSubtable? Read(LayoutReader reader, int type, int offset)
    {
        var format = reader.Data.U16(offset);
        return (type, format) switch
        {
            (1, 1 or 2) => new SinglePositioning(reader, offset, format),
            (2, 1) => new PairPositioningByGlyph(reader, offset),
            (2, 2) => new PairPositioningByClass(reader, offset),
            (3, 1) => new CursivePositioning(reader, offset),
            (4, 1) => new MarkPositioning(reader, offset, MarkPositioning.Kind.Base),
            (5, 1) => new MarkPositioning(reader, offset, MarkPositioning.Kind.Ligature),
            (6, 1) => new MarkPositioning(reader, offset, MarkPositioning.Kind.Mark),
            (7, 1 or 2 or 3) => new ContextSubtable(reader, offset, format, chain: false),
            (8, 1 or 2 or 3) => new ContextSubtable(reader, offset, format, chain: true),
            _ => null,
        };
    }

}

/// <summary>
/// The device tables of a subtable. Only VariationIndex tables matter: hinting deltas are for a pixel size, and
/// shaping is resolution independent. A value or anchor refers to a device by its number here (0 for none).
/// </summary>
internal sealed class DeviceTables
{
    private const int VariationIndexFormat = 0x8000;
    private const uint NoVariation = 0xFFFFFFFF;
    private readonly Dictionary<int, ushort> _numbers = new();
    private readonly List<uint> _indices = [];

    /// <summary>Reads the device table at <paramref name="offset"/> (-1 for none) and returns its number.</summary>
    public ushort Add(LayoutReader reader, int offset)
    {
        if (offset < 0) return 0;
        if (_numbers.TryGetValue(offset, out var number)) return number;
        var data = reader.Data;
        reader.Spend(1);
        // A variation index device holds the outer and inner index of a delta in GDEF's store; a hinting device
        // reads as the "no variation" index.
        var index = data.U16(offset + 4) == VariationIndexFormat ? ((uint)data.U16(offset) << 16) | data.U16(offset + 2) : NoVariation;
        if (_indices.Count == ushort.MaxValue) InvalidFontException.Throw("A subtable has too many device tables.");
        _indices.Add(index);
        return _numbers[offset] = (ushort)_indices.Count;
    }

    public uint[] ToArray() => [.. _indices];

    /// <summary>The delta of device <paramref name="number"/> at the instance being shaped, rounded.</summary>
    public static int Delta(ApplyContext c, uint[] devices, int number)
    {
        var index = devices[number - 1];
        if (index == NoVariation || c.Scalars is null || c.Definitions.VariationStore is not { } store) return 0;
        return Saturating.Round(store.GetDelta((int)(index >>> 16), (int)(index & 0xFFFF), c.Scalars));
    }
}

/// <summary>Value records: adjustments to a glyph's position and advance, laid out as their format says.</summary>
internal static class ValueRecords
{
    public const int XPlacement = 0x0001;
    public const int YPlacement = 0x0002;
    public const int XAdvance = 0x0004;
    public const int YAdvance = 0x0008;
    public const int XPlacementDevice = 0x0010;
    public const int YPlacementDevice = 0x0020;
    public const int XAdvanceDevice = 0x0040;
    public const int YAdvanceDevice = 0x0080;
    private const int Devices = 0x00F0;

    /// <summary>The number of 16-bit fields in a record of this format.</summary>
    public static int Length(int format) => System.Numerics.BitOperations.PopCount((uint)(format & 0xFF));

    /// <summary>Reads a record at <paramref name="at"/>, its device offsets relative to <paramref name="baseOffset"/>, into <paramref name="values"/>.</summary>
    public static void Read(LayoutReader reader, DeviceTables devices, int baseOffset, int at, int format, List<ushort> values)
    {
        var data = reader.Data;
        for (var bit = 0; bit < 8; bit++)
        {
            if ((format & (1 << bit)) == 0) continue;
            var value = data.U16(at);
            at += 2;
            if (bit >= 4) value = value == 0 ? (ushort)0 : TryDevice(reader, devices, baseOffset + value);
            values.Add(value);
        }
    }

    private static ushort TryDevice(LayoutReader reader, DeviceTables devices, int offset)
    {
        // A device table that can't be read is left out, as a null offset.
        return reader.Data.Contains(offset, 6) ? devices.Add(reader, offset) : (ushort)0;
    }

    /// <summary>Applies the record at <paramref name="start"/>; true when it holds anything non-zero.</summary>
    public static bool Apply(ApplyContext c, int format, ushort[] values, int start, uint[] devices, ref GlyphPosition position)
    {
        if (format == 0) return false;
        var applied = false;
        var i = start;
        if ((format & XPlacement) != 0)
        {
            var value = (short)values[i++];
            applied |= value != 0;
            position.XOffset = Saturating.Add(position.XOffset, value);
        }
        if ((format & YPlacement) != 0)
        {
            var value = (short)values[i++];
            applied |= value != 0;
            position.YOffset = Saturating.Add(position.YOffset, value);
        }
        if ((format & XAdvance) != 0)
        {
            var value = (short)values[i++];
            applied |= value != 0;
            position.XAdvance = Saturating.Add(position.XAdvance, value);
        }
        // Vertical advances don't apply to horizontal text.
        if ((format & YAdvance) != 0) i++;

        if ((format & Devices) == 0 || c.Scalars is null) return applied;
        if ((format & XPlacementDevice) != 0)
        {
            var device = values[i++];
            applied |= device != 0;
            if (device != 0) position.XOffset = Saturating.Add(position.XOffset, DeviceTables.Delta(c, devices, device));
        }
        if ((format & YPlacementDevice) != 0)
        {
            var device = values[i++];
            applied |= device != 0;
            if (device != 0) position.YOffset = Saturating.Add(position.YOffset, DeviceTables.Delta(c, devices, device));
        }
        if ((format & XAdvanceDevice) != 0)
        {
            var device = values[i];
            applied |= device != 0;
            if (device != 0) position.XAdvance = Saturating.Add(position.XAdvance, DeviceTables.Delta(c, devices, device));
        }
        return applied;
    }
}

/// <summary>An anchor point; <see cref="Exists"/> is false for a null offset.</summary>
internal readonly record struct Anchor(short X, short Y, ushort XDevice, ushort YDevice, bool Exists)
{
    public static Anchor Read(LayoutReader reader, DeviceTables devices, int offset)
    {
        if (offset < 0) return default;
        var data = reader.Data;
        reader.Spend(1);
        switch (data.U16(offset))
        {
            case 1:
            case 2: // the contour point is for hinting at a pixel size
                return new Anchor(data.I16(offset + 2), data.I16(offset + 4), 0, 0, true);
            case 3:
                var x = data.U16(offset + 6);
                var y = data.U16(offset + 8);
                return new Anchor(data.I16(offset + 2), data.I16(offset + 4),
                    x == 0 ? (ushort)0 : devices.Add(reader, offset + x), y == 0 ? (ushort)0 : devices.Add(reader, offset + y), true);
            default:
                return new Anchor(0, 0, 0, 0, true);
        }
    }

    /// <summary>The anchor's position at the instance being shaped.</summary>
    public (float X, float Y) Resolve(ApplyContext c, uint[] devices)
    {
        float x = X, y = Y;
        if (c.Scalars is not null)
        {
            if (XDevice != 0) x += DeviceTables.Delta(c, devices, XDevice);
            if (YDevice != 0) y += DeviceTables.Delta(c, devices, YDevice);
        }
        return (x, y);
    }
}

/// <summary>Adjusts a glyph's position: by one record (format 1), or one per covered glyph (format 2).</summary>
internal sealed class SinglePositioning : LookupSubtable
{
    private readonly Coverage _coverage;
    private readonly int _valueFormat;
    private readonly int _valueLength;
    private readonly int _valueCount;
    private readonly ushort[] _values;
    private readonly uint[] _devices;
    private readonly bool _single;

    public SinglePositioning(LayoutReader reader, int offset, int format)
    {
        var data = reader.Data;
        _coverage = reader.Coverage(offset, offset + 2);
        _valueFormat = data.U16(offset + 4);
        _valueLength = ValueRecords.Length(_valueFormat);
        var devices = new DeviceTables();
        var values = new List<ushort>();
        _single = format == 1;
        if (_single)
        {
            ValueRecords.Read(reader, devices, offset, offset + 6, _valueFormat, values);
            _valueCount = 1;
        }
        else
        {
            _valueCount = data.U16(offset + 6);
            data.CheckArray(offset + 8, _valueCount, 2L * _valueLength, "single positioning");
            reader.Spend((long)_valueCount * _valueLength);
            for (var i = 0; i < _valueCount; i++) ValueRecords.Read(reader, devices, offset, offset + 8 + (2 * _valueLength * i), _valueFormat, values);
        }
        _values = [.. values];
        _devices = devices.ToArray();
    }

    public override void AddCoverage(ref GlyphDigest digest) => _coverage.AddTo(ref digest);

    public override bool Apply(ApplyContext c)
    {
        var buffer = c.Buffer;
        var index = _coverage.IndexOf(buffer.Current.Codepoint);
        if (index < 0) return false;
        if (_single) index = 0;
        else if (index >= _valueCount) return false;
        ValueRecords.Apply(c, _valueFormat, _values, index * _valueLength, _devices, ref buffer.CurrentPosition);
        buffer.Index++;
        return true;
    }
}

/// <summary>Adjusts a pair of glyphs, listed by the second glyph for each first one.</summary>
internal sealed class PairPositioningByGlyph : LookupSubtable
{
    private readonly Coverage _coverage;
    private readonly int _format1;
    private readonly int _format2;
    private readonly int _length1;
    private readonly int _length2;
    private readonly int[] _setStarts; // set i's pairs are _seconds[_setStarts[i].._setStarts[i + 1]]
    private readonly ushort[] _seconds;
    private readonly ushort[] _values; // per pair, the first glyph's record and then the second's
    private readonly uint[] _devices;

    public PairPositioningByGlyph(LayoutReader reader, int offset)
    {
        var data = reader.Data;
        _coverage = reader.Coverage(offset, offset + 2);
        _format1 = data.U16(offset + 4);
        _format2 = data.U16(offset + 6);
        _length1 = ValueRecords.Length(_format1);
        _length2 = ValueRecords.Length(_format2);
        var sets = ReadOffsets(reader, offset, offset + 10, data.U16(offset + 8));
        var devices = new DeviceTables();
        var seconds = new List<ushort>();
        var values = new List<ushort>();
        var recordSize = 2 * (1 + _length1 + _length2);
        _setStarts = new int[sets.Length + 1];
        for (var i = 0; i < sets.Length; i++)
        {
            _setStarts[i] = seconds.Count;
            var set = sets[i];
            if (set < 0) continue;
            var count = data.U16(set);
            data.CheckArray(set + 2, count, recordSize, "pair set");
            reader.Spend((long)count * recordSize);
            for (var j = 0; j < count; j++)
            {
                var record = set + 2 + (recordSize * j);
                seconds.Add(data.U16(record));
                // Device offsets in a pair set are relative to the set.
                ValueRecords.Read(reader, devices, set, record + 2, _format1, values);
                ValueRecords.Read(reader, devices, set, record + 2 + (2 * _length1), _format2, values);
            }
        }
        _setStarts[^1] = seconds.Count;
        _seconds = [.. seconds];
        _values = [.. values];
        _devices = devices.ToArray();
    }

    public override void AddCoverage(ref GlyphDigest digest) => _coverage.AddTo(ref digest);

    public override bool Apply(ApplyContext c)
    {
        var buffer = c.Buffer;
        var index = _coverage.IndexOf(buffer.Current.Codepoint);
        if (index < 0) return false;

        var iterator = c.InputIterator;
        iterator.ResetFast(buffer.Index);
        if (!iterator.Next(out _)) return false;
        var position = iterator.Index;
        if (index >= _setStarts.Length - 1) return false;

        // Binary search the set for the second glyph.
        var second = buffer.Info[position].Codepoint;
        int lo = _setStarts[index], hi = _setStarts[index + 1] - 1, found = -1;
        while (lo <= hi)
        {
            var mid = (lo + hi) >>> 1;
            if (second < _seconds[mid])
            {
                hi = mid - 1;
            }
            else if (second > _seconds[mid])
            {
                lo = mid + 1;
            }
            else
            {
                found = mid;
                break;
            }
        }
        if (found < 0) return false;

        var start = found * (_length1 + _length2);
        var appliedFirst = _length1 != 0 && ValueRecords.Apply(c, _format1, _values, start, _devices, ref buffer.CurrentPosition);
        var appliedSecond = _length2 != 0 && ValueRecords.Apply(c, _format2, _values, start + _length1, _devices, ref buffer.Positions[position]);
        if (appliedFirst || appliedSecond) buffer.UnsafeToBreak(buffer.Index, position + 1);
        if (_length2 != 0)
        {
            // The second glyph was positioned too: move past it.
            position++;
            buffer.UnsafeToBreak(buffer.Index, position + 1);
        }
        buffer.Index = position;
        return true;
    }
}

/// <summary>Adjusts a pair of glyphs by the classes of the first and second glyph.</summary>
internal sealed class PairPositioningByClass : LookupSubtable
{
    private readonly Coverage _coverage;
    private readonly int _format1;
    private readonly int _format2;
    private readonly int _length1;
    private readonly int _length2;
    private readonly ClassDefinition _classes1;
    private readonly ClassDefinition _classes2;
    private readonly int _class1Count;
    private readonly int _class2Count;
    private readonly ushort[] _values; // class1Count × class2Count records of both glyphs' values
    private readonly uint[] _devices;

    public PairPositioningByClass(LayoutReader reader, int offset)
    {
        var data = reader.Data;
        _coverage = reader.Coverage(offset, offset + 2);
        _format1 = data.U16(offset + 4);
        _format2 = data.U16(offset + 6);
        _length1 = ValueRecords.Length(_format1);
        _length2 = ValueRecords.Length(_format2);
        _classes1 = reader.Classes(offset, offset + 8);
        _classes2 = reader.Classes(offset, offset + 10);
        _class1Count = data.U16(offset + 12);
        _class2Count = data.U16(offset + 14);
        var recordLength = _length1 + _length2;
        var records = (long)_class1Count * _class2Count;
        data.CheckArray(offset + 16, records, 2L * recordLength, "pair positioning class matrix");
        reader.Spend(records * recordLength);
        var devices = new DeviceTables();
        var values = new List<ushort>((int)(records * recordLength));
        if (((_format1 | _format2) & 0xF0) == 0)
        {
            // No devices: copy the matrix as it is.
            for (var i = 0; i < records * recordLength; i++) values.Add(data.U16(offset + 16 + (2 * i)));
        }
        else
        {
            for (var i = 0; i < records; i++)
            {
                var at = offset + 16 + (int)(2 * recordLength * i);
                ValueRecords.Read(reader, devices, offset, at, _format1, values);
                ValueRecords.Read(reader, devices, offset, at + (2 * _length1), _format2, values);
            }
        }
        _values = [.. values];
        _devices = devices.ToArray();
    }

    public override void AddCoverage(ref GlyphDigest digest) => _coverage.AddTo(ref digest);

    public override bool Apply(ApplyContext c)
    {
        var buffer = c.Buffer;
        var index = _coverage.IndexOf(buffer.Current.Codepoint);
        if (index < 0) return false;

        var iterator = c.InputIterator;
        iterator.ResetFast(buffer.Index);
        if (!iterator.Next(out _)) return false;
        var position = iterator.Index;

        var class1 = _classes1.ClassOf(buffer.Current.Codepoint);
        var class2 = _classes2.ClassOf(buffer.Info[position].Codepoint);
        if (class1 >= _class1Count || class2 >= _class2Count) return false;

        var start = (_length1 + _length2) * ((class1 * _class2Count) + class2);
        var appliedFirst = _length1 != 0 && ValueRecords.Apply(c, _format1, _values, start, _devices, ref buffer.CurrentPosition);
        var appliedSecond = _length2 != 0 && ValueRecords.Apply(c, _format2, _values, start + _length1, _devices, ref buffer.Positions[position]);
        if (appliedFirst || appliedSecond) buffer.UnsafeToBreak(buffer.Index, position + 1);
        if (_length2 != 0)
        {
            position++;
            buffer.UnsafeToBreak(buffer.Index, position + 1);
        }
        buffer.Index = position;
        return true;
    }
}

/// <summary>Attaches glyphs in a chain by their exit and entry anchors, as cursive scripts join letters.</summary>
internal sealed class CursivePositioning : LookupSubtable
{
    /// <summary><see cref="GlyphPosition.AttachType"/> of a mark attachment.</summary>
    public const byte AttachMark = 1;

    /// <summary><see cref="GlyphPosition.AttachType"/> of a cursive attachment.</summary>
    public const byte AttachCursive = 2;

    private readonly Coverage _coverage;
    private readonly Anchor[] _entries;
    private readonly Anchor[] _exits;
    private readonly uint[] _devices;

    public CursivePositioning(LayoutReader reader, int offset)
    {
        var data = reader.Data;
        _coverage = reader.Coverage(offset, offset + 2);
        var count = data.U16(offset + 4);
        data.CheckArray(offset + 6, count, 4, "cursive attachment");
        reader.Spend(count);
        var devices = new DeviceTables();
        _entries = new Anchor[count];
        _exits = new Anchor[count];
        for (var i = 0; i < count; i++)
        {
            var record = offset + 6 + (4 * i);
            var entry = data.U16(record);
            var exit = data.U16(record + 2);
            _entries[i] = Anchor.Read(reader, devices, entry == 0 ? -1 : offset + entry);
            _exits[i] = Anchor.Read(reader, devices, exit == 0 ? -1 : offset + exit);
        }
        _devices = devices.ToArray();
    }

    public override void AddCoverage(ref GlyphDigest digest) => _coverage.AddTo(ref digest);

    public override bool Apply(ApplyContext c)
    {
        var buffer = c.Buffer;
        var thisIndex = _coverage.IndexOf(buffer.Current.Codepoint);
        if (thisIndex < 0 || thisIndex >= _entries.Length || !_entries[thisIndex].Exists) return false;

        var iterator = c.InputIterator;
        iterator.ResetFast(buffer.Index);
        if (!iterator.Previous(out _)) return false;

        var previousIndex = _coverage.IndexOf(buffer.Info[iterator.Index].Codepoint);
        if (previousIndex < 0 || previousIndex >= _exits.Length || !_exits[previousIndex].Exists) return false;

        var i = iterator.Index;
        var j = buffer.Index;
        buffer.UnsafeToBreak(i, j + 1);
        var (exitX, exitY) = _exits[previousIndex].Resolve(c, _devices);
        var (entryX, entryY) = _entries[thisIndex].Resolve(c, _devices);
        var pos = buffer.Positions;

        // Along the line: the previous glyph ends at its exit, this one starts at its entry.
        if (buffer.Direction == TextDirection.LeftToRight)
        {
            pos[i].XAdvance = Saturating.Add(Saturating.Round(exitX), pos[i].XOffset);
            var d = Saturating.Add(Saturating.Round(entryX), pos[j].XOffset);
            pos[j].XAdvance = Saturating.Add(pos[j].XAdvance, -d);
            pos[j].XOffset = Saturating.Add(pos[j].XOffset, -d);
        }
        else
        {
            var d = Saturating.Add(Saturating.Round(exitX), pos[i].XOffset);
            pos[i].XAdvance = Saturating.Add(pos[i].XAdvance, -d);
            pos[i].XOffset = Saturating.Add(pos[i].XOffset, -d);
            pos[j].XAdvance = Saturating.Add(Saturating.Round(entryX), pos[j].XOffset);
        }

        // Across it: the child is attached to the parent, which stays put. Right-to-left lookups attach the first
        // glyph to the second.
        var child = i;
        var parent = j;
        var yOffset = Saturating.Round(entryY - exitY);
        if ((c.LookupProps & LookupFlags.RightToLeft) == 0)
        {
            (child, parent) = (parent, child);
            yOffset = -yOffset;
        }

        // A child already attached elsewhere brings what was attached to it along.
        ReverseCursiveMinorOffset(pos, buffer.Length, child, parent, 0);

        var chain = parent - child;
        if (chain is < short.MinValue or > short.MaxValue)
        {
            pos[child].AttachChain = 0;
            buffer.Index++;
            return true;
        }
        pos[child].AttachChain = (short)chain;
        pos[child].AttachType = AttachCursive;
        buffer.Scratch |= ScratchFlags.HasGposAttachment;
        pos[child].YOffset = yOffset;

        // A parent attached to its child is detached.
        if (pos[parent].AttachChain == -pos[child].AttachChain)
        {
            pos[parent].AttachChain = 0;
            pos[parent].YOffset = 0;
        }
        buffer.Index++;
        return true;
    }

    private static void ReverseCursiveMinorOffset(GlyphPosition[] pos, int length, int i, int newParent, int nesting)
    {
        if (nesting > ApplyContext.MaxNestingLevel) return;
        int chain = pos[i].AttachChain;
        if (chain == 0 || (pos[i].AttachType & AttachCursive) == 0) return;
        pos[i].AttachChain = 0;
        var j = i + chain;
        if ((uint)j >= (uint)length) return;
        // Stop at the new parent.
        if (j == newParent) return;
        // A chain whose reverse doesn't fit stays detached.
        if (chain == short.MinValue) return;
        ReverseCursiveMinorOffset(pos, length, j, newParent, nesting + 1);
        pos[j].YOffset = pos[i].YOffset == int.MinValue ? int.MaxValue : -pos[i].YOffset;
        pos[j].AttachChain = (short)-chain;
        pos[j].AttachType = pos[i].AttachType;
    }
}

/// <summary>Attaches a mark to the base, ligature component or mark before it, by matching anchors.</summary>
internal sealed class MarkPositioning : LookupSubtable
{
    public enum Kind
    {
        Base,
        Ligature,
        Mark,
    }

    private readonly Kind _kind;
    private readonly Coverage _markCoverage;
    private readonly Coverage _targetCoverage;
    private readonly int _classCount;
    private readonly ushort[] _markClasses;
    private readonly Anchor[] _markAnchors;
    private readonly int[] _targetStarts; // the anchors of target i start at _targetStarts[i], in rows of _classCount
    private readonly int[] _targetRows; // the rows of target i (a ligature's components; 1 otherwise)
    private readonly Anchor[] _targetAnchors;
    private readonly uint[] _devices;

    public MarkPositioning(LayoutReader reader, int offset, Kind kind)
    {
        _kind = kind;
        var data = reader.Data;
        _markCoverage = reader.Coverage(offset, offset + 2);
        _targetCoverage = reader.Coverage(offset, offset + 4);
        _classCount = data.U16(offset + 6);
        var devices = new DeviceTables();

        var markArray = offset + data.U16(offset + 8);
        var markCount = data.U16(markArray);
        data.CheckArray(markArray + 2, markCount, 4, "mark array");
        reader.Spend(markCount);
        _markClasses = new ushort[markCount];
        _markAnchors = new Anchor[markCount];
        for (var i = 0; i < markCount; i++)
        {
            var record = markArray + 2 + (4 * i);
            _markClasses[i] = data.U16(record);
            var anchor = data.U16(record + 2);
            _markAnchors[i] = Anchor.Read(reader, devices, anchor == 0 ? -1 : markArray + anchor);
        }

        var targetArray = offset + data.U16(offset + 10);
        var anchors = new List<Anchor>();
        if (kind == Kind.Ligature)
        {
            var count = data.U16(targetArray);
            var attachments = ReadOffsets(reader, targetArray, targetArray + 2, count);
            _targetStarts = new int[count];
            _targetRows = new int[count];
            for (var i = 0; i < count; i++)
            {
                _targetStarts[i] = anchors.Count;
                if (attachments[i] < 0) continue;
                _targetRows[i] = data.U16(attachments[i]);
                ReadMatrix(reader, devices, attachments[i], _targetRows[i], anchors);
            }
        }
        else
        {
            var rows = data.U16(targetArray);
            ReadMatrix(reader, devices, targetArray, rows, anchors);
            _targetStarts = new int[rows];
            _targetRows = new int[rows];
            for (var i = 0; i < rows; i++)
            {
                _targetStarts[i] = i * _classCount;
                _targetRows[i] = 1;
            }
        }
        _targetAnchors = [.. anchors];
        _devices = devices.ToArray();
    }

    /// <summary>Reads an anchor matrix: a count of rows, then rows of <c>_classCount</c> anchor offsets.</summary>
    private void ReadMatrix(LayoutReader reader, DeviceTables devices, int offset, int rows, List<Anchor> anchors)
    {
        var data = reader.Data;
        var cells = (long)rows * _classCount;
        data.CheckArray(offset + 2, cells, 2, "anchor matrix");
        reader.Spend(cells);
        for (var i = 0; i < cells; i++)
        {
            var anchor = data.U16(offset + 2 + (2 * i));
            anchors.Add(Anchor.Read(reader, devices, anchor == 0 ? -1 : offset + anchor));
        }
    }

    public override void AddCoverage(ref GlyphDigest digest) => _markCoverage.AddTo(ref digest);

    public override bool Apply(ApplyContext c) => _kind == Kind.Mark ? ApplyToMark(c) : ApplyToBase(c);

    private bool ApplyToBase(ApplyContext c)
    {
        var buffer = c.Buffer;
        var markIndex = _markCoverage.IndexOf(buffer.Current.Codepoint);
        if (markIndex < 0) return false;

        // Search backward for a base, remembering how far the search went so that a run of marks doesn't search
        // again and again.
        var iterator = c.InputIterator;
        iterator.SetLookupProps(LookupFlags.IgnoreMarks);
        if (c.LastBaseUntil > buffer.Index)
        {
            c.LastBaseUntil = 0;
            c.LastBase = -1;
        }
        var info = buffer.Info;
        for (var j = buffer.Index; j > c.LastBaseUntil; j--)
        {
            var match = iterator.Match(info[j - 1]);
            // https://github.com/harfbuzz/harfbuzz/issues/4124: a glyph that mustn't take the mark is passed over
            // unless the subtable covers it.
            var accepted = _kind == Kind.Ligature ? AcceptLigature(info, j - 1) : AcceptBase(info, j - 1);
            if (match == IteratorMatch.Match && !accepted && !_targetCoverage.Covers(info[j - 1].Codepoint)) match = IteratorMatch.Skip;
            if (match == IteratorMatch.Match)
            {
                c.LastBase = j - 1;
                break;
            }
        }
        c.LastBaseUntil = buffer.Index;
        if (c.LastBase == -1) return false;

        var target = c.LastBase;
        var targetIndex = _targetCoverage.IndexOf(info[target].Codepoint);
        if (targetIndex < 0) return false;

        int row;
        if (_kind == Kind.Ligature)
        {
            if (targetIndex >= _targetRows.Length) return false;
            var components = _targetRows[targetIndex];
            if (components == 0) return false;
            // A mark attached to this ligature goes on its component; any other on the last component.
            var ligatureId = info[target].LigatureId;
            var markId = buffer.Current.LigatureId;
            var markComponent = buffer.Current.LigatureComponent;
            row = ligatureId != 0 && ligatureId == markId && markComponent > 0 ? Math.Min(components, markComponent) - 1 : components - 1;
        }
        else
        {
            row = 0;
        }
        return Attach(c, markIndex, targetIndex, row, target);
    }

    private bool ApplyToMark(ApplyContext c)
    {
        var buffer = c.Buffer;
        var mark1Index = _markCoverage.IndexOf(buffer.Current.Codepoint);
        if (mark1Index < 0) return false;

        // Search backward for a mark, stopping at anything that isn't one.
        var iterator = c.InputIterator;
        iterator.ResetFast(buffer.Index);
        iterator.SetLookupProps(c.LookupProps & ~LookupFlags.IgnoreFlags);
        if (!iterator.Previous(out _)) return false;
        var info = buffer.Info;
        var j = iterator.Index;
        if (!info[j].IsMark) return false;

        var id1 = buffer.Current.LigatureId;
        var id2 = info[j].LigatureId;
        var component1 = buffer.Current.LigatureComponent;
        var component2 = info[j].LigatureComponent;
        bool good;
        if (id1 == id2)
        {
            // Marks of the same base, or of the same ligature component.
            good = id1 == 0 || component1 == component2;
        }
        else
        {
            // One of the marks may itself be a ligature.
            good = (id1 > 0 && component1 == 0) || (id2 > 0 && component2 == 0);
        }
        if (!good) return false;

        var mark2Index = _targetCoverage.IndexOf(info[j].Codepoint);
        if (mark2Index < 0) return false;
        return Attach(c, mark1Index, mark2Index, 0, j);
    }

    /// <summary>Attaches the current mark to the glyph at <paramref name="target"/>, by anchor row <paramref name="row"/> of its entry.</summary>
    private bool Attach(ApplyContext c, int markIndex, int targetIndex, int row, int target)
    {
        var buffer = c.Buffer;
        var markClass = markIndex < _markClasses.Length ? _markClasses[markIndex] : 0;
        var markAnchor = markIndex < _markAnchors.Length ? _markAnchors[markIndex] : default;
        if (targetIndex >= _targetStarts.Length || row >= _targetRows[targetIndex] || markClass >= _classCount) return false;
        var targetAnchor = _targetAnchors[_targetStarts[targetIndex] + (row * _classCount) + markClass];
        // Without an anchor here, a later subtable may have one.
        if (!targetAnchor.Exists) return false;

        buffer.UnsafeToBreak(target, buffer.Index + 1);
        var (markX, markY) = markAnchor.Resolve(c, _devices);
        var (baseX, baseY) = targetAnchor.Resolve(c, _devices);

        var pos = buffer.Positions;
        var baseOffset = CrossOffset(pos, buffer.Length, target);
        ref var mark = ref buffer.CurrentPosition;
        var chain = target - buffer.Index;
        if (chain is < short.MinValue or > short.MaxValue)
        {
            mark.AttachChain = 0;
            buffer.Index++;
            return true;
        }
        mark.AttachChain = (short)chain;
        mark.AttachType = CursivePositioning.AttachMark;
        mark.XOffset = Saturating.Round(baseX - markX);
        mark.YOffset = Saturating.Add(Saturating.Round(baseY - markY), baseOffset);
        buffer.Scratch |= ScratchFlags.HasGposAttachment;
        buffer.Index++;
        return true;
    }

    /// <summary>The vertical offset a glyph gets from the cursive chain it hangs on.</summary>
    private static int CrossOffset(GlyphPosition[] pos, int length, int glyph)
    {
        var offset = pos[glyph].YOffset;
        while ((pos[glyph].AttachType & CursivePositioning.AttachCursive) != 0)
        {
            int chain = pos[glyph].AttachChain;
            if (chain == 0) break;
            var parent = glyph + chain;
            if ((uint)parent >= (uint)length) break;
            glyph = parent;
            offset = Saturating.Add(offset, pos[glyph].YOffset);
        }
        return offset;
    }

    /// <summary>
    /// Whether a mark may attach to the glyph as its base: of a multiple substitution's glyphs only the first takes
    /// marks (https://github.com/harfbuzz/harfbuzz/issues/740), unless a mark is among them
    /// (https://github.com/harfbuzz/harfbuzz/issues/1020).
    /// </summary>
    private static bool AcceptBase(GlyphInfo[] info, int index) =>
        !info[index].IsMultiplied
        || info[index].LigatureComponent == 0
        || index == 0
        || info[index - 1].IsMark
        || !info[index - 1].IsMultiplied
        || info[index].LigatureId != info[index - 1].LigatureId
        || info[index].LigatureComponent != info[index - 1].LigatureComponent + 1;

    /// <summary>
    /// Whether a mark may attach to the glyph as a ligature: not to the later glyphs of a multiple substitution, whose
    /// first may have been ligated into the ligature before them, which then takes the mark
    /// (https://github.com/harfbuzz/harfbuzz/issues/4969).
    /// </summary>
    private static bool AcceptLigature(GlyphInfo[] info, int index) => !info[index].IsMultiplied || info[index].LigatureComponent == 0;
}

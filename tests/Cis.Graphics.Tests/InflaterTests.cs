using System.IO.Compression;

namespace Cis.Graphics.Tests;

/// <summary>The inflater of animated PNGs against the runtime's deflate.</summary>
public sealed class InflaterTests
{
    [Fact]
    public void Data_of_every_kind_comes_back_whatever_the_level_and_the_pieces_it_is_read_in()
    {
        var random = new Random(7);
        var inflater = new Inflater();
        foreach (var length in (int[])[0, 1, 300, 40_000, 200_000])
        {
            foreach (var values in (int[])[1, 3, 40, 256])
            {
                var data = new byte[length];
                for (var i = 0; i < length; i++) data[i] = i > 4000 && random.Next(3) == 0 ? data[i - random.Next(1, 4000)] : (byte)random.Next(values);
                foreach (var level in Enum.GetValues<CompressionLevel>())
                {
                    var packed = Pack(data, level);
                    inflater.Start(packed, packed.Length);
                    var read = new byte[length];
                    for (var at = 0; at < length;)
                    {
                        var piece = Math.Min(random.Next(1, 70_000), length - at);
                        Assert.True(inflater.TryFill(read.AsSpan(at, piece)));
                        at += piece;
                    }
                    Assert.True(data.AsSpan().SequenceEqual(read));
                    Assert.False(inflater.TryFill(new byte[1]));
                }
            }
        }
    }

    [Fact]
    public void Data_cut_short_reads_as_ended_and_damaged_data_as_invalid()
    {
        var random = new Random(8);
        var data = new byte[3000];
        for (var i = 0; i < data.Length; i++) data[i] = (byte)(random.Next(4) * i);
        var packed = Pack(data, CompressionLevel.Optimal);
        var inflater = new Inflater();
        // All but the end code and the checksum, which aren't needed for the data.
        for (var length = 2; length < packed.Length - 8; length++)
        {
            inflater.Start(packed, length);
            Assert.False(inflater.TryFill(new byte[data.Length]));
        }
        Assert.Throws<InvalidDataException>(() => inflater.Start(packed, 1));
        Assert.Throws<InvalidDataException>(() => inflater.Start([0x78, 0x9D, 0, 0], 4));
        var output = new byte[data.Length * 2];
        for (var round = 0; round < 3000; round++)
        {
            var damaged = packed.ToArray();
            for (var i = 0; i < 3; i++) damaged[random.Next(2, 90)] = (byte)random.Next(256);
            inflater.Start(damaged, damaged.Length);
            try
            {
                inflater.TryFill(output);
            }
            catch (InvalidDataException)
            {
            }
        }
    }

    private static byte[] Pack(byte[] data, CompressionLevel level)
    {
        using var memory = new MemoryStream();
        using (var zlib = new ZLibStream(memory, level, leaveOpen: true)) zlib.Write(data);
        // The runtime writes nothing for nothing.
        return memory.Length > 0 ? memory.ToArray() : [0x78, 0x9C, 0x03, 0x00, 0, 0, 0, 1];
    }
}

using System.Globalization;

namespace Cis.Interop.Linux.Tests;

/// <summary>
/// Random values round trip through the writer and the reader, in agreement with an independent layout of them in
/// both byte orders; and randomly corrupted messages fail only with <see cref="InvalidDBusMessageException"/>, within
/// a time and allocation budget, and those that parse can be read whole.
/// </summary>
/// <remarks>
/// Inputs are seeded, so a failure names the seed that reproduces it and saves the input. Set
/// <c>CIS_FUZZ_ITERATIONS</c> to run more than the default (for a long local run).
/// </remarks>
public sealed class FuzzTests
{
    private const int DefaultIterations = 4000;

    /// <summary>How long all the inputs of one test may take before it counts as a hang (generous: CI machines are slow).</summary>
    private static readonly TimeSpan s_runTimeout = TimeSpan.FromMinutes(2);

    /// <summary>
    /// How much reading one input may allocate beyond its size times a constant: a value model of what is there
    /// takes a few dozen bytes per value, and the smallest value takes a byte; a length trusted from the data
    /// without checking would ask for far more.
    /// </summary>
    private const long AllocationPerByte = 160;

    private const long AllocationOverhead = 256 << 10;

    private static int Iterations =>
        int.TryParse(Environment.GetEnvironmentVariable("CIS_FUZZ_ITERATIONS"), CultureInfo.InvariantCulture, out var n) ? n : DefaultIterations;

    [Fact]
    public void Random_values_round_trip_and_match_an_independent_layout()
    {
        for (var seed = 0; seed < Iterations / 4; seed++)
        {
            var values = new RandomValues(new Random(seed));
            var count = new Random(seed).Next(1, 4);
            var signature = "";
            var items = new List<DBusValue>();
            for (var i = 0; i < count; i++)
            {
                var type = values.Signature();
                if (signature.Length + type.Length > DBusSignature.MaxLength) break;
                signature += type;
                items.Add(values.Value(type));
            }
            try
            {
                using var writer = DBusMessageWriter.Signal("/a", "a.b", "C", signature);
                foreach (var item in items) writer.WriteValue(item);
                var littleBody = RawMessage.Body(b => items.ForEach(item => b.Value(item)));
                var bigBody = RawMessage.Body(b => items.ForEach(item => b.Value(item)), bigEndian: true);
                if (BitConverter.IsLittleEndian) Assert.Equal(Convert.ToHexString(littleBody), Convert.ToHexString(writer.Body));
                using var written = DBusMessage.Parse(writer.ToArray(1));
                using var little = DBusMessage.Parse(RawMessage.Signal(signature, littleBody));
                using var big = DBusMessage.Parse(RawMessage.Signal(signature, bigBody, bigEndian: true));
                foreach (var message in new[] { written, little, big })
                {
                    var reader = message.GetReader();
                    foreach (var item in items) Assert.Equal(item, reader.ReadValue(item.Signature));
                    Assert.True(reader.IsAtEnd);
                }
            }
            catch (Exception ex) when (ex is not Xunit.Sdk.XunitException)
            {
                Assert.Fail($"Seed {seed}, signature \"{signature}\": {ex}");
            }
        }
    }

    [Fact]
    public void Corrupted_messages_fail_only_as_invalid()
    {
        var seeds = Seeds();
        var parsed = RunInputs(Iterations, iteration =>
        {
            var random = new Random(iteration);
            var message = (byte[])seeds[random.Next(seeds.Count)].Clone();
            var description = Mutate(random, ref message);
            return (message, description);
        });
        // Enough corrupted messages stay valid that reading their bodies is exercised too.
        Assert.True(parsed > Iterations / 50, $"Only {parsed} of {Iterations} corrupted messages parsed.");
    }

    [Fact]
    public void Random_bytes_after_a_plausible_header_fail_only_as_invalid()
    {
        _ = RunInputs(Iterations / 4, iteration =>
        {
            var random = new Random(iteration);
            var bodyLength = random.Next(64);
            var fieldsLength = random.Next(96);
            var raw = new RawMessage(bigEndian: random.Next(2) == 1);
            raw.Bytes(raw.BigEndian ? (byte)'B' : (byte)'l', (byte)random.Next(1, 5), (byte)random.Next(8), 1);
            raw.UInt32((uint)bodyLength).UInt32((uint)random.Next(1, 100)).UInt32((uint)fieldsLength);
            var rest = new byte[fieldsLength + ((8 - (fieldsLength & 7)) & 7) + bodyLength];
            random.NextBytes(rest);
            return ([.. raw.ToArray(), .. rest], $"random fields and body, {fieldsLength} and {bodyLength} bytes");
        });
    }

    /// <summary>Valid messages of every kind and many types, in both byte orders, to corrupt.</summary>
    private static List<byte[]> Seeds()
    {
        var seeds = new List<byte[]>();
        foreach (var hex in new[]
        {
            GoldenMessages.HelloLittle, GoldenMessages.HelloBig, GoldenMessages.ReadAllLittle, GoldenMessages.ReadAllBig,
            GoldenMessages.SignalLittle, GoldenMessages.SignalBig, GoldenMessages.ErrorLittle, GoldenMessages.ErrorBig,
            GoldenMessages.ReturnLittle, GoldenMessages.ReturnBig,
        })
        {
            seeds.Add(Convert.FromHexString(hex));
        }
        for (var seed = 0; seed < 64; seed++)
        {
            var values = new RandomValues(new Random(1000 + seed));
            var signature = values.Signature();
            var value = values.Value(signature);
            var bigEndian = seed % 2 == 1;
            seeds.Add(RawMessage.Signal(signature, RawMessage.Body(b => b.Value(value), bigEndian), bigEndian));
        }
        return seeds;
    }

    private static readonly uint[] s_interestingNumbers =
        [0, 1, 2, 3, 4, 7, 8, 0x7f, 0x80, 0xff, 0x100, 0xffff, 0x10000, DBusMessage.MaxArrayLength, DBusMessage.MaxArrayLength + 1, int.MaxValue, uint.MaxValue];

    private static readonly byte[] s_interestingBytes = [0, 1, 0xff, 0x7f, 0x80, (byte)'a', (byte)'(', (byte)')', (byte)'{', (byte)'}', (byte)'v', (byte)'y', (byte)'s', (byte)'/', (byte)'.', 0xc3, 0xed];

    /// <summary>Corrupts <paramref name="message"/> one to four ways; says how.</summary>
    private static string Mutate(Random random, ref byte[] message)
    {
        var steps = new List<string>();
        for (var step = random.Next(1, 5); step > 0 && message.Length > 0; step--)
        {
            var at = random.Next(message.Length);
            switch (random.Next(7))
            {
                case 0:
                    message[at] = (byte)random.Next(256);
                    steps.Add($"byte {at} random");
                    break;
                case 1:
                    message[at] = s_interestingBytes[random.Next(s_interestingBytes.Length)];
                    steps.Add($"byte {at} = 0x{message[at]:x2}");
                    break;
                case 2 when message.Length >= 4:
                    // A length or count: at a 4-aligned offset, in the message's byte order.
                    at = random.Next(message.Length / 4) * 4;
                    var number = s_interestingNumbers[random.Next(s_interestingNumbers.Length)];
                    if (random.Next(2) == 0) number += (uint)random.Next(-2, 3);
                    var span = message.AsSpan(at, 4);
                    if (message[0] == (byte)'B') System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(span, number);
                    else System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(span, number);
                    steps.Add($"uint32 at {at} = {number}");
                    break;
                case 3:
                    message = message[..at];
                    steps.Add($"cut at {at}");
                    break;
                case 4:
                    var length = random.Next(1, Math.Min(16, message.Length - at) + 1);
                    message = [.. message[..at], .. message.AsSpan(at, length), .. message[at..]];
                    steps.Add($"{length} bytes at {at} repeated");
                    break;
                case 5:
                    var removed = random.Next(1, Math.Min(8, message.Length - at) + 1);
                    message = [.. message[..at], .. message[(at + removed)..]];
                    steps.Add($"{removed} bytes at {at} removed");
                    break;
                default:
                    message[at] ^= (byte)(1 << random.Next(8));
                    steps.Add($"bit flipped at {at}");
                    break;
            }
        }
        // Keep the body length in step with the bytes now and then, so the corruption reaches past the length check.
        if (message.Length >= 16 && random.Next(2) == 0)
        {
            var fieldsLength = message[0] == (byte)'B' ? System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(message.AsSpan(12)) : System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(message.AsSpan(12));
            var headerLength = 16L + fieldsLength + ((8 - (fieldsLength & 7)) & 7);
            if (headerLength <= message.Length)
            {
                var bodyLength = (uint)(message.Length - headerLength);
                if (message[0] == (byte)'B') System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(message.AsSpan(4), bodyLength);
                else System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(message.AsSpan(4), bodyLength);
                steps.Add("body length fixed");
            }
        }
        return string.Join(", ", steps);
    }

    /// <summary>
    /// Runs <paramref name="count"/> inputs on a thread of their own, failing on a foreign exception, a runaway
    /// allocation or a hang; each input is parsed, then read whole when it parses.
    /// </summary>
    /// <returns>How many of the inputs parsed.</returns>
    private static int RunInputs(int count, Func<int, (byte[] Message, string Description)> make)
    {
        string? failure = null;
        var current = -1;
        var parsed = 0;
        var thread = new Thread(() =>
        {
            for (var iteration = 0; iteration < count && failure is null; iteration++)
            {
                current = iteration;
                var (message, description) = make(iteration);
                var before = GC.GetAllocatedBytesForCurrentThread();
                try
                {
                    if (Exercise(message)) parsed++;
                }
                catch (InvalidDBusMessageException)
                {
                }
                catch (Exception ex)
                {
                    failure = Describe(iteration, description, message, $"threw {ex}");
                    break;
                }
                var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
                if (allocated > AllocationOverhead + (AllocationPerByte * message.Length))
                    failure = Describe(iteration, description, message, $"allocated {allocated} bytes for {message.Length}");
            }
        })
        { IsBackground = true, Name = "D-Bus fuzz" };
        thread.Start();
        if (!thread.Join(s_runTimeout)) Assert.Fail($"Input {current} did not finish: the run took over {s_runTimeout.TotalMinutes} minutes.");
        if (failure is not null) Assert.Fail(failure);
        return parsed;
    }

    /// <summary>Parses a message and, if it parses, reads everything in it; returns whether it parsed.</summary>
    private static bool Exercise(byte[] bytes)
    {
        if (bytes.Length >= DBusMessage.FixedHeaderLength) _ = DBusMessage.GetLength(bytes);
        using var message = DBusMessage.Parse(bytes);
        _ = message.Describe();
        _ = (message.Path, message.Interface, message.Member, message.ErrorName, message.Destination, message.Sender, message.ErrorMessage);
        var reader = message.GetReader();
        var signature = message.Signature;
        for (var start = 0; start < signature.Length;)
        {
            var end = DBusSignature.CompleteTypeEnd(signature, start);
            var value = reader.ReadValue(signature[start..end]);
            _ = value.ToString();
            Assert.Equal(value, value);
            start = end;
        }
        Assert.True(reader.IsAtEnd);
        return true;
    }

    private static string Describe(int iteration, string description, byte[] message, string problem)
    {
        var saved = Path.Combine(Path.GetTempPath(), $"cis-dbus-fuzz-{iteration}.bin");
        File.WriteAllBytes(saved, message);
        return $"Input {iteration} ({description}) {problem}. The input is saved at {saved}.";
    }
}

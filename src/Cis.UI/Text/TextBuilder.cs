using System.Runtime.CompilerServices;

namespace Cis.UI;

/// <summary>
/// Text put together piece by piece in a buffer that is kept: what a label shows when it is worked out from values
/// (<c>Label(text =&gt; text.Append($"Page {page} of {count}"))</c>), so that showing a new value makes no string. A
/// piece may have a weight of its own (a match in bold among the words around it).
/// </summary>
/// <remarks>
/// Numbers and other values that format themselves into characters (<see cref="ISpanFormattable"/>) are written
/// straight into the buffer, in the current culture as an interpolated string formats them, without boxing; other
/// values are written as their <see cref="object.ToString"/>. The buffer and the weights' list grow as needed and are
/// kept, so text of a length written before allocates nothing.
/// </remarks>
public sealed class TextBuilder
{
    private char[] _chars = [];
    private int _length;
    // Where each weight starts, the first at 0; NaN is the label's own weight.
    private WeightRun[] _weights = [new(0, float.NaN)];
    private int _weightCount = 1;

    /// <summary>How many characters it holds.</summary>
    public int Length => _length;

    /// <summary>The characters it holds: valid until it is next written to.</summary>
    public ReadOnlySpan<char> Span => _chars.AsSpan(0, _length);

    /// <summary>Whether any of the text has a weight of its own.</summary>
    public bool HasWeights => _weightCount > 1 || !float.IsNaN(_weights[0].Weight);

    /// <summary>Where each weight starts (the first at 0), in order; a weight of NaN is the label's own.</summary>
    internal ReadOnlySpan<WeightRun> Weights => _weights.AsSpan(0, _weightCount);

    /// <summary>Empties it, keeping its buffer.</summary>
    public void Clear()
    {
        _length = 0;
        _weights[0] = new WeightRun(0, float.NaN);
        _weightCount = 1;
    }

    public TextBuilder Append(char value)
    {
        Weigh(float.NaN);
        Reserve(1);
        _chars[_length++] = value;
        return this;
    }

    public TextBuilder Append(string? value) => Append(value.AsSpan());

    public TextBuilder Append(ReadOnlySpan<char> value)
    {
        Weigh(float.NaN);
        Write(value);
        return this;
    }

    /// <summary>Appends <paramref name="value"/> in <paramref name="fontWeight"/> (1 to 1000: 700 is bold), whatever the label's weight.</summary>
    public TextBuilder Append(ReadOnlySpan<char> value, float fontWeight)
    {
        if (!(fontWeight is >= 1 and <= 1000)) throw new ArgumentOutOfRangeException(nameof(fontWeight), fontWeight, "A weight runs from 1 to 1000.");
        if (value.IsEmpty) return this;
        Weigh(fontWeight);
        Write(value);
        return this;
    }

    /// <inheritdoc cref="Append(ReadOnlySpan{char}, float)"/>
    public TextBuilder Append(string? value, float fontWeight) => Append(value.AsSpan(), fontWeight);

    /// <summary>Appends <paramref name="value"/> formatted in the current culture, as an interpolated string formats it.</summary>
    public TextBuilder Append<T>(T value)
    {
        Weigh(float.NaN);
        Format(value, null);
        return this;
    }

    /// <summary>Appends the interpolated string, each value formatted straight into the buffer.</summary>
    public TextBuilder Append([InterpolatedStringHandlerArgument("")] ref AppendHandler handler)
    {
        _ = handler;
        return this;
    }

    /// <summary>Whether it holds the same text with the same weights as <paramref name="other"/>.</summary>
    public bool ContentEquals(TextBuilder other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return Span.SequenceEqual(other.Span) && Weights.SequenceEqual(other.Weights);
    }

    /// <summary>Makes it hold what <paramref name="source"/> holds, up to <paramref name="length"/> characters.</summary>
    internal void CopyFrom(TextBuilder source, int length)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(length, source.Length);
        Clear();
        var weights = source.Weights;
        for (var i = 0; i < weights.Length && weights[i].Start < length; i++)
        {
            var end = i + 1 < weights.Length ? Math.Min(weights[i + 1].Start, length) : length;
            Weigh(weights[i].Weight);
            Write(source.Span[weights[i].Start..end]);
        }
    }

    /// <summary>Appends <paramref name="value"/> in the weight of the text before it.</summary>
    internal void AppendInSameWeight(char value)
    {
        Reserve(1);
        _chars[_length++] = value;
    }

    /// <summary>Starts <paramref name="weight"/> at the end, unless the text there already has it.</summary>
    private void Weigh(float weight)
    {
        ref var last = ref _weights[_weightCount - 1];
        if (last.Weight.Equals(weight)) return;
        if (last.Start == _length)
        {
            // Nothing in the last weight yet: it becomes this one, or goes if the one before it is this one.
            if (_weightCount > 1 && _weights[_weightCount - 2].Weight.Equals(weight)) _weightCount--;
            else last = new WeightRun(_length, weight);
            return;
        }
        if (_weightCount == _weights.Length) Array.Resize(ref _weights, _weights.Length * 2);
        _weights[_weightCount++] = new WeightRun(_length, weight);
    }

    private void Write(ReadOnlySpan<char> value)
    {
        Reserve(value.Length);
        value.CopyTo(_chars.AsSpan(_length));
        _length += value.Length;
    }

    // Optimized from its first call: unoptimized code (the JIT's first tier) boxes a value type to test it for an
    // interface, so a label would allocate for each number until the method was called often enough to be optimized.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void Format<T>(T value, string? format)
    {
        // Not a pattern ("is ISpanFormattable formattable"): the variable would be a boxed copy of a value type.
#pragma warning disable IDE0038
        if (value is ISpanFormattable)
#pragma warning restore IDE0038
        {
            while (true)
            {
                // A constrained call on a value type: no boxing in optimized code (the JIT and NativeAOT specialize it).
                if (((ISpanFormattable)value).TryFormat(_chars.AsSpan(_length), out var written, format, null))
                {
                    _length += written;
                    return;
                }
                Reserve(Math.Max(16, _chars.Length - _length + 1));
            }
        }
        Write(value is IFormattable formattable ? formattable.ToString(format, null) : value?.ToString());
    }

    /// <summary>
    /// Pads what was written from <paramref name="start"/> to <paramref name="alignment"/> characters with spaces, as
    /// composite formatting does: on the left if it is positive, on the right if negative.
    /// </summary>
    private void Align(int start, int alignment)
    {
        var width = Math.Abs(alignment);
        var written = _length - start;
        if (written >= width) return;
        var pad = width - written;
        Reserve(pad);
        if (alignment > 0)
        {
            _chars.AsSpan(start, written).CopyTo(_chars.AsSpan(start + pad));
            _chars.AsSpan(start, pad).Fill(' ');
        }
        else
        {
            _chars.AsSpan(_length, pad).Fill(' ');
        }
        _length += pad;
    }

    private void Reserve(int more)
    {
        if (_length + more <= _chars.Length) return;
        Array.Resize(ref _chars, Math.Max(_length + more, Math.Max(32, _chars.Length * 2)));
    }

    /// <summary>Writes an interpolated string's pieces into a <see cref="TextBuilder"/> as they come.</summary>
    [InterpolatedStringHandler]
    public ref struct AppendHandler
    {
        private readonly TextBuilder _builder;

        public AppendHandler(int literalLength, int formattedCount, TextBuilder builder)
        {
            ArgumentNullException.ThrowIfNull(builder);
            _ = formattedCount;
            _builder = builder;
            builder.Weigh(float.NaN);
            builder.Reserve(literalLength);
        }

        public readonly void AppendLiteral(string value) => _builder.Write(value);

        public readonly void AppendFormatted<T>(T value) => _builder.Format(value, null);

        public readonly void AppendFormatted<T>(T value, string? format) => _builder.Format(value, format);


        public readonly void AppendFormatted(string? value) => _builder.Write(value);

        public readonly void AppendFormatted<T>(T value, int alignment) => AppendFormatted(value, alignment, null);

        public readonly void AppendFormatted<T>(T value, int alignment, string? format)
        {
            var start = _builder._length;
            _builder.Format(value, format);
            _builder.Align(start, alignment);
        }

        public readonly void AppendFormatted(ReadOnlySpan<char> value, int alignment = 0, string? format = null)
        {
            _ = format;
            var start = _builder._length;
            _builder.Write(value);
            _builder.Align(start, alignment);
        }

        public readonly void AppendFormatted(string? value, int alignment, string? format = null) => AppendFormatted(value.AsSpan(), alignment, format);
    }
}

/// <summary>Where a weight starts in a <see cref="TextBuilder"/>'s text; NaN is the label's own.</summary>
internal readonly record struct WeightRun(int Start, float Weight);

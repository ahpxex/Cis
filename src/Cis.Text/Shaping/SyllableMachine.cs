namespace Cis.Text;

/// <summary>
/// A syllable machine of a syllabic shaper: a Ragel scanner, run as Ragel's table-driven C runs it, over the shaper's
/// category of each glyph (<see cref="GlyphInfo.ShaperCategory"/>). Each syllable it finds gets
/// <c>serial &lt;&lt; 4 | type</c> in <see cref="GlyphInfo.Syllable"/>, the serial counting from 1 to 15 and round
/// again, so that neighboring syllables differ; finding a broken one sets <see cref="ScratchFlags.HasBrokenSyllable"/>.
/// The tables come from HarfBuzz (<see cref="SyllableMachines"/>).
/// </summary>
/// <remarks>
/// A scanner keeps the longest match: from the token start <c>ts</c> it reads on while a longer syllable may match,
/// remembering in <c>te</c> where the last complete one ended (and in <c>act</c> which it was), and when it can't go on
/// it records that one and starts again after it. Its actions are of the few kinds <see cref="ActionKind"/> lists,
/// which <c>Cis.Generators syllable-machines</c> checks.
/// </remarks>
internal readonly ref struct SyllableMachine(
    ReadOnlySpan<byte> transKeys, ReadOnlySpan<byte> keySpans, ReadOnlySpan<short> indexOffsets, ReadOnlySpan<byte> indices,
    ReadOnlySpan<byte> transTargets, ReadOnlySpan<byte> transActions, ReadOnlySpan<ushort> actions, ReadOnlySpan<byte> acts, ReadOnlySpan<byte> toStateActions,
    ReadOnlySpan<byte> fromStateActions, ReadOnlySpan<short> eofTransitions, int start)
{
    /// <summary>The flag on a syllable type in the actions that says the syllable is broken.</summary>
    private const int Broken = 0x10;

    private readonly ReadOnlySpan<byte> _transKeys = transKeys;
    private readonly ReadOnlySpan<byte> _keySpans = keySpans;
    private readonly ReadOnlySpan<short> _indexOffsets = indexOffsets;
    private readonly ReadOnlySpan<byte> _indices = indices;
    private readonly ReadOnlySpan<byte> _transTargets = transTargets;
    private readonly ReadOnlySpan<byte> _transActions = transActions;
    private readonly ReadOnlySpan<ushort> _actions = actions;
    private readonly ReadOnlySpan<byte> _acts = acts;
    private readonly ReadOnlySpan<byte> _toStateActions = toStateActions;
    private readonly ReadOnlySpan<byte> _fromStateActions = fromStateActions;
    private readonly ReadOnlySpan<short> _eofTransitions = eofTransitions;
    private readonly int _start = start;

    /// <summary>What a transition does (the low byte of its action; the high byte is its argument).</summary>
    private enum ActionKind : byte
    {
        None,
        /// <summary><c>te = p + 1</c>: a syllable may end after this glyph.</summary>
        TokenEnd,
        /// <summary><c>te = p + 1; act = argument</c>: a syllable of the act's type may end after this glyph.</summary>
        TokenEndAct,
        /// <summary><c>te = p; p--</c>, then the syllable of the argument's type ends before this glyph.</summary>
        FoundBefore,
        /// <summary><c>te = p + 1</c>, then the syllable of the argument's type ends after this glyph.</summary>
        FoundThrough,
        /// <summary><c>p = te - 1</c>, then the syllable of the argument's type ends where the last one could.</summary>
        FoundAtTokenEnd,
        /// <summary><c>p = te - 1</c>, then the syllable of the type <c>act</c> names ends where the last one could.</summary>
        FoundByAct,
    }

    /// <summary>Finds the syllables of all the buffer's glyphs.</summary>
    public void Find(GlyphBuffer buffer) => Run(buffer, default, filtered: false);

    /// <summary>
    /// Finds the syllables of the glyphs at <paramref name="positions"/> (ascending buffer indices), the others
    /// skipped: each syllable spans from the glyph it starts at to the glyph the next starts at, so the skipped glyphs
    /// join the syllable before them, those at the end the last one (HarfBuzz's Universal Shaping Engine skips
    /// joiners this way).
    /// </summary>
    public void Find(GlyphBuffer buffer, ReadOnlySpan<int> positions) => Run(buffer, positions, filtered: true);

    private void Run(GlyphBuffer buffer, ReadOnlySpan<int> positions, bool filtered)
    {
        var info = buffer.Info;
        var length = buffer.Length;
        var pe = filtered ? positions.Length : length;
        var eof = pe;
        int cs = _start, p = 0, ts = 0, te = 0, act = 0, trans;
        var serial = 1;

        if (p == pe) goto TestEof;
    Resume:
        if (_fromStateActions[cs] != 0) ts = p;
        {
            int category = info[filtered ? positions[p] : p].ShaperCategory;
            var keys = cs << 1;
            int span = _keySpans[cs];
            var offset = span > 0 && _transKeys[keys] <= category && category <= _transKeys[keys + 1] ? category - _transKeys[keys] : span;
            trans = _indices[_indexOffsets[cs] + offset];
        }
    EofTrans:
        cs = _transTargets[trans];
        var action = _actions[_transActions[trans]];
        var argument = action >> 8;
        switch ((ActionKind)(action & 0xFF))
        {
            case ActionKind.TokenEnd:
                te = p + 1;
                break;
            case ActionKind.TokenEndAct:
                te = p + 1;
                act = argument;
                break;
            case ActionKind.FoundBefore:
                te = p;
                p--;
                Found(buffer, positions, filtered, ts, te, argument, ref serial);
                break;
            case ActionKind.FoundThrough:
                te = p + 1;
                Found(buffer, positions, filtered, ts, te, argument, ref serial);
                break;
            case ActionKind.FoundAtTokenEnd:
                p = te - 1;
                Found(buffer, positions, filtered, ts, te, argument, ref serial);
                break;
            case ActionKind.FoundByAct:
                if (act < _acts.Length && _acts[act] != 0xFF)
                {
                    p = te - 1;
                    Found(buffer, positions, filtered, ts, te, _acts[act], ref serial);
                }
                break;
        }
        if (_toStateActions[cs] != 0) ts = 0;
        if (++p != pe) goto Resume;
    TestEof:
        if (p == eof && _eofTransitions[cs] > 0)
        {
            trans = _eofTransitions[cs] - 1;
            goto EofTrans;
        }
    }

    /// <summary>Records the syllable from token positions <paramref name="ts"/> to <paramref name="te"/>.</summary>
    private static void Found(GlyphBuffer buffer, ReadOnlySpan<int> positions, bool filtered, int ts, int te, int type, ref int serial)
    {
        var info = buffer.Info;
        var syllable = (byte)((serial << 4) | (type & 0x0F));
        var end = !filtered ? te : te < positions.Length ? positions[te] : buffer.Length;
        for (var i = filtered ? positions[ts] : ts; i < end; i++) info[i].Syllable = syllable;
        if (++serial == 16) serial = 1;
        if ((type & Broken) != 0) buffer.Scratch |= ScratchFlags.HasBrokenSyllable;
    }
}

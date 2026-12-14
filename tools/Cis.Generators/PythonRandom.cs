namespace Cis.Generators;

/// <summary>
/// The random numbers of CPython's <c>random.Random</c> seeded with an integer, bit for bit: the Mersenne Twister
/// (MT19937) seeded by <c>init_by_array</c> with the seed's 32-bit words, and the methods the test data was first drawn
/// with in Python (<c>random</c>, <c>getrandbits</c>, <c>randint</c>, <c>choice</c>), so that data drawn from a seed
/// before is drawn the same again.
/// </summary>
internal sealed class PythonRandom
{
    private const int N = 624;
    private const int M = 397;

    private readonly uint[] _state = new uint[N];
    private int _index;

    public PythonRandom(long seed)
    {
        // Python seeds with the absolute value's 32-bit words, least significant first (one zero word for zero).
        var magnitude = (ulong)Math.Abs(seed);
        uint[] key = magnitude >> 32 == 0 ? [(uint)magnitude] : [(uint)magnitude, (uint)(magnitude >> 32)];
        InitByArray(key);
    }

    /// <summary>A float in [0, 1) with 53 random bits, as <c>random.random()</c>.</summary>
    public double NextDouble()
    {
        var a = NextUInt32() >> 5;
        var b = NextUInt32() >> 6;
        return (a * 67108864.0 + b) * (1.0 / 9007199254740992.0);
    }

    /// <summary><paramref name="bits"/> random bits (at most 32), as <c>random.getrandbits(bits)</c>.</summary>
    public uint GetRandBits(int bits)
    {
        if (bits is < 0 or > 32) throw new ArgumentOutOfRangeException(nameof(bits));
        return bits == 0 ? 0 : NextUInt32() >> (32 - bits);
    }

    /// <summary>An integer in [<paramref name="low"/>, <paramref name="high"/>], as <c>random.randint(low, high)</c>.</summary>
    public int NextInt(int low, int high)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(high, low);
        return low + Below(high - low + 1);
    }

    /// <summary>An integer in [<paramref name="start"/>, <paramref name="stop"/>), as <c>random.randrange(start, stop)</c>.</summary>
    public int Range(int start, int stop)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(stop, start);
        return start + Below(stop - start);
    }

    /// <summary>An item of <paramref name="items"/>, as <c>random.choice(items)</c>.</summary>
    public T Choice<T>(IReadOnlyList<T> items)
    {
        if (items.Count == 0) throw new ArgumentException("an empty sequence", nameof(items));
        return items[Below(items.Count)];
    }

    /// <summary>An integer in [0, <paramref name="n"/>), by rejection on as many bits as n has (<c>_randbelow</c>).</summary>
    public int Below(int n)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(n);
        var bits = 32 - System.Numerics.BitOperations.LeadingZeroCount((uint)n);
        var r = GetRandBits(bits);
        while (r >= (uint)n) r = GetRandBits(bits);
        return (int)r;
    }

    public uint NextUInt32()
    {
        if (_index >= N) Twist();
        var y = _state[_index++];
        y ^= y >> 11;
        y ^= (y << 7) & 0x9D2C5680u;
        y ^= (y << 15) & 0xEFC60000u;
        y ^= y >> 18;
        return y;
    }

    private void InitGenRand(uint seed)
    {
        _state[0] = seed;
        for (var i = 1; i < N; i++) _state[i] = 1812433253u * (_state[i - 1] ^ (_state[i - 1] >> 30)) + (uint)i;
        _index = N;
    }

    private void InitByArray(uint[] key)
    {
        InitGenRand(19650218u);
        int i = 1, j = 0;
        for (var k = Math.Max(N, key.Length); k > 0; k--)
        {
            _state[i] = (_state[i] ^ ((_state[i - 1] ^ (_state[i - 1] >> 30)) * 1664525u)) + key[j] + (uint)j;
            i++;
            j++;
            if (i >= N)
            {
                _state[0] = _state[N - 1];
                i = 1;
            }
            if (j >= key.Length) j = 0;
        }
        for (var k = N - 1; k > 0; k--)
        {
            _state[i] = (_state[i] ^ ((_state[i - 1] ^ (_state[i - 1] >> 30)) * 1566083941u)) - (uint)i;
            i++;
            if (i >= N)
            {
                _state[0] = _state[N - 1];
                i = 1;
            }
        }
        _state[0] = 0x80000000u;
    }

    private void Twist()
    {
        for (var k = 0; k < N; k++)
        {
            var y = (_state[k] & 0x80000000u) | (_state[(k + 1) % N] & 0x7FFFFFFFu);
            _state[k] = _state[(k + M) % N] ^ (y >> 1) ^ ((y & 1) == 0 ? 0 : 0x9908B0DFu);
        }
        _index = 0;
    }
}

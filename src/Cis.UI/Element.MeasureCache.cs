using System.Runtime.CompilerServices;

namespace Cis.UI;

public abstract partial class Element
{
    /// <summary>
    /// What an element found for the last few spaces it was measured in since it last changed (see
    /// <see cref="Measure"/>): what it asked for and what it needed, for each space and whether it was for the least
    /// size, at one scale. Holds as many as a flex panel measures a child in (for the length it wants, the least it can
    /// be, the length it gets, and the length it is arranged at), replacing the oldest past that.
    /// </summary>
    private sealed class MeasureCache
    {
        private Entries _entries;
        private int _count;
        private int _next;
        private float _scale;

        public void Clear(float scale)
        {
            _count = 0;
            _next = 0;
            _scale = scale;
        }

        public void ClearIfOtherScale(float scale)
        {
            if (scale != _scale) Clear(scale);
        }

        public void Add(Size available, bool least, Size desired, Size wanted)
        {
            var entry = new Entry(available, least, desired, wanted);
            for (var i = 0; i < _count; i++)
            {
                if (_entries[i].Available == available && _entries[i].Least == least)
                {
                    _entries[i] = entry;
                    return;
                }
            }
            if (_count < Entries.Length)
            {
                _entries[_count++] = entry;
                return;
            }
            _entries[_next] = entry;
            _next = (_next + 1) % Entries.Length;
        }

        public bool TryGet(Size available, bool least, float scale, out Size desired, out Size wanted)
        {
            if (scale == _scale)
            {
                for (var i = 0; i < _count; i++)
                {
                    ref readonly var entry = ref _entries[i];
                    if (entry.Available == available && entry.Least == least)
                    {
                        desired = entry.Desired;
                        wanted = entry.Wanted;
                        return true;
                    }
                }
            }
            desired = default;
            wanted = default;
            return false;
        }

        private readonly record struct Entry(Size Available, bool Least, Size Desired, Size Wanted);

        [InlineArray(Length)]
        private struct Entries
        {
            public const int Length = 4;
            private Entry _first;
        }
    }
}

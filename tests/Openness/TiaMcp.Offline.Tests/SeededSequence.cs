using System;

namespace TiaMcp.Offline.Tests
{
    /// <summary>Repeatable test data: a SplitMix64 sequence, so the same seed always builds the same networks.</summary>
    internal sealed class SeededSequence
    {
        private ulong _state;

        internal SeededSequence(int seed) => _state = unchecked((ulong)seed);

        internal int Next() => (int)(NextBits() >> 33);

        internal int Next(int maxValue) => Next(0, maxValue);

        internal int Next(int minValue, int maxValue)
        {
            if (maxValue < minValue) throw new ArgumentOutOfRangeException(nameof(maxValue));
            return maxValue == minValue ? minValue : minValue + (int)(NextBits() % (ulong)(maxValue - minValue));
        }

        private ulong NextBits()
        {
            ulong z = _state += 0x9E3779B97F4A7C15;
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EB;
            return z ^ (z >> 31);
        }
    }
}

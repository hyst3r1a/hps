using System;
using System.Diagnostics;

namespace ARPG.Graph
{
    /// <summary>
    /// Accumulates per-opcode execution time across all skill runs in the session.
    /// Only the "heavy" managed opcodes are timed (math/predicate/flow ops are so
    /// fast that timing them would dominate the measurement).
    ///
    /// Values are raw Stopwatch ticks; <see cref="MeanUs"/> converts at read time
    /// so no floating-point rounding accumulates in the hot path.
    ///
    /// Reset automatically at Play Mode start via <see cref="RuntimeInitializeOnLoadMethod"/>.
    /// Call <see cref="Clear"/> from a HUD button to reset mid-session.
    /// </summary>
    public static class SkillNodeTimings
    {
        private const int TableSize = 256; // one slot per OpCode value

        private static readonly long[] _ticks = new long[TableSize];
        private static readonly int[]  _calls = new int[TableSize];

        [UnityEngine.RuntimeInitializeOnLoadMethod(
            UnityEngine.RuntimeInitializeLoadType.BeforeSceneLoad)]
        public static void Clear()
        {
            Array.Clear(_ticks, 0, TableSize);
            Array.Clear(_calls, 0, TableSize);
        }

        /// <summary>
        /// Records <paramref name="elapsedTicks"/> (from <see cref="Stopwatch.GetTimestamp"/>
        /// difference) for the given opcode. Called from the VM hot path — no GC.
        /// </summary>
        public static void Record(OpCode code, long elapsedTicks)
        {
            int i = (int)code;
            _ticks[i] += elapsedTicks;
            _calls[i]++;
        }

        /// <param name="code">The opcode to query.</param>
        /// <returns>Mean execution time in microseconds, or 0 if never called.</returns>
        public static double MeanUs(OpCode code)
        {
            int i = (int)code;
            if (_calls[i] == 0) return 0.0;
            return _ticks[i] * 1_000_000.0 / Stopwatch.Frequency / _calls[i];
        }

        /// <returns>Total accumulated time in microseconds.</returns>
        public static double TotalUs(OpCode code)
        {
            int i = (int)code;
            return _ticks[i] * 1_000_000.0 / Stopwatch.Frequency;
        }

        public static int CallCount(OpCode code) => _calls[(int)code];
    }
}

using System;
using UnityEngine;

namespace ARPG.Graph
{
    /// <summary>
    /// Two separate ring buffers of per-run VM execution times (µs):
    /// one for skill activations (<see cref="IsHook"/> = false) and one for
    /// projectile hook sub-programs (<see cref="IsHook"/> = true).
    ///
    /// Written by <see cref="SkillExecutor.Run"/> on every invocation via the
    /// <see cref="SkillFrame.IsHook"/> flag; read by <see cref="SkillProfilerHUD"/>.
    /// Cleared automatically at the start of each Play Mode session.
    /// </summary>
    public static class SkillCastStats
    {
        private const int Capacity = 1000;

        private static readonly double[] _castBuf = new double[Capacity];
        private static readonly double[] _hookBuf = new double[Capacity];
        private static readonly double[] _sort    = new double[Capacity];

        private static int _castHead, _castCount;
        private static int _hookHead, _hookCount;

        public static int CastCount => _castCount;
        public static int HookCount => _hookCount;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void Reset()
        {
            _castHead = _castCount = 0;
            _hookHead = _hookCount = 0;
        }

        public static void Record(double microseconds, bool isHook)
        {
            if (isHook)
            {
                _hookBuf[_hookHead] = microseconds;
                _hookHead = (_hookHead + 1) % Capacity;
                if (_hookCount < Capacity) _hookCount++;
            }
            else
            {
                _castBuf[_castHead] = microseconds;
                _castHead = (_castHead + 1) % Capacity;
                if (_castCount < Capacity) _castCount++;
            }
        }

        public static double LastCastUs =>
            _castCount == 0 ? 0.0 : _castBuf[(_castHead - 1 + Capacity) % Capacity];

        public static double LastHookUs =>
            _hookCount == 0 ? 0.0 : _hookBuf[(_hookHead - 1 + Capacity) % Capacity];

        public readonly struct Stats
        {
            public readonly double Mean, Median, P99;
            public readonly int    N;
            public Stats(double mean, double median, double p99, int n)
            { Mean = mean; Median = median; P99 = p99; N = n; }
        }

        public static Stats ComputeCast(int maxSamples = int.MaxValue) =>
            Compute(_castBuf, _castHead, _castCount, maxSamples);

        public static Stats ComputeHook(int maxSamples = int.MaxValue) =>
            Compute(_hookBuf, _hookHead, _hookCount, maxSamples);

        private static Stats Compute(double[] buf, int head, int count, int maxSamples)
        {
            int n = Mathf.Min(count, maxSamples);
            if (n == 0) return new Stats(0, 0, 0, 0);

            for (int i = 0; i < n; i++)
                _sort[i] = buf[(head - 1 - i + Capacity) % Capacity];

            Array.Sort(_sort, 0, n);

            double sum = 0;
            for (int i = 0; i < n; i++) sum += _sort[i];

            return new Stats(
                mean:   sum / n,
                median: _sort[n / 2],
                p99:    _sort[Math.Max(0, (int)(n * 0.99) - 1)],
                n:      n);
        }
    }
}

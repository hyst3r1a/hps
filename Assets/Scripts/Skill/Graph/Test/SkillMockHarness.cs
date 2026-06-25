using System;
using System.Diagnostics;
using UnityEngine;

#if UNITY_EDITOR
using UnityEditor;
#endif

namespace ARPG.Graph
{
    /// <summary>
    /// Standalone test harness for the skill graph VM. Measures per-run timing and
    /// GC allocation so regressions are caught before they ship.
    ///
    /// Usage (editor menu): <c>ARPG / Test / Run Skill Mock Harness</c>.
    /// Usage (code): call <see cref="Measure"/> or <see cref="AssertPurePathZeroGC"/>
    /// from any test or editor script.
    ///
    /// GC contract on the pure path (programs whose managed ops do nothing):
    /// after two warm-up runs the frame pool is primed; subsequent runs must allocate
    /// 0 bytes. <see cref="AssertPurePathZeroGC"/> enforces this and throws on failure.
    /// </summary>
    public static class SkillMockHarness
    {
        // ------------------------------------------------------------------ types --

        public readonly struct MeasureResult
        {
            /// <summary>Mean execution time in microseconds.</summary>
            public readonly double MeanUs;
            /// <summary>Median execution time in microseconds.</summary>
            public readonly double MedianUs;
            /// <summary>99th-percentile execution time in microseconds.</summary>
            public readonly double P99Us;
            /// <summary>Total GC bytes allocated across all measured iterations (not warmup).</summary>
            public readonly long GCBytesTotal;
            /// <summary>Average GC bytes per iteration.</summary>
            public readonly long GCBytesPerRun;
            /// <summary>Number of measured iterations.</summary>
            public readonly int Iterations;

            public MeasureResult(double meanUs, double medianUs, double p99Us,
                                 long gcTotal, int iterations)
            {
                MeanUs        = meanUs;
                MedianUs      = medianUs;
                P99Us         = p99Us;
                GCBytesTotal  = gcTotal;
                GCBytesPerRun = iterations > 0 ? gcTotal / iterations : 0;
                Iterations    = iterations;
            }

            public override string ToString() =>
                $"mean={MeanUs:F2}µs  median={MedianUs:F2}µs  p99={P99Us:F2}µs  " +
                $"GC={GCBytesTotal}B total ({GCBytesPerRun}B/run)  n={Iterations}";
        }

        // ------------------------------------------------------------------ api --

        /// <summary>
        /// Builds a minimal <see cref="SkillContext"/> with no real MonoBehaviours.
        /// Stat reads return 0; status checks return false; Target is null.
        /// Sufficient for programs that exercise math / predicate / branch ops.
        /// </summary>
        public static SkillContext BuildContext(Vector3 direction = default)
        {
            return new SkillContext
            {
                User      = null,
                Stats     = null,
                Statuses  = null,
                Origin    = null,
                Direction = direction == default ? Vector3.forward : direction,
                Target    = null,
            };
        }

        /// <summary>
        /// Runs <paramref name="program"/> <paramref name="iterations"/> times and
        /// returns timing + GC statistics. Uses two warm-up runs to prime the pool
        /// before measurement begins.
        /// </summary>
        public static MeasureResult Measure(
            SkillProgram program,
            SkillContext ctx = null,
            int iterations = 1000,
            SkillGraphRunner runner = null)
        {
            if (program == null) throw new ArgumentNullException(nameof(program));
            if (ctx == null) ctx = BuildContext();
            if (iterations < 1) iterations = 1;

            var pool      = new SkillFramePool();
            var scheduler = new SkillScheduler(pool, runner);

            // Warm-up: prime the pool and JIT the hot path.
            for (int w = 0; w < 3; w++)
            {
                RunOnce(program, ctx, pool, scheduler, runner);
                scheduler.Tick(100f); // flush any parked delays from warmup
            }

            // Measured batch.
            double[] timesUs = new double[iterations];
            long gcBefore    = (long)GC.GetAllocatedBytesForCurrentThread();
            var  sw          = Stopwatch.StartNew();

            for (int i = 0; i < iterations; i++)
            {
                var ts = Stopwatch.GetTimestamp();
                RunOnce(program, ctx, pool, scheduler, runner);
                double elapsed = (Stopwatch.GetTimestamp() - ts) * 1_000_000.0 / Stopwatch.Frequency;
                timesUs[i] = elapsed;
            }

            sw.Stop();
            long gcAfter = (long)GC.GetAllocatedBytesForCurrentThread();

            // Flush scheduler so pooled frames don't accumulate.
            scheduler.Tick(100f);

            Array.Sort(timesUs);
            double mean = 0;
            for (int i = 0; i < iterations; i++) mean += timesUs[i];
            mean /= iterations;

            return new MeasureResult(
                meanUs:     mean,
                medianUs:   timesUs[iterations / 2],
                p99Us:      timesUs[(int)(iterations * 0.99)],
                gcTotal:    gcAfter - gcBefore,
                iterations: iterations);
        }

        /// <summary>
        /// Asserts that after warm-up the program allocates 0 GC bytes per run.
        /// Throws <see cref="Exception"/> with diagnostics on failure.
        /// Call from unit tests or the editor menu to catch regressions.
        /// </summary>
        public static void AssertPurePathZeroGC(
            SkillProgram program,
            SkillContext ctx = null,
            SkillGraphRunner runner = null)
        {
            if (program == null) throw new ArgumentNullException(nameof(program));
            if (ctx == null) ctx = BuildContext();

            var pool      = new SkillFramePool();
            var scheduler = new SkillScheduler(pool, runner);

            // Warm-up
            for (int w = 0; w < 5; w++)
            {
                RunOnce(program, ctx, pool, scheduler, runner);
                scheduler.Tick(100f);
            }

            // Single measured run.
            long before = (long)GC.GetAllocatedBytesForCurrentThread();
            RunOnce(program, ctx, pool, scheduler, runner);
            scheduler.Tick(100f);
            long after = (long)GC.GetAllocatedBytesForCurrentThread();

            long delta = after - before;
            if (delta != 0)
                throw new Exception(
                    $"[SkillMockHarness] Zero-GC assertion failed on '{program.Id}': " +
                    $"allocated {delta} bytes. " +
                    "Check for unintended allocations in the VM hot path (boxing, closures, new).");

            UnityEngine.Debug.Log($"[SkillMockHarness] Zero-GC assertion passed for '{program.Id}'.");
        }

        /// <summary>
        /// Runs <paramref name="program"/>'s OnActivate path a couple of times against a
        /// side-effect-free mock context (null origin/target → spawns and damage no-op) to
        /// force the Mono JIT of the executor before the first real cast. Eliminates the
        /// first-cast latency spike. Cheap; safe to call at load. No-op for null/empty programs.
        /// </summary>
        public static void Warmup(SkillProgram program)
        {
            if (program == null) return;
            int entry = program.EntryFor(SkillTrigger.OnActivate);
            if (entry < 0) return;

            var pool      = new SkillFramePool();
            var scheduler = new SkillScheduler(pool, null);
            SkillContext ctx = BuildContext();

            for (int i = 0; i < 2; i++)
            {
                SkillFrame frame = pool.Acquire(program, ctx);
                SkillExecutor.Run(frame, entry, scheduler, null);
                scheduler.Tick(100f); // flush any delay barriers hit during warmup
            }
        }

        // ------------------------------------------------------------------ helpers --

        private static void RunOnce(
            SkillProgram program,
            SkillContext ctx,
            SkillFramePool pool,
            SkillScheduler scheduler,
            SkillGraphRunner runner)
        {
            int entry = program.EntryFor(SkillTrigger.OnActivate);
            if (entry < 0) return;

            SkillFrame frame = pool.Acquire(program, ctx);
            SkillExecutor.Run(frame, entry, scheduler, runner);
        }

#if UNITY_EDITOR
        // ------------------------------------------------------------------ menu --

        [MenuItem("ARPG/Test/Run Skill Mock Harness (Synthetic)")]
        private static void RunFromMenu()
        {
            // Build a tiny synthetic program: Const(42) -> Halt.
            // This exercises the pool, register reset, and the VM loop with zero GC.
            var ops = new[]
            {
                new SkillOp(OpCode.Const, dst: 0, a: 0),
                new SkillOp(OpCode.Halt),
            };
            int trigCount = Enum.GetValues(typeof(SkillTrigger)).Length;
            var entries   = new int[trigCount];
            for (int i = 0; i < trigCount; i++) entries[i] = -1;
            entries[(int)SkillTrigger.OnActivate] = 0;

            var program = new SkillProgram(
                ops, new float[] { 42f }, System.Array.Empty<int>(),
                entries, System.Array.Empty<ManagedOpData>(),
                System.Array.Empty<SubProgramRef>(),
                1, 0, 0, "Mock", 0f, 1, SkillTargeting.Forward);

            UnityEngine.Debug.Log("[SkillMockHarness] Running 10 000-iteration benchmark...");
            MeasureResult result = Measure(program, iterations: 10_000);
            UnityEngine.Debug.Log($"[SkillMockHarness] {result}");

            AssertPurePathZeroGC(program);
        }

        /// <summary>
        /// Finds every <see cref="SkillGraphAsset"/> in the project, bakes it, and
        /// runs 10 000 timed iterations. Results are printed to the Console.
        /// GC-zero assertion is run for each asset and logged as a warning on failure.
        /// </summary>
        [MenuItem("ARPG/Test/Benchmark All Skill Graphs")]
        private static void BenchmarkAllGraphs()
        {
            string[] guids = AssetDatabase.FindAssets("t:SkillGraphAsset");
            if (guids.Length == 0)
            {
                UnityEngine.Debug.Log("[SkillMockHarness] No SkillGraphAsset found in the project.");
                return;
            }

            UnityEngine.Debug.Log($"[SkillMockHarness] Benchmarking {guids.Length} skill graph(s)...");

            foreach (string guid in guids)
            {
                string path  = AssetDatabase.GUIDToAssetPath(guid);
                var    asset = AssetDatabase.LoadAssetAtPath<SkillGraphAsset>(path);
                if (asset == null) continue;

                SkillProgram program = SkillBaker.Bake(asset);
                if (program == null)
                {
                    UnityEngine.Debug.LogWarning($"[SkillMockHarness] Bake failed for '{asset.name}'.");
                    continue;
                }

                MeasureResult r = Measure(program, iterations: 10_000);
                UnityEngine.Debug.Log($"[SkillMockHarness] '{asset.name}'  " +
                                      $"{program.Ops.Length} ops  {r}");

                try   { AssertPurePathZeroGC(program); }
                catch (Exception e) { UnityEngine.Debug.LogWarning(e.Message); }
            }

            UnityEngine.Debug.Log("[SkillMockHarness] Done.");
        }
#endif
    }
}

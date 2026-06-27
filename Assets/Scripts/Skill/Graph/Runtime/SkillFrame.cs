using System.Collections.Generic;

namespace ARPG.Graph
{
    /// <summary>
    /// Per-activation mutable VM state. Pooled and reused across activations via
    /// <see cref="SkillFramePool"/>; <see cref="Reset"/> resizes the register files
    /// only when the new program needs more capacity than the pooled arrays have,
    /// so the steady-state hot path allocates nothing.
    /// </summary>
    public sealed class SkillFrame
    {
        public SkillProgram Program;
        public SkillContext Ctx;

        public float[] RegF = System.Array.Empty<float>();
        public int[] RegI = System.Array.Empty<int>();
        public object[] RegObj = System.Array.Empty<object>();

        /// <summary>Program counter (index into <see cref="SkillProgram.Ops"/>).</summary>
        public int Pc;

        /// <summary>Per-cast xorshift RNG state (seeded on Reset). Never 0.</summary>
        public uint Rng;

        /// <summary>
        /// Bumped each time the frame is released to the pool. The scheduler stores
        /// the version with each suspended entry and drops the resume if the frame
        /// was recycled in the meantime (stale-handle guard).
        /// </summary>
        public int PoolVersion;

        /// <summary>
        /// True when this frame is executing a projectile lifecycle hook sub-program
        /// rather than a top-level skill activation. Set by
        /// <see cref="SkillGraphRunner.RunHook"/> immediately after pool acquire.
        /// Used by <see cref="SkillCastStats"/> to route timing into the hook bucket.
        /// </summary>
        public bool IsHook;

        private static uint _seedCounter = 0x9E3779B9u;

        public void Reset(SkillProgram program, SkillContext ctx)
        {
            Program = program;
            Ctx = ctx;
            Pc = 0;

            if (RegF.Length < program.RegCountF)
                RegF = new float[program.RegCountF];
            if (RegI.Length < program.RegCountI)
                RegI = new int[program.RegCountI];
            if (RegObj.Length < program.RegCountObj)
                RegObj = new object[program.RegCountObj];

            // Clear only the live portion; pooled tails are overwritten on demand.
            for (int i = 0; i < program.RegCountF; i++) RegF[i] = 0f;
            for (int i = 0; i < program.RegCountI; i++) RegI[i] = 0;
            for (int i = 0; i < program.RegCountObj; i++) RegObj[i] = null;

            IsHook = false; // caller sets true for hook sub-programs

            // Seed RNG; xorshift requires non-zero state.
            uint seed = unchecked(_seedCounter += 0x9E3779B9u);
            Rng = seed == 0u ? 1u : seed;
        }
    }

    /// <summary>
    /// Free-list pool of <see cref="SkillFrame"/>s. Acquire pulls a recycled frame
    /// (or allocates one on a cold pool); Release nulls out the object register
    /// file so GameObject/Projectile references don't leak, and bumps
    /// <see cref="SkillFrame.PoolVersion"/> to invalidate any in-flight scheduler
    /// resume that still points at this frame.
    /// </summary>
    public sealed class SkillFramePool
    {
        private readonly Stack<SkillFrame> _free = new();

        public SkillFrame Acquire(SkillProgram program, SkillContext ctx)
        {
            SkillFrame frame = _free.Count > 0 ? _free.Pop() : new SkillFrame();
            frame.Reset(program, ctx);
            return frame;
        }

        public void Release(SkillFrame frame)
        {
            if (frame == null)
                return;

            // Null object refs so the pool doesn't pin GameObjects/Projectiles.
            object[] regObj = frame.RegObj;
            for (int i = 0; i < regObj.Length; i++)
                regObj[i] = null;

            frame.Program = null;
            frame.Ctx = default;  // zero the struct; clears all reference-type fields
            frame.PoolVersion++;
            _free.Push(frame);
        }
    }
}

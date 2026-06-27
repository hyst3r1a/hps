namespace ARPG.Graph
{
    /// <summary>
    /// Per-projectile graph hook binding. One instance is allocated in
    /// <see cref="Projectile.Awake"/> and lives for the GameObject's lifetime — no
    /// per-spawn allocation. <see cref="Reset"/> re-purposes it for each new cast;
    /// <see cref="Deactivate"/> marks it inactive when the projectile returns to the pool.
    ///
    /// When <see cref="IsActive"/> is false the projectile has no graph sub-program;
    /// all hook checks short-circuit.
    /// </summary>
    public sealed class ProjectileBinding
    {
        /// <summary>The baked program that owns the sub-program table. Null when inactive.</summary>
        public SkillProgram Program;

        /// <summary>Index into <see cref="SkillProgram.SubPrograms"/>. -1 = inactive (no hooks).</summary>
        public int SubProgramIndex = -1;

        /// <summary>
        /// Frozen snapshot of the parent activation's context. Carries User/Stats/Origin so hook
        /// frames inherit the right character data. Value type — copied at Reset time, not shared
        /// with the live frame.
        /// </summary>
        public SkillContext SourceCtx;

        /// <summary>Host that owns the frame pool and scheduler — required to execute hooks.</summary>
        public SkillGraphRunner Runner;

        /// <summary>True when this binding is wired to a live sub-program.</summary>
        public bool IsActive => SubProgramIndex >= 0;

        /// <summary>
        /// Wires this binding to a new projectile spawn. Called by <see cref="SkillExecutor"/>
        /// immediately after the projectile is obtained from the pool (before Initialize).
        /// </summary>
        public void Reset(SkillProgram program, int subProgramIndex, in SkillContext ctx, SkillGraphRunner runner)
        {
            Program         = program;
            SubProgramIndex = subProgramIndex;
            SourceCtx       = ctx;   // value copy — frozen snapshot
            Runner          = runner;
        }

        /// <summary>Clears the binding so the pooled projectile carries no stale hook references.</summary>
        public void Deactivate()
        {
            Program         = null;
            SubProgramIndex = -1;
            SourceCtx       = default;
            Runner          = null;
        }
    }
}

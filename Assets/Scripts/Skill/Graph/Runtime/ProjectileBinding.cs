namespace ARPG.Graph
{
    /// <summary>
    /// Replaces the four <c>Action&lt;&gt;</c> delegate fields on
    /// <see cref="Projectile"/> when it is spawned from the node-graph path.
    /// Each live projectile holds one binding; when a lifecycle event fires
    /// (OnHit, OnMiss, …) the projectile calls
    /// <see cref="SkillGraphRunner.RunHook"/> which acquires a pooled frame and
    /// runs the matching entry inside the projectile sub-program.
    ///
    /// Zero closures, zero per-projectile allocation beyond the binding itself
    /// (one allocation per spawned projectile, unavoidable — closures would cost
    /// four).
    /// </summary>
    public sealed class ProjectileBinding
    {
        /// <summary>The baked program that owns the sub-program table.</summary>
        public readonly SkillProgram Program;

        /// <summary>Index into <see cref="SkillProgram.SubPrograms"/> for this projectile's behaviour graph.</summary>
        public readonly int SubProgramIndex;

        /// <summary>
        /// Shallow copy of the parent activation's context. Carries User/Stats/
        /// Statuses/Origin so hook frames inherit the right character data without
        /// holding the parent <see cref="SkillFrame"/> (which is pooled and may be
        /// recycled before the projectile lands).
        /// </summary>
        public readonly SkillContext SourceCtx;

        /// <summary>Host that owns the frame pool and scheduler — required to execute hooks.</summary>
        public readonly SkillGraphRunner Runner;

        /// <summary>
        /// Per-projectile float variables. Live for the projectile's lifetime; shared across all
        /// OnHit firings of this same projectile instance. Use GetProjectileVariable/SetProjectileVariable
        /// nodes to read/write (e.g. a pierce counter).
        /// Sized to <see cref="SkillProgram.ProjectilePersistentCount"/>; empty array when none are used.
        /// </summary>
        public readonly float[] PersistentF;

        public ProjectileBinding(
            SkillProgram program,
            int subProgramIndex,
            SkillContext sourceCtx,
            SkillGraphRunner runner,
            int persistentCount = 0)
        {
            Program         = program;
            SubProgramIndex = subProgramIndex;
            SourceCtx       = sourceCtx;
            Runner          = runner;
            PersistentF     = persistentCount > 0 ? new float[persistentCount] : System.Array.Empty<float>();
        }
    }
}

namespace ARPG.Graph
{
    /// <summary>
    /// An immutable compiled skill, produced by <see cref="SkillBaker.Bake"/> and
    /// executed by <see cref="SkillExecutor"/>. It is a plain class (not a
    /// ScriptableObject): the authoring data lives in <see cref="SkillGraphAsset"/>,
    /// and a program is the baked, allocation-free-to-run image of it. A single
    /// program is shared by every activation; per-activation mutable state lives in
    /// <see cref="SkillFrame"/>.
    /// </summary>
    public sealed class SkillProgram
    {
        // --- Code & data pools ---
        public readonly SkillOp[] Ops;
        public readonly float[] ConstF;
        public readonly int[] ConstI;

        /// <summary>Entry op index per <see cref="SkillTrigger"/>, indexed by (int)trigger; -1 when the trigger has no graph. Length = SkillTrigger enum count.</summary>
        public readonly int[] EntryByTrigger;

        /// <summary>Managed side-table indexed by ops that carry an 'A' managed-data index.</summary>
        public readonly ManagedOpData[] Managed;

        /// <summary>Baked projectile sub-programs (Phase 1: empty; filled by the merge phase).</summary>
        public readonly SubProgramRef[] SubPrograms;

        // --- Register high-water marks (frame sizing) ---
        public readonly int RegCountF;
        public readonly int RegCountI;
        public readonly int RegCountObj;

        // --- Runtime pool table (mutable; filled by Op_CreatePool at OnInit time) ---
        // Each slot corresponds to one CreateObjectPoolNode in the baked graph.
        // SpawnProjectileFromPool ops reference slots by index.
        public readonly ProjectilePool[] Pools;

        // --- Metadata mirrored from the asset ---
        public readonly string Id;
        public readonly float Cooldown;
        public readonly int MaxCharges;
        public readonly SkillTargeting Targeting;

        // --- Persistent variable array sizes (allocated per entity by SkillGraphRunner) ---
        /// <summary>Number of per-skill float slots. Use Get/Set Variable nodes (Skill scope).</summary>
        public readonly int PersistentCount;

        /// <summary>Initial values for the per-skill slots (length == PersistentCount). Seeded on first alloc.</summary>
        public readonly float[] SkillVarDefaults;

        public SkillProgram(
            SkillOp[] ops,
            float[] constF,
            int[] constI,
            int[] entryByTrigger,
            ManagedOpData[] managed,
            SubProgramRef[] subPrograms,
            int regCountF,
            int regCountI,
            int regCountObj,
            string id,
            float cooldown,
            int maxCharges,
            SkillTargeting targeting,
            int poolCount = 0,
            int persistentCount = 0,
            float[] skillVarDefaults = null)
        {
            Ops = ops;
            ConstF = constF;
            ConstI = constI;
            EntryByTrigger = entryByTrigger;
            Managed = managed;
            SubPrograms = subPrograms;
            RegCountF = regCountF;
            RegCountI = regCountI;
            RegCountObj = regCountObj;
            Id = id;
            Cooldown = cooldown;
            MaxCharges = maxCharges;
            Targeting = targeting;
            Pools = new ProjectilePool[poolCount];
            PersistentCount = persistentCount;
            SkillVarDefaults = skillVarDefaults ?? System.Array.Empty<float>();
        }

        /// <summary>
        /// Rehydrates a serialized <see cref="BakedSkillProgram"/> into a runtime image.
        /// Resolves every side-table index back into a live <see cref="ManagedOpData"/>
        /// once, here — the executor's hot loop reads the same <see cref="ManagedOpData"/>
        /// it always has, so dispatch is unchanged. Returns null for a null/empty bake
        /// (caller falls back to <see cref="SkillBaker.Bake"/>).
        /// </summary>
        public static SkillProgram FromBaked(BakedSkillProgram b)
        {
            if (b == null || b.IsEmpty) return null;

            // Reject stale blobs from an older field layout: their new int fields deserialize to 0
            // (not -1), which would mis-index the side-tables. Returning null makes the loader
            // re-bake from the graph nodes, so older skills self-heal on first load.
            if (b.FormatVersion != BakedSkillProgram.CurrentFormatVersion) return null;

            UnityEngine.Object[] assets = b.Assets ?? System.Array.Empty<UnityEngine.Object>();
            string[]             strs   = b.Strings ?? System.Array.Empty<string>();

            var managed = new ManagedOpData[b.Managed.Length];
            for (int i = 0; i < b.Managed.Length; i++)
            {
                ManagedOpDataBlittable m = b.Managed[i];
                managed[i] = new ManagedOpData
                {
                    Prefab     = InRange(m.PrefabRef, assets.Length) ? assets[m.PrefabRef] as Projectile     : null,
                    Asset      = InRange(m.AssetRef,  assets.Length) ? assets[m.AssetRef]                     : null,
                    Spec       = InRange(m.SpecRef,   assets.Length) ? assets[m.SpecRef] as ProjectileSpec    : null,
                    LogMessage = InRange(m.StringRef, strs.Length)   ? strs[m.StringRef]                      : null,

                    SubProgram      = m.SubProgram,
                    DefaultLifetime = m.DefaultLifetime,
                    DefaultSpread   = m.DefaultSpread,
                    DefaultCount    = m.DefaultCount,
                    Formation       = m.Formation,
                    BurstDelay      = m.BurstDelay,
                    DefaultSpacing  = m.DefaultSpacing,
                    CountReg        = m.CountReg,
                    SpreadReg       = m.SpreadReg,
                    SpacingReg      = m.SpacingReg,
                    TargetReg       = m.TargetReg,
                    SpawnOrigin     = m.SpawnOrigin,
                    SpeedReg        = m.SpeedReg,
                    ScaleReg        = m.ScaleReg,
                    LifetimeReg     = m.LifetimeReg,
                    HomingReg       = m.HomingReg,
                    BounceReg       = m.BounceReg,

                    ApplyTag      = m.ApplyTag,
                    Stacking      = m.Stacking,
                    ApplyToTarget = m.ApplyToTarget,

                    MaxStacks      = m.MaxStacks,
                    DotMode        = m.DotMode,
                    DotFraction    = m.DotFraction,
                    DotInterval    = m.DotInterval,
                    HasLinkedMod   = m.HasLinkedMod,
                    LinkedStat     = m.LinkedStat,
                    LinkedPerStack = m.LinkedPerStack,

                    RemoveTag        = m.RemoveTag,
                    RemoveFromTarget = m.RemoveFromTarget,

                    PoolCapacity = m.PoolCapacity,
                    PoolGrowStep = m.PoolGrowStep,
                    PoolSlot     = m.PoolSlot,

                    IntA   = m.IntA,
                    FloatA = m.FloatA,
                    FloatB = m.FloatB,
                };
            }

            return new SkillProgram(
                b.Ops, b.ConstF, b.ConstI, b.EntryByTrigger,
                managed, b.SubPrograms,
                b.RegCountF, b.RegCountI, b.RegCountObj,
                b.Id, b.Cooldown, b.MaxCharges, b.Targeting,
                poolCount:        b.PoolCount,
                persistentCount:  b.PersistentCount,
                skillVarDefaults: b.SkillVarDefaults);
        }

        private static bool InRange(int idx, int len) => idx >= 0 && idx < len;

        /// <summary>Entry op index for a trigger, or -1 if the program does not handle it.</summary>
        public int EntryFor(SkillTrigger trigger)
        {
            int i = (int)trigger;
            if (i < 0 || i >= EntryByTrigger.Length)
                return -1;
            return EntryByTrigger[i];
        }
    }
}

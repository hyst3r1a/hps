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
            int poolCount = 0)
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

            var managed = new ManagedOpData[b.Managed.Length];
            for (int i = 0; i < b.Managed.Length; i++)
            {
                ManagedOpDataBlittable m = b.Managed[i];
                managed[i] = new ManagedOpData
                {
                    Prefab     = m.PrefabRef >= 0 ? b.Assets[m.PrefabRef] as Projectile : null,
                    Asset      = m.AssetRef  >= 0 ? b.Assets[m.AssetRef]               : null,
                    LogMessage = m.StringRef >= 0 ? b.Strings[m.StringRef]             : null,

                    SubProgram      = m.SubProgram,
                    DefaultSpeed    = m.DefaultSpeed,
                    DefaultLifetime = m.DefaultLifetime,
                    DefaultSpread   = m.DefaultSpread,
                    DefaultCount    = m.DefaultCount,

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
                b.PoolCount);
        }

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

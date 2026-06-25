using System;
using UnityEngine;

namespace ARPG.Graph
{
    /// <summary>
    /// The serialized, shippable image of a baked skill. Produced edit-time by
    /// <see cref="SkillBaker.BakeToAsset"/> and stored inline on a
    /// <see cref="SkillGraphAsset"/>. At load it is rehydrated into a runtime
    /// <see cref="SkillProgram"/> via <see cref="SkillProgram.FromBaked"/> — no
    /// runtime baking, no graph compilation, deterministic across builds.
    ///
    /// All instruction/data arrays are blittable (<see cref="SkillOp"/>,
    /// <see cref="ManagedOpDataBlittable"/>, <see cref="SubProgramRef"/>, primitives).
    /// Managed references that the VM needs (effects, prefabs, clips, strings) live
    /// in the three side-tables and are referenced from
    /// <see cref="ManagedOpDataBlittable"/> by index.
    /// </summary>
    [Serializable]
    public sealed class BakedSkillProgram
    {
        // --- Code & data pools (blittable) ---
        public SkillOp[] Ops;
        public float[]   ConstF;
        public int[]     ConstI;
        public int[]     EntryByTrigger;
        public ManagedOpDataBlittable[] Managed;
        public SubProgramRef[]          SubPrograms;

        // --- Side-tables (managed; resolved into ManagedOpData at load) ---
        public UnityEngine.Object[] Assets;   // Projectile prefabs + clips/VFX
        public string[]             Strings;

        // --- Frame sizing ---
        public int RegCountF;
        public int RegCountI;
        public int RegCountObj;

        // --- Runtime pool slot count (Op_CreatePool targets) ---
        public int PoolCount;

        // --- Metadata mirrored from the asset ---
        public string         Id;
        public float          Cooldown;
        public int            MaxCharges;
        public SkillTargeting Targeting;

        // --- Staleness guard: hash of the authoring graph this was baked from. ---
        // The editor skips re-baking when the live graph hashes to the same value.
        public string SourceHash;

        public bool IsEmpty => Ops == null || Ops.Length == 0;
    }
}

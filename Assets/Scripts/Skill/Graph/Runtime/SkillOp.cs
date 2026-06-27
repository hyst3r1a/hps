using System;
using System.Runtime.InteropServices;

namespace ARPG.Graph
{
    /// <summary>
    /// A single VM instruction. Blittable, 16 bytes, sequential layout so a
    /// program is a flat <see cref="SkillOp"/>[] with good cache behaviour and no
    /// per-op managed references. Operand meaning is documented per
    /// <see cref="OpCode"/>.
    ///
    /// Marked <see cref="SerializableAttribute"/> so a baked program can be stored
    /// in a <see cref="BakedSkillProgram"/> asset blob (it has no managed refs).
    /// </summary>
    [Serializable]
    [StructLayout(LayoutKind.Sequential)]
    public struct SkillOp
    {
        public OpCode Code;   // 2 bytes
        public ushort Flags;  // 2 bytes (reserved; e.g. saturating math, target variant)
        public int Dst;       // destination register / managed slot
        public int A;         // operand A (reg index, const index, jump target, enum value …)
        public int B;         // operand B

        public SkillOp(OpCode code, int dst = 0, int a = 0, int b = 0, ushort flags = 0)
        {
            Code = code;
            Flags = flags;
            Dst = dst;
            A = a;
            B = b;
        }
    }

    /// <summary>
    /// Entry table for a baked sub-program (e.g. a projectile subgraph). Phase 1
    /// only the main program is emitted; this type is defined so the merge phase
    /// can attach projectile sub-programs without changing the program layout.
    /// </summary>
    [Serializable]
    public struct SubProgramRef
    {
        /// <summary>First op index of this sub-program inside the shared <see cref="SkillProgram.Ops"/> array.</summary>
        public int OpStart;
        /// <summary>Per-<see cref="ProjectileHook"/> entry op index (-1 if the hook has no graph). Length = ProjectileHook enum count.</summary>
        public int[] HookEntry;
        public int RegCountF;
        public int RegCountI;
        public int RegCountObj;
    }

    /// <summary>
    /// Managed side-table entry referenced by managed ops. Carries all non-blittable
    /// values the VM needs at runtime; <see cref="ManagedOpDataBlittable"/> is the
    /// serialized mirror with every managed ref replaced by an index.
    /// </summary>
    public struct ManagedOpData
    {
        // --- Managed refs (kept out of the blittable op stream) ---
        public Projectile Prefab;        // legacy generic slot (unused by the Spec-based spawn path)
        public UnityEngine.Object Asset; // generic slot for clips / VFX prefabs
        public ProjectileSpec Spec;      // Op_SpawnProjectile / Op_CreatePool — projectile behavior + prefab
        public int SubProgram;           // index into SkillProgram.SubPrograms, or -1

        // Spawn volley shape (Op_SpawnProjectile / FromPool). Speed/lifetime/pierce/despawn come from Spec.
        // Default* are used when the matching data-input port is unconnected (register index = -1).
        public float               DefaultLifetime; // also reused as a generic lifetime by Op_SpawnVfx / Op_MeleeSwing
        public float               DefaultSpread;
        public int                 DefaultCount;
        public ProjectileFormation Formation;
        public float               BurstDelay;
        public float               DefaultSpacing;
        /// <summary>Float register holding the runtime count, or -1 to use DefaultCount.</summary>
        public int                 CountReg;
        /// <summary>Float register holding the runtime spread, or -1 to use DefaultSpread.</summary>
        public int                 SpreadReg;
        /// <summary>Float register holding the runtime spacing, or -1 to use DefaultSpacing.</summary>
        public int                 SpacingReg;
        /// <summary>Object register holding the resolved aim target, or -1 when the target port is unconnected.</summary>
        public int                 TargetReg;
        public SpawnOriginMode     SpawnOrigin;

        // Per-spawn Spec overrides (from a Load Spec node). Each is a float register index, or -1
        // to inherit the Spec's value. Resolved once at spawn time (regF is live) and threaded
        // through to Projectile.Initialize so the pool never needs to be duplicated per stat.
        public int SpeedReg;
        public int ScaleReg;
        public int LifetimeReg;
        public int HomingReg;
        public int BounceReg;

        // Op_ApplyStatus — multiplier/duration always come from a register (baked const or data port).
        public StatusTag       ApplyTag;
        public StatusStacking  Stacking;
        public bool            ApplyToTarget;

        // Op_ApplyStatus extended payload: stack cap, damage-over-time, stack-linked modifier.
        public int      MaxStacks;
        public DotMode  DotMode;
        public float    DotFraction;
        public float    DotInterval;
        public bool     HasLinkedMod;
        public StatType LinkedStat;
        public float    LinkedPerStack;

        // Op_RemoveStatus
        public StatusTag RemoveTag;
        public bool      RemoveFromTarget;

        // Op_Log (message) and Op_PlayAnimation (animator parameter name) — generic string payload.
        public string LogMessage;

        // Op_CreatePool
        public int PoolCapacity; // initial pool size baked from CreateObjectPoolNode
        public int PoolGrowStep; // how many to instantiate when pool is exhausted
        public int PoolSlot;     // index into SkillProgram.Pools — shared by CreatePool and SpawnFromPool

        // Generic scalar payload for the presentation/control/stat ops:
        //   Op_ForceMoveStart   → IntA = (int)ForceMoveDirectionMode
        //   Op_ModifyStatAdd/Rm → IntA = (int)StatType, FloatA = flat, FloatB = mult,
        //                         ApplyToTarget reused for the user/target flag
        public int   IntA;
        public float FloatA;
        public float FloatB;
    }

    /// <summary>
    /// Serializable mirror of <see cref="ManagedOpData"/> with every managed
    /// reference replaced by an index into a side-table (-1 = none). This is what a
    /// baked program ships: it carries no <see cref="Projectile"/>
    /// / <see cref="UnityEngine.Object"/> / <see cref="string"/> directly, so it
    /// serializes into a <see cref="BakedSkillProgram"/> blob. Rehydrated back into a
    /// live <see cref="ManagedOpData"/> once at load by <see cref="SkillProgram.FromBaked"/>.
    /// </summary>
    [Serializable]
    public struct ManagedOpDataBlittable
    {
        // --- Side-table indices (resolved at load). -1 = none. ---
        public int PrefabRef;  // index into BakedSkillProgram.Assets  (Object[]) — legacy Projectile prefab
        public int AssetRef;   // index into BakedSkillProgram.Assets  (Object[]) — generic clip/VFX
        public int SpecRef;    // index into BakedSkillProgram.Assets  (Object[]) — the ProjectileSpec
        public int StringRef;  // index into BakedSkillProgram.Strings (string[]) — e.g. LogMessage

        // --- Pure-value fields (identical to ManagedOpData) ---
        public int SubProgram;

        public float               DefaultLifetime;
        public float               DefaultSpread;
        public int                 DefaultCount;
        public ProjectileFormation Formation;
        public float               BurstDelay;
        public float               DefaultSpacing;
        public int                 CountReg;
        public int                 SpreadReg;
        public int                 SpacingReg;
        public int                 TargetReg;
        public SpawnOriginMode     SpawnOrigin;

        public int SpeedReg;
        public int ScaleReg;
        public int LifetimeReg;
        public int HomingReg;
        public int BounceReg;

        public StatusTag      ApplyTag;
        public StatusStacking Stacking;
        public bool           ApplyToTarget;

        public int      MaxStacks;
        public DotMode  DotMode;
        public float    DotFraction;
        public float    DotInterval;
        public bool     HasLinkedMod;
        public StatType LinkedStat;
        public float    LinkedPerStack;

        public StatusTag RemoveTag;
        public bool      RemoveFromTarget;

        public int PoolCapacity;
        public int PoolGrowStep;
        public int PoolSlot;

        public int   IntA;
        public float FloatA;
        public float FloatB;
    }
}

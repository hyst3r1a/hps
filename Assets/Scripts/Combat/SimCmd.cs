using System.Runtime.InteropServices;

namespace ARPG
{
    /// <summary>
    /// Discriminated union for simulation mutations. Blittable — safe to store in a
    /// <c>NativeQueue&lt;SimCmd&gt;</c> and read from a Burst job in P4.
    ///
    /// Fields beyond <see cref="Type"/> are a manual union: only the fields relevant
    /// to the current <see cref="SimCmdType"/> are meaningful.
    ///
    /// EntityId is stored as two separate fields (<see cref="TargetIndex"/> /
    /// <see cref="TargetGen"/>) because C# explicit-layout structs cannot contain
    /// structs that are themselves sequentially laid out at an overlapping offset.
    /// Use <see cref="Target"/> to reconstruct.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct SimCmd
    {
        public SimCmdType   Type;
        public int          TargetIndex;   // EntityId.Index
        public uint         TargetGen;     // EntityId.Gen

        // ── DealDamage / Heal ─────────────────────────────────────────────────
        public float        Amount;

        // ── ApplyStatus / RemoveStatus ────────────────────────────────────────
        public StatusTag      Tag;
        public float          Duration;
        public StatusStacking Stacking;

        // ── ApplyStatus extended payload (DoT + stack cap + linked modifier) ──
        public int      SourceIndex;    // applier EntityId.Index (DoT owner)
        public uint     SourceGen;      // applier EntityId.Gen
        public int      MaxStacks;
        public DotMode  Mode;
        public float    DotFraction;    // fraction of owner damage per tick
        public float    DotInterval;
        public bool     HasLinkedMod;
        public StatType LinkedStat;
        public float    LinkedPerStack;

        // ── AddModifier / RemoveModifier ──────────────────────────────────────
        public StatType Stat;
        public float    Mult;      // Amount carries Flat; Mult carried here
        public int      SourceId;  // identity for removal (skill program hash)

        /// <summary>Reconstructed applier handle (DoT owner) for ApplyStatus.</summary>
        public EntityId Source => new EntityId(SourceIndex, SourceGen);

        /// <summary>Reconstructed entity handle.</summary>
        public EntityId Target => new EntityId(TargetIndex, TargetGen);

        // ── Factories ─────────────────────────────────────────────────────────

        public static SimCmd Damage(EntityId target, float amount) => new SimCmd
        {
            Type        = SimCmdType.DealDamage,
            TargetIndex = target.Index,
            TargetGen   = target.Gen,
            Amount      = amount,
        };

        public static SimCmd Heal(EntityId target, float amount) => new SimCmd
        {
            Type        = SimCmdType.Heal,
            TargetIndex = target.Index,
            TargetGen   = target.Gen,
            Amount      = amount,
        };

        public static SimCmd ApplyStatus(
            EntityId target, StatusTag tag, float duration, StatusStacking stacking,
            EntityId source = default, int maxStacks = 0,
            DotMode mode = DotMode.None, float dotFraction = 0f, float dotInterval = 0f,
            bool hasLinkedMod = false, StatType linkedStat = default, float linkedPerStack = 0f) => new SimCmd
        {
            Type        = SimCmdType.ApplyStatus,
            TargetIndex = target.Index,
            TargetGen   = target.Gen,
            Tag         = tag,
            Duration    = duration,
            Stacking    = stacking,

            SourceIndex    = source.Index,
            SourceGen      = source.Gen,
            MaxStacks      = maxStacks,
            Mode           = mode,
            DotFraction    = dotFraction,
            DotInterval    = dotInterval,
            HasLinkedMod   = hasLinkedMod,
            LinkedStat     = linkedStat,
            LinkedPerStack = linkedPerStack,
        };

        public static SimCmd RemoveStatus(EntityId target, StatusTag tag) => new SimCmd
        {
            Type        = SimCmdType.RemoveStatus,
            TargetIndex = target.Index,
            TargetGen   = target.Gen,
            Tag         = tag,
        };

        public static SimCmd AddModifier(EntityId target, StatType stat, float flat, float mult, int sourceId) => new SimCmd
        {
            Type        = SimCmdType.AddModifier,
            TargetIndex = target.Index,
            TargetGen   = target.Gen,
            Stat        = stat,
            Amount      = flat,
            Mult        = mult,
            SourceId    = sourceId,
        };

        public static SimCmd RemoveModifier(EntityId target, StatType stat, int sourceId) => new SimCmd
        {
            Type        = SimCmdType.RemoveModifier,
            TargetIndex = target.Index,
            TargetGen   = target.Gen,
            Stat        = stat,
            SourceId    = sourceId,
        };
    }

    public enum SimCmdType : int
    {
        DealDamage,
        Heal,
        ApplyStatus,
        RemoveStatus,
        AddModifier,
        RemoveModifier,
    }
}

using UnityEngine;

namespace ARPG
{
    /// <summary>
    /// How a newly applied status interacts with an existing one of the same tag.
    /// </summary>
    public enum StatusStacking
    {
        /// <summary>Reset the existing status's remaining time to the longer of the two.</summary>
        Refresh,

        /// <summary>Add an independent second instance.</summary>
        Stack,

        /// <summary>Do nothing if one is already active.</summary>
        Ignore
    }

    /// <summary>
    /// How a status's damage-over-time amount is resolved each tick.
    /// </summary>
    public enum DotMode
    {
        /// <summary>Not a DoT — the status ticks no damage.</summary>
        None,

        /// <summary>Per-tick damage is resolved once at application (owner damage at that
        /// instant × fraction) and stored. Later owner buffs do not change it.</summary>
        Snapshot,

        /// <summary>Per-tick damage is recomputed every tick from the owner's current
        /// damage × fraction, so buffs/debuffs on the owner scale active burns.</summary>
        Live,
    }

    /// <summary>
    /// A live status on a character: a queryable tag with a duration, and optionally
    /// a damage-over-time payload and/or a stack-linked stat modifier descriptor.
    ///
    /// The status layer owns timing and stacking; the numeric consequences it can
    /// drive (per-tick damage, a derived stat modifier) are resolved by the
    /// <see cref="StatusController"/>, which has access to the combat world.
    /// </summary>
    public sealed class StatusInstance
    {
        public readonly StatusTag Tag;
        public readonly float Duration;
        public readonly StatusStacking Stacking;

        /// <summary>Remaining seconds. <see cref="float.PositiveInfinity"/> = permanent until removed.</summary>
        public float Remaining;

        // ── Damage-over-time payload (Mode == None when not a DoT) ──────────────
        public readonly DotMode  Mode;
        /// <summary>Fraction of the owner's damage dealt per tick (used by <see cref="DotMode.Live"/>).</summary>
        public readonly float    DotFraction;
        /// <summary>Resolved absolute damage per tick (used by <see cref="DotMode.Snapshot"/>).</summary>
        public readonly float    DotTickDamage;
        /// <summary>Owner that applied this DoT — damage source and live-scaling reference.</summary>
        public readonly EntityId Source;
        public readonly float    DotInterval;
        /// <summary>Accumulated time toward the next tick. Mutated by the controller.</summary>
        public float             TickAccum;

        // ── Stack cap and stack-linked stat modifier ───────────────────────────
        /// <summary>Max simultaneous stacks of this tag (0 = unlimited). Enforced by the controller.</summary>
        public readonly int      MaxStacks;
        /// <summary>When true, the controller maintains a single stat modifier whose
        /// magnitude tracks this tag's live stack count.</summary>
        public readonly bool      HasLinkedMod;
        public readonly StatType  LinkedStat;
        /// <summary>Per-stack additive bonus: final modifier mult = 1 + LinkedPerStack × stackCount.</summary>
        public readonly float     LinkedPerStack;

        /// <summary>Simple tag+timer status (no DoT, no stack cap, no linked modifier).</summary>
        public StatusInstance(
            StatusTag tag,
            float duration,
            StatusStacking stacking = StatusStacking.Refresh)
            : this(tag, duration, stacking,
                   DotMode.None, 0f, 0f, EntityId.Invalid, 0f,
                   maxStacks: 0, hasLinkedMod: false, linkedStat: default, linkedPerStack: 0f)
        {
        }

        /// <summary>Full status with optional DoT payload and stack-linked modifier.</summary>
        public StatusInstance(
            StatusTag tag,
            float duration,
            StatusStacking stacking,
            DotMode mode,
            float dotFraction,
            float dotTickDamage,
            EntityId source,
            float dotInterval,
            int maxStacks,
            bool hasLinkedMod,
            StatType linkedStat,
            float linkedPerStack)
        {
            Tag = tag;
            Duration = duration <= 0f ? Mathf.Infinity : duration;
            Stacking = stacking;
            Remaining = Duration;

            Mode          = mode;
            DotFraction   = dotFraction;
            DotTickDamage = dotTickDamage;
            Source        = source;
            DotInterval   = dotInterval > 0f ? dotInterval : 1f;
            TickAccum     = 0f;

            MaxStacks      = maxStacks;
            HasLinkedMod   = hasLinkedMod;
            LinkedStat     = linkedStat;
            LinkedPerStack = linkedPerStack;
        }

        public bool IsPermanent => float.IsPositiveInfinity(Duration);
        public bool IsDot => Mode != DotMode.None;
    }
}

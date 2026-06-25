using System;
using System.Collections.Generic;
using UnityEngine;

namespace ARPG.Graph
{
    // ─────────────────────────────────────────────────────── DealDamageNode ──

    /// <summary>
    /// Inline-optimised alternative to <c>EffectNode + DealDamageEffect</c>.
    /// The baker emits <see cref="OpCode.Op_DealDamage"/> so the executor never
    /// makes a virtual call — damage is applied directly from the register file.
    ///
    /// The <b>Damage ×</b> data port accepts a Float wire from any data node.
    /// When disconnected the node falls back to <see cref="DefaultMultiplier"/>.
    /// </summary>
    [Serializable]
    [NodeInfo(NodeCategory.Effect, "Deal Damage",
        "Deals Stats.Damage × Multiplier to ctx.Target. Wire a Float data node into " +
        "Damage × to make the multiplier data-driven (gear/passives can then modify it).")]
    public sealed class DealDamageNode : SkillNode
    {
        [Min(0f)]
        [SerializeField] private float defaultMultiplier = 1f;

        public float DefaultMultiplier => defaultMultiplier;

        public override string Title => "Deal Damage";

        public override void DefinePorts(List<PortDescriptor> ports)
        {
            ports.Add(PortDescriptor.FlowIn());
            // TargetList input — connect a radius-query or filter node here.
            // When unconnected the effect falls back to ctx.Target (the default hit target).
            ports.Add(PortDescriptor.In("targets",    "Targets",   PortType.TargetList));
            ports.Add(PortDescriptor.In("multiplier", "Damage ×",  PortType.Float));
            ports.Add(PortDescriptor.FlowOut());
        }
    }

    // ─────────────────────────────────────────────────────── ApplyStatusNode ──

    /// <summary>
    /// Inline-optimised alternative to <c>EffectNode + ApplyStatusEffect</c>.
    /// Emits <see cref="OpCode.Op_ApplyStatus"/> — no virtual call at runtime.
    ///
    /// The <b>Duration</b> data port overrides <see cref="DefaultDuration"/> when
    /// connected, so passives can extend/shorten status durations.
    /// </summary>
    [Serializable]
    [NodeInfo(NodeCategory.Effect, "Apply Status",
        "Applies a status tag to the target or the user. Duration port overrides the " +
        "baked default when connected. Stacking controls refresh / stack / ignore behaviour. " +
        "Optional: a damage-over-time payload (snapshot or live) and a stack-linked stat modifier.")]
    public sealed class ApplyStatusNode : SkillNode
    {
        [SerializeField] private StatusTag       tag           = StatusTag.Stunned;
        [Min(0f)]
        [SerializeField] private float           defaultDuration = 1f;
        [SerializeField] private StatusStacking  stacking      = StatusStacking.Refresh;
        [Tooltip("Apply to ctx.Target (enemy debuff). Uncheck to apply to the user (self-buff).")]
        [SerializeField] private bool            applyToTarget = true;

        [Header("Stacking cap (Stack mode only; 0 = unlimited)")]
        [Min(0)]
        [SerializeField] private int             maxStacks     = 0;

        [Header("Damage over time (optional)")]
        [Tooltip("None = inert tag. Snapshot = lock in owner-damage × fraction at apply. Live = recompute from owner damage each tick.")]
        [SerializeField] private DotMode         dotMode       = DotMode.None;
        [Tooltip("Fraction of the owner's damage dealt per tick, per stack.")]
        [Min(0f)]
        [SerializeField] private float           dotFraction   = 0f;
        [Min(0.01f)]
        [SerializeField] private float           dotInterval   = 1f;

        [Header("Stack-linked stat modifier (optional)")]
        [Tooltip("Maintain a stat modifier whose magnitude tracks this tag's live stack count: mult = 1 + perStack × stacks.")]
        [SerializeField] private bool            useLinkedModifier = false;
        [SerializeField] private StatType        linkedStat        = StatType.Damage;
        [SerializeField] private float           linkedPerStack    = 0.1f;

        public StatusTag      Tag             => tag;
        public float          DefaultDuration => defaultDuration;
        public StatusStacking Stacking        => stacking;
        public bool           ApplyToTarget   => applyToTarget;

        public int      MaxStacks         => maxStacks;
        public DotMode  Mode              => dotMode;
        public float    DotFraction       => dotFraction;
        public float    DotInterval       => dotInterval;
        public bool     UseLinkedModifier => useLinkedModifier;
        public StatType LinkedStat        => linkedStat;
        public float    LinkedPerStack    => linkedPerStack;

        public override string Title => $"Apply Status • {tag}";

        public override void DefinePorts(List<PortDescriptor> ports)
        {
            ports.Add(PortDescriptor.FlowIn());
            ports.Add(PortDescriptor.In("duration", "Duration", PortType.Float));
            ports.Add(PortDescriptor.FlowOut());
        }
    }

    // ─────────────────────────────────────────────────────── RemoveStatusNode ──

    /// <summary>
    /// Inline-optimised alternative to <c>EffectNode + RemoveStatusEffect</c>.
    /// Emits <see cref="OpCode.Op_RemoveStatus"/> — no virtual call at runtime.
    /// Removes all instances of <see cref="Tag"/> from the chosen character.
    /// </summary>
    [Serializable]
    [NodeInfo(NodeCategory.Effect, "Remove Status",
        "Removes all instances of a status tag from the target or the user (cleanse / dispel).")]
    public sealed class RemoveStatusNode : SkillNode
    {
        [SerializeField] private StatusTag tag              = StatusTag.Slowed;
        [Tooltip("Remove from ctx.Target. Uncheck to remove from the user (self-cleanse).")]
        [SerializeField] private bool      removeFromTarget = true;

        public StatusTag Tag              => tag;
        public bool      RemoveFromTarget => removeFromTarget;

        public override string Title => $"Remove Status • {tag}";

        public override void DefinePorts(List<PortDescriptor> ports)
        {
            ports.Add(PortDescriptor.FlowIn());
            ports.Add(PortDescriptor.FlowOut());
        }
    }
}

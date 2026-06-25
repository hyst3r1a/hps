using System;
using System.Collections.Generic;
using UnityEngine;

namespace ARPG.Graph
{
    // ──────────────────────────────────────────────────────────── ModifyStatsNode ──

    /// <summary>
    /// Adds a flat + multiplier modifier to a stat on the target or the user. Emits
    /// <see cref="OpCode.Op_ModifyStatAdd"/> → <see cref="SimCmd.AddModifier"/>.
    /// The modifier is keyed by the skill program, so a matching
    /// <see cref="RemoveStatModifierNode"/> on the same stat reverts it. For a timed
    /// buff, structure the graph as Modify Stats → Delay → Remove Stat Modifier — the
    /// duration is explicit graph flow, not a hidden timer.
    /// </summary>
    [Serializable]
    [NodeInfo(NodeCategory.Effect, "Modify Stats",
        "Adds a flat + multiplier modifier to a stat (formula: (base + Σflat) × Πmult). " +
        "Revert with a Remove Stat Modifier node after a Delay for timed buffs.")]
    public sealed class ModifyStatsNode : SkillNode
    {
        [SerializeField] private StatType stat = StatType.MoveSpeed;
        [Tooltip("Flat amount added to the (base + Σ flat) sum.")]
        [SerializeField] private float flat = 0f;
        [Tooltip("Multiplier applied after flat bonuses. 1 = no change.")]
        [SerializeField] private float multiplier = 1f;
        [Tooltip("Apply to ctx.Target (debuff). Uncheck to apply to the user (self-buff).")]
        [SerializeField] private bool applyToTarget = false;

        public StatType Stat          => stat;
        public float    Flat          => flat;
        public float    Multiplier    => multiplier;
        public bool     ApplyToTarget => applyToTarget;

        public override string Title => $"Modify Stats • {stat}";

        public override void DefinePorts(List<PortDescriptor> ports)
        {
            ports.Add(PortDescriptor.FlowIn());
            ports.Add(PortDescriptor.FlowOut());
        }
    }

    // ─────────────────────────────────────────────────────── RemoveStatModifierNode ──

    /// <summary>
    /// Removes the modifier(s) this skill applied to a stat (matched by skill program
    /// identity). Emits <see cref="OpCode.Op_ModifyStatRemove"/> →
    /// <see cref="SimCmd.RemoveModifier"/>. Pair with <see cref="ModifyStatsNode"/>.
    /// </summary>
    [Serializable]
    [NodeInfo(NodeCategory.Effect, "Remove Stat Modifier",
        "Reverts a modifier applied by this skill's Modify Stats node on the same stat.")]
    public sealed class RemoveStatModifierNode : SkillNode
    {
        [SerializeField] private StatType stat = StatType.MoveSpeed;
        [Tooltip("Remove from ctx.Target. Uncheck to remove from the user.")]
        [SerializeField] private bool applyToTarget = false;

        public StatType Stat          => stat;
        public bool     ApplyToTarget => applyToTarget;

        public override string Title => $"Remove Stat Modifier • {stat}";

        public override void DefinePorts(List<PortDescriptor> ports)
        {
            ports.Add(PortDescriptor.FlowIn());
            ports.Add(PortDescriptor.FlowOut());
        }
    }
}

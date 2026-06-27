using System;
using System.Collections.Generic;
using UnityEngine;

namespace ARPG.Graph
{
    public enum CompareOp
    {
        Less,
        LessOrEqual,
        Greater,
        GreaterOrEqual,
        Equal,
        NotEqual,
    }

    /// <summary>True when the current hit target carries the given <see cref="CombatTag"/>.
    /// Use inside an On Hit chain to branch on what was hit (e.g. a fire Volume vs an Enemy).</summary>
    [Serializable]
    [NodeInfo(NodeCategory.Predicate, "Hit Has Tag", "Bool: does the hit target carry this CombatTag (Enemy / Volume / Ally …)?")]
    public sealed class HitHasTagNode : SkillNode
    {
        [SerializeField] private CombatTag tag = CombatTag.Enemy;

        public CombatTag Tag => tag;

        public override string Title => $"Hit Has • {tag}";

        public override void DefinePorts(List<PortDescriptor> ports)
        {
            ports.Add(PortDescriptor.Out("result", "", PortType.Bool));
        }
    }

    /// <summary>True when the current target carries the given <see cref="StatusTag"/>.</summary>
    [Serializable]
    [NodeInfo(NodeCategory.Predicate, "Target Has Status", "Bool: is the target Burning / Frozen / Stunned …")]
    public sealed class TargetHasStatusNode : SkillNode
    {
        [SerializeField] private StatusTag tag = StatusTag.Burning;

        public StatusTag Tag => tag;

        public override string Title => $"Target Has • {tag}";

        public override void DefinePorts(List<PortDescriptor> ports)
        {
            ports.Add(PortDescriptor.Out("result", "", PortType.Bool));
        }
    }

    /// <summary>True with the given probability. RNG is seeded per cast for determinism.</summary>
    [Serializable]
    [NodeInfo(NodeCategory.Predicate, "Chance", "Bool: true with probability P% (per-cast seeded RNG).")]
    public sealed class ChanceNode : SkillNode
    {
        [Range(0f, 1f)] [SerializeField] private float probability = 0.5f;

        public float Probability => Mathf.Clamp01(probability);

        public override string Title => $"Chance • {probability * 100f:0}%";

        public override void DefinePorts(List<PortDescriptor> ports)
        {
            ports.Add(PortDescriptor.Out("result", "", PortType.Bool));
        }
    }

    /// <summary>Compares two float inputs with the chosen operator.</summary>
    [Serializable]
    [NodeInfo(NodeCategory.Predicate, "Compare", "Bool: a (op) b, where op is < ≤ > ≥ = ≠.")]
    public sealed class CompareNode : SkillNode
    {
        [SerializeField] private CompareOp op = CompareOp.Greater;

        public CompareOp Op => op;

        public override string Title => $"Compare • {op}";

        public override void DefinePorts(List<PortDescriptor> ports)
        {
            ports.Add(PortDescriptor.In("a", "A", PortType.Float));
            ports.Add(PortDescriptor.In("b", "B", PortType.Float));
            ports.Add(PortDescriptor.Out("result", "", PortType.Bool));
        }
    }

    /// <summary>True when a gear-granted modifier with the given id is present on the caster.</summary>
    [Serializable]
    [NodeInfo(NodeCategory.Predicate, "Gear Mod Available", "Bool: caster has gear modifier <id> (gates gear interactions).")]
    public sealed class GearModAvailableNode : SkillNode
    {
        [SerializeField] private string modId = "";

        public string ModId => modId;

        public override string Title => $"Gear Mod • {modId}";

        public override void DefinePorts(List<PortDescriptor> ports)
        {
            ports.Add(PortDescriptor.Out("result", "", PortType.Bool));
        }
    }

    /// <summary>True when a passive with the given id is allocated on the caster.</summary>
    [Serializable]
    [NodeInfo(NodeCategory.Predicate, "Passive Available", "Bool: caster has passive <id> allocated (gates passive interactions).")]
    public sealed class PassiveAvailableNode : SkillNode
    {
        [SerializeField] private string passiveId = "";

        public string PassiveId => passiveId;

        public override string Title => $"Passive • {passiveId}";

        public override void DefinePorts(List<PortDescriptor> ports)
        {
            ports.Add(PortDescriptor.Out("result", "", PortType.Bool));
        }
    }
}

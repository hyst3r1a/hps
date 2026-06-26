using System;
using System.Collections.Generic;
using UnityEngine;

namespace ARPG.Graph
{
    public enum ArithOp
    {
        Add,
        Subtract,
        Multiply,
        Divide,
        Min,
        Max,
    }

    /// <summary>Base for nodes that produce a value (no flow ports).</summary>
    [Serializable]
    public abstract class SkillDataNode : SkillNode
    {
    }

    /// <summary>Reads a caster stat (folds active <see cref="StatModifier"/>s).</summary>
    [Serializable]
    [NodeInfo(NodeCategory.Data, "Get Player Stat", "Float: a caster stat (Damage, AttackSpeed, MoveSpeed …) with modifiers applied.")]
    public sealed class GetPlayerStatNode : SkillDataNode
    {
        [SerializeField] private StatType stat = StatType.Damage;

        public StatType Stat => stat;

        public override string Title => $"Player • {stat}";

        public override void DefinePorts(List<PortDescriptor> ports)
        {
            ports.Add(PortDescriptor.Out("value", "", PortType.Float));
        }
    }

    /// <summary>Reads a stat from the current target.</summary>
    [Serializable]
    [NodeInfo(NodeCategory.Data, "Get Target Stat", "Float: a stat read from the current target.")]
    public sealed class GetTargetStatNode : SkillDataNode
    {
        [SerializeField] private StatType stat = StatType.MaxHealth;

        public StatType Stat => stat;

        public override string Title => $"Target • {stat}";

        public override void DefinePorts(List<PortDescriptor> ports)
        {
            ports.Add(PortDescriptor.Out("value", "", PortType.Float));
        }
    }

    /// <summary>Resolves a modifiable skill parameter (base + gear/passive modifiers).</summary>
    [Serializable]
    [NodeInfo(NodeCategory.Data, "Get Skill Param", "Float: a modifiable skill param (ProjectileCount, AreaRadius …) after gear/passive mods.")]
    public sealed class GetSkillParamNode : SkillDataNode
    {
        [SerializeField] private SkillParam param = SkillParam.ProjectileCount;

        public SkillParam Param => param;

        public override string Title => $"Param • {param}";

        public override void DefinePorts(List<PortDescriptor> ports)
        {
            ports.Add(PortDescriptor.Out("value", "", PortType.Float));
        }
    }

    /// <summary>A literal float constant.</summary>
    [Serializable]
    [NodeInfo(NodeCategory.Data, "Constant", "Float: a literal value baked into the constant pool.")]
    public sealed class ConstantNode : SkillDataNode
    {
        [SerializeField] private float value = 1f;

        public float Value => value;

        public override string Title => $"Const • {value:0.##}";

        public override void DefinePorts(List<PortDescriptor> ports)
        {
            ports.Add(PortDescriptor.Out("value", "", PortType.Float));
        }
    }

    /// <summary>Reads the live stack count of a status tag on the target or the user.</summary>
    [Serializable]
    [NodeInfo(NodeCategory.Data, "Get Status Stack Count",
        "Float: number of stacks of a status tag on the target (or the user). Drives " +
        "projectile counts, compares (e.g. ≥ 5 stacks), and damage multipliers.")]
    public sealed class GetStatusStackCountNode : SkillDataNode
    {
        [SerializeField] private StatusTag tag = StatusTag.Burning;
        [Tooltip("Count on ctx.Target. Uncheck to count on the user (self).")]
        [SerializeField] private bool queryTarget = true;

        public StatusTag Tag         => tag;
        public bool      QueryTarget => queryTarget;

        public override string Title => $"Stacks • {tag}{(queryTarget ? "" : " (self)")}";

        public override void DefinePorts(List<PortDescriptor> ports)
        {
            ports.Add(PortDescriptor.Out("value", "", PortType.Float));
        }
    }

    /// <summary>
    /// Reads a named skill variable — a float that persists across all activations of this
    /// skill on a single entity. Increments survive casting the skill again.
    /// Use <see cref="SetSkillVariableNode"/> in a flow chain to write back.
    /// </summary>
    [Serializable]
    [NodeInfo(NodeCategory.Data, "Get Skill Variable",
        "Float: a named persistent counter/value that survives across skill casts on this entity. " +
        "Pair with Set Skill Variable to read-modify-write (e.g. every-5th-shot counter).")]
    public sealed class GetSkillVariableNode : SkillDataNode
    {
        [Tooltip("Variable name. Must match the name used in the paired Set Skill Variable node.")]
        [SerializeField] private string variableName = "Counter";

        public string VariableName => variableName;

        public override string Title => $"SkillVar • {variableName}";

        public override void DefinePorts(List<PortDescriptor> ports)
        {
            ports.Add(PortDescriptor.Out("value", "", PortType.Float));
        }
    }

    /// <summary>
    /// Reads a named projectile variable — a float that persists across all OnHit firings
    /// of the SAME projectile instance. Resets to zero when the projectile is re-used from a pool.
    /// Use <see cref="SetProjectileVariableNode"/> in a flow chain to write back.
    /// </summary>
    [Serializable]
    [NodeInfo(NodeCategory.Data, "Get Projectile Variable",
        "Float: a named counter/value stored on the current projectile. Survives multiple hits " +
        "(pierce). Use inside an OnHit hook to track e.g. pierce count.")]
    public sealed class GetProjectileVariableNode : SkillDataNode
    {
        [Tooltip("Variable name. Must match the name used in the paired Set Projectile Variable node.")]
        [SerializeField] private string variableName = "HitCount";

        public string VariableName => variableName;

        public override string Title => $"ProjVar • {variableName}";

        public override void DefinePorts(List<PortDescriptor> ports)
        {
            ports.Add(PortDescriptor.Out("value", "", PortType.Float));
        }
    }

    /// <summary>Combines two float inputs with an arithmetic operator.</summary>
    [Serializable]
    [NodeInfo(NodeCategory.Data, "Arithmetic", "Float: a (op) b — add/sub/mul/div/min/max.")]
    public sealed class ArithmeticNode : SkillDataNode
    {
        [SerializeField] private ArithOp op = ArithOp.Multiply;

        public ArithOp Op => op;

        public override string Title => $"Math • {op}";

        public override void DefinePorts(List<PortDescriptor> ports)
        {
            ports.Add(PortDescriptor.In("a", "A", PortType.Float));
            ports.Add(PortDescriptor.In("b", "B", PortType.Float));
            ports.Add(PortDescriptor.Out("value", "", PortType.Float));
        }
    }
}

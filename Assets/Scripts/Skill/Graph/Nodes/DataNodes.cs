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
    /// Reads a blackboard variable (chosen from this graph's blackboard via a dropdown). The
    /// variable's scope decides where it persists (Skill across casts, Projectile across one
    /// projectile's hooks); its type decides the output port (Bool → Bool, Int/Float → Float).
    /// Pair with <see cref="SetVariableNode"/> to read-modify-write.
    /// </summary>
    [Serializable]
    [NodeInfo(NodeCategory.Data, "Get Variable",
        "Reads a blackboard variable (pick from the graph's blackboard). " +
        "Bool variables output a Bool you can wire straight into a Branch; numeric ones output a Float.")]
    public sealed class GetVariableNode : SkillDataNode, IVariableRefNode
    {
        [SerializeField, HideInInspector] private string   variableId;
        [SerializeField, HideInInspector] private VarScope scope;
        [SerializeField, HideInInspector] private VarType  type;
        [SerializeField, HideInInspector] private string   cachedName = "(none)";

        public string   VariableId => variableId;
        public VarScope Scope      => scope;
        public VarType  Type       => type;

        public void BindVariable(SkillVariable v)
        {
            variableId = v != null ? v.Id : null;
            scope      = v != null ? v.Scope : VarScope.Skill;
            type       = v != null ? v.Type : VarType.Float;
            cachedName = v != null ? v.Name : "(none)";
        }

        public override string Title => $"Get {cachedName}";

        public override void DefinePorts(List<PortDescriptor> ports)
        {
            ports.Add(PortDescriptor.Out("value", "", type == VarType.Bool ? PortType.Bool : PortType.Float));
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

using System;
using System.Collections.Generic;
using UnityEngine;

namespace ARPG.Graph
{
    /// <summary>
    /// Writes a value to a blackboard variable (chosen from this graph's blackboard via a dropdown).
    /// The variable persists at Skill scope (across casts on the same entity); its type decides the
    /// Value port (Bool → Bool, Int/Float → Float).
    /// </summary>
    [Serializable]
    [NodeInfo(NodeCategory.Effect, "Set Variable",
        "Writes to a blackboard variable (pick from the graph's blackboard). " +
        "Typical pattern: Get Variable → Arithmetic(+1) → Set Variable → Compare → Branch.")]
    public sealed class SetVariableNode : SkillNode, IVariableRefNode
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

        public override string Title => $"Set {cachedName}";

        public override void DefinePorts(List<PortDescriptor> ports)
        {
            ports.Add(PortDescriptor.FlowIn());
            ports.Add(PortDescriptor.In("value", "Value", type == VarType.Bool ? PortType.Bool : PortType.Float));
            ports.Add(PortDescriptor.FlowOut());
        }
    }

    /// <summary>
    /// Explicitly despawns the current projectile (returns it to the pool or destroys it).
    /// Only has an effect inside a projectile hook chain; use when <b>Despawn On Hit</b>
    /// is unchecked on the spawning node so the projectile does not auto-expire.
    ///
    /// Typical pierce pattern (counter held in a Skill-scope blackboard variable):
    /// <code>
    /// OnHit → Get Variable(HitCount) → +1 → Set Variable(HitCount) → Compare(≥N) → Branch
    ///   true  → Despawn Projectile
    ///   false → (nothing, projectile keeps flying)
    /// </code>
    /// </summary>
    [Serializable]
    [NodeInfo(NodeCategory.Subgraph, "Despawn Projectile",
        "Immediately expires the projectile that triggered this hook. " +
        "Use inside an OnHit chain when Despawn On Hit is off (manual lifetime management). " +
        "No-op when called outside a projectile hook or when the projectile is already expired.")]
    public sealed class DespawnProjectileNode : SkillNode
    {
        public override string Title => "Despawn Projectile";

        public override void DefinePorts(List<PortDescriptor> ports)
        {
            ports.Add(PortDescriptor.FlowIn());
            ports.Add(PortDescriptor.FlowOut());
        }
    }

    /// <summary>
    /// Sets the current projectile's uniform scale at runtime. Use inside any projectile hook —
    /// e.g. an <b>On Time</b> / <b>On Distance</b> chain to grow or shrink the projectile mid-flight.
    /// No-op outside a projectile hook.
    /// </summary>
    [Serializable]
    [NodeInfo(NodeCategory.Subgraph, "Set Projectile Scale",
        "Sets the current projectile's uniform scale. Wire a Float into Scale. " +
        "Use in an On Time / On Distance hook to scale the projectile mid-flight.")]
    public sealed class SetProjectileScaleNode : SkillNode
    {
        public override string Title => "Set Projectile Scale";

        public override void DefinePorts(List<PortDescriptor> ports)
        {
            ports.Add(PortDescriptor.FlowIn());
            ports.Add(PortDescriptor.In("value", "Scale", PortType.Float));
            ports.Add(PortDescriptor.FlowOut());
        }
    }

    /// <summary>
    /// Sets the current projectile's flight speed at runtime. Use inside any projectile hook —
    /// e.g. accelerate on <b>On Distance</b>, or slow on <b>On Hit</b>. No-op outside a projectile hook.
    /// </summary>
    [Serializable]
    [NodeInfo(NodeCategory.Subgraph, "Set Projectile Speed",
        "Sets the current projectile's flight speed. Wire a Float into Speed. " +
        "Use in any hook to change velocity mid-flight.")]
    public sealed class SetProjectileSpeedNode : SkillNode
    {
        public override string Title => "Set Projectile Speed";

        public override void DefinePorts(List<PortDescriptor> ports)
        {
            ports.Add(PortDescriptor.FlowIn());
            ports.Add(PortDescriptor.In("value", "Speed", PortType.Float));
            ports.Add(PortDescriptor.FlowOut());
        }
    }
}

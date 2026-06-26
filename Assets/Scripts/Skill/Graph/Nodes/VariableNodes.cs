using System;
using System.Collections.Generic;
using UnityEngine;

namespace ARPG.Graph
{
    /// <summary>
    /// Writes a float value to a named skill variable. The value persists across
    /// all future activations of this skill on the same entity.
    /// Wire an Arithmetic node (or Constant) into the Value port to compute the new value,
    /// then connect flow out to continue the chain.
    /// </summary>
    [Serializable]
    [NodeInfo(NodeCategory.Effect, "Set Skill Variable",
        "Writes a float to a named persistent slot shared across all casts of this skill. " +
        "Typical pattern: GetSkillVariable → Arithmetic(+1) → SetSkillVariable → Compare → Branch.")]
    public sealed class SetSkillVariableNode : SkillNode
    {
        [Tooltip("Variable name. Must match the name used in the paired Get Skill Variable node.")]
        [SerializeField] private string variableName = "Counter";

        public string VariableName => variableName;

        public override string Title => $"Set SkillVar • {variableName}";

        public override void DefinePorts(List<PortDescriptor> ports)
        {
            ports.Add(PortDescriptor.FlowIn());
            ports.Add(PortDescriptor.In("value", "Value", PortType.Float));
            ports.Add(PortDescriptor.FlowOut());
        }
    }

    /// <summary>
    /// Writes a float value to a named projectile variable. The value is stored on the
    /// current projectile binding and survives across multiple OnHit firings (pierce).
    /// Must be used inside a projectile hook chain; no-op outside one.
    /// </summary>
    [Serializable]
    [NodeInfo(NodeCategory.Effect, "Set Projectile Variable",
        "Writes a float to a named slot on the current projectile. Survives across hits (pierce). " +
        "Typical pattern: GetProjectileVariable(HitCount) → +1 → SetProjectileVariable → Compare(≥N) → Despawn.")]
    public sealed class SetProjectileVariableNode : SkillNode
    {
        [Tooltip("Variable name. Must match the name used in the paired Get Projectile Variable node.")]
        [SerializeField] private string variableName = "HitCount";

        public string VariableName => variableName;

        public override string Title => $"Set ProjVar • {variableName}";

        public override void DefinePorts(List<PortDescriptor> ports)
        {
            ports.Add(PortDescriptor.FlowIn());
            ports.Add(PortDescriptor.In("value", "Value", PortType.Float));
            ports.Add(PortDescriptor.FlowOut());
        }
    }

    /// <summary>
    /// Explicitly despawns the current projectile (returns it to the pool or destroys it).
    /// Only has an effect inside a projectile hook chain; use when <b>Despawn On Hit</b>
    /// is unchecked on the spawning node so the projectile does not auto-expire.
    ///
    /// Typical pierce pattern:
    /// <code>
    /// OnHit → GetProjVar(HitCount) → +1 → SetProjVar(HitCount) → Compare(≥N) → Branch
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
}

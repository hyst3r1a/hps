using System;
using System.Collections.Generic;
using UnityEngine;

namespace ARPG.Graph
{
    /// <summary>
    /// Resolves the nearest registered combat entity and outputs it as a <b>Target</b>.
    /// Wire the <c>target</c> output into a Spawn Projectile node's <c>Target</c> input; the
    /// spawn then aims each projectile from its own origin toward that entity.
    ///
    /// This is a pull-based <b>data</b> node (no flow ports): it is evaluated on demand when the
    /// consuming spawn runs. Search is centered on <c>ctx.HookSource</c> (the hit enemy) when
    /// inside a projectile hook, else on <c>ctx.Origin</c>; both the caster and the hook source
    /// are excluded so a secondary shot picks a different enemy.
    ///
    /// <b>Fast</b> variant: snapshot scan of registered entities using cached transforms — no
    /// physics query, no allocation.
    /// </summary>
    [Serializable]
    [NodeInfo(NodeCategory.Data, "Target Nearest (Fast)",
        "Target: the nearest combat entity (excluding the caster and the just-hit enemy). " +
        "Wire into a Spawn Projectile's Target input. Snapshot scan — no PhysX. Max Range 0 = unlimited.")]
    public sealed class TargetNearestNode : SkillNode
    {
        [Tooltip("Ignore entities farther than this. 0 = unlimited.")]
        [Min(0f)]
        [SerializeField] private float maxRange = 0f;

        public float MaxRange => maxRange;

        public override string Title => "Target Nearest (Fast)";

        public override void DefinePorts(List<PortDescriptor> ports)
        {
            // Pure data node: a single Target output, evaluated on demand by the consumer.
            ports.Add(PortDescriptor.Out("target", "Target", PortType.Target));
        }
    }

    /// <summary>
    /// Resolves the nearest registered combat entity within a radius using
    /// <see cref="Physics.OverlapSphereNonAlloc"/> and outputs it as a <b>Target</b>.
    /// <b>Precise</b> variant — range-culled by the physics broadphase, into a reusable buffer.
    /// Same pull-based data semantics and reference/exclusion rules as
    /// <see cref="TargetNearestNode"/>.
    /// </summary>
    [Serializable]
    [NodeInfo(NodeCategory.Data, "Target Nearest (Precise)",
        "Target: nearest combat entity within Radius via a PhysX overlap query. " +
        "Wire into a Spawn Projectile's Target input.")]
    public sealed class TargetNearestPreciseNode : SkillNode
    {
        [Tooltip("Physics overlap radius searched for candidates.")]
        [Min(0.1f)]
        [SerializeField] private float radius = 15f;

        public float Radius => radius;

        public override string Title => "Target Nearest (Precise)";

        public override void DefinePorts(List<PortDescriptor> ports)
        {
            ports.Add(PortDescriptor.Out("target", "Target", PortType.Target));
        }
    }
}

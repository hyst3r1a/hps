using System;
using System.Collections.Generic;
using UnityEngine;

namespace ARPG.Graph
{
    /// <summary>
    /// Picks the nearest registered combat entity to the cast origin and sets the
    /// activation's <b>aim direction</b> toward it, so a following Spawn Projectile in
    /// the same flow fires at that enemy. Also sets ctx.Target.
    ///
    /// <b>Efficient</b> variant: iterates the CombatWorld entity snapshot using cached
    /// transforms — no physics query, no allocation.
    /// </summary>
    [Serializable]
    [NodeInfo(NodeCategory.Utility, "Target Nearest (Fast)",
        "Aims the next spawn at the nearest combat entity. Snapshot scan of registered " +
        "entities — no PhysX. Max Range 0 = unlimited.")]
    public sealed class TargetNearestNode : SkillNode
    {
        [Tooltip("Ignore entities farther than this. 0 = unlimited.")]
        [Min(0f)]
        [SerializeField] private float maxRange = 0f;

        public float MaxRange => maxRange;

        public override string Title => "Target Nearest (Fast)";

        public override void DefinePorts(List<PortDescriptor> ports)
        {
            ports.Add(PortDescriptor.FlowIn());
            ports.Add(PortDescriptor.FlowOut());
            // Symbolic: marks that this node yields a target/aim for downstream nodes.
            ports.Add(PortDescriptor.Out("target", "Target", PortType.Target));
        }
    }

    /// <summary>
    /// Picks the nearest registered combat entity within a radius using
    /// <see cref="Physics.OverlapSphereNonAlloc"/> and sets the activation's aim
    /// direction toward it. <b>Precise</b> variant — range-culled by the physics
    /// broadphase, into a reusable buffer.
    /// </summary>
    [Serializable]
    [NodeInfo(NodeCategory.Utility, "Target Nearest (Precise)",
        "Aims the next spawn at the nearest combat entity within Radius using a PhysX " +
        "overlap query (range-culled, reusable buffer).")]
    public sealed class TargetNearestPreciseNode : SkillNode
    {
        [Tooltip("Physics overlap radius searched for candidates.")]
        [Min(0.1f)]
        [SerializeField] private float radius = 15f;

        public float Radius => radius;

        public override string Title => "Target Nearest (Precise)";

        public override void DefinePorts(List<PortDescriptor> ports)
        {
            ports.Add(PortDescriptor.FlowIn());
            ports.Add(PortDescriptor.FlowOut());
            ports.Add(PortDescriptor.Out("target", "Target", PortType.Target));
        }
    }
}

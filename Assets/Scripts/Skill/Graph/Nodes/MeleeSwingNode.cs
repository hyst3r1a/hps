using System;
using System.Collections.Generic;
using UnityEngine;

namespace ARPG.Graph
{
    // ──────────────────────────────────────────────────────── MeleeSwingNode ──

    /// <summary>
    /// Performs an immediate overlap sphere at cast time to find all targets in
    /// a frontal arc, then fires an OnHit sub-program for each target found —
    /// exactly like <see cref="ProjectileHookNode"/> does per-projectile-hit.
    /// Wire the <b>On Hit</b> port to a <see cref="MeleeHitHookNode"/> to define
    /// what happens to each target (Deal Damage, Apply Status, etc.).
    ///
    /// Lock Movement applies <see cref="StatusTag.LostControl"/> to the user for
    /// <see cref="LockDuration"/> seconds so the user can't redirect mid-swing.
    /// Pair this with a <see cref="ForceMoveNode"/> for dashing melee attacks.
    /// </summary>
    [Serializable]
    [NodeInfo(NodeCategory.Effect, "Melee Swing",
        "Sweeps an overlap sphere in front of the user and fires the On Hit hook " +
        "for each target found. Wire On Hit → MeleeHitHookNode to define per-hit behaviour. " +
        "Reach: distance in front of origin; Radius: sphere size.")]
    public sealed class MeleeSwingNode : SkillNode
    {
        [Header("Overlap")]
        [Tooltip("Distance in front of the origin where the sphere is centered.")]
        [Min(0f)] [SerializeField] private float reach = 1.2f;
        [Min(0f)] [SerializeField] private float radius = 1.0f;

        [Header("Control")]
        [Tooltip("Apply LostControl to the user for the given duration so input is suppressed during the swing.")]
        [SerializeField] private bool  lockMovement = true;
        [Min(0f)] [SerializeField] private float lockDuration = 0.2f;

        [Header("Animation (optional)")]
        [Tooltip("Animator trigger parameter fired at swing start. Leave blank to skip.")]
        [SerializeField] private string animationTrigger = "Attack";

        public float  Reach            => reach;
        public float  Radius           => radius;
        public bool   LockMovement     => lockMovement;
        public float  LockDuration     => lockDuration;
        public string AnimationTrigger => animationTrigger;

        public override string Title => "Melee Swing";

        public override void DefinePorts(List<PortDescriptor> ports)
        {
            ports.Add(PortDescriptor.FlowIn());
            ports.Add(PortDescriptor.FlowOut());
            // Hook output — wire to MeleeHitHookNode.in to define per-hit behaviour.
            ports.Add(new PortDescriptor("hookOnHit", "On Hit", PortType.Flow, PortDirection.Output));
        }
    }

    // ──────────────────────────────────────────────────── MeleeHitHookNode ──

    /// <summary>
    /// Entry root for the per-hit handler fired by <see cref="MeleeSwingNode"/>.
    /// Place this node in the graph and wire a <see cref="MeleeSwingNode"/>'s
    /// <b>On Hit</b> port to this node's <b>in</b> port to bind the handler.
    /// At runtime the hook fires in a fresh <see cref="SkillFrame"/> whose
    /// <c>ctx.Target</c> is set to the hit object.
    /// </summary>
    [Serializable]
    [NodeInfo(NodeCategory.Subgraph, "Melee Hit Hook",
        "Handler for each target hit by a Melee Swing. Wire from MeleeSwing's " +
        "'On Hit' port to bind this handler. ctx.Target is the hit object.")]
    public sealed class MeleeHitHookNode : SkillNode
    {
        public override string Title => "Melee Hit";

        public override void DefinePorts(List<PortDescriptor> ports)
        {
            ports.Add(PortDescriptor.FlowIn());
            ports.Add(PortDescriptor.FlowOut());
            ports.Add(PortDescriptor.Out("target", "Target", PortType.Target));
        }
    }
}

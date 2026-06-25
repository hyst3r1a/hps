using System;
using System.Collections.Generic;
using UnityEngine;

namespace ARPG.Graph
{
    // ──────────────────────────────────────────────────────── PlayAnimationNode ──

    /// <summary>
    /// Fires an Animator trigger (or sets a bool) on the user's Animator. Emits
    /// <see cref="OpCode.Op_PlayAnimation"/>, which enqueues a <see cref="ViewCmd"/>
    /// dispatched at the deterministic flush point — no MonoBehaviour poked mid-sim.
    /// </summary>
    [Serializable]
    [NodeInfo(NodeCategory.Effect, "Play Animation",
        "Fires an Animator trigger or sets a bool on the user's Animator (deferred to the flush point).")]
    public sealed class PlayAnimationNode : SkillNode
    {
        [SerializeField] private string parameter = "Attack";
        [Tooltip("If true, sets a bool parameter to Value; otherwise fires a one-shot trigger.")]
        [SerializeField] private bool   isBool    = false;
        [SerializeField] private bool   value     = true;

        public string Parameter => parameter;
        public bool   IsBool    => isBool;
        public bool   Value     => value;

        public override string Title => $"Play Animation • {parameter}";

        public override void DefinePorts(List<PortDescriptor> ports)
        {
            ports.Add(PortDescriptor.FlowIn());
            ports.Add(PortDescriptor.FlowOut());
        }
    }

    // ──────────────────────────────────────────────────────────── SpawnVfxNode ──

    /// <summary>
    /// Spawns a VFX prefab at the target (if any) or the origin. Emits
    /// <see cref="OpCode.Op_SpawnVfx"/> → <see cref="ViewCmd"/> at the flush point.
    /// </summary>
    [Serializable]
    [NodeInfo(NodeCategory.Effect, "Spawn VFX",
        "Instantiates a VFX prefab at the target or origin (deferred to the flush point). " +
        "Attach To User parents it to the caster; Lifetime auto-destroys after N seconds.")]
    public sealed class SpawnVfxNode : SkillNode
    {
        [SerializeField] private GameObject vfxPrefab;
        [Tooltip("Parent the VFX to the user so it follows them.")]
        [SerializeField] private bool       attachToUser = false;
        [Tooltip("Auto-destroy after this many seconds. 0 = leave it to clean itself up.")]
        [Min(0f)] [SerializeField] private float lifetime = 2f;

        public GameObject VfxPrefab    => vfxPrefab;
        public bool       AttachToUser => attachToUser;
        public float      Lifetime     => lifetime;

        public override string Title => "Spawn VFX";

        public override void DefinePorts(List<PortDescriptor> ports)
        {
            ports.Add(PortDescriptor.FlowIn());
            ports.Add(PortDescriptor.FlowOut());
        }
    }

    // ──────────────────────────────────────────────────────────── ForceMoveNode ──

    /// <summary>How the forced-move direction is resolved at cast time.</summary>
    public enum ForceMoveDirectionMode
    {
        /// <summary>The cast direction (ctx.Direction) — the aim/movement direction at activation. Use for Dash.</summary>
        CastDirection,
        /// <summary>Away from ctx.Origin toward the user. Use for outward-burst skills (Nova).</summary>
        AwayFromOrigin,
    }

    /// <summary>
    /// Begins a forced move on the user's controller in a resolved direction. Emits
    /// <see cref="OpCode.Op_ForceMoveStart"/> → <see cref="ViewCmd"/>. Pair with a
    /// <see cref="ForceMoveStopNode"/> after a <c>Delay</c> to end it — duration is
    /// expressed as graph structure, not a hidden timer.
    /// </summary>
    [Serializable]
    [NodeInfo(NodeCategory.Effect, "Force Move (Start)",
        "Drives the user's controller in a resolved direction. Follow with Delay → Force Move (Stop) " +
        "to bound the move. Pair with Apply Status (LostControl) to suppress input during it.")]
    public sealed class ForceMoveNode : SkillNode
    {
        [SerializeField] private ForceMoveDirectionMode directionMode = ForceMoveDirectionMode.CastDirection;

        public ForceMoveDirectionMode DirectionMode => directionMode;

        public override string Title => $"Force Move • {directionMode}";

        public override void DefinePorts(List<PortDescriptor> ports)
        {
            ports.Add(PortDescriptor.FlowIn());
            ports.Add(PortDescriptor.FlowOut());
        }
    }

    /// <summary>
    /// Ends the forced move started by a <see cref="ForceMoveNode"/> on the same user.
    /// Emits <see cref="OpCode.Op_ForceMoveStop"/> → <see cref="ViewCmd"/>.
    /// </summary>
    [Serializable]
    [NodeInfo(NodeCategory.Effect, "Force Move (Stop)",
        "Releases a forced move begun by Force Move (Start). Place after a Delay node.")]
    public sealed class ForceMoveStopNode : SkillNode
    {
        public override string Title => "Force Move (Stop)";

        public override void DefinePorts(List<PortDescriptor> ports)
        {
            ports.Add(PortDescriptor.FlowIn());
            ports.Add(PortDescriptor.FlowOut());
        }
    }
}

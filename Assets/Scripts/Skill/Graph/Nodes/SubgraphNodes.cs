using System;
using System.Collections.Generic;
using UnityEngine;

namespace ARPG.Graph
{
    /// <summary>
    /// Entry root for one <see cref="ProjectileHook"/> event on a spawned projectile.
    /// Place this node in the main graph and wire the corresponding output of a
    /// <see cref="SpawnProjectileNode"/> into its <b>in</b> port. That wiring tells
    /// the baker which SpawnProjectile "owns" this hook — one SpawnProjectile can have
    /// up to one handler per hook type, and different SpawnProjectile nodes each get
    /// their own independent hook chains.
    ///
    /// At runtime the hook fires in a fresh <see cref="SkillFrame"/> whose
    /// <c>ctx.Target</c>/<c>ctx.Origin</c> are set to the projectile's hit info.
    /// The <b>Target</b> and <b>Projectile</b> outputs carry those values downstream.
    /// </summary>
    [Serializable]
    [NodeInfo(NodeCategory.Subgraph, "Projectile Hook",
        "Handler for a projectile lifecycle event (On Hit / On Miss / …). " +
        "Wire from SpawnProjectile's matching hook port to bind this handler to that projectile. " +
        "The hook TYPE is determined by which SpawnProjectile port you wire into — " +
        "connect to 'On Hit' to handle hits, 'On Miss' for expiry, etc.")]
    public sealed class ProjectileHookNode : SkillNode
    {
        // No hook-type field: the baker derives the hook type from which output port
        // of SpawnProjectile this node's 'in' port is connected to.
        // Keeping a separate enum here would only mislead — the connection is the truth.

        public override string Title => "Hook";

        public override void DefinePorts(List<PortDescriptor> ports)
        {
            // in: receives the hook-wire from SpawnProjectile (binds to that spawner).
            ports.Add(PortDescriptor.FlowIn());
            // out: begin the hook's effect chain.
            ports.Add(PortDescriptor.FlowOut());
            // Data outputs available to downstream nodes inside the hook chain.
            ports.Add(PortDescriptor.Out("target",     "Target",     PortType.Target));
            ports.Add(PortDescriptor.Out("projectile", "Projectile", PortType.Projectile));
        }
    }

    /// <summary>
    /// Creates a <see cref="ProjectilePool"/> for a given prefab at skill-init time
    /// (<see cref="SkillTrigger.OnInit"/>). Wire this node in an <c>OnInit</c> event
    /// chain so the pool is ready before the first cast. Connect the Pool output to a
    /// <see cref="SpawnProjectileFromPoolNode"/>'s Pool input to bind them explicitly.
    /// </summary>
    [Serializable]
    [NodeInfo(NodeCategory.Subgraph, "Create Object Pool",
        "Pre-instantiates a typed pool at OnInit time. " +
        "Connect the Pool output port to SpawnProjectileFromPool's Pool input to bind them.")]
    public sealed class CreateObjectPoolNode : SkillNode
    {
        [SerializeField] private PoolType poolType = PoolType.Projectile;
        [Tooltip("The ProjectileSpec this pool vends. The pool is built from spec.Prefab and carries " +
                 "the spec so pooled spawns inherit its behavior.")]
        [SerializeField] private ProjectileSpec spec;
        [SerializeField, Min(1)]  private int poolCapacity = 20;
        [SerializeField, Min(1)]  private int growStep      = 4;

        public PoolType       PoolKind     => poolType;
        public ProjectileSpec Spec         => spec;
        public int            PoolCapacity => poolCapacity;
        public int            GrowStep     => growStep;

        public override string Title => $"Create Pool ({(spec != null ? spec.name : "none")}, {poolCapacity})";

        public override void DefinePorts(List<PortDescriptor> ports)
        {
            ports.Add(PortDescriptor.FlowIn());
            ports.Add(PortDescriptor.FlowOut());
            ports.Add(PortDescriptor.Out("pool", "Pool", PortType.Pool));
        }
    }

    /// <summary>
    /// Spawns projectiles from a <see cref="ProjectilePool"/> wired via the Pool input port.
    /// Connect a <see cref="CreateObjectPoolNode"/>'s Pool output to this node's Pool input.
    /// When the pool is exhausted it grows by the pool's configured GrowStep instead of
    /// allocating one-at-a-time. Hook ports work identically to <see cref="SpawnProjectileNode"/>.
    /// </summary>
    [Serializable]
    [NodeInfo(NodeCategory.Subgraph, "Spawn Projectile From Pool",
        "Spawns projectiles from a wired pool (zero Instantiate cost at cast time). " +
        "Connect a Create Object Pool node's Pool output to this node's Pool input.")]
    public sealed class SpawnProjectileFromPoolNode : SkillNode
    {
        [Header("Volley defaults (used when the matching port is unconnected)")]
        [Min(1)]  [SerializeField] private int   defaultCount  = 1;
        [Min(0f)] [SerializeField] private float defaultSpread = 0f;

        [Header("Formation")]
        [Tooltip("Arc = evenly spaced over spread°. Scatter = random within spread°. Radial = 360° burst (target ignored). Parallel = same dir, lateral offset.")]
        [SerializeField] private ProjectileFormation formation = ProjectileFormation.Arc;
        [Tooltip("Default spacing between projectile origins (Parallel: lateral offset; Radial: ring radius). Overridden by the Spacing input port.")]
        [Min(0f)] [SerializeField] private float defaultSpacing = 1f;

        [Header("Timing")]
        [Tooltip("Seconds between each projectile. 0 = all at once.")]
        [Min(0f)] [SerializeField] private float burstDelay = 0f;

        [Header("Spawn")]
        [Tooltip("Muzzle = spawn from ctx.Origin (caster). HookSource = spawn from the entity that triggered this hook (the hit enemy). " +
                 "HookSource auto-ignores that entity so the shot doesn't instantly re-hit it.")]
        [SerializeField] private SpawnOriginMode spawnOrigin = SpawnOriginMode.Muzzle;

        public int                 DefaultCount   => defaultCount;
        public float               DefaultSpread  => defaultSpread;
        public ProjectileFormation Formation      => formation;
        public float               DefaultSpacing => defaultSpacing;
        public float               BurstDelay     => burstDelay;
        public SpawnOriginMode     SpawnOrigin    => spawnOrigin;

        public override string Title => "Spawn Projectile (Pooled)";

        public override void DefinePorts(List<PortDescriptor> ports)
        {
            ports.Add(PortDescriptor.FlowIn());
            ports.Add(PortDescriptor.In("pool",    "Pool",    PortType.Pool));
            // Optional Load Spec override — contributes per-instance overrides only (the pool's
            // Spec still provides the prefab and base behavior).
            ports.Add(PortDescriptor.In("spec",    "Spec",    PortType.Spec));
            ports.Add(PortDescriptor.In("count",   "Count",   PortType.Float));
            ports.Add(PortDescriptor.In("spread",  "Spread",  PortType.Float));
            ports.Add(PortDescriptor.In("spacing", "Spacing", PortType.Float));
            ports.Add(PortDescriptor.In("target",  "Target",  PortType.Target));
            ports.Add(PortDescriptor.FlowOut());
            ports.Add(new PortDescriptor("hookOnHit",              "On Hit",          PortType.Flow, PortDirection.Output));
            ports.Add(new PortDescriptor("hookOnWall",             "On Hit Wall",     PortType.Flow, PortDirection.Output));
            ports.Add(new PortDescriptor("hookOnMiss",             "On Miss",         PortType.Flow, PortDirection.Output));
            ports.Add(new PortDescriptor("hookOnMaxDistance",      "On Max Distance", PortType.Flow, PortDirection.Output));
            ports.Add(new PortDescriptor("hookOnDistanceTraveled", "On Distance",     PortType.Flow, PortDirection.Output));
            ports.Add(new PortDescriptor("hookOnTimeTraveled",     "On Time",         PortType.Flow, PortDirection.Output));
        }
    }

    /// <summary>
    /// Loads a <see cref="ProjectileSpec"/> and optionally overrides individual settings per-graph
    /// (modelled on Shader Graph's Sample Texture 2D: one shared asset, local tweaks). Wire the
    /// <b>Spec</b> output into a Spawn Projectile node's Spec input.
    ///
    /// Per field the precedence is: a connected override port &gt; an enabled inline value &gt;
    /// inherit from the Spec. This lets one Spec + one pool serve many stat variants (e.g. a 30-speed
    /// shot whose sub-shots fly at 60) without duplicating Spec assets or pools.
    /// </summary>
    [Serializable]
    [NodeInfo(NodeCategory.Subgraph, "Load Spec",
        "Loads a ProjectileSpec with optional per-graph overrides (speed/scale/lifetime/homing/bounce). " +
        "Wire Spec → Spawn Projectile's Spec input. Port > inline value > inherit from the Spec.")]
    public sealed class LoadProjectileSpecNode : SkillNode
    {
        [Tooltip("Base spec. Overrides below replace individual values; everything else is inherited.")]
        [SerializeField] private ProjectileSpec spec;

        [Header("Overrides (enable to replace; or wire the matching port)")]
        [SerializeField] private bool  overrideSpeed;
        [Min(0f)] [SerializeField] private float speed = 20f;
        [SerializeField] private bool  overrideScale;
        [Min(0f)] [SerializeField] private float scale = 1f;
        [SerializeField] private bool  overrideLifetime;
        [Min(0f)] [SerializeField] private float lifetime = 3f;
        [SerializeField] private bool  overrideHoming;
        [Min(0f)] [SerializeField] private float homing = 0f;
        [SerializeField] private bool  overrideBounce;
        [Min(-1)] [SerializeField] private int   bounce = 0;

        public ProjectileSpec Spec => spec;
        public bool  OverrideSpeed    => overrideSpeed;    public float Speed    => speed;
        public bool  OverrideScale    => overrideScale;    public float Scale    => scale;
        public bool  OverrideLifetime => overrideLifetime; public float Lifetime => lifetime;
        public bool  OverrideHoming   => overrideHoming;   public float Homing   => homing;
        public bool  OverrideBounce   => overrideBounce;   public float Bounce   => bounce;

        public override string Title => $"Load Spec ({(spec != null ? spec.name : "none")})";

        public override void DefinePorts(List<PortDescriptor> ports)
        {
            // Optional Float overrides — a wired port takes precedence over the inline value.
            ports.Add(PortDescriptor.In("speed",    "Speed",    PortType.Float));
            ports.Add(PortDescriptor.In("scale",    "Scale",    PortType.Float));
            ports.Add(PortDescriptor.In("lifetime", "Lifetime", PortType.Float));
            ports.Add(PortDescriptor.In("homing",   "Homing",   PortType.Float));
            ports.Add(PortDescriptor.In("bounce",   "Bounce",   PortType.Float));
            ports.Add(PortDescriptor.Out("spec", "Spec", PortType.Spec));
        }
    }

    /// <summary>
    /// A wire relay for organizing long connections on the canvas. Passes execution
    /// flow through unchanged. Connect any node's output to this node's input, then
    /// wire this node's output to one or more downstream nodes to avoid crossing wires.
    /// </summary>
    [Serializable]
    [NodeInfo(NodeCategory.Utility, "Link",
        "Wire relay node — passes flow through with no effect. " +
        "Useful for re-routing long wires to keep the graph readable.")]
    public sealed class LinkNode : SkillNode
    {
        public override string Title => "•";

        public override void DefinePorts(List<PortDescriptor> ports)
        {
            ports.Add(PortDescriptor.FlowIn());
            ports.Add(PortDescriptor.FlowOut());
            ports.Add(PortDescriptor.In("var",  "▸", PortType.Var));
            ports.Add(PortDescriptor.Out("var", "▸", PortType.Var));
        }
    }
}

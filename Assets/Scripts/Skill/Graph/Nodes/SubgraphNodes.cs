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
    /// Spawns one or more projectiles and binds per-event hook chains to them.
    ///
    /// <b>Hook wiring:</b> each hook output port (On Hit, On Miss, …) connects directly
    /// to a <see cref="ProjectileHookNode.FlowIn"/> in the main graph. This replaces the
    /// old drill-in subgraph model — every hook node is now visible on the same canvas,
    /// and each SpawnProjectile node independently owns its hooks via explicit edges.
    ///
    /// <b>Numeric ports</b> (Count, Speed, Spread) accept Float data nodes so
    /// gear/passive modifiers can drive them at runtime.
    /// When a data port is unconnected the baked default constant is used.
    /// </summary>
    [Serializable]
    [NodeInfo(NodeCategory.Subgraph, "Spawn Projectile",
        "Spawns projectile(s) and binds hook chains via the hook output ports. " +
        "Wire On Hit → ProjectileHookNode.in to handle collisions for this specific spawner.")]
    public sealed class SpawnProjectileNode : SkillNode
    {
        [SerializeField] private Projectile prefab;

        [Header("Defaults (used when data ports are unconnected)")]
        [Min(1)]  [SerializeField] private int   defaultCount    = 1;
        [Min(0f)] [SerializeField] private float defaultSpeed    = 20f;
        [Min(0f)] [SerializeField] private float defaultLifetime = 3f;
        [Min(0f)] [SerializeField] private float defaultSpread   = 0f;

        public Projectile Prefab          => prefab;
        public int        DefaultCount    => defaultCount;
        public float      DefaultSpeed    => defaultSpeed;
        public float      DefaultLifetime => defaultLifetime;
        public float      DefaultSpread   => defaultSpread;

        public override string Title => "Spawn Projectile";

        public override void DefinePorts(List<PortDescriptor> ports)
        {
            ports.Add(PortDescriptor.FlowIn());

            // Numeric data inputs — unconnected ports fall back to baked defaults.
            ports.Add(PortDescriptor.In("count",  "Count",  PortType.Float));
            ports.Add(PortDescriptor.In("speed",  "Speed",  PortType.Float));
            ports.Add(PortDescriptor.In("spread", "Spread", PortType.Float));

            // Main execution continues here after the spawn call.
            ports.Add(PortDescriptor.FlowOut());

            // Hook attachment ports — wire each to a ProjectileHookNode.in.
            // The baker uses these edges to associate hook chains with this spawner.
            ports.Add(new PortDescriptor("hookOnHit",              "On Hit",          PortType.Flow, PortDirection.Output));
            ports.Add(new PortDescriptor("hookOnMiss",             "On Miss",         PortType.Flow, PortDirection.Output));
            ports.Add(new PortDescriptor("hookOnMaxDistance",      "On Max Distance", PortType.Flow, PortDirection.Output));
            ports.Add(new PortDescriptor("hookOnDistanceTraveled", "On Distance",     PortType.Flow, PortDirection.Output));
            ports.Add(new PortDescriptor("hookOnTimeTraveled",     "On Time",         PortType.Flow, PortDirection.Output));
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
        [SerializeField] private PoolType   poolType     = PoolType.Projectile;
        [SerializeField] private Projectile prefab;
        [SerializeField, Min(1)]  private int poolCapacity = 20;
        [SerializeField, Min(1)]  private int growStep      = 4;

        public PoolType   PoolKind     => poolType;
        public Projectile Prefab       => prefab;
        public int        PoolCapacity => poolCapacity;
        public int        GrowStep     => growStep;

        public override string Title => $"Create Pool ({(prefab != null ? prefab.name : "none")}, {poolCapacity})";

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
        [Header("Defaults (used when data ports are unconnected)")]
        [Min(1)]  [SerializeField] private int   defaultCount    = 1;
        [Min(0f)] [SerializeField] private float defaultSpeed    = 20f;
        [Min(0f)] [SerializeField] private float defaultLifetime = 3f;
        [Min(0f)] [SerializeField] private float defaultSpread   = 0f;

        public int   DefaultCount    => defaultCount;
        public float DefaultSpeed    => defaultSpeed;
        public float DefaultLifetime => defaultLifetime;
        public float DefaultSpread   => defaultSpread;

        public override string Title => "Spawn Projectile (Pooled)";

        public override void DefinePorts(List<PortDescriptor> ports)
        {
            ports.Add(PortDescriptor.FlowIn());
            ports.Add(PortDescriptor.In("pool",   "Pool",   PortType.Pool));
            ports.Add(PortDescriptor.In("count",  "Count",  PortType.Float));
            ports.Add(PortDescriptor.In("speed",  "Speed",  PortType.Float));
            ports.Add(PortDescriptor.In("spread", "Spread", PortType.Float));
            ports.Add(PortDescriptor.FlowOut());
            ports.Add(new PortDescriptor("hookOnHit",              "On Hit",          PortType.Flow, PortDirection.Output));
            ports.Add(new PortDescriptor("hookOnMiss",             "On Miss",         PortType.Flow, PortDirection.Output));
            ports.Add(new PortDescriptor("hookOnMaxDistance",      "On Max Distance", PortType.Flow, PortDirection.Output));
            ports.Add(new PortDescriptor("hookOnDistanceTraveled", "On Distance",     PortType.Flow, PortDirection.Output));
            ports.Add(new PortDescriptor("hookOnTimeTraveled",     "On Time",         PortType.Flow, PortDirection.Output));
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
        }
    }
}

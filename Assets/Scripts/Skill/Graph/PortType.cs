namespace ARPG.Graph
{
    /// <summary>
    /// The data/flow type carried by a node port. Connections are only legal
    /// between ports of the same <see cref="PortType"/> (the editor enforces this,
    /// the baker assumes it).
    /// </summary>
    public enum PortType
    {
        /// <summary>Execution flow (white wire). Drives the order effects run in.</summary>
        Flow,
        Float,
        Int,
        Bool,
        /// <summary>A target GameObject reference resolved at runtime (e.g. the hit target).</summary>
        Target,
        /// <summary>A live projectile reference (used inside projectile subgraphs).</summary>
        Projectile,
        /// <summary>
        /// An ordered collection of target GameObjects. Produced by area-query or
        /// filter nodes; consumed by DealDamage and other multi-target effects.
        /// A <see cref="Target"/> output can be auto-promoted to a singleton TargetList.
        /// </summary>
        TargetList,
        /// <summary>A typed object pool reference. Produced by CreateObjectPool, consumed by SpawnProjectileFromPool.</summary>
        Pool,
        /// <summary>A ProjectileSpec (+ per-graph overrides). Produced by Load Spec, consumed by Spawn Projectile.</summary>
        Spec,
        /// <summary>Wildcard data port. Compatible with any non-Flow type. Used by the Link (reroute) node.</summary>
        Var,
    }

    public enum PortDirection
    {
        Input,
        Output,
    }

    /// <summary>
    /// Describes one port on a node. Ports are NOT serialized — each node type
    /// declares its ports via <see cref="SkillNode.DefinePorts"/>, so the editor
    /// and baker derive connectivity from the node type rather than stored data.
    /// Edges (<see cref="NodeEdge"/>) reference ports by <see cref="Id"/>.
    /// </summary>
    public readonly struct PortDescriptor
    {
        public readonly string Id;
        public readonly string DisplayName;
        public readonly PortType Type;
        public readonly PortDirection Direction;
        /// <summary>Output flow ports and multi-fan inputs allow more than one edge.</summary>
        public readonly bool AllowMultiple;

        public PortDescriptor(string id, string displayName, PortType type, PortDirection direction, bool allowMultiple = false)
        {
            Id = id;
            DisplayName = displayName;
            Type = type;
            Direction = direction;
            AllowMultiple = allowMultiple;
        }

        // Convenience constructors to keep DefinePorts terse.
        public static PortDescriptor FlowIn(string id = "in", string name = "")
            => new(id, name, PortType.Flow, PortDirection.Input);

        public static PortDescriptor FlowOut(string id = "out", string name = "")
            => new(id, name, PortType.Flow, PortDirection.Output, allowMultiple: true);

        public static PortDescriptor In(string id, string name, PortType type)
            => new(id, name, type, PortDirection.Input);

        public static PortDescriptor Out(string id, string name, PortType type)
            => new(id, name, type, PortDirection.Output, allowMultiple: true);
    }
}

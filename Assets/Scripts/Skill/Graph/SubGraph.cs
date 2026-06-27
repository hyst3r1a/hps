using System;
using System.Collections.Generic;
using UnityEngine;

namespace ARPG.Graph
{
    /// <summary>
    /// Lifecycle hooks a projectile (or other producer) exposes to its subgraph.
    /// Each hook is rooted by a <see cref="ProjectileHookNode"/> inside the subgraph
    /// and bakes into its own entry point in the projectile sub-program.
    /// </summary>
    public enum ProjectileHook
    {
        OnHit,
        OnMiss,
        OnMaxDistanceReached,
        OnDistanceTraveled,
        OnTimeTraveled,
        // Appended (not reordered) so existing baked HookEntry indices stay stable.
        OnHitWall,
    }

    /// <summary>
    /// A self-contained graph attached to the main graph (e.g. the behaviour of a
    /// spawned projectile). Has its own nodes and edges; a
    /// <see cref="SpawnProjectileNode"/> references it by <see cref="Id"/>. Hook
    /// entry roots inside it map to <see cref="ProjectileHook"/> events.
    /// </summary>
    [Serializable]
    public sealed class SubGraph
    {
        [SerializeField, HideInInspector] private string id;
        [SerializeField] private string name = "Projectile";

        [SerializeReference] public List<SkillNode> Nodes = new();
        [SerializeField] public List<NodeEdge> Edges = new();

        public string Id
        {
            get
            {
                if (string.IsNullOrEmpty(id))
                    id = System.Guid.NewGuid().ToString("N");
                return id;
            }
        }

        public string Name
        {
            get => name;
            set => name = value;
        }
    }
}

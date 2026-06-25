using System;
using System.Collections.Generic;
using UnityEngine;

namespace ARPG.Graph
{
    /// <summary>
    /// Base class for every node in a <see cref="SkillGraphAsset"/>. Nodes are
    /// stored as <c>[SerializeReference]</c> polymorphic instances. A node holds
    /// only authoring data (its tunable fields) plus a stable <see cref="Guid"/>
    /// and editor <see cref="Position"/>; its ports are derived from the type via
    /// <see cref="DefinePorts"/> rather than serialized, so the editor and the
    /// baker agree on connectivity without duplicating it in the asset.
    /// </summary>
    [Serializable]
    public abstract class SkillNode
    {
        [SerializeField, HideInInspector] private string guid;
        [SerializeField, HideInInspector] private Vector2 position;

        /// <summary>Stable identity used by <see cref="NodeEdge"/> endpoints. Survives serialization.</summary>
        public string Guid
        {
            get
            {
                if (string.IsNullOrEmpty(guid))
                    guid = System.Guid.NewGuid().ToString("N");
                return guid;
            }
        }

        /// <summary>Editor-only canvas position. Ignored at runtime/bake.</summary>
        public Vector2 Position
        {
            get => position;
            set => position = value;
        }

        /// <summary>
        /// Fills <paramref name="ports"/> (already cleared by the caller) with this
        /// node's input/output ports. Called by the editor (to draw) and the baker
        /// (to walk connectivity).
        /// </summary>
        public abstract void DefinePorts(List<PortDescriptor> ports);

        /// <summary>Title shown on the node header; defaults to the type name.</summary>
        public virtual string Title => GetType().Name;

        /// <summary>Convenience allocating accessor for edit-time code paths.</summary>
        public List<PortDescriptor> GetPorts()
        {
            var list = new List<PortDescriptor>();
            DefinePorts(list);
            return list;
        }
    }

    /// <summary>
    /// A directed connection between two ports, referenced by node <see cref="SkillNode.Guid"/>
    /// and port id. Stored flat on the graph/subgraph rather than on the nodes.
    /// </summary>
    [Serializable]
    public struct NodeEdge
    {
        public string FromNode;
        public string FromPort;
        public string ToNode;
        public string ToPort;

        public NodeEdge(string fromNode, string fromPort, string toNode, string toPort)
        {
            FromNode = fromNode;
            FromPort = fromPort;
            ToNode = toNode;
            ToPort = toPort;
        }
    }

    /// <summary>Palette grouping for nodes in the GraphView search/create menu.</summary>
    public enum NodeCategory
    {
        Event,
        Effect,
        Flow,
        Predicate,
        Data,
        Subgraph,
        Utility,
    }

    /// <summary>
    /// Documents a <see cref="SkillNode"/> subclass for the graph editor palette.
    /// Mirrors <c>EffectInfoAttribute</c>; discovered via <c>TypeCache</c>.
    /// </summary>
    [AttributeUsage(AttributeTargets.Class, Inherited = false)]
    public sealed class NodeInfoAttribute : Attribute
    {
        public NodeCategory Category { get; }
        public string DisplayName { get; }
        public string Tooltip { get; }

        public NodeInfoAttribute(NodeCategory category, string displayName, string tooltip = "")
        {
            Category = category;
            DisplayName = displayName;
            Tooltip = tooltip;
        }
    }
}

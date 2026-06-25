using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEditor.Experimental.GraphView;
using UnityEngine;

namespace ARPG.Graph.Editor
{
    /// <summary>
    /// Populates the GraphView node-creation search window from
    /// <c>TypeCache.GetTypesDerivedFrom&lt;SkillNode&gt;()</c>, grouped by
    /// <see cref="NodeCategory"/>. Selecting an entry asks the view to create that
    /// node at the mouse position. When opened from a port drag the list is filtered
    /// to compatible nodes and the new node is auto-connected to the source port.
    /// </summary>
    public sealed class NodeSearchProvider : ScriptableObject, ISearchWindowProvider
    {
        private SkillGraphView _view;
        private EditorWindow   _window;

        // Set before opening the window when triggered by a port drag.
        private Port      _sourcePort;
        private PortType? _filterType;
        private Direction _filterDirection;

        private struct Entry
        {
            public Type NodeType;
        }

        public void Init(SkillGraphView view, EditorWindow window)
        {
            _view   = view;
            _window = window;
        }

        /// <summary>
        /// Call before opening the search window to constrain the node list to
        /// those compatible with <paramref name="sourcePort"/> and to auto-connect
        /// the chosen node after creation. Pass null to show all nodes.
        /// </summary>
        public void SetPortContext(Port sourcePort, PortType? type, Direction direction)
        {
            _sourcePort      = sourcePort;
            _filterType      = type;
            _filterDirection = direction;
        }

        public List<SearchTreeEntry> CreateSearchTree(SearchWindowContext context)
        {
            string header = _filterType.HasValue
                ? $"Create Node  ←  {_filterType.Value} {_filterDirection}"
                : "Create Node";

            var tree = new List<SearchTreeEntry>
            {
                new SearchTreeGroupEntry(new GUIContent(header), 0),
            };

            // Discover all concrete node types, grouped by category.
            var byCategory = TypeCache.GetTypesDerivedFrom<SkillNode>()
                .Where(t => !t.IsAbstract && !t.IsGenericTypeDefinition)
                .Select(t => (type: t, info: t.GetCustomAttribute<NodeInfoAttribute>()))
                .Where(x => IsCompatibleWithDrag(x.type))
                .GroupBy(x => x.info?.Category ?? NodeCategory.Data)
                .OrderBy(g => g.Key);

            foreach (var group in byCategory)
            {
                tree.Add(new SearchTreeGroupEntry(new GUIContent(group.Key.ToString()), 1));

                foreach (var (type, info) in group.OrderBy(x => DisplayName(x.type, x.info)))
                {
                    string name = DisplayName(type, info);
                    tree.Add(new SearchTreeEntry(new GUIContent(name))
                    {
                        level    = 2,
                        userData = new Entry { NodeType = type },
                    });
                }
            }

            return tree;
        }

        public bool OnSelectEntry(SearchTreeEntry entry, SearchWindowContext context)
        {
            if (entry.userData is not Entry e || _view == null)
                return false;

            // Convert screen-space → window-local → graph content (accounts for pan/zoom).
            Vector2 windowPos  = context.screenMousePosition - _window.position.position;
            Vector3 worldPos   = _view.worldTransform.MultiplyPoint(windowPos);
            Vector3 contentPos = _view.contentViewContainer.worldTransform.inverse.MultiplyPoint(worldPos);
            Vector2 graphPos   = new Vector2(contentPos.x, contentPos.y);

            SkillNodeView newView = _view.CreateNode(e.NodeType, graphPos);

            if (_sourcePort != null && newView != null)
                _view.TryAutoConnect(_sourcePort, newView);

            _sourcePort = null;
            _filterType = null;

            return true;
        }

        // ── Compatibility filter ──────────────────────────────────────────────────

        private bool IsCompatibleWithDrag(Type nodeType)
        {
            if (!_filterType.HasValue) return true;

            // Check if the node type has at least one port in the opposite direction
            // with the matching type.
            PortDirection neededDir = _filterDirection == Direction.Output
                ? PortDirection.Input
                : PortDirection.Output;

            try
            {
                var ports = new List<PortDescriptor>();
                ((SkillNode)Activator.CreateInstance(nodeType)).DefinePorts(ports);
                return ports.Any(p => p.Direction == neededDir && p.Type == _filterType.Value);
            }
            catch
            {
                return false;
            }
        }

        // ── Helpers ───────────────────────────────────────────────────────────────

        private static string DisplayName(Type type, NodeInfoAttribute info)
            => info?.DisplayName ?? ObjectNames.NicifyVariableName(type.Name);
    }
}

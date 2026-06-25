using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.Experimental.GraphView;
using UnityEngine;
using UnityEngine.UIElements;

namespace ARPG.Graph.Editor
{
    /// <summary>
    /// The canvas. Renders a <see cref="SkillGraphAsset"/>'s node graph as
    /// <see cref="SkillNodeView"/>s and <see cref="Edge"/>s, and round-trips the
    /// graph back to the asset on save.
    ///
    /// Decoupling: this view touches ONLY the data contract (asset + node types +
    /// attributes). It never references the runtime VM (baker/program/executor).
    /// </summary>
    public sealed class SkillGraphView : GraphView
    {
        private SkillGraphAsset  _asset;
        private SerializedObject _assetSO;
        private NodeSearchProvider _searchProvider;
        private EditorWindow     _window;

        /// <summary>Fires whenever the asset or view title changes.</summary>
        public event Action<string> BreadcrumbChanged;

        public SkillGraphView(EditorWindow window)
        {
            _window = window;

            style.flexGrow = 1;

            SetupZoom(ContentZoomer.DefaultMinScale, ContentZoomer.DefaultMaxScale);
            this.AddManipulator(new ContentDragger());
            this.AddManipulator(new SelectionDragger());
            this.AddManipulator(new RectangleSelector());

            var grid = new GridBackground { name = "grid" };
            Insert(0, grid);
            grid.StretchToParentSize();

            _searchProvider = ScriptableObject.CreateInstance<NodeSearchProvider>();
            _searchProvider.Init(this, window);

            nodeCreationRequest = OpenNodeSearch;

            graphViewChanged = OnGraphViewChanged;
        }

        // ── Connection rules ──────────────────────────────────────────────────────

        public override List<Port> GetCompatiblePorts(Port startPort, NodeAdapter nodeAdapter)
        {
            var compatible = new List<Port>();
            PortType startType = TypeOf(startPort);

            foreach (Port candidate in ports.ToList())
            {
                if (candidate == startPort) continue;
                if (candidate.node == startPort.node) continue;
                if (candidate.direction == startPort.direction) continue;

                PortType candidateType = TypeOf(candidate);

                // Target output can feed a TargetList input (auto-wrapped singleton).
                bool typesMatch = candidateType == startType
                    || (startPort.direction == Direction.Output
                        && startType == PortType.Target && candidateType == PortType.TargetList)
                    || (startPort.direction == Direction.Input
                        && startType == PortType.TargetList && candidateType == PortType.Target);

                if (!typesMatch) continue;
                compatible.Add(candidate);
            }
            return compatible;
        }

        public PortType TypeOf(Port port)
        {
            if (port?.node is not SkillNodeView view) return PortType.Flow;
            string id = SkillNodeView.PortId(port);
            foreach (PortDescriptor d in view.Model.GetPorts())
                if (d.Id == id) return d.Type;
            return PortType.Flow;
        }

        // ── Node creation ─────────────────────────────────────────────────────────

        public SkillNodeView CreateNode(Type nodeType, Vector2 graphPosition)
        {
            if (_asset == null) return null;

            var node = (SkillNode)Activator.CreateInstance(nodeType);
            node.Position = graphPosition;

            Undo.RecordObject(_asset, "Create Node");

            _asset.Nodes.Add(node);
            EditorUtility.SetDirty(_asset);

            _assetSO?.Update();
            return AddNodeView(node);
        }

        /// <summary>
        /// Finds the first compatible unoccupied port on <paramref name="targetView"/>
        /// and connects it to <paramref name="sourcePort"/>. No-op if no compatible port exists.
        /// </summary>
        public void TryAutoConnect(Port sourcePort, SkillNodeView targetView)
        {
            if (sourcePort == null || targetView == null) return;

            PortType srcType  = TypeOf(sourcePort);
            var targetPorts   = sourcePort.direction == Direction.Output
                ? targetView.InputPortsById.Values
                : targetView.OutputPortsById.Values;

            foreach (Port candidate in targetPorts)
            {
                if (TypeOf(candidate) != srcType) continue;
                // Skip already-full single-capacity ports.
                if (candidate.capacity == Port.Capacity.Single && candidate.connected) continue;

                Edge edge = sourcePort.direction == Direction.Output
                    ? sourcePort.ConnectTo(candidate)
                    : candidate.ConnectTo(sourcePort);

                AddElement(edge);
                EditorUtility.SetDirty(_asset);
                return;
            }
        }

        private SkillNodeView AddNodeView(SkillNode node)
        {
            var view = new SkillNodeView(node);

            if (_assetSO != null)
            {
                int index = _asset.Nodes.IndexOf(node);
                if (index >= 0)
                    view.BindInlineFields(_assetSO, index);
            }

            AddElement(view);
            return view;
        }

        // ── Load ─────────────────────────────────────────────────────────────────

        public void Populate(SkillGraphAsset asset)
        {
            _asset   = asset;
            _assetSO = asset != null ? new SerializedObject(asset) : null;

            graphViewChanged = null;
            DeleteElements(graphElements.ToList());
            graphViewChanged = OnGraphViewChanged;

            if (asset == null)
            {
                BreadcrumbChanged?.Invoke("(no asset)");
                return;
            }

            var viewsByGuid = new Dictionary<string, SkillNodeView>();
            foreach (SkillNode node in asset.Nodes)
            {
                if (node == null) continue;
                SkillNodeView view = AddNodeView(node);
                viewsByGuid[node.Guid] = view;
            }

            foreach (NodeEdge edge in asset.Edges)
            {
                if (!viewsByGuid.TryGetValue(edge.FromNode, out SkillNodeView fromView)) continue;
                if (!viewsByGuid.TryGetValue(edge.ToNode,   out SkillNodeView toView))   continue;
                if (!fromView.OutputPortsById.TryGetValue(edge.FromPort, out Port outPort)) continue;
                if (!toView.InputPortsById.TryGetValue(edge.ToPort,      out Port inPort))  continue;

                AddElement(outPort.ConnectTo(inPort));
            }

            BreadcrumbChanged?.Invoke("Main");
        }

        // ── Save ─────────────────────────────────────────────────────────────────

        public void SaveTo(SkillGraphAsset asset)
        {
            if (asset == null) return;
            Undo.RecordObject(asset, "Save Skill Graph");

            foreach (SkillNodeView view in nodes.OfType<SkillNodeView>())
                view.Model.Position = view.GetPosition().position;

            asset.Edges.Clear();
            foreach (Edge edge in edges.ToList())
            {
                if (edge.output?.node is not SkillNodeView fromView) continue;
                if (edge.input?.node  is not SkillNodeView toView)   continue;

                string fromPort = SkillNodeView.PortId(edge.output);
                string toPort   = SkillNodeView.PortId(edge.input);
                if (fromPort == null || toPort == null) continue;

                asset.Edges.Add(new NodeEdge(
                    fromView.Model.Guid, fromPort,
                    toView.Model.Guid,   toPort));
            }

            EditorUtility.SetDirty(asset);
            AssetDatabase.SaveAssets();
        }

        // ── Live change reactions ─────────────────────────────────────────────────

        private GraphViewChange OnGraphViewChanged(GraphViewChange change)
        {
            if (_asset == null) return change;

            bool dirty = false;

            if (change.elementsToRemove != null)
            {
                foreach (GraphElement element in change.elementsToRemove)
                {
                    if (element is SkillNodeView view)
                    {
                        _asset.Nodes.Remove(view.Model);
                        dirty = true;
                    }
                }
            }

            if (change.movedElements != null)
            {
                foreach (GraphElement element in change.movedElements)
                {
                    if (element is SkillNodeView view)
                    {
                        view.Model.Position = view.GetPosition().position;
                        dirty = true;
                    }
                }
            }

            if (change.edgesToCreate != null && change.edgesToCreate.Count > 0)
                dirty = true;

            if (dirty)
            {
                EditorUtility.SetDirty(_asset);
                if (change.elementsToRemove != null &&
                    change.elementsToRemove.Any(e => e is SkillNodeView))
                {
                    RebindAllInlineFields();
                }
            }

            return change;
        }

        private void RebindAllInlineFields()
        {
            if (_assetSO == null) return;
            _assetSO.Update();
            foreach (SkillNodeView view in nodes.OfType<SkillNodeView>())
            {
                int index = _asset.Nodes.IndexOf(view.Model);
                if (index >= 0)
                    view.BindInlineFields(_assetSO, index);
            }
        }

        // ── Node search with port context ─────────────────────────────────────────

        private void OpenNodeSearch(NodeCreationContext ctx)
        {
            // ctx.target is the port being dragged when released on empty space;
            // null (or the canvas element) when opened via space-bar / right-click.
            Port sourcePort = ctx.target as Port;
            if (sourcePort != null)
                _searchProvider.SetPortContext(sourcePort, TypeOf(sourcePort), sourcePort.direction);
            else
                _searchProvider.SetPortContext(null, null, Direction.Output);

            SearchWindow.Open(new SearchWindowContext(ctx.screenMousePosition), _searchProvider);
        }

        // ── Helpers ───────────────────────────────────────────────────────────────

        public void Dispose()
        {
            if (_searchProvider != null)
                UnityEngine.Object.DestroyImmediate(_searchProvider);
        }
    }
}

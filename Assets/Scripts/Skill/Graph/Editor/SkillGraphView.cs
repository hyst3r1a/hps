using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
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
        private SkillEdgeConnectorListener _edgeListener;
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

            // Drag-to-empty from a port opens the context-aware node search.
            _edgeListener = new SkillEdgeConnectorListener(OpenSearchForPort);

            nodeCreationRequest = OpenNodeSearch;

            graphViewChanged = OnGraphViewChanged;

            // Cut/Copy/Paste/Duplicate (shortcuts + context menu) are opt-in.
            serializeGraphElements = OnSerializeForClipboard;
            unserializeAndPaste    = OnUnserializeAndPaste;
            canPasteSerializedData = CanPasteClipboard;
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
                // Var ports connect to any non-Flow type (used by the Link reroute node).
                bool eitherIsVar = startType == PortType.Var || candidateType == PortType.Var;
                bool neitherIsFlow = startType != PortType.Flow && candidateType != PortType.Flow;
                bool typesMatch = candidateType == startType
                    || (startPort.direction == Direction.Output
                        && startType == PortType.Target && candidateType == PortType.TargetList)
                    || (startPort.direction == Direction.Input
                        && startType == PortType.TargetList && candidateType == PortType.Target)
                    || (eitherIsVar && neitherIsFlow);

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

            Undo.RegisterCompleteObjectUndo(_asset, "Create Node");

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
                PersistEdge(edge);
                EditorUtility.SetDirty(_asset);
                return;
            }
        }

        private SkillNodeView AddNodeView(SkillNode node)
        {
            var view = new SkillNodeView(node, _edgeListener);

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

            bool structural =
                (change.elementsToRemove != null && change.elementsToRemove.Count > 0) ||
                (change.edgesToCreate    != null && change.edgesToCreate.Count > 0) ||
                (change.movedElements    != null && change.movedElements.Count > 0);

            if (!structural) return change;

            // One undo entry covering every model mutation this change produces, so
            // Ctrl+Z reverts the graph edit instead of leaking to the main editor.
            Undo.RegisterCompleteObjectUndo(_asset, "Edit Skill Graph");

            bool removedNode = false;

            if (change.elementsToRemove != null)
            {
                foreach (GraphElement element in change.elementsToRemove)
                {
                    switch (element)
                    {
                        case SkillNodeView view:
                            _asset.Nodes.Remove(view.Model);
                            // Drop any edges still dangling off the removed node.
                            _asset.Edges.RemoveAll(e =>
                                e.FromNode == view.Model.Guid || e.ToNode == view.Model.Guid);
                            removedNode = true;
                            break;
                        case Edge edge:
                            UnpersistEdge(edge);
                            break;
                    }
                }
            }

            if (change.movedElements != null)
            {
                foreach (GraphElement element in change.movedElements)
                    if (element is SkillNodeView view)
                        view.Model.Position = view.GetPosition().position;
            }

            if (change.edgesToCreate != null)
            {
                foreach (Edge edge in change.edgesToCreate)
                    PersistEdge(edge);
            }

            EditorUtility.SetDirty(_asset);
            if (removedNode) RebindAllInlineFields();

            return change;
        }

        // ── Live edge model sync ────────────────────────────────────────────────────

        /// <summary>Adds the asset-model edge for <paramref name="edge"/> if absent.</summary>
        private void PersistEdge(Edge edge)
        {
            if (_asset == null || !EdgeToNodeEdge(edge, out NodeEdge ne)) return;
            if (!_asset.Edges.Any(e =>
                    e.FromNode == ne.FromNode && e.FromPort == ne.FromPort &&
                    e.ToNode   == ne.ToNode   && e.ToPort   == ne.ToPort))
                _asset.Edges.Add(ne);
        }

        /// <summary>Removes the asset-model edge matching <paramref name="edge"/>.</summary>
        private void UnpersistEdge(Edge edge)
        {
            if (_asset == null || !EdgeToNodeEdge(edge, out NodeEdge ne)) return;
            _asset.Edges.RemoveAll(e =>
                e.FromNode == ne.FromNode && e.FromPort == ne.FromPort &&
                e.ToNode   == ne.ToNode   && e.ToPort   == ne.ToPort);
        }

        private static bool EdgeToNodeEdge(Edge edge, out NodeEdge ne)
        {
            ne = default;
            if (edge.output?.node is not SkillNodeView fromView) return false;
            if (edge.input?.node  is not SkillNodeView toView)   return false;
            string fromPort = SkillNodeView.PortId(edge.output);
            string toPort   = SkillNodeView.PortId(edge.input);
            if (fromPort == null || toPort == null) return false;
            ne = new NodeEdge(fromView.Model.Guid, fromPort, toView.Model.Guid, toPort);
            return true;
        }

        /// <summary>Rebuilds the canvas from the current asset (e.g. after an undo/redo).</summary>
        public void Reload()
        {
            if (_asset != null) Populate(_asset);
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
            OpenSearchForPort(ctx.target as Port, ctx.screenMousePosition);
        }

        /// <summary>
        /// Opens the node search at <paramref name="screenPosition"/>. When
        /// <paramref name="sourcePort"/> is non-null the list is filtered to nodes
        /// compatible with it and the chosen node is auto-connected.
        /// </summary>
        public void OpenSearchForPort(Port sourcePort, Vector2 screenPosition)
        {
            if (sourcePort != null)
                _searchProvider.SetPortContext(sourcePort, TypeOf(sourcePort), sourcePort.direction);
            else
                _searchProvider.SetPortContext(null, null, Direction.Output);

            SearchWindow.Open(new SearchWindowContext(screenPosition), _searchProvider);
        }

        // ── Framing ────────────────────────────────────────────────────────────────

        /// <summary>
        /// Frames all nodes once the canvas has a valid layout. Used on window open
        /// so the graph isn't scrolled off-screen before the user touches anything.
        /// </summary>
        public void FrameAllDeferred()
        {
            if (panel != null && layout.width > 1f)
            {
                // Already laid out — frame next tick so node layouts have settled.
                schedule.Execute(() => FrameAll()).ExecuteLater(0);
                return;
            }
            RegisterCallback<GeometryChangedEvent>(OnGeometryReadyFrame);
        }

        private void OnGeometryReadyFrame(GeometryChangedEvent evt)
        {
            UnregisterCallback<GeometryChangedEvent>(OnGeometryReadyFrame);
            FrameAll();
        }

        // ── Clipboard (cut / copy / paste / duplicate) ─────────────────────────────

        // Marks our payload so we never try to paste foreign clipboard data.
        private const string ClipboardMarker = "_skillClipboard";

        /// <summary>
        /// Serializes the copied selection. GraphView pre-collects the connecting
        /// edges between selected nodes, so we keep only edges whose both endpoints
        /// are in the copied node set.
        /// </summary>
        private string OnSerializeForClipboard(IEnumerable<GraphElement> elements)
        {
            var list      = elements.ToList();
            var nodeViews = list.OfType<SkillNodeView>().ToList();
            if (nodeViews.Count == 0) return string.Empty;

            var copiedGuids = new HashSet<string>(nodeViews.Select(v => v.Model.Guid));

            var nodesArr = new JArray();
            foreach (SkillNodeView view in nodeViews)
                nodesArr.Add(SkillGraphSerializer.NodeToClipboard(view.Model));

            var edgesArr = new JArray();
            foreach (Edge edge in list.OfType<Edge>())
            {
                if (edge.output?.node is not SkillNodeView fromView) continue;
                if (edge.input?.node  is not SkillNodeView toView)   continue;
                if (!copiedGuids.Contains(fromView.Model.Guid) ||
                    !copiedGuids.Contains(toView.Model.Guid)) continue;

                string fromPort = SkillNodeView.PortId(edge.output);
                string toPort   = SkillNodeView.PortId(edge.input);
                if (fromPort == null || toPort == null) continue;

                edgesArr.Add(new JObject
                {
                    ["from"] = $"{fromView.Model.Guid}.{fromPort}",
                    ["to"]   = $"{toView.Model.Guid}.{toPort}",
                });
            }

            return new JObject
            {
                [ClipboardMarker] = 1,
                ["nodes"]         = nodesArr,
                ["edges"]         = edgesArr,
            }.ToString();
        }

        private bool CanPasteClipboard(string data)
        {
            if (string.IsNullOrEmpty(data)) return false;
            try { return JObject.Parse(data)[ClipboardMarker] != null; }
            catch { return false; }
        }

        /// <summary>
        /// Recreates the copied nodes with fresh GUIDs (offset so they don't overlap),
        /// rewires the internal edges against the new GUIDs, and selects the result.
        /// Also serves Duplicate (Ctrl+D), which GraphView routes through copy→paste.
        /// </summary>
        private void OnUnserializeAndPaste(string operationName, string data)
        {
            if (_asset == null) return;

            JObject root;
            try { root = JObject.Parse(data); }
            catch { return; }
            if (root[ClipboardMarker] == null) return;

            Undo.RegisterCompleteObjectUndo(_asset, "Paste Nodes");

            // Pass 1: instantiate nodes, append to the asset, map old GUID → new GUID.
            var idMap = new Dictionary<string, string>();
            var pasted = new List<SkillNode>();
            foreach (JToken jt in root["nodes"] as JArray ?? new JArray())
            {
                if (jt is not JObject obj) continue;
                SkillNode node = SkillGraphSerializer.NodeFromClipboard(obj, out string originalId);
                if (node == null) continue;

                node.Position += new Vector2(30f, 30f);
                if (!string.IsNullOrEmpty(originalId))
                    idMap[originalId] = node.Guid;

                _asset.Nodes.Add(node);
                pasted.Add(node);
            }

            if (pasted.Count == 0) return;

            // Refresh the SerializedObject so inline-field binding sees the new elements.
            _assetSO?.Update();

            // Pass 2: build views (bind inline fields) and index them by new GUID.
            var viewByGuid = new Dictionary<string, SkillNodeView>();
            foreach (SkillNode node in pasted)
                viewByGuid[node.Guid] = AddNodeView(node);

            // Pass 3: recreate internal edges against the new GUIDs.
            foreach (JToken jt in root["edges"] as JArray ?? new JArray())
            {
                if (!SplitClipboardEdge((string)jt["from"], idMap, out string fromGuid, out string fromPort)) continue;
                if (!SplitClipboardEdge((string)jt["to"],   idMap, out string toGuid,   out string toPort))   continue;
                if (!viewByGuid.TryGetValue(fromGuid, out SkillNodeView fromView)) continue;
                if (!viewByGuid.TryGetValue(toGuid,   out SkillNodeView toView))   continue;
                if (!fromView.OutputPortsById.TryGetValue(fromPort, out Port outPort)) continue;
                if (!toView.InputPortsById.TryGetValue(toPort,      out Port inPort))  continue;

                AddElement(outPort.ConnectTo(inPort));
            }

            EditorUtility.SetDirty(_asset);

            // Select the freshly pasted nodes so the user can immediately drag them.
            ClearSelection();
            foreach (SkillNodeView view in viewByGuid.Values)
                AddToSelection(view);
        }

        // Splits "guid.port" and remaps the guid through the paste id map.
        private static bool SplitClipboardEdge(
            string spec, Dictionary<string, string> idMap, out string guid, out string port)
        {
            guid = port = null;
            if (spec == null) return false;
            int dot = spec.LastIndexOf('.');
            if (dot < 0) return false;
            port = spec[(dot + 1)..];
            return idMap.TryGetValue(spec[..dot], out guid);
        }

        // ── Helpers ───────────────────────────────────────────────────────────────

        public void Dispose()
        {
            if (_searchProvider != null)
                UnityEngine.Object.DestroyImmediate(_searchProvider);
        }
    }
}

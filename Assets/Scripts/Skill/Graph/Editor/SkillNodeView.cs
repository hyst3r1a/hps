using System.Collections.Generic;
using UnityEditor;
using UnityEditor.Experimental.GraphView;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace ARPG.Graph.Editor
{
    /// <summary>
    /// GraphView <see cref="Node"/> built from a contract <see cref="SkillNode"/>.
    /// It owns no runtime knowledge: it reads the node's <see cref="SkillNode.DefinePorts"/>
    /// to draw ports, tints its header by <see cref="NodeCategory"/>, and binds the
    /// node's serialized fields inline via a <see cref="PropertyField"/> bound to the
    /// matching element of the asset's <c>nodes</c> array. Each editor <see cref="Port"/>
    /// stores its contract <see cref="PortDescriptor.Id"/> in <c>userData</c> so the view
    /// can round-trip edges back to the asset.
    /// </summary>
    public sealed class SkillNodeView : Node
    {
        public readonly SkillNode Model;

        /// <summary>Contract port id → editor Port, for both directions.</summary>
        public readonly Dictionary<string, Port> InputPortsById = new();
        public readonly Dictionary<string, Port> OutputPortsById = new();

        private readonly IEdgeConnectorListener _edgeListener;

        public SkillNodeView(SkillNode model, IEdgeConnectorListener edgeListener = null)
        {
            Model         = model;
            _edgeListener = edgeListener;

            title = model.Title;
            ApplyHeaderTint(model);

            BuildPorts(model);

            // Position the visual node at the model's stored canvas position.
            SetPosition(new Rect(model.Position, Vector2.zero));

            RefreshExpandedState();
            RefreshPorts();
        }

        // ── Ports ────────────────────────────────────────────────────────────────

        private void BuildPorts(SkillNode model)
        {
            var descriptors = new List<PortDescriptor>();
            model.DefinePorts(descriptors);

            foreach (PortDescriptor d in descriptors)
            {
                Direction dir = d.Direction == PortDirection.Input ? Direction.Input : Direction.Output;
                Port.Capacity cap = d.AllowMultiple ? Port.Capacity.Multi : Port.Capacity.Single;

                Port port = CreatePort(dir, cap);
                port.portName = string.IsNullOrEmpty(d.DisplayName) ? d.Id : d.DisplayName;
                port.userData = d.Id;                 // contract id for save/load
                port.portColor = ColorFor(d.Type);

                if (d.Direction == PortDirection.Input)
                {
                    InputPortsById[d.Id] = port;
                    inputContainer.Add(port);
                }
                else
                {
                    OutputPortsById[d.Id] = port;
                    outputContainer.Add(port);
                }
            }
        }

        /// <summary>
        /// Builds a port wired to our custom <see cref="SkillEdgeConnectorListener"/> so
        /// that dragging an edge to empty canvas opens context-aware node creation.
        /// <c>InstantiatePort</c> can't take a listener, so we create the port directly
        /// and replace the default connector manipulator with ours.
        /// </summary>
        private Port CreatePort(Direction dir, Port.Capacity cap)
        {
            Port port = Port.Create<Edge>(Orientation.Horizontal, dir, cap, typeof(float));
            if (_edgeListener != null)
            {
                if (port.edgeConnector != null)
                    port.RemoveManipulator(port.edgeConnector);
                port.AddManipulator(new EdgeConnector<Edge>(_edgeListener));
            }
            return port;
        }

        /// <summary>The contract port id stored on an editor port.</summary>
        public static string PortId(Port port) => port?.userData as string;

        // ── Inline serialized fields ───────────────────────────────────────────────

        /// <summary>
        /// Binds the node's serialized fields into the node body. <paramref name="assetSO"/>
        /// is a live SerializedObject of the owning <see cref="SkillGraphAsset"/>;
        /// <paramref name="nodeIndex"/> is this node's index in the <c>nodes</c> array.
        /// </summary>
        public void BindInlineFields(SerializedObject assetSO, int nodeIndex)
        {
            extensionContainer.Clear();

            // Variable nodes render a blackboard dropdown instead of a raw id text field.
            if (Model is IVariableRefNode varNode)
            {
                BuildVariablePicker(varNode, assetSO?.targetObject as SkillGraphAsset);
                RefreshExpandedState();
                return;
            }

            SerializedProperty nodesArray = assetSO.FindProperty("nodes");
            if (nodesArray == null || nodeIndex < 0 || nodeIndex >= nodesArray.arraySize)
            {
                RefreshExpandedState();
                return;
            }

            SerializedProperty element = nodesArray.GetArrayElementAtIndex(nodeIndex);

            // Iterate the managed-reference element's direct children and draw each
            // (skips the hidden guid/position which carry [HideInInspector]).
            SerializedProperty iterator = element.Copy();
            SerializedProperty end = element.GetEndProperty();
            bool enter = true;
            while (iterator.NextVisible(enter) && !SerializedProperty.EqualContents(iterator, end))
            {
                enter = false;
                var field = new PropertyField(iterator.Copy());
                field.BindProperty(iterator.Copy());
                // Re-derive the header title when a field that affects it changes.
                field.RegisterValueChangeCallback(_ => RefreshTitle());
                extensionContainer.Add(field);
            }

            RefreshExpandedState();
        }

        public void RefreshTitle() => title = Model.Title;

        // Dropdown of the graph's blackboard variables for a Get/Set Variable node. Selecting one
        // caches its id/scope/type onto the node and reloads the view (the value port type may flip
        // Bool↔Float). Editing the variable set itself happens in the asset's Inspector.
        private void BuildVariablePicker(IVariableRefNode varNode, SkillGraphAsset asset)
        {
            var choices = new List<string> { "(none)" };
            var refs    = new List<SkillVariable> { null };
            if (asset?.Blackboard != null)
                foreach (SkillVariable v in asset.Blackboard)
                    if (v != null)
                    {
                        choices.Add($"{v.Name}  ·  {v.Scope}/{v.Type}");
                        refs.Add(v);
                    }

            int current = 0;
            for (int i = 1; i < refs.Count; i++)
                if (refs[i].Id == varNode.VariableId) { current = i; break; }

            var dropdown = new DropdownField("Variable", choices, current);
            dropdown.RegisterValueChangedCallback(_ =>
            {
                int idx = dropdown.index;
                SkillVariable chosen = idx >= 0 && idx < refs.Count ? refs[idx] : null;

                if (asset != null) Undo.RegisterCompleteObjectUndo(asset, "Set Variable Reference");
                varNode.BindVariable(chosen);
                if (asset != null) EditorUtility.SetDirty(asset);

                RefreshTitle();
                // Port type may have changed — rebuild the canvas next frame.
                SkillGraphView view = GetFirstAncestorOfType<SkillGraphView>();
                view?.schedule.Execute(() => view.Reload());
            });
            extensionContainer.Add(dropdown);

            if (current == 0 && !string.IsNullOrEmpty(varNode.VariableId))
                extensionContainer.Add(new Label("⚠ variable not in blackboard — re-pick")
                {
                    style = { color = new Color(0.92f, 0.62f, 0.22f), marginLeft = 4, marginTop = 2 }
                });
        }

        // ── Cosmetics ──────────────────────────────────────────────────────────────

        private void ApplyHeaderTint(SkillNode model)
        {
            Color c = SkillGraphColors.Category(model);
            titleContainer.style.backgroundColor = new Color(c.r, c.g, c.b, 0.55f);
        }

        private static Color ColorFor(PortType type) => type switch
        {
            PortType.Flow       => new Color(0.92f, 0.92f, 0.92f),
            PortType.Float      => new Color(0.45f, 0.85f, 0.55f),
            PortType.Int        => new Color(0.35f, 0.70f, 0.95f),
            PortType.Bool       => new Color(0.90f, 0.45f, 0.85f),
            PortType.Target     => new Color(0.95f, 0.65f, 0.25f),
            PortType.Projectile => new Color(0.25f, 0.75f, 0.85f),
            PortType.Pool       => new Color(0.85f, 0.40f, 0.70f),
            PortType.Spec       => new Color(0.95f, 0.80f, 0.30f),
            PortType.Var        => new Color(0.70f, 0.70f, 0.70f),
            _                   => Color.gray,
        };
    }
}

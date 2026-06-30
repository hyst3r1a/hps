using System;
using System.Collections.Generic;
using UnityEditor.Experimental.GraphView;
using UnityEngine;

namespace ARPG.Graph.Editor
{
    /// <summary>
    /// Edge-drag listener that powers context-aware node creation.
    ///
    /// Dropping an edge on a compatible port connects normally (this mirrors
    /// GraphView's built-in <c>DefaultEdgeConnectorListener.OnDrop</c>, which we must
    /// replicate because installing a custom listener replaces the default one).
    /// Dropping on empty canvas opens the node search filtered to the dragged port
    /// and auto-connects the chosen node — the behaviour the stock empty
    /// <c>OnDropOutsidePort</c> never provided.
    /// </summary>
    public sealed class SkillEdgeConnectorListener : IEdgeConnectorListener
    {
        // Called with (dragged port, screen-space mouse position) on drop-to-empty.
        private readonly Action<Port, Vector2> _onDropOutside;

        private GraphViewChange       _change;
        private readonly List<Edge>         _edgesToCreate = new();
        private readonly List<GraphElement> _edgesToDelete = new();

        public SkillEdgeConnectorListener(Action<Port, Vector2> onDropOutside)
        {
            _onDropOutside = onDropOutside;
            _change.edgesToCreate = _edgesToCreate;
        }

        public void OnDropOutsidePort(Edge edge, Vector2 position)
        {
            Port draggedPort = edge.output ?? edge.input;
            if (draggedPort == null) return;

            // position is panel/window-local; SearchWindow wants screen-space.
            _onDropOutside?.Invoke(draggedPort, GUIUtility.GUIToScreenPoint(position));
        }

        public void OnDrop(GraphView graphView, Edge edge)
        {
            _edgesToCreate.Clear();
            _edgesToCreate.Add(edge);

            // Bump any existing single-capacity connections the new edge would replace.
            _edgesToDelete.Clear();
            if (edge.input.capacity == Port.Capacity.Single)
                foreach (Edge connection in edge.input.connections)
                    if (connection != edge) _edgesToDelete.Add(connection);
            if (edge.output.capacity == Port.Capacity.Single)
                foreach (Edge connection in edge.output.connections)
                    if (connection != edge) _edgesToDelete.Add(connection);
            if (_edgesToDelete.Count > 0)
                graphView.DeleteElements(_edgesToDelete);

            List<Edge> edgesToCreate = _edgesToCreate;
            if (graphView.graphViewChanged != null)
                edgesToCreate = graphView.graphViewChanged(_change).edgesToCreate;

            foreach (Edge created in edgesToCreate)
            {
                graphView.AddElement(created);
                edge.input.Connect(created);
                edge.output.Connect(created);
            }
        }
    }
}

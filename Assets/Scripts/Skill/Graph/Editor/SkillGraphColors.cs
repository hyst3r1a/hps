using System;
using System.Reflection;
using UnityEngine;

namespace ARPG.Graph.Editor
{
    /// <summary>
    /// Category color palette for the graph editor, mirroring the legacy
    /// EffectPickerWindow accent colors so the two authoring surfaces feel
    /// consistent. Maps a node's <see cref="NodeCategory"/> (from
    /// <see cref="NodeInfoAttribute"/>) to a tint.
    /// </summary>
    public static class SkillGraphColors
    {
        public static Color Category(NodeCategory cat) => cat switch
        {
            NodeCategory.Event     => new Color(0.90f, 0.70f, 0.15f),
            NodeCategory.Effect    => new Color(0.85f, 0.25f, 0.25f),
            NodeCategory.Flow      => new Color(0.25f, 0.55f, 0.95f),
            NodeCategory.Predicate => new Color(0.65f, 0.25f, 0.90f),
            NodeCategory.Data      => new Color(0.25f, 0.80f, 0.50f),
            NodeCategory.Subgraph  => new Color(0.20f, 0.75f, 0.85f),
            _                      => new Color(0.50f, 0.50f, 0.55f),
        };

        public static NodeCategory CategoryOf(Type nodeType)
        {
            var attr = nodeType.GetCustomAttribute<NodeInfoAttribute>();
            return attr?.Category ?? NodeCategory.Data;
        }

        public static Color Category(SkillNode node) => Category(CategoryOf(node.GetType()));
    }
}

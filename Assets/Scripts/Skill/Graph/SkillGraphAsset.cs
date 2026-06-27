using System.Collections.Generic;
using UnityEngine;

namespace ARPG.Graph
{
    /// <summary>
    /// The authoring representation of a skill: a node graph the GraphView editor
    /// edits and the <c>SkillBaker</c> compiles into an immutable runtime program.
    /// This asset is plain serializable data — it never references the editor or
    /// the runtime VM, so either side can change independently. Skill metadata
    /// (Id, Cooldown, MaxCharges, Targeting) migrates here from the legacy
    /// <see cref="Skill"/> asset.
    /// </summary>
    [CreateAssetMenu(menuName = "ARPG/Skill Graph")]
    public sealed class SkillGraphAsset : ScriptableObject
    {
        [Header("Identity")]
        [SerializeField] private string id = "Skill";
        [SerializeField] private string displayName = "Skill";
        [SerializeField] private Sprite icon;

        [Header("Usage")]
        [SerializeField, Min(0f)] private float cooldown;
        [SerializeField, Min(1)] private int maxCharges = 1;
        [SerializeField] private SkillTargeting targeting = SkillTargeting.Forward;

        [Tooltip("Classification tags gear/passive modifiers match against (Projectile, Fire, Melee …).")]
        [SerializeField] private List<SkillTag> tags = new();

        [Header("Blackboard")]
        [Tooltip("Typed, named variables this skill's Get/Set Variable nodes reference by dropdown. " +
                 "Skill-scope persists across casts; Projectile-scope persists across one projectile's hooks.")]
        [SerializeField] private List<SkillVariable> blackboard = new();

        [Header("Graph")]
        [SerializeReference] private List<SkillNode> nodes = new();
        [SerializeField] private List<NodeEdge> edges = new();
        [SerializeField] private List<SubGraph> subGraphs = new();

        [Header("Baked (generated — do not edit by hand)")]
        [Tooltip("Pre-compiled program. Written by the editor 'Bake & Save' / Rebake. " +
                 "Loaded at runtime to skip baking. Null/empty falls back to runtime bake.")]
        [SerializeField] private BakedSkillProgram baked;

        public string Id => id;
        public string DisplayName => displayName;
        public Sprite Icon => icon;
        public float Cooldown => cooldown;
        public int MaxCharges => Mathf.Max(1, maxCharges);
        public SkillTargeting Targeting => targeting;
        public IReadOnlyList<SkillTag> Tags => tags;

        public List<SkillNode> Nodes => nodes;
        public List<NodeEdge> Edges => edges;
        public List<SubGraph> SubGraphs => subGraphs;
        public List<SkillVariable> Blackboard => blackboard;

        /// <summary>Finds a blackboard variable by its stable id, or null.</summary>
        public SkillVariable FindVariable(string variableId)
        {
            if (string.IsNullOrEmpty(variableId)) return null;
            for (int i = 0; i < blackboard.Count; i++)
                if (blackboard[i] != null && blackboard[i].Id == variableId)
                    return blackboard[i];
            return null;
        }

        /// <summary>The pre-baked program, or null/empty when this asset has never been baked.</summary>
        public BakedSkillProgram Baked => baked;

#if UNITY_EDITOR
        /// <summary>Editor-only: stores a freshly baked program. Used by the bake tooling.</summary>
        public void SetBaked(BakedSkillProgram value) => baked = value;
#endif

        public bool HasTag(SkillTag tag) => tags.Contains(tag);

        /// <summary>Finds a subgraph by its stable id, or null.</summary>
        public SubGraph FindSubGraph(string subGraphId)
        {
            for (int i = 0; i < subGraphs.Count; i++)
                if (subGraphs[i] != null && subGraphs[i].Id == subGraphId)
                    return subGraphs[i];
            return null;
        }
    }
}

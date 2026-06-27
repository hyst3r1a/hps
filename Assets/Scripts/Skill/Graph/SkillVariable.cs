using System;
using UnityEngine;

namespace ARPG.Graph
{
    /// <summary>Where a <see cref="SkillVariable"/>'s storage lives. Only Skill scope remains;
    /// per-projectile overrides are handled via Load Spec node ports.</summary>
    public enum VarScope { Skill }

    /// <summary>Authoring type of a <see cref="SkillVariable"/>. All scopes share a float backing store;
    /// the type only governs the node's value-port type and the read/write conversion.</summary>
    public enum VarType
    {
        Float,
        Int,
        Bool,
    }

    /// <summary>
    /// One entry in a <see cref="SkillGraphAsset"/>'s blackboard: a typed, named slot that
    /// Get/Set Variable nodes reference by stable <see cref="Id"/> (chosen from a dropdown, never
    /// typed) — so a rename can't desync a Get from its Set, and the type is declared once.
    /// </summary>
    [Serializable]
    public sealed class SkillVariable
    {
        [SerializeField, HideInInspector] private string id;
        [SerializeField] private string   name = "Variable";
        [SerializeField] private VarScope scope = VarScope.Skill;
        [SerializeField] private VarType  type = VarType.Float;
        [Tooltip("Initial value seeded when storage is first allocated (per entity).")]
        [SerializeField] private float    defaultValue = 0f;

        /// <summary>Stable identity, lazily assigned. Get/Set nodes store this, never the name.</summary>
        public string Id
        {
            get
            {
                if (string.IsNullOrEmpty(id)) id = Guid.NewGuid().ToString("N");
                return id;
            }
        }

        public string   Name         { get => name;         set => name = value; }
        public VarScope Scope        { get => scope;        set => scope = value; }
        public VarType  Type         { get => type;         set => type = value; }
        public float    DefaultValue { get => defaultValue; set => defaultValue = value; }
    }

    /// <summary>
    /// Implemented by Get/Set Variable nodes so the baker and editor can treat them uniformly.
    /// The node caches the referenced variable's scope/type (the baker reads them without the asset;
    /// <see cref="SkillNode.DefinePorts"/> types its value port from the cached <see cref="Type"/>).
    /// </summary>
    public interface IVariableRefNode
    {
        string   VariableId { get; }
        VarScope Scope      { get; }
        VarType  Type       { get; }

        /// <summary>Editor-only: caches the chosen variable's id/scope/type/name onto the node.</summary>
        void BindVariable(SkillVariable variable);
    }
}

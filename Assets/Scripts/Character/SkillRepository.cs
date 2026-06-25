using System.Collections.Generic;
using ARPG.Graph;
using UnityEngine;

namespace ARPG
{
    /// <summary>
    /// Holds the <see cref="SkillGraphAsset"/>s available to this character.
    /// <see cref="SkillUsage"/> bakes them at Awake and activates them by ID.
    /// </summary>
    public sealed class SkillRepository : MonoBehaviour
    {
        [SerializeField] private List<SkillGraphAsset> skills = new();

        public SkillGraphAsset Get(string id)
        {
            for (int i = 0; i < skills.Count; i++)
            {
                SkillGraphAsset a = skills[i];
                if (a != null && a.Id == id) return a;
            }
            return null;
        }

        public IReadOnlyList<SkillGraphAsset> All() => skills;
    }
}

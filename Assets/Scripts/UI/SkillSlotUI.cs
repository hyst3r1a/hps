using UnityEngine;
using UnityEngine.UI;

namespace ARPG
{
    /// <summary>
    /// Drives the CooldownFill radial image for a single skill slot.
    /// Assign SkillUsage, the skill's Id string, and the CooldownFill Image in the Inspector.
    /// </summary>
    public sealed class SkillSlotUI : MonoBehaviour
    {
        [SerializeField] private SkillUsage skillUsage;
        [SerializeField] private string skillId;
        [SerializeField] private Image cooldownFill;

        private void Start()
        {
            if (skillUsage == null)
                Debug.LogError($"[SkillSlotUI] '{name}': SkillUsage reference is null — re-assign it in the Inspector.", this);
            if (cooldownFill == null)
                Debug.LogError($"[SkillSlotUI] '{name}': CooldownFill Image is null — assign it in the Inspector.", this);
        }

        private void Update()
        {
            if (skillUsage == null || cooldownFill == null) return;
            cooldownFill.fillAmount = skillUsage.GetCooldownFraction(skillId);
        }
    }
}

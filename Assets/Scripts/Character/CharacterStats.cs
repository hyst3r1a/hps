using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Serialization;

namespace ARPG
{
    public sealed class CharacterStats : MonoBehaviour
    {
        [FormerlySerializedAs("<AttackSpeed>k__BackingField")]
        [SerializeField] private float baseAttackSpeed = 1f;

        [FormerlySerializedAs("<Damage>k__BackingField")]
        [SerializeField] private float baseDamage = 10f;

        [FormerlySerializedAs("<MaxHealth>k__BackingField")]
        [SerializeField] private float baseMaxHealth = 100f;

        [FormerlySerializedAs("<HealthRegen>k__BackingField")]
        [SerializeField] private float baseHealthRegen = 1f;

        [SerializeField] private float baseMoveSpeed = 6f;

        private readonly List<StatModifier> _modifiers = new();

        public float AttackSpeed => Compute(StatType.AttackSpeed, baseAttackSpeed);
        public float Damage => Compute(StatType.Damage, baseDamage);
        public float MaxHealth => Compute(StatType.MaxHealth, baseMaxHealth);
        public float HealthRegen => Compute(StatType.HealthRegen, baseHealthRegen);
        public float MoveSpeed => Compute(StatType.MoveSpeed, baseMoveSpeed);

        public void AddModifier(StatModifier modifier)
        {
            if (modifier != null)
                _modifiers.Add(modifier);
        }

        public void RemoveModifier(StatModifier modifier)
        {
            if (modifier != null)
                _modifiers.Remove(modifier);
        }

        /// <summary>
        /// Removes every modifier on <paramref name="stat"/> whose boxed-int
        /// <see cref="StatModifier.Source"/> equals <paramref name="sourceId"/>.
        /// Used by the graph VM to revert a skill-applied modifier by identity
        /// (the skill program hash) without holding the original reference.
        /// </summary>
        public void RemoveModifierBySource(StatType stat, int sourceId)
        {
            for (int i = _modifiers.Count - 1; i >= 0; i--)
            {
                StatModifier m = _modifiers[i];
                if (m.Stat == stat && m.Source is int s && s == sourceId)
                    _modifiers.RemoveAt(i);
            }
        }

        public float GetStat(StatType type)
        {
            return Compute(type, BaseValue(type));
        }

        private float BaseValue(StatType type)
        {
            switch (type)
            {
                case StatType.Damage: return baseDamage;
                case StatType.AttackSpeed: return baseAttackSpeed;
                case StatType.MaxHealth: return baseMaxHealth;
                case StatType.HealthRegen: return baseHealthRegen;
                case StatType.MoveSpeed: return baseMoveSpeed;
                default: return 0f;
            }
        }

        private float Compute(StatType type, float baseValue)
        {
            float flat = 0f;
            float mult = 1f;

            for (int i = 0; i < _modifiers.Count; i++)
            {
                StatModifier modifier = _modifiers[i];

                if (modifier.Stat != type)
                    continue;

                flat += modifier.Flat;
                mult *= modifier.Mult;
            }

            return (baseValue + flat) * mult;
        }
    }
}

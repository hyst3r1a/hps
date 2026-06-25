using UnityEngine;

namespace ARPG
{
    /// <summary>
    /// MonoView for an entity's health. Owns no simulation data — all scalar
    /// values live in <see cref="CombatWorld"/>'s native arrays and are written
    /// there by <c>Op_DealDamage</c> / <c>CombatWorld.Regen</c>.
    ///
    /// This component only:
    ///  • reads world scalars in LateUpdate to drive the health-bar UI
    ///  • receives <see cref="OnWorldDeath"/> from the world when HP hits zero
    /// </summary>
    [RequireComponent(typeof(CombatEntity))]
    public sealed class Health : MonoBehaviour
    {
        [SerializeField] private CharacterStats stats;
        [SerializeField] private UnityEngine.UI.Image healthBarFill;

        private CombatEntity _entity;

        // Read-only view of world data — no simulation state owned here.
        public float Current => _entity != null ? CombatWorld.CurrentHealth(_entity.Id) : 0f;
        public float Max     => _entity != null ? CombatWorld.MaxHealth    (_entity.Id) : 0f;
        public bool  IsDead  => _entity != null && CombatWorld.IsDead      (_entity.Id);

        private void Awake()
        {
            _entity = GetComponent<CombatEntity>();
            if (stats == null) stats = GetComponent<CharacterStats>();
        }

        private void Update()
        {
            if (_entity == null || stats == null || IsDead) return;
            CombatWorld.Regen(_entity.Id, stats.HealthRegen * Time.deltaTime);
        }

        private void LateUpdate()
        {
            if (healthBarFill == null || _entity == null) return;
            float max = Max;
            healthBarFill.fillAmount = max > 0f ? Mathf.Clamp01(Current / max) : 0f;
        }

        /// <summary>
        /// Called by <see cref="CombatWorld.TakeDamage"/> when HP reaches zero.
        /// Handles presentation only — never called from Burst.
        /// </summary>
        public void OnWorldDeath()
        {
            gameObject.SetActive(false);
        }
    }
}

using UnityEngine;

namespace ARPG
{
    /// <summary>
    /// Add this component to any GameObject that participates in combat (players,
    /// enemies, destructibles). On enable it registers the object's instance id
    /// with <see cref="CombatWorld"/>, caching <see cref="Health"/>,
    /// <see cref="CharacterStats"/>, and <see cref="StatusController"/> refs so
    /// hot-path skills can resolve them without <c>GetComponent</c>.
    ///
    /// On disable the slot's generation is bumped — any <see cref="EntityId"/>
    /// copies held by in-flight skills immediately fail <c>IsAlive</c> checks,
    /// preventing writes to a dead or recycled entity.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class CombatEntity : MonoBehaviour
    {
        [Tooltip("Classification flags projectiles match against (Enemy, Player, Ally, Volume …). " +
                 "A projectile only reacts to entities whose tags intersect its hit-mask.")]
        [SerializeField] private CombatTag tags = CombatTag.Enemy;

        public EntityId Id { get; private set; }
        public CombatTag Tags => tags;

        private void OnEnable()
        {
            Id = CombatWorld.Register(
                gameObject.GetInstanceID(),
                GetComponent<Health>(),
                GetComponent<CharacterStats>(),
                GetComponent<StatusController>(),
                tags);
        }

        private void OnDisable()
        {
            CombatWorld.Unregister(Id, gameObject.GetInstanceID());
            Id = EntityId.Invalid;
        }
    }
}

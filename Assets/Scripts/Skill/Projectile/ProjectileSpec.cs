using UnityEngine;

namespace ARPG.Graph
{
    /// <summary>
    /// Reusable definition of a projectile's <b>intrinsic</b> behavior — everything that
    /// belongs to the projectile itself rather than to the act of spawning it: which prefab,
    /// how fast it flies, how long it lives, how it pierces/bounces/chains/homes, and whether
    /// it auto-despawns on hit.
    ///
    /// A <see cref="SpawnProjectileNode"/> references a Spec (and a
    /// <see cref="CreateObjectPoolNode"/> builds its pool from one), so the same projectile can
    /// be reused across many skills and tuned in a single asset. The spawn node only decides the
    /// <em>volley</em> shape (count, formation, spread, spacing, burst, origin, target).
    /// </summary>
    [CreateAssetMenu(menuName = "ARPG/Projectile Spec", fileName = "ProjectileSpec")]
    public sealed class ProjectileSpec : ScriptableObject
    {
        [Header("Visual")]
        [Tooltip("The Projectile prefab instantiated (or pooled) for each shot.")]
        [SerializeField] private Projectile prefab;

        [Header("Flight")]
        [Min(0f)] [Tooltip("Units per second.")]
        [SerializeField] private float speed = 20f;
        [Min(0f)] [Tooltip("Seconds before the projectile expires on its own.")]
        [SerializeField] private float lifetime = 3f;
        [Min(0f)] [Tooltip("Degrees/second the projectile turns toward the nearest enemy. 0 = no homing.")]
        [SerializeField] private float homingStrength = 0f;

        [Header("On Hit")]
        [Tooltip("If true, the projectile expires automatically on hit. " +
                 "Uncheck to manage lifetime manually in the OnHit hook via the Despawn Projectile node " +
                 "(e.g. for graph-driven pierce counters).")]
        [SerializeField] private bool despawnOnHit = true;
        [Min(0)] [Tooltip("Extra enemies the projectile passes through before expiring.")]
        [SerializeField] private int pierceCount = 0;
        [Min(0)] [Tooltip("Times the projectile reflects off geometry before expiring.")]
        [SerializeField] private int bounceCount = 0;
        [Min(0)] [Tooltip("Times the projectile redirects toward a new nearby enemy after a hit.")]
        [SerializeField] private int chainCount = 0;
        [Min(0f)] [Tooltip("Search radius used when chaining to the next target.")]
        [SerializeField] private float chainRadius = 8f;

        public Projectile Prefab         => prefab;
        public float      Speed          => speed;
        public float      Lifetime       => lifetime;
        public float      HomingStrength => homingStrength;
        public bool       DespawnOnHit   => despawnOnHit;
        public int        PierceCount    => pierceCount;
        public int        BounceCount    => bounceCount;
        public int        ChainCount     => chainCount;
        public float      ChainRadius    => chainRadius;
    }
}

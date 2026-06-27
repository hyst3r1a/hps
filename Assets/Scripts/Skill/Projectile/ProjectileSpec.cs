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
        [Min(0f)] [Tooltip("Uniform scale applied at spawn. 1 = prefab's authored size.")]
        [SerializeField] private float scale = 1f;

        [Header("Flight")]
        [Min(0f)] [Tooltip("Units per second.")]
        [SerializeField] private float speed = 20f;
        [Min(0f)] [Tooltip("Seconds before the projectile expires on its own.")]
        [SerializeField] private float lifetime = 3f;
        [Min(0f)] [Tooltip("Degrees/second the projectile turns toward the nearest enemy. 0 = no homing.")]
        [SerializeField] private float homingStrength = 0f;

        [Header("Lifecycle thresholds (fire the matching hook once when crossed; 0 / -1 = disabled)")]
        [Tooltip("Fires On Time after this many seconds of flight.")]
        [SerializeField] private float timeThreshold = 0f;
        [Tooltip("Fires On Distance after this many units travelled.")]
        [SerializeField] private float distanceThreshold = 0f;
        [Tooltip("Fires On Max Distance and then expires after this many units travelled.")]
        [SerializeField] private float maxDistance = 0f;

        [Header("Targeting")]
        [Tooltip("Entity tags this projectile reacts to. Entities outside this mask are passed through " +
                 "with no hook. (None is treated as Everything for back-compat.)")]
        [SerializeField] private CombatTag hitMask = CombatTag.Enemy;
        [Tooltip("Subset of Hit Mask that blocks/despawns the projectile. Tags in Hit Mask but not here " +
                 "are passed through while still firing On Hit (e.g. a fire Volume). (None = Everything.)")]
        [SerializeField] private CombatTag solidMask = CombatTag.Enemy;

        [Header("On Hit")]
        [Tooltip("If true, the projectile expires automatically on a blocking hit. " +
                 "Uncheck to manage lifetime manually in the OnHit hook via the Despawn Projectile node " +
                 "(e.g. for graph-driven pierce counters).")]
        [SerializeField] private bool despawnOnHit = true;
        [Min(-1)] [Tooltip("Times the projectile reflects off geometry before expiring. 0 = none, -1 = infinite.")]
        [SerializeField] private int bounceCount = 0;

        public Projectile Prefab            => prefab;
        public CombatTag  HitMask           => hitMask;
        public CombatTag  SolidMask         => solidMask;
        public float      Scale             => scale;
        public float      Speed             => speed;
        public float      Lifetime          => lifetime;
        public float      HomingStrength    => homingStrength;
        public float      TimeThreshold     => timeThreshold;
        public float      DistanceThreshold => distanceThreshold;
        public float      MaxDistance       => maxDistance;
        public bool       DespawnOnHit      => despawnOnHit;
        public int        BounceCount       => bounceCount;
    }
}

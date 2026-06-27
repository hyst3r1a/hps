using System;
using System.Collections.Generic;
using ARPG.Graph;
using UnityEngine;

namespace ARPG
{
    /// <summary>
    /// A moving projectile. Supports two modes:
    ///
    /// • <b>Legacy (delegate) mode</b>: <see cref="Initialize"/> with
    ///   <c>onCreated/onTick/onCollision/onExpire</c> callbacks wired by
    ///   <see cref="SpawnProjectileEffect"/>. Keeps the existing composable-effect
    ///   path working throughout migration.
    ///
    /// • <b>Graph (binding) mode</b>: <see cref="Initialize"/> with a
    ///   <see cref="ProjectileBinding"/>. On hit/expire the projectile calls
    ///   <see cref="SkillGraphRunner.RunHook"/> which runs the matching hook entry
    ///   inside the projectile sub-program — zero closures, no per-event allocation.
    /// </summary>
    public sealed class Projectile : MonoBehaviour
    {
        public GameObject Source { get; private set; }
        public float      Damage { get; private set; }

        private float _speed;
        private float _lifetime;
        private float _age;

        // Legacy delegate callbacks (null when binding mode is active).
        private Action<Projectile>            _onCreated;
        private Action<Projectile>            _onTick;
        private Action<Projectile, GameObject> _onCollision;
        private Action<Projectile>            _onExpire;

        // Graph binding — allocated once in Awake, reset per spawn, deactivated on Expire.
        // Never null after Awake; check _binding.IsActive instead of null.
        private ProjectileBinding _binding;

        // Pool this projectile belongs to (null = destroy on expire, not pooled).
        private ProjectilePool _pool;

        // Optional entity to skip on collision (e.g. the enemy this projectile was spawned inside).
        private GameObject _ignoreEntity;

        // When false, the projectile does NOT auto-expire on hit — the graph manages lifetime
        // explicitly via the Despawn Projectile node.
        private bool _despawnOnHit = true;

        // Tag filtering: which entities the projectile reacts to, and which of those block it.
        // None is treated as Everything for back-compat with specs authored before tags existed.
        private CombatTag _hitMask   = CombatTag.Everything;
        private CombatTag _solidMask = CombatTag.Everything;

        private bool _initialized;
        private bool _expired;

        private Rigidbody _rb;
        private Vector3   _baseScale = Vector3.one; // prefab's authored localScale (scale multiplies this)

        // Behaviour flags.
        private int   _pierceRemaining;
        private int   _bounceRemaining;
        private int   _chainRemaining;
        private float _chainRadius;
        private float _homingStrength;

        // Lifecycle thresholds (binding mode). 0 / -1 = disabled; each fires its hook once.
        private float _timeThreshold;
        private float _distanceThreshold;
        private float _maxDistance;
        private float _distanceTraveled;
        private bool  _timeFired;
        private bool  _distanceFired;

        // Deduplication: roots already hit (pierce / chain).
        private readonly HashSet<Transform> _hitRoots = new();

        /// <summary>The graph binding for this projectile. Always non-null after Awake; check IsActive.</summary>
        public ARPG.Graph.ProjectileBinding Binding => _binding;

        private void Awake()
        {
            _rb = GetComponent<Rigidbody>();
            _baseScale = transform.localScale;
            _binding = new ARPG.Graph.ProjectileBinding();
        }

        // ------------------------------------------------------------------

        public void Initialize(
            GameObject source,
            float      damage,
            float      speed,
            float      lifetime,
            Action<Projectile>            onCreated    = null,
            Action<Projectile>            onTick       = null,
            Action<Projectile, GameObject> onCollision  = null,
            Action<Projectile>            onExpire     = null,
            int   pierceCount    = 0,
            int   bounceCount    = 0,
            int   chainCount     = 0,
            float chainRadius    = 8f,
            float homingStrength = 0f,
            ProjectilePool pool = null,
            GameObject ignoreEntity = null,
            bool despawnOnHit = true,
            float scale = 1f,
            float timeThreshold = 0f,
            float distanceThreshold = 0f,
            float maxDistance = 0f,
            CombatTag hitMask = CombatTag.Everything,
            CombatTag solidMask = CombatTag.Everything)
        {
            Source = source;
            Damage = damage;
            _speed    = speed;
            _lifetime = lifetime;
            transform.localScale = _baseScale * scale;

            _onCreated   = onCreated;
            _onTick      = onTick;
            _onCollision = onCollision;
            _onExpire    = onExpire;
            _pool         = pool;
            _ignoreEntity = ignoreEntity;
            _despawnOnHit = despawnOnHit;
            // None means "unset" (old specs) → treat as Everything so nothing silently stops hitting.
            _hitMask   = hitMask   == CombatTag.None ? CombatTag.Everything : hitMask;
            _solidMask = solidMask == CombatTag.None ? CombatTag.Everything : solidMask;

            // When spawning inside another entity's collider (e.g. SpawnOriginMode = HookSource),
            // the physics engine applies depenetration impulses before OnCollisionEnter can filter
            // them. Disable collision pairs outright so physics never sees the overlap.
            if (ignoreEntity != null)
            {
                Collider[] selfCols   = GetComponentsInChildren<Collider>();
                Collider[] ignoreCols = ignoreEntity.GetComponentsInChildren<Collider>();
                foreach (Collider a in selfCols)
                    foreach (Collider b in ignoreCols)
                        Physics.IgnoreCollision(a, b, true);
            }

            _pierceRemaining = pierceCount;
            _bounceRemaining = bounceCount;
            _chainRemaining  = chainCount;
            _chainRadius     = chainRadius;
            _homingStrength  = homingStrength;

            _timeThreshold     = timeThreshold;
            _distanceThreshold = distanceThreshold;
            _maxDistance       = maxDistance;
            _distanceTraveled  = 0f;
            _timeFired         = false;
            _distanceFired     = false;

            _hitRoots.Clear();
            _age          = 0f;
            _expired      = false;
            _initialized  = true;

            // Clear Rigidbody state so pooled re-use doesn't carry stale velocity/spin.
            if (_rb != null)
            {
                _rb.linearVelocity        = Vector3.zero;
                _rb.angularVelocity = Vector3.zero;
            }

            _onCreated?.Invoke(this);
        }

        // ------------------------------------------------------------------

        private void Update()
        {
            if (!_initialized || _expired) return;

            float dt = Time.deltaTime;

            if (_homingStrength > 0f) ApplyHoming(dt);

            float step = _speed * dt;
            transform.position += transform.forward * step;
            _age += dt;
            _distanceTraveled += step;

            _onTick?.Invoke(this);

            // Single-shot lifecycle hooks (binding mode only). Each fires once when crossed.
            if (_binding.IsActive)
            {
                if (!_timeFired && _timeThreshold > 0f && _age >= _timeThreshold)
                {
                    _timeFired = true;
                    _binding.Runner.RunHook(_binding, ProjectileHook.OnTimeTraveled, gameObject, this);
                    if (_expired) return;
                }
                if (!_distanceFired && _distanceThreshold > 0f && _distanceTraveled >= _distanceThreshold)
                {
                    _distanceFired = true;
                    _binding.Runner.RunHook(_binding, ProjectileHook.OnDistanceTraveled, gameObject, this);
                    if (_expired) return;
                }
                if (_maxDistance > 0f && _distanceTraveled >= _maxDistance)
                {
                    _binding.Runner.RunHook(_binding, ProjectileHook.OnMaxDistanceReached, gameObject, this);
                    Expire();
                    return;
                }
            }

            if (_age >= _lifetime) Expire();
        }

        /// <summary>Sets flight speed at runtime (e.g. from a Set Projectile Speed node in a hook).</summary>
        public void SetSpeed(float speed) => _speed = Mathf.Max(0f, speed);

        /// <summary>Sets scale at runtime as a multiplier of the prefab's authored size
        /// (e.g. from a Set Projectile Scale node in a hook).</summary>
        public void SetScale(float scale) => transform.localScale = _baseScale * Mathf.Max(0f, scale);

        // Solid collisions (walls, non-trigger combat colliders). Carries a contact normal for bounce.
        private void OnCollisionEnter(Collision hit)
        {
            if (!_initialized || _expired) return;
            Vector3 normal = hit.contactCount > 0 ? hit.GetContact(0).normal : Vector3.zero;
            HandleContact(hit.transform.root, hit.gameObject, normal, hasNormal: true);
        }

        // Trigger volumes (e.g. a fire field the projectile passes through). No contact normal.
        private void OnTriggerEnter(Collider other)
        {
            if (!_initialized || _expired) return;
            HandleContact(other.transform.root, other.gameObject, Vector3.zero, hasNormal: false);
        }

        // Shared hit resolution. Walls fire OnHitWall + bounce/expire; combat entities are filtered
        // by tag mask before firing OnHit, and only despawn the projectile when in the solid mask.
        private void HandleContact(Transform hitRoot, GameObject hitObj, Vector3 normal, bool hasNormal)
        {
            if (Source != null && hitRoot == Source.transform.root) return;
            if (_ignoreEntity != null && hitRoot == _ignoreEntity.transform.root) return;

            Health worldHealth = CombatWorld.ResolveHealthView(hitRoot.gameObject.GetInstanceID());
            if (worldHealth == null)
            {
                // A non-combat TRIGGER (detection zone, pickup, etc.) is not a wall — ignore it,
                // otherwise every trigger volume in the scene would kill the projectile.
                if (!hasNormal) return;

                // Solid non-combat geometry = wall: let the graph react (impact, ricochet FX).
                if (_binding.IsActive)
                    _binding.Runner.RunHook(_binding, ProjectileHook.OnHitWall, hitRoot.gameObject, this);
                if (_expired) return;

                // Bounce: 0 = none, N = N reflects, -1 = infinite. Needs a contact normal.
                if (_bounceRemaining != 0 && hasNormal)
                {
                    if (_bounceRemaining > 0) _bounceRemaining--;
                    Vector3 reflected = Vector3.Reflect(transform.forward, normal);
                    reflected.y = 0f;
                    if (reflected.sqrMagnitude > 0.001f)
                        transform.rotation = Quaternion.LookRotation(reflected.normalized, Vector3.up);
                }
                else
                {
                    Expire();
                }
                return;
            }

            // Tag filter: ignore entities outside the hit mask (pass straight through, no hook).
            CombatTag tags = CombatWorld.GetTags(hitRoot.gameObject.GetInstanceID());
            if ((tags & _hitMask) == 0) return;

            if (_hitRoots.Contains(hitRoot)) return;
            _hitRoots.Add(hitRoot);

            if (_binding.IsActive)
            {
                _binding.Runner.RunHook(_binding, ProjectileHook.OnHit, worldHealth.gameObject, this);
                if (_expired) return;
                if (!_despawnOnHit) return; // graph manages lifetime via Despawn Projectile node
            }
            else
            {
                _onCollision?.Invoke(this, hitObj);
                if (_chainRemaining > 0 && TryChain()) return;
                if (_pierceRemaining > 0) { _pierceRemaining--; return; }
            }

            // Only blocking tags despawn the projectile; pass-through tags (e.g. Volume) keep it flying.
            if ((tags & _solidMask) == 0) return;

            Expire();
        }

        private bool TryChain()
        {
            Collider[] nearby = Physics.OverlapSphere(transform.position, _chainRadius);
            Transform  best   = null;
            float      bestDist = float.MaxValue;

            foreach (Collider col in nearby)
            {
                Transform root = col.transform.root;
                if (_hitRoots.Contains(root)) continue;
                if (Source != null && root == Source.transform.root) continue;
                if (CombatWorld.ResolveHealthView(root.gameObject.GetInstanceID()) == null) continue;

                float dist = (col.transform.position - transform.position).sqrMagnitude;
                if (dist < bestDist) { bestDist = dist; best = root; }
            }

            if (best == null) return false;

            _chainRemaining--;
            Vector3 dir = (best.position - transform.position);
            dir.y = 0f;
            if (dir.sqrMagnitude > 0.001f)
                transform.rotation = Quaternion.LookRotation(dir.normalized, Vector3.up);
            return true;
        }

        private void ApplyHoming(float dt)
        {
            Collider[] nearby = Physics.OverlapSphere(transform.position, 20f);
            Transform  best   = null;
            float      bestDist = float.MaxValue;
            Transform  ignoreRoot = _ignoreEntity != null ? _ignoreEntity.transform.root : null;

            foreach (Collider col in nearby)
            {
                Transform root = col.transform.root;
                if (_hitRoots.Contains(root)) continue;
                if (Source != null && root == Source.transform.root) continue;
                if (ignoreRoot != null && root == ignoreRoot) continue;
                if (CombatWorld.ResolveHealthView(root.gameObject.GetInstanceID()) == null) continue;

                float dist = (col.transform.position - transform.position).sqrMagnitude;
                if (dist < bestDist) { bestDist = dist; best = root; }
            }

            if (best == null) return;

            Vector3 toTarget = (best.position - transform.position);
            toTarget.y = 0f;
            if (toTarget.sqrMagnitude < 0.001f) return;

            Quaternion targetRot = Quaternion.LookRotation(toTarget.normalized, Vector3.up);
            transform.rotation = Quaternion.RotateTowards(transform.rotation, targetRot, _homingStrength * dt);
        }

        public void Expire()
        {
            if (_expired) return;
            _expired = true;

            if (_binding.IsActive)
                _binding.Runner.RunHook(_binding, ProjectileHook.OnMiss, null);
            else
                _onExpire?.Invoke(this);

            // Re-enable collision pairs that were suppressed for the ignore entity so pooled
            // re-use doesn't carry stale Physics.IgnoreCollision state into the next spawn.
            if (_ignoreEntity != null)
            {
                Collider[] selfCols   = GetComponentsInChildren<Collider>();
                Collider[] ignoreCols = _ignoreEntity.GetComponentsInChildren<Collider>();
                foreach (Collider a in selfCols)
                    foreach (Collider b in ignoreCols)
                        if (a != null && b != null)
                            Physics.IgnoreCollision(a, b, false);
            }

            // Release binding references before returning to pool so nothing is retained.
            _binding.Deactivate();

            if (_pool != null)
                _pool.Return(this);
            else
                Destroy(gameObject);
        }
    }
}

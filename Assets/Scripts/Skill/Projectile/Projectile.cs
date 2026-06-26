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

        // Graph binding (null when delegate mode is active).
        private ProjectileBinding _binding;

        // Pool this projectile belongs to (null = destroy on expire, not pooled).
        private ProjectilePool _pool;

        // Optional entity to skip on collision (e.g. the enemy this projectile was spawned inside).
        private GameObject _ignoreEntity;

        // When false, the projectile does NOT auto-expire on hit — the graph manages lifetime
        // explicitly via the Despawn Projectile node.
        private bool _despawnOnHit = true;

        private bool _initialized;
        private bool _expired;

        private Rigidbody _rb;

        // Behaviour flags.
        private int   _pierceRemaining;
        private int   _bounceRemaining;
        private int   _chainRemaining;
        private float _chainRadius;
        private float _homingStrength;

        // Deduplication: roots already hit (pierce / chain).
        private readonly HashSet<Transform> _hitRoots = new();

        private void Awake() => _rb = GetComponent<Rigidbody>();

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
            ProjectileBinding binding = null,
            ProjectilePool pool = null,
            GameObject ignoreEntity = null,
            bool despawnOnHit = true)
        {
            Source = source;
            Damage = damage;
            _speed    = speed;
            _lifetime = lifetime;

            _onCreated   = onCreated;
            _onTick      = onTick;
            _onCollision = onCollision;
            _onExpire    = onExpire;
            _binding      = binding;
            _pool         = pool;
            _ignoreEntity = ignoreEntity;
            _despawnOnHit = despawnOnHit;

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

            transform.position += transform.forward * _speed * dt;
            _age += dt;

            _onTick?.Invoke(this);

            if (_age >= _lifetime) Expire();
        }

        private void OnCollisionEnter(Collision hit)
        {
            if (!_initialized || _expired) return;

            Transform hitRoot = hit.transform.root;

            if (Source != null && hitRoot == Source.transform.root) return;
            if (_ignoreEntity != null && hitRoot == _ignoreEntity.transform.root) return;

            Health worldHealth = CombatWorld.ResolveHealthView(hitRoot.gameObject.GetInstanceID());
            if (worldHealth == null)
            {
#if UNITY_EDITOR || DEVELOPMENT_BUILD
                Debug.LogWarning($"[Projectile] Hit '{hitRoot.name}' has no CombatEntity — skipping.", hitRoot);
#endif
                if (_bounceRemaining > 0)
                {
                    _bounceRemaining--;
                    Vector3 reflected = Vector3.Reflect(transform.forward, hit.contacts[0].normal);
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

            if (_hitRoots.Contains(hitRoot)) return;
            _hitRoots.Add(hitRoot);

            if (_binding != null)
            {
                _binding.Runner.RunHook(_binding, ProjectileHook.OnHit, worldHealth.gameObject, this);
                if (!_despawnOnHit) return; // graph manages lifetime via Despawn Projectile node
            }
            else
            {
                _onCollision?.Invoke(this, hit.gameObject);
                if (_chainRemaining > 0 && TryChain()) return;
                if (_pierceRemaining > 0) { _pierceRemaining--; return; }
            }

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

            if (_binding != null)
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

            if (_pool != null)
                _pool.Return(this);
            else
                Destroy(gameObject);
        }
    }
}

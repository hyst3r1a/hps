using System.Collections.Generic;
using UnityEngine;

namespace ARPG.Graph
{
    public enum PoolType
    {
        Projectile,
    }

    /// <summary>
    /// A typed object pool for <see cref="Projectile"/>s. Pre-instantiates
    /// <c>initialCapacity</c> inactive projectiles under <c>holder</c> at construction
    /// time, then vends them via <see cref="Get"/> and recycles via <see cref="Return"/>.
    /// When exhausted, grows by <c>growStep</c> instances instead of instantiating one.
    /// </summary>
    public sealed class ProjectilePool
    {
        public readonly PoolType Type;

        /// <summary>
        /// The spec this pool's projectiles were built from. <see cref="SpawnProjectileFromPoolNode"/>
        /// reads flight/hit behavior from here so the pooled instances behave identically to the
        /// spec's prefab — prefab and Spec can never desync.
        /// </summary>
        public readonly ProjectileSpec Spec;

        private readonly Projectile        _prefab;
        private readonly Stack<Projectile> _free = new();
        private readonly Transform         _holder;
        private readonly int               _growStep;

        public ProjectilePool(Projectile prefab, int initialCapacity, int growStep, Transform holder, ProjectileSpec spec = null, PoolType type = PoolType.Projectile)
        {
            _prefab   = prefab;
            _holder   = holder;
            _growStep = Mathf.Max(1, growStep);
            Spec      = spec;
            Type      = type;

            for (int i = 0; i < initialCapacity; i++)
            {
                Projectile p = Object.Instantiate(prefab, holder);
                p.gameObject.SetActive(false);
                _free.Push(p);
            }
        }

        public Projectile Get(Vector3 position, Quaternion rotation)
        {
            if (_free.Count == 0) Grow();

            Projectile p = _free.Pop();
            p.transform.SetParent(null);   // detach from pool holder so player movement doesn't carry it
            p.transform.SetPositionAndRotation(position, rotation);
            p.gameObject.SetActive(true);
            return p;
        }

        public void Return(Projectile projectile)
        {
            projectile.gameObject.SetActive(false);
            if (_holder != null)
                projectile.transform.SetParent(_holder, worldPositionStays: false);
            _free.Push(projectile);
        }

        private void Grow()
        {
            for (int i = 0; i < _growStep; i++)
            {
                Projectile p = Object.Instantiate(_prefab, _holder);
                p.gameObject.SetActive(false);
                _free.Push(p);
            }
        }
    }
}

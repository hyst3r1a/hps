using System.Collections.Generic;
using ARPG.Graph;
using UnityEngine;

namespace ARPG
{
    /// <summary>
    /// Mutable per-activation state threaded through the skill VM.
    /// Stable fields (User, Origin, Direction, Stats) are set once at activation;
    /// transient fields (Target, Projectile, Damage) are overwritten per hook frame.
    /// </summary>
    public sealed class SkillContext
    {
        // --- Stable for the lifetime of the activation ---
        public GameObject User;
        public CharacterStats Stats;
        public StatusController Statuses;   // MANAGED: view boundary (may be null)
        public Transform Origin;
        public Vector3 Direction;

        // --- Transient, set as triggers fire ---
        public GameObject Target;
        /// <summary>
        /// The entity that triggered the current hook (e.g. the enemy hit by a projectile).
        /// Set once when the hook fires; never overwritten by targeting nodes.
        /// Use <see cref="SpawnOriginMode.HookSource"/> on a SpawnProjectile node to spawn from this position.
        /// </summary>
        public GameObject HookSource;
        /// <summary>
        /// The binding of the projectile that triggered this hook. Set once when the hook fires.
        /// Use GetProjectileVariable/SetProjectileVariable nodes to read/write PersistentF on this binding.
        /// </summary>
        public ProjectileBinding HookBinding;
        /// <summary>
        /// Resolved entity handle for <see cref="Target"/>. Set alongside Target via
        /// <see cref="SetTarget"/> so the executor can do array lookups without a
        /// per-op <c>GetComponent</c>. May be <see cref="EntityId.Invalid"/> when the
        /// target is not a registered <see cref="CombatEntity"/>.
        /// </summary>
        public EntityId TargetId;
        public Projectile Projectile;
        public float Damage;

        /// <summary>
        /// Optional spawn-aim override set by a targeting node (e.g. Target Nearest).
        /// When <see cref="HasAim"/> is true, projectile spawns fire along
        /// <see cref="AimDirection"/> instead of <see cref="Direction"/>. Scoped to the
        /// current activation/hook flow, since each activation builds a fresh context.
        /// </summary>
        public Vector3 AimDirection;
        public bool HasAim;

        /// <summary>Sets the spawn-aim override toward a computed direction.</summary>
        public void SetAim(Vector3 dir)
        {
            dir.y = 0f;
            if (dir.sqrMagnitude < 0.0001f) return;
            AimDirection = dir.normalized;
            HasAim = true;
        }

        /// <summary>
        /// Sets <see cref="Target"/> and resolves <see cref="TargetId"/> from
        /// <see cref="CombatWorld"/> in one call. Prefer this over assigning Target
        /// directly when the hit object may be a <see cref="CombatEntity"/>.
        /// </summary>
        public void SetTarget(GameObject target)
        {
            Target   = target;
            TargetId = target != null
                ? CombatWorld.Resolve(target.GetInstanceID())
                : EntityId.Invalid;
        }

        /// <summary>Targets accumulated by a producer effect (e.g. a melee swing).</summary>
        public readonly List<GameObject> HitTargets = new();

        private Dictionary<object, object> _state;

        /// <summary>Stash per-activation state for an effect (key it by the effect instance).</summary>
        public void SetState(object key, object value)
        {
            _state ??= new Dictionary<object, object>();
            _state[key] = value;
        }

        public T GetState<T>(object key)
        {
            if (_state != null && _state.TryGetValue(key, out object value) && value is T typed)
                return typed;

            return default;
        }

        public void ClearState(object key)
        {
            _state?.Remove(key);
        }
    }
}

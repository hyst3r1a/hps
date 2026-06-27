using ARPG.Graph;
using UnityEngine;

namespace ARPG
{
    /// <summary>
    /// Mutable per-activation state threaded through the skill VM. Value type so
    /// hook frames are built by struct copy — no heap allocation per hook fire.
    ///
    /// Stable fields (User, Origin, Direction, Stats) are set once at activation;
    /// transient fields (Target, Projectile, Damage) are overwritten per hook frame.
    /// </summary>
    public struct SkillContext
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
        /// </summary>
        public GameObject HookSource;
        /// <summary>
        /// The binding of the projectile that triggered this hook. Set once when the hook fires.
        /// </summary>
        public ProjectileBinding HookBinding;
        /// <summary>
        /// Resolved entity handle for <see cref="Target"/>. Set alongside Target via
        /// <see cref="SetTarget"/> so the executor can do array lookups without a per-op GetComponent.
        /// </summary>
        public EntityId TargetId;
        public Projectile Projectile;
        public float Damage;

        /// <summary>
        /// Optional spawn-aim override set by a targeting node (e.g. Target Nearest).
        /// When <see cref="HasAim"/> is true, projectile spawns fire along <see cref="AimDirection"/>.
        /// </summary>
        public Vector3 AimDirection;
        public bool HasAim;

        public void SetAim(Vector3 dir)
        {
            dir.y = 0f;
            if (dir.sqrMagnitude < 0.0001f) return;
            AimDirection = dir.normalized;
            HasAim = true;
        }

        /// <summary>
        /// Sets <see cref="Target"/> and resolves <see cref="TargetId"/> from
        /// <see cref="CombatWorld"/> in one call.
        /// </summary>
        public void SetTarget(GameObject target)
        {
            Target   = target;
            TargetId = target != null
                ? CombatWorld.Resolve(target.GetInstanceID())
                : EntityId.Invalid;
        }
    }
}

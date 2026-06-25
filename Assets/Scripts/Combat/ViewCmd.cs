using UnityEngine;

namespace ARPG
{
    /// <summary>
    /// A deferred presentation command. Dispatched to MonoViews by
    /// <see cref="SkillCommandBuffer.Flush"/> after all <see cref="SimCmd"/>s
    /// have been applied. Managed — may carry Object refs, strings, prefabs.
    /// Never read from Burst.
    ///
    /// Extend with new <see cref="ViewCmdType"/> values and payload fields as
    /// presentation needs grow (animation triggers, VFX spawns, SFX requests, etc.).
    /// </summary>
    public sealed class ViewCmd
    {
        public ViewCmdType Type;

        // ── Common ────────────────────────────────────────────────────────────
        /// <summary>Entity that issued the command (caster / projectile owner).</summary>
        public EntityId Source;

        // ── Die ───────────────────────────────────────────────────────────────
        // No extra payload — the MonoView calls gameObject.SetActive(false).

        // ── PlayAnimation ─────────────────────────────────────────────────────
        public string AnimTrigger;
        public bool   IsBool;
        public bool   BoolValue;

        // ── SpawnVfx ──────────────────────────────────────────────────────────
        public GameObject VfxPrefab;
        public Vector3    VfxPosition;
        public Quaternion VfxRotation;
        public bool       AttachToUser;
        public float      Lifetime;

        // ── ForceMove ─────────────────────────────────────────────────────────
        public Vector3 MoveDirection;
        public float   MoveSpeed;
        public float   MoveDuration;

        // ── Factories ─────────────────────────────────────────────────────────

        public static ViewCmd Die(EntityId source) => new ViewCmd
        {
            Type   = ViewCmdType.Die,
            Source = source,
        };

        public static ViewCmd Animate(EntityId source, string trigger, bool isBool = false, bool boolValue = true) => new ViewCmd
        {
            Type        = ViewCmdType.PlayAnimation,
            Source      = source,
            AnimTrigger = trigger,
            IsBool      = isBool,
            BoolValue   = boolValue,
        };

        public static ViewCmd SpawnVfx(EntityId source, GameObject prefab, Vector3 pos, Quaternion rot,
            bool attachToUser = false, float lifetime = 0f) => new ViewCmd
        {
            Type         = ViewCmdType.SpawnVfx,
            Source       = source,
            VfxPrefab    = prefab,
            VfxPosition  = pos,
            VfxRotation  = rot,
            AttachToUser = attachToUser,
            Lifetime     = lifetime,
        };

        public static ViewCmd ForceMove(EntityId source, Vector3 dir, float speed, float duration) => new ViewCmd
        {
            Type          = ViewCmdType.ForceMoveStart,
            Source        = source,
            MoveDirection = dir,
            MoveSpeed     = speed,
            MoveDuration  = duration,
        };

        public static ViewCmd ForceMoveStop(EntityId source) => new ViewCmd
        {
            Type   = ViewCmdType.ForceMoveStop,
            Source = source,
        };
    }

    public enum ViewCmdType
    {
        Die,
        PlayAnimation,
        SpawnVfx,
        ForceMoveStart,
        ForceMoveStop,
    }
}

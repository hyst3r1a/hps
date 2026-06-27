using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;

namespace ARPG
{
    /// <summary>
    /// Global combat simulation state.
    ///
    /// <b>Two-layer design:</b>
    ///
    ///   • <b>Native scalar arrays</b> (<see cref="NativeArray{T}"/>) hold all
    ///     blittable combat values — current/max health, base stats, isDead flag.
    ///     These are readable and writable from Burst jobs in P4 with zero managed
    ///     traffic. The VM's <c>Op_DealDamage</c> and stat-read ops target these
    ///     directly without calling any MonoBehaviour method.
    ///
    ///   • <b>Managed view refs</b> (<c>Health[]</c>, <c>CharacterStats[]</c>,
    ///     <c>StatusController[]</c>) are the MonoView boundary kept for P3
    ///     ViewCmd dispatch. They are never touched by Burst.
    ///
    /// The lookup key — <c>gameObject.GetInstanceID()</c> → <see cref="EntityId"/> —
    /// lives in a <see cref="NativeParallelHashMap{TKey,TValue}"/>: lock-free reads
    /// from any thread, Burst-transparent in P4.
    /// </summary>
    public static class CombatWorld
    {
        private const int MaxEntities = 512;

        // ── Lookup ────────────────────────────────────────────────────────────────
        // Instance ID → entity handle. Lock-free concurrent reads; single-writer (main thread).
        private static NativeParallelHashMap<int, EntityId> s_instanceToEntity;

        // Per-slot generation counters (managed uint[] is fine — only touched on
        // register/unregister, never in a hot loop or Burst job).
        private static readonly uint[] s_gens = new uint[MaxEntities];

        // ── Native scalar data ────────────────────────────────────────────────────
        // All values Burst jobs will read or write. Index == EntityId.Index.
        private static NativeArray<float> s_currentHealth;
        private static NativeArray<float> s_maxHealth;
        private static NativeArray<float> s_baseDamage;
        private static NativeArray<float> s_attackSpeed;
        private static NativeArray<float> s_healthRegen;
        private static NativeArray<float> s_moveSpeed;
        private static NativeArray<bool>  s_isDead;

        // ── Managed view refs ─────────────────────────────────────────────────────
        // MonoView boundary — receive ViewCmds in P3, never accessed from Burst.
        private static readonly Health[]           s_healthViews   = new Health[MaxEntities];
        private static readonly CharacterStats[]   s_statsViews    = new CharacterStats[MaxEntities];
        private static readonly StatusController[] s_statusViews   = new StatusController[MaxEntities];

        // Classification flags (main-thread only — read by projectile hit filtering).
        private static readonly CombatTag[]        s_tags          = new CombatTag[MaxEntities];

        // ── Index allocator ───────────────────────────────────────────────────────
        private static readonly System.Collections.Generic.Stack<int> s_freeIndices = new();
        private static int s_nextIndex = 1;   // 0 reserved = invalid

        // ── Init / shutdown ───────────────────────────────────────────────────────

        static CombatWorld()
        {
            s_instanceToEntity = new NativeParallelHashMap<int, EntityId>(64, Allocator.Persistent);
            s_currentHealth    = new NativeArray<float>(MaxEntities, Allocator.Persistent);
            s_maxHealth        = new NativeArray<float>(MaxEntities, Allocator.Persistent);
            s_baseDamage       = new NativeArray<float>(MaxEntities, Allocator.Persistent);
            s_attackSpeed      = new NativeArray<float>(MaxEntities, Allocator.Persistent);
            s_healthRegen      = new NativeArray<float>(MaxEntities, Allocator.Persistent);
            s_moveSpeed        = new NativeArray<float>(MaxEntities, Allocator.Persistent);
            s_isDead           = new NativeArray<bool> (MaxEntities, Allocator.Persistent);
            RegisterShutdown();
        }

        private static void RegisterShutdown()
        {
#if UNITY_EDITOR
            UnityEditor.EditorApplication.quitting += Dispose;
            // Free the Persistent native containers before a domain reload (entering play mode,
            // script recompile). Without this the old domain's allocations leak and their GC handles
            // become "from a previous domain". The static ctor re-allocates fresh in the new domain.
            UnityEditor.AssemblyReloadEvents.beforeAssemblyReload += Dispose;
            UnityEditor.EditorApplication.playModeStateChanged += state =>
            {
                if (state == UnityEditor.PlayModeStateChange.EnteredEditMode) Reset();
            };
#else
            Application.quitting += Dispose;
#endif
        }

        private static void Dispose()
        {
            if (s_instanceToEntity.IsCreated) s_instanceToEntity.Dispose();
            if (s_currentHealth.IsCreated)    s_currentHealth.Dispose();
            if (s_maxHealth.IsCreated)        s_maxHealth.Dispose();
            if (s_baseDamage.IsCreated)       s_baseDamage.Dispose();
            if (s_attackSpeed.IsCreated)      s_attackSpeed.Dispose();
            if (s_healthRegen.IsCreated)      s_healthRegen.Dispose();
            if (s_moveSpeed.IsCreated)        s_moveSpeed.Dispose();
            if (s_isDead.IsCreated)           s_isDead.Dispose();
        }

        private static void Reset()
        {
            if (s_instanceToEntity.IsCreated) s_instanceToEntity.Clear();
            // NativeArray has no Clear() — fill with default.
            if (s_currentHealth.IsCreated) Fill(s_currentHealth, 0f);
            if (s_maxHealth.IsCreated)     Fill(s_maxHealth,     0f);
            if (s_baseDamage.IsCreated)    Fill(s_baseDamage,    0f);
            if (s_attackSpeed.IsCreated)   Fill(s_attackSpeed,   0f);
            if (s_healthRegen.IsCreated)   Fill(s_healthRegen,   0f);
            if (s_moveSpeed.IsCreated)     Fill(s_moveSpeed,     0f);
            if (s_isDead.IsCreated)        Fill(s_isDead,        false);
            System.Array.Clear(s_gens,       0, MaxEntities);
            System.Array.Clear(s_healthViews, 0, MaxEntities);
            System.Array.Clear(s_statsViews,  0, MaxEntities);
            System.Array.Clear(s_statusViews, 0, MaxEntities);
            System.Array.Clear(s_tags,        0, MaxEntities);
            s_freeIndices.Clear();
            s_nextIndex  = 1;
        }

        private static void Fill<T>(NativeArray<T> arr, T val) where T : struct
        {
            for (int i = 0; i < arr.Length; i++) arr[i] = val;
        }

        // ── Registration ──────────────────────────────────────────────────────────

        /// <summary>
        /// Called by <see cref="CombatEntity.OnEnable"/>. Snapshots the entity's
        /// current stat values into the native arrays so Burst jobs can read them
        /// without touching the managed <see cref="CharacterStats"/> component.
        /// </summary>
        public static EntityId Register(
            int instanceId,
            Health health,
            CharacterStats stats,
            StatusController statuses,
            CombatTag tags = CombatTag.None)
        {
            if (!s_freeIndices.TryPop(out int idx))
            {
                if (s_nextIndex >= MaxEntities)
                {
                    Debug.LogError("[CombatWorld] Entity cap exceeded — increase MaxEntities.");
                    return EntityId.Invalid;
                }
                idx = s_nextIndex++;
            }

            s_gens[idx]++;
            var id = new EntityId(idx, s_gens[idx]);

            // Snapshot scalar data from managed components into native arrays.
            float maxHp = stats != null ? stats.MaxHealth : 0f;
            s_maxHealth    [idx] = maxHp;
            s_currentHealth[idx] = maxHp;   // entities (re-)register at full health
            s_baseDamage   [idx] = stats != null ? stats.Damage      : 0f;
            s_attackSpeed  [idx] = stats != null ? stats.AttackSpeed : 0f;
            s_healthRegen  [idx] = stats != null ? stats.HealthRegen : 0f;
            s_moveSpeed    [idx] = stats != null ? stats.MoveSpeed   : 0f;
            s_isDead       [idx] = false;

            // Cache managed view refs for P3 MonoView / main-thread use.
            s_healthViews [idx] = health;
            s_statsViews  [idx] = stats;
            s_statusViews [idx] = statuses;
            s_tags        [idx] = tags;

            s_instanceToEntity[instanceId] = id;
            return id;
        }

        /// <summary>
        /// Called by <see cref="CombatEntity.OnDisable"/>. Bumps generation to
        /// invalidate all outstanding <see cref="EntityId"/> copies.
        /// </summary>
        public static void Unregister(EntityId id, int instanceId)
        {
            if (!IsAlive(id)) return;
            int idx = id.Index;
            s_gens[idx]++;
            s_currentHealth[idx] = 0f;
            s_maxHealth    [idx] = 0f;
            s_baseDamage   [idx] = 0f;
            s_attackSpeed  [idx] = 0f;
            s_healthRegen  [idx] = 0f;
            s_moveSpeed    [idx] = 0f;
            s_isDead       [idx] = false;
            s_healthViews  [idx] = null;
            s_statsViews   [idx] = null;
            s_statusViews  [idx] = null;
            s_tags         [idx] = CombatTag.None;
            s_freeIndices.Push(idx);
            s_instanceToEntity.Remove(instanceId);
        }

        // ── Lookup ────────────────────────────────────────────────────────────────

        /// <summary>
        /// Resolves a <c>gameObject.GetInstanceID()</c> to an <see cref="EntityId"/>.
        /// Lock-free read — no GC, no hierarchy walk.
        /// </summary>
        public static EntityId Resolve(int instanceId)
            => s_instanceToEntity.TryGetValue(instanceId, out EntityId id) ? id : EntityId.Invalid;

        public static bool IsAlive(EntityId id)
            => id.IsValid && s_gens[id.Index] == id.Gen;

        // ── Native scalar reads (Burst-safe) ─────────────────────────────────────
        // Direct NativeArray indexing — no managed traffic, no boxing.
        // P4 Burst jobs read these same arrays with a [ReadOnly] NativeArray ref.

        public static float CurrentHealth(EntityId id) => IsAlive(id) ? s_currentHealth[id.Index] : 0f;
        public static float MaxHealth    (EntityId id) => IsAlive(id) ? s_maxHealth    [id.Index] : 0f;
        public static float BaseDamage   (EntityId id) => IsAlive(id) ? s_baseDamage   [id.Index] : 0f;
        public static float AttackSpeed  (EntityId id) => IsAlive(id) ? s_attackSpeed  [id.Index] : 0f;
        public static float HealthRegen  (EntityId id) => IsAlive(id) ? s_healthRegen  [id.Index] : 0f;
        public static float MoveSpeed    (EntityId id) => IsAlive(id) ? s_moveSpeed    [id.Index] : 0f;
        public static bool  IsDead       (EntityId id) => IsAlive(id) && s_isDead      [id.Index];

        public static float GetStat(EntityId id, StatType stat) => stat switch
        {
            StatType.Damage      => BaseDamage (id),
            StatType.AttackSpeed => AttackSpeed(id),
            StatType.MaxHealth   => MaxHealth  (id),
            StatType.HealthRegen => HealthRegen(id),
            StatType.MoveSpeed   => MoveSpeed  (id),
            _                    => 0f,
        };

        // ── Scalar writes ─────────────────────────────────────────────────────────
        // Called from the main-thread VM today; in P4 replaced by SimCmd flush.

        /// <summary>
        /// Applies damage to the entity's native health slot. Marks <c>IsDead</c>
        /// when health reaches zero. Does NOT call into the managed Health component —
        /// the component syncs its display from <see cref="CurrentHealth"/> in LateUpdate.
        /// </summary>
        public static void TakeDamage(EntityId id, float amount)
        {
            if (!IsAlive(id)) return;
            int idx = id.Index;
            float newHp = math.max(s_currentHealth[idx] - amount, 0f);
            s_currentHealth[idx] = newHp;
            if (newHp <= 0f && !s_isDead[idx])
            {
                s_isDead[idx] = true;
                // Death presentation goes through the ViewCmd buffer so it is dispatched
                // at the deterministic flush point, not mid-sim.
                SkillCommandBuffer.Enqueue(ViewCmd.Die(id));
            }
        }

        /// <summary>Applies regen tick. Called from Health.Update until P3 PlayerLoop flush.</summary>
        public static void Regen(EntityId id, float amount)
        {
            if (!IsAlive(id) || s_isDead[id.Index]) return;
            s_currentHealth[id.Index] = math.min(
                s_currentHealth[id.Index] + amount,
                s_maxHealth    [id.Index]);
        }

        /// <summary>
        /// Refreshes the cached stat snapshot for this entity. Call after a
        /// <see cref="StatModifier"/> is added or removed from <see cref="CharacterStats"/>.
        /// </summary>
        public static void RefreshStats(EntityId id)
        {
            if (!IsAlive(id)) return;
            CharacterStats stats = s_statsViews[id.Index];
            if (stats == null) return;
            int idx = id.Index;
            s_baseDamage [idx] = stats.Damage;
            s_attackSpeed[idx] = stats.AttackSpeed;
            s_maxHealth  [idx] = stats.MaxHealth;
            s_healthRegen[idx] = stats.HealthRegen;
            s_moveSpeed  [idx] = stats.MoveSpeed;
            // Clamp current health in case max dropped below it.
            s_currentHealth[idx] = math.min(s_currentHealth[idx], s_maxHealth[idx]);
        }

        /// <summary>
        /// Adds a stat modifier to the entity and refreshes its native snapshot.
        /// MANAGED interim: routes through the cached <see cref="CharacterStats"/> view.
        /// Stage 5 replaces this with a native per-entity modifier table.
        /// </summary>
        public static void AddModifier(EntityId id, StatType stat, float flat, float mult, int sourceId)
        {
            if (!IsAlive(id)) return;
            CharacterStats stats = s_statsViews[id.Index];
            if (stats == null) return;
            stats.AddModifier(new StatModifier(stat, flat, mult, sourceId));
            RefreshStats(id);
        }

        /// <summary>
        /// Removes the modifier(s) this <paramref name="sourceId"/> applied to
        /// <paramref name="stat"/> and refreshes the native snapshot. MANAGED interim.
        /// </summary>
        public static void RemoveModifier(EntityId id, StatType stat, int sourceId)
        {
            if (!IsAlive(id)) return;
            CharacterStats stats = s_statsViews[id.Index];
            if (stats == null) return;
            stats.RemoveModifierBySource(stat, sourceId);
            RefreshStats(id);
        }

        // ── Managed view accessors (main-thread / P3 ViewCmd only) ───────────────
        // Never call from Burst. Used by StatusTargeting, legacy effects, etc.

        public static Health           GetHealthView  (EntityId id) => IsAlive(id) ? s_healthViews [id.Index] : null;
        public static CharacterStats   GetStats       (EntityId id) => IsAlive(id) ? s_statsViews  [id.Index] : null;
        public static StatusController GetStatuses    (EntityId id) => IsAlive(id) ? s_statusViews [id.Index] : null;

        /// <summary>
        /// Returns the current <see cref="EntityId"/> living at a slot index, reconstructed
        /// from the generation counter. Used by the Burst flush job to map newly-dead indices
        /// back to handles for ViewCmd dispatch on the main thread.
        /// </summary>
        public static EntityId GetEntityAt(int index)
            => index > 0 && index < MaxEntities && s_gens[index] > 0
                ? new EntityId(index, s_gens[index])
                : EntityId.Invalid;

        /// <summary>
        /// Exposes the native scalar arrays for job consumption. All three arrays share
        /// the same lifetime as <see cref="CombatWorld"/> — do not dispose them.
        /// </summary>
        public static void GetNativeData(
            out NativeArray<float> currentHealth,
            out NativeArray<float> maxHealth,
            out NativeArray<bool>  isDead)
        {
            currentHealth = s_currentHealth;
            maxHealth     = s_maxHealth;
            isDead        = s_isDead;
        }

        /// <summary>
        /// Returns the first non-null <see cref="GameObject"/> associated with this entity
        /// (from any cached view). Used by ViewCmd flush for animation/VFX targeting.
        /// Main-thread only.
        /// </summary>
        public static GameObject GetGameObject(EntityId id)
        {
            if (!IsAlive(id)) return null;
            int idx = id.Index;
            return s_healthViews[idx]?.gameObject
                ?? s_statsViews [idx]?.gameObject
                ?? s_statusViews[idx]?.gameObject;
        }

        /// <summary>
        /// Resolves an instance id and returns the entity's managed <see cref="Health"/>
        /// view, or null. Used in collision callbacks before the EntityId is known.
        /// </summary>
        public static Health ResolveHealthView(int instanceId)
        {
            EntityId id = Resolve(instanceId);
            return IsAlive(id) ? s_healthViews[id.Index] : null;
        }

        /// <summary>Classification flags for an entity, or <see cref="CombatTag.None"/> if dead/unknown.</summary>
        public static CombatTag GetTags(EntityId id) => IsAlive(id) ? s_tags[id.Index] : CombatTag.None;

        /// <summary>Classification flags for an instance id, or <see cref="CombatTag.None"/> if unregistered.</summary>
        public static CombatTag GetTags(int instanceId) => GetTags(Resolve(instanceId));

        // ── Diagnostics ───────────────────────────────────────────────────────────

        public static int RegisteredCount => s_nextIndex - 1 - s_freeIndices.Count;

        /// <summary>
        /// Fills <paramref name="outBuf"/> with all currently live entity IDs and
        /// returns the count written. Safe to call at runtime (no allocation after the
        /// temp NativeArray is disposed). Returns 0 when the world is not initialized.
        /// </summary>
        public static int GetEntitySnapshot(EntityId[] outBuf)
        {
            if (!s_instanceToEntity.IsCreated || outBuf == null) return 0;
            var tmp = s_instanceToEntity.GetValueArray(Unity.Collections.Allocator.Temp);
            int n = math.min(tmp.Length, outBuf.Length);
            for (int i = 0; i < n; i++) outBuf[i] = tmp[i];
            tmp.Dispose();
            return n;
        }

        // Reused scan buffer for FindNearestEntity — main-thread only, no GC.
        private static readonly EntityId[] s_nearestScratch = new EntityId[MaxEntities];

        /// <summary>
        /// Returns the nearest live entity to <paramref name="pos"/>, excluding
        /// <paramref name="self"/> and (optionally) <paramref name="alsoExclude"/>, using cached
        /// managed transforms (no PhysX, no GC). <paramref name="maxRange"/> of 0 means unlimited.
        /// Main-thread only.
        /// </summary>
        public static EntityId FindNearestEntity(EntityId self, Vector3 pos, float maxRange = 0f, EntityId alsoExclude = default)
        {
            int n = GetEntitySnapshot(s_nearestScratch);
            EntityId best = EntityId.Invalid;
            float bestSqr = float.MaxValue;
            float maxSqr  = maxRange > 0f ? maxRange * maxRange : float.MaxValue;

            for (int i = 0; i < n; i++)
            {
                EntityId id = s_nearestScratch[i];
                if (id.Index == self.Index) continue;
                if (alsoExclude.IsValid && id.Index == alsoExclude.Index) continue;
                if (!IsAlive(id) || s_isDead[id.Index]) continue;

                GameObject go = GetGameObject(id);
                if (go == null) continue;

                float d = (go.transform.position - pos).sqrMagnitude;
                if (d < bestSqr && d <= maxSqr) { bestSqr = d; best = id; }
            }

            return best;
        }

        /// <summary>Returns a display name for the entity using its cached managed view refs. Runtime-safe.</summary>
        public static string GetEntityName(EntityId id)
        {
            if (!IsAlive(id)) return "(dead)";
            GameObject go = GetGameObject(id);
            return go != null ? go.name : $"Entity({id.Index})";
        }

#if UNITY_EDITOR
        // ── Editor-only inspection ────────────────────────────────────────────────

        /// <summary>
        /// Returns all currently live <see cref="EntityId"/>s. Caller must dispose
        /// the returned array. Only call from the main thread.
        /// </summary>
        public static NativeArray<EntityId> Editor_GetAllIds(Unity.Collections.Allocator alloc)
            => s_instanceToEntity.IsCreated
                ? s_instanceToEntity.GetValueArray(alloc)
                : new NativeArray<EntityId>(0, alloc);

        /// <summary>Best-effort display name for a slot (uses the managed view refs).</summary>
        public static string Editor_GetName(EntityId id)
        {
            if (!IsAlive(id)) return "(dead)";
            UnityEngine.GameObject go =
                s_healthViews [id.Index]?.gameObject ??
                s_statsViews  [id.Index]?.gameObject ??
                s_statusViews [id.Index]?.gameObject;
            return go != null ? go.name : $"Entity({id.Index})";
        }
#endif
    }
}

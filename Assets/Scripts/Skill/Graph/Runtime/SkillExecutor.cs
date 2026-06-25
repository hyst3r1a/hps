using System.Collections.Generic;
using System.Diagnostics;
using Unity.Profiling;
using UnityEngine;

namespace ARPG.Graph
{
    /// <summary>
    /// The VM step loop. <see cref="Run"/> executes a frame's program from a given
    /// PC until it hits a <see cref="OpCode.DelayBarrier"/> (suspends into the
    /// scheduler and returns) or <see cref="OpCode.Halt"/> (releases the frame).
    ///
    /// The loop performs no allocation, no reflection, no LINQ, and no virtual
    /// dispatch.
    ///
    /// <see cref="OpCode.Op_SpawnProjectile"/> instantiates a prefab and wires a
    /// <see cref="ProjectileBinding"/> so the projectile's lifecycle hooks run as
    /// sub-program entries inside the same <see cref="SkillProgram"/>.
    /// </summary>
    public static class SkillExecutor
    {
        private static readonly ProfilerMarker s_runMarker   = new("Skill.VM.Run");
        private static readonly ProfilerMarker s_spawnMarker = new("Skill.VM.SpawnProjectile");

        // Reusable overlap buffer for Op_TargetNearestPrecise — main-thread only, no GC.
        private static readonly Collider[] s_targetBuf = new Collider[64];

        /// <summary>
        /// Runs <paramref name="frame"/> starting at <paramref name="startPc"/>.
        /// On a delay barrier the frame is parked in <paramref name="scheduler"/>;
        /// on halt the frame is released. <paramref name="runner"/> is required only
        /// when the program contains <see cref="OpCode.Op_SpawnProjectile"/>; pass
        /// null for programs that never spawn projectiles.
        /// </summary>
        public static void Run(
            SkillFrame frame,
            int startPc,
            SkillScheduler scheduler,
            SkillGraphRunner runner = null)
        {
            long t0 = Stopwatch.GetTimestamp();
            try
            {
            using (s_runMarker.Auto())
            {
                SkillProgram program = frame.Program;
                SkillOp[]    ops     = program.Ops;
                float[]      regF    = frame.RegF;
                int[]        regI    = frame.RegI;
                float[]      constF  = program.ConstF;
                SkillContext  ctx     = frame.Ctx;

                int pc = startPc;

                while (true)
                {
                    SkillOp op = ops[pc];

                    switch (op.Code)
                    {
                        // --- Data / math ---
                        case OpCode.Const:
                            regF[op.Dst] = constF[op.A];
                            break;

                        case OpCode.GetPlayerStat:
                            regF[op.Dst] = ctx.Stats != null ? ctx.Stats.GetStat((StatType)op.A) : 0f;
                            break;

                        case OpCode.GetTargetStat:
                            regF[op.Dst] = ResolveTargetStat(ctx, (StatType)op.A);
                            break;

                        case OpCode.GetSkillParam:
                            // Phase 1: no modifier pipeline yet; returns 0.
                            regF[op.Dst] = 0f;
                            break;

                        case OpCode.GetStatusStackCount:
                        {
                            StatusController sc = (op.Flags & 1) != 0
                                ? CombatWorld.GetStatuses(ResolveTargetId(ctx))
                                : ctx.Statuses;
                            regF[op.Dst] = sc != null ? sc.Count((StatusTag)op.A) : 0f;
                            break;
                        }

                        case OpCode.Add: regF[op.Dst] = regF[op.A] + regF[op.B]; break;
                        case OpCode.Sub: regF[op.Dst] = regF[op.A] - regF[op.B]; break;
                        case OpCode.Mul: regF[op.Dst] = regF[op.A] * regF[op.B]; break;
                        case OpCode.Div:
                        {
                            float d = regF[op.B];
                            regF[op.Dst] = d != 0f ? regF[op.A] / d : 0f;
                            break;
                        }
                        case OpCode.Min: regF[op.Dst] = Mathf.Min(regF[op.A], regF[op.B]); break;
                        case OpCode.Max: regF[op.Dst] = Mathf.Max(regF[op.A], regF[op.B]); break;

                        // --- Predicates ---
                        case OpCode.CmpLt: regI[op.Dst] = regF[op.A] <  regF[op.B] ? 1 : 0; break;
                        case OpCode.CmpLe: regI[op.Dst] = regF[op.A] <= regF[op.B] ? 1 : 0; break;
                        case OpCode.CmpGt: regI[op.Dst] = regF[op.A] >  regF[op.B] ? 1 : 0; break;
                        case OpCode.CmpGe: regI[op.Dst] = regF[op.A] >= regF[op.B] ? 1 : 0; break;
                        case OpCode.CmpEq: regI[op.Dst] = regF[op.A] == regF[op.B] ? 1 : 0; break;
                        case OpCode.CmpNe: regI[op.Dst] = regF[op.A] != regF[op.B] ? 1 : 0; break;

                        case OpCode.Chance:
                        {
                            float roll = NextRandom01(ref frame.Rng);
                            regI[op.Dst] = roll < constF[op.A] ? 1 : 0;
                            break;
                        }

                        case OpCode.TargetHasStatus:
                            regI[op.Dst] = ResolveTargetHasStatus(ctx, (StatusTag)op.A) ? 1 : 0;
                            break;

                        case OpCode.GearModAvail:
                            regI[op.Dst] = 0; // Phase 1 stub
                            break;

                        case OpCode.PassiveAvail:
                            regI[op.Dst] = 0; // Phase 1 stub
                            break;

                        // --- Flow ---
                        case OpCode.Jump:
                            pc = op.A;
                            continue;

                        case OpCode.BranchIfZero:
                            if (regI[op.A] == 0) { pc = op.B; continue; }
                            break;

                        case OpCode.BranchIfNotZero:
                            if (regI[op.A] != 0) { pc = op.B; continue; }
                            break;

                        case OpCode.DelayBarrier:
                            scheduler.Suspend(frame, op.A, regF[op.B]);
                            return;

                        case OpCode.Halt:
                            scheduler.Complete(frame);
                            return;

                        // --- Managed effects ---

                        case OpCode.Op_SpawnProjectile:
                        {
                            long _opT = Stopwatch.GetTimestamp();
                            using (s_spawnMarker.Auto())
                                SpawnProjectiles(op, program, regF, ctx, runner);
                            SkillNodeTimings.Record(OpCode.Op_SpawnProjectile, Stopwatch.GetTimestamp() - _opT);
                            break;
                        }

                        // --- Hot inline effects (no virtual dispatch) ---

                        case OpCode.Op_DealDamage:
                        {
                            long _opT = Stopwatch.GetTimestamp();
                            float mult   = regF[op.B];
                            EntityId tid = ResolveTargetId(ctx);
                            if (tid.IsValid)
                            {
                                float baseDmg = ctx.Stats != null ? ctx.Stats.Damage : ctx.Damage;
                                SkillCommandBuffer.Enqueue(SimCmd.Damage(tid, baseDmg * mult));
                            }
#if UNITY_EDITOR || DEVELOPMENT_BUILD
                            else if (ctx.Target != null)
                                UnityEngine.Debug.LogWarning(
                                    $"[SkillExecutor] Op_DealDamage: '{ctx.Target.name}' has no CombatEntity — add one to make it hittable.");
#endif
                            SkillNodeTimings.Record(OpCode.Op_DealDamage, Stopwatch.GetTimestamp() - _opT);
                            break;
                        }

                        case OpCode.Op_ApplyStatus:
                        {
                            long _opT = Stopwatch.GetTimestamp();
                            ManagedOpData data = program.Managed[op.A];
                            float dur = regF[op.B];
                            EntityId sid = ResolveStatusTargetId(ctx, data.ApplyToTarget);
                            if (sid.IsValid)
                            {
                                EntityId owner = ctx.User != null
                                    ? CombatWorld.Resolve(ctx.User.GetInstanceID())
                                    : EntityId.Invalid;
                                SkillCommandBuffer.Enqueue(SimCmd.ApplyStatus(
                                    sid, data.ApplyTag, dur, data.Stacking,
                                    owner, data.MaxStacks,
                                    data.DotMode, data.DotFraction, data.DotInterval,
                                    data.HasLinkedMod, data.LinkedStat, data.LinkedPerStack));
                            }
                            SkillNodeTimings.Record(OpCode.Op_ApplyStatus, Stopwatch.GetTimestamp() - _opT);
                            break;
                        }

                        case OpCode.Op_RemoveStatus:
                        {
                            long _opT = Stopwatch.GetTimestamp();
                            ManagedOpData data = program.Managed[op.A];
                            EntityId sid = ResolveStatusTargetId(ctx, data.RemoveFromTarget);
                            if (sid.IsValid)
                                SkillCommandBuffer.Enqueue(SimCmd.RemoveStatus(sid, data.RemoveTag));
                            SkillNodeTimings.Record(OpCode.Op_RemoveStatus, Stopwatch.GetTimestamp() - _opT);
                            break;
                        }

                        // --- Presentation / control (enqueue ViewCmd at the user) ---

                        case OpCode.Op_PlayAnimation:
                        {
                            if (ctx.User != null)
                            {
                                EntityId uid = CombatWorld.Resolve(ctx.User.GetInstanceID());
                                ManagedOpData data = program.Managed[op.A];
                                bool isBool    = (op.Flags & 1) != 0;
                                bool boolValue = (op.Flags & 2) != 0;
                                SkillCommandBuffer.Enqueue(ViewCmd.Animate(uid, data.LogMessage, isBool, boolValue));
                            }
                            break;
                        }

                        case OpCode.Op_SpawnVfx:
                        {
                            ManagedOpData data = program.Managed[op.A];
                            var prefab = data.Asset as GameObject;
                            if (prefab != null)
                            {
                                Vector3 pos = ctx.Target != null
                                    ? ctx.Target.transform.position
                                    : (ctx.Origin != null ? ctx.Origin.position : Vector3.zero);
                                Quaternion rot = ctx.Direction.sqrMagnitude > 0.001f
                                    ? Quaternion.LookRotation(ctx.Direction.normalized, Vector3.up)
                                    : Quaternion.identity;
                                EntityId uid = ctx.User != null ? CombatWorld.Resolve(ctx.User.GetInstanceID()) : EntityId.Invalid;
                                bool attach = (op.Flags & 1) != 0;
                                SkillCommandBuffer.Enqueue(ViewCmd.SpawnVfx(uid, prefab, pos, rot, attach, data.DefaultLifetime));
                            }
                            break;
                        }

                        case OpCode.Op_ForceMoveStart:
                        {
                            if (ctx.User != null)
                            {
                                ManagedOpData data = program.Managed[op.A];
                                Vector3 dir = ResolveForceMoveDir(ctx, (ForceMoveDirectionMode)data.IntA);
                                EntityId uid = CombatWorld.Resolve(ctx.User.GetInstanceID());
                                SkillCommandBuffer.Enqueue(ViewCmd.ForceMove(uid, dir, 0f, 0f));
                            }
                            break;
                        }

                        case OpCode.Op_ForceMoveStop:
                        {
                            if (ctx.User != null)
                            {
                                EntityId uid = CombatWorld.Resolve(ctx.User.GetInstanceID());
                                SkillCommandBuffer.Enqueue(ViewCmd.ForceMoveStop(uid));
                            }
                            break;
                        }

                        case OpCode.Op_TargetNearest:
                        {
                            if (ctx.Origin != null)
                            {
                                ManagedOpData data = program.Managed[op.A];
                                EntityId userId = ctx.User != null
                                    ? CombatWorld.Resolve(ctx.User.GetInstanceID())
                                    : EntityId.Invalid;
                                EntityId nearest = CombatWorld.FindNearestEntity(
                                    userId, ctx.Origin.position, data.FloatA);
                                GameObject go = nearest.IsValid ? CombatWorld.GetGameObject(nearest) : null;
                                if (go != null)
                                {
                                    ctx.SetAim(go.transform.position - ctx.Origin.position);
                                    ctx.SetTarget(go);
                                }
                            }
                            break;
                        }

                        case OpCode.Op_TargetNearestPrecise:
                        {
                            if (ctx.Origin != null)
                            {
                                ManagedOpData data = program.Managed[op.A];
                                Vector3 origin = ctx.Origin.position;
                                Transform userRoot = ctx.User != null ? ctx.User.transform.root : null;

                                int hitCount = Physics.OverlapSphereNonAlloc(
                                    origin, data.FloatA, s_targetBuf, ~0, QueryTriggerInteraction.Ignore);

                                Transform best = null;
                                float bestSqr = float.MaxValue;
                                for (int i = 0; i < hitCount; i++)
                                {
                                    Transform root = s_targetBuf[i].transform.root;
                                    if (root == userRoot) continue;
                                    if (CombatWorld.ResolveHealthView(root.gameObject.GetInstanceID()) == null) continue;

                                    float d = (root.position - origin).sqrMagnitude;
                                    if (d < bestSqr) { bestSqr = d; best = root; }
                                }

                                if (best != null)
                                {
                                    ctx.SetAim(best.position - origin);
                                    ctx.SetTarget(best.gameObject);
                                }
                            }
                            break;
                        }

                        case OpCode.Op_ModifyStatAdd:
                        {
                            ManagedOpData data = program.Managed[op.A];
                            EntityId eid = ResolveStatusTargetId(ctx, data.ApplyToTarget);
                            if (eid.IsValid)
                                SkillCommandBuffer.Enqueue(SimCmd.AddModifier(
                                    eid, (StatType)data.IntA, data.FloatA, data.FloatB, ProgramSource(program)));
                            break;
                        }

                        case OpCode.Op_ModifyStatRemove:
                        {
                            ManagedOpData data = program.Managed[op.A];
                            EntityId eid = ResolveStatusTargetId(ctx, data.ApplyToTarget);
                            if (eid.IsValid)
                                SkillCommandBuffer.Enqueue(SimCmd.RemoveModifier(
                                    eid, (StatType)data.IntA, ProgramSource(program)));
                            break;
                        }

                        case OpCode.Op_CreatePool:
                        {
                            ManagedOpData data = program.Managed[op.A];
                            if (data.Prefab != null && data.PoolSlot >= 0 && data.PoolSlot < program.Pools.Length)
                            {
                                Transform holder = runner != null ? runner.PoolHolder : null;
                                program.Pools[data.PoolSlot] = new ProjectilePool(
                                    data.Prefab, data.PoolCapacity, data.PoolGrowStep, holder);
                            }
                            break;
                        }

                        case OpCode.Op_SpawnProjectileFromPool:
                        {
                            long _opT = Stopwatch.GetTimestamp();
                            using (s_spawnMarker.Auto())
                                SpawnProjectilesFromPool(op, program, regF, ctx, runner);
                            SkillNodeTimings.Record(OpCode.Op_SpawnProjectileFromPool, Stopwatch.GetTimestamp() - _opT);
                            break;
                        }

                        case OpCode.Op_MeleeSwing:
                        {
                            ManagedOpData data = program.Managed[op.A];
                            if (ctx.Origin == null || ctx.User == null) break;

                            // Lock movement — suppress input for the swing duration.
                            if (data.IntA != 0)
                            {
                                EntityId uid = CombatWorld.Resolve(ctx.User.GetInstanceID());
                                if (uid.IsValid)
                                    SkillCommandBuffer.Enqueue(SimCmd.ApplyStatus(
                                        uid, StatusTag.LostControl, data.DefaultLifetime, StatusStacking.Refresh));
                            }

                            // Animation trigger.
                            if (!string.IsNullOrEmpty(data.LogMessage))
                            {
                                EntityId uid = CombatWorld.Resolve(ctx.User.GetInstanceID());
                                if (uid.IsValid)
                                    SkillCommandBuffer.Enqueue(ViewCmd.Animate(uid, data.LogMessage));
                            }

                            // Overlap sphere in front of origin.
                            Vector3 fwd = ctx.Direction.sqrMagnitude > 0.001f
                                ? ctx.Direction.normalized
                                : ctx.Origin.forward;
                            Vector3 center  = ctx.Origin.position + fwd * data.FloatA;
                            float   radius  = data.FloatB;
                            Transform userRoot = ctx.User.transform.root;

                            Collider[] hits = Physics.OverlapSphere(
                                center, radius, ~0, QueryTriggerInteraction.Ignore);

                            int subProgIdx = data.SubProgram;
                            bool hasHook = runner != null
                                        && subProgIdx >= 0
                                        && subProgIdx < program.SubPrograms.Length;

                            for (int i = 0; i < hits.Length; i++)
                            {
                                Transform root = hits[i].transform.root;
                                if (root == userRoot) continue;

                                // Only registered combat entities are hittable.
                                if (CombatWorld.ResolveHealthView(root.gameObject.GetInstanceID()) == null)
                                    continue;

                                if (hasHook)
                                    runner.RunMeleeHook(program, subProgIdx, ctx, root.gameObject);
                            }
                            break;
                        }

                        case OpCode.Op_Log:
                        {
                            ManagedOpData data = program.Managed[op.A];
                            bool withCtx = op.Flags != 0;
                            string msg = data.LogMessage ?? "(null)";
                            if (withCtx)
                            {
                                string user   = ctx.User   != null ? ctx.User.name                      : "null";
                                string origin = ctx.Origin != null ? ctx.Origin.position.ToString("F2") : "null";
                                string target = ctx.Target != null ? ctx.Target.name                    : "null";
                                UnityEngine.Debug.Log($"[SkillGraph] {msg} | user={user} origin={origin} target={target}");
                            }
                            else
                            {
                                UnityEngine.Debug.Log($"[SkillGraph] {msg}");
                            }
                            break;
                        }

                        case OpCode.Nop:
                            break;

                        default:
                            scheduler.Complete(frame);
                            return;
                    }

                    pc++;
                }
            } // using s_runMarker
            } // try
            finally
            {
                SkillCastStats.Record(
                    (Stopwatch.GetTimestamp() - t0) * 1_000_000.0 / Stopwatch.Frequency,
                    frame.IsHook);
            }
        }

        // ------------------------------------------------------------------ SpawnProjectiles --

        private static void SpawnProjectiles(
            SkillOp op,
            SkillProgram program,
            float[] regF,
            SkillContext ctx,
            SkillGraphRunner runner)
        {
            ManagedOpData data   = program.Managed[op.A];
            Projectile    prefab = data.Prefab;
            if (prefab == null)
            {
                UnityEngine.Debug.LogWarning("[SkillExecutor] SpawnProjectile: prefab is null — assign a Projectile prefab to the SpawnProjectile node in the Skill Graph and re-bake.");
                return;
            }

            Transform origin = ctx.Origin;
            if (origin == null) return;

            // Resolve count / speed / spread from registers (fall back to baked defaults
            // when the data port was unconnected and the register holds 0).
            int   count  = Mathf.Max(1, (int)regF[op.Dst]);
            if (count <= 1 && data.DefaultCount > 1) count = data.DefaultCount;

            float speed  = regF[op.B] > 0f ? regF[op.B]   : data.DefaultSpeed;
            float spread = regF[op.Flags] > 0f ? regF[op.Flags] : data.DefaultSpread;
            float lifetime = data.DefaultLifetime > 0f ? data.DefaultLifetime : 3f;

            // Build binding when a sub-program is wired up.
            int subProgIdx = data.SubProgram;
            bool hasBinding = runner != null &&
                              subProgIdx >= 0 &&
                              subProgIdx < program.SubPrograms.Length;

            float baseDamage = ctx.Stats != null ? ctx.Stats.Damage : ctx.Damage;

            // A targeting node may have overridden the spawn direction toward a chosen enemy.
            Vector3 baseDir = ctx.HasAim ? ctx.AimDirection : ctx.Direction;

            for (int i = 0; i < count; i++)
            {
                Vector3 dir = baseDir;

                if (count > 1 && spread > 0f)
                {
                    float t     = (i / (float)(count - 1)) - 0.5f;
                    float angle = t * spread;
                    dir = Quaternion.AngleAxis(angle, Vector3.up) * dir;
                }

                if (dir.sqrMagnitude < 0.001f) dir = Vector3.forward;

                Quaternion rot  = Quaternion.LookRotation(dir.normalized, Vector3.up);
                Projectile proj = Object.Instantiate(prefab, origin.position, rot);

                ProjectileBinding binding = hasBinding
                    ? new ProjectileBinding(program, subProgIdx, ctx, runner)
                    : null;

                proj.Initialize(ctx.User, baseDamage, speed, lifetime, binding: binding);
            }
        }

        // ------------------------------------------------------------------ SpawnProjectilesFromPool --

        private static void SpawnProjectilesFromPool(
            SkillOp op,
            SkillProgram program,
            float[] regF,
            SkillContext ctx,
            SkillGraphRunner runner)
        {
            ManagedOpData data = program.Managed[op.A];
            int slot = data.PoolSlot;
            ProjectilePool pool = (slot >= 0 && slot < program.Pools.Length) ? program.Pools[slot] : null;
            if (pool == null)
            {
                UnityEngine.Debug.LogWarning(
                    "[SkillExecutor] SpawnProjectileFromPool: pool not found. " +
                    "Ensure the Create Object Pool node's Pool output is wired to this node's Pool input, " +
                    "and that the OnInit event chain has run.");
                return;
            }

            Transform origin = ctx.Origin;
            if (origin == null) return;

            int   count    = Mathf.Max(1, (int)regF[op.Dst]);
            if (count <= 1 && data.DefaultCount > 1) count = data.DefaultCount;

            float speed    = regF[op.B]     > 0f ? regF[op.B]     : data.DefaultSpeed;
            float spread   = regF[op.Flags] > 0f ? regF[op.Flags] : data.DefaultSpread;
            float lifetime = data.DefaultLifetime > 0f ? data.DefaultLifetime : 3f;

            int  subProgIdx = data.SubProgram;
            bool hasBinding = runner != null &&
                              subProgIdx >= 0 &&
                              subProgIdx < program.SubPrograms.Length;

            float baseDamage = ctx.Stats != null ? ctx.Stats.Damage : ctx.Damage;

            // A targeting node may have overridden the spawn direction toward a chosen enemy.
            Vector3 baseDir = ctx.HasAim ? ctx.AimDirection : ctx.Direction;

            for (int i = 0; i < count; i++)
            {
                Vector3 dir = baseDir;

                if (count > 1 && spread > 0f)
                {
                    float t     = (i / (float)(count - 1)) - 0.5f;
                    dir = Quaternion.AngleAxis(t * spread, Vector3.up) * dir;
                }

                if (dir.sqrMagnitude < 0.001f) dir = Vector3.forward;

                Quaternion rot  = Quaternion.LookRotation(dir.normalized, Vector3.up);
                Projectile proj = pool.Get(origin.position, rot);

                ProjectileBinding binding = hasBinding
                    ? new ProjectileBinding(program, subProgIdx, ctx, runner)
                    : null;

                proj.Initialize(ctx.User, baseDamage, speed, lifetime, binding: binding, pool: pool);
            }
        }

        // ------------------------------------------------------------------ Helpers --

        // Resolves which entity receives a status — user or target based on the flag.
        private static EntityId ResolveStatusTargetId(SkillContext ctx, bool preferTarget)
        {
            if (preferTarget && ctx.Target != null)
            {
                EntityId eid = ctx.TargetId.IsValid ? ctx.TargetId : CombatWorld.Resolve(ctx.Target.GetInstanceID());
                if (eid.IsValid) return eid;
            }
            return ctx.User != null ? CombatWorld.Resolve(ctx.User.GetInstanceID()) : EntityId.Invalid;
        }

        private static EntityId ResolveTargetId(SkillContext ctx)
        {
            if (ctx.Target == null) return EntityId.Invalid;
            if (ctx.TargetId.IsValid) return ctx.TargetId;
            return CombatWorld.Resolve(ctx.Target.GetInstanceID());
        }

        private static float ResolveTargetStat(SkillContext ctx, StatType stat)
        {
            if (ctx.Target == null) return 0f;
            EntityId eid = ResolveTargetId(ctx);
            return eid.IsValid ? CombatWorld.GetStat(eid, stat) : 0f;
        }

        private static bool ResolveTargetHasStatus(SkillContext ctx, StatusTag tag)
        {
            if (ctx.Target == null) return false;
            EntityId eid = ctx.TargetId.IsValid ? ctx.TargetId : CombatWorld.Resolve(ctx.Target.GetInstanceID());
            if (!eid.IsValid) return false;
            StatusController sc = CombatWorld.GetStatuses(eid);
            return sc != null && sc.Has(tag);
        }

        // Stable per-skill identity for modifier add/remove pairing. The same program
        // produces the same source id, so Remove Stat Modifier reverts exactly what
        // this skill's Modify Stats node applied.
        private static int ProgramSource(SkillProgram program)
            => program.Id != null ? program.Id.GetHashCode() : 0;

        // Resolves a forced-move direction from the context only (no controller coupling).
        private static Vector3 ResolveForceMoveDir(SkillContext ctx, ForceMoveDirectionMode mode)
        {
            if (mode == ForceMoveDirectionMode.AwayFromOrigin && ctx.Origin != null && ctx.User != null)
            {
                Vector3 away = ctx.User.transform.position - ctx.Origin.position;
                away.y = 0f;
                if (away.sqrMagnitude > 0.001f) return away.normalized;
            }

            Vector3 dir = ctx.Direction;
            dir.y = 0f;
            return dir.sqrMagnitude > 0.001f ? dir.normalized : Vector3.forward;
        }

        private static float NextRandom01(ref uint state)
        {
            uint x = state;
            x ^= x << 13; x ^= x >> 17; x ^= x << 5;
            state = x;
            return (x >> 8) * (1f / 16777216f);
        }
    }

    // ====================================================================== SkillScheduler ==

    /// <summary>
    /// Holds suspended frames parked by <see cref="OpCode.DelayBarrier"/> and
    /// resumes them once their delay elapses. Carries a <see cref="SkillGraphRunner"/>
    /// reference so resumed continuations can spawn projectiles if needed.
    /// </summary>
    public sealed class SkillScheduler
    {
        private struct Entry
        {
            public SkillFrame Frame;
            public int        ResumePc;
            public float      Remaining;
            public int        PoolVersion;
        }

        private readonly List<Entry>       _entries = new();
        private readonly SkillFramePool    _pool;
        private readonly SkillGraphRunner  _runner;  // may be null (programs without spawners)

        public SkillScheduler(SkillFramePool pool, SkillGraphRunner runner = null)
        {
            _pool   = pool;
            _runner = runner;
        }

        public void Suspend(SkillFrame frame, int resumePc, float seconds)
        {
            if (seconds < 0f) seconds = 0f;
            _entries.Add(new Entry
            {
                Frame       = frame,
                ResumePc    = resumePc,
                Remaining   = seconds,
                PoolVersion = frame.PoolVersion,
            });
        }

        public void Complete(SkillFrame frame) => _pool.Release(frame);

        public void Tick(float dt)
        {
            for (int i = _entries.Count - 1; i >= 0; i--)
            {
                Entry e = _entries[i];

                if (e.Frame.PoolVersion != e.PoolVersion)
                {
                    _entries.RemoveAt(i);
                    continue;
                }

                e.Remaining -= dt;
                if (e.Remaining > 0f)
                {
                    _entries[i] = e;
                    continue;
                }

                _entries.RemoveAt(i);
                SkillExecutor.Run(e.Frame, e.ResumePc, this, _runner);
            }
        }
    }
}

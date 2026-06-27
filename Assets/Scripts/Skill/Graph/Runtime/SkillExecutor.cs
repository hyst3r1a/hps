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
                object[]     regObj  = frame.RegObj;
                float[]      constF  = program.ConstF;
                ref SkillContext ctx = ref frame.Ctx;  // alias — mutations go directly to the frame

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

                        case OpCode.GetSkillVar:
                        {
                            float[] sv = runner?.GetSkillVars(program);
                            float raw = sv != null && op.A < sv.Length ? sv[op.A] : 0f;
                            StoreVarGet(op, raw, regF, regI);
                            break;
                        }

                        case OpCode.GetProjVar:
                            break; // removed — projectile-scope variables no longer exist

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

                        case OpCode.HitHasTag:
                        {
                            CombatTag tags = ctx.Target != null
                                ? CombatWorld.GetTags(ctx.Target.GetInstanceID())
                                : CombatTag.None;
                            regI[op.Dst] = (tags & (CombatTag)op.A) != 0 ? 1 : 0;
                            break;
                        }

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

                        case OpCode.Op_SetSkillVar:
                        {
                            float[] sv = runner?.GetSkillVars(program);
                            if (sv != null && op.A < sv.Length) sv[op.A] = LoadVarSet(op, regF, regI);
                            break;
                        }

                        case OpCode.Op_SetProjVar:
                            break; // removed — projectile-scope variables no longer exist

                        case OpCode.Op_DespawnProjectile:
                            ctx.Projectile?.Expire();
                            break;

                        case OpCode.Op_SetProjectileScale:
                            ctx.Projectile?.SetScale(regF[op.B]);
                            break;

                        case OpCode.Op_SetProjectileSpeed:
                            ctx.Projectile?.SetSpeed(regF[op.B]);
                            break;

                        // --- Managed effects ---

                        case OpCode.Op_SpawnProjectile:
                            break; // removed — use SpawnProjectileFromPool (all graph projectiles must be pooled)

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
                            // Reference point: the hit enemy when inside a hook, else the caster muzzle.
                            Vector3 refPos = TargetRefPos(ctx, out bool hasRef);
                            GameObject result = null;
                            if (hasRef)
                            {
                                ManagedOpData data = program.Managed[op.A];
                                EntityId userId = ctx.User != null
                                    ? CombatWorld.Resolve(ctx.User.GetInstanceID())
                                    : EntityId.Invalid;
                                EntityId hookId = ctx.HookSource != null
                                    ? CombatWorld.Resolve(ctx.HookSource.GetInstanceID())
                                    : EntityId.Invalid;
                                EntityId nearest = CombatWorld.FindNearestEntity(userId, refPos, data.FloatA, hookId);
                                result = nearest.IsValid ? CombatWorld.GetGameObject(nearest) : null;
                            }
                            regObj[op.Dst] = result;
                            break;
                        }

                        case OpCode.Op_TargetNearestPrecise:
                        {
                            Vector3 refPos = TargetRefPos(ctx, out bool hasRef);
                            GameObject result = null;
                            if (hasRef)
                            {
                                ManagedOpData data = program.Managed[op.A];
                                Transform userRoot = ctx.User       != null ? ctx.User.transform.root       : null;
                                Transform hookRoot = ctx.HookSource != null ? ctx.HookSource.transform.root : null;

                                int hitCount = Physics.OverlapSphereNonAlloc(
                                    refPos, data.FloatA, s_targetBuf, ~0, QueryTriggerInteraction.Ignore);

                                Transform best = null;
                                float bestSqr = float.MaxValue;
                                for (int i = 0; i < hitCount; i++)
                                {
                                    Transform root = s_targetBuf[i].transform.root;
                                    if (root == userRoot || root == hookRoot) continue;
                                    if (CombatWorld.ResolveHealthView(root.gameObject.GetInstanceID()) == null) continue;

                                    float d = (root.position - refPos).sqrMagnitude;
                                    if (d < bestSqr) { bestSqr = d; best = root; }
                                }
                                result = best != null ? best.gameObject : null;
                            }
                            regObj[op.Dst] = result;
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
                            if (data.Spec != null && data.Spec.Prefab != null &&
                                data.PoolSlot >= 0 && data.PoolSlot < program.Pools.Length)
                            {
                                Transform holder = runner != null ? runner.PoolHolder : null;
                                program.Pools[data.PoolSlot] = new ProjectilePool(
                                    data.Spec.Prefab, data.PoolCapacity, data.PoolGrowStep, holder, data.Spec);
                            }
#if UNITY_EDITOR || DEVELOPMENT_BUILD
                            else if (data.Spec == null || data.Spec.Prefab == null)
                                UnityEngine.Debug.LogWarning(
                                    "[SkillExecutor] Op_CreatePool: Create Object Pool node has no ProjectileSpec (or the Spec has no prefab). Assign one and re-bake.");
#endif
                            break;
                        }

                        case OpCode.Op_SpawnProjectileFromPool:
                        {
                            long _opT = Stopwatch.GetTimestamp();
                            using (s_spawnMarker.Auto())
                                SpawnProjectilesFromPool(op, program, regF, regObj, ctx, runner);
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
            object[] regObj,
            SkillContext ctx,
            SkillGraphRunner runner)
        {
            ManagedOpData data = program.Managed[op.A];
            ProjectileSpec spec = data.Spec;
            if (spec == null || spec.Prefab == null)
            {
                UnityEngine.Debug.LogWarning("[SkillExecutor] SpawnProjectile: no ProjectileSpec (or its prefab is null) — assign a ProjectileSpec to the Spawn Projectile node and re-bake.");
                return;
            }
            if (data.SpawnOrigin == SpawnOriginMode.Muzzle && ctx.Origin == null) return;

            SpawnFromSpec(op, data, spec, null, program, regF, regObj, ctx, runner);
        }

        // ------------------------------------------------------------------ SpawnProjectilesFromPool --

        private static void SpawnProjectilesFromPool(
            SkillOp op,
            SkillProgram program,
            float[] regF,
            object[] regObj,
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
            if (pool.Spec == null)
            {
                UnityEngine.Debug.LogWarning("[SkillExecutor] SpawnProjectileFromPool: the wired pool has no ProjectileSpec. Assign a Spec to the Create Object Pool node and re-bake.");
                return;
            }
            if (data.SpawnOrigin == SpawnOriginMode.Muzzle && ctx.Origin == null) return;

            SpawnFromSpec(op, data, pool.Spec, pool, program, regF, regObj, ctx, runner);
        }

        // ------------------------------------------------------------------ Spawn core --

        // Resolves all volley parameters from the op + Spec, then drives SpawnFormation.
        private static void SpawnFromSpec(
            SkillOp op, ManagedOpData data, ProjectileSpec spec, ProjectilePool pool,
            SkillProgram program, float[] regF, object[] regObj,
            SkillContext ctx, SkillGraphRunner runner)
        {
            float countVal = data.CountReg  >= 0 ? regF[data.CountReg]  : data.DefaultCount;
            int   count    = Mathf.Max(1, (int)countVal);
            float spread   = data.SpreadReg  >= 0 ? regF[data.SpreadReg]  : data.DefaultSpread;
            float spacing  = data.SpacingReg >= 0 ? regF[data.SpacingReg] : data.DefaultSpacing;

            // Explicit aim target (wired Target Nearest), else the hook/cast target.
            GameObject target = data.TargetReg >= 0 ? regObj[data.TargetReg] as GameObject : ctx.Target;
            // When spawning FROM the hit enemy (HookSource), ctx.Target IS that same enemy.
            // AimFrom(hookEnemy.pos, hookEnemy, fallback) produces a zero vector → wrong direction.
            // Clear the implicit target so we fall through to fallbackDir instead.
            if (data.SpawnOrigin == SpawnOriginMode.HookSource && target == ctx.HookSource)
                target = null;

            bool hasBinding = runner != null && data.SubProgram >= 0 && data.SubProgram < program.SubPrograms.Length;
            float baseDamage = ctx.Stats != null ? ctx.Stats.Damage : ctx.Damage;
            Vector3 fallbackDir = ctx.HasAim ? ctx.AimDirection : ctx.Direction;
            Vector3 spawnPos = ResolveSpawnPos(data, ctx);
            // HookSource origin implies the shot starts inside that entity — never let it self-hit.
            GameObject ignore = data.SpawnOrigin == SpawnOriginMode.HookSource ? ctx.HookSource : null;

            // Per-spawn flight params: a Load Spec override register wins, else the Spec's value.
            // Resolved here while regF is live, then carried into FireSpawn (incl. delayed bursts).
            var flight = new FlightParams
            {
                Speed    = data.SpeedReg    >= 0 ? regF[data.SpeedReg]    : spec.Speed,
                Scale    = data.ScaleReg    >= 0 ? regF[data.ScaleReg]    : spec.Scale,
                Lifetime = data.LifetimeReg >= 0 ? regF[data.LifetimeReg] : spec.Lifetime,
                Homing   = data.HomingReg   >= 0 ? regF[data.HomingReg]   : spec.HomingStrength,
                Bounce   = data.BounceReg   >= 0 ? Mathf.RoundToInt(regF[data.BounceReg]) : spec.BounceCount,
            };

            SpawnFormation(count, spawnPos, target, fallbackDir, spread, spacing, data, spec, flight, baseDamage,
                ctx, program, runner, hasBinding, pool, ignore, runner?.Scheduler);
        }

        // Per-spawn flight values after applying Load Spec overrides. Captured at spawn time so a
        // delayed burst fires with the same resolved values (registers are gone by then).
        internal struct FlightParams
        {
            public float Speed;
            public float Scale;
            public float Lifetime;
            public float Homing;
            public int   Bounce;
        }

        // ------------------------------------------------------------------ Formation helpers --

        private static Vector3 ResolveSpawnPos(ManagedOpData data, SkillContext ctx)
        {
            if (data.SpawnOrigin == SpawnOriginMode.HookSource && ctx.HookSource != null)
                return ctx.HookSource.transform.position;
            return ctx.Origin != null ? ctx.Origin.position : Vector3.zero;
        }

        // Direction from an origin toward a target (flattened to XZ), falling back when there is none.
        private static Vector3 AimFrom(Vector3 origin, GameObject target, Vector3 fallback)
        {
            if (target != null)
            {
                Vector3 d = target.transform.position - origin;
                d.y = 0f;
                if (d.sqrMagnitude > 0.0001f) return d.normalized;
            }
            Vector3 fb = fallback; fb.y = 0f;
            return fb.sqrMagnitude > 0.0001f ? fb.normalized : Vector3.forward;
        }

        private static void SpawnFormation(
            int count, Vector3 spawnPos, GameObject target, Vector3 fallbackDir,
            float spread, float spacing, ManagedOpData data, ProjectileSpec spec, FlightParams flight, float baseDamage,
            SkillContext ctx, SkillProgram program, SkillGraphRunner runner, bool hasBinding,
            ProjectilePool pool, GameObject ignoreEntity, SkillScheduler scheduler)
        {
            Vector3 aim0 = AimFrom(spawnPos, target, fallbackDir);
            Vector3 right = Vector3.Cross(Vector3.up, aim0);
            if (right.sqrMagnitude < 0.0001f) right = Vector3.right;
            else right.Normalize();

            bool burst = data.BurstDelay > 0f && count > 1 && scheduler != null;

            for (int i = 0; i < count; i++)
            {
                Vector3 origin = spawnPos;
                Vector3 dir;

                switch (data.Formation)
                {
                    case ProjectileFormation.Arc:
                    {
                        Vector3 aim = AimFrom(origin, target, fallbackDir);
                        float angle = (count > 1 && spread > 0f) ? ((i / (float)(count - 1)) - 0.5f) * spread : 0f;
                        dir = angle != 0f ? Quaternion.AngleAxis(angle, Vector3.up) * aim : aim;
                        break;
                    }

                    case ProjectileFormation.Scatter:
                    {
                        Vector3 aim = AimFrom(origin, target, fallbackDir);
                        float angle = spread > 0f ? (UnityEngine.Random.value * 2f - 1f) * spread * 0.5f : 0f;
                        dir = angle != 0f ? Quaternion.AngleAxis(angle, Vector3.up) * aim : aim;
                        break;
                    }

                    case ProjectileFormation.Radial:
                    {
                        dir = Quaternion.AngleAxis(360f / count * i, Vector3.up) * aim0;
                        if (dir.sqrMagnitude < 0.001f) dir = Vector3.forward;
                        dir.Normalize();
                        if (spacing > 0f) origin = spawnPos + dir * spacing;
                        break;
                    }

                    case ProjectileFormation.Parallel:
                        origin = spawnPos + right * ((i - (count - 1) * 0.5f) * spacing);
                        dir = aim0;
                        break;

                    default:
                        dir = AimFrom(origin, target, fallbackDir);
                        break;
                }

                if (dir.sqrMagnitude < 0.001f) dir = Vector3.forward;
                dir.Normalize();

                if (burst && i > 0)
                {
                    // Queue delayed shots into the scheduler — no coroutine, no array allocation.
                    scheduler.AddBurst(new PendingSpawn
                    {
                        Dir = dir, Origin = origin, BaseDamage = baseDamage, Source = ctx.User,
                        Program = program, SubProgramIndex = data.SubProgram, Ctx = ctx,
                        Runner = runner, HasBinding = hasBinding,
                        Spec = spec, Flight = flight, Pool = pool, IgnoreEntity = ignoreEntity,
                    }, data.BurstDelay * i);
                }
                else
                {
                    FireSpawn(spec, flight, dir, origin, baseDamage, ctx.User,
                        program, data.SubProgram, ctx, runner, hasBinding, pool, ignoreEntity);
                }
            }
        }

        // Obtains a projectile from the pool, resets its binding, then initializes it.
        // Flight values come from FlightParams (Spec values after Load Spec overrides);
        // everything else (prefab, thresholds, masks, despawn) is the Spec.
        internal static void FireSpawn(
            ProjectileSpec spec, FlightParams flight, Vector3 dir, Vector3 origin,
            float baseDamage, GameObject source,
            SkillProgram program, int subProgramIndex, in SkillContext ctx, SkillGraphRunner runner, bool hasBinding,
            ProjectilePool pool, GameObject ignoreEntity)
        {
            if (pool == null || spec == null) return;

            Quaternion rot = Quaternion.LookRotation(dir, Vector3.up);
            Projectile p = pool.Get(origin, rot);
            if (p == null) return;

            if (hasBinding)
                p.Binding.Reset(program, subProgramIndex, ctx, runner);
            else
                p.Binding.Deactivate();

            p.Initialize(
                source, baseDamage, flight.Speed, flight.Lifetime,
                bounceCount:       flight.Bounce,
                homingStrength:    flight.Homing,
                pool:              pool,
                ignoreEntity:      ignoreEntity,
                despawnOnHit:      spec.DespawnOnHit,
                scale:             flight.Scale,
                timeThreshold:     spec.TimeThreshold,
                distanceThreshold: spec.DistanceThreshold,
                maxDistance:       spec.MaxDistance,
                hitMask:           spec.HitMask,
                solidMask:         spec.SolidMask);
        }

        // ------------------------------------------------------------------ Helpers --

        // Variable read: float backing → the right register per the node's type flags.
        //   Flags bit0 = Bool → int register (0/1); else float register (Float/Int).
        private static void StoreVarGet(SkillOp op, float raw, float[] regF, int[] regI)
        {
            if ((op.Flags & 1) != 0) regI[op.Dst] = raw != 0f ? 1 : 0;
            else                     regF[op.Dst] = raw;
        }

        // Variable write: register → float backing per type flags.
        //   bit0 = Bool (int reg → 0/1), bit1 = Int (round float reg), else Float.
        private static float LoadVarSet(SkillOp op, float[] regF, int[] regI)
        {
            if ((op.Flags & 1) != 0) return regI[op.B] != 0 ? 1f : 0f;
            if ((op.Flags & 2) != 0) return Mathf.Round(regF[op.B]);
            return regF[op.B];
        }

        // Reference point a Target Nearest query searches from: the hit enemy inside a hook,
        // otherwise the caster's muzzle. hasRef is false when neither is available.
        private static Vector3 TargetRefPos(SkillContext ctx, out bool hasRef)
        {
            if (ctx.HookSource != null) { hasRef = true; return ctx.HookSource.transform.position; }
            if (ctx.Origin     != null) { hasRef = true; return ctx.Origin.position; }
            hasRef = false;
            return Vector3.zero;
        }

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

    // ====================================================================== PendingSpawn ==

    /// <summary>
    /// Snapshot of one pending burst projectile. Stored by value in the scheduler's burst list
    /// so no heap allocation is needed per queued shot.
    /// </summary>
    internal struct PendingSpawn
    {
        public Vector3          Dir;
        public Vector3          Origin;
        public float            BaseDamage;
        public GameObject       Source;
        // Binding info — resolved at fire time against the projectile obtained from the pool.
        public SkillProgram     Program;
        public int              SubProgramIndex;
        public SkillContext     Ctx;        // frozen struct snapshot
        public SkillGraphRunner Runner;
        public bool             HasBinding;
        // Spawn info
        public ProjectileSpec   Spec;
        public SkillExecutor.FlightParams Flight;
        public ProjectilePool   Pool;
        public GameObject       IgnoreEntity;
    }

    // ====================================================================== SkillScheduler ==

    /// <summary>
    /// Holds suspended frames parked by <see cref="OpCode.DelayBarrier"/> and
    /// resumes them once their delay elapses. Also processes burst-spawn entries queued
    /// by <see cref="SkillExecutor"/> (replaces the old StartCoroutine path).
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

        private struct BurstEntry
        {
            public PendingSpawn Spawn;
            public float        Remaining;
        }

        private readonly List<Entry>       _entries = new();
        private readonly List<BurstEntry>  _bursts  = new();
        private readonly SkillFramePool    _pool;
        private readonly SkillGraphRunner  _runner;  // may be null (programs without spawners)

        public SkillScheduler(SkillFramePool pool, SkillGraphRunner runner = null)
        {
            _pool   = pool;
            _runner = runner;
        }

        /// <summary>Queues a burst projectile spawn to fire after <paramref name="delaySec"/> seconds.
        /// No allocation — PendingSpawn is a struct stored by value in the pre-allocated list.</summary>
        internal void AddBurst(PendingSpawn spawn, float delaySec)
            => _bursts.Add(new BurstEntry { Spawn = spawn, Remaining = delaySec });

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

            // Process burst-spawn queue — no coroutine, no WaitForSeconds allocation.
            for (int i = _bursts.Count - 1; i >= 0; i--)
            {
                BurstEntry b = _bursts[i];
                b.Remaining -= dt;
                if (b.Remaining > 0f) { _bursts[i] = b; continue; }
                _bursts.RemoveAt(i);
                PendingSpawn s = b.Spawn;
                SkillExecutor.FireSpawn(s.Spec, s.Flight, s.Dir, s.Origin, s.BaseDamage, s.Source,
                    s.Program, s.SubProgramIndex, s.Ctx, s.Runner, s.HasBinding, s.Pool, s.IgnoreEntity);
            }
        }
    }
}

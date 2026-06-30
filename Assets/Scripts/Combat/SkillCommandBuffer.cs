using System.Collections.Generic;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.LowLevel;
using UnityEngine.PlayerLoop;

namespace ARPG
{
    /// <summary>
    /// Dual command buffer for the skill simulation layer.
    ///
    /// During Update, the VM enqueues:
    ///  • <see cref="SimCmd"/> — blittable mutations routed to two queues:
    ///    - Burst queue (DealDamage, Heal): drained by <see cref="ProcessDamageJob"/>
    ///      under <c>[BurstCompile]</c> at the flush point.
    ///    - Managed queue (ApplyStatus, RemoveStatus): drained on the main thread
    ///      because <see cref="StatusController"/> is a managed type.
    ///  • <see cref="ViewCmd"/> — managed presentation commands (animation, VFX, die).
    ///    Stored in a <c>List</c> because they carry Object refs.
    ///
    /// The custom PlayerLoop system <c>SkillSimFlush</c> — inserted at the end of
    /// the <see cref="Update"/> phase — drains all queues in order:
    ///   1. Burst job: DealDamage/Heal → writes native arrays; outputs newly-dead indices.
    ///   2. Main thread: newly-dead indices → enqueue ViewCmd.Die.
    ///   3. Main thread: ApplyStatus/RemoveStatus → StatusController.
    ///   4. Main thread: ViewCmds → MonoViews (presentation).
    /// </summary>
    public static class SkillCommandBuffer
    {
        // ── Damage event log (main-thread ring buffer; HUD reads this) ────────
        public struct DmgLogEntry
        {
            public int   TargetIndex;
            public float Amount;
            public float GameTime;
        }

        private const int DmgLogSize = 32;
        private static readonly DmgLogEntry[] s_dmgLog = new DmgLogEntry[DmgLogSize];
        private static int s_dmgLogHead; // total events ever written; index = head % DmgLogSize

        public static int DmgLogHead => s_dmgLogHead;
        public static DmgLogEntry GetDmgLogEntry(int i) => s_dmgLog[((i % DmgLogSize) + DmgLogSize) % DmgLogSize];

        // DealDamage and Heal only — Burst job reads and empties this.
        private static NativeQueue<SimCmd> s_burstCmds;
        // ApplyStatus and RemoveStatus — drained managed (StatusController is managed).
        private static NativeQueue<SimCmd> s_managedSimCmds;
        private static readonly List<ViewCmd> s_viewCmds = new(32);
        // Newly-dead entity slot indices written by the Burst job; read on main thread.
        private static NativeList<int> s_newlyDead;

        // ── Init / shutdown ───────────────────────────────────────────────────

        static SkillCommandBuffer()
        {
            s_burstCmds      = new NativeQueue<SimCmd>(Allocator.Persistent);
            s_managedSimCmds = new NativeQueue<SimCmd>(Allocator.Persistent);
            s_newlyDead      = new NativeList<int>(16, Allocator.Persistent);
            RegisterShutdown();
        }

        private static void RegisterShutdown()
        {
#if UNITY_EDITOR
            UnityEditor.EditorApplication.quitting += Dispose;
            // Free the Persistent native queues before a domain reload so they don't leak across
            // domains (the static ctor re-allocates fresh in the new domain).
            UnityEditor.AssemblyReloadEvents.beforeAssemblyReload += Dispose;
            UnityEditor.EditorApplication.playModeStateChanged += state =>
            {
                if (state == UnityEditor.PlayModeStateChange.EnteredEditMode) Clear();
            };
#else
            Application.quitting += Dispose;
#endif
        }

        private static void Dispose()
        {
            if (s_burstCmds.IsCreated)      s_burstCmds.Dispose();
            if (s_managedSimCmds.IsCreated)  s_managedSimCmds.Dispose();
            if (s_newlyDead.IsCreated)       s_newlyDead.Dispose();
        }

        private static void Clear()
        {
            if (s_burstCmds.IsCreated)     s_burstCmds.Clear();
            if (s_managedSimCmds.IsCreated) s_managedSimCmds.Clear();
            s_newlyDead.Clear();
            s_viewCmds.Clear();
            s_dmgLogHead = 0;
        }

        // ── Enqueue ───────────────────────────────────────────────────────────

        /// <summary>
        /// Routes a simulation command to the appropriate queue.
        /// DealDamage/Heal → Burst queue; ApplyStatus/RemoveStatus → managed queue.
        /// </summary>
        public static void Enqueue(SimCmd cmd)
        {
            switch (cmd.Type)
            {
                case SimCmdType.DealDamage:
#if UNITY_EDITOR || DEVELOPMENT_BUILD
                    // Debug HUD ring buffer — editor/dev only so shipping builds pay nothing.
                    s_dmgLog[s_dmgLogHead % DmgLogSize] = new DmgLogEntry
                    {
                        TargetIndex = cmd.TargetIndex,
                        Amount      = cmd.Amount,
                        GameTime    = UnityEngine.Time.realtimeSinceStartup,
                    };
                    s_dmgLogHead++;
#endif
                    s_burstCmds.Enqueue(cmd);
                    break;
                case SimCmdType.Heal:
                    s_burstCmds.Enqueue(cmd);
                    break;
                default:
                    s_managedSimCmds.Enqueue(cmd);
                    break;
            }
        }

        /// <summary>Enqueue a managed presentation command. Call from the VM hot path.</summary>
        public static void Enqueue(ViewCmd cmd) => s_viewCmds.Add(cmd);

        // ── Flush ─────────────────────────────────────────────────────────────

        /// <summary>
        /// Called by the <c>SkillSimFlush</c> PlayerLoop system at the end of Update.
        /// </summary>
        public static void Flush()
        {
            FlushBurstSim();
            FlushManagedSim();
            FlushView();
        }

        private static void FlushBurstSim()
        {
            if (s_burstCmds.Count == 0) return;

            CombatWorld.GetNativeData(
                out NativeArray<float> currentHealth,
                out NativeArray<float> maxHealth,
                out NativeArray<bool>  isDead);

            s_newlyDead.Clear();
            new ProcessDamageJob
            {
                Cmds          = s_burstCmds,
                CurrentHealth = currentHealth,
                MaxHealth     = maxHealth,
                IsDead        = isDead,
                NewlyDead     = s_newlyDead,
            }.Run();  // synchronous Burst-compiled execution on the main thread

            // Death notifications can't be enqueued from Burst — do it here after the job.
            for (int i = 0; i < s_newlyDead.Length; i++)
            {
                EntityId id = CombatWorld.GetEntityAt(s_newlyDead[i]);
                if (id.IsValid)
                    s_viewCmds.Add(ViewCmd.Die(id));
            }
        }

        private static void FlushManagedSim()
        {
            while (s_managedSimCmds.TryDequeue(out SimCmd cmd))
            {
                EntityId id = cmd.Target;
                switch (cmd.Type)
                {
                    case SimCmdType.ApplyStatus:
                    {
                        StatusController sc = CombatWorld.GetStatuses(id);
                        if (sc != null)
                        {
                          
                            // Snapshot DoTs resolve their per-tick damage from the owner's
                            // damage now, at application; live DoTs resolve it each tick.
                            float snapshot = cmd.Mode == DotMode.Snapshot
                                ? cmd.DotFraction * CombatWorld.BaseDamage(cmd.Source)
                                : 0f;

                            sc.Apply(new StatusInstance(
                                cmd.Tag, cmd.Duration, cmd.Stacking,
                                cmd.Mode, cmd.DotFraction, snapshot, cmd.Source, cmd.DotInterval,
                                cmd.MaxStacks, cmd.HasLinkedMod, cmd.LinkedStat, cmd.LinkedPerStack));
                        }
                    else
                        {
                            Debug.LogWarning($"[FlushManagedSim] ApplyStatus: no StatusController for entity {id.Index} — add one to the target.");
                        }
                        break;
                    }
                    case SimCmdType.RemoveStatus:
                    {
                        StatusController sc = CombatWorld.GetStatuses(id);
                        sc?.Remove(cmd.Tag);
                        break;
                    }
                    case SimCmdType.AddModifier:
                        CombatWorld.AddModifier(id, cmd.Stat, cmd.Amount, cmd.Mult, cmd.SourceId);
                        break;
                    case SimCmdType.RemoveModifier:
                        CombatWorld.RemoveModifier(id, cmd.Stat, cmd.SourceId);
                        break;
                }
            }
        }

        private static void FlushView()
        {
            for (int i = 0; i < s_viewCmds.Count; i++)
            {
                ViewCmd cmd = s_viewCmds[i];
                switch (cmd.Type)
                {
                    case ViewCmdType.Die:
                    {
                        Health h = CombatWorld.GetHealthView(cmd.Source);
                        h?.OnWorldDeath();
                        break;
                    }
                    case ViewCmdType.PlayAnimation:
                    {
                        GameObject go = CombatWorld.GetGameObject(cmd.Source);
                        if (go != null)
                        {
                            // NEED TO BE CACHED: GetComponentInChildren<Animator>() runs per animation
                            // command. Move the Animator ref into the planned managed view-cache
                            // (alongside CombatWorld's Health/Stats/Status view refs) once it exists.
                            Animator anim = go.GetComponentInChildren<Animator>();
                            if (anim != null)
                            {
                                if (cmd.IsBool)
                                    anim.SetBool(cmd.AnimTrigger, cmd.BoolValue);
                                else if (!string.IsNullOrEmpty(cmd.AnimTrigger))
                                    anim.SetTrigger(cmd.AnimTrigger);
                            }
                        }
                        break;
                    }
                    case ViewCmdType.SpawnVfx:
                    {
                        if (cmd.VfxPrefab == null) break;
                        GameObject vfx = Object.Instantiate(cmd.VfxPrefab, cmd.VfxPosition, cmd.VfxRotation);
                        if (cmd.AttachToUser)
                        {
                            GameObject userGo = CombatWorld.GetGameObject(cmd.Source);
                            if (userGo != null)
                                vfx.transform.SetParent(userGo.transform, worldPositionStays: true);
                        }
                        if (cmd.Lifetime > 0f)
                            Object.Destroy(vfx, cmd.Lifetime);
                        break;
                    }
                    case ViewCmdType.ForceMoveStart:
                    {
                        GameObject go = CombatWorld.GetGameObject(cmd.Source);
                        // NEED TO BE CACHED: GetComponentInParent<SimpleArpgController>() runs per
                        // force-move command. Cache the controller ref in the planned managed view-cache.
                        go?.GetComponentInParent<SimpleArpgController>()?.AddForcedMove(cmd.MoveDirection);
                        break;
                    }
                    case ViewCmdType.ForceMoveStop:
                    {
                        GameObject go = CombatWorld.GetGameObject(cmd.Source);
                        // NEED TO BE CACHED: see ForceMoveStart above.
                        go?.GetComponentInParent<SimpleArpgController>()?.RemoveForcedMove();
                        break;
                    }
                }
            }
            s_viewCmds.Clear();
        }

        // ── Burst job ─────────────────────────────────────────────────────────

        /// <summary>
        /// Drains DealDamage and Heal commands directly into the CombatWorld native arrays.
        /// Burst-compiled, runs synchronously on the main thread via IJob.Run().
        /// Newly-dead entity indices are written to <see cref="NewlyDead"/> so the
        /// caller can enqueue ViewCmd.Die on the main thread after completion.
        /// </summary>
        [BurstCompile]
        private struct ProcessDamageJob : IJob
        {
            public NativeQueue<SimCmd>         Cmds;
            public NativeArray<float>          CurrentHealth;
            [ReadOnly] public NativeArray<float> MaxHealth;
            public NativeArray<bool>           IsDead;
            public NativeList<int>             NewlyDead;

            public void Execute()
            {
                while (Cmds.TryDequeue(out SimCmd cmd))
                {
                    int idx = cmd.TargetIndex;
                    if (idx <= 0) continue;

                    switch (cmd.Type)
                    {
                        case SimCmdType.DealDamage:
                        {
                            float hp = math.max(CurrentHealth[idx] - cmd.Amount, 0f);
                            CurrentHealth[idx] = hp;
                            if (hp <= 0f && !IsDead[idx])
                            {
                                IsDead[idx] = true;
                                NewlyDead.Add(idx);
                            }
                            break;
                        }
                        case SimCmdType.Heal:
                            CurrentHealth[idx] = math.min(CurrentHealth[idx] + cmd.Amount, MaxHealth[idx]);
                            break;
                    }
                }
            }
        }

        // ── PlayerLoop installation ───────────────────────────────────────────

        /// <summary>
        /// Inserts <c>SkillSimFlush</c> as the last sub-system of the <see cref="Update"/>
        /// PlayerLoop phase so it runs after all MonoBehaviour.Update() calls,
        /// before LateUpdate and before the next frame's FixedUpdate.
        /// </summary>
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void InstallPlayerLoop()
        {
            PlayerLoopSystem loop = PlayerLoop.GetCurrentPlayerLoop();
            if (TryInsertAfterUpdate(ref loop))
                PlayerLoop.SetPlayerLoop(loop);
            else
                Debug.LogWarning("[SkillCommandBuffer] Failed to insert SkillSimFlush into PlayerLoop.");
        }

        private static bool TryInsertAfterUpdate(ref PlayerLoopSystem root)
        {
            PlayerLoopSystem[] top = root.subSystemList;
            for (int i = 0; i < top.Length; i++)
            {
                if (top[i].type != typeof(Update)) continue;

                PlayerLoopSystem[] subs = top[i].subSystemList;
                var newSubs = new PlayerLoopSystem[subs.Length + 1];
                subs.CopyTo(newSubs, 0);
                newSubs[newSubs.Length - 1] = new PlayerLoopSystem
                {
                    type           = typeof(SkillSimFlushMarker),
                    updateDelegate = Flush,
                };
                top[i].subSystemList = newSubs;
                root.subSystemList   = top;
                return true;
            }
            return false;
        }

        private struct SkillSimFlushMarker { }
    }
}

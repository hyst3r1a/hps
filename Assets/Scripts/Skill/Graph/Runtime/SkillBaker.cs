using System.Collections.Generic;
using UnityEngine;

namespace ARPG.Graph
{
    /// <summary>
    /// Compiles a <see cref="SkillGraphAsset"/> into an immutable
    /// <see cref="SkillProgram"/>. Edit-time only — the baker may allocate freely,
    /// but it dispatches on node types with pattern matching (is / switch),
    /// never System.Reflection / Activator / GetType, so it stays in lockstep with
    /// the node contract without runtime cost.
    ///
    /// Encoding overview
    /// -----------------
    /// • Flow is linearised depth-first. Each EventNode marks an entry op index in
    ///   <see cref="SkillProgram.EntryByTrigger"/>, then emits its flow subtree,
    ///   then a <see cref="OpCode.Halt"/>.
    /// • Data inputs are emitted on demand into SSA-style float registers and
    ///   memoised by node guid, so an identical data subtree compiles once.
    /// • DelayNode → Const + DelayBarrier (backpatched resume pc).
    /// • BranchNode → EmitCondition + BranchIfZero + scoped true path + Jump + false path.
    /// • SpawnProjectileNode → Op_SpawnProjectile, with the referenced SubGraph baked
    ///   into SubPrograms[] and its hook entries stored in SubProgramRef.HookEntry.
    /// </summary>
    public static class SkillBaker
    {
        // ------------------------------------------------------------------ Builder --

        private sealed class Builder
        {
            public readonly List<SkillOp>        Ops        = new();
            public readonly List<float>          ConstF     = new();
            public readonly List<int>            ConstI     = new();
            public readonly List<ManagedOpData>  Managed    = new();
            public readonly List<SubProgramRef>  SubPrograms = new();

            // Adjacency maps for the current graph.
            public Dictionary<(string, string), List<(string node, string port)>> OutEdges = new();
            public Dictionary<(string, string), (string node, string port)>       InEdges  = new();
            public Dictionary<string, SkillNode>                                  NodesByGuid = new();

            // Data register memoisation: node guid -> float register.
            // Cleared per-entry and per-branch scope via EmitFlowScoped.
            public readonly Dictionary<string, int> DataReg = new();

            // Pool slot assignment: node guid -> slot index in SkillProgram.Pools[].
            // Pre-assigned before any trigger is baked so both OnInit and OnActivate
            // see the same slot indices regardless of which EventNode is emitted first.
            public readonly Dictionary<string, int> PoolSlots = new();

            // Persistent variable slot assignment: name -> slot index.
            // Skill vars: shared across all activations on one entity (runner.GetSkillVars).
            // Projectile vars: per-projectile instance (ProjectileBinding.PersistentF).
            // Slots are assigned lazily in first-encountered order as nodes are baked.
            public readonly Dictionary<string, int> SkillVarSlots = new();
            public readonly Dictionary<string, int> ProjVarSlots  = new();

            public int RegCountF;
            public int RegCountI;
            public int RegCountObj;

            public int NextRegF() => RegCountF++;
            public int NextRegI() => RegCountI++;
            public int NextRegObj() => RegCountObj++;

            public int AddConstF(float v)
            {
                for (int i = 0; i < ConstF.Count; i++)
                    if (ConstF[i] == v) return i;
                ConstF.Add(v);
                return ConstF.Count - 1;
            }

            public int Emit(SkillOp op)
            {
                Ops.Add(op);
                return Ops.Count - 1;
            }
        }

        // ------------------------------------------------------------------ Bake ---

        public static SkillProgram Bake(SkillGraphAsset asset)
        {
            var b = new Builder();

            int triggerCount = System.Enum.GetValues(typeof(SkillTrigger)).Length;
            var entryByTrigger = new int[triggerCount];
            for (int i = 0; i < triggerCount; i++)
                entryByTrigger[i] = -1;

            if (asset == null)
            {
                return new SkillProgram(
                    new SkillOp[] { new SkillOp(OpCode.Halt) },
                    System.Array.Empty<float>(), System.Array.Empty<int>(),
                    entryByTrigger, System.Array.Empty<ManagedOpData>(),
                    System.Array.Empty<SubProgramRef>(),
                    0, 0, 0, "Skill", 0f, 1, SkillTargeting.Forward);
            }

            IndexGraph(b, asset.Nodes, asset.Edges);

            // Pre-assign a pool slot to every CreateObjectPoolNode so both OnInit and
            // OnActivate triggers reference the same slot indices regardless of emission order.
            int poolCount = 0;
            for (int i = 0; i < asset.Nodes.Count; i++)
                if (asset.Nodes[i] is CreateObjectPoolNode)
                    b.PoolSlots[asset.Nodes[i].Guid] = poolCount++;

            // Emit one entry program per EventNode.
            for (int i = 0; i < asset.Nodes.Count; i++)
            {
                if (asset.Nodes[i] is EventNode ev)
                {
                    int trig = (int)ev.Trigger;
                    if (trig < 0 || trig >= triggerCount) continue;

                    // Reset data memo per entry so registers don't leak across
                    // independently-entered programs.
                    b.DataReg.Clear();
                    entryByTrigger[trig] = b.Ops.Count;

                    SkillNode root = FirstFlowTarget(b, ev.Guid, "out");
                    EmitFlow(b, root);
                    b.Emit(new SkillOp(OpCode.Halt));
                }
            }

            if (b.Ops.Count == 0)
                b.Emit(new SkillOp(OpCode.Halt));

            return new SkillProgram(
                b.Ops.ToArray(),
                b.ConstF.ToArray(),
                b.ConstI.ToArray(),
                entryByTrigger,
                b.Managed.ToArray(),
                b.SubPrograms.ToArray(),
                b.RegCountF,
                b.RegCountI,
                b.RegCountObj,
                asset.Id,
                asset.Cooldown,
                asset.MaxCharges,
                asset.Targeting,
                poolCount,
                b.SkillVarSlots.Count,
                b.ProjVarSlots.Count);
        }

        // ------------------------------------------------------------------ Load --

        /// <summary>
        /// Runtime program loader. Prefers the asset's pre-baked program
        /// (<see cref="SkillGraphAsset.Baked"/>) and rehydrates it via
        /// <see cref="SkillProgram.FromBaked"/> — no runtime baking. Falls back to
        /// <see cref="Bake"/> when the asset was never baked (dev/authoring path).
        /// </summary>
        public static SkillProgram Load(SkillGraphAsset asset)
        {
            if (asset == null) return null;
            SkillProgram fromBaked = SkillProgram.FromBaked(asset.Baked);
            if (fromBaked != null) return fromBaked;

            UnityEngine.Debug.LogWarning(
                $"[SkillBaker] '{asset.name}' has no baked program — baking at runtime. " +
                "Use 'Bake & Save' in the Skill Graph window or 'ARPG/Rebake All Skills' to ship pre-baked.");
            return Bake(asset);
        }

        // ------------------------------------------------------------------ BakeToAsset --

        /// <summary>
        /// Bakes <paramref name="asset"/> and converts the result into a serializable
        /// <see cref="BakedSkillProgram"/>: every managed reference in the program's
        /// <see cref="ManagedOpData"/> is interned (dedup by reference) into a side-table
        /// and replaced by an index. <paramref name="sourceHash"/> is stored verbatim so
        /// the editor can detect a stale bake. Runtime-pure — no UnityEditor dependency;
        /// the editor layer computes the hash and persists the result.
        /// </summary>
        public static BakedSkillProgram BakeToAsset(SkillGraphAsset asset, string sourceHash)
        {
            SkillProgram p = Bake(asset);
            return ToBaked(p, sourceHash);
        }

        private static BakedSkillProgram ToBaked(SkillProgram p, string sourceHash)
        {
            var assets  = new List<UnityEngine.Object>();
            var strings = new List<string>();

            var managed = new ManagedOpDataBlittable[p.Managed.Length];
            for (int i = 0; i < p.Managed.Length; i++)
            {
                ManagedOpData m = p.Managed[i];
                managed[i] = new ManagedOpDataBlittable
                {
                    PrefabRef = Intern(assets,  m.Prefab),
                    AssetRef  = Intern(assets,  m.Asset),
                    SpecRef   = Intern(assets,  m.Spec),
                    StringRef = InternString(strings, m.LogMessage),

                    SubProgram      = m.SubProgram,
                    DefaultLifetime = m.DefaultLifetime,
                    DefaultSpread   = m.DefaultSpread,
                    DefaultCount    = m.DefaultCount,
                    Formation       = m.Formation,
                    BurstDelay      = m.BurstDelay,
                    DefaultSpacing  = m.DefaultSpacing,
                    CountReg        = m.CountReg,
                    SpreadReg       = m.SpreadReg,
                    SpacingReg      = m.SpacingReg,
                    TargetReg       = m.TargetReg,
                    SpawnOrigin     = m.SpawnOrigin,

                    ApplyTag      = m.ApplyTag,
                    Stacking      = m.Stacking,
                    ApplyToTarget = m.ApplyToTarget,

                    MaxStacks      = m.MaxStacks,
                    DotMode        = m.DotMode,
                    DotFraction    = m.DotFraction,
                    DotInterval    = m.DotInterval,
                    HasLinkedMod   = m.HasLinkedMod,
                    LinkedStat     = m.LinkedStat,
                    LinkedPerStack = m.LinkedPerStack,

                    RemoveTag        = m.RemoveTag,
                    RemoveFromTarget = m.RemoveFromTarget,

                    PoolCapacity = m.PoolCapacity,
                    PoolGrowStep = m.PoolGrowStep,
                    PoolSlot     = m.PoolSlot,

                    IntA   = m.IntA,
                    FloatA = m.FloatA,
                    FloatB = m.FloatB,
                };
            }

            return new BakedSkillProgram
            {
                FormatVersion  = BakedSkillProgram.CurrentFormatVersion,

                Ops            = p.Ops,
                ConstF         = p.ConstF,
                ConstI         = p.ConstI,
                EntryByTrigger = p.EntryByTrigger,
                Managed        = managed,
                SubPrograms    = p.SubPrograms,

                Assets  = assets.ToArray(),
                Strings = strings.ToArray(),

                RegCountF   = p.RegCountF,
                RegCountI   = p.RegCountI,
                RegCountObj = p.RegCountObj,
                PoolCount   = p.Pools.Length,

                PersistentCount           = p.PersistentCount,
                ProjectilePersistentCount = p.ProjectilePersistentCount,

                Id         = p.Id,
                Cooldown   = p.Cooldown,
                MaxCharges = p.MaxCharges,
                Targeting  = p.Targeting,

                SourceHash = sourceHash,
            };
        }

        // Intern a managed ref into a side-table, dedup by reference. -1 for null.
        private static int Intern<T>(List<T> table, T value) where T : class
        {
            if (value == null) return -1;
            for (int i = 0; i < table.Count; i++)
                if (ReferenceEquals(table[i], value)) return i;
            table.Add(value);
            return table.Count - 1;
        }

        // Strings dedup by value (not reference) so identical log messages share a slot.
        private static int InternString(List<string> table, string value)
        {
            if (value == null) return -1;
            for (int i = 0; i < table.Count; i++)
                if (table[i] == value) return i;
            table.Add(value);
            return table.Count - 1;
        }

        // ------------------------------------------------------------------ Adjacency --

        private static void IndexGraph(
            Builder b,
            List<SkillNode> nodes,
            List<NodeEdge> edges)
        {
            b.NodesByGuid.Clear();
            b.OutEdges.Clear();
            b.InEdges.Clear();

            for (int i = 0; i < nodes.Count; i++)
            {
                SkillNode n = nodes[i];
                if (n != null) b.NodesByGuid[n.Guid] = n;
            }

            for (int i = 0; i < edges.Count; i++)
            {
                NodeEdge e = edges[i];
                var fromKey = (e.FromNode, e.FromPort);
                if (!b.OutEdges.TryGetValue(fromKey, out var list))
                {
                    list = new List<(string, string)>();
                    b.OutEdges[fromKey] = list;
                }
                list.Add((e.ToNode, e.ToPort));

                var toKey = (e.ToNode, e.ToPort);
                if (!b.InEdges.ContainsKey(toKey))
                    b.InEdges[toKey] = (e.FromNode, e.FromPort);
            }
        }

        // ------------------------------------------------------------------ Hook chains --

        /// <summary>
        /// Bakes all hook chains wired to <paramref name="spn"/>'s hook output ports
        /// into the shared op array and returns a <see cref="SubProgramRef"/> whose
        /// <see cref="SubProgramRef.HookEntry"/> table maps each <see cref="ProjectileHook"/>
        /// to its start op index (-1 = no handler).
        ///
        /// Hook chains are independent execution contexts — each chain starts with a fresh
        /// DataReg so register memoisation from the main flow cannot bleed in. The
        /// main-flow DataReg is saved before baking hooks and restored afterwards.
        /// </summary>
        private static int BakeHookChains(Builder b, SpawnProjectileNode spn)
        {
            var savedDataReg = new Dictionary<string, int>(b.DataReg);

            int hookCount   = System.Enum.GetValues(typeof(ProjectileHook)).Length;
            int[] hookEntry = new int[hookCount];
            for (int i = 0; i < hookCount; i++) hookEntry[i] = -1;

            // The hook chains are emitted inline into the shared op array but must
            // NOT be entered by the main sequential flow — they are only called via
            // SkillGraphRunner.RunHook. Emit a forward Jump first and backpatch it
            // to land immediately after the last hook Halt.
            int skipJumpIdx = b.Emit(new SkillOp(OpCode.Jump, a: 0)); // target backpatched below
            int opStart     = b.Ops.Count; // first actual hook op

            foreach (ProjectileHook hookType in System.Enum.GetValues(typeof(ProjectileHook)))
            {
                SkillNode linked = FirstFlowTarget(b, spn.Guid, HookPortId(hookType));
                if (linked is not ProjectileHookNode hookNode) continue;

                b.DataReg.Clear();
                hookEntry[(int)hookType] = b.Ops.Count;
                EmitFlow(b, FirstFlowTarget(b, hookNode.Guid, "out"));
                b.Emit(new SkillOp(OpCode.Halt));
            }

            // Backpatch: the skip jump lands right after the last hook Halt so main
            // flow resumes at Op_SpawnProjectile's data inputs.
            int afterHooks      = b.Ops.Count;
            SkillOp skipJump    = b.Ops[skipJumpIdx];
            skipJump.A          = afterHooks;
            b.Ops[skipJumpIdx]  = skipJump;

            // Restore main-flow DataReg.
            b.DataReg.Clear();
            foreach (var kv in savedDataReg) b.DataReg[kv.Key] = kv.Value;

            if (afterHooks == opStart)
                return -1; // no hooks wired; skip Jump is a harmless +1 no-op

            int subProgIdx = b.SubPrograms.Count;
            b.SubPrograms.Add(new SubProgramRef
            {
                OpStart     = opStart,
                HookEntry   = hookEntry,
                RegCountF   = b.RegCountF,
                RegCountI   = b.RegCountI,
                RegCountObj = b.RegCountObj,
            });
            return subProgIdx;
        }

        /// <summary>Hook-chain baking for <see cref="SpawnProjectileFromPoolNode"/> —
        /// same logic as <see cref="BakeHookChains"/> but reads the node GUID from the
        /// pooled spawn variant.</summary>
        private static int BakeHookChainsFromPool(Builder b, SpawnProjectileFromPoolNode spfp)
        {
            var savedDataReg = new Dictionary<string, int>(b.DataReg);

            int hookCount   = System.Enum.GetValues(typeof(ProjectileHook)).Length;
            int[] hookEntry = new int[hookCount];
            for (int i = 0; i < hookCount; i++) hookEntry[i] = -1;

            int skipJumpIdx = b.Emit(new SkillOp(OpCode.Jump, a: 0));
            int opStart     = b.Ops.Count;

            foreach (ProjectileHook hookType in System.Enum.GetValues(typeof(ProjectileHook)))
            {
                SkillNode linked = FirstFlowTarget(b, spfp.Guid, HookPortId(hookType));
                if (linked is not ProjectileHookNode hookNode) continue;

                b.DataReg.Clear();
                hookEntry[(int)hookType] = b.Ops.Count;
                EmitFlow(b, FirstFlowTarget(b, hookNode.Guid, "out"));
                b.Emit(new SkillOp(OpCode.Halt));
            }

            int afterHooks     = b.Ops.Count;
            SkillOp skipJump   = b.Ops[skipJumpIdx];
            skipJump.A         = afterHooks;
            b.Ops[skipJumpIdx] = skipJump;

            b.DataReg.Clear();
            foreach (var kv in savedDataReg) b.DataReg[kv.Key] = kv.Value;

            if (afterHooks == opStart) return -1;

            int subProgIdx = b.SubPrograms.Count;
            b.SubPrograms.Add(new SubProgramRef
            {
                OpStart     = opStart,
                HookEntry   = hookEntry,
                RegCountF   = b.RegCountF,
                RegCountI   = b.RegCountI,
                RegCountObj = b.RegCountObj,
            });
            return subProgIdx;
        }

        /// <summary>
        /// Bakes the single OnHit hook chain wired to <paramref name="msn"/>'s
        /// "hookOnHit" output port into the shared op array and returns a
        /// <see cref="SubProgramRef"/> index (HookEntry[0] = MeleeHook.OnHit).
        /// Returns -1 when no <see cref="MeleeHitHookNode"/> is wired.
        /// </summary>
        private static int BakeMeleeHookChain(Builder b, MeleeSwingNode msn)
        {
            SkillNode linked = FirstFlowTarget(b, msn.Guid, "hookOnHit");
            if (linked is not MeleeHitHookNode hookNode) return -1;

            var savedDataReg = new Dictionary<string, int>(b.DataReg);

            int skipJumpIdx = b.Emit(new SkillOp(OpCode.Jump, a: 0));
            int opStart     = b.Ops.Count;

            b.DataReg.Clear();
            int onHitEntry = b.Ops.Count;
            EmitFlow(b, FirstFlowTarget(b, hookNode.Guid, "out"));
            b.Emit(new SkillOp(OpCode.Halt));

            int afterHook      = b.Ops.Count;
            SkillOp skipJump   = b.Ops[skipJumpIdx];
            skipJump.A         = afterHook;
            b.Ops[skipJumpIdx] = skipJump;

            b.DataReg.Clear();
            foreach (var kv in savedDataReg) b.DataReg[kv.Key] = kv.Value;

            if (afterHook == opStart) return -1;

            int subProgIdx = b.SubPrograms.Count;
            b.SubPrograms.Add(new SubProgramRef
            {
                OpStart     = opStart,
                HookEntry   = new[] { onHitEntry },   // index 0 = MeleeHook.OnHit
                RegCountF   = b.RegCountF,
                RegCountI   = b.RegCountI,
                RegCountObj = b.RegCountObj,
            });
            return subProgIdx;
        }

        // Map ProjectileHook enum value to the SpawnProjectileNode output port id.
        private static string HookPortId(ProjectileHook hook) => hook switch
        {
            ProjectileHook.OnHit                 => "hookOnHit",
            ProjectileHook.OnMiss                => "hookOnMiss",
            ProjectileHook.OnMaxDistanceReached  => "hookOnMaxDistance",
            ProjectileHook.OnDistanceTraveled    => "hookOnDistanceTraveled",
            ProjectileHook.OnTimeTraveled        => "hookOnTimeTraveled",
            _                                    => hook.ToString(),
        };

        // ------------------------------------------------------------------ Flow --

        /// <summary>
        /// Emits a flow subtree in an isolated data-memoisation scope so registers
        /// produced inside a mutually-exclusive branch cannot be read by its sibling.
        /// </summary>
        private static void EmitFlowScoped(Builder b, SkillNode node)
        {
            var preexisting = new HashSet<string>(b.DataReg.Keys);
            EmitFlow(b, node);

            if (b.DataReg.Count == preexisting.Count) return;

            var added = new List<string>();
            foreach (string key in b.DataReg.Keys)
                if (!preexisting.Contains(key)) added.Add(key);
            for (int i = 0; i < added.Count; i++)
                b.DataReg.Remove(added[i]);
        }

        private static void EmitFlow(Builder b, SkillNode node)
        {
            while (node != null)
            {
                switch (node)
                {
                    // -- Hot inline effect nodes (no virtual call at runtime) --

                    case DealDamageNode dmgNode:
                    {
                        // Multiplier comes from the data port when connected; otherwise
                        // we bake the default constant directly into its own register so
                        // the executor never needs a fallback branch.
                        int multReg = IsPortConnected(b, dmgNode.Guid, "multiplier")
                            ? EmitDataInput(b, dmgNode.Guid, "multiplier")
                            : EmitConstReg(b, dmgNode.DefaultMultiplier);
                        int mi = b.Managed.Count;
                        b.Managed.Add(new ManagedOpData { SubProgram = -1 });
                        b.Emit(new SkillOp(OpCode.Op_DealDamage, dst: 0, a: mi, b: multReg));
                        node = FirstFlowTarget(b, node.Guid, "out");
                        continue;
                    }

                    case ApplyStatusNode applyNode:
                    {
                        int durReg = IsPortConnected(b, applyNode.Guid, "duration")
                            ? EmitDataInput(b, applyNode.Guid, "duration")
                            : EmitConstReg(b, applyNode.DefaultDuration);
                        int mi = b.Managed.Count;
                        b.Managed.Add(new ManagedOpData
                        {
                            ApplyTag      = applyNode.Tag,
                            Stacking      = applyNode.Stacking,
                            ApplyToTarget = applyNode.ApplyToTarget,

                            MaxStacks      = applyNode.MaxStacks,
                            DotMode        = applyNode.Mode,
                            DotFraction    = applyNode.DotFraction,
                            DotInterval    = applyNode.DotInterval,
                            HasLinkedMod   = applyNode.UseLinkedModifier,
                            LinkedStat     = applyNode.LinkedStat,
                            LinkedPerStack = applyNode.LinkedPerStack,

                            SubProgram    = -1,
                        });
                        b.Emit(new SkillOp(OpCode.Op_ApplyStatus, dst: 0, a: mi, b: durReg));
                        node = FirstFlowTarget(b, node.Guid, "out");
                        continue;
                    }

                    case RemoveStatusNode removeNode:
                    {
                        int mi = b.Managed.Count;
                        b.Managed.Add(new ManagedOpData
                        {
                            RemoveTag        = removeNode.Tag,
                            RemoveFromTarget = removeNode.RemoveFromTarget,
                            SubProgram       = -1,
                        });
                        b.Emit(new SkillOp(OpCode.Op_RemoveStatus, dst: 0, a: mi));
                        node = FirstFlowTarget(b, node.Guid, "out");
                        continue;
                    }

                    // -- Presentation / control nodes (enqueue ViewCmd; no virtual call) --

                    case PlayAnimationNode anim:
                    {
                        int mi = b.Managed.Count;
                        b.Managed.Add(new ManagedOpData
                        {
                            LogMessage = anim.Parameter,
                            SubProgram = -1,
                        });
                        ushort flags = (ushort)((anim.IsBool ? 1 : 0) | (anim.Value ? 2 : 0));
                        b.Emit(new SkillOp(OpCode.Op_PlayAnimation, dst: 0, a: mi, flags: flags));
                        node = FirstFlowTarget(b, node.Guid, "out");
                        continue;
                    }

                    case SpawnVfxNode vfx:
                    {
                        int mi = b.Managed.Count;
                        b.Managed.Add(new ManagedOpData
                        {
                            Asset           = vfx.VfxPrefab,
                            DefaultLifetime = vfx.Lifetime,
                            SubProgram      = -1,
                        });
                        ushort flags = (ushort)(vfx.AttachToUser ? 1 : 0);
                        b.Emit(new SkillOp(OpCode.Op_SpawnVfx, dst: 0, a: mi, flags: flags));
                        node = FirstFlowTarget(b, node.Guid, "out");
                        continue;
                    }

                    case ForceMoveNode force:
                    {
                        int mi = b.Managed.Count;
                        b.Managed.Add(new ManagedOpData
                        {
                            IntA       = (int)force.DirectionMode,
                            SubProgram = -1,
                        });
                        b.Emit(new SkillOp(OpCode.Op_ForceMoveStart, dst: 0, a: mi));
                        node = FirstFlowTarget(b, node.Guid, "out");
                        continue;
                    }

                    case ForceMoveStopNode _:
                    {
                        b.Emit(new SkillOp(OpCode.Op_ForceMoveStop));
                        node = FirstFlowTarget(b, node.Guid, "out");
                        continue;
                    }

                    case ModifyStatsNode mod:
                    {
                        int mi = b.Managed.Count;
                        b.Managed.Add(new ManagedOpData
                        {
                            IntA          = (int)mod.Stat,
                            FloatA        = mod.Flat,
                            FloatB        = mod.Multiplier,
                            ApplyToTarget = mod.ApplyToTarget,
                            SubProgram    = -1,
                        });
                        b.Emit(new SkillOp(OpCode.Op_ModifyStatAdd, dst: 0, a: mi));
                        node = FirstFlowTarget(b, node.Guid, "out");
                        continue;
                    }

                    case RemoveStatModifierNode rmod:
                    {
                        int mi = b.Managed.Count;
                        b.Managed.Add(new ManagedOpData
                        {
                            IntA          = (int)rmod.Stat,
                            ApplyToTarget = rmod.ApplyToTarget,
                            SubProgram    = -1,
                        });
                        b.Emit(new SkillOp(OpCode.Op_ModifyStatRemove, dst: 0, a: mi));
                        node = FirstFlowTarget(b, node.Guid, "out");
                        continue;
                    }

                    case SequenceNode seq:
                    {
                        for (int i = 0; i < seq.OutputCount; i++)
                            EmitFlow(b, FirstFlowTarget(b, node.Guid, $"out{i}"));
                        return;
                    }

                    case ParallelNode par:
                    {
                        for (int i = 0; i < par.OutputCount; i++)
                            EmitFlow(b, FirstFlowTarget(b, node.Guid, $"out{i}"));
                        return;
                    }

                    case DelayNode delay:
                    {
                        int constIdx  = b.AddConstF(delay.Delay);
                        int delayReg  = b.NextRegF();
                        b.Emit(new SkillOp(OpCode.Const, dst: delayReg, a: constIdx));

                        int barrierIdx = b.Emit(new SkillOp(OpCode.DelayBarrier, dst: 0, a: 0, b: delayReg));
                        int resumePc   = b.Ops.Count;

                        SkillOp barrier = b.Ops[barrierIdx];
                        barrier.A = resumePc;
                        b.Ops[barrierIdx] = barrier;

                        node = FirstFlowTarget(b, node.Guid, "out");
                        continue;
                    }

                    case BranchNode _:
                    {
                        int condReg   = EmitCondition(b, node.Guid, "cond");
                        SkillNode trueRoot  = FirstFlowTarget(b, node.Guid, "true");
                        SkillNode falseRoot = FirstFlowTarget(b, node.Guid, "false");

                        int branchIdx = b.Emit(new SkillOp(OpCode.BranchIfZero, dst: 0, a: condReg, b: 0));

                        EmitFlowScoped(b, trueRoot);
                        int jumpIdx = b.Emit(new SkillOp(OpCode.Jump));

                        int falseLabel   = b.Ops.Count;
                        SkillOp branchOp = b.Ops[branchIdx];
                        branchOp.B = falseLabel;
                        b.Ops[branchIdx] = branchOp;

                        EmitFlowScoped(b, falseRoot);

                        int endLabel   = b.Ops.Count;
                        SkillOp jumpOp = b.Ops[jumpIdx];
                        jumpOp.A = endLabel;
                        b.Ops[jumpIdx] = jumpOp;

                        return;
                    }

                    case CreateObjectPoolNode pool:
                    {
                        b.PoolSlots.TryGetValue(pool.Guid, out int slot);
                        int mi = b.Managed.Count;
                        b.Managed.Add(new ManagedOpData
                        {
                            Spec          = pool.Spec,
                            PoolCapacity  = pool.PoolCapacity,
                            PoolGrowStep  = pool.GrowStep,
                            PoolSlot      = slot,
                            SubProgram    = -1,
                        });
                        b.Emit(new SkillOp(OpCode.Op_CreatePool, dst: 0, a: mi));
                        node = FirstFlowTarget(b, node.Guid, "out");
                        continue;
                    }

                    case SpawnProjectileFromPoolNode spfp:
                    {
                        // Resolve the pool slot by following the "pool" in-port wire back
                        // to the CreateObjectPoolNode that owns this slot.
                        int poolSlot = -1;
                        if (b.InEdges.TryGetValue((spfp.Guid, "pool"), out var poolSrc) &&
                            b.PoolSlots.TryGetValue(poolSrc.node, out int resolvedSlot))
                            poolSlot = resolvedSlot;

                        int subProgIdx = BakeHookChainsFromPool(b, spfp);
                        int countReg   = IsPortConnected(b, spfp.Guid, "count")
                            ? EmitDataInput(b, spfp.Guid, "count") : -1;
                        int spreadReg  = IsPortConnected(b, spfp.Guid, "spread")
                            ? EmitDataInput(b, spfp.Guid, "spread") : -1;
                        int spacingReg = IsPortConnected(b, spfp.Guid, "spacing")
                            ? EmitDataInput(b, spfp.Guid, "spacing") : -1;
                        int targetReg  = EmitObjectInput(b, spfp.Guid, "target");
                        int mi = b.Managed.Count;
                        b.Managed.Add(new ManagedOpData
                        {
                            PoolSlot         = poolSlot,
                            SubProgram       = subProgIdx,
                            DefaultCount     = spfp.DefaultCount,
                            DefaultSpread    = spfp.DefaultSpread,
                            Formation        = spfp.Formation,
                            BurstDelay       = spfp.BurstDelay,
                            DefaultSpacing   = spfp.DefaultSpacing,
                            CountReg         = countReg,
                            SpreadReg        = spreadReg,
                            SpacingReg       = spacingReg,
                            TargetReg        = targetReg,
                            SpawnOrigin      = spfp.SpawnOrigin,
                        });
                        b.Emit(new SkillOp(OpCode.Op_SpawnProjectileFromPool, dst: 0, a: mi));
                        node = FirstFlowTarget(b, node.Guid, "out");
                        continue;
                    }

                    case SetSkillVariableNode ssv:
                    {
                        int slot   = VarSlot(b.SkillVarSlots, ssv.VariableName);
                        int valReg = EmitDataInput(b, ssv.Guid, "value");
                        b.Emit(new SkillOp(OpCode.Op_SetSkillVar, dst: 0, a: slot, b: valReg));
                        node = FirstFlowTarget(b, node.Guid, "out");
                        continue;
                    }

                    case SetProjectileVariableNode spv:
                    {
                        int slot   = VarSlot(b.ProjVarSlots, spv.VariableName);
                        int valReg = EmitDataInput(b, spv.Guid, "value");
                        b.Emit(new SkillOp(OpCode.Op_SetProjVar, dst: 0, a: slot, b: valReg));
                        node = FirstFlowTarget(b, node.Guid, "out");
                        continue;
                    }

                    case DespawnProjectileNode _:
                        b.Emit(new SkillOp(OpCode.Op_DespawnProjectile));
                        node = FirstFlowTarget(b, node.Guid, "out");
                        continue;

                    case LinkNode _:
                        node = FirstFlowTarget(b, node.Guid, "out");
                        continue;

                    case SpawnProjectileNode spn:
                    {
                        // Bake hook chains wired via hook output ports.
                        // Each hook port (hookOnHit, hookOnMiss, …) can connect to
                        // exactly one ProjectileHookNode; missing connections → -1 entry.
                        int subProgIdx = BakeHookChains(b, spn);

                        // Volley-shape data inputs (unconnected → -1, use baked default).
                        int countReg   = IsPortConnected(b, spn.Guid, "count")
                            ? EmitDataInput(b, spn.Guid, "count") : -1;
                        int spreadReg  = IsPortConnected(b, spn.Guid, "spread")
                            ? EmitDataInput(b, spn.Guid, "spread") : -1;
                        int spacingReg = IsPortConnected(b, spn.Guid, "spacing")
                            ? EmitDataInput(b, spn.Guid, "spacing") : -1;
                        // Target object input (emits the wired targeting node on demand).
                        int targetReg  = EmitObjectInput(b, spn.Guid, "target");

                        int mi = b.Managed.Count;
                        b.Managed.Add(new ManagedOpData
                        {
                            Spec             = spn.Spec,
                            SubProgram       = subProgIdx,
                            DefaultCount     = spn.DefaultCount,
                            DefaultSpread    = spn.DefaultSpread,
                            Formation        = spn.Formation,
                            BurstDelay       = spn.BurstDelay,
                            DefaultSpacing   = spn.DefaultSpacing,
                            CountReg         = countReg,
                            SpreadReg        = spreadReg,
                            SpacingReg       = spacingReg,
                            TargetReg        = targetReg,
                            SpawnOrigin      = spn.SpawnOrigin,
                        });

                        // Op_SpawnProjectile: A = managed index (all operands live in ManagedOpData).
                        b.Emit(new SkillOp(OpCode.Op_SpawnProjectile, dst: 0, a: mi));

                        node = FirstFlowTarget(b, node.Guid, "out");
                        continue;
                    }

                    case LogNode log:
                    {
                        int mi = b.Managed.Count;
                        b.Managed.Add(new ManagedOpData
                        {
                            SubProgram = -1,
                            LogMessage = (log.IncludeContext ? "[ctx] " : "") + log.Message,
                        });
                        b.Emit(new SkillOp(OpCode.Op_Log, dst: 0, a: mi,
                            flags: (ushort)(log.IncludeContext ? 1 : 0)));
                        node = FirstFlowTarget(b, node.Guid, "out");
                        continue;
                    }

                    case MeleeSwingNode melee:
                    {
                        int subProgIdx = BakeMeleeHookChain(b, melee);
                        int mi = b.Managed.Count;
                        b.Managed.Add(new ManagedOpData
                        {
                            IntA           = melee.LockMovement ? 1 : 0,
                            FloatA         = melee.Reach,
                            FloatB         = melee.Radius,
                            DefaultLifetime = melee.LockDuration,
                            LogMessage     = melee.AnimationTrigger,
                            SubProgram     = subProgIdx,
                        });
                        b.Emit(new SkillOp(OpCode.Op_MeleeSwing, dst: 0, a: mi));
                        node = FirstFlowTarget(b, node.Guid, "out");
                        continue;
                    }

                    case MeleeHitHookNode _:
                        // Hook roots only appear inside melee hook baking, not main flow.
                        return;

                    case ProjectileHookNode _:
                        // Hook roots only appear inside SubGraph baking, not main flow.
                        return;

                    default:
                        return;
                }
            }
        }

        // ------------------------------------------------------------------ Conditions --

        private static int EmitCondition(Builder b, string nodeGuid, string portId)
        {
            var key = (nodeGuid, portId);
            if (!b.InEdges.TryGetValue(key, out var src) ||
                !b.NodesByGuid.TryGetValue(src.node, out var srcNode))
            {
                // Unconnected condition -> constant false (register zero-initialised).
                return b.NextRegI();
            }
            return EmitPredicate(b, srcNode);
        }

        private static int EmitPredicate(Builder b, SkillNode node)
        {
            switch (node)
            {
                case TargetHasStatusNode ths:
                {
                    int reg = b.NextRegI();
                    b.Emit(new SkillOp(OpCode.TargetHasStatus, dst: reg, a: (int)ths.Tag));
                    return reg;
                }
                case ChanceNode chance:
                {
                    int ci  = b.AddConstF(chance.Probability);
                    int reg = b.NextRegI();
                    b.Emit(new SkillOp(OpCode.Chance, dst: reg, a: ci));
                    return reg;
                }
                case CompareNode cmp:
                {
                    int aReg = EmitDataInput(b, node.Guid, "a");
                    int bReg = EmitDataInput(b, node.Guid, "b");
                    int reg  = b.NextRegI();
                    b.Emit(new SkillOp(CompareToOp(cmp.Op), dst: reg, a: aReg, b: bReg));
                    return reg;
                }
                case GearModAvailableNode _:
                {
                    int reg = b.NextRegI();
                    b.Emit(new SkillOp(OpCode.GearModAvail, dst: reg, a: 0));
                    return reg;
                }
                case PassiveAvailableNode _:
                {
                    int reg = b.NextRegI();
                    b.Emit(new SkillOp(OpCode.PassiveAvail, dst: reg, a: 0));
                    return reg;
                }
                default:
                    return b.NextRegI();
            }
        }

        private static OpCode CompareToOp(CompareOp op) => op switch
        {
            CompareOp.Less           => OpCode.CmpLt,
            CompareOp.LessOrEqual    => OpCode.CmpLe,
            CompareOp.Greater        => OpCode.CmpGt,
            CompareOp.GreaterOrEqual => OpCode.CmpGe,
            CompareOp.Equal          => OpCode.CmpEq,
            CompareOp.NotEqual       => OpCode.CmpNe,
            _                        => OpCode.CmpGt,
        };

        // ------------------------------------------------------------------ Data DAG --

        private static int EmitDataInput(Builder b, string nodeGuid, string portId)
        {
            var key = (nodeGuid, portId);
            if (!b.InEdges.TryGetValue(key, out var src) ||
                !b.NodesByGuid.TryGetValue(src.node, out var srcNode))
                return EmitConstReg(b, 0f);
            return EmitData(b, srcNode);
        }

        /// <summary>
        /// Resolves a <see cref="PortType.Target"/> input by emitting the connected targeting node
        /// inline (it writes a resolved GameObject into a fresh object register). Returns the object
        /// register index, or -1 when the port is unconnected. Not memoised — each consumer re-queries,
        /// which is both cheap and more correct for a snapshot query.
        /// </summary>
        private static int EmitObjectInput(Builder b, string nodeGuid, string portId)
        {
            if (!b.InEdges.TryGetValue((nodeGuid, portId), out var src) ||
                !b.NodesByGuid.TryGetValue(src.node, out var srcNode))
                return -1;

            switch (srcNode)
            {
                case TargetNearestNode tn:
                {
                    int reg = b.NextRegObj();
                    int mi  = b.Managed.Count;
                    b.Managed.Add(new ManagedOpData { FloatA = tn.MaxRange, SubProgram = -1 });
                    b.Emit(new SkillOp(OpCode.Op_TargetNearest, dst: reg, a: mi));
                    return reg;
                }
                case TargetNearestPreciseNode tnp:
                {
                    int reg = b.NextRegObj();
                    int mi  = b.Managed.Count;
                    b.Managed.Add(new ManagedOpData { FloatA = tnp.Radius, SubProgram = -1 });
                    b.Emit(new SkillOp(OpCode.Op_TargetNearestPrecise, dst: reg, a: mi));
                    return reg;
                }
                default:
                    return -1;
            }
        }

        private static int EmitData(Builder b, SkillNode node)
        {
            if (b.DataReg.TryGetValue(node.Guid, out int cached))
                return cached;

            int reg;
            switch (node)
            {
                case ConstantNode c:
                    reg = EmitConstReg(b, c.Value);
                    break;
                case GetPlayerStatNode ps:
                    reg = b.NextRegF();
                    b.Emit(new SkillOp(OpCode.GetPlayerStat, dst: reg, a: (int)ps.Stat));
                    break;
                case GetTargetStatNode ts:
                    reg = b.NextRegF();
                    b.Emit(new SkillOp(OpCode.GetTargetStat, dst: reg, a: (int)ts.Stat));
                    break;
                case GetSkillParamNode sp:
                    reg = b.NextRegF();
                    b.Emit(new SkillOp(OpCode.GetSkillParam, dst: reg, a: (int)sp.Param));
                    break;
                case GetStatusStackCountNode ssc:
                    reg = b.NextRegF();
                    b.Emit(new SkillOp(OpCode.GetStatusStackCount, dst: reg,
                        a: (int)ssc.Tag, flags: (ushort)(ssc.QueryTarget ? 1 : 0)));
                    break;
                case GetSkillVariableNode gsv:
                    reg = b.NextRegF();
                    b.Emit(new SkillOp(OpCode.GetSkillVar, dst: reg,
                        a: VarSlot(b.SkillVarSlots, gsv.VariableName)));
                    break;
                case GetProjectileVariableNode gpv:
                    reg = b.NextRegF();
                    b.Emit(new SkillOp(OpCode.GetProjVar, dst: reg,
                        a: VarSlot(b.ProjVarSlots, gpv.VariableName)));
                    break;
                case ArithmeticNode arith:
                {
                    int aReg = EmitDataInput(b, node.Guid, "a");
                    int bReg = EmitDataInput(b, node.Guid, "b");
                    reg = b.NextRegF();
                    b.Emit(new SkillOp(ArithToOp(arith.Op), dst: reg, a: aReg, b: bReg));
                    break;
                }
                default:
                    reg = EmitConstReg(b, 0f);
                    break;
            }

            b.DataReg[node.Guid] = reg;
            return reg;
        }

        private static int EmitConstReg(Builder b, float v)
        {
            int ci  = b.AddConstF(v);
            int reg = b.NextRegF();
            b.Emit(new SkillOp(OpCode.Const, dst: reg, a: ci));
            return reg;
        }

        private static OpCode ArithToOp(ArithOp op) => op switch
        {
            ArithOp.Add      => OpCode.Add,
            ArithOp.Subtract => OpCode.Sub,
            ArithOp.Multiply => OpCode.Mul,
            ArithOp.Divide   => OpCode.Div,
            ArithOp.Min      => OpCode.Min,
            ArithOp.Max      => OpCode.Max,
            _                => OpCode.Mul,
        };

        // ------------------------------------------------------------------ Edge helpers --

        private static bool IsPortConnected(Builder b, string nodeGuid, string portId)
            => b.InEdges.ContainsKey((nodeGuid, portId));

        /// <summary>Returns the slot index for a named variable, assigning a new index on first use.</summary>
        private static int VarSlot(Dictionary<string, int> slots, string name)
        {
            if (!slots.TryGetValue(name, out int slot))
                slot = slots[name] = slots.Count;
            return slot;
        }

        private static SkillNode FirstFlowTarget(Builder b, string nodeGuid, string portId)
        {
            var key = (nodeGuid, portId);
            if (b.OutEdges.TryGetValue(key, out var list) && list.Count > 0)
                if (b.NodesByGuid.TryGetValue(list[0].node, out var target))
                    return target;
            return null;
        }
    }
}

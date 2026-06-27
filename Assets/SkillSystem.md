# Skill System — Architecture Reference

> Technical reference for maintainers. Explains what exists, why, and how to extend it.

---

## Three-layer model

```
  AUTHORING (edit-time)             BAKE (edit/runtime)         RUNTIME (play)
  ┌──────────────────────┐          ┌──────────────┐            ┌───────────────────────┐
  │   SkillGraphAsset    │  ──────► │  SkillBaker  │  ────────► │    SkillProgram        │
  │   nodes / edges      │          │  graph → ops │            │    SkillOp[]  (imm.)   │
  │   (GraphView edits)  │          └──────────────┘            └──────────┬────────────┘
  └──────────────────────┘                                                  │
                                                                ┌──────────▼────────────┐
                                                                │   SkillExecutor        │
                                                                │   switch(OpCode)       │
                                                                │   → SimCmd / ViewCmd   │
                                                                └───────────┬────────────┘
                                                                            │
                                                          ┌─────────────────▼──────────────┐
                                                          │      SkillCommandBuffer         │
                                                          │  Burst job (damage/heal)        │
                                                          │  Managed (status/stat mods)     │
                                                          │  ViewCmd flush (anim/vfx/move)  │
                                                          └────────────────────────────────┘
```

**Authoring** is a plain `ScriptableObject` (`SkillGraphAsset`). GraphView reads/writes it; the baker and executor never reference GraphView. The experimental GraphView API is therefore swappable independently.

**Bake** compiles the graph once (edit-time via `SkillBakeUtility`, or lazily at runtime when the asset has no pre-baked program) into a flat `SkillOp[]`. All node types are resolved at bake time — the runtime only sees opcodes and index operands.

**Runtime** steps the op array with a `switch(OpCode)`. No reflection, no LINQ, no virtual dispatch on the hot path. Effects are enqueued as `SimCmd` (simulation mutations) or `ViewCmd` (presentation commands) and flushed at a deterministic point at the end of every `Update` frame.

---

## CombatWorld — native simulation state

All scalar combat data lives in `NativeArray<float>` / `NativeArray<bool>` allocated once as `Allocator.Persistent`. The `EntityId` handle (`Index + Gen`) is the only currency the VM uses to identify targets.

```
CombatWorld.s_instanceToEntity  NativeParallelHashMap<int, EntityId>
                                  ↑ gameObject.GetInstanceID() → EntityId
s_currentHealth / s_maxHealth / s_isDead / s_baseDamage / …  NativeArray<float/bool>
s_healthViews / s_statsViews / s_statusViews                  managed[] (MonoView boundary)
```

`CombatEntity.OnEnable` calls `CombatWorld.Register(instanceId, health, stats, statuses)` → allocates a slot index, snapshots all stat values into native arrays, stores managed refs for ViewCmd dispatch.

`CombatEntity.OnDisable` calls `CombatWorld.Unregister` → bumps generation so all outstanding `EntityId` copies become stale. Dead handles are silently ignored by every query.

**All damage goes through `SimCmd.Damage(EntityId, float)` → `ProcessDamageJob` (Burst).** The Burst job reads/writes `s_currentHealth` and `s_isDead` with zero managed traffic. Death notifications are enqueued as `ViewCmd.Die` on the main thread after the job completes.

Stat modifiers route through managed `CharacterStats` (interim Stage 5 target) — `CombatWorld.AddModifier / RemoveModifier` update the managed component and immediately re-snapshot the native arrays.

---

## SkillCommandBuffer — dual command queue

Two `NativeQueue<SimCmd>` + one `List<ViewCmd>` are drained once per frame by a custom PlayerLoop system (`SkillSimFlush`) inserted after all `MonoBehaviour.Update` calls.

```
Flush order:
  1. ProcessDamageJob (Burst)   — drains s_burstCmds (DealDamage / Heal)
  2. Main thread                — newly-dead indices → ViewCmd.Die
  3. Main thread                — s_managedSimCmds (ApplyStatus / RemoveStatus / AddModifier / RemoveModifier)
  4. Main thread                — s_viewCmds (Animate / SpawnVfx / ForceMoveStart/Stop / Die)
```

The buffer also maintains a 32-entry ring buffer (`DmgLogEntry[]`) of recent damage events for the debug HUD — written in `Enqueue` before the Burst queue, costs nothing in production builds because the HUD component is simply not present.

---

## File map

```
Assets/Scripts/Skill/
├── Graph/                             ← data contract
│   ├── SkillGraphAsset.cs             ← ScriptableObject: nodes, edges, blackboard, metadata, baked blob
│   ├── SkillNode.cs                   ← abstract base; NodeEdge, NodeInfoAttribute, PortDescriptor
│   ├── SkillEnums.cs                  ← SkillTrigger (8 values; only OnActivate+OnInit execute today), SkillTargeting
│   ├── PortType.cs                    ← Flow, Float, Int, Bool, Target, TargetList, Projectile, Pool, Spec, Var
│   ├── SkillTag.cs                    ← Projectile, Melee, Spell, Movement, Area, Fire, Cold …
│   ├── SkillVariable.cs               ← blackboard slot (Skill scope), VarType, IVariableRefNode
│   ├── ProjectileHook.cs             ← ProjectileHook enum (OnHit/OnMiss/OnHitWall/…)
│   └── Nodes/
│       ├── EventNode.cs               ← OnActivate / OnInit (others bake but don't fire yet)
│       ├── FlowNodes.cs               ← Delay (data-driven duration port), Branch, Sequence, Parallel, Log
│       ├── PredicateNodes.cs          ← TargetHasStatus, HitHasTag, Chance, Compare, GearModAvail, PassiveAvail
│       ├── DataNodes.cs               ← Constant, Arithmetic, GetPlayerStat, GetTargetStat, GetStatusStackCount, GetVariable
│       ├── HotEffectNodes.cs          ← DealDamage (targets port), ApplyStatus (DoT + maxStacks + linked modifier), RemoveStatus
│       ├── StatsNodes.cs              ← ModifyStats, RemoveStatModifier
│       ├── PresentationNodes.cs       ← PlayAnimation, SpawnVfx, ForceMoveNode, ForceMoveStopNode
│       ├── TargetingNodes.cs          ← TargetNearest, TargetNearestPrecise (pure data nodes → Target)
│       ├── VariableNodes.cs          ← SetVariable, DespawnProjectile, SetProjectileScale, SetProjectileSpeed
│       ├── MeleeSwingNode.cs          ← MeleeSwingNode, MeleeHitHookNode
│       └── SubgraphNodes.cs           ← SpawnProjectileFromPool (formations/burst/origin), ProjectileHook,
│                                          CreateObjectPool, LoadProjectileSpec, Link
│
├── Graph/Runtime/
│   ├── OpCode.cs                      ← enum OpCode : ushort
│   ├── SkillOp.cs                     ← struct SkillOp { Code, Flags, Dst, A, B }; ManagedOpData + blittable mirror
│   ├── BakedSkillProgram.cs           ← serialisable baked blob stored on the asset (FormatVersion guard)
│   ├── SkillProgram.cs                ← immutable runtime view: SkillOp[], Managed[], SubPrograms[], Pools[]
│   ├── SkillFrame.cs                  ← register files (RegF[], RegI[], RegObj[]) + frame pool
│   ├── SkillExecutor.cs               ← static Run(...); SpawnFormation; SkillScheduler
│   ├── SkillGraphRunner.cs            ← MonoBehaviour host: Activate, RunInit, RunHook, RunMeleeHook, skill vars
│   ├── SkillBaker.cs                  ← Bake, Load, BakeToAsset; BakeMeleeHookChain / BakeHookChainsFromPool
│   ├── ProjectileBinding.cs           ← per-projectile hook binding (allocated once, reset per spawn)
│   ├── ProjectilePool.cs              ← typed projectile free-list pool
│   ├── SkillCastStats.cs              ← ring-buffer timing (editor/dev only)
│   ├── SkillNodeTimings.cs            ← per-opcode accumulated µs (editor/dev only)
│   └── SkillProfilerHUD.cs            ← IMGUI combat-debug overlay (editor/dev only)
│
├── Graph/Editor/
│   ├── SkillGraphWindow.cs            ← EditorWindow: open, save, bake toolbar
│   ├── SkillGraphView.cs              ← GraphView: populate, save, connection rules
│   ├── SkillNodeView.cs               ← Node: ports + inline SerializedObject binding
│   ├── SkillEdgeConnectorListener.cs  ← drag-to-empty edge creation
│   ├── NodeSearchProvider.cs          ← TypeCache palette; grouped by NodeCategory
│   ├── SkillGraphSerializer.cs        ← SkillGraphAsset ↔ JSON (for AI authoring)
│   ├── SkillBakeUtility.cs            ← Rebake, RebakeIfStale, RebakeAll menu; SkillGraphBakePostprocessor
│   └── SkillGraphColors.cs            ← NodeCategory → Color
│
├── Projectile/
│   ├── Projectile.cs                  ← MonoBehaviour: flight, bounce, hook firing (binding mode only)
│   └── ProjectileSpec.cs              ← ScriptableObject: prefab, speed, lifetime, bounce, masks, thresholds
│
└── Runtime/
    ├── SkillContext.cs                ← User, Stats, Statuses, Origin, Direction, Target, TargetId, HookSource, Projectile
    └── SkillUsage.cs                  ← charge system, input → Activate, cooldown fractions

Combat (shared): CombatWorld.cs (native sim state), CombatTag.cs (Player/Enemy/Ally/Destructible/Volume),
SkillCommandBuffer.cs (dual SimCmd/ViewCmd queue + Burst damage job).
```

---

## Execution model

```
SkillGraphRunner.Activate(program, stats, origin, dir, target?)
  │
  ├─ build SkillContext  (User=self, Stats, Origin, Direction, Target+TargetId)
  ├─ pool.Acquire(program, ctx)  → SkillFrame  (zero GC: free-list)
  └─ SkillExecutor.Run(frame, entryPc, scheduler, runner)
       │
       ├─ [Data ops]         → RegF[dst] = math / stat lookup
       ├─ [Predicate ops]    → RegI[dst] = 0 or 1
       ├─ [BranchIfZero]     → pc = op.B if RegI[op.A]==0
       ├─ [Op_DealDamage]    → SimCmd.Damage(tid, baseDmg * mult) → s_burstCmds
       ├─ [Op_ApplyStatus]   → SimCmd.ApplyStatus(sid, tag, dur, stacking) → s_managedSimCmds
       ├─ [Op_MeleeSwing]    → Physics.OverlapSphereNonAlloc → runner.RunMeleeHook per hit
       ├─ [Op_ForceMoveStart]→ ViewCmd.ForceMove(uid, dir) → s_viewCmds
       ├─ [DelayBarrier]     → scheduler.Suspend(frame, resumePc, seconds); return
       └─ [Halt]             → pool.Release(frame)
```

**Frame pool / zero GC:**
`SkillFramePool` is a `Stack<SkillFrame>` free-list. `SkillFrame.Reset` grows `RegF[]`/`RegI[]` only when the new program needs more capacity; clears only the live portion. `PoolVersion` (int per frame) guards against parked frames resuming after recycling.

**Scheduling / Delay:**
`DelayBarrier(resumePc, secondsReg)` suspends the frame. `SkillScheduler.Tick(dt)` counts down parked frames and calls `SkillExecutor.Run(frame, resumePc)` when elapsed.

**Hook sub-programs:**
Both projectile hooks and melee hooks use `SubProgramRef` — a baked index into `program.SubPrograms[]` that stores `OpStart` (where the hook program begins in the main `Ops[]` array) and a `HookEntry[]` (one entry per hook type). Hook programs run in independent `SkillFrame`s with `ctx.Target` set to the hit object, inheriting the caster's `User`/`Stats`/`Origin`/`Direction`.

---

## OpCode layout

| Op (#) | Category | Behaviour |
|---|---|---|
| `Const`(0) `GetPlayerStat`(1) `GetTargetStat`(2) `Add`(4) `Sub`(5) `Mul`(6) `Div`(7) `Min`(8) `Max`(9) | Data / math | write a float register |
| `GetStatusStackCount`(10) | Data | `RegF[Dst] = statuses.Count(tag)`; Flags&1 → target else user |
| `GetSkillVar`(11) | Data | read a persistent skill-scope blackboard slot → RegF/RegI per type flag |
| `CmpLt`(20) `CmpLe`(21) `CmpGt`(22) `CmpGe`(23) `CmpEq`(24) `CmpNe`(25) | Predicate | write 0/1 into an int register |
| `Chance`(26) `TargetHasStatus`(27) | Predicate | int register 0/1 |
| `GearModAvail`(28) `PassiveAvail`(29) | Predicate | **stubs → 0** (gear/passive systems not built yet) |
| `HitHasTag`(30) | Predicate | `(CombatWorld.GetTags(ctx.Target) & (CombatTag)A) != 0` |
| `Jump`(40) `BranchIfZero`(41) `BranchIfNotZero`(42) `DelayBarrier`(43) `Halt`(44) | Flow | DelayBarrier resume=A, seconds=`RegF[B]` (data-driven) |
| `Op_DealDamage`(62) | Damage | damages `Managed[A].TargetReg`'s object if wired, else `ctx.Target` → `SimCmd.Damage` → Burst job |
| `Op_ApplyStatus`(63) | Status | → `SimCmd.ApplyStatus` → managed flush |
| `Op_RemoveStatus`(64) | Status | → `SimCmd.RemoveStatus` |
| `Op_Log`(65) | Debug | `Debug.Log` |
| `Op_CreatePool`(66) | Pool create | builds a `ProjectilePool` from the node's `ProjectileSpec` |
| `Op_SpawnProjectileFromPool`(67) | Spawn pooled | pool.Get(); formation/burst/origin; wires `ProjectileBinding` for hooks |
| `Op_PlayAnimation`(68) | Animation | → `ViewCmd.Animate` |
| `Op_SpawnVfx`(69) | VFX | → `ViewCmd.SpawnVfx` |
| `Op_ForceMoveStart`(70) `Op_ForceMoveStop`(71) | Force move | → `ViewCmd.ForceMove*` |
| `Op_ModifyStatAdd`(72) `Op_ModifyStatRemove`(73) | Stat modifier | → `SimCmd.AddModifier` / `RemoveModifier` |
| `Op_MeleeSwing`(74) | Melee | `Physics.OverlapSphereNonAlloc` → `RunMeleeHook` per hit |
| `Op_TargetNearest`(75) | Targeting | `CombatWorld.FindNearestEntity` (snapshot, no PhysX) → object register |
| `Op_TargetNearestPrecise`(76) | Targeting | `Physics.OverlapSphereNonAlloc` → object register |
| `Op_SetSkillVar`(77) | Variable | write a persistent skill-scope blackboard slot from a register |
| `Op_DespawnProjectile`(79) `Op_SetProjectileScale`(80) `Op_SetProjectileSpeed`(81) | Projectile control | act on `ctx.Projectile` inside a hook |
| `Nop`(0xFFFF) | | no-op |

> Retired (numeric gaps kept so other ops keep their stable numbers): 3 `GetSkillParam`, 12 `GetProjVar`, 61 `Op_SpawnProjectile`, 78 `Op_SetProjVar`.

**Operand convention:** `Dst`, `A`, `B` are always *indices* — into `RegF[]`, `RegI[]`, `RegObj[]`, `ConstF[]`, or `Managed[]`. Never raw pointers or type objects. Targeting ops and the spawn target/aim plumbing use the **object register file `RegObj[]`** (GameObject refs); float math/predicates use `RegF[]`/`RegI[]`.

**`ManagedOpData`** (parallel side-table, indexed by `op.A` on managed ops) carries everything that won't fit in three ints: prefab refs, string refs (via `Strings[]` index), sub-program index, float/int auxiliary values (`FloatA`, `FloatB`, `IntA`), `DefaultLifetime`, status tag/stacking, pool parameters.

---

## Baker — `SkillBaker.Bake`

1. **Index:** all nodes by GUID; build bidirectional edge maps `(nodeGuid, portId)`.
2. **Pool pre-pass:** assign a `PoolSlot` int to every `CreateObjectPoolNode` so both `OnInit` and `OnActivate` entry programs reference the same slot indices.
3. **Entry emit:** for each `EventNode`, set `entryByTrigger[(int)trigger] = ops.Count`, then call `EmitFlow(root)`, then emit `Halt`.
4. **`EmitFlow`** (iterative while-loop, not recursive) handles every node type:
   - `DelayNode` → `Const` (seconds into RegF) + `DelayBarrier` (A back-patched to resumePc)
   - `BranchNode` → `EmitCondition` → `BranchIfZero` + scoped true path + `Jump` past false path + false path
   - `MeleeSwingNode` → **`BakeMeleeHookChain`** (bakes the `hookOnHit` connection into `SubProgramRef`; stores hook entry in `HookEntry[0]`) → emit `Op_MeleeSwing` with `FloatA=reach, FloatB=radius, IntA=lockMovement, DefaultLifetime=lockDuration, LogMessage=animTrigger, SubProgram=subProgIdx`
   - `SpawnProjectileFromPoolNode` → **`BakeHookChainsFromPool`** (bakes all hook ports into one `SubProgramRef`) → resolve pool slot + Load Spec overrides → emit `Op_SpawnProjectileFromPool` with `SubProgram=subProgIdx`
   - `ProjectileHookNode` / `MeleeHitHookNode` → no-op in the main flow (these are hook roots, baked inline at the sub-program bake step)
5. **`EmitData` / `EmitCondition`** are SSA-memoised per bake pass: a data node emits once; its register index is reused by all consumers. `EmitFlowScoped` resets the memo for Branch subtrees so registers inside one exclusive branch don't leak to the sibling.

**Load path:**
`SkillBaker.Load` prefers the pre-baked `BakedSkillProgram` stored on the asset (`SkillProgram.FromBaked`). Falls back to `Bake(asset)` at runtime when `Baked.IsEmpty` — printing a warning to "Bake & Save". `SkillGraphBakePostprocessor` auto-rebakes on asset import in the editor (hash-guarded against import loops).

---

## Bake staleness

The baker computes an MD5 hash of the authoring data (nodes + edges, excluding the baked blob). This hash is stored in `BakedSkillProgram.SourceHash`. `RebakeIfStale` skips assets whose hash matches — so editing a node field triggers a rebake on next import; clicking "Bake & Save" forces an unconditional rebake.

**To force a runtime rebake manually:** clear `Ops: []` in the asset YAML so `IsEmpty = true`. The next `SkillBaker.Load` call falls through to `Bake(asset)`.

---

## GraphView editor

- **Open:** double-click a `SkillGraphAsset`, or `ARPG → Skill Graph Editor`.
- **Add node:** right-click canvas or Space → palette (grouped by `NodeCategory`, auto-discovered via `TypeCache`).
- **Connect ports:** drag between compatible ports — same `PortType`, opposite direction, different node. `Target` output auto-upgrades to `TargetList` input.
- **Edit params:** inline `SerializedObject` binding — fields appear in the node body, changes are Undo-able.
- **Save:** toolbar `Save` → persists edge list and node positions. "Bake & Save" bakes immediately and writes the blob back to the asset.

Port colours: Flow=white, Float=green, Int=blue, Bool=purple, Target=orange, Projectile=teal, Pool=grey.

---

## How to add a new node type

1. Create a class in `Assets/Scripts/Skill/Graph/Nodes/` extending `SkillNode`.
2. Add `[Serializable]` and `[NodeInfo(NodeCategory.X, "Display Name", "Tooltip")]`.
3. Override `DefinePorts(List<PortDescriptor> ports)`.
4. Add a `case` in `SkillBaker.EmitFlow` (or `EmitData`/`EmitCondition`).
5. If a new opcode is needed: add to `OpCode.cs`, add execution logic to `SkillExecutor.Run`, add any `ManagedOpData` fields used to `SkillOp.cs` / `BakedSkillProgram.cs` serialisation.
6. The GraphView palette picks it up automatically — no registration required.

---

## Status tick / DoT, stack-linked modifiers, and targeting

These three primitives (added to support DoT / stacking-buff / smart-targeting skills) live mostly in the managed status layer and the VM, riding the existing deferred command path.

**Status tick / DoT** — `StatusInstance` optionally carries a DoT payload (`Mode` ∈ `None|Snapshot|Live`, `DotFraction`, `DotTickDamage`, `Source` owner, `DotInterval`, `TickAccum`). `StatusController.Update` accumulates each DoT instance's timer and, every `DotInterval`, enqueues `SimCmd.Damage(self, amount)` — so DoT damage flows through the same Burst `ProcessDamageJob` + death path as everything else. `Snapshot` resolves `owner.Damage × fraction` once at application (in `SkillCommandBuffer.FlushManagedSim`); `Live` recomputes from `CombatWorld.BaseDamage(Source)` each tick. Each stack ticks independently, so N stacks deal N× per tick. This is the managed precursor to Stage 5's Burst status ticking.

**Stack-linked stat modifier** — a status can carry `HasLinkedMod / LinkedStat / LinkedPerStack`. Whenever the tag's stack count changes (apply, expiry, removal), `StatusController.RecomputeLinkedModifier` removes and re-adds a single `StatModifier` whose magnitude is `1 + LinkedPerStack × Count(tag)`, keyed by a stable per-tag source id (`0x4C4D0000 | tag`). This is how "+10% damage per stack" tracks live stacks without per-stack add/remove bookkeeping. `maxStacks` caps stacking by replacing the weakest (least-time-left) instance.

**Targeting** — `Op_TargetNearest` / `Op_TargetNearestPrecise` find the nearest combat entity (snapshot scan vs `OverlapSphereNonAlloc`) and write the resolved GameObject into an **object register (`RegObj[]`)**. They are pure *data* nodes (single `Target` output): a consumer (a `SpawnProjectileFromPool`'s `target` port, or a `DealDamage`'s `targets` port) reads that register on demand. The spawn/damage op aims/retargets from the resolved entity; when the port is unwired it falls back to `ctx.Target` / `ctx.Direction`. The query runs **synchronously** where the consumer is baked, so no deferral is needed.

---

## Stage 5 — what's coming (not yet started)

| Item | What it means |
|---|---|
| Native modifier table | Per-entity flat modifier lists in `NativeArray`; replaces `CharacterStats.AddModifier` managed path |
| Burst stat recompute | `StatRecomputeJob` reads base + modifier tables → writes final stat array; no managed `CharacterStats` during sim |
| Burst status ticking | `StatusTickJob` counts down status timers and DoTs; death/expiry notifications via output array (replaces the managed `StatusController.Update` tick added above) |
| Regen in Burst | `RegenJob` writes `s_currentHealth`; removes `Health.Update` regen path |

Until Stage 5, all stat mods and status apply/remove/tick go through managed components (`CharacterStats`, `StatusController`). The sim correctness is unaffected; only the Burst job coverage is incomplete.

---

## Known sharp edges

- **`DelayNode` duration** is data-driven: wire a Float into its `Duration` port and the baker emits that register into `DelayBarrier.B`; unwired it bakes the inline `delay` constant.
- **`GearModAvail` / `PassiveAvail`** always return `false` until the modifier registry is wired up. Skills using them must have a working false-path.
- **`DealDamage.targets`** overrides `ctx.Target` only when wired to a target producer (e.g. Target Nearest). Multi-target lists need a list-producing node that does not exist yet — today only a single resolved target is honored.
- **Only `OnActivate` and `OnInit` triggers fire.** `OnTick/OnEnd/OnHit/OnMiss/OnDeath/OnRespawn` bake but the runner never invokes them yet.
- **Melee hit order** — `Physics.OverlapSphereNonAlloc` returns hits in undefined order. Multi-hit skills that chain effects across targets should not rely on ordering.
- **Pool lifetime** — `SkillFrame.PoolVersion` guards parked frames, but callers who cache a `SkillContext` ref after `Activate` may read stale data after the frame is recycled. Don't hold context refs across frames.

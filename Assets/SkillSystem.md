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
│   ├── SkillGraphAsset.cs             ← ScriptableObject: nodes, edges, metadata, baked blob
│   ├── SkillNode.cs                   ← abstract base; NodeEdge, NodeInfoAttribute, PortDescriptor
│   ├── SkillEnums.cs                  ← SkillTrigger (8 values), SkillTargeting (4 values)
│   ├── PortType.cs                    ← Flow, Float, Int, Bool, Target, TargetList, Projectile, Pool
│   ├── SkillTag.cs                    ← Projectile, Melee, Spell, Movement, Area, Fire, Cold …
│   ├── SkillParam.cs                  ← ProjectileCount, AreaRadius, Duration … (gear seam)
│   └── Nodes/
│       ├── EventNode.cs               ← OnActivate / OnTick / OnEnd / OnInit / …
│       ├── FlowNodes.cs               ← Delay, Branch, Sequence, Parallel, Reroute
│       ├── PredicateNodes.cs          ← TargetHasStatus, Chance, Compare, GearModAvail, PassiveAvail
│       ├── DataNodes.cs               ← Constant, Arithmetic, GetPlayerStat, GetTargetStat, GetSkillParam, GetStatusStackCount
│       ├── HotEffectNodes.cs          ← DealDamage, ApplyStatus (DoT + maxStacks + linked modifier), RemoveStatus
│       ├── StatsNodes.cs              ← ModifyStats, RemoveStatModifier
│       ├── PresentationNodes.cs       ← PlayAnimation, SpawnVfx, ForceMoveNode, ForceMoveStopNode
│       ├── TargetingNodes.cs          ← TargetNearest, TargetNearestPrecise
│       ├── MeleeSwingNode.cs          ← MeleeSwingNode, MeleeHitHookNode
│       └── SubgraphNodes.cs           ← SpawnProjectile, SpawnProjectileFromPool, ProjectileHook,
│                                          CreateObjectPool
│
├── Graph/Runtime/
│   ├── OpCode.cs                      ← enum OpCode : ushort
│   ├── SkillOp.cs                     ← struct SkillOp { Code, Flags, Dst, A, B } — blittable
│   ├── SkillOp.cs (ManagedOpData)     ← parallel side-table: prefab refs, strings, sub-program index
│   ├── BakedSkillProgram.cs           ← serialisable baked blob stored on the asset
│   ├── SkillProgram.cs                ← immutable runtime view: SkillOp[], Managed[], SubPrograms[]
│   ├── SkillFrame.cs                  ← register file (RegF[], RegI[]) + pool support
│   ├── SkillExecutor.cs               ← static Run(frame, pc, scheduler, runner)
│   ├── SkillGraphRunner.cs            ← MonoBehaviour host: Activate, RunInit, RunHook, RunMeleeHook
│   ├── SkillBaker.cs                  ← Bake, Load, BakeToAsset; BakeMeleeHookChain
│   ├── SkillCastStats.cs              ← ring-buffer timing for cast and hook programs
│   ├── SkillNodeTimings.cs            ← per-opcode accumulated µs (profiler only)
│   └── SkillProfilerHUD.cs            ← IMGUI combat-debug overlay (entity health + damage log)
│
├── Graph/Editor/
│   ├── SkillGraphWindow.cs            ← EditorWindow: open, save, bake toolbar
│   ├── SkillGraphView.cs              ← GraphView: populate, save, connection rules
│   ├── SkillNodeView.cs               ← Node: ports + inline SerializedObject binding
│   ├── NodeSearchProvider.cs          ← TypeCache palette; grouped by NodeCategory
│   ├── SkillGraphSerializer.cs        ← SkillGraphAsset ↔ JSON (for AI authoring)
│   ├── SkillBakeUtility.cs            ← Rebake, RebakeIfStale, RebakeAll menu; SkillGraphBakePostprocessor
│   └── SkillGraphColors.cs            ← NodeCategory → Color
│
└── Runtime/
    ├── SkillContext.cs                ← User, Stats, Statuses, Origin, Direction, Target, TargetId
    └── SkillUsage.cs                  ← charge system, input → Activate, cooldown fractions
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
       ├─ [Op_MeleeSwing]    → Physics.OverlapSphere → runner.RunMeleeHook per hit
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

| Range | Category | Notable ops |
|---|---|---|
| 0–19 | Data / math | `Const GetPlayerStat GetTargetStat GetSkillParam Add Sub Mul Div Min Max GetStatusStackCount(10)` |
| 20–39 | Predicates | `CmpLt CmpEq Chance TargetHasStatus GearModAvail PassiveAvail` |
| 40–59 | Flow | `Jump BranchIfZero BranchIfNotZero DelayBarrier Halt` |
| 61 | Spawn projectile | `Op_SpawnProjectile` |
| 62 | Damage | `Op_DealDamage` → `SimCmd.Damage` → Burst job |
| 63 | Status | `Op_ApplyStatus` → `SimCmd.ApplyStatus` → managed flush |
| 64 | Status | `Op_RemoveStatus` → `SimCmd.RemoveStatus` |
| 65 | Debug | `Op_Log` |
| 66 | Pool create | `Op_CreatePool` |
| 67 | Spawn pooled | `Op_SpawnProjectileFromPool` |
| 68 | Animation | `Op_PlayAnimation` → `ViewCmd.Animate` |
| 69 | VFX | `Op_SpawnVfx` → `ViewCmd.SpawnVfx` |
| 70 | Force move | `Op_ForceMoveStart` → `ViewCmd.ForceMoveStart` |
| 71 | Force move | `Op_ForceMoveStop` → `ViewCmd.ForceMoveStop` |
| 72 | Stat modifier | `Op_ModifyStatAdd` → `SimCmd.AddModifier` |
| 73 | Stat modifier | `Op_ModifyStatRemove` → `SimCmd.RemoveModifier` |
| 74 | Melee | `Op_MeleeSwing` → `Physics.OverlapSphere` → `RunMeleeHook` per hit |
| 75 | Targeting | `Op_TargetNearest` → `CombatWorld.FindNearestEntity` (snapshot, no PhysX) → set ctx aim/target |
| 76 | Targeting | `Op_TargetNearestPrecise` → `Physics.OverlapSphereNonAlloc` → set ctx aim/target |
| 0xFFFF | | `Nop` |

**Operand convention:** `Dst`, `A`, `B` are always *indices* — into `RegF[]`, `RegI[]`, `ConstF[]`, or `Managed[]`. Never raw pointers or type objects.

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
   - `SpawnProjectileNode` / `SpawnProjectileFromPoolNode` → **`BakeHookChains`** (bakes all five hook ports into one `SubProgramRef`) → emit spawn op with `SubProgram=subProgIdx`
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

**Targeting** — `Op_TargetNearest` / `Op_TargetNearestPrecise` find the nearest combat entity (snapshot scan vs `OverlapSphereNonAlloc`) and set a per-flow **aim direction** on `SkillContext` (`AimDirection` / `HasAim`, plus `ctx.Target`). `SkillExecutor.SpawnProjectiles` uses `ctx.HasAim ? ctx.AimDirection : ctx.Direction` as the base spawn direction. Targeting runs **synchronously inside the hook** — no deferral — so the managed query happens exactly where the spawn needs it. Place a targeting node *after* any effect that reads the original `ctx.Target`, since it re-points it.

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

- **`DelayNode` seconds** is a baked constant. It can be data-driven (`DelayBarrier.B` is a RegF index), but the baker always emits `Const` for it today. To make delay dynamic, wire a data node to a new float port on `DelayNode` and update the baker case.
- **`GearModAvail` / `PassiveAvail`** always return `false` until the modifier registry is wired up. Skills using them must have a working false-path.
- **`GetSkillParam`** returns 0 (stub). The `SkillParam` enum exists as the modifier seam — gear/passives will eventually write into a per-entity param table.
- **Melee hit order** — `Physics.OverlapSphere` returns hits in undefined order. Multi-hit skills that chain effects across targets should not rely on ordering.
- **Pool lifetime** — `SkillFrame.PoolVersion` guards parked frames, but callers who cache a `SkillContext` ref after `Activate` may read stale data after the frame is recycled. Don't hold context refs across frames.

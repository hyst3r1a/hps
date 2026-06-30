# Skill System — AI Agent Reference

> Use this document as context when: authoring skill JSON files, designing new skills, or updating the skill graph system.

---

## How skills work (one paragraph)

A `SkillGraphAsset` is a graph of nodes connected by edges. When a skill activates, the graph is stepped op-by-op: data flows through float/int registers; `DealDamage` enqueues a Burst job; `ApplyStatus` writes to the character's `StatusController`; `ForceMoveStart` pushes the character in a direction; `MeleeSwing` runs a sphere overlap and calls a hook sub-graph per hit; `SpawnProjectile` launches a projectile that calls its own hook sub-graph on collision. Delays (`DelayBarrier`) park the current frame and resume it on the next scheduler tick. All mutations are deferred — nothing takes effect until the end of the frame.

---

## Authoring paths

| Method | When to use |
|---|---|
| **GraphView editor** (double-click asset) | Building new skills or editing graphs visually |
| **JSON via `SkillGraphSerializer`** | AI-authored skills; import via `ARPG → Skill Graph → Import JSON` |
| **Edit YAML directly** | Emergency bake clears only — set `Ops: []` to force rebake |

After authoring in GraphView, click **Bake & Save** in the toolbar. The serializer also triggers a bake on JSON import. If the baked section looks stale (e.g. enemy melee does nothing), clear `Ops: []` in the asset YAML to force a fresh bake on next import.

---

## JSON schema

```json
{
  "id":          "MySkill",
  "displayName": "My Skill",
  "cooldown":    0.5,
  "maxCharges":  1,
  "targeting":   "Forward",
  "tags":        ["Melee"],
  "nodes": [ ... ],
  "edges":  [ ... ]
}
```

**Edge format:** `{ "from": "nodeId.portId", "to": "nodeId.portId" }`

**Node format:** `{ "type": "TypeAlias", "id": "n1", ...fields }`

---

## All node types

### Event — entry point

```json
{ "type": "Event", "id": "n1", "trigger": "OnActivate" }
```

| Port | Dir | Type | Description |
|---|---|---|---|
| `out` | out | Flow | First op to execute |

`trigger` values: `OnActivate` · `OnTick` · `OnEnd` · `OnInit` · `OnHit` · `OnMiss` · `OnDeath` · `OnRespawn`

> **Only `OnActivate` and `OnInit` currently execute.** The other triggers bake without error but the
> runner never invokes them yet — don't rely on them firing.

Use `OnInit` for pool setup (runs once on skill component start). Use `OnActivate` for everything triggered by player input.

---

### DealDamage

```json
{ "type": "DealDamage", "id": "d1", "defaultMultiplier": 1.0 }
```

| Port | Dir | Type | Description |
|---|---|---|---|
| `in` | in | Flow | |
| `targets` | in | TargetList | Override target. Unwired → `ctx.Target` (the hook/melee hit entity). Wire a `Target Nearest` here to redirect damage to a different entity. |
| `multiplier` | in | Float | Damage multiplier (default 1.0) |
| `out` | out | Flow | |

`defaultMultiplier` is the baked default. Connect a float port to `multiplier` to override per-activation.
Inside a projectile/melee hook the `targets` port can be left unwired — `ctx.Target` is already the hit
entity. Wire `targets` only when you want to hit something *other* than the default target.

---

### ApplyStatus

```json
{ "type": "ApplyStatus", "id": "a1", "tag": "Stunned", "defaultDuration": 2.0, "stacking": "Refresh", "applyToTarget": true }
```

| Port | Dir | Type | Description |
|---|---|---|---|
| `in` | in | Flow | |
| `duration` | in | Float | Override duration |
| `out` | out | Flow | |

`applyToTarget`: `true` = apply to the hit target, `false` = apply to the skill user.

**Optional fields** (all default to inert — omit them for a plain tag):

| Field | Default | Meaning |
|---|---|---|
| `maxStacks` | `0` | Cap on simultaneous stacks (Stack mode). `0` = unlimited. At the cap, the weakest (least-time-left) stack is replaced. |
| `dotMode` | `None` | `None` / `Snapshot` / `Live` — turns the status into a damage-over-time. `Snapshot` locks in `owner damage × dotFraction` at apply; `Live` recomputes from the owner's current damage each tick. |
| `dotFraction` | `0` | Fraction of the owner's damage dealt **per tick, per stack**. |
| `dotInterval` | `1` | Seconds between ticks. |
| `useLinkedModifier` | `false` | Maintain a stat modifier whose magnitude tracks this tag's live stack count. |
| `linkedStat` | `Damage` | Which stat the linked modifier affects. |
| `linkedPerStack` | `0.1` | Additive per stack: modifier `mult = 1 + linkedPerStack × stacks`, auto-recomputed as stacks change/expire. |

DoT damage flows through the normal deferred damage path (Burst job + death handling). Each stack ticks independently, so a 5-stack DoT deals 5× the per-tick damage.

Example — a stacking ignite that burns for 10% of the player's *current* damage per second per stack, capped at 5:
```json
{ "type": "ApplyStatus", "id": "ig", "tag": "Burning", "defaultDuration": 4.0, "stacking": "Stack",
  "applyToTarget": true, "maxStacks": 5, "dotMode": "Live", "dotFraction": 0.1, "dotInterval": 1.0 }
```

Example — a self-buff that grants +10% damage per stack for 5s:
```json
{ "type": "ApplyStatus", "id": "py", "tag": "Hasted", "defaultDuration": 5.0, "stacking": "Stack",
  "applyToTarget": false, "useLinkedModifier": true, "linkedStat": "Damage", "linkedPerStack": 0.1 }
```

---

### RemoveStatus

```json
{ "type": "RemoveStatus", "id": "r1", "tag": "Slowed", "removeFromTarget": false }
```

| Port | Dir | Type | Description |
|---|---|---|---|
| `in` | in | Flow | |
| `out` | out | Flow | |

`removeFromTarget`: `true` = remove from target, `false` = remove from user.

---

### ModifyStats

```json
{ "type": "ModifyStats", "id": "m1", "stat": "MoveSpeed", "flat": 0.0, "multiplier": 2.0, "applyToTarget": false }
```

| Port | Dir | Type | Description |
|---|---|---|---|
| `in` | in | Flow | |
| `out` | out | Flow | |

Adds a stat modifier. Use `RemoveStatModifier` later to undo it.

---

### RemoveStatModifier

```json
{ "type": "RemoveStatModifier", "id": "rm1", "stat": "MoveSpeed", "applyToTarget": false }
```

| Port | Dir | Type | Description |
|---|---|---|---|
| `in` | in | Flow | |
| `out` | out | Flow | |

Removes the most recently applied modifier for `stat` on the target.

---

### MeleeSwing

```json
{ "type": "MeleeSwing", "id": "sw", "reach": 1.2, "radius": 1.0, "lockMovement": true, "lockDuration": 0.2, "animationTrigger": "Attack" }
```

| Port | Dir | Type | Description |
|---|---|---|---|
| `in` | in | Flow | |
| `out` | out | Flow | Continues after swing resolves |
| `hookOnHit` | out | Flow | Connect to a `MeleeHitHook` node |

Does a `Physics.OverlapSphere` at cast time. For each entity in range, runs the hook sub-graph.

---

### MeleeHitHook — hook entry for melee

```json
{ "type": "MeleeHitHook", "id": "mh1" }
```

| Port | Dir | Type | Description |
|---|---|---|---|
| `in` | in | Flow | Connect from `MeleeSwing.hookOnHit` |
| `out` | out | Flow | Chain to `DealDamage` etc. |
| `target` | out | Target | The hit entity; connect to `DealDamage.targets` |

Always pair one `MeleeSwing` with exactly one `MeleeHitHook`. Connect `MeleeHitHook.target` → `DealDamage.targets`.

---

### SpawnProjectileFromPool

> The unpooled `SpawnProjectile` node has been **removed** — all graph projectiles spawn from a pool.
> Pair a `CreateObjectPool` (on an `OnInit` event) with `SpawnProjectileFromPool` (on cast). Flight
> behaviour (speed, lifetime, bounce, masks, thresholds) lives on the `ProjectileSpec` the pool vends;
> the spawn node only decides the **volley** shape.

```json
{ "type": "SpawnProjectileFromPool", "id": "sp", "defaultCount": 1, "defaultSpread": 0.0,
  "formation": "Arc", "defaultSpacing": 1.0, "burstDelay": 0.0, "spawnOrigin": "Muzzle" }
```

| Port | Dir | Type | Description |
|---|---|---|---|
| `in` | in | Flow | |
| `pool` | in | Pool | Pool handle from `CreateObjectPool.pool` (required) |
| `spec` | in | Spec | Optional `LoadSpec` override (per-instance speed/scale/lifetime/bounce) |
| `count` | in | Float | Override count |
| `spread` | in | Float | Override spread (degrees) |
| `spacing` | in | Float | Override spacing (Parallel: lateral offset; Radial: ring radius) |
| `target` | in | Target | Aim target (e.g. from Target Nearest); else cast direction |
| `out` | out | Flow | After spawn |
| `hookOnHit` | out | Flow | Connect to `ProjectileHook` |
| `hookOnWall` | out | Flow | Hit non-combat solid geometry |
| `hookOnMiss` | out | Flow | Expiry |
| `hookOnMaxDistance` | out | Flow | |
| `hookOnDistanceTraveled` | out | Flow | Periodic trigger |
| `hookOnTimeTraveled` | out | Flow | Periodic trigger |

`formation`: `Arc` (spread evenly over spread°) · `Scatter` (random within spread°) · `Radial` (360° burst, target ignored) · `Parallel` (same dir, lateral offset by spacing).
`spawnOrigin`: `Muzzle` (caster origin) · `HookSource` (entity that triggered this hook — auto-ignored so the shot doesn't instantly re-hit it).
`burstDelay`: seconds between each projectile (0 = all at once).

---

### CreateObjectPool

```json
{ "type": "CreateObjectPool", "id": "pool1", "poolCapacity": 20, "growStep": 5 }
```

| Port | Dir | Type | Description |
|---|---|---|---|
| `in` | in | Flow | Run on `OnInit` only |
| `out` | out | Flow | |
| `pool` | out | Pool | Pass to `SpawnProjectileFromPool.pool` |

`prefab` is an asset reference — set in GraphView. Always use `OnInit` trigger for this node.

---

### ProjectileHook — hook entry for projectiles

```json
{ "type": "ProjectileHook", "id": "h1", "hook": "OnHit" }
```

| Port | Dir | Type | Description |
|---|---|---|---|
| `in` | in | Flow | Connect from `SpawnProjectile.hookOnHit` (etc.) |
| `out` | out | Flow | Chain to `DealDamage` etc. |
| `target` | out | Target | Hit entity; connect to `DealDamage.targets` |
| `projectile` | out | Projectile | The projectile that fired this hook |

`hook` values: `OnHit` · `OnMiss` · `OnMaxDistanceReached` · `OnDistanceTraveled` · `OnTimeTraveled`

---

### Delay

```json
{ "type": "Delay", "id": "dl", "delay": 0.3 }
```

| Port | Dir | Type | Description |
|---|---|---|---|
| `in` | in | Flow | |
| `duration` | in | Float | Data-driven wait (seconds). Overrides the inline `delay` when wired. |
| `out` | out | Flow | Resumes after the wait |

Parks the skill frame; resumes next scheduler tick after the wait. The wait is the `duration` port when wired, else the inline `delay`. Required for sequencing timed effects (e.g. ForceMoveStart → wait → ForceMoveStop).

---

### ForceMoveStart

```json
{ "type": "ForceMoveStart", "id": "fm1", "directionMode": "CastDirection" }
```

| Port | Dir | Type | Description |
|---|---|---|---|
| `in` | in | Flow | |
| `out` | out | Flow | |

`directionMode` values:
- `CastDirection` — direction the skill was cast (where the player was moving/aiming at activation)
- `AwayFromOrigin` — direction from skill origin outward (useful for knockback on the caster)

To dash in the player's movement direction, use `CastDirection` — `SkillUsage.TryActivate` passes `CurrentMovementDirection` as the cast direction automatically.

---

### ForceMoveStop

```json
{ "type": "ForceMoveStop", "id": "fm2" }
```

| Port | Dir | Type | Description |
|---|---|---|---|
| `in` | in | Flow | |
| `out` | out | Flow | |

Always pair with a preceding `ForceMoveStart`. Pattern: `ForceMoveStart → Delay → ForceMoveStop`.

---

### PlayAnimation

```json
{ "type": "PlayAnimation", "id": "pa1", "parameter": "Attack", "isBool": false, "value": 1.0 }
```

| Port | Dir | Type | Description |
|---|---|---|---|
| `in` | in | Flow | |
| `out` | out | Flow | |

Sets an Animator parameter. `isBool: false` → float/trigger parameter; `isBool: true` → bool parameter (value > 0 = true).

---

### SpawnVfx

```json
{ "type": "SpawnVfx", "id": "vfx1", "attachToUser": true, "lifetime": 1.5 }
```

| Port | Dir | Type | Description |
|---|---|---|---|
| `in` | in | Flow | |
| `out` | out | Flow | |

`vfxPrefab` must be set in GraphView (asset reference). `attachToUser: true` parents the VFX to the caster's transform.

---

### Branch

```json
{ "type": "Branch", "id": "br" }
```

| Port | Dir | Type | Description |
|---|---|---|---|
| `in` | in | Flow | |
| `cond` | in | Bool | True = take `true` path |
| `true` | out | Flow | |
| `false` | out | Flow | |

---

### Sequence

```json
{ "type": "Sequence", "id": "sq", "outputCount": 3 }
```

| Port | Dir | Type | Description |
|---|---|---|---|
| `in` | in | Flow | |
| `out0`…`outN` | out | Flow | Runs each in order |

---

### Parallel

```json
{ "type": "Parallel", "id": "pl", "outputCount": 2 }
```

Same ports as `Sequence`. Runs all branches simultaneously (same frame, no scheduling gap).

---

### Constant

```json
{ "type": "Constant", "id": "c1", "value": 2.0 }
```

| Port | Dir | Type | Description |
|---|---|---|---|
| `value` | out | Float | The constant |

---

### GetPlayerStat / GetTargetStat

```json
{ "type": "GetPlayerStat", "id": "ps", "stat": "Damage" }
{ "type": "GetTargetStat", "id": "ts", "stat": "MaxHealth" }
```

| Port | Dir | Type |
|---|---|---|
| `value` | out | Float |

---

### GetStatusStackCount

```json
{ "type": "GetStatusStackCount", "id": "sc", "tag": "Burning", "queryTarget": true }
```

| Port | Dir | Type | Description |
|---|---|---|---|
| `value` | out | Float | Number of stacks of `tag` on the target (`queryTarget: true`) or the user (`false`) |

Feed it into `SpawnProjectile.count` (e.g. via `Arithmetic Add 1`), into `Compare` (e.g. `≥ 5 stacks`), or into a `DealDamage` multiplier.

---

### TargetNearest / TargetNearestPrecise

```json
{ "type": "TargetNearest",        "id": "tn", "maxRange": 0 }
{ "type": "TargetNearestPrecise", "id": "tp", "radius": 15 }
```

| Port | Dir | Type | Description |
|---|---|---|---|
| `target` | out | Target | The resolved nearest entity, evaluated on demand by the consumer |

**Pure data nodes** (no flow ports). Wire the `target` output into a `SpawnProjectileFromPool`'s `target`
input or a `DealDamage`'s `targets` input; the consumer evaluates the query when it runs and aims/hits
that entity. Centered on `ctx.HookSource` (the hit enemy) inside a hook, else `ctx.Origin`; both the
caster and the hook source are excluded so a secondary shot picks a *different* enemy.

- `TargetNearest` (Fast) — snapshot scan of registered entities, no physics, no allocation. `maxRange` 0 = unlimited.
- `TargetNearestPrecise` — `Physics.OverlapSphereNonAlloc` within `radius`, range-culled.

---

### Arithmetic

```json
{ "type": "Arithmetic", "id": "ar", "op": "Multiply" }
```

| Port | Dir | Type |
|---|---|---|
| `a` | in | Float |
| `b` | in | Float |
| `value` | out | Float |

`op` values: `Add` · `Subtract` · `Multiply` · `Divide` · `Min` · `Max`

---

### TargetHasStatus / Chance / Compare

```json
{ "type": "TargetHasStatus", "id": "th", "tag": "Stunned" }
{ "type": "Chance", "id": "ch", "probability": 0.25 }
{ "type": "Compare", "id": "cm", "op": "Greater" }
```

All output `value` (Bool). Connect to `Branch.cond`.

`Compare` ports: `a` (in Float), `b` (in Float), `value` (out Bool).
`op` values: `Less` · `LessOrEqual` · `Greater` · `GreaterOrEqual` · `Equal` · `NotEqual`

---

### HitHasTag

```json
{ "type": "HitHasTag", "id": "tag", "tag": "Enemy" }
```

Bool predicate: does the current hit target carry this `CombatTag`? Use in an On Hit chain to branch on
what was struck (e.g. a fire `Volume` vs an `Enemy`). Output `result` → `Branch.cond`.

---

### Get Variable / Set Variable (blackboard)

```json
{ "type": "GetVariable", "id": "g", "variableId": "<picked-in-GraphView>" }
{ "type": "SetVariable", "id": "s", "variableId": "<picked-in-GraphView>" }
```

Read/write a typed **blackboard** variable (Skill scope — persists across casts on the same entity).
Variables are defined on the asset's blackboard and referenced **by dropdown in the GraphView**, not by
typing an id in JSON — so author these nodes in the editor. `GetVariable` outputs `value` (Bool variables
output Bool → wire straight into a Branch; numeric → Float). `SetVariable` has `in`, `value`, `out`.
Typical read-modify-write: `Get → Arithmetic(+1) → Set → Compare → Branch`.

---

### LoadSpec (per-graph ProjectileSpec overrides)

```json
{ "type": "LoadProjectileSpec", "id": "ls", "overrideSpeed": true, "speed": 40.0 }
```

Loads a `ProjectileSpec` (assign in GraphView) and optionally overrides individual fields
(`speed`/`scale`/`lifetime`/`bounce`) — a wired port > an enabled inline value > inherit from the Spec.
Wire the `spec` output into a `SpawnProjectileFromPool`'s `spec` input. The pool still provides the prefab
and base behaviour; LoadSpec only contributes its overrides — so one Spec + one pool can serve many stat
variants (e.g. a 20-speed shot whose sub-shots fly at 40).

---

### Projectile control (inside a projectile hook)

```json
{ "type": "DespawnProjectile",   "id": "dp" }
{ "type": "SetProjectileScale",  "id": "ps" }
{ "type": "SetProjectileSpeed",  "id": "pv" }
```

Act on the projectile that triggered the current hook (no-op elsewhere). `DespawnProjectile` expires it
(use with `despawnOnHit` off on the Spec for graph-driven pierce: count hits in a blackboard variable and
despawn at N). `SetProjectileScale` / `SetProjectileSpeed` take a Float `value` to grow/shrink or
accelerate/slow the projectile mid-flight (e.g. on an On Time / On Distance hook).

---

### Link (wire relay)

```json
{ "type": "Link", "id": "lk" }
```

Pass-through relay with no effect — re-route long Flow or data wires to keep the graph readable. Has Flow
`in`/`out` and a `var` data pass-through.

---

## Enum quick-reference

### SkillTrigger (Event.trigger)
`OnActivate` · `OnTick` · `OnEnd` · `OnInit` · `OnHit` · `OnMiss` · `OnDeath` · `OnRespawn`
(only `OnActivate` and `OnInit` execute today — the rest bake but don't fire yet)

### CombatTag (HitHasTag / ProjectileSpec masks)
`Player` · `Enemy` · `Ally` · `Destructible` · `Volume`

### ProjectileFormation (SpawnProjectileFromPool.formation)
`Arc` · `Scatter` · `Radial` · `Parallel`

### SpawnOriginMode (SpawnProjectileFromPool.spawnOrigin)
`Muzzle` · `HookSource`

### VarType (blackboard variable)
`Float` · `Int` · `Bool`

### SkillTargeting (asset-level field)
`Forward` · `Targeted` · `Self` · `Positional`

### SkillTag (asset-level tags array)
`Projectile` · `Melee` · `Spell` · `Movement` · `Area` · `Fire` · `Cold` · `Physical` · `Lightning` · `Burst`

### StatusTag (ApplyStatus/RemoveStatus/TargetHasStatus/GetStatusStackCount)
`LostControl` · `Stunned` · `Hasted` · `Slowed` · `Burning` · `Shocked` · `Bleeding` · `Frozen`

### StatusStacking (ApplyStatus.stacking)
`Refresh` · `Stack` · `Ignore`

### DotMode (ApplyStatus.dotMode)
`None` · `Snapshot` · `Live`

### StatType (ModifyStats/RemoveStatModifier/GetPlayerStat/GetTargetStat/ApplyStatus.linkedStat)
`Damage` · `AttackSpeed` · `MaxHealth` · `HealthRegen` · `MoveSpeed`

### ForceMoveDirectionMode (ForceMoveStart.directionMode)
`CastDirection` · `AwayFromOrigin`

### ProjectileHook (hook)
`OnHit` · `OnMiss` · `OnMaxDistanceReached` · `OnDistanceTraveled` · `OnTimeTraveled` · `OnHitWall`

### ArithOp (Arithmetic.op)
`Add` · `Subtract` · `Multiply` · `Divide` · `Min` · `Max`

### CompareOp (Compare.op)
`Less` · `LessOrEqual` · `Greater` · `GreaterOrEqual` · `Equal` · `NotEqual`

---

## Example: Melee attack

```json
{
  "id": "skill_melee",
  "displayName": "Melee",
  "cooldown": 0.5,
  "maxCharges": 1,
  "targeting": "Targeted",
  "tags": ["Melee"],
  "nodes": [
    { "type": "Event",        "id": "n1", "trigger": "OnActivate" },
    { "type": "MeleeSwing",   "id": "sw", "reach": 1.2, "radius": 1.0, "lockMovement": true, "lockDuration": 0.2, "animationTrigger": "Attack" },
    { "type": "MeleeHitHook", "id": "mh" },
    { "type": "DealDamage",   "id": "d1", "defaultMultiplier": 1.0 }
  ],
  "edges": [
    { "from": "n1.out",       "to": "sw.in" },
    { "from": "sw.hookOnHit", "to": "mh.in" },
    { "from": "mh.out",       "to": "d1.in" },
    { "from": "mh.target",    "to": "d1.targets" }
  ]
}
```

---

## Example: Dash (ForceMove + LostControl)

```json
{
  "id": "skill_dash",
  "displayName": "Dash",
  "cooldown": 1.0,
  "maxCharges": 1,
  "targeting": "Self",
  "tags": ["Movement"],
  "nodes": [
    { "type": "Event",         "id": "n1", "trigger": "OnActivate" },
    { "type": "ApplyStatus",   "id": "lc", "tag": "LostControl", "defaultDuration": 0.25, "stacking": "Refresh", "applyToTarget": false },
    { "type": "ForceMoveStart","id": "fm", "directionMode": "CastDirection" },
    { "type": "Delay",         "id": "dl", "delay": 0.25 },
    { "type": "ForceMoveStop", "id": "fs" }
  ],
  "edges": [
    { "from": "n1.out", "to": "lc.in" },
    { "from": "lc.out", "to": "fm.in" },
    { "from": "fm.out", "to": "dl.in" },
    { "from": "dl.out", "to": "fs.in" }
  ]
}
```

`ApplyStatus(LostControl)` must come BEFORE `ForceMoveStart`. `LostControl` suppresses player input but forced-move still drives movement — resulting in a clean dash. Duration of `LostControl` should match the `Delay` value so control returns exactly when the dash ends.

---

## Example: Projectile (shoot)

```json
{
  "id": "skill_shoot",
  "displayName": "Shoot",
  "cooldown": 0.3,
  "maxCharges": 1,
  "targeting": "Forward",
  "tags": ["Projectile"],
  "nodes": [
    { "type": "Event",                   "id": "init", "trigger": "OnInit" },
    { "type": "CreateObjectPool",        "id": "pool", "poolCapacity": 20, "growStep": 4 },
    { "type": "Event",                   "id": "n1", "trigger": "OnActivate" },
    { "type": "SpawnProjectileFromPool", "id": "sp", "defaultCount": 1, "defaultSpread": 0.0 },
    { "type": "ProjectileHook",          "id": "h1", "hook": "OnHit" },
    { "type": "DealDamage",              "id": "d1", "defaultMultiplier": 1.0 }
  ],
  "edges": [
    { "from": "init.out",     "to": "pool.in" },
    { "from": "n1.out",       "to": "sp.in" },
    { "from": "pool.pool",    "to": "sp.pool" },
    { "from": "sp.hookOnHit", "to": "h1.in" },
    { "from": "h1.out",       "to": "d1.in" },
    { "from": "h1.target",    "to": "d1.targets" }
  ]
}
```

Assign a `ProjectileSpec` to the `CreateObjectPool` node in the GraphView after JSON import (it carries the prefab + flight behaviour). `sp.out` continues the main flow immediately after spawn; the hook runs later on collision.

---

## Example: Conditional on-hit (apply slow if target is stunned)

```json
{
  "nodes": [
    { "type": "Event",                   "id": "init", "trigger": "OnInit" },
    { "type": "CreateObjectPool",        "id": "pool", "poolCapacity": 20, "growStep": 4 },
    { "type": "Event",                   "id": "n1", "trigger": "OnActivate" },
    { "type": "SpawnProjectileFromPool", "id": "sp", "defaultCount": 1, "defaultSpread": 0.0 },
    { "type": "ProjectileHook",          "id": "h1", "hook": "OnHit" },
    { "type": "DealDamage",              "id": "d1", "defaultMultiplier": 1.0 },
    { "type": "TargetHasStatus",         "id": "th", "tag": "Stunned" },
    { "type": "Branch",                  "id": "br" },
    { "type": "ApplyStatus",             "id": "sl", "tag": "Slowed", "defaultDuration": 2.0, "stacking": "Refresh", "applyToTarget": true }
  ],
  "edges": [
    { "from": "init.out",     "to": "pool.in" },
    { "from": "pool.pool",    "to": "sp.pool" },
    { "from": "n1.out",       "to": "sp.in" },
    { "from": "sp.hookOnHit", "to": "h1.in" },
    { "from": "h1.out",       "to": "d1.in" },
    { "from": "h1.target",    "to": "d1.targets" },
    { "from": "d1.out",       "to": "br.in" },
    { "from": "th.value",     "to": "br.cond" },
    { "from": "br.true",      "to": "sl.in" }
  ]
}
```

---

## Baking workflow

1. Author the skill (GraphView or JSON import).
2. Click **Bake & Save** in the skill graph window toolbar. The asset YAML gets a populated `baked:` section.
3. If baking produced wrong results (e.g. node baker code compiled after the asset was first imported): open the asset YAML, set `Ops: []` under `baked:`, save. Unity reimports and the postprocessor rebakes with the current compiled code.
4. Do **not** clear `Ops: []` during normal iteration — the hash-guarded auto-rebake handles edit-time changes.

---

## Example: Pyromaniac Shells (stacking ignite, stack-scaled, smart secondary volley)

Demonstrates the DoT, stack-count, linked-modifier, and targeting primitives together.

```json
{
  "id": "skill_pyromaniac_shells",
  "displayName": "Pyromaniac Shells",
  "cooldown": 0.4,
  "maxCharges": 1,
  "targeting": "Forward",
  "tags": ["Projectile", "Fire"],
  "nodes": [
    { "type": "Event",                   "id": "init", "trigger": "OnInit" },
    { "type": "CreateObjectPool",        "id": "pool1", "poolCapacity": 24, "growStep": 6 },
    { "type": "CreateObjectPool",        "id": "pool2", "poolCapacity": 24, "growStep": 6 },

    { "type": "Event",               "id": "ev", "trigger": "OnActivate" },
    { "type": "GetStatusStackCount", "id": "pc", "tag": "Hasted", "queryTarget": false },
    { "type": "Constant",            "id": "one", "value": 1.0 },
    { "type": "Arithmetic",          "id": "cnt", "op": "Add" },
    { "type": "SpawnProjectileFromPool", "id": "sp" },

    { "type": "ProjectileHook", "id": "h1", "hook": "OnHit" },
    { "type": "DealDamage",     "id": "d1", "defaultMultiplier": 1.2 },
    { "type": "Chance",         "id": "ch", "probability": 0.10 },
    { "type": "Branch",         "id": "brIg" },
    { "type": "ApplyStatus",    "id": "ig", "tag": "Burning", "defaultDuration": 4.0, "stacking": "Stack",
        "applyToTarget": true, "maxStacks": 5, "dotMode": "Live", "dotFraction": 0.1, "dotInterval": 1.0 },

    { "type": "TargetHasStatus", "id": "ths", "tag": "Burning" },
    { "type": "Branch",          "id": "brPy" },
    { "type": "ApplyStatus",     "id": "py", "tag": "Hasted", "defaultDuration": 5.0, "stacking": "Stack",
        "applyToTarget": false, "useLinkedModifier": true, "linkedStat": "Damage", "linkedPerStack": 0.1 },

    { "type": "GetStatusStackCount", "id": "bc", "tag": "Burning", "queryTarget": true },
    { "type": "Constant",            "id": "five", "value": 5.0 },
    { "type": "Compare",             "id": "cmp", "op": "GreaterOrEqual" },
    { "type": "Branch",              "id": "brVolley" },
    { "type": "TargetNearest",       "id": "tn", "maxRange": 0 },
    { "type": "GetStatusStackCount", "id": "pc2", "tag": "Hasted", "queryTarget": false },
    { "type": "SpawnProjectileFromPool", "id": "sp2" },

    { "type": "ProjectileHook", "id": "h2", "hook": "OnHit" },
    { "type": "DealDamage",     "id": "d2", "defaultMultiplier": 0.5 },
    { "type": "Chance",         "id": "ch2", "probability": 0.05 },
    { "type": "Branch",         "id": "brIg2" },
    { "type": "ApplyStatus",    "id": "ig2", "tag": "Burning", "defaultDuration": 4.0, "stacking": "Stack",
        "applyToTarget": true, "maxStacks": 5, "dotMode": "Live", "dotFraction": 0.1, "dotInterval": 1.0 }
  ],
  "edges": [
    { "from": "init.out",   "to": "pool1.in" },
    { "from": "init.out",   "to": "pool2.in" },
    { "from": "pool1.pool", "to": "sp.pool" },
    { "from": "pool2.pool", "to": "sp2.pool" },

    { "from": "ev.out",     "to": "sp.in" },
    { "from": "pc.value",   "to": "cnt.a" },
    { "from": "one.value",  "to": "cnt.b" },
    { "from": "cnt.value",  "to": "sp.count" },

    { "from": "sp.hookOnHit", "to": "h1.in" },
    { "from": "h1.out",       "to": "d1.in" },
    { "from": "h1.target",    "to": "d1.targets" },
    { "from": "d1.out",       "to": "brIg.in" },
    { "from": "ch.value",     "to": "brIg.cond" },
    { "from": "brIg.true",    "to": "ig.in" },
    { "from": "ig.out",       "to": "brPy.in" },
    { "from": "brIg.false",   "to": "brPy.in" },
    { "from": "ths.value",    "to": "brPy.cond" },
    { "from": "brPy.true",    "to": "py.in" },
    { "from": "py.out",       "to": "brVolley.in" },
    { "from": "bc.value",     "to": "cmp.a" },
    { "from": "five.value",   "to": "cmp.b" },
    { "from": "cmp.value",    "to": "brVolley.cond" },
    { "from": "brVolley.true","to": "sp2.in" },
    { "from": "tn.target",    "to": "sp2.target" },
    { "from": "pc2.value",    "to": "sp2.count" },

    { "from": "sp2.hookOnHit", "to": "h2.in" },
    { "from": "h2.out",        "to": "d2.in" },
    { "from": "h2.target",     "to": "d2.targets" },
    { "from": "d2.out",        "to": "brIg2.in" },
    { "from": "ch2.value",     "to": "brIg2.cond" },
    { "from": "brIg2.true",    "to": "ig2.in" }
  ]
}
```

Notes:
- **Two pools** are created on `OnInit` (the event fans out to both); each `SpawnProjectileFromPool` is wired to its own pool. Assign a `ProjectileSpec` to each `CreateObjectPool` in the GraphView (the spec carries the prefab + speed/lifetime), then **Bake & Save**.
- **Pyromaniac stacks** are modelled as a `Hasted`-tagged self-buff carrying a linked `Damage` modifier (+10%/stack) — the tag is just an identity; reuse any free `StatusTag`.
- **Projectile count** = `Pyromaniac stacks + 1` via `GetStatusStackCount(self) → Arithmetic Add 1 → count`.
- **Burn** is a `Live` DoT, capped at 5 stacks, ticking 10% of the player's current damage per second per stack.
- **5-stack volley**: `GetStatusStackCount(Burning, target) ≥ 5` gates the secondary spawn; `TargetNearest` is a data node whose `target` output feeds `sp2.target` so the volley aims at the nearest *other* enemy. Its hook deals 50% damage, 5% ignite, and does **not** grant Pyromaniac or split again.

---

## Adding a new node type (system update instructions)

1. Create a class in `Assets/Scripts/Skill/Graph/Nodes/` extending `SkillNode`.
2. Add `[Serializable]`, `[NodeInfo(NodeCategory.X, "Name", "Tooltip")]`.
3. Override `DefinePorts`.
4. Add an emit case to `SkillBaker.EmitFlow` (or `EmitData`/`EmitCondition`).
5. If a new opcode is needed: add to `OpCode.cs`, add execution in `SkillExecutor.Run`, add any managed fields to `ManagedOpData`/`ManagedOpDataBlittable`.
6. Update the node type table in this file and in `SkillSystem.md`.
7. The GraphView palette picks up the new type automatically via `TypeCache`.

The JSON serializer discovers fields by reflection on the node class — JSON keys must match C# field names exactly (case-sensitive).

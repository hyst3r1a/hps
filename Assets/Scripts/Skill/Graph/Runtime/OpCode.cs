namespace ARPG.Graph
{
    /// <summary>
    /// The instruction set executed by <see cref="SkillExecutor"/>. Each
    /// <see cref="SkillOp"/> carries an <see cref="OpCode"/> plus up to three
    /// integer operands (Dst/A/B) whose meaning is op-specific. Float math and
    /// predicate results live in the frame's register files (RegF / RegI); managed
    /// side-effects index into <see cref="SkillProgram.Managed"/>.
    ///
    /// Numbered with explicit values and grouped so new ops can be appended inside
    /// a group's reserved range without renumbering existing programs.
    /// </summary>
    public enum OpCode : ushort
    {
        // --- Data / math (write a float register Dst from A/B) ---
        Const          = 0,   // RegF[Dst] = ConstF[A]
        GetPlayerStat  = 1,   // RegF[Dst] = stats.GetStat((StatType)A)
        GetTargetStat  = 2,   // RegF[Dst] = targetStats.GetStat((StatType)A)
        // 3 retired (was GetSkillParam) — skill params now live in dedicated nodes / ProjectileSpec / blackboard.
        Add            = 4,   // RegF[Dst] = RegF[A] + RegF[B]
        Sub            = 5,   // RegF[Dst] = RegF[A] - RegF[B]
        Mul            = 6,   // RegF[Dst] = RegF[A] * RegF[B]
        Div            = 7,   // RegF[Dst] = RegF[A] / RegF[B]  (guarded)
        Min            = 8,   // RegF[Dst] = min(RegF[A], RegF[B])
        Max            = 9,   // RegF[Dst] = max(RegF[A], RegF[B])
        GetStatusStackCount = 10, // RegF[Dst] = statuses.Count((StatusTag)A); Flags&1 → target else user
        GetSkillVar         = 11, // read SkillVars[program][A] → Flags&1? RegI[Dst]=raw!=0 : RegF[Dst]=raw  (persistent across activations)
        // 12 retired (was GetProjVar) — projectile-scope variables no longer exist.
        // reserved 13..19 for future data/math

        // --- Predicates (write 0/1 into an int register Dst) ---
        CmpLt           = 20, // RegI[Dst] = RegF[A] <  RegF[B]
        CmpLe           = 21, // RegI[Dst] = RegF[A] <= RegF[B]
        CmpGt           = 22, // RegI[Dst] = RegF[A] >  RegF[B]
        CmpGe           = 23, // RegI[Dst] = RegF[A] >= RegF[B]
        CmpEq           = 24, // RegI[Dst] = RegF[A] == RegF[B]
        CmpNe           = 25, // RegI[Dst] = RegF[A] != RegF[B]
        Chance          = 26, // RegI[Dst] = xorshift(rng) < ConstF[A]
        TargetHasStatus = 27, // RegI[Dst] = statuses.Has((StatusTag)A)
        GearModAvail    = 28, // RegI[Dst] = gear mod A available (Phase 1: 0 stub)
        PassiveAvail    = 29, // RegI[Dst] = passive A available  (Phase 1: 0 stub)
        HitHasTag       = 30, // RegI[Dst] = (CombatWorld.GetTags(ctx.Target) & (CombatTag)A) != 0
        // reserved 31..39 for future predicates

        // --- Flow ---
        Jump            = 40, // Pc = A
        BranchIfZero    = 41, // if RegI[A] == 0 -> Pc = B
        BranchIfNotZero = 42, // if RegI[A] != 0 -> Pc = B
        DelayBarrier    = 43, // suspend: resumePc = A, seconds = RegF[B]
        Halt            = 44, // end of program; release frame
        // reserved 45..59 for future flow

        // --- Managed effects (call into the managed side-table) ---
        // 61 retired (was Op_SpawnProjectile) — all graph projectiles must use SpawnProjectileFromPool.
        Op_DealDamage             = 62, // damages Managed[A].TargetReg's GameObject if wired, else ctx.Target, by Stats.Damage * RegF[B]; B=multiplierReg
        Op_ApplyStatus            = 63, // resolves status target from ctx + Managed[A], applies (Tag, RegF[B], stacking); B=durationReg
        Op_RemoveStatus           = 64, // resolves status target from ctx + Managed[A], removes Tag
        Op_Log                    = 65, // Debug.Log(Managed[A].LogMessage + context summary)
        Op_CreatePool             = 66, // program.Pools[Managed[A].PoolSlot] = new ProjectilePool(Spec.Prefab, Capacity, GrowStep, holder, Spec)
        Op_SpawnProjectileFromPool= 67, // Pool.Get() instead of Instantiate; behavior + prefab from pool.Spec

        // --- Presentation / control ops (enqueue ViewCmd at the user; no sim mutation) ---
        Op_PlayAnimation          = 68, // ViewCmd.Animate(userId, Managed[A].Str, Flags&1 isBool, Flags&2 boolValue)
        Op_SpawnVfx               = 69, // ViewCmd.SpawnVfx(userId, Managed[A].Asset, pos, rot, Flags&1 attachToUser, Managed[A].DefaultLifetime)
        Op_ForceMoveStart         = 70, // ViewCmd.ForceMove(userId, dir resolved from ctx + Managed[A].IntA directionMode)
        Op_ForceMoveStop          = 71, // ViewCmd.ForceMoveStop(userId)
        Op_ModifyStatAdd          = 72, // SimCmd.AddModifier(targetOrUser, IntA stat, FloatA flat, FloatB mult, program-hash source)
        Op_ModifyStatRemove       = 73, // SimCmd.RemoveModifier(targetOrUser, IntA stat, program-hash source)
        Op_MeleeSwing             = 74, // OverlapSphere; for each hit → RunMeleeHook(subProgram); IntA=lockMovement, FloatA=reach, FloatB=radius, DefaultLifetime=lockDuration, LogMessage=animTrigger
        Op_TargetNearest          = 75, // CombatWorld snapshot: nearest entity to HookSource/Origin (FloatA=maxRange, 0=∞), excl. user+hookSrc → RegObj[Dst]
        Op_TargetNearestPrecise   = 76, // Physics.OverlapSphereNonAlloc(HookSource/Origin, FloatA=radius): nearest combat entity → RegObj[Dst]
        Op_SetSkillVar            = 77, // SkillVars[program][A] = reg[B] per Flags (bit0 Bool→RegI 0/1, bit1 Int→round RegF, else RegF)
        // 78 retired (was Op_SetProjVar) — projectile-scope variables no longer exist.
        Op_DespawnProjectile      = 79, // ctx.Projectile?.Expire()
        Op_SetProjectileScale     = 80, // ctx.Projectile?.SetScale(RegF[B])
        Op_SetProjectileSpeed     = 81, // ctx.Projectile?.SetSpeed(RegF[B])
        // reserved 82..127 for future managed ops

        Nop             = 0xFFFF, // no-op / TODO placeholder (e.g. stubbed projectile)
    }
}

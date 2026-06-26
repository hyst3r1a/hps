namespace ARPG.Graph
{
    /// <summary>
    /// When a skill program runs. Indexed into <c>SkillProgram.EntryByTrigger</c>.
    /// The numeric values are serialised into baked assets — do not reorder.
    /// </summary>
    public enum SkillTrigger
    {
        OnActivate = 0,
        OnTick     = 1,
        OnEnd      = 2,
        OnKill     = 3,
        OnHit      = 4,
        OnCrit     = 5,
        OnDodge    = 6,
        OnInit     = 7,
    }

    /// <summary>
    /// How the skill resolves its primary target. Stored on <see cref="SkillGraphAsset"/>
    /// and baked into <see cref="BakedSkillProgram"/>. Values match YAML serialisation.
    /// </summary>
    public enum SkillTargeting
    {
        Forward    = 0,
        Targeted   = 1,
        Self       = 2,
        Positional = 3,
    }

    /// <summary>
    /// Controls how multiple projectiles are arranged when count &gt; 1.
    /// </summary>
    public enum ProjectileFormation
    {
        /// <summary>Evenly spaced over the spread angle, centered on aim. (default)</summary>
        Arc,
        /// <summary>Random angle within the spread range.</summary>
        Scatter,
        /// <summary>360° even distribution; projectile origins placed on a circle of radius Spacing.</summary>
        Radial,
        /// <summary>Same direction as aim; origins offset laterally by Spacing.</summary>
        Parallel,
    }

    /// <summary>
    /// Where spawned projectiles originate from.
    /// </summary>
    public enum SpawnOriginMode
    {
        /// <summary>ctx.Origin (the caster's muzzle). Default.</summary>
        Muzzle,
        /// <summary>ctx.HookSource position — the entity that triggered the current hook (e.g. the hit enemy).
        /// Stable across TargetNearest calls that overwrite ctx.Target.</summary>
        HookSource,
    }
}

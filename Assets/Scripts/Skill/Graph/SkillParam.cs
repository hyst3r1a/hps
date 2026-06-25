namespace ARPG.Graph
{
    /// <summary>
    /// A modifiable skill parameter, the per-skill analogue of
    /// <see cref="StatType"/>. Data nodes (<c>GetSkillParam</c>) resolve these
    /// through a base+modifier pipeline so gear/passives can adjust them at
    /// runtime (e.g. "+1 <see cref="ProjectileCount"/>"), mirroring how
    /// <see cref="CharacterStats"/> folds <see cref="StatModifier"/>s.
    /// </summary>
    public enum SkillParam
    {
        ProjectileCount,
        ProjectileSpeed,
        ProjectileLifetime,
        SpreadAngle,
        PierceCount,
        BounceCount,
        ChainCount,
        ChainRadius,
        HomingStrength,
        AreaRadius,
        DamageMultiplier,
        CastSpeed,
        EffectDuration,
    }
}

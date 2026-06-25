namespace ARPG.Graph
{
    /// <summary>
    /// Classification tags on a <see cref="SkillGraphAsset"/>. Gear/passive/class
    /// modifiers match against these (e.g. "+1 projectile to all
    /// <see cref="Projectile"/> skills"). Distinct from <see cref="StatusTag"/>,
    /// which classifies runtime statuses on a character.
    /// </summary>
    public enum SkillTag
    {
        Projectile,
        Melee,
        Spell,
        Movement,
        Area,
        Channel,
        Buff,
        Debuff,
        Fire,
        Cold,
        Lightning,
        Physical,
        Chaos,
    }
}

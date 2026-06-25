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
}

namespace ARPG
{
    /// <summary>
    /// Identity for a status. Systems query the <see cref="StatusController"/>
    /// by tag (e.g. movement suppresses input while <see cref="LostControl"/>
    /// is active). Stacking/refresh is resolved per tag.
    /// </summary>
    public enum StatusTag
    {
        LostControl,
        Stunned,
        Hasted,
        Slowed,
        Burning,
        Shocked,
        Bleeding,
        Frozen,
    }
}

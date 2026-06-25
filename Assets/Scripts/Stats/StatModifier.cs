namespace ARPG
{
    /// <summary>
    /// A runtime modifier applied to a single stat. The final stat value is
    /// computed as <c>(base + Σ Flat) × Π Mult</c> over all active modifiers.
    /// Reference type so the same instance can be added and later removed
    /// (e.g. when a status expires) by identity.
    /// </summary>
    public sealed class StatModifier
    {
        public readonly StatType Stat;
        public readonly float Flat;
        public readonly float Mult;

        /// <summary>Optional owner (status, effect, etc.) for bookkeeping.</summary>
        public readonly object Source;

        public StatModifier(StatType stat, float flat = 0f, float mult = 1f, object source = null)
        {
            Stat = stat;
            Flat = flat;
            Mult = mult;
            Source = source;
        }
    }
}

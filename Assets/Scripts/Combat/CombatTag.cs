using System;

namespace ARPG
{
    /// <summary>
    /// Classification flags for a combat entity, used by projectiles to decide what they
    /// interact with. A projectile carries a <c>hitMask</c> (tags it reacts to) and a
    /// <c>solidMask</c> (subset that blocks/despawns it); an entity whose tags intersect
    /// <c>hitMask</c> but not <c>solidMask</c> is passed through while still firing the hook
    /// (e.g. a fire <see cref="Volume"/> that ignites a passing shot).
    ///
    /// Bitmask so an entity can hold several roles at once (e.g. a destructible ally).
    /// Extend with new powers of two as needed.
    /// </summary>
    [Flags]
    public enum CombatTag
    {
        None         = 0,
        Player       = 1 << 0,
        Enemy        = 1 << 1,
        Ally         = 1 << 2,
        Destructible = 1 << 3,
        Volume       = 1 << 4,
        Everything   = ~0,
    }
}

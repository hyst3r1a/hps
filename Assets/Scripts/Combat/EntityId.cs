using System;

namespace ARPG
{
    /// <summary>
    /// Generational handle to a combat entity. <see cref="Index"/> addresses the
    /// flat arrays in <see cref="CombatWorld"/>; <see cref="Gen"/> guards against
    /// stale references to destroyed/recycled slots. Default value is invalid.
    /// </summary>
    public readonly struct EntityId : IEquatable<EntityId>
    {
        public readonly int  Index;
        public readonly uint Gen;

        /// <summary>Sentinel for "no entity". Index == 0 and Gen == 0.</summary>
        public static readonly EntityId Invalid = default;

        /// <summary>True when this handle was ever assigned a real slot.</summary>
        public bool IsValid => Index > 0;

        public EntityId(int index, uint gen) { Index = index; Gen = gen; }

        public bool Equals(EntityId other) => Index == other.Index && Gen == other.Gen;
        public override bool Equals(object obj) => obj is EntityId e && Equals(e);
        public override int GetHashCode() => HashCode.Combine(Index, Gen);
        public static bool operator ==(EntityId a, EntityId b) => a.Equals(b);
        public static bool operator !=(EntityId a, EntityId b) => !a.Equals(b);
        public override string ToString() => IsValid ? $"Entity({Index}:gen{Gen})" : "Entity(invalid)";
    }
}

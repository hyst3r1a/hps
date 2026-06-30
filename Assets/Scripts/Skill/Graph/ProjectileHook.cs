namespace ARPG.Graph
{
    /// <summary>
    /// Lifecycle hooks a projectile exposes to its subgraph. Each hook is rooted by a
    /// <see cref="ProjectileHookNode"/> and bakes into its own entry point in the projectile
    /// sub-program (a <see cref="SubProgramRef"/> inside the shared op array).
    /// </summary>
    public enum ProjectileHook
    {
        OnHit,
        OnMiss,
        OnMaxDistanceReached,
        OnDistanceTraveled,
        OnTimeTraveled,
        // Appended (not reordered) so existing baked HookEntry indices stay stable.
        OnHitWall,
    }
}

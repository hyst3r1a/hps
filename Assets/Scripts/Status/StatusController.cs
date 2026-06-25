using System.Collections.Generic;
using UnityEngine;

namespace ARPG
{
    /// <summary>
    /// Tracks the active <see cref="StatusInstance"/>s on a character, ticking
    /// their durations and resolving stacking by tag. Other systems query it
    /// (e.g. <c>Has(StatusTag.LostControl)</c>) rather than poking each other.
    ///
    /// Beyond plain tag+timer behaviour it drives two numeric consequences that
    /// only the status layer can time correctly:
    ///  • <b>Damage over time</b> — DoT instances tick damage (snapshot or live)
    ///    through the deferred <see cref="SkillCommandBuffer"/> so it flows through
    ///    the same Burst damage/death path as everything else.
    ///  • <b>Stack-linked stat modifiers</b> — a single stat modifier whose magnitude
    ///    tracks a tag's live stack count, recomputed whenever the count changes.
    /// </summary>
    public sealed class StatusController : MonoBehaviour
    {
        private readonly List<StatusInstance> _active = new();

        /// <summary>
        /// Applies a status, resolving against any existing instance with the
        /// same tag per the new status's <see cref="StatusInstance.Stacking"/>.
        /// </summary>
        public void Apply(StatusInstance status)
        {
            if (status == null)
                return;

            StatusInstance existing = Find(status.Tag);

            if (existing != null)
            {
                switch (status.Stacking)
                {
                    case StatusStacking.Ignore:
                        return;

                    case StatusStacking.Refresh:
                        // Count is unchanged, so any linked modifier keeps its magnitude.
                        existing.Remaining = Mathf.Max(existing.Remaining, status.Duration);
                        return;

                    case StatusStacking.Stack:
                        if (status.MaxStacks > 0 && Count(status.Tag) >= status.MaxStacks)
                        {
                            // At cap: replace the weakest (least time left) stack with the
                            // incoming one. Count stays constant, so no modifier recompute.
                            ReplaceWeakest(status);
                            return;
                        }
                        break;
                }
            }

            _active.Add(status);

            if (status.HasLinkedMod)
                RecomputeLinkedModifier(status.Tag, status.LinkedStat, status.LinkedPerStack);
        }

        /// <summary>Removes every active instance of <paramref name="tag"/>.</summary>
        public void Remove(StatusTag tag)
        {
            bool hadLinked = false;
            StatType linkedStat = default;
            float linkedPerStack = 0f;

            for (int i = _active.Count - 1; i >= 0; i--)
            {
                if (_active[i].Tag != tag)
                    continue;

                if (_active[i].HasLinkedMod)
                {
                    hadLinked = true;
                    linkedStat = _active[i].LinkedStat;
                    linkedPerStack = _active[i].LinkedPerStack;
                }

                _active.RemoveAt(i);
            }

            if (hadLinked)
                RecomputeLinkedModifier(tag, linkedStat, linkedPerStack);
        }

        public bool Has(StatusTag tag)
        {
            return Find(tag) != null;
        }

        public int Count(StatusTag tag)
        {
            int count = 0;

            for (int i = 0; i < _active.Count; i++)
            {
                if (_active[i].Tag == tag)
                    count++;
            }

            return count;
        }

        private void Update()
        {
            float dt = Time.deltaTime;

            // Resolved lazily on first DoT tick — most controllers carry no DoT.
            EntityId self = EntityId.Invalid;
            bool selfResolved = false;

            for (int i = _active.Count - 1; i >= 0; i--)
            {
                StatusInstance status = _active[i];

                if (status.IsDot)
                {
                    if (!selfResolved)
                    {
                        self = CombatWorld.Resolve(gameObject.GetInstanceID());
                        selfResolved = true;
                    }

                    status.TickAccum += dt;
                    while (status.TickAccum >= status.DotInterval)
                    {
                        status.TickAccum -= status.DotInterval;
                        if (self.IsValid && !CombatWorld.IsDead(self))
                        {
                            float amount = status.Mode == DotMode.Live
                                ? status.DotFraction * CombatWorld.BaseDamage(status.Source)
                                : status.DotTickDamage;
                            if (amount > 0f)
                                SkillCommandBuffer.Enqueue(SimCmd.Damage(self, amount));
                        }
                    }
                }

                if (status.IsPermanent)
                    continue;

                status.Remaining -= dt;

                if (status.Remaining > 0f)
                    continue;

                _active.RemoveAt(i);

                if (status.HasLinkedMod)
                    RecomputeLinkedModifier(status.Tag, status.LinkedStat, status.LinkedPerStack);
            }
        }

        private void OnDisable()
        {
            _active.Clear();
        }

        private StatusInstance Find(StatusTag tag)
        {
            for (int i = 0; i < _active.Count; i++)
            {
                if (_active[i].Tag == tag)
                    return _active[i];
            }

            return null;
        }

        // Replace the instance of the incoming tag with the least time remaining.
        private void ReplaceWeakest(StatusInstance incoming)
        {
            int weakest = -1;
            float least = float.MaxValue;

            for (int i = 0; i < _active.Count; i++)
            {
                if (_active[i].Tag != incoming.Tag) continue;
                if (_active[i].Remaining < least)
                {
                    least = _active[i].Remaining;
                    weakest = i;
                }
            }

            if (weakest >= 0)
                _active[weakest] = incoming;
        }

        /// <summary>
        /// Maintains a single stat modifier whose magnitude tracks the live stack
        /// count of <paramref name="tag"/>: removes the prior one and re-adds
        /// <c>mult = 1 + perStack × count</c> (or nothing at zero stacks).
        /// </summary>
        private void RecomputeLinkedModifier(StatusTag tag, StatType stat, float perStack)
        {
            EntityId self = CombatWorld.Resolve(gameObject.GetInstanceID());
            if (!self.IsValid) return;

            int source = LinkedModSource(tag);
            CombatWorld.RemoveModifier(self, stat, source);

            int count = Count(tag);
            if (count > 0)
                CombatWorld.AddModifier(self, stat, 0f, 1f + perStack * count, source);
        }

        // Stable, allocation-free modifier source id namespaced away from skill-program
        // hashes ("LM" high bytes + tag).
        private static int LinkedModSource(StatusTag tag) => unchecked((int)0x4C4D0000 | (int)tag);
    }
}

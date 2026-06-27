using System.Collections.Generic;
using UnityEngine;

namespace ARPG.Graph
{
    /// <summary>
    /// MonoBehaviour host for the node-graph VM. Owns the frame pool and the delay
    /// scheduler, activates compiled <see cref="SkillProgram"/>s, ticks parked
    /// frames each Update, and runs projectile and melee hook sub-programs via
    /// <see cref="RunHook"/> / <see cref="RunMeleeHook"/>.
    /// </summary>
    public sealed class SkillGraphRunner : MonoBehaviour
    {
        [Tooltip("Parent Transform for inactive pooled projectiles. " +
                 "Auto-created as a child of this GameObject if not assigned.")]
        [SerializeField] private Transform poolHolder;

        /// <summary>Parent for inactive pooled objects. Auto-created on first access.</summary>
        public Transform PoolHolder
        {
            get
            {
                if (poolHolder != null) return poolHolder;
                var go = new UnityEngine.GameObject("ProjectilePool");
                go.transform.SetParent(transform, worldPositionStays: false);
                poolHolder = go.transform;
                return poolHolder;
            }
        }

        private readonly SkillFramePool _pool      = new();
        private SkillScheduler          _scheduler;

        /// <summary>Exposed so SkillExecutor can queue burst-spawn entries without coroutines.</summary>
        public SkillScheduler Scheduler => _scheduler;

        // Per-program mutable float state shared across all activations of that skill on this entity.
        private readonly Dictionary<SkillProgram, float[]> _skillVars = new();

        /// <summary>
        /// Returns (or lazily creates) the persistent float array for a given skill program on this runner.
        /// Index with the slot numbers emitted by GetSkillVariable/SetSkillVariable nodes.
        /// </summary>
        public float[] GetSkillVars(SkillProgram program)
        {
            if (!_skillVars.TryGetValue(program, out float[] vars))
            {
                if (program.PersistentCount > 0)
                {
                    vars = new float[program.PersistentCount];
                    // Seed declared blackboard defaults instead of zero.
                    float[] defs = program.SkillVarDefaults;
                    int n = defs != null ? System.Math.Min(defs.Length, vars.Length) : 0;
                    for (int i = 0; i < n; i++) vars[i] = defs[i];
                }
                else vars = System.Array.Empty<float>();
                _skillVars[program] = vars;
            }
            return vars;
        }

        private void Awake()
        {
            // Pass 'this' so the scheduler can forward runner to resumed continuations
            // that contain Op_SpawnProjectile.
            _scheduler = new SkillScheduler(_pool, this);
        }

        /// <summary>
        /// Activates a baked program, running its <see cref="SkillTrigger.OnActivate"/>
        /// entry point. The frame is pool-owned and may be recycled after the program halts.
        /// </summary>
        public void Activate(
            SkillProgram program,
            CharacterStats stats,
            Transform origin,
            Vector3 direction,
            GameObject target = null)
        {
            if (program == null) return;

            if (_scheduler == null)
                _scheduler = new SkillScheduler(_pool, this);

            var context = new SkillContext
            {
                User      = gameObject,
                Stats     = stats,
                Statuses  = GetComponent<StatusController>(),
                Origin    = origin != null ? origin : transform,
                Direction = direction,
            };
            context.SetTarget(target);

            int entry = program.EntryFor(SkillTrigger.OnActivate);
            if (entry < 0) return;

            SkillFrame frame = _pool.Acquire(program, context);
            SkillExecutor.Run(frame, entry, _scheduler, this);
        }

        /// <summary>
        /// Runs the <see cref="SkillTrigger.OnInit"/> entry point of
        /// <paramref name="program"/>, if it has one. Called once per program at
        /// startup (from <see cref="SkillUsage.Awake"/>) to create pools and do any
        /// other one-time setup that requires a live scene.
        /// </summary>
        public void RunInit(SkillProgram program)
        {
            if (program == null) return;
            int entry = program.EntryFor(SkillTrigger.OnInit);
            if (entry < 0) return;

            if (_scheduler == null) _scheduler = new SkillScheduler(_pool, this);

            var ctx = new SkillContext
            {
                User      = gameObject,
                Stats     = GetComponent<CharacterStats>(),
                Statuses  = GetComponent<StatusController>(),
                Origin    = transform,
                Direction = transform.forward,
            };

            SkillFrame frame = _pool.Acquire(program, ctx);
            SkillExecutor.Run(frame, entry, _scheduler, this);
        }

        /// <summary>
        /// Fires a projectile lifecycle hook by running the matching entry of the
        /// projectile's sub-program. Builds a derivative <see cref="SkillContext"/>
        /// from the binding's source context and sets <see cref="SkillContext.Target"/>
        /// to the hit object. No-ops when the hook has no graph.
        /// </summary>
        public void RunHook(ProjectileBinding binding, ProjectileHook hook, GameObject target, Projectile projectile = null)
        {
            if (binding == null) return;

            SubProgramRef[] subs = binding.Program.SubPrograms;
            int idx = binding.SubProgramIndex;
            if (idx < 0 || idx >= subs.Length) return;

            SubProgramRef sub      = subs[idx];
            int[]         entries  = sub.HookEntry;
            int           hookIdx  = (int)hook;
            if (entries == null || hookIdx < 0 || hookIdx >= entries.Length) return;

            int entryPc = entries[hookIdx];
            if (entryPc < 0) return;

            if (_scheduler == null)
                _scheduler = new SkillScheduler(_pool, this);

            // Struct copy of the frozen activation snapshot; overwrite transient fields for this hook.
            SkillContext hookCtx = binding.SourceCtx;
            hookCtx.HasAim     = false;       // don't inherit parent's aim override
            hookCtx.SetTarget(target);
            hookCtx.HookSource  = target;     // stable; not overwritten by TargetNearest
            hookCtx.HookBinding = binding;
            hookCtx.Projectile  = projectile;

            SkillFrame frame = _pool.Acquire(binding.Program, hookCtx);
            frame.IsHook = true;
            SkillExecutor.Run(frame, entryPc, _scheduler, this);
        }

        /// <summary>
        /// Fires the melee OnHit hook sub-program for one hit target.
        /// Reuses the same <see cref="SubProgramRef"/> plumbing as projectile hooks;
        /// HookEntry[0] is always the OnHit entry.
        /// </summary>
        public void RunMeleeHook(SkillProgram program, int subProgIdx, SkillContext src, GameObject target)
        {
            SubProgramRef[] subs = program.SubPrograms;
            if (subProgIdx < 0 || subProgIdx >= subs.Length) return;

            int[] entries = subs[subProgIdx].HookEntry;
            if (entries == null || entries.Length == 0) return;

            int entryPc = entries[0]; // MeleeHook.OnHit = 0
            if (entryPc < 0) return;

            if (_scheduler == null)
                _scheduler = new SkillScheduler(_pool, this);

            var hookCtx = new SkillContext
            {
                User      = src.User,
                Stats     = src.Stats,
                Statuses  = src.Statuses,
                Origin    = src.Origin,
                Direction = src.Direction,
            };
            hookCtx.SetTarget(target);

            SkillFrame frame = _pool.Acquire(program, hookCtx);
            frame.IsHook = true;
            SkillExecutor.Run(frame, entryPc, _scheduler, this);
        }

        private void Update() => _scheduler?.Tick(Time.deltaTime);
    }
}

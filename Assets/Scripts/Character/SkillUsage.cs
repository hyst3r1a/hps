using System.Collections.Generic;
using ARPG.Graph;
using UnityEngine;
using UnityEngine.InputSystem;

namespace ARPG
{
    /// <summary>
    /// Drives skill activations on a character via player input. Reads all
    /// <see cref="SkillGraphAsset"/>s from <see cref="SkillRepository"/>, bakes
    /// them once at Awake, runs their <see cref="SkillTrigger.OnInit"/> programs
    /// (pool creation etc.), then activates the baked <see cref="SkillProgram"/>
    /// through <see cref="SkillGraphRunner"/> on each relevant input event.
    /// </summary>
    public sealed class SkillUsage : MonoBehaviour
    {
        [Header("Refs")]
        [SerializeField] private CharacterStats  stats;
        [SerializeField] private SkillRepository skillRepo;
        [Tooltip("Weapon muzzle / barrel tip Transform — projectiles spawn here. " +
                 "Spawning at character root hits the ground immediately.")]
        [SerializeField] private Transform       projectileOrigin;

        [Header("Input")]
        [SerializeField] private InputActionReference shootAction;
        [SerializeField] private InputActionReference skill2Action;

        [Header("Skill IDs")]
        [SerializeField] private string shootSkillId = "Shoot";
        [SerializeField] private string skill2Id     = "Dash";

        [Header("Performance")]
        [Tooltip("Warm up each baked program at Awake (one inert cast) to JIT the VM " +
                 "and avoid the first-cast latency spike. No-op under IL2CPP (AOT).")]
        [SerializeField] private bool warmUpOnAwake = true;

        // ---- runtime ----
        private SkillGraphRunner _runner;
        private StatusController _statusController;

        private readonly Dictionary<string, SkillProgram>      _programs = new();
        private readonly Dictionary<string, SkillGraphAsset>   _assets   = new();

        // Charge system
        private readonly Dictionary<string, int>          _charges       = new();
        private readonly Dictionary<string, Queue<float>> _rechargeQueue = new();

        // ------------------------------------------------------------------ lifecycle --

        private void Awake()
        {
            if (stats    == null) stats    = GetComponent<CharacterStats>();
            if (skillRepo == null) skillRepo = GetComponent<SkillRepository>();

            _runner = GetComponent<SkillGraphRunner>();
            if (_runner == null) _runner = gameObject.AddComponent<SkillGraphRunner>();

            // Load every asset in the repository — prefers the pre-baked program,
            // falls back to runtime bake when unbaked.
            if (skillRepo != null)
            {
                foreach (SkillGraphAsset asset in skillRepo.All())
                {
                    if (asset == null || string.IsNullOrEmpty(asset.Id)) continue;
                    SkillProgram program = SkillBaker.Load(asset);
                    _programs[asset.Id] = program;
                    _assets[asset.Id]   = asset;
                }
            }

            // Run OnInit for each program — creates pools, pre-warms state, etc.
            foreach (var kv in _programs)
                _runner.RunInit(kv.Value);

#if ENABLE_MONO
            // Warm up the VM under Mono so the first real cast doesn't pay JIT cost.
            if (warmUpOnAwake)
                foreach (var kv in _programs)
                    SkillMockHarness.Warmup(kv.Value);
#endif
        }

        private void Start()
        {
            _statusController = GetComponent<StatusController>();
        }

        private void OnEnable()
        {
            shootAction?.action.Enable();
            skill2Action?.action.Enable();
        }

        private void OnDisable()
        {
            shootAction?.action.Disable();
            skill2Action?.action.Disable();
        }

        // ------------------------------------------------------------------ update --

        private void Update()
        {
            DrainRechargeQueues();

            // LostControl (applied e.g. during a dash) blocks ALL skill activations.
            if (_statusController == null) _statusController = GetComponent<StatusController>();
            bool canActivate = _statusController == null || !_statusController.Has(StatusTag.LostControl);

            if (canActivate && shootAction?.action != null && shootAction.action.IsPressed())
                TryActivate(shootSkillId, shoot: true);

            if (canActivate && skill2Action?.action != null && skill2Action.action.WasPressedThisFrame())
                TryActivate(skill2Id, shoot: false);
        }

        // ------------------------------------------------------------------ activation --

        private void TryActivate(string skillId, bool shoot)
        {
            if (!_programs.TryGetValue(skillId, out SkillProgram program)) return;
            if (!_assets.TryGetValue(skillId, out SkillGraphAsset asset))  return;

            if (stats == null) return;

            // Cooldown for the shoot skill is 1/AttackSpeed; for everything else use the asset cooldown.
            float cd = shoot
                ? 1f / Mathf.Max(0.01f, stats.AttackSpeed)
                : asset.Cooldown;

            if (!HasCharge(skillId, asset.MaxCharges)) return;

            Transform origin = projectileOrigin != null ? projectileOrigin : transform;

            Vector3 direction = origin.forward;
            if (!shoot)
            {
                // For movement skills use the WASD movement direction, not model facing.
                var ctrl = GetComponent<SimpleArpgController>();
                if (ctrl != null) direction = ctrl.CurrentMovementDirection;
            }

            if (shoot && projectileOrigin == null)
                Debug.LogWarning("[SkillUsage] Projectile Origin not assigned — spawning at root.", this);

            _runner.Activate(program, stats, origin, direction);
            ConsumeCharge(skillId, cd, asset.MaxCharges);
        }

        // ------------------------------------------------------------------ charge system --

        private void DrainRechargeQueues()
        {
            foreach (var kv in _rechargeQueue)
            {
                string       id    = kv.Key;
                Queue<float> queue = kv.Value;
                int max = MaxChargesFor(id);
                while (queue.Count > 0 && Time.time >= queue.Peek())
                {
                    queue.Dequeue();
                    _charges[id] = Mathf.Min(max, GetCharges(id) + 1);
                }
            }
        }

        private void EnsureInit(string skillId, int maxCharges)
        {
            if (!_charges.ContainsKey(skillId))       _charges[skillId]       = maxCharges;
            if (!_rechargeQueue.ContainsKey(skillId)) _rechargeQueue[skillId] = new Queue<float>();
        }

        private bool HasCharge(string skillId, int maxCharges)
        {
            EnsureInit(skillId, maxCharges);
            return _charges[skillId] > 0;
        }

        private void ConsumeCharge(string skillId, float rechargeDuration, int maxCharges)
        {
            EnsureInit(skillId, maxCharges);
            if (rechargeDuration <= 0f) return;
            _charges[skillId] = Mathf.Max(0, _charges[skillId] - 1);
            _rechargeQueue[skillId].Enqueue(Time.time + rechargeDuration);
        }

        private int MaxChargesFor(string skillId)
        {
            if (_assets.TryGetValue(skillId, out SkillGraphAsset a)) return a.MaxCharges;
            return 1;
        }

        // ------------------------------------------------------------------ public query api (UI) --

        public int GetCharges(string skillId)
            => _charges.TryGetValue(skillId, out int c) ? c : -1;

        public int GetMaxCharges(string skillId) => MaxChargesFor(skillId);

        /// <summary>Recharge fill fraction: 1 = just used, 0 = ready.</summary>
        public float GetCooldownFraction(string skillId)
        {
            if (!_rechargeQueue.TryGetValue(skillId, out Queue<float> queue) || queue.Count == 0)
                return 0f;

            float duration;
            if (skillId == shootSkillId)
                duration = 1f / Mathf.Max(0.01f, stats != null ? stats.AttackSpeed : 1f);
            else if (_assets.TryGetValue(skillId, out SkillGraphAsset a))
                duration = a.Cooldown;
            else
                duration = 1f;

            if (duration <= 0f) return 0f;

            float ready = queue.Peek();
            return Mathf.Clamp01((ready - Time.time) / duration);
        }
    }
}

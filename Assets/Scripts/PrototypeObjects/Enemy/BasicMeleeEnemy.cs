using ARPG.Graph;
using UnityEngine;

namespace ARPG
{
    [RequireComponent(typeof(CharacterStats))]
    [RequireComponent(typeof(SkillRepository))]
    [RequireComponent(typeof(Health))]
    [RequireComponent(typeof(StatusController))]
    [RequireComponent(typeof(CombatEntity))]
    public sealed class BasicMeleeEnemy : MonoBehaviour
    {
        [Header("Target")]
        [SerializeField] private Transform target;
        [SerializeField] private string playerTag = "Player";

        [Header("View")]
        [SerializeField] private Transform visual;

        [Header("Movement")]
        [SerializeField] private float moveSpeed    = 3f;
        [SerializeField] private float stopDistance = 1.6f;
        [SerializeField] private float aggroRange   = 12f;

        [Header("Attack")]
        [SerializeField] private string meleeSkillId  = "Melee";
        [SerializeField] private Transform skillOrigin;
        [SerializeField] private float attackRange    = 1.8f;
        [SerializeField] private float attackCooldown = 1f;

        private CharacterStats   _stats;
        private SkillRepository  _skillRepo;
        private SkillGraphRunner _runner;
        private Rigidbody        _rigidbody;
        private SkillProgram     _meleeProgram;
        private float            _nextAttackTime;

        private void Awake()
        {
            _stats    = GetComponent<CharacterStats>();
            _skillRepo = GetComponent<SkillRepository>();

            _runner = GetComponent<SkillGraphRunner>();
            if (_runner == null) _runner = gameObject.AddComponent<SkillGraphRunner>();

            _rigidbody = GetComponent<Rigidbody>();

            if (visual      == null) visual      = transform;
            if (skillOrigin == null) skillOrigin = visual;

            // Load the melee skill if the repository has one (pre-baked, else runtime bake).
            SkillGraphAsset meleeAsset = _skillRepo != null ? _skillRepo.Get(meleeSkillId) : null;
            if (meleeAsset != null)
            {
                _meleeProgram = SkillBaker.Load(meleeAsset);
                _runner.RunInit(_meleeProgram);
#if ENABLE_MONO
                SkillMockHarness.Warmup(_meleeProgram);
#endif
            }
        }

        private void Start()
        {
            if (target != null) return;
            GameObject player = GameObject.FindGameObjectWithTag(playerTag);
            if (player != null) target = player.transform;
        }

        private void FixedUpdate()
        {
            if (target == null) return;

            Vector3 toTarget  = target.position - transform.position;
            toTarget.y = 0f;
            float distance = toTarget.magnitude;

            if (distance > aggroRange) return;

            Vector3 direction = toTarget.sqrMagnitude > 0.001f
                ? toTarget.normalized
                : transform.forward;

            if (distance > stopDistance) MoveTowards(direction);
            FaceVisual(direction);
            if (distance <= attackRange) TryAttack(direction);
        }

        private void MoveTowards(Vector3 direction)
        {
            Vector3 next = transform.position + direction * moveSpeed * Time.fixedDeltaTime;
            if (_rigidbody != null) _rigidbody.MovePosition(next);
            else                    transform.position = next;
        }

        private void FaceVisual(Vector3 direction)
        {
            if (visual == null || direction.sqrMagnitude < 0.001f) return;
            visual.rotation = Quaternion.LookRotation(direction, Vector3.up);
        }

        private void TryAttack(Vector3 direction)
        {
            if (Time.time < _nextAttackTime) return;
            if (_meleeProgram == null) return;

            _runner.Activate(_meleeProgram, _stats, skillOrigin, direction, target.gameObject);
            _nextAttackTime = Time.time + attackCooldown;
        }
    }
}

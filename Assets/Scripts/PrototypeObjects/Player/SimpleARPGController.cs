using UnityEngine;
using UnityEngine.InputSystem;

[RequireComponent(typeof(CharacterController))]
public sealed class SimpleArpgController : MonoBehaviour
{
    [Header("References")]
    [SerializeField] private Camera mainCamera;
    [SerializeField] private Transform visualRoot;
    [SerializeField] private Transform gun;

    [Header("Movement")]
    [SerializeField, Min(0f)] private float moveSpeed = 6f;
    [SerializeField, Min(0f)] private float gravity = 30f;

    [Header("Rotation")]
    [SerializeField, Min(0f)] private float rotationSpeed = 20f;

    private CharacterController controller;
    private ARPG.CharacterStats stats;
    private ARPG.StatusController statuses;
    private float verticalVelocity;
    private float moveSpeedMultiplier = 1f;
    private int forcedMoveCount;
    private Vector3 forcedMoveDirection;

    private float EffectiveMoveSpeed => stats != null ? stats.MoveSpeed : moveSpeed;

    public Vector3 CurrentForward
    {
        get
        {
            Transform forwardSource = visualRoot != null ? visualRoot : transform;
            Vector3 forward = forwardSource.forward;
            forward.y = 0f;

            return forward.sqrMagnitude > 0.001f ? forward.normalized : transform.forward;
        }
    }

    /// <summary>Current WASD movement direction in world space; falls back to <see cref="CurrentForward"/> when idle.</summary>
    public Vector3 CurrentMovementDirection
    {
        get
        {
            Vector2 input = ReadMoveInput();
            Vector3 move = new Vector3(input.x, 0f, input.y);
            return move.sqrMagnitude > 0.001f ? move.normalized : CurrentForward;
        }
    }

    private void Awake()
    {
        controller = GetComponent<CharacterController>();
        stats = GetComponent<ARPG.CharacterStats>();

        // The status system is core to skills (dash's LostControl, etc.); make sure one exists.
        statuses = GetComponent<ARPG.StatusController>();
        if (statuses == null)
            statuses = gameObject.AddComponent<ARPG.StatusController>();

        if (mainCamera == null)
            mainCamera = Camera.main;

        if (visualRoot == null)
            visualRoot = transform;
    }

    private void Update()
    {
        Move();
        FaceMouse();
    }

    private void Move()
    {
        Vector2 input = ReadMoveInput();

        Vector3 move = new Vector3(input.x, 0f, input.y);

        if (move.sqrMagnitude > 1f)
            move.Normalize();

        // While control is lost, the player's own input is ignored; a forced
        // move (e.g. a dash) may still drive movement.
        if (statuses != null && statuses.Has(ARPG.StatusTag.LostControl))
            move = Vector3.zero;

        if (forcedMoveCount > 0)
            move = forcedMoveDirection;

        if (controller.isGrounded && verticalVelocity < 0f)
            verticalVelocity = -1f;

        verticalVelocity -= gravity * Time.deltaTime;

        Vector3 velocity = move * EffectiveMoveSpeed * moveSpeedMultiplier;
        velocity.y = verticalVelocity;

        controller.Move(velocity * Time.deltaTime);
    }

    public void AddMoveSpeedMultiplier(float multiplier)
    {
        moveSpeedMultiplier *= Mathf.Max(0.01f, multiplier);
    }

    public void RemoveMoveSpeedMultiplier(float multiplier)
    {
        moveSpeedMultiplier /= Mathf.Max(0.01f, multiplier);
    }

    public void AddForcedMove(Vector3 direction)
    {
        direction.y = 0f;

        if (direction.sqrMagnitude < 0.001f)
            direction = CurrentForward;

        forcedMoveDirection = direction.normalized;
        forcedMoveCount++;
    }

    public void RemoveForcedMove()
    {
        forcedMoveCount = Mathf.Max(0, forcedMoveCount - 1);
    }

    private Vector2 ReadMoveInput()
    {
        Keyboard keyboard = Keyboard.current;

        if (keyboard == null)
            return Vector2.zero;

        Vector2 input = Vector2.zero;

        if (keyboard.wKey.isPressed)
            input.y += 1f;

        if (keyboard.sKey.isPressed)
            input.y -= 1f;

        if (keyboard.dKey.isPressed)
            input.x += 1f;

        if (keyboard.aKey.isPressed)
            input.x -= 1f;

        return input;
    }

    private void FaceMouse()
    {
        if (mainCamera == null || Mouse.current == null)
            return;

        Ray ray = mainCamera.ScreenPointToRay(Mouse.current.position.ReadValue());

        Plane groundPlane = new Plane(Vector3.up, transform.position);

        if (!groundPlane.Raycast(ray, out float distance))
            return;

        Vector3 hitPoint = ray.GetPoint(distance);
        Vector3 direction = hitPoint - transform.position;
        direction.y = 0f;

        if (direction.sqrMagnitude < 0.0001f)
            return;

        Quaternion targetRotation = Quaternion.LookRotation(direction.normalized, Vector3.up);

        visualRoot.rotation = Quaternion.Slerp(
            visualRoot.rotation,
            targetRotation,
            rotationSpeed * Time.deltaTime
        );

        if (gun != null)
            gun.rotation = visualRoot.rotation;
    }
}

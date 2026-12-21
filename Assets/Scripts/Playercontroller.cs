using UnityEngine;
using UnityEngine.InputSystem;

// Default: running + two jumps. Card modifications stay in PlayerPhysicsEffects.
[RequireComponent(typeof(Rigidbody2D), typeof(Collider2D))]
public class Playercontroller : MonoBehaviour
{
    private Rigidbody2D rb;
    private PlayerPhysicsEffects physicsEffects;
    private Vector2 moveVector;
    private bool isRunning;
    private int usedJumps;
    private Door nearbyDoor;

    private bool pendingJump;
    private float pendingJumpAt = float.NegativeInfinity;
    private float lastGroundedAt = float.NegativeInfinity;
    private float ignoreGroundUntil;
    private SwordAttack weapons;
    public bool HitLocked => Time.time < hitControlUntil;
    private float hitControlUntil;

    [Header("V14.2.2 Parry (middle mouse)")]
    [SerializeField, Min(0f)] private float failedParryCooldown = .6f;
    [SerializeField, Min(0f)] private float parryPoiseMultiplier = 3f;
    private EnemyController parryTarget;
    private int parryId;
    private float reservedPoise, parryReadyAt;

    private void ClearParry(bool failed)
    {
        parryTarget = null;
        parryReadyAt = failed ? Time.time + failedParryCooldown : Time.time;
    }

    private void TickParry()
    {
        if (Time.timeScale <= 0f) return;
        if (!ReferenceEquals(parryTarget, null) &&
            (!parryTarget || !parryTarget.ParryAttackActive || parryTarget.ParryAttackId != parryId))
            ClearParry(true);
        var input = GetComponent<PlayerInput>();
        var life = GetComponentInChildren<IDamagable>();
        if (HitLocked || (life != null && life.IsDead) ||
            (input != null && !input.inputIsActive) ||
            Mouse.current == null || !Mouse.current.middleButton.wasPressedThisFrame ||
            parryTarget != null || Time.time < parryReadyAt) return;

        float nearest = float.PositiveInfinity;
        foreach (var enemy in FindObjectsByType<EnemyController>(FindObjectsSortMode.None))
        {
            if (!enemy.CanReserveParry(this)) continue;
            float distance = (enemy.transform.position - transform.position).sqrMagnitude;
            if (distance >= nearest) continue;
            parryTarget = enemy;
            nearest = distance;
        }
        if (parryTarget == null) { ClearParry(true); return; }
        parryId = parryTarget.ParryAttackId;
        reservedPoise = (weapons != null ? weapons.BaseParryPoiseDamage : 1f) * parryPoiseMultiplier;
    }

    public bool TryResolveParry(EnemyController enemy)
    {
        if (enemy == null || parryTarget != enemy || !enemy.ParryAttackActive ||
            enemy.ParryAttackId != parryId) return false;
        ClearParry(false);
        enemy.ReceivePoiseDamage(reservedPoise);
        Debug.Log("[V14.2.2] Parry success", this);
        return true;
    }


    [Header("Damage knockback")]
    [SerializeField, Min(0f)] private float hitHorizontalSpeed = 4f;
    [SerializeField, Min(0f)] private float hitUpwardSpeed = 2.2f;
    [SerializeField, Min(0f)] private float hitControlLock = 0.12f;

    private readonly ContactPoint2D[] groundContacts = new ContactPoint2D[16];
    private readonly RaycastHit2D[] groundHits = new RaycastHit2D[16];
    private ContactFilter2D groundFilter;
    private readonly RaycastHit2D[] enemyMoveHits = new RaycastHit2D[32];
    private ContactFilter2D enemyMoveFilter = new ContactFilter2D { useTriggers = false };

    [Header("Movement")]
    public float speed = 5f; // Runtime value, kept for existing Inspector data.
    public float jumpForce = 5f; // Legacy serialized field; actual force comes from physicsEffects.
    [Min(1f)] public float runMultiplier = 2f;

    [Header("Ground detection")]
    [SerializeField] private LayerMask groundLayers = ~0;
    [SerializeField, Range(0.5f, 0.95f)] private float minGroundNormalY = 0.65f;
    [SerializeField, Min(0.01f)] private float groundProbeDistance = 0.09f;
    [SerializeField, Min(0f)] private float coyoteTime = 0.12f;
    [SerializeField, Min(0f)] private float jumpBufferTime = 0.15f;

    public float MaxStepHeight => maxStepHeight;
    float slowUntil;
    public void ApplyEliteSlow(float seconds) => slowUntil = Mathf.Max(slowUntil,Time.time+seconds);
    float SlowFactor => Time.time < slowUntil ? .75f : 1f;
    public float RunSpeed => physicsEffects.MoveSpeed * runMultiplier * SlowFactor;

    [Header("Short ledge assist")]
    [SerializeField, Range(0f, 0.5f)] private float maxStepHeight = 0.25f;
    [SerializeField, Min(0.005f)] private float stepSkin = 0.025f;

    // Public flags retained for existing systems.
    public bool isOnGround;
    public bool isJumping;
    public bool isDoubleJumped;

    [Header("Card effects")]
    public Collider2D playerCollider;
    public PhysicsMaterial2D playerMaterial;
    public CardManager cardManager;

    private void Awake()
    {
        weapons = GetComponent<SwordAttack>();
        rb = GetComponent<Rigidbody2D>();
        physicsEffects = GetComponent<PlayerPhysicsEffects>();
        playerCollider = GetComponent<Collider2D>();

        if (rb != null)
            rb.collisionDetectionMode = CollisionDetectionMode2D.Continuous;

        groundFilter = new ContactFilter2D
        {
            useTriggers = false,
            useLayerMask = true,
            layerMask = groundLayers
        };

        isOnGround = false;
    }

    private void Start()
    {
        // PhysicsEffects owns runtime material, including card-controlled friction.
        if (playerCollider != null)
            playerMaterial = playerCollider.sharedMaterial;
    }

    private void Update()
    {
        TickParry();
        if (Keyboard.current != null &&
            Keyboard.current.eKey.wasPressedThisFrame &&
            GameManager.Instance != null &&
            GameManager.Instance.uiManager != null)
            GameManager.Instance.uiManager.ToggleInventory();
    }

    private void FixedUpdate()
    {
        if (rb == null || physicsEffects == null || playerCollider == null)
            return;

        RefreshGroundedState();

        // Keep the physics-driven hit reaction instead of overwriting X velocity.
        if (Time.time < hitControlUntil) return;

        if (weapons != null && weapons.isActiveAndEnabled && weapons.TickWeaponMotion(rb))
        {
            if (weapons.AllowsMotionJump && pendingJump && Time.time - pendingJumpAt <= jumpBufferTime)
                ExecuteBufferedJump();
            else pendingJump = false;
            // Dash keeps its original speed/charge formula, but can traverse
            // the same short grounded ledges. Hammer slam never uses this.
            if (weapons.AllowsMotionJump && isOnGround && maxStepHeight > 0f)
                TryStepOverShortLedge(rb.linearVelocity.x);
            return;
        }

        if (pendingJump)
        {
            if (Time.time - pendingJumpAt <= jumpBufferTime)
                ExecuteBufferedJump();
            else
                pendingJump = false;
        }

        speed = physicsEffects.MoveSpeed * SlowFactor * (isRunning ? runMultiplier : 1f);
        float targetX = Mathf.Clamp(moveVector.x, -1f, 1f) * speed;

        if (HasEnemyInMoveDirection(targetX)) targetX = 0f;

        bool stepped = maxStepHeight > 0f && isOnGround && TryStepOverShortLedge(targetX);
        if (!stepped && HasWallInMoveDirection(targetX))
            targetX = 0f;

        rb.linearVelocity = new Vector2(targetX, rb.linearVelocity.y);
    }

    private bool IsGroundCollider(Collider2D other)
    {
        return other != null && !other.isTrigger &&
            other.CompareTag("Ground") &&
            (groundLayers.value & (1 << other.gameObject.layer)) != 0;
    }

    // Recomputed each physics step: leaving one Tilemap contact does not
    // mean airborne if the body still contacts another tile.
    private bool HasGroundUnderFeet()
    {
        if (Time.time < ignoreGroundUntil ||
            rb.linearVelocity.y > 0.10f)
            return false;

        int contacts = playerCollider.GetContacts(groundContacts);
        for (int i = 0; i < contacts; i++)
        {
            ContactPoint2D point = groundContacts[i];
            if (point.normal.y >= minGroundNormalY &&
                IsGroundCollider(point.otherCollider))
                return true;
        }

        int count = playerCollider.Cast(Vector2.down,
            groundFilter, groundHits, groundProbeDistance);
        for (int i = 0; i < count; i++)
            if (IsGroundCollider(groundHits[i].collider) &&
                groundHits[i].normal.y >= minGroundNormalY)
                return true;

        return false;
    }

    private void RefreshGroundedState()
    {
        bool grounded = HasGroundUnderFeet();
        if (grounded)
        {
            lastGroundedAt = Time.time;
            if (!isOnGround)
                usedJumps = 0;

            isOnGround = true;
            isJumping = false;
            isDoubleJumped = false;
        }
        else
        {
            isOnGround = false;
        }
    }

    private void ExecuteBufferedJump()
    {
        if (Time.timeScale <= 0f || physicsEffects.JumpForce <= 0f)
            return;

        int maxJumps = Mathf.Max(1, physicsEffects.MaxJumpCount);
        bool canGroundJump = isOnGround ||
            (usedJumps == 0 && Time.time - lastGroundedAt <= coyoteTime);

        if (!canGroundJump && usedJumps >= maxJumps)
        {
            pendingJump = false;
            return;
        }

        usedJumps = canGroundJump ? 1 : usedJumps + 1;
        pendingJump = false;
        isOnGround = false;
        isJumping = true;
        isDoubleJumped = usedJumps >= 2;

        // Critical fix: RESET vertical ascent speed rather than ADDING
        // an impulse to the first jump's remaining upward velocity.
        float targetUpwardSpeed =
            physicsEffects.JumpForce / Mathf.Max(0.01f, rb.mass);
        rb.linearVelocity = new Vector2(rb.linearVelocity.x, targetUpwardSpeed);

        // Prevent residual collision contacts from resetting jumps immediately.
        ignoreGroundUntil = Time.time + 0.07f;
    }

    public void Move(InputAction.CallbackContext context)
    {
        moveVector = context.ReadValue<Vector2>();
    }

    public void Run(InputAction.CallbackContext context)
    {
        if (context.performed)
            isRunning = true;
        else if (context.canceled)
            isRunning = false;
    }

    public void Jump(InputAction.CallbackContext context)
    {
        if (!context.performed || rb == null || physicsEffects == null ||
            Time.timeScale <= 0f || Time.time < hitControlUntil)
            return;

        if (nearbyDoor != null && nearbyDoor.TryInteract(this))
            return;

        pendingJump = true;
        pendingJumpAt = Time.time;
    }

    // Short ledges only. Requires an actual side hit, a nearby upward-facing
    // ledge surface and unoccupied space at the raised destination.
    // Ordinary locomotion must not push enemy bodies. Weapon motion and
    // forced hit reactions are handled before this check.
    private bool HasEnemyInMoveDirection(float targetX)
    {
        if (Mathf.Abs(targetX) < .05f) return false;
        float dir = Mathf.Sign(targetX);
        int count = playerCollider.Cast(Vector2.right * dir, enemyMoveFilter,
            enemyMoveHits, Mathf.Abs(targetX) * Time.fixedDeltaTime + stepSkin);
        for (int i = 0; i < count; i++)
        {
            var hit = enemyMoveHits[i];
            if (hit.collider == null || hit.collider.isTrigger) continue;
            var enemy = hit.collider.GetComponentInParent<EnemyLife>();
            if (enemy != null && !enemy.IsDead &&
                (hit.normal.x * dir < -.5f ||
                 (hit.distance <= stepSkin && (hit.collider.bounds.center.x - playerCollider.bounds.center.x) * dir > 0f)))
                return true;
        }
        return false;
    }

    private bool HasWallInMoveDirection(float targetX)
    {
        if (Mathf.Abs(targetX) < .05f) return false;
        float dir = Mathf.Sign(targetX);
        int contacts = playerCollider.GetContacts(groundContacts);
        for (int i = 0; i < contacts; i++)
            if (IsGroundCollider(groundContacts[i].otherCollider) &&
                groundContacts[i].normal.x * dir < -.6f &&
                Mathf.Abs(groundContacts[i].normal.y) < minGroundNormalY)
                return true;

        int count = playerCollider.Cast(Vector2.right * dir, groundFilter,
            groundHits, Mathf.Abs(targetX) * Time.fixedDeltaTime + stepSkin);
        for (int i = 0; i < count; i++)
            if (IsGroundCollider(groundHits[i].collider) &&
                groundHits[i].normal.x * dir < -.6f &&
                Mathf.Abs(groundHits[i].normal.y) < minGroundNormalY)
                return true;
        return false;
    }

    private bool TryStepOverShortLedge(float targetX)
    {
        if (Mathf.Abs(targetX) < 0.05f ||
            Mathf.Abs(rb.linearVelocity.y) > 0.15f)
            return false;

        float dir = Mathf.Sign(targetX);
        float forward = Mathf.Abs(targetX) * Time.fixedDeltaTime + stepSkin;

        if (!HasWallInMoveDirection(targetX)) return false;

        Bounds box = playerCollider.bounds;
        float feetY = box.min.y;
        float frontX = dir > 0f ? box.max.x : box.min.x;

        // Measure the actual obstacle top immediately beyond the front edge,
        // not a distant point that may already be past a narrow tile.
        float rise = float.NegativeInfinity;
        float probeHeight = maxStepHeight + 2f * stepSkin;
        for (int i = 0; i < 3; i++)
        {
            float reach = Mathf.Lerp(stepSkin, forward + stepSkin, i / 2f);
            Vector2 fromAbove = new Vector2(frontX + dir * reach, feetY + probeHeight);
            foreach (var hit in Physics2D.RaycastAll(fromAbove, Vector2.down, probeHeight + stepSkin))
            {
                if (!IsGroundCollider(hit.collider) || hit.distance < .001f ||
                    hit.normal.y < minGroundNormalY) continue;
                float height = hit.point.y - feetY;
                if (height >= .055f && height <= maxStepHeight + stepSkin)
                    rise = Mathf.Max(rise, height);
            }
        }
        if (float.IsNegativeInfinity(rise)) return false;

        // Lift first, then let the usual horizontal velocity move the body.
        // A diagonal MovePosition hits the step's vertical face on tilemaps.
        Vector2 center = box.center;
        Vector2 size = new Vector2(Mathf.Max(.05f, box.size.x - stepSkin * 2f),
            Mathf.Max(.05f, box.size.y - stepSkin * 2f));
        float lift = rise + stepSkin;
        Vector2 raised = center + Vector2.up * lift;
        if (StepBlocked(center, size, Vector2.up, lift) ||
            StepBlocked(raised, size, Vector2.right * dir, forward))
            return false;
        foreach (var collider in Physics2D.OverlapBoxAll(raised + Vector2.right * dir * forward, size, 0f))
            if (BlocksStep(collider)) return false;

        rb.position += Vector2.up * lift;
        rb.linearVelocity = new Vector2(rb.linearVelocity.x, 0f);
        return true;
    }

    private bool BlocksStep(Collider2D other)
    {
        if (other == null || other.isTrigger || other == playerCollider ||
            other.transform.IsChildOf(transform)) return false;
        var enemy = other.GetComponentInParent<EnemyLife>();
        return IsGroundCollider(other) || (enemy != null && !enemy.IsDead);
    }

    private bool StepBlocked(Vector2 origin, Vector2 size, Vector2 direction, float distance)
    {
        foreach (var hit in Physics2D.BoxCastAll(origin, size, 0f, direction, distance))
            if (BlocksStep(hit.collider)) return true;
        return false;
    }

    public void SetNearbyDoor(Door door)
    {
        if (door == null)
            return;

        if (nearbyDoor == null || !nearbyDoor.IsPlayerInRange(this) ||
            Vector2.Distance(transform.position, door.transform.position) <
            Vector2.Distance(transform.position, nearbyDoor.transform.position))
        {
            nearbyDoor = door;
            RefreshDoorPreview();
        }
    }

    public void ClearNearbyDoor(Door door)
    {
        if (nearbyDoor != door)
            return;

        nearbyDoor = null;
        RefreshDoorPreview();
    }

    public bool IsNearbyDoor(Door door)
    {
        return door != null && nearbyDoor == door;
    }

    private void RefreshDoorPreview()
    {
        MapManager manager = GameManager.Instance != null
            ? GameManager.Instance.mapManager : null;
        if (manager == null || manager.mapMaker == null)
            return;

        MapTree.Node destination = nearbyDoor != null &&
            nearbyDoor.IsPlayerInRange(this) ? nearbyDoor.targetRoom : null;
        manager.mapMaker.SetDoorPreviewNode(destination);
    }

    public void ReceiveDamageKnockback(Vector2 sourcePosition,
        float horizontalMultiplier = 1f, float liftMultiplier = 1f,
        float controlMultiplier = 1f)
    {
        if (rb == null || rb.bodyType != RigidbodyType2D.Dynamic) return;
        weapons?.CancelWeaponMotion();
        if (parryTarget != null) ClearParry(true);
        float offset = rb.position.x - sourcePosition.x;
        float direction = Mathf.Abs(offset) > 0.01f ? Mathf.Sign(offset) :
            (Mathf.Abs(moveVector.x) > 0.05f ? -Mathf.Sign(moveVector.x) : 1f);
        Vector2 velocity = rb.linearVelocity;
        float desiredX = direction * Mathf.Max(hitHorizontalSpeed * Mathf.Max(0f, horizontalMultiplier), velocity.x * direction);
        float desiredY = Mathf.Max(velocity.y, hitUpwardSpeed * Mathf.Max(0f, liftMultiplier));
        rb.AddForce((new Vector2(desiredX, desiredY) - velocity) * rb.mass,
            ForceMode2D.Impulse);
        hitControlUntil = Time.time + Mathf.Max(0f, hitControlLock * Mathf.Max(0f, controlMultiplier));
        pendingJump = false;
        pendingJumpAt = float.NegativeInfinity;
        if (isOnGround) usedJumps = Mathf.Max(1, usedJumps);
        isOnGround = false;
        lastGroundedAt = float.NegativeInfinity;
        ignoreGroundUntil = Time.time + 0.07f;
    }

    public void TeleportForRoomTransition(Vector3 destination)
    {
        weapons?.CancelWeaponMotion();
        weapons?.ClearBowProjectiles();
        ClearParry(false);
        nearbyDoor = null;
        RefreshDoorPreview();
        moveVector = Vector2.zero;
        isRunning = false;
        usedJumps = 0;
        pendingJump = false;
        pendingJumpAt = float.NegativeInfinity;
        lastGroundedAt = float.NegativeInfinity;
        ignoreGroundUntil = 0f;
        hitControlUntil = 0f;
        isOnGround = false;
        isJumping = false;
        isDoubleJumped = false;

        if (rb != null)
        {
            rb.linearVelocity = Vector2.zero;
            rb.angularVelocity = 0f;
            rb.position = destination;
        }
        transform.position = destination;
    }

#if UNITY_EDITOR
    private void OnDrawGizmosSelected()
    {
        Collider2D body = GetComponent<Collider2D>();
        if (body == null)
            return;

        Bounds bounds = body.bounds;
        Gizmos.color = Color.cyan;
        Gizmos.DrawWireCube(
            new Vector3(bounds.center.x, bounds.min.y - groundProbeDistance / 2f, 0f),
            new Vector3(bounds.size.x, groundProbeDistance, 0f));
    }
#endif
}

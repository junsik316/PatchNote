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
    [SerializeField, Range(0f, 1f)] private float maxStepHeight = 1f;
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
        if (!TryGetComponent<PatchnoteHeroVisual>(out _))
            gameObject.AddComponent<PatchnoteHeroVisual>();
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
        if (Keyboard.current != null &&
            Keyboard.current.eKey.wasPressedThisFrame &&
            GameManager.Instance != null &&
            GameManager.Instance.uiManager != null)
            GameManager.Instance.uiManager.ToggleInventory();
    }

    // Preserve the horizontal share of the impulse through the movement controller.
    float blastCarry;
    internal void ApplyBlastJump(Vector2 impulse)
    {
        if (!rb || HitLocked || rb.bodyType != RigidbodyType2D.Dynamic) return;
        if (impulse.y > .01f)
        {
            if (isOnGround) usedJumps = Mathf.Max(1,usedJumps);
            OnSpearLeap();
            ignoreGroundUntil = Time.time + .07f;
        }
        blastCarry += impulse.x;
        rb.AddForce(impulse * rb.mass, ForceMode2D.Impulse);
    }

    private int riseTicks;
    private float extraRiseStep;

    private void ApplyJumpGravity()
    {
        if (isOnGround || rb.linearVelocity.y <= 0f) riseTicks = 0;
        if (riseTicks > 0)
        {
            // Unity still integrates the normal gravity step.
            rb.linearVelocity += Vector2.down * extraRiseStep;
            riseTicks--;
            return;
        }
        if (isOnGround || rb.linearVelocity.y >= 0f) return;
        // Unity integrates the base gravity. Add only the downward difference.
        float extra = Physics2D.gravity.y * rb.gravityScale * (JumpGravity.FallMultiplier - 1f);
        if (extra < 0f) rb.AddForce(Vector2.up * (extra * rb.mass));
    }

    private void FixedUpdate()
    {
        if (rb == null || physicsEffects == null || playerCollider == null)
            return;

        RefreshGroundedState();

        // Keep the physics-driven hit reaction instead of overwriting X velocity.
        if (Time.time < hitControlUntil) { riseTicks = 0; return; }

        if (weapons != null && weapons.isActiveAndEnabled && weapons.TickWeaponMotion(rb))
        {
            blastCarry = 0f;
            if (weapons.AllowsMotionJump && pendingJump && Time.time - pendingJumpAt <= jumpBufferTime)
                ExecuteBufferedJump();
            else pendingJump = false;
            // Dash keeps its original speed/charge formula, but can traverse
            // the same short grounded ledges. Hammer slam never uses this.
            if (weapons.AllowsMotionJump && isOnGround && maxStepHeight > 0f)
                TryStepOverShortLedge(rb.linearVelocity.x);
            if (weapons.AllowsMotionJump) ApplyJumpGravity();
            else riseTicks = 0;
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

        targetX += blastCarry;
        blastCarry = Mathf.MoveTowards(blastCarry,0f,Time.fixedDeltaTime*(isOnGround ? 50f : 15f));
        if (HasEnemyInMoveDirection(targetX)) blastCarry = targetX = 0f;

        bool stepped = maxStepHeight > 0f && isOnGround && TryStepOverShortLedge(targetX);
        if (!stepped && HasWallInMoveDirection(targetX))
            blastCarry = targetX = 0f;

        rb.linearVelocity = new Vector2(targetX, rb.linearVelocity.y);
        ApplyJumpGravity();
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
            {
                if (rb.linearVelocity.y < -1f || usedJumps > 0)
                    PatchVfx.Play("Land", new Vector3(playerCollider.bounds.center.x, playerCollider.bounds.min.y, transform.position.z), target: transform);
                usedJumps = 0;
            }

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
        PatchVfx.Play(isDoubleJumped ? "Double" : "Jump",
            new Vector3(playerCollider.bounds.center.x, playerCollider.bounds.min.y, transform.position.z), target: transform);

        // Critical fix: RESET vertical ascent speed rather than ADDING
        // an impulse to the first jump's remaining upward velocity.
        float targetUpwardSpeed =
            physicsEffects.JumpForce / Mathf.Max(0.01f, rb.mass);
        float step = -Physics2D.gravity.y * rb.gravityScale * Time.fixedDeltaTime;
        var rise = new JumpGravity.Rise(targetUpwardSpeed, step);
        riseTicks = rise.Ticks;
        extraRiseStep = rise.Step - step;
        rb.linearVelocity = new Vector2(rb.linearVelocity.x, rise.Speed);

        // Prevent residual collision contacts from resetting jumps immediately.
        ignoreGroundUntil = Time.time + 0.07f;
    }

    internal void CancelActionsForMenu()
    {
        moveVector = Vector2.zero;
        isRunning = pendingJump = false;
        pendingJumpAt = float.NegativeInfinity;
        if (weapons) weapons.CancelActionsForMenu();
    }

    public void Move(InputAction.CallbackContext context)
    {
        moveVector = Time.timeScale > 0f ? context.ReadValue<Vector2>() : Vector2.zero;
    }

    public void Run(InputAction.CallbackContext context)
    {
        if (context.performed && Time.timeScale > 0f)
            isRunning = true;
        else if (context.canceled)
            isRunning = false;
    }

    public void OnSpearLeap()
    {
        pendingJump = isOnGround = false;
        lastGroundedAt = float.NegativeInfinity;
        riseTicks = 0;
    }

    public void Jump(InputAction.CallbackContext context)
    {
        if (weapons && weapons.Braking) { pendingJump = false; return; }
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
        if (!HasWallInMoveDirection(targetX)) return false;
        return TerrainStepAssist.TryLift(rb, playerCollider, targetX, maxStepHeight,
            stepSkin, minGroundNormalY, IsGroundCollider, BlocksStep);
    }

    private bool BlocksStep(Collider2D other)
    {
        var enemy = other.GetComponentInParent<EnemyLife>();
        return IsGroundCollider(other) || (enemy != null && !enemy.IsDead);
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
        if (weapons && weapons.AbsorbSlamReaction()) return;
        blastCarry = 0f;
        weapons?.CancelWeaponMotion();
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
        blastCarry = 0f;
        weapons?.CancelWeaponMotion();
        weapons?.ClearBowProjectiles();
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

// Shared by normal player movement, spear dash, and voluntary enemy movement.
// Use actual supporting surface height so collider skin cannot turn a 1-unit
// wall into a passable .99-unit step.
public static class TerrainStepAssist
{
    public static bool IsShortRise(float height, float limit)
        => height > .001f && height < limit - .001f;

    public static bool TryLift(Rigidbody2D rb, Collider2D body, float vx,
        float limit, float skin, float normalY, System.Predicate<Collider2D> ground,
        System.Predicate<Collider2D> blocks)
    {
        if (!rb || !body || limit <= 0f || Mathf.Abs(vx) < .05f ||
            Mathf.Abs(rb.linearVelocity.y) > .15f) return false;
        Bounds b = body.bounds;
        float feet = b.min.y, dir = Mathf.Sign(vx);
        float support = float.NegativeInfinity;
        for (int i = -1; i <= 1; i++)
        {
            Vector2 from = new Vector2(b.center.x+i*b.extents.x*.8f, feet+.15f);
            foreach (var hit in Physics2D.RaycastAll(from, Vector2.down, .3f))
                if (hit.collider && ground(hit.collider) && hit.distance > .001f &&
                    hit.normal.y >= normalY && Mathf.Abs(hit.point.y-feet) <= .09f)
                    support = Mathf.Max(support, hit.point.y);
        }
        if (float.IsNegativeInfinity(support)) return false;
        float front = dir > 0f ? b.max.x : b.min.x;
        float forward = Mathf.Abs(vx)*Time.fixedDeltaTime+skin;
        float top = float.NegativeInfinity;
        for (int i=0;i<4;i++)
        {
            float x=front+dir*Mathf.Lerp(skin,forward+skin,i/3f);
            Vector2 from=new Vector2(x,support+limit+2f*skin);
            foreach(var hit in Physics2D.RaycastAll(from,Vector2.down,limit+3f*skin))
                if(hit.collider && ground(hit.collider) && hit.distance>.001f && hit.normal.y>=normalY)
                {
                    float rise=hit.point.y-support;
                    if(rise> .001f && !IsShortRise(rise,limit)) return false;
                    if(IsShortRise(rise,limit)) top=Mathf.Max(top,hit.point.y);
                }
        }
        if(float.IsNegativeInfinity(top)) return false;
        float lift=top-feet+skin;
        if(lift<=0f) return false;
        Vector2 center=b.center, raised=center+Vector2.up*lift;
        Vector2 size=new Vector2(Mathf.Max(.05f,b.size.x-2f*skin),
            Mathf.Max(.05f,b.size.y-2f*skin));
        bool Blocked(Collider2D c) => c && !c.isTrigger &&
            c.attachedRigidbody!=rb && !c.transform.IsChildOf(rb.transform) && blocks(c);
        foreach(var hit in Physics2D.BoxCastAll(center,size,0f,Vector2.up,lift))
            if(Blocked(hit.collider)) return false;
        foreach(var hit in Physics2D.BoxCastAll(raised,size,0f,Vector2.right*dir,forward))
            if(Blocked(hit.collider)) return false;
        foreach(var hit in Physics2D.OverlapBoxAll(raised+Vector2.right*dir*forward,size,0f))
            if(Blocked(hit)) return false;
        rb.position+=Vector2.up*lift;
        rb.linearVelocity=new Vector2(rb.linearVelocity.x,0f);
        return true;
    }
}

internal static class JumpGravity
{
    public const float RiseSpeed = 1.4f;

    // Compress the original semi-implicit ascent. Preserve both the sum of
    // vertical displacements and the residual speed at the apex.
    public readonly struct Rise
    {
        public readonly int Ticks;
        public readonly float Speed, Step;
        public Rise(float speed, float gravityStep)
        {
            int original = gravityStep > 0f ? Mathf.FloorToInt(speed / gravityStep) : 0;
            Ticks = original < 3 ? original : Mathf.Max(2, Mathf.RoundToInt(original / RiseSpeed));
            if (Ticks == original) { Speed = speed; Step = gravityStep; return; }
            double tail = System.Math.Max(0d, speed - (double)original * gravityStep);
            double sum = original * ((double)speed - .5 * gravityStep * (original + 1d));
            Step = (float)(2d * (sum / Ticks - tail) / (Ticks - 1d));
            Speed = (float)(tail + Ticks * (double)Step);
        }

        public float Height(int n, float dt, float gravityStep)
        {
            int up = Mathf.Min(n, Ticks), down = n - up;
            float height = up * (Speed - Step * (up + 1) * .5f);
            if (down > 0)
                height += down * (Speed - Step * Ticks - gravityStep *
                    (1f + FallMultiplier * (down - 1) * .5f));
            return dt * height;
        }
    }

    public const float FallMultiplier = 1.5f;
    public static readonly float FallTimeScale = 1f / Mathf.Sqrt(FallMultiplier);

    public static float Height(float speed, float gravity, float time)
    {
        float apex = speed / (gravity * RiseSpeed);
        float up = Mathf.Min(time, apex) * RiseSpeed;
        float down = Mathf.Max(0f, time - apex);
        return speed * up - .5f * gravity * (up * up + FallMultiplier * down * down);
    }
}

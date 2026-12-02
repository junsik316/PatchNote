using UnityEngine;
using UnityEngine.InputSystem;

// The baseline character can RUN and DOUBLE JUMP without any cards.
// Extra jumps are read from PlayerPhysicsEffects when card effects change.
public class Playercontroller : MonoBehaviour
{
    private Rigidbody2D rb;
    private PlayerPhysicsEffects physicsEffects;
    private Vector2 moveVector;
    private bool isRunning;
    private int usedJumps;
    private Door nearbyDoor;

    [Header("Movement")]
    public float speed = 5f; // Runtime horizontal speed; kept for Inspector compatibility.
    public float jumpForce = 5f; // Legacy serialized field; actual force comes from PlayerPhysicsEffects.
    [Min(1f)] public float runMultiplier = 2f;

    // Public state kept for the existing project and UI.
    public bool isOnGround = true;
    public bool isJumping = false;
    public bool isDoubleJumped = false;

    [Header("Card effects")]
    public Collider2D playerCollider;
    public PhysicsMaterial2D playerMaterial;
    public CardManager cardManager;

    private void Awake()
    {
        rb = GetComponent<Rigidbody2D>();
        physicsEffects = GetComponent<PlayerPhysicsEffects>();
        playerCollider = GetComponent<Collider2D>();

        if (rb != null)
            rb.collisionDetectionMode = CollisionDetectionMode2D.Continuous;
    }

    private void Start()
    {
        // PlayerPhysicsEffects owns the runtime physics material. Do not
        // instantiate another copy here and silently override card friction.
        if (playerCollider != null)
            playerMaterial = playerCollider.sharedMaterial;
    }

    private void Update()
    {
        if (Keyboard.current != null &&
            Keyboard.current.eKey.wasPressedThisFrame &&
            GameManager.Instance != null &&
            GameManager.Instance.uiManager != null)
        {
            GameManager.Instance.uiManager.ToggleInventory();
        }
    }

    private void FixedUpdate()
    {
        if (rb == null || physicsEffects == null)
            return;

        // Only horizontal input controls running. Gravity and jumps remain
        // under Rigidbody2D physics (never write transform.position).
        speed = physicsEffects.MoveSpeed * (isRunning ? runMultiplier : 1f);
        rb.linearVelocity = new Vector2(
            Mathf.Clamp(moveVector.x, -1f, 1f) * speed,
            rb.linearVelocity.y);
    }

    public void Move(InputAction.CallbackContext context)
    {
        moveVector = context.ReadValue<Vector2>();
    }

    public void Run(InputAction.CallbackContext context)
    {
        // Holding Run before takeoff keeps running speed while in the air.
        // The jump validator in RoomMaker uses this same movement rule.
        if (context.performed)
            isRunning = true;
        else if (context.canceled)
            isRunning = false;
    }

    public void Jump(InputAction.CallbackContext context)
    {
        if (!context.performed || rb == null || physicsEffects == null)
            return;

        // Space interacts with an OPEN nearby door before it can jump.
        // With no open door nearby, Space retains its normal jump action.
        if (nearbyDoor != null && nearbyDoor.TryInteract(this))
            return;

        if (isOnGround)
            usedJumps = 0;

        int availableJumps = Mathf.Max(1, physicsEffects.MaxJumpCount);
        if (usedJumps >= availableJumps)
            return;

        usedJumps++;
        isOnGround = false;
        isJumping = true;
        isDoubleJumped = usedJumps >= 2;

        // Match RoomMaker's additive-impulse flight model; Rigidbody2D mass
        // is accounted for when the generator derives jump velocity.
        rb.AddForce(Vector2.up * physicsEffects.JumpForce,
            ForceMode2D.Impulse);
    }

    private void OnCollisionEnter2D(Collision2D collision)
    {
        CheckLanding(collision);
    }

    private void OnCollisionStay2D(Collision2D collision)
    {
        CheckLanding(collision);
    }

    private void CheckLanding(Collision2D collision)
    {
        if (!collision.gameObject.CompareTag("Ground") ||
            rb == null || rb.linearVelocity.y > 0.01f)
            return;

        foreach (ContactPoint2D contact in collision.contacts)
        {
            if (contact.normal.y <= 0.5f)
                continue;

            isOnGround = true;
            isJumping = false;
            isDoubleJumped = false;
            usedJumps = 0;
            break;
        }
    }

    private void OnCollisionExit2D(Collision2D collision)
    {
        if (collision.gameObject.CompareTag("Ground"))
            isOnGround = false;
    }

    public void SetNearbyDoor(Door door)
    {
        if (door == null)
            return;

        if (nearbyDoor == null ||
            !nearbyDoor.IsPlayerInRange(this) ||
            Vector2.Distance(
                transform.position, door.transform.position) <
            Vector2.Distance(
                transform.position, nearbyDoor.transform.position))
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

    private void RefreshDoorPreview()
    {
        if (GameManager.Instance == null ||
            GameManager.Instance.mapManager == null)
            return;

        MapManager manager = GameManager.Instance.mapManager;

        if (manager.mapMaker == null)
            return;

        MapTree.Node destination = null;

        if (nearbyDoor != null &&
            nearbyDoor.IsPlayerInRange(this))
        {
            destination = nearbyDoor.targetRoom;
        }

        manager.mapMaker.SetDoorPreviewNode(destination);
    }

    public bool IsNearbyDoor(Door door)
    {
        return door != null && nearbyDoor == door;
    }

    // One atomic transition reset for both room travel and stage changes.
    public void TeleportForRoomTransition(Vector3 destination)
    {
        nearbyDoor = null;
        moveVector = Vector2.zero;
        isRunning = false;
        usedJumps = 0;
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
        RefreshDoorPreview();
    }

}

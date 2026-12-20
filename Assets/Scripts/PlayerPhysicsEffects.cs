using UnityEngine;

// Player keeps and applies its own physics values; cards are evaluated by CardManager.
public class PlayerPhysicsEffects : MonoBehaviour, ICardEffectReceiver
{
    [Header("플레이어 물리 컴포넌트")]
    public Rigidbody2D rb;
    public Collider2D bodyCollider;

    [Header("기본 이동 계수")]
    public float baseMoveSpeed = 5f;
    public float baseJumpForce = 10f;

    [Header("기본 점프 횟수")]
    [Min(1)] public int baseMaxJumpCount = 2;

    public float MoveSpeed { get; private set; }
    public float JumpForce { get; private set; }
    public int MaxJumpCount { get; private set; } = 2;

    private int bonusJumpCount;
    private float baseGravityScale;
    public float PendingGravityScale { get; private set; }

    // Keep the current room's gravity until its replacement layout is ready.
    public void ApplyPendingGravity()
    {
        if (rb != null) rb.gravityScale = PendingGravityScale;
    }

    public static float ValidRoomGravity(float value, float fallback)
    {
        if (float.IsNaN(value) || float.IsInfinity(value)) value = fallback;
        return Mathf.Clamp(value, 0.1f, 10f);
    }
    private float baseFriction;
    private float baseBounciness;
    private PhysicsMaterial2D runtimeMaterial;
    private CardManager registeredManager;

    public EffectTarget Target => EffectTarget.Player;

    private void Awake()
    {
        if (rb == null)
            rb = GetComponent<Rigidbody2D>();
        if (bodyCollider == null)
            bodyCollider = GetComponent<Collider2D>();

        if (rb == null)
        {
            Debug.LogError("Rigidbody2D가 없습니다.", this);
            enabled = false;
            return;
        }

        MoveSpeed = baseMoveSpeed;
        JumpForce = baseJumpForce;
        baseGravityScale = rb.gravityScale;
        PendingGravityScale = ValidRoomGravity(baseGravityScale, 1f);
        RefreshJumpCount();

        if (bodyCollider != null)
        {
            PhysicsMaterial2D original = bodyCollider.sharedMaterial;
            if (original != null)
            {
                runtimeMaterial = Instantiate(original);
            }
            else
            {
                runtimeMaterial = new PhysicsMaterial2D("PlayerRuntimeMaterial");
                runtimeMaterial.friction = 0.4f;
                runtimeMaterial.bounciness = 0f;
            }

            baseFriction = runtimeMaterial.friction;
            baseBounciness = runtimeMaterial.bounciness;
            bodyCollider.sharedMaterial = runtimeMaterial;
        }
    }

    // Future Special/Number card evaluation calls this with the TOTAL extra
    // jumps. Zero always restores the baseline double jump; do not add to the
    // previous value on each refresh or card changes would stack accidentally.
    public void SetBonusJumpCount(int extraJumps)
    {
        bonusJumpCount = Mathf.Max(0, extraJumps);
        RefreshJumpCount();
    }

    private void RefreshJumpCount()
    {
        MaxJumpCount = Mathf.Clamp(baseMaxJumpCount + bonusJumpCount, 1, 12);
    }

    private void Start()
    {
        RegisterIfAvailable();
        if (registeredManager == null)
            RefreshCardEffects(null);
    }

    private void OnEnable()
    {
        if (rb != null)
            RegisterIfAvailable();
    }

    private void RegisterIfAvailable()
    {
        CardManager manager = CardManager.Instance;
        if (manager == null || manager == registeredManager) return;
        if (registeredManager != null)
            registeredManager.UnregisterReceiver(this);
        registeredManager = manager;
        manager.RegisterReceiver(this);
    }

    private void OnDisable()
    {
        if (registeredManager != null)
            registeredManager.UnregisterReceiver(this);
        registeredManager = null;
    }

    public void RefreshCardEffects(CardManager manager)
    {
        if (rb == null) return;

        MoveSpeed = Mathf.Max(0f,
            Modified(manager, PhysicsType.MoveSpeed, baseMoveSpeed));
        JumpForce = Mathf.Max(0f,
            Modified(manager, PhysicsType.JumpForce, baseJumpForce));
        PendingGravityScale = ValidRoomGravity(
            Modified(manager, PhysicsType.GravityScale, baseGravityScale), baseGravityScale);

        // Special card count is intentionally not guessed from the current
        // CardManager API. It is supplied by SetBonusJumpCount once the card
        // evaluator implements the MaxJumpCount special effect.
        RefreshJumpCount();

        if (runtimeMaterial != null)
        {
            runtimeMaterial.friction = Mathf.Clamp01(
                Modified(manager, PhysicsType.Friction, baseFriction));
            runtimeMaterial.bounciness = Mathf.Clamp01(
                Modified(manager, PhysicsType.Bounciness, baseBounciness));
        }
    }

    private float Modified(CardManager manager, PhysicsType property,
        float baseValue)
    {
        return manager != null
            ? manager.GetModifiedPhysicsValue(Target, property, baseValue)
            : baseValue;
    }

    private void OnDestroy()
    {
        if (runtimeMaterial != null)
            Destroy(runtimeMaterial);
    }
}

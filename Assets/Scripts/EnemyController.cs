
using UnityEngine;

// Visual identity and initial numeric profiles. Unique attack patterns for
// Guardian, Charger and Boss will be introduced separately.
public enum EnemyArchetype
{
    Chaser = 0,
    Skirmisher = 1,
    Armored = 2,
    Guardian = 3,
    Charger = 4,
    Boss = 5
}

public class EnemyController : MonoBehaviour
{
    public enum EnemyState
    {
        Idle,
        Chase,
        Attack,
        Stagger,
        Airborne,
        Recover,
        Surround
    }

    [Header("컴포넌트")]
    public Rigidbody2D rb;

    [Header("이동")]
    public float moveSpeed = 3f;

    [Header("Enemy type")]
    [SerializeField] private EnemyArchetype archetype = EnemyArchetype.Chaser;
    public virtual EnemyArchetype Archetype => archetype;
    public virtual bool UsesPrefabProfile => false;
    protected virtual void CancelAttack() { }
    protected virtual bool TickPendingAttack() => false;
    public float HealthMultiplier { get; private set; } = 1f;

    [Header("Hit reaction")]
    [SerializeField, Range(0f, 0.9f)] private float knockbackResistance = 0f;

    [Header("Ground and landing")]
    [SerializeField, Range(0.5f, 0.95f)] private float minGroundNormalY = 0.65f;
    [SerializeField, Min(0.01f)] private float groundProbeDistance = 0.12f;
    [SerializeField, Min(0f)] private float landingRecovery = 0.15f;

    [Header("감지 범위")]
    public float detectionRange = 7f;
    public float loseRange = 10f;
    public float attackRange = 1.5f;

    [Header("공격")]
    public int attackDamage = 10;
    public float attackInterval = 1.5f;

    protected Transform player;
    private float baseMoveSpeed;
    private int baseAttackDamage;
    private float baseKnockbackResistance;
    protected float nextAttackTime;
    private float staggerUntil;
    private float recoveryUntil;
    private bool needsLandingRecovery;
    protected Collider2D bodyCollider;
    private ContactFilter2D groundFilter;
    private readonly ContactPoint2D[] groundContacts = new ContactPoint2D[8];
    private readonly RaycastHit2D[] groundHits = new RaycastHit2D[8];

    public EnemyState CurrentState { get; private set; }
        = EnemyState.Idle;

    private EnemyFormation formation;
    private bool formationStopped;
    public FormationRole CurrentFormationRole { get; private set; }
    public FormationSignal LastFormationSignal { get; private set; }
    public event System.Action<FormationSignal> FormationSignalReceived;
    public Bounds FormationBody => bodyCollider != null && bodyCollider.enabled
        ? bodyCollider.bounds : new Bounds(transform.position, Vector3.one);

    public void JoinFormation(EnemyFormation group)
    {
        formation = group;
        formationStopped = false;
        group.Register(this);
    }

    public void ReceiveFormationSignal(FormationSignal signal)
    {
        LastFormationSignal = signal;
        if (signal.OriginId == GetInstanceID() && signal.Type == FormationEventType.RoleChanged)
            CurrentFormationRole = signal.Role;
        if (signal.Type == FormationEventType.PlayerLost)
            CurrentFormationRole = FormationRole.Unassigned;
        FormationSignalReceived?.Invoke(signal);
    }

    public void StopFormation(bool died)
    {
        formationStopped = true;
        CancelAttack();
        formation?.Remove(this, died, !died);
        formation = null;
        CurrentFormationRole = FormationRole.Unassigned;
        if (rb != null) StopMoving();
    }

    private void SetState(EnemyState state)
    {
        if (CurrentState == state) return;
        CurrentState = state;
        if (state == EnemyState.Stagger)
            formation?.Notify(this, FormationEventType.Staggered);
        else if (state == EnemyState.Airborne)
            formation?.Notify(this, FormationEventType.Airborne);
    }

    protected virtual void Awake()
    {
        if (rb == null)
            rb = GetComponent<Rigidbody2D>();

        bodyCollider = GetComponent<Collider2D>();
        groundFilter = new ContactFilter2D { useTriggers = false };

        baseMoveSpeed = moveSpeed;
        baseAttackDamage = attackDamage;
        baseKnockbackResistance = knockbackResistance;
        if (!UsesPrefabProfile) ConfigureArchetype(archetype);
    }

    // Applied to each spawned instance; never modifies the shared prefab.
    public void ConfigureArchetype(EnemyArchetype type)
    {
        if (UsesPrefabProfile) return;
        archetype = type;
        float speedFactor = 1f;
        float damageFactor = 1f;
        float resistanceBonus = 0f;
        Color tint = new Color32(232, 101, 106, 255); // Chaser: red
        HealthMultiplier = 1f;

        switch (type)
        {
            case EnemyArchetype.Skirmisher:
                tint = new Color32(61, 213, 198, 255); // Mint
                speedFactor = 1.4f;
                HealthMultiplier = 0.7f;
                break;
            case EnemyArchetype.Armored:
                tint = new Color32(162, 132, 231, 255); // Purple
                speedFactor = 0.65f;
                damageFactor = 1.25f;
                resistanceBonus = 0.6f;
                HealthMultiplier = 2.2f;
                break;
            case EnemyArchetype.Guardian:
                tint = new Color32(235, 186, 89, 255); // Gold
                speedFactor = 0.75f;
                resistanceBonus = 0.35f;
                HealthMultiplier = 1.5f;
                break;
            case EnemyArchetype.Charger:
                tint = new Color32(245, 131, 67, 255); // Orange
                speedFactor = 1.2f;
                damageFactor = 1.15f;
                HealthMultiplier = 1.1f;
                break;
            case EnemyArchetype.Boss:
                tint = new Color32(212, 73, 149, 255); // Magenta
                speedFactor = 0.9f;
                damageFactor = 1.5f;
                resistanceBonus = 0.5f;
                HealthMultiplier = 4f;
                break;
        }

        moveSpeed = baseMoveSpeed * speedFactor;
        attackDamage = Mathf.Max(1, Mathf.RoundToInt(
            baseAttackDamage * damageFactor));
        knockbackResistance = Mathf.Clamp(
            baseKnockbackResistance + resistanceBonus, 0f, 0.9f);

        SpriteRenderer sprite = GetComponentInChildren<SpriteRenderer>();
        if (sprite != null)
            sprite.color = tint;
    }

    protected virtual void Start()
    {
        // 생성 시 플레이어 참조를 받지 못한 경우
        if (player == null)
        {
            GameObject playerObject =
                GameObject.FindGameObjectWithTag("Player");

            if (playerObject != null)
                player = playerObject.transform;
        }
    }

    public void Initialize(Transform target)
    {
        CancelAttack();
        player = target;
        staggerUntil = 0f;
        recoveryUntil = 0f;
        needsLandingRecovery = false;
        nextAttackTime = 0f;
        CurrentState = EnemyState.Idle;
    }

    // Apply an impulse instead of teleporting or overriding the velocity.
    // Cancel opposing chase momentum so a hit can actually push the enemy away.
    public void ReceiveKnockback(float horizontalDirection,
        float horizontalSpeed, float upwardSpeed, float staggerDuration)
    {
        if (formationStopped || rb == null || rb.bodyType != RigidbodyType2D.Dynamic)
            return;

        float direction = Mathf.Sign(horizontalDirection);
        float strength = 1f - Mathf.Clamp01(knockbackResistance);
        float opposingMomentum = Mathf.Max(
            0f, -rb.linearVelocity.x * direction) * rb.mass;

        Vector2 impulse = new Vector2(
            direction * (Mathf.Max(0f, horizontalSpeed) + opposingMomentum) *
                strength,
            Mathf.Max(0f, upwardSpeed) * strength
        );
        CancelAttack();
        rb.AddForce(impulse, ForceMode2D.Impulse);

        staggerUntil = Mathf.Max(staggerUntil,
            Time.time + Mathf.Max(0f, staggerDuration) * strength);
        needsLandingRecovery = true;
        SetState(EnemyState.Stagger);
    }

    // Stagger -> Airborne -> Recover -> Idle/Chase/Attack.
    // Airborne never writes horizontal velocity: the physics impulse and
    // gravity remain in charge until the enemy really lands.
    protected virtual void FixedUpdate()
    {
        if (rb == null || formationStopped)
            return;

        if (Time.time < staggerUntil)
        {
            SetState(EnemyState.Stagger);
            return;
        }

        if (!IsGrounded())
        {
            needsLandingRecovery = true;
            CancelAttack();
            SetState(EnemyState.Airborne);
            return;
        }

        // Landing recovery starts only after a grounded contact is confirmed.
        if (needsLandingRecovery)
        {
            needsLandingRecovery = false;
            recoveryUntil = Time.time + landingRecovery;
        }

        if (Time.time < recoveryUntil)
        {
            SetState(EnemyState.Recover);
            StopMoving();
            return;
        }

        if (formation != null &&
            (CurrentState == EnemyState.Stagger || CurrentState == EnemyState.Airborne ||
             CurrentState == EnemyState.Recover))
        {
            formation.Notify(this, FormationEventType.Recovered);
            if (!formation.OnHomePlatform(this))
            {
                // A displaced enemy remains alive and falls back to legacy AI.
                formation.Remove(this, false);
                formation = null;
                CurrentFormationRole = FormationRole.Unassigned;
            }
            CurrentState = EnemyState.Idle;
        }

        if (player == null)
        {
            CancelAttack();
            CurrentState = EnemyState.Idle;
            StopMoving();
            return;
        }

        if (formation != null)
        {
            TickFormation();
            return;
        }

        if (TickPendingAttack()) return;
        float distance = Vector2.Distance(transform.position, player.position);
        UpdateState(distance);

        switch (CurrentState)
        {
            case EnemyState.Idle:
                StopMoving();
                break;

            case EnemyState.Chase:
                ChasePlayer();
                break;

            case EnemyState.Attack:
                StopMoving();
                TryAttack();
                break;
        }
    }

    private void TickFormation()
    {
        EnemyFormation.Order order = formation.GetOrder(this, player);
        CurrentFormationRole = order.Role;
        if (!order.Active)
        {
            CancelAttack();
            SetState(EnemyState.Idle);
            StopMoving();
            return;
        }

        if (order.Role == FormationRole.Attacker)
        {
            // Preserve an existing prefab's windup/recovery logic.
            if (TickPendingAttack()) return;
            if (order.CanAttack && Vector2.Distance(transform.position, player.position) <= attackRange)
            {
                SetState(EnemyState.Attack);
                StopMoving();
                TryAttack();
                return;
            }
            SetState(EnemyState.Chase);
        }
        else
        {
            CancelAttack();
            SetState(EnemyState.Surround);
        }

        if (!order.HasSlot)
        {
            StopMoving();
            return;
        }
        float delta = order.X - FormationBody.center.x;
        float step = Mathf.Clamp(delta, -moveSpeed * order.Speed * Time.fixedDeltaTime,
            moveSpeed * order.Speed * Time.fixedDeltaTime);
        if (order.Role != FormationRole.Attacker)
            step = formation.LimitSurroundStep(this, step);
        rb.linearVelocity = new Vector2(step / Mathf.Max(0.0001f, Time.fixedDeltaTime),
            rb.linearVelocity.y);
        float facing = player.position.x - transform.position.x;
        if (Mathf.Abs(facing) > 0.01f)
        {
            Vector3 scale = transform.localScale;
            scale.x = Mathf.Abs(scale.x) * Mathf.Sign(facing);
            transform.localScale = scale;
        }
    }

    private bool IsGrounded()
    {
        if (bodyCollider == null || rb.linearVelocity.y > 0.1f)
            return false;

        int contactCount = bodyCollider.GetContacts(groundContacts);
        for (int i = 0; i < contactCount; i++)
        {
            ContactPoint2D contact = groundContacts[i];
            if (IsGround(contact.otherCollider) &&
                contact.normal.y >= minGroundNormalY)
                return true;
        }

        // A short downward cast detects the floor when the physics contact
        // has not yet appeared, without mistaking walls for a landing.
        int hitCount = bodyCollider.Cast(
            Vector2.down, groundFilter, groundHits, groundProbeDistance);
        for (int i = 0; i < hitCount; i++)
        {
            if (IsGround(groundHits[i].collider) &&
                groundHits[i].normal.y >= minGroundNormalY)
                return true;
        }
        return false;
    }

    private static bool IsGround(Collider2D collider)
    {
        return collider != null && !collider.isTrigger &&
            collider.CompareTag("Ground");
    }

    private void UpdateState(float distance)
    {
        // 추적 중이 아닐 때는 감지 범위로 판단
        if (CurrentState == EnemyState.Idle)
        {
            if (distance <= detectionRange)
                CurrentState = EnemyState.Chase;
            else
                return;
        }

        // 추적 중에는 더 넓은 해제 범위 사용
        if (distance > loseRange)
        {
            CurrentState = EnemyState.Idle;
            return;
        }

        // 공격 범위 안에 들어오면 공격
        if (distance <= attackRange)
            CurrentState = EnemyState.Attack;
        else
            CurrentState = EnemyState.Chase;
    }

    private void ChasePlayer()
    {
        float direction = Mathf.Sign(
            player.position.x - transform.position.x
        );

        rb.linearVelocity = new Vector2(
            direction * moveSpeed,
            rb.linearVelocity.y
        );

        // 플레이어 방향 바라보기
        Vector3 scale = transform.localScale;
        scale.x = Mathf.Abs(scale.x) * direction;
        transform.localScale = scale;
    }

    protected void StopMoving()
    {
        rb.linearVelocity = new Vector2(
            0f,
            rb.linearVelocity.y
        );
    }

    protected virtual void TryAttack()
    {
        if (Time.time < nextAttackTime)
            return;

        nextAttackTime = Time.time + attackInterval;

        // 공격 순간에도 거리 확인
        float distance = Vector2.Distance(
            transform.position,
            player.position
        );

        if (distance > attackRange)
            return;

        Debug.Log($"{gameObject.name} 공격!");

        // 피해를 받을 수 있는 컴포넌트 검색
        IDamagable target =
            player.GetComponentInParent<IDamagable>();

        if (target != null)
            target.TakeDamage(attackDamage);
    }

    private void OnValidate()
    {
        detectionRange = Mathf.Max(0.1f, detectionRange);

        loseRange = Mathf.Max(
            detectionRange,
            loseRange
        );

        attackRange = Mathf.Clamp(
            attackRange,
            0.1f,
            detectionRange
        );

        attackInterval = Mathf.Max(0.1f, attackInterval);
    }

    private void OnDrawGizmosSelected()
    {
        // 감지 거리
        Gizmos.color = Color.yellow;
        Gizmos.DrawWireSphere(
            transform.position,
            detectionRange
        );

        // 추적 해제 거리
        Gizmos.color = Color.cyan;
        Gizmos.DrawWireSphere(
            transform.position,
            loseRange
        );

        // 공격 거리
        Gizmos.color = Color.red;
        Gizmos.DrawWireSphere(
            transform.position,
            attackRange
        );
    }
}

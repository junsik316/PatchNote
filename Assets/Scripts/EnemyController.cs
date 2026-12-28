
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
        Surround,
        Stunned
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
    protected virtual bool TickVoluntaryAirborne() => false;
    protected virtual void OnPoiseBroken() { }
    protected virtual bool AvoidPlatformEdges => true;
    public float HealthMultiplier { get; private set; } = 1f;

    // Persistent poise is independent of health. Zero uses the archetype
    // default; a positive override is useful for individual prefab tuning.
    [Header("Persistent poise")]
    [SerializeField, Min(0f)] private float poiseThresholdOverride = 0f;
    [SerializeField, Min(1f)] private float poiseBreakHorizontalMultiplier = 1.5f;
    [SerializeField, Min(1f)] private float poiseBreakLiftMultiplier = 1.15f;
    [SerializeField, Min(0f)] private float poiseBreakStunDuration = 1.5f;
    [SerializeField, Min(0f)] private float poiseRecoveryDelay = 3f;
    [SerializeField, Range(0f, 1f)] private float poiseRecoveryPerSecond = .2f;
    private float poiseRecoveryAt;
    private bool pendingPoiseStun;
    private float poiseStunUntil;
    public bool IsPoiseStunned => pendingPoiseStun || Time.time < poiseStunUntil;
    public float StunRemainingFraction => pendingPoiseStun ? 1f : Mathf.Clamp01((poiseStunUntil - Time.time) / Mathf.Max(0.01f, poiseBreakStunDuration));
    private float accumulatedPoiseDamage;
    private float activeWindupPoiseDamageMultiplier = 1f;
    public float ActiveWindupPoiseDamageMultiplier => activeWindupPoiseDamageMultiplier;
    public virtual bool IsAttackWindup => false;
    public virtual bool IsAttackPoiseActive => IsAttackWindup;
    protected virtual bool AllowAirborneAttackPoise => false;
    internal float StagePoiseMultiplier { get; set; } = 1f;
    public float PoiseThreshold => StagePoiseMultiplier * (poiseThresholdOverride > 0f
        ? poiseThresholdOverride : DefaultPoiseThreshold(Archetype));
    public float AccumulatedPoiseDamage => accumulatedPoiseDamage;
    public float RemainingPoiseFraction => Mathf.Clamp01(
        1f - accumulatedPoiseDamage / Mathf.Max(0.01f, PoiseThreshold));

    private static float DefaultPoiseThreshold(EnemyArchetype type)
    {
        switch (type)
        {
            case EnemyArchetype.Skirmisher: return 1f;
            case EnemyArchetype.Armored: return 5f;
            case EnemyArchetype.Guardian: return 3f;
            case EnemyArchetype.Charger: return 2f;
            case EnemyArchetype.Boss: return 4f;
            default: return 2f;
        }
    }

    // Every future attack pattern supplies its own vulnerability when its
    // windup starts. The value is locked for that attack, not for the enemy.
    protected void BeginWindupPoise(float damageMultiplier = 1f)
    {
        activeWindupPoiseDamageMultiplier =
            float.IsNaN(damageMultiplier) || float.IsInfinity(damageMultiplier)
                ? 1f : Mathf.Max(0f, damageMultiplier);
    }

    protected void ResetWindupPoise()
    {
        activeWindupPoiseDamageMultiplier = 1f;
    }

    // Warning and reservation survive the launch of a contact attack, but
    // never survive its completion or cancellation. Each combo swing has its own id.
    [Header("V14.2.2 attack warning")]
    [SerializeField, Min(.01f)] private float warningSeconds = .2f;
    [SerializeField, Min(.01f)] private float parrySeconds = .2f;
    [SerializeField, Range(.1f, 1f)] private float attackStartFraction = .75f;
    public float AttackStartFraction => Mathf.Clamp(attackStartFraction, .1f, 1f);
    [Header("Enemy slash")]
    [SerializeField, Range(.8f, 1f)] private float slashStop = .92f;
    [SerializeField, Min(0f)] private float slashHold = .10f;
    [SerializeField, Min(.01f)] private float slashFade = .14f;
    private SlashView slash;

    // The hit is resolved immediately. Freeze the arc in world space so recoil
    // cannot drag the contact point away from the player's blade.
    private void CatchSlash(Vector3 contact)
    {
        if (pressurePending) return; // Pressure has its own straight telegraph.
        slash ??= new SlashView(transform);
        slash.Begin(FormationBody.center, contact, Archetype, slashStop);
        slash.Catch(slashStop);
    }

    private void TickSlash()
    {
        float lead = Mathf.Min(.10f, warningSeconds);
        float duration = Mathf.Max(.01f, parrySeconds + lead);
        if (!pressurePending && ParryAttackActive && player &&
            ArtWarningRemaining > 0f && ArtWarningRemaining <= duration)
        {
            slash ??= new SlashView(transform);
            Vector3 target = player.TryGetComponent<Collider2D>(out var body)
                ? body.bounds.center : player.position;
            Vector3 center = FormationBody.center;
            Vector3 offset = Vector3.ClampMagnitude((target - center) * .5f, Mathf.Max(.6f, attackRange));
            slash.Begin(center, center + offset, Archetype, slashStop);
            float t = 1f - ArtWarningRemaining / duration;
            slash.Draw(Mathf.Lerp(.03f, slashStop, t), 1f, 0f);
        }
        else if (formationStopped) slash?.Clear();
        else slash?.Tick(Time.unscaledTime, slashHold, slashFade, ParryPoseAge);
    }

    private sealed class SlashView
    {
        // The opposing arcs meet at the impact point. A thin bright edge
        // keeps the silhouette readable over other enemies.
        private readonly LineRenderer red, edge, counter;
        private Vector3 pivot, axis, up;
        private float radius, sweep, stop, width;
        private bool tracking, caught;
        private float released;
        private static readonly AnimationCurve Taper = new AnimationCurve(
            new Keyframe(0, .01f), new Keyframe(.64f, 1f), new Keyframe(1, .08f));

        public SlashView(Transform parent)
        {
            red = Strip(parent, "Enemy slash", 15);
            edge = Strip(parent, "Slash edge", 16);
            counter = Strip(parent, "Parry cut", 19);
        }

        private static LineRenderer Strip(Transform parent, string label, int order)
        {
            var go = new GameObject(label);
            go.transform.SetParent(parent, false);
            var line = go.AddComponent<LineRenderer>();
            line.enabled = false;
            line.sharedMaterial = V144Rock.VisualMaterial;
            line.useWorldSpace = true;
            line.sortingOrder = order;
            line.widthCurve = Taper;
            line.positionCount = 25;
            return line;
        }

        public void Begin(Vector3 center, Vector3 contact, EnemyArchetype type, float fraction)
        {
            axis = contact - center;
            axis.z = 0;
            axis = axis.sqrMagnitude < .0001f ? Vector3.right : axis.normalized;
            up = new Vector3(-axis.y, axis.x, 0) * Mathf.Sign(axis.x);
            bool heavy = type == EnemyArchetype.Armored;
            radius = Mathf.Clamp(Vector3.Distance(center, contact), heavy ? 1.2f : .85f, 2.3f);
            pivot = contact - axis * radius;
            sweep = heavy ? 2.55f : 2.05f;
            width = heavy ? .38f : .24f;
            stop = fraction;
            tracking = true;
            caught = counter.enabled = false;
        }

        public void Catch(float fraction)
        {
            tracking = false;
            caught = true;
            Draw(fraction, 1f, 0f, false);
        }

        public void Finish(bool landed)
        {
            if (!tracking) return;
            tracking = false;
            if (!landed) { Clear(); return; }
            released = Time.unscaledTime;
            Draw(1f, 1f, 0f);
        }

        public void Tick(float now, float hold, float fade, float poseAge)
        {
            if (tracking) Finish(true);
            if (!red.enabled) return;
            float age = caught ? poseAge - SwordAttack.ContactLead : now - released;
            if (caught && age < 0f) return;
            float t = Mathf.Clamp01((age - (caught ? hold : 0f)) / Mathf.Max(.01f, fade));
            if (t >= 1f) { Clear(); return; }
            Draw(caught ? stop : 1f, 1f - t, caught ? t : 0f);
        }

        public void Clear()
        {
            tracking = caught = red.enabled = edge.enabled = counter.enabled = false;
        }

        public void Draw(float progress, float alpha, float retreat, bool showCounter = true)
        {
            red.enabled = edge.enabled = true;
            red.widthMultiplier = width * alpha;
            edge.widthMultiplier = .046f * alpha;
            red.startColor = new Color(1f, .02f, .08f, .12f * alpha);
            red.endColor = new Color(1f, .09f, .12f, .95f * alpha);
            edge.startColor = new Color(1f, .14f, .12f, .25f * alpha);
            edge.endColor = new Color(1f, .85f, .65f, alpha);
            counter.enabled = caught && showCounter;
            counter.widthMultiplier = .115f * alpha;
            counter.startColor = new Color(.4f, .9f, 1f, .15f * alpha);
            counter.endColor = new Color(1f, 1f, 1f, alpha);
            for (int i = 0; i <= 24; i++)
            {
                float u = i / 24f;
                float angle = (stop - progress * u) * sweep + retreat * .8f;
                Vector3 dir = axis * Mathf.Cos(angle) + up * Mathf.Sin(angle);
                red.SetPosition(i, pivot + dir * radius);
                edge.SetPosition(i, pivot + dir * (radius + width * alpha * Taper.Evaluate(u) * .45f));
                if (!caught) continue;
                float cut = (1f - u) * 1.25f - retreat * u;
                counter.SetPosition(i, pivot + radius * (axis * (1f + .52f * cut) - up * Mathf.Sin(cut)));
            }
        }
    }

    private float warningEnd = float.NegativeInfinity;
    private bool parryActive, parried;
    public int ParryAttackId { get; private set; }
    public bool ParryAttackActive => parryActive && isActiveAndEnabled && !formationStopped;
    protected float StartParryWarning(float preparation)
    {
        slash?.Clear();
        unchecked { ParryAttackId++; }
        parryActive = true;
        parried = false;
        warningEnd = Time.time + Mathf.Max(preparation, warningSeconds + parrySeconds);
        return warningEnd;
    }
    protected void CloseParryWarning()
    {
        slash?.Finish(CurrentWarningPhase == 3);
        parryActive = false;
        parried = false;
    }
    // 0 = preparation, 1 = yellow, 2 = green, 3 = strike/flight.
    public static int WarningPhase(float remaining, float warning, float parry)
        => remaining <= 0f ? 3 : remaining <= parry ? 2 :
            remaining <= warning + parry ? 1 : 0;
    private int CurrentWarningPhase => WarningPhase(warningEnd-Time.time,warningSeconds,parrySeconds);
    // Read-only presentation signals; parry timing and hit validation stay here.
    public uint ArtInterruption { get; private set; }
    public int ArtWarningPhase => ParryAttackActive ? CurrentWarningPhase : -1;
    private float recoilUntil;
    private float recoilSide;
    public bool ArtParried => Time.time < recoilUntil;
    private SwordAttack parrySource;
    private uint parrySequence;
    internal float ParryPoseAge => parrySource && parrySource.ParrySequence == parrySequence
        ? parrySource.ParryAge : SwordAttack.ParryEnd;

    internal float ParryLean
    {
        get
        {
            float t = ParryPoseAge;
            return -recoilSide * 25f *
                Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(SwordAttack.ClashEnd, SwordAttack.ReboundEnd, t)) *
                (1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(SwordAttack.DecisionEnd, SwordAttack.ParryEnd, t)));
        }
    }
    public float ArtWarningRemaining => ParryAttackActive ? Mathf.Max(0,warningEnd-Time.time) : 0;
    protected bool WarningVisible => parryActive && CurrentWarningPhase >= 1 && CurrentWarningPhase <= 2;
    protected Color WarningColor => parried ? new Color(.65f, 1f, 1f, 1f) : CurrentWarningPhase == 2
        ? new Color(.15f, 1f, .4f, 1f) : new Color(1f, .78f, .08f, 1f);
    // Called only after the player's real weapon hitbox/projectile has
    // connected. A single attack ID can be parried at most once.
    public bool TryParryHit(Playercontroller attacker, float impact = 0f)
    {
        if (!ParryAttackActive || parried || !player || !attacker ||
            player.GetComponentInParent<Playercontroller>() != attacker ||
            CurrentWarningPhase != 2) return false;
        parried = true;
        Vector3 origin = attacker.TryGetComponent<Collider2D>(out var body)
            ? body.bounds.center : attacker.transform.position;
        Vector3 contact = (FormationBody.center + origin) * .5f;
        recoilSide = Mathf.Sign(FormationBody.center.x - origin.x);
        recoilUntil = Time.time + .35f;
        parrySource = attacker.GetComponent<SwordAttack>();
        if (parrySource && parrySource.isActiveAndEnabled)
        {
            parrySource.PlayParryFeedback(origin, contact, transform);
            parrySequence = parrySource.ParrySequence;
        }
        else
            PatchVfx.Play("Parry", contact, null, 0f, false, .32f, 20, scale:3f, target: transform, unscaledTime:true);
        CatchSlash(contact);
        // Cancel before damage callbacks. Preserve the windup multiplier for this single impact.
        if (pressurePending && v141 != null && v141.freeAttack) v141.disrupted = true;
        if ((v141 != null && v141.Protected) || !rb || rb.bodyType != RigidbodyType2D.Dynamic)
        {
            CancelPressure();
            CloseParryWarning();
            CancelAttack();
            ResetWindupPoise();
            staggerUntil = Mathf.Max(staggerUntil, recoilUntil);
        }
        else ApplyImpact(recoilSide, 4f, 2.4f, .35f, impact, false, parryRecoil:true);
        return true;
    }

    protected void DealParryableDamage(IDamagable target, float damage, Vector2 source,
        float horizontal = 1f, float lift = 1f, float control = 1f)
    {
        if (target == null || target.IsDead) return;
        // If poise broke, CancelAttack already stopped the attack.
        // Otherwise this specific swing is intercepted, never other attacks.
        if (parryActive && parried) return;
        target.TryTakeDamage(damage, source, horizontal, lift, control);
    }

    public bool TryWalkShortStep(float vx)
    {
        if (!IsGrounded() || IsPoiseStunned || Mathf.Abs(vx)<.05f) return false;
        int n=bodyCollider.Cast(Vector2.right*Mathf.Sign(vx),groundFilter,groundHits,
            Mathf.Abs(vx)*Time.fixedDeltaTime+.025f);
        for(int i=0;i<n;i++)
            if(IsGround(groundHits[i].collider) && groundHits[i].normal.x*Mathf.Sign(vx)<-.6f)
                return TerrainStepAssist.TryLift(rb,bodyCollider,vx,1f,.025f,minGroundNormalY,
                    IsGround,c=>IsGround(c)||c.GetComponentInParent<Playercontroller>()!=null);
        return false;
    }

    public static float RecoveredPoiseDamage(float accumulated,float maximum,float fractionPerSecond,float elapsed)
        => Mathf.Max(0f, accumulated - maximum * fractionPerSecond * elapsed);

    private void RecoverPoise()
    {
        if (IsPoiseStunned) return;
        if (poiseStunUntil > 0f)
        {
            poiseStunUntil = 0f;
            accumulatedPoiseDamage = 0f;
        }
        else if (Time.time >= poiseRecoveryAt)
            accumulatedPoiseDamage = RecoveredPoiseDamage(accumulatedPoiseDamage,
                PoiseThreshold, poiseRecoveryPerSecond, Time.fixedDeltaTime);
    }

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
    protected float EffectiveDamage => attackDamage * (v141?.DamageScale ?? 1f);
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
        CancelPressure();
        CloseParryWarning();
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

    public virtual void Initialize(Transform target)
    {
        CancelPressure();
        CancelAttack();
        ResetWindupPoise();
        player = target;
        CloseParryWarning();
        accumulatedPoiseDamage = 0f;
        poiseRecoveryAt = 0f;
        recoilUntil = 0f;
        parrySource = null;
        staggerUntil = 0f;
        pendingPoiseStun = false;
        poiseStunUntil = 0f;
        recoveryUntil = 0f;
        needsLandingRecovery = false;
        nextAttackTime = 0f;
        CurrentState = EnemyState.Idle;
    }

    // Apply an impulse instead of teleporting or overriding the velocity.
    // Cancel opposing chase momentum so a hit can actually push the enemy away.
    public void ReceiveKnockback(float horizontalDirection,
        float horizontalSpeed, float upwardSpeed, float staggerDuration,
        float poiseImpact = 1f) => ApplyImpact(horizontalDirection, horizontalSpeed, upwardSpeed, staggerDuration, poiseImpact, false);

    internal void HoldForFlurry(float duration)
    {
        if (IsPoiseStunned)
            poiseStunUntil = Mathf.Max(poiseStunUntil, Time.time + duration);
    }

    public void ReceiveSpearImpulse(Vector2 impulse)
    {
        if ((v141 != null && v141.Protected) || formationStopped || !rb ||
            rb.bodyType != RigidbodyType2D.Dynamic || IsAttackPoiseActive) return;
        impulse *= 1f - Mathf.Clamp01(knockbackResistance);
        if (impulse.sqrMagnitude <= .001f) return;
        rb.AddForce(impulse, ForceMode2D.Impulse);
        launchedByHit = true;
    }

    public void ReceivePoiseDamage(float amount) => ApplyImpact(0f, 0f, 0f, 0f, amount, true);

    // A damaging wave or dash can interrupt a throw without damaging the permanent meter.
    public void InterruptPressureOnHit()
    {
        if (pressurePending) ApplyImpact(0f, 0f, 0f, 0f, 0f, true, true);
    }

    private void ApplyImpact(float horizontalDirection, float horizontalSpeed, float upwardSpeed,
        float staggerDuration, float poiseImpact, bool poiseOnly, bool interruptOnly = false, bool parryRecoil = false)
    {
        if (v141 != null && v141.Protected) return;
        if (formationStopped || rb == null || rb.bodyType != RigidbodyType2D.Dynamic)
            return;

        RecoverPoise();
        bool active = pressurePending || IsAttackPoiseActive || (poiseOnly && ParryAttackActive);
        float effective = float.IsNaN(poiseImpact) || float.IsInfinity(poiseImpact)
            ? 0f : Mathf.Max(0f, poiseImpact) * (active ? activeWindupPoiseDamageMultiplier : 1f);
        bool poiseBroken = false;
        if (!IsPoiseStunned && effective > 0f)
        {
            accumulatedPoiseDamage = Mathf.Min(PoiseThreshold, accumulatedPoiseDamage + effective);
            poiseRecoveryAt = Time.time + poiseRecoveryDelay;
            poiseBroken = accumulatedPoiseDamage >= PoiseThreshold;
        }
        // Pressure attacks have a separate one-point interrupt threshold;
        // switching formation roles never changes the permanent meter.
        bool pressureInterrupted = !IsPoiseStunned && active && v141 != null &&
            pressurePending && v141.freeAttack && (effective > 0f || !poiseOnly || interruptOnly);
        if (pressureInterrupted) v141.disrupted = true;
        if (!parryRecoil && !poiseBroken && !pressureInterrupted &&
            (poiseOnly || (active && (AllowAirborneAttackPoise || IsGrounded())))) return;

        float horizontalMultiplier = poiseBroken
            ? Mathf.Max(1f, poiseBreakHorizontalMultiplier) : 1f;
        float liftMultiplier = poiseBroken
            ? Mathf.Max(1f, poiseBreakLiftMultiplier) : 1f;
        float direction = Mathf.Sign(horizontalDirection);
        float strength = 1f - Mathf.Clamp01(knockbackResistance);
        float opposingMomentum = Mathf.Max(
            0f, -rb.linearVelocity.x * direction) * rb.mass;

        Vector2 impulse = new Vector2(
            direction * (Mathf.Max(0f, horizontalSpeed) * horizontalMultiplier +
                opposingMomentum) * strength,
            Mathf.Max(0f, upwardSpeed) * liftMultiplier * strength
        );
        if (active || poiseBroken || pressureInterrupted || parryRecoil) ArtInterruption++;
        CancelPressure();
        CloseParryWarning();
        CancelAttack();
        ResetWindupPoise();
        if (v141 != null) v141.timeout = 0f;
        if (parryRecoil)
        {
            // Remove incoming momentum without adding a second weapon impulse.
            var velocity = rb.linearVelocity;
            rb.linearVelocity = new Vector2(0f, Mathf.Max(0f, velocity.y));
            impulse.x = direction * horizontalSpeed * horizontalMultiplier * strength;
            staggerUntil = Mathf.Max(staggerUntil, recoilUntil);
        }
        rb.AddForce(impulse, ForceMode2D.Impulse);
        if (impulse.sqrMagnitude > .001f) launchedByHit = true;
        if (poiseBroken)
        {
            pendingPoiseStun = poiseBreakStunDuration > 0f;
            poiseStunUntil = 0f;
            if (!pendingPoiseStun) accumulatedPoiseDamage = 0f;
            OnPoiseBroken();
        }

        staggerUntil = Mathf.Max(staggerUntil,
            Time.time + Mathf.Max(0f, staggerDuration) * strength);
        needsLandingRecovery = true;
        SetState(EnemyState.Stagger);
        CurrentState = IsPoiseStunned ? EnemyState.Stunned : EnemyState.Stagger;
    }

    // Stagger -> Airborne -> Recover -> Idle/Chase/Attack.
    // Airborne never writes horizontal velocity: the physics impulse and
    // gravity remain in charge until the enemy really lands.
    [System.NonSerialized] public V141Battle.Agent v141;
    public virtual bool V141Busy => IsAttackWindup;
    public bool V141Engaged => V141Busy || pressurePending;
    private bool V141CanAct => player && !formationStopped && isActiveAndEnabled &&
        Time.time>=nextAttackTime && !V141Engaged && Time.time>=staggerUntil &&
        Time.time>=recoveryUntil && !needsLandingRecovery && !IsPoiseStunned &&
        (v141==null || v141.timeout==0) && IsGrounded();
    // Geometry only: a temporary-token dwell must survive cooldown and
    // a pressure windup, but reset immediately when the player leaves.
    public bool V141InAttackArea => player && isActiveAndEnabled && !formationStopped &&
        CanStartAttack(Vector2.Distance(transform.position,player.position));
    public bool V141Ready => V141CanAct && V141InAttackArea;
    public bool V141OpportunityReady => V141CanAct;
    public bool V141InFullAttackArea => player && isActiveAndEnabled && !formationStopped &&
        InAttackEnvelope(Vector2.Distance(transform.position,player.position),1f);

    bool pressurePending;
    float pressureFire;
    Vector2 pressureOrigin, pressureAxis;
    LineRenderer pressureWarning;
    public bool PressureReady => V141CanAct && v141!=null && v141.Pool==0 &&
        Vector2.Distance(FormationBody.center,player.position)<=v141.owner.PressureRange &&
        V144Rock.ClearPath(FormationBody.center,player.position);
    void BeginPressure()
    {
        pressureOrigin=FormationBody.center;
        pressureAxis=((Vector2)player.position-pressureOrigin).normalized;
        if(pressureAxis.sqrMagnitude<.001f) pressureAxis=Vector2.up;
        pressurePending=true;
        pressureFire=StartParryWarning(v141.owner.pressureWindup);
        BeginWindupPoise();
        if(!pressureWarning)
        {
            var obj=new GameObject("Pressure warning");
            obj.transform.SetParent(transform,false);
            pressureWarning=obj.AddComponent<LineRenderer>();
            pressureWarning.sharedMaterial=V144Rock.VisualMaterial;
            pressureWarning.positionCount=2;
            pressureWarning.useWorldSpace=true;
            pressureWarning.startWidth=pressureWarning.endWidth=.055f;
            pressureWarning.sortingOrder=20;
        }
        pressureWarning.SetPosition(0,pressureOrigin);
        pressureWarning.SetPosition(1,pressureOrigin+pressureAxis*v141.owner.PressureRange);
        pressureWarning.enabled=WarningVisible;
        pressureWarning.startColor=pressureWarning.endColor=WarningColor;
    }
    bool TickPressure()
    {
        if(!pressurePending) return false;
        StopMoving();
        if(Time.time<pressureFire)
        {
            if(pressureWarning)
            {pressureWarning.enabled=WarningVisible;pressureWarning.startColor=pressureWarning.endColor=WarningColor;}
            return true;
        }
        if(!parried && v141!=null && player)
            V144Rock.Spawn(v141.owner,pressureOrigin,pressureAxis,EffectiveDamage,player);
        CancelPressure();
        return true;
    }
    protected void CancelPressure()
    {
        if(!pressurePending) return;
        pressurePending=false;
        nextAttackTime=Time.time+attackInterval;
        if(pressureWarning) pressureWarning.enabled=false;
        CloseParryWarning();
        ResetWindupPoise();
    }

    private bool launchedByHit, wasOffFloor;
    private PatchVfx skid;
    private float skidBaseScale;
    internal float HitLean { get; private set; }
    internal float HitSquash { get; private set; }

    private void StopSkid()
    {
        if (skid) skid.Stop();
        skid = null;
    }

    protected virtual void OnDisable()
    {
        slash?.Clear();
        StopSkid();
        launchedByHit = wasOffFloor = false;
        HitLean = HitSquash = 0f;
    }

    private void LateUpdate()
    {
        if (Time.timeScale <= 0f) return;
        TickSlash();
        HitSquash = Mathf.MoveTowards(HitSquash, 0f, Time.deltaTime * 7f);
        float lean = 0f;
        if (launchedByHit && rb && !formationStopped)
        {
            bool grounded = IsGrounded();
            float vx = rb.linearVelocity.x;
            float speed = Mathf.Abs(vx);
            var bounds = FormationBody;
            Vector3 feet = new Vector3(bounds.center.x, bounds.min.y, transform.position.z);
            if (grounded && wasOffFloor)
            {
                HitSquash = 1f;
                PatchVfx.Play("Land", feet, scale:1f, target:transform);
            }
            wasOffFloor = !grounded;
            if (grounded && Time.time >= staggerUntil && !needsLandingRecovery)
                launchedByHit = false;
            if (launchedByHit)
                lean = -Mathf.Sign(vx) * Mathf.Lerp(0f, 18f, speed / 10f);
            if (launchedByHit && grounded && speed >= 2f)
            {
                if (!skid)
                {
                    skid = PatchVfx.Play("GroundSlide", feet, loop:true, scale:1f, target:transform);
                    if (skid) skidBaseScale = skid.transform.localScale.x;
                }
                if (skid)
                {
                    float t = Mathf.InverseLerp(2f, 12f, speed);
                    float size = skidBaseScale * Mathf.Lerp(.6f, 1.6f, t);
                    skid.transform.position = feet;
                    skid.transform.localScale = new Vector3(Mathf.Sign(vx) * size, size, 1f);
                    skid.PlaybackRate = Mathf.Lerp(.7f, 1.5f, t);
                }
            }
            else StopSkid();
        }
        else if (skid) StopSkid();
        HitLean = Mathf.MoveTowards(HitLean, lean, Time.deltaTime * 175f);
    }

    protected virtual void FixedUpdate()
    {
        if (rb == null || formationStopped)
            return;

        RecoverPoise();
        if (Time.time < staggerUntil)
        {
            SetState(EnemyState.Stagger);
            CurrentState = IsPoiseStunned ? EnemyState.Stunned : EnemyState.Stagger;
            return;
        }

        // Only an active, deliberately launched attack/retreat owns its flight.
        // Weapon hits cancel that state before the normal airborne recovery.
        if (TickVoluntaryAirborne()) return;
        if (v141!=null && !IsPoiseStunned && v141.Traverse()) return;

        if (!IsGrounded())
        {
            needsLandingRecovery = true;
            CancelPressure();
            CancelAttack();
            SetState(EnemyState.Airborne);
            CurrentState = IsPoiseStunned ? EnemyState.Stunned : EnemyState.Airborne;
            return;
        }

        // Begin the full poise-break stun after knockback and landing.
        if (pendingPoiseStun)
        {
            pendingPoiseStun = false;
            PatchVfx.Play("Break", FormationBody.center, target: transform);
            poiseStunUntil = Time.time + Mathf.Max(0f, poiseBreakStunDuration);
            needsLandingRecovery = false;
            recoveryUntil = 0f;
        }
        if (Time.time < poiseStunUntil)
        {
            CurrentState = EnemyState.Stunned;
            StopMoving();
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
             CurrentState == EnemyState.Recover || CurrentState == EnemyState.Stunned))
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
            CancelPressure();
            CancelAttack();
            CurrentState = EnemyState.Idle;
            StopMoving();
            return;
        }

        if (v141!=null)
        {
            if (v141.elite)
            {
                v141.elite.TickElite();
                SetState(V141Busy ? EnemyState.Attack : v141.alert ? EnemyState.Chase : EnemyState.Idle);
                return;
            }
            if (TickPressure() || TickPendingAttack()) return;
            if (v141.TickOpportunity())
            {
                if (V141Ready && v141.AtIntercept)
                {
                    if (!v141.StartMelee()) { StopMoving(); return; }
                    v141.BeginOpportunityAttack();
                    SetState(EnemyState.Attack);
                    StopMoving();
                    TryAttack();
                }
                else
                {
                    SetState(EnemyState.Chase);
                    v141.Walk(v141.intercept);
                }
                return;
            }
            if (v141.permit && (v141.freeAttack ? PressureReady : V141Ready))
            {
                SetState(EnemyState.Attack);
                StopMoving();
                if (v141.freeAttack) BeginPressure();
                else if (!v141.tokenOwner || v141.StartMelee()) TryAttack();
                v141.permit=false;
                return;
            }
            SetState(v141.alert ? EnemyState.Chase : EnemyState.Idle);
            v141.Walk();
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
            if (order.CanAttack && CanStartAttack(Vector2.Distance(transform.position, player.position)))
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
        float formationVelocity = step / Mathf.Max(0.0001f, Time.fixedDeltaTime);
        if (!TryWalkShortStep(formationVelocity) && !CanWalkSafely(formationVelocity))
            formationVelocity = 0f;
        rb.linearVelocity = new Vector2(formationVelocity, rb.linearVelocity.y);
        float facing = player.position.x - transform.position.x;
        if (Mathf.Abs(facing) > 0.01f)
        {
            Vector3 scale = transform.localScale;
            scale.x = Mathf.Abs(scale.x) * Mathf.Sign(facing);
            transform.localScale = scale;
        }
    }

    protected bool IsGrounded()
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

    protected static bool IsGround(Collider2D collider)
    {
        return collider != null && !collider.isTrigger &&
            collider.CompareTag("Ground");
    }

    protected virtual bool CanStartAttack(float distance) => InAttackEnvelope(distance,AttackStartFraction);
    protected virtual bool InAttackEnvelope(float distance,float fraction) => distance <= attackRange * fraction;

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
        if (CanStartAttack(distance))
            CurrentState = EnemyState.Attack;
        else
            CurrentState = EnemyState.Chase;
    }

    protected virtual void ChasePlayer()
    {
        float dx = player.position.x - transform.position.x;
        if (Mathf.Abs(dx) < .05f) { StopMoving(); return; }
        float direction = Mathf.Sign(dx);

        float speed = direction * moveSpeed;
        if (!TryWalkShortStep(speed) && !CanWalkSafely(speed)) speed = 0f;
        rb.linearVelocity = new Vector2(speed, rb.linearVelocity.y);

        // 플레이어 방향 바라보기
        Vector3 scale = transform.localScale;
        scale.x = Mathf.Abs(scale.x) * direction;
        transform.localScale = scale;
    }

    [Header("Voluntary movement safety")]
    [SerializeField, Min(0.05f)] private float edgeLookAhead = 0.22f;
    [SerializeField, Min(0.05f)] private float maxVoluntaryDrop = 0.45f;
    [SerializeField, Min(0.01f)] private float landingMargin = 0.12f;

    private bool HasGroundAt(float x, float feetY, float drop, float rise = .12f)
    {
        Vector2 origin = new Vector2(x, feetY + rise);
        foreach (RaycastHit2D hit in Physics2D.RaycastAll(origin, Vector2.down, drop + rise))
            if (IsGround(hit.collider) && hit.normal.y >= minGroundNormalY &&
                hit.point.y <= feetY + rise && (rise<=.12f || hit.distance>.001f)) return true;
        return false;
    }

    protected bool CanWalkSafely(float horizontalVelocity)
    {
        if (bodyCollider == null || Mathf.Abs(horizontalVelocity) < 0.001f) return false;
        Bounds b = bodyCollider.bounds;
        float direction = Mathf.Sign(horizontalVelocity);
        float leadingX = b.center.x + direction * (b.extents.x +
            Mathf.Max(edgeLookAhead, Mathf.Abs(horizontalVelocity) * Time.fixedDeltaTime));
        float travel = Mathf.Abs(leadingX - b.center.x);
        int samples = Mathf.Max(1, Mathf.CeilToInt(travel / 0.1f));
        for (int i = 1; i <= samples; i++)
            if (!HasGroundAt(b.center.x + direction * travel * i / samples,
                b.min.y, maxVoluntaryDrop, .95f)) return false;
        return true;
    }

    // Predict the displacement from an impulse (N*s), not a continuous force.
    // Use current velocity, actual mass, gravity and linear damping. This
    // is a collision-free estimate using the same fixed-step integration
    // as the landing predictor below.
    public Vector2 PredictImpulseDisplacement(Vector2 impulse, float seconds)
    {
        if (rb == null || seconds <= 0f || float.IsNaN(seconds) ||
            float.IsInfinity(seconds) || float.IsNaN(impulse.x) ||
            float.IsNaN(impulse.y) || float.IsInfinity(impulse.x) ||
            float.IsInfinity(impulse.y)) return Vector2.zero;
        Vector2 velocity = rb.linearVelocity + impulse / Mathf.Max(0.0001f, rb.mass);
        Vector2 offset = Vector2.zero;
        float elapsed = 0f;
        float step = Mathf.Max(0.005f, Time.fixedDeltaTime);
        seconds = Mathf.Min(seconds, 5f);
        while (elapsed < seconds)
        {
            float dt = Mathf.Min(step, seconds - elapsed);
            AdvancePrediction(ref velocity, dt);
            offset += velocity * dt;
            elapsed += dt;
        }
        return offset;
    }

    private void AdvancePrediction(ref Vector2 velocity, float dt)
    {
        velocity += Physics2D.gravity * rb.gravityScale * dt;
        velocity /= 1f + Mathf.Max(0f, rb.linearDamping) * dt;
    }

    // Sweep the enemy's body through the estimated trajectory. Accept only
    // the first top-facing landing with support under both feet, without
    // a significant downward drop. A wall or ceiling rejects the jump.
    public bool TryPredictImpulseLanding(Vector2 impulse, out Vector2 landingCenter,
        out float flightTime)
    {
        landingCenter = Vector2.zero;
        flightTime = 0f;
        if (rb == null || bodyCollider == null || rb.gravityScale <= 0f ||
            Physics2D.gravity.y >= 0f || float.IsNaN(impulse.x) ||
            float.IsNaN(impulse.y) || float.IsInfinity(impulse.x) ||
            float.IsInfinity(impulse.y)) return false;
        Bounds b = bodyCollider.bounds;
        Vector2 center = b.center;
        Vector2 size = new Vector2(Mathf.Max(0.05f, b.size.x - 0.04f),
            Mathf.Max(0.05f, b.size.y - 0.04f));
        Vector2 velocity = rb.linearVelocity + impulse / Mathf.Max(0.0001f, rb.mass);
        if (velocity.y <= 0f) return false;
        float dt = Mathf.Max(0.005f, Time.fixedDeltaTime);
        for (int i = 0; i < Mathf.CeilToInt(2.5f / dt); i++)
        {
            AdvancePrediction(ref velocity, dt);
            Vector2 delta = velocity * dt;
            if (delta.sqrMagnitude < 0.000001f) continue;
            RaycastHit2D first = default(RaycastHit2D);
            bool found = false;
            foreach (RaycastHit2D hit in Physics2D.BoxCastAll(center, size, 0f,
                delta.normalized, delta.magnitude))
            {
                if (!IsGround(hit.collider)) continue;
                if (!found || hit.distance < first.distance) { first = hit; found = true; }
            }
            if (found)
            {
                if (velocity.y >= 0f || first.normal.y < minGroundNormalY ||
                    first.distance <= 0.0001f) return false;
                Vector2 at = center + delta.normalized * first.distance;
                float feet = first.point.y;
                if (feet < b.min.y - maxVoluntaryDrop) return false;
                float inset = Mathf.Max(0.02f, b.extents.x - landingMargin);
                if (!HasGroundAt(at.x - inset, feet, 0.15f) ||
                    !HasGroundAt(at.x + inset, feet, 0.15f)) return false;
                landingCenter = new Vector2(at.x, feet + b.extents.y);
                flightTime = i * dt + first.distance / Mathf.Max(0.001f, velocity.magnitude);
                return true;
            }
            center += delta;
            if (center.y - b.extents.y < b.min.y - maxVoluntaryDrop - 0.5f)
                return false;
        }
        return false;
    }

    // Try the requested jump first, then shorter variants. Set initial
    // velocity via an impulse so existing momentum is accounted for.
    protected bool TryPlanVoluntaryJump(float direction, float distance,
        float upwardSpeed, out Vector2 impulse, out Vector2 landing)
    {
        impulse = Vector2.zero;
        landing = Vector2.zero;
        if (rb == null || bodyCollider == null || !IsGrounded()) return false;
        float gravity = -Physics2D.gravity.y * rb.gravityScale;
        if (gravity <= 0f || upwardSpeed <= 0f) return false;
        float nominalTime = 2f * upwardSpeed / gravity;
        float x = bodyCollider.bounds.center.x;
        for (int i = 0; i < 5; i++)
        {
            float fraction = 1f - i * 0.2f;
            Vector2 desired = new Vector2(Mathf.Sign(direction) *
                distance * fraction / Mathf.Max(0.1f, nominalTime), upwardSpeed);
            Vector2 candidate = (desired - rb.linearVelocity) * rb.mass;
            if (!TryPredictImpulseLanding(candidate, out Vector2 point, out _)) continue;
            if ((point.x - x) * Mathf.Sign(direction) < 0.2f) continue;
            impulse = candidate;
            landing = point;
            return true;
        }
        return false;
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

        foreach (RaycastHit2D hit in Physics2D.LinecastAll(bodyCollider.bounds.center, player.position))
            if (IsGround(hit.collider)) return;

        Debug.Log($"{gameObject.name} 공격!");

        // 피해를 받을 수 있는 컴포넌트 검색
        IDamagable target =
            player.GetComponentInParent<IDamagable>();

        if (target != null)
            target.TryTakeDamage(EffectiveDamage, transform.position);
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

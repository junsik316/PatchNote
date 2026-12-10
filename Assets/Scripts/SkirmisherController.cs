using UnityEngine;

// Mobile enemy: telegraph, leap attack, land, retreat and re-engage.
// The base class owns hit reaction; voluntary flight never overrides knockback.
public sealed class SkirmisherController : EnemyController
{
    public override EnemyArchetype Archetype => EnemyArchetype.Skirmisher;
    public override bool UsesPrefabProfile => true;
    public override bool IsAttackWindup => windingUp;
    public override bool IsAttackPoiseActive => windingUp || (flight == Flight.Attack && !hitPlayer);
    protected override bool AllowAirborneAttackPoise => flight == Flight.Attack && !hitPlayer;

    [Header("Leap attack")]
    [SerializeField, Min(0.1f)] private float windup = 0.45f;
    [SerializeField, Min(0.1f)] private float leapDistance = 12f;
    [SerializeField, Min(0.1f)] private float leapUpSpeed = 4.8f;
    [SerializeField, Min(0f)] private float leapPoiseDamageMultiplier = 1f;
    [SerializeField, Min(0.1f)] private float contactRange = 0.55f;
    [SerializeField, Min(0.1f)] private float retreatDistance = 2.8f;
    [SerializeField, Min(0.1f)] private float retreatUpSpeed = 3.8f;
    [SerializeField, Min(0f)] private float retreatRecovery = 0.35f;

    private enum Flight { None, Attack, Retreat }
    private Flight flight;
    private bool windingUp, retreatQueued, hitPlayer;
    private float fireAt, launchAt, lockedDirection, lockedDistance, readyAt;
    private LineRenderer warning;
    private Material warningMaterial;

    protected override void Awake()
    {
        base.Awake();
        Shader shader = Shader.Find("Sprites/Default");
        if (shader == null) shader = Shader.Find("Universal Render Pipeline/2D/Sprite-Unlit-Default");
        if (shader == null) return;
        var go = new GameObject("LeapTelegraph");
        go.transform.SetParent(transform, false);
        warning = go.AddComponent<LineRenderer>();
        warningMaterial = new Material(shader);
        warning.sharedMaterial = warningMaterial;
        warning.useWorldSpace = true;
        warning.widthMultiplier = 0.065f;
        warning.positionCount = 2;
        var sprite = GetComponent<SpriteRenderer>();
        if (sprite != null)
        { warning.sortingLayerID = sprite.sortingLayerID; warning.sortingOrder = sprite.sortingOrder + 5; }
        warning.enabled = false;
    }

    public override void Initialize(Transform target)
    {
        retreatQueued = false;
        readyAt = 0f;
        base.Initialize(target);
    }

    protected override void TryAttack()
    {
        if (windingUp || flight != Flight.None || Time.time < nextAttackTime ||
            Time.time < readyAt || player == null || bodyCollider == null) return;
        Vector2 delta = (Vector2)player.position - (Vector2)bodyCollider.bounds.center;
        if (Mathf.Abs(delta.y) > 1.6f) { ChasePlayer(); return; }
        lockedDirection = delta.x < 0f ? -1f : 1f;
        lockedDistance = Mathf.Clamp(Mathf.Abs(delta.x), 0.7f, leapDistance);
        if (!TryPlanVoluntaryJump(lockedDirection, lockedDistance, leapUpSpeed,
            out _, out Vector2 landing))
        {
            nextAttackTime = Time.time + 0.25f;
            ChasePlayer();
            return;
        }
        // Do not wind up for a jump that cannot get reasonably close.
        if (Mathf.Abs(landing.x - player.position.x) > contactRange + bodyCollider.bounds.extents.x + 0.6f)
        { nextAttackTime = Time.time + 0.25f; ChasePlayer(); return; }
        BeginWindupPoise(leapPoiseDamageMultiplier);
        windingUp = true;
        fireAt = Time.time + windup;
        if (warning != null)
        {
            warning.SetPosition(0, bodyCollider.bounds.center);
            warning.SetPosition(1, landing);
            warning.startColor = warning.endColor = new Color(1f, 0.55f, 0.15f, 0.9f);
            warning.enabled = true;
        }
    }

    protected override bool TickPendingAttack()
    {
        if (retreatQueued)
        {
            retreatQueued = false;
            float away = player.position.x >= transform.position.x ? -1f : 1f;
            if (TryPlanVoluntaryJump(away, retreatDistance, retreatUpSpeed,
                out Vector2 retreat, out _))
            {
                Launch(retreat, Flight.Retreat);
                return true;
            }
            // At an edge, do not force a retreat into the void.
            readyAt = Time.time + retreatRecovery;
            StopMoving();
            return true;
        }
        if (Time.time < readyAt) { StopMoving(); return true; }
        if (!windingUp) return false;
        StopMoving();
        if (Time.time < fireAt) return true;
        windingUp = false;
        // Retain accumulated poise and attack vulnerability through approach flight.
        if (warning != null) warning.enabled = false;
        nextAttackTime = Time.time + attackInterval;
        // Terrain or physics may have changed since the warning began.
        if (!TryPlanVoluntaryJump(lockedDirection, lockedDistance, leapUpSpeed,
            out Vector2 impulse, out _))
        { ResetWindupPoise(); readyAt = Time.time + retreatRecovery; return true; }
        hitPlayer = false;
        Launch(impulse, Flight.Attack);
        return true;
    }

    private void Launch(Vector2 impulse, Flight kind)
    {
        flight = kind;
        launchAt = Time.time;
        rb.AddForce(impulse, ForceMode2D.Impulse);
    }

    protected override bool TickVoluntaryAirborne()
    {
        if (flight == Flight.None) return false;
        if (Time.time - launchAt > 2.75f)
        {
            CancelAttack();
            return false; // ordinary airborne/landing handling owns the body again
        }
        if (flight == Flight.Attack && !hitPlayer) TryContactAttack();
        // Do not treat the launch tick's old grounded contact as a landing.
        if (Time.time - launchAt < Time.fixedDeltaTime || !IsGrounded()) return true;
        Flight completed = flight;
        flight = Flight.None;
        ResetWindupPoise();
        StopMoving();
        if (completed == Flight.Attack)
            retreatQueued = true; // retreat on success or a missed commitment
        else readyAt = Time.time + retreatRecovery;
        return true;
    }

    private void TryContactAttack()
    {
        if (player == null || bodyCollider == null) return;
        Bounds b = bodyCollider.bounds;
        Vector2 size = (Vector2)b.size + Vector2.one * (contactRange * 2f);
        foreach (Collider2D hit in Physics2D.OverlapBoxAll(b.center, size, 0f))
        {
            if (hit == null || hit.isTrigger ||
                (hit.transform != player && !hit.transform.IsChildOf(player))) continue;
            bool blocked = false;
            foreach (RaycastHit2D wall in Physics2D.LinecastAll(b.center, hit.bounds.center))
                if (IsGround(wall.collider)) { blocked = true; break; }
            if (blocked) continue;
            IDamagable target = player.GetComponentInParent<IDamagable>();
            if (target == null) continue;
            hitPlayer = true;
            ResetWindupPoise();
            target.TryTakeDamage(attackDamage, b.center);
            break;
        }
    }

    protected override void OnPoiseBroken()
    {
        // Let the base hit impulse and landing recovery finish first.
        retreatQueued = true;
    }

    protected override void CancelAttack()
    {
        if (windingUp || flight != Flight.None)
            nextAttackTime = Time.time + attackInterval;
        if (flight == Flight.Attack) retreatQueued = true;
        windingUp = false;
        flight = Flight.None;
        ResetWindupPoise();
        if (warning != null) warning.enabled = false;
    }

    private void OnDisable()
    {
        CancelAttack();
        retreatQueued = false;
    }

    private void OnDestroy()
    {
        if (warningMaterial != null) Destroy(warningMaterial);
    }
}

using UnityEngine;

// Mobile enemy: walk to a preferred launch distance, telegraph, leap and disengage.
// The base class owns hit reaction; voluntary flight never overrides knockback.
public sealed class SkirmisherController : EnemyController
{
    public override EnemyArchetype Archetype => EnemyArchetype.Skirmisher;
    public override bool UsesPrefabProfile => true;
    public override bool IsAttackWindup => windingUp;
    public override bool IsAttackPoiseActive => windingUp || (flight == Flight.Attack && !hitPlayer);
    protected override bool AllowAirborneAttackPoise => flight == Flight.Attack && !hitPlayer;

    [Header("Preferred combat distance")]
    [SerializeField, Min(0.1f)] private float preferredMinDistance = 9f;
    [SerializeField, Min(0.1f)] private float preferredMaxDistance = 12f;
    private float LaunchMax => Mathf.Min(leapDistance, Mathf.Max(0.1f, preferredMaxDistance));
    private float LaunchMin => Mathf.Clamp(preferredMinDistance, 0.1f, LaunchMax);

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
    public override bool V141Busy => windingUp || flight!=Flight.None;
    private bool windingUp, retreatQueued, hitPlayer;
    private float fireAt, launchAt, readyAt;
    private Vector2 lockedLaunchVelocity;
    [SerializeField, Min(1f)] private float maxAimedLeapSpeedMultiplier = 1.5f;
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

    // The base state machine uses radial detection/attack ranges. Inside that
    // envelope, ground positioning is governed by horizontal launch distance.
    protected override bool CanStartAttack(float distance) => distance <= LaunchMax * AttackStartFraction + contactRange;

    protected override void ChasePlayer()
    {
        if (player == null || bodyCollider == null) return;
        Vector2 delta = (Vector2)player.position - (Vector2)bodyCollider.bounds.center;
        if (CanStartAttack(delta.magnitude))
        {
            TryAttack();
            return;
        }
        float toward = delta.x < 0f ? -1f : 1f;
        if (Mathf.Abs(delta.x) < 0.05f) { StopMoving(); return; }
        TryWalk(toward);
    }

    private bool TryWalk(float direction)
    {
        float speed = direction * moveSpeed;
        if (TryWalkShortStep(speed))
        { rb.linearVelocity=new Vector2(speed,rb.linearVelocity.y); return true; }
        if (!CanWalkSafely(speed)) { StopMoving(); return false; }
        Bounds body = bodyCollider.bounds;
        // Ground below the feet is not a wall. Check the inset body ahead.
        Vector2 size = new Vector2(Mathf.Max(0.05f, body.size.x - 0.08f),
            Mathf.Max(0.05f, body.size.y - 0.12f));
        float step = Mathf.Max(0.08f, Mathf.Abs(speed) * Time.fixedDeltaTime + 0.04f);
        foreach (RaycastHit2D hit in Physics2D.BoxCastAll(body.center, size, 0f,
            Vector2.right * direction, step))
        {
            if (IsGround(hit.collider) && hit.normal.x * direction < -0.5f)
            { StopMoving(); return false; }
        }
        rb.linearVelocity = new Vector2(speed, rb.linearVelocity.y);
        return true;
    }

    protected override void TryAttack()
    {
        if (windingUp || flight != Flight.None || player == null || bodyCollider == null)
            return;
        Vector2 delta = (Vector2)player.position - (Vector2)bodyCollider.bounds.center;
        float distance = Mathf.Abs(delta.x);
        float toward = delta.x < 0f ? -1f : 1f;
        if (delta.magnitude > LaunchMax)
        {
            TryWalk(toward);
            return;
        }
        // Keep backing away even during cooldown. On a short platform,
        // a blocked retreat permits a shorter, still safety-checked leap.
        if (v141 == null && Mathf.Abs(delta.y) < 1.6f && distance < Mathf.Min(LaunchMin,LaunchMax*AttackStartFraction) && TryWalk(-toward)) return;
        StopMoving();
        if (Time.time < nextAttackTime || Time.time < readyAt) return;
        if (!TryAimLeap(delta, out Vector2 plannedImpulse, out Vector2 landing))
        {
            nextAttackTime = Time.time + 0.25f;
            TryAdjustLaunchPosition(toward, distance);
            return;
        }
        lockedLaunchVelocity = rb.linearVelocity + plannedImpulse / rb.mass;
        BeginWindupPoise(leapPoiseDamageMultiplier);
        windingUp = true;
        fireAt = StartParryWarning(windup);
        if (warning != null)
        {
            Vector2 origin = bodyCollider.bounds.center;
            warning.positionCount = 2;
            warning.SetPosition(0, origin);
            warning.SetPosition(1, player.position);
            warning.startColor = warning.endColor = new Color(1f, 0.55f, 0.15f, 0.9f);
            warning.enabled = WarningVisible;
            warning.startColor = warning.endColor = WarningColor;
        }
    }

    private bool TryAimLeap(Vector2 delta, out Vector2 impulse, out Vector2 landing)
    {
        impulse = Vector2.zero;
        landing = Vector2.zero;
        float gravity = -Physics2D.gravity.y * rb.gravityScale;
        if (gravity <= 0f) return false;
        float maxUp = leapUpSpeed * maxAimedLeapSpeedMultiplier;
        float maxX = leapDistance * gravity / Mathf.Max(.1f, 2f * leapUpSpeed);
        float best = float.PositiveInfinity;
        for (float t = .12f; t <= 1.8f; t += .06f)
        {
            Vector2 desired = new Vector2(delta.x / t, delta.y / t + gravity * t * .5f);
            if (desired.y <= 0f || desired.y > maxUp || Mathf.Abs(desired.x) > maxX) continue;
            Vector2 candidate = (desired - rb.linearVelocity) * rb.mass;
            if (!TryPredictImpulseLanding(candidate, out Vector2 point, out _) ||
                !TrajectoryNearPlayer(candidate)) continue;
            float score = Mathf.Abs(desired.y - leapUpSpeed) + t * .1f;
            if (score >= best) continue;
            best = score;
            impulse = candidate;
            landing = point;
        }
        return !float.IsPositiveInfinity(best);
    }

    private bool TrajectoryNearPlayer(Vector2 impulse)
    {
        if (!TryPredictImpulseLanding(impulse, out _, out float duration)) return false;
        Bounds b = bodyCollider.bounds;
        Vector2 target = player.position;
        for (float t = 0f; t <= duration; t += Mathf.Max(.01f, Time.fixedDeltaTime))
        {
            Vector2 delta = target - ((Vector2)b.center + PredictImpulseDisplacement(impulse, t));
            if (Mathf.Abs(delta.x) <= b.extents.x + contactRange &&
                Mathf.Abs(delta.y) <= b.extents.y + contactRange) return true;
        }
        return false;
    }

    private void TryAdjustLaunchPosition(float toward, float distance)
    {
        // Never blindly chase into the close-range crowd when a jump fails.
        // Only close a little distance while still inside the preferred band.
        if (distance > LaunchMin + 0.5f) TryWalk(toward);
        else StopMoving();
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
        Vector2 impulse = (lockedLaunchVelocity - rb.linearVelocity) * rb.mass;
        if (!TryPredictImpulseLanding(impulse, out _, out _))
        { CloseParryWarning(); ResetWindupPoise(); readyAt = Time.time + retreatRecovery; return true; }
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
        if (flight == Flight.None) return true;
        // Do not treat the launch tick's old grounded contact as a landing.
        if (Time.time - launchAt < Time.fixedDeltaTime || !IsGrounded()) return true;
        CloseParryWarning();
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
            DealParryableDamage(target, EffectiveDamage, b.center);
            CloseParryWarning();
            break;
        }
    }

    protected override void OnPoiseBroken()
    {
        // Let the base hit impulse and landing recovery finish first.
        retreatQueued = true;
    }

    private void Update()
    {
        if (warning == null || !windingUp) return;
        warning.enabled = WarningVisible;
        warning.startColor = warning.endColor = WarningColor;
    }

    protected override void CancelAttack()
    {
        CloseParryWarning();
        if (windingUp || flight != Flight.None)
            nextAttackTime = Time.time + attackInterval;
        if (flight == Flight.Attack) retreatQueued = true;
        windingUp = false;
        flight = Flight.None;
        ResetWindupPoise();
        if (warning != null) warning.enabled = false;
    }

    protected override void OnDisable()
    {
        base.OnDisable();
        CancelAttack();
        retreatQueued = false;
    }

    private void OnDestroy()
    {
        if (warningMaterial != null) Destroy(warningMaterial);
    }
}

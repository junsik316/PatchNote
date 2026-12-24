using UnityEngine;

// Grounded charge: lock a visible lane, then move physically through it.
// No homing, teleport, or instant damage across the warning rectangle.
public sealed class ChargerController : EnemyController
{
    public override EnemyArchetype Archetype => EnemyArchetype.Charger;
    public override bool UsesPrefabProfile => true;
    protected override bool AvoidPlatformEdges => true;

    [Header("Charge")]
    [SerializeField, Min(0.1f)] private float chargeWindup = 0.85f;
    [SerializeField, Min(0.1f)] private float chargeSpeed = 9f;
    [SerializeField, Min(0.1f)] private float maxChargeDistance = 5.2f;
    [SerializeField, Min(0f)] private float chargeRecovery = 0.7f;
    [SerializeField, Min(0f)] private float chargePoiseDamageMultiplier = 1f;
    [SerializeField, Min(0f)] private float chargeHitHorizontalMultiplier = 1.25f;

    private enum Phase { Idle, Windup, Charging, Recovery }
    private Phase phase;
    public override bool V141Busy => phase != Phase.Idle;
    public override bool IsAttackWindup => phase == Phase.Windup;
    public override bool IsAttackPoiseActive => phase == Phase.Windup || phase == Phase.Charging;
    private float fireAt, finishAt, recoverAt, direction, endX;
    private Vector2 previousCenter;
    private Rect lane;
    private LineRenderer outline;
    private SpriteRenderer fill;
    private Material material;
    private Sprite fillSprite;
    private const float ContactMargin = 0.08f;
    private const float GroundTolerance = 0.12f;

    protected override void Awake()
    {
        base.Awake();
        Shader shader = Shader.Find("Sprites/Default");
        if (shader == null)
            shader = Shader.Find("Universal Render Pipeline/2D/Sprite-Unlit-Default");
        if (shader == null)
        {
            Debug.LogWarning("Charge warning shader missing; attack disabled.", this);
            return;
        }

        var visual = new GameObject("ChargeWarning");
        visual.transform.SetParent(transform, false);
        material = new Material(shader);
        outline = visual.AddComponent<LineRenderer>();
        outline.sharedMaterial = material;
        outline.useWorldSpace = true;
        outline.loop = true;
        outline.positionCount = 4;
        outline.widthMultiplier = 0.055f;
        outline.startColor = outline.endColor = new Color(1f, 0.55f, 0.15f, 0.95f);
        var sprite = GetComponent<SpriteRenderer>();
        if (sprite != null)
        {
            outline.sortingLayerID = sprite.sortingLayerID;
            outline.sortingOrder = sprite.sortingOrder + 5;
        }
        outline.enabled = false;

        var child = new GameObject("ChargeFill");
        child.transform.SetParent(visual.transform, false);
        fill = child.AddComponent<SpriteRenderer>();
        Texture2D white = Texture2D.whiteTexture;
        fillSprite = Sprite.Create(white, new Rect(0, 0, white.width, white.height),
            new Vector2(0.5f, 0.5f), white.width);
        fill.sprite = fillSprite;
        fill.sharedMaterial = material;
        fill.color = new Color(1f, 0.1f, 0.05f, 0.4f);
        fill.sortingLayerID = outline.sortingLayerID;
        fill.sortingOrder = outline.sortingOrder - 1;
        fill.enabled = false;
    }

    protected override void TryAttack()
    {
        if (phase != Phase.Idle || Time.time < nextAttackTime ||
            player == null || bodyCollider == null || outline == null) return;
        Bounds b = bodyCollider.bounds;
        direction = player.position.x >= b.center.x ? 1f : -1f;
        float distance = SafeDistance(b, direction, maxChargeDistance);
        if (distance < 0.1f) return;

        endX = b.center.x + direction * distance;
        lane = Rect.MinMaxRect(Mathf.Min(b.center.x, endX) - b.extents.x - ContactMargin,
            b.min.y, Mathf.Max(b.center.x, endX) + b.extents.x + ContactMargin, b.max.y);
        if (FindPlayer(lane) == null) return;

        Vector3 scale = transform.localScale;
        scale.x = Mathf.Abs(scale.x) * direction;
        transform.localScale = scale;
        phase = Phase.Windup;
        fireAt = StartParryWarning(chargeWindup);
        BeginWindupPoise(chargePoiseDamageMultiplier);
        SetWarning();
        StopMoving();
    }

    // Clip the prospective movement at the first wall, unsupported step,
    // or level change. Only a contiguous, nearly flat strip is a charge lane.
    private float SafeDistance(Bounds b, float sign, float requested)
    {
        if (requested <= 0f) return 0f;
        Vector2 size = new Vector2(Mathf.Max(0.05f, b.size.x - 0.04f),
            Mathf.Max(0.05f, b.size.y - 0.08f));
        float limit = requested;
        foreach (RaycastHit2D hit in Physics2D.BoxCastAll(b.center, size, 0f,
            new Vector2(sign, 0f), requested))
        {
            if (!IsGround(hit.collider)) continue;
            if (hit.distance <= 0.001f && hit.normal.y > 0.5f) continue;
            limit = Mathf.Min(limit, Mathf.Max(0f, hit.distance - 0.04f));
        }
        float safe = 0f;
        int steps = Mathf.Max(1, Mathf.CeilToInt(limit / 0.15f));
        for (int i = 1; i <= steps; i++)
        {
            float d = limit * i / steps;
            float center = b.center.x + sign * d;
            float inset = Mathf.Max(0.02f, b.extents.x - 0.05f);
            if (!Supported(center - inset, b.min.y) ||
                !Supported(center + inset, b.min.y)) break;
            safe = d;
        }
        return safe;
    }

    private static bool Supported(float x, float feet)
    {
        foreach (RaycastHit2D hit in Physics2D.RaycastAll(
            new Vector2(x, feet + GroundTolerance), Vector2.down, GroundTolerance * 2f))
        {
            if (IsGround(hit.collider) && hit.normal.y >= 0.65f &&
                Mathf.Abs(hit.point.y - feet) <= GroundTolerance) return true;
        }
        return false;
    }

    private IDamagable FindPlayer(Rect area)
    {
        if (player == null || bodyCollider == null || area.width <= 0f) return null;
        foreach (Collider2D hit in Physics2D.OverlapBoxAll(area.center, area.size, 0f))
        {
            if (hit == null || hit.isTrigger ||
                (hit.transform != player && !hit.transform.IsChildOf(player))) continue;
            bool blocked = false;
            foreach (RaycastHit2D wall in Physics2D.LinecastAll(
                bodyCollider.bounds.center, hit.bounds.center))
                if (IsGround(wall.collider)) { blocked = true; break; }
            if (blocked) continue;
            IDamagable target = player.GetComponentInParent<IDamagable>();
            if (target != null && !target.IsDead) return target;
        }
        return null;
    }

    protected override bool TickPendingAttack()
    {
        if (phase == Phase.Idle) return false;
        if (phase == Phase.Recovery)
        {
            if (Time.time >= recoverAt) { phase = Phase.Idle; return false; }
            StopMoving();
            return true;
        }
        if (phase == Phase.Windup)
        {
            StopMoving();
            if (Time.time < fireAt) return true;
            HideWarning();
            phase = Phase.Charging;
            previousCenter = bodyCollider.bounds.center;
            finishAt = Time.time + maxChargeDistance / Mathf.Max(0.1f, chargeSpeed) + 0.3f;
        }

        Bounds b = bodyCollider.bounds;
        // Test only the actual distance traversed since the last physics step.
        // Clamp the swept hit area to the original warning, never follow the target.
        float lo = Mathf.Max(lane.xMin,
            Mathf.Min(previousCenter.x, b.center.x) - b.extents.x - ContactMargin);
        float hi = Mathf.Min(lane.xMax,
            Mathf.Max(previousCenter.x, b.center.x) + b.extents.x + ContactMargin);
        Rect swept = Rect.MinMaxRect(lo, lane.yMin, hi, lane.yMax);
        IDamagable target = FindPlayer(swept);
        if (target != null)
        {
            Vector2 source = b.center;
            FinishCharge(false); // latch before the damage callback
            DealParryableDamage(target, EffectiveDamage, source, chargeHitHorizontalMultiplier);
            CloseParryWarning();
            return true;
        }

        float remaining = (endX - b.center.x) * direction;
        if (Time.time >= finishAt || remaining <= 0.015f)
        {
            FinishCharge();
            return true;
        }
        float dt = Mathf.Max(0.0001f, Time.fixedDeltaTime);
        float step = SafeDistance(b, direction, Mathf.Min(remaining, chargeSpeed * dt));
        if (step <= 0.015f)
        {
            FinishCharge();
            return true;
        }
        previousCenter = b.center;
        rb.linearVelocity = new Vector2(direction * step / dt, rb.linearVelocity.y);
        return true;
    }

    private void FinishCharge(bool closeWarning = true)
    {
        if (closeWarning) CloseParryWarning();
        phase = Phase.Recovery;
        recoverAt = Time.time + Mathf.Max(0f, chargeRecovery);
        nextAttackTime = Time.time + Mathf.Max(attackInterval, chargeRecovery);
        ResetWindupPoise();
        HideWarning();
        StopMoving();
    }

    protected override void CancelAttack()
    {
        CloseParryWarning();
        if (phase == Phase.Windup || phase == Phase.Charging)
            nextAttackTime = Time.time + attackInterval;
        phase = Phase.Idle;
        recoverAt = 0f;
        ResetWindupPoise();
        HideWarning();
        // Do not touch velocity here; the common knockback code owns impulses.
    }

    private void SetWarning()
    {
        outline.SetPosition(0, new Vector3(lane.xMin, lane.yMin, 0));
        outline.SetPosition(1, new Vector3(lane.xMax, lane.yMin, 0));
        outline.SetPosition(2, new Vector3(lane.xMax, lane.yMax, 0));
        outline.SetPosition(3, new Vector3(lane.xMin, lane.yMax, 0));
        outline.enabled = true;
        UpdateFill(0f);
    }

    private void Update()
    {
        if (phase == Phase.Windup)
            UpdateFill(Mathf.Clamp01(1f - (fireAt - Time.time) /
                Mathf.Max(0.1f, chargeWindup)));
    }

    private void UpdateFill(float progress)
    {
        if (fill == null) return;
        bool visible = phase == Phase.Windup && WarningVisible;
        outline.enabled = visible;
        outline.startColor = outline.endColor = WarningColor;
        Color color = WarningColor;
        color.a = .32f;
        fill.color = color;
        float width = lane.width;
        fill.enabled = visible;
        if (!fill.enabled) return;
        Transform t = fill.transform;
        float x = direction > 0f ? lane.xMin + width * 0.5f : lane.xMax - width * 0.5f;
        t.position = new Vector3(x, lane.center.y, 0f);
        t.rotation = Quaternion.identity;
        Vector3 scale = t.parent.lossyScale;
        t.localScale = new Vector3(width / Mathf.Max(0.0001f, Mathf.Abs(scale.x)),
            lane.height / Mathf.Max(0.0001f, Mathf.Abs(scale.y)), 1f);
    }

    private void HideWarning()
    {
        if (outline != null) outline.enabled = false;
        if (fill != null) fill.enabled = false;
    }

    protected override void OnDisable()
    {
        base.OnDisable();
        CancelAttack();
    }
    private void OnDestroy()
    {
        if (fillSprite != null) Destroy(fillSprite);
        if (material != null) Destroy(material);
    }
}

using UnityEngine;

// Shared grounded windup for rectangular melee patterns. The warning
// and actual hit use the same locked world-space area.
public abstract class AreaWindupEnemyController : EnemyController
{
    [Header("Area attack")]
    [SerializeField, Min(0.1f)] private float windup = 1.2f;
    [SerializeField, Min(0f)] private float attackRecovery = 0.6f;
    [SerializeField, Min(0.1f)] protected float attackHeight = 2f;
    [SerializeField, Min(0f)] private float attackPoiseDamageMultiplier = 1f;
    [SerializeField, Min(0f)] private float hitHorizontalMultiplier = 1f;
    [SerializeField, Min(0f)] private float hitLiftMultiplier = 1f;
    [SerializeField, Min(0f)] private float hitControlMultiplier = 1f;

    private bool pending;
    private float fireAt, recoverAt;
    private Rect area;
    private Vector2 attackCenter;
    private float attackAngle;
    private Vector2 AttackPoint(Vector2 local) => attackCenter + (Vector2)(Quaternion.Euler(0, 0, attackAngle) * local);
    private Vector2 source;
    private LineRenderer outline;
    private SpriteRenderer fill;
    private Material material;
    private Sprite fillSprite;

    internal Rect ComboShape(Bounds body) => BuildAttackArea(body,1f);
    internal float ComboWindup => windup;
    public override bool IsAttackWindup => pending;
    protected override bool AvoidPlatformEdges => true;
    protected abstract Rect BuildAttackArea(Bounds body, float direction);

    protected override void Awake()
    {
        base.Awake();
        Shader shader = Shader.Find("Sprites/Default");
        if (shader == null)
            shader = Shader.Find("Universal Render Pipeline/2D/Sprite-Unlit-Default");
        if (shader == null)
        {
            Debug.LogWarning("Area attack telegraph shader unavailable.", this);
            return;
        }
        var visual = new GameObject("AreaAttackTelegraph");
        visual.transform.SetParent(transform, false);
        outline = visual.AddComponent<LineRenderer>();
        material = new Material(shader);
        outline.sharedMaterial = material;
        outline.useWorldSpace = true;
        outline.loop = true;
        outline.positionCount = 4;
        outline.widthMultiplier = 0.055f;
        outline.startColor = outline.endColor = new Color(1f, 0.55f, 0.15f, 0.9f);
        var sprite = GetComponentInChildren<SpriteRenderer>();
        if (sprite != null)
        {
            outline.sortingLayerID = sprite.sortingLayerID;
            outline.sortingOrder = sprite.sortingOrder + 5;
        }
        outline.enabled = false;
        var child = new GameObject("WindupFill");
        child.transform.SetParent(visual.transform, false);
        fill = child.AddComponent<SpriteRenderer>();
        Texture2D white = Texture2D.whiteTexture;
        fillSprite = Sprite.Create(white, new Rect(0, 0, white.width, white.height),
            new Vector2(0.5f, 0.5f), white.width);
        fill.sprite = fillSprite;
        fill.sharedMaterial = material;
        fill.color = new Color(1f, 0.08f, 0.08f, 0.48f);
        fill.sortingLayerID = outline.sortingLayerID;
        fill.sortingOrder = outline.sortingOrder - 1;
        fill.enabled = false;
    }

    protected override bool InAttackEnvelope(float distance,float fraction)
    {
        if (player == null || bodyCollider == null) return false;
        Bounds body = bodyCollider.bounds;
        Rect shape = BuildAttackArea(body, 1f);
        float originalCenter = shape.center.x;
        shape.width *= fraction;
        // Armored is symmetric; keep its center. Guardian is forward-facing.
        if (Mathf.Abs(originalCenter - body.center.x) < .01f)
            shape.x = body.center.x - shape.width * .5f;
        Vector2 aim = (Vector2)player.position - (Vector2)body.center;
        if (aim.sqrMagnitude < .0001f) aim = Vector2.right;
        aim.Normalize();
        float angle = Mathf.Atan2(aim.y, aim.x) * Mathf.Rad2Deg;
        Vector2 center = (Vector2)body.center + aim * (Mathf.Max(0f, shape.center.x - body.center.x));
        foreach (Collider2D hit in Physics2D.OverlapBoxAll(center, shape.size, angle))
        {
            if (hit == null || hit.isTrigger ||
                (hit.transform != player && !hit.transform.IsChildOf(player))) continue;
            bool blocked = false;
            foreach (RaycastHit2D wall in Physics2D.LinecastAll(body.center, hit.bounds.center))
                if (IsGround(wall.collider)) { blocked = true; break; }
            if (!blocked) return true;
        }
        return false;
    }

    protected override void TryAttack()
    {
        if (pending || Time.time < nextAttackTime || player == null || bodyCollider == null)
            return;
        Bounds body = bodyCollider.bounds;
        float direction = player.position.x >= body.center.x ? 1f : -1f;
        area = BuildAttackArea(body, 1f);
        Vector2 aim = (Vector2)player.position - (Vector2)body.center;
        if (aim.sqrMagnitude < .0001f) aim = Vector2.right * direction;
        aim.Normalize();
        attackAngle = Mathf.Atan2(aim.y, aim.x) * Mathf.Rad2Deg;
        attackCenter = (Vector2)body.center + aim * (area.center.x - body.center.x);
        if (!HasPlayerInArea())
        {
            // Do not repeatedly wind up for a target on another level.
            ChasePlayer();
            return;
        }
        source = body.center;
        fireAt = StartParryWarning(windup);
        BeginWindupPoise(attackPoiseDamageMultiplier);
        pending = true;
        if (outline != null)
        {
            outline.SetPosition(0, AttackPoint(new Vector2(-area.width * .5f, -area.height * .5f)));
            outline.SetPosition(1, AttackPoint(new Vector2(area.width * .5f, -area.height * .5f)));
            outline.SetPosition(2, AttackPoint(new Vector2(area.width * .5f, area.height * .5f)));
            outline.SetPosition(3, AttackPoint(new Vector2(-area.width * .5f, area.height * .5f)));
            outline.enabled = true;
        }
        UpdateFill(0f);
    }

    private bool HasPlayerInArea() => FindPlayerTarget() != null;

    private IDamagable FindPlayerTarget()
    {
        if (player == null || bodyCollider == null) return null;
        foreach (Collider2D hit in Physics2D.OverlapBoxAll(attackCenter, area.size, attackAngle))
        {
            if (hit == null || hit.isTrigger ||
                (hit.transform != player && !hit.transform.IsChildOf(player))) continue;
            bool blocked = false;
            foreach (RaycastHit2D wall in Physics2D.LinecastAll(bodyCollider.bounds.center, hit.bounds.center))
                if (IsGround(wall.collider)) { blocked = true; break; }
            if (blocked) continue;
            IDamagable target = player.GetComponentInParent<IDamagable>();
            if (target != null && !target.IsDead) return target;
        }
        return null;
    }

    private void Update()
    {
        if (pending)
            UpdateFill(Mathf.Clamp01(1f - (fireAt - Time.time) / Mathf.Max(0.1f, windup)));
    }

    private void UpdateFill(float progress)
    {
        if (fill == null) return;
        bool visible = pending && WarningVisible;
        if (outline != null)
        {
            outline.enabled = visible;
            outline.startColor = outline.endColor = WarningColor;
        }
        Color color = WarningColor;
        color.a = .32f;
        fill.color = color;
        float height = area.height;
        fill.enabled = visible;
        if (!fill.enabled) return;
        Transform t = fill.transform;
        t.position = AttackPoint(new Vector2(0f, -area.height * .5f + height * .5f));
        t.rotation = Quaternion.Euler(0, 0, attackAngle);
        Vector3 scale = t.parent.lossyScale;
        t.localScale = new Vector3(area.width / Mathf.Max(0.0001f, Mathf.Abs(scale.x)),
            height / Mathf.Max(0.0001f, Mathf.Abs(scale.y)), 1f);
    }

    protected override bool TickPendingAttack()
    {
        if (!pending)
        {
            if (Time.time >= recoverAt) return false;
            StopMoving();
            return true;
        }
        StopMoving();
        if (Time.time < fireAt) return true;
        pending = false;
        ResetWindupPoise();
        HideWarning();
        recoverAt = Time.time + attackRecovery;
        nextAttackTime = Time.time + Mathf.Max(attackInterval, attackRecovery);
        IDamagable target = FindPlayerTarget();
        if (target != null)
            DealParryableDamage(target, EffectiveDamage, source, hitHorizontalMultiplier,
                hitLiftMultiplier, hitControlMultiplier);
        CloseParryWarning();
        return true;
    }

    protected override void CancelAttack()
    {
        CloseParryWarning();
        if (pending) nextAttackTime = Time.time + attackInterval;
        pending = false;
        recoverAt = 0f;
        ResetWindupPoise();
        HideWarning();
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
    protected virtual void OnDestroy()
    {
        if (fillSprite != null) Destroy(fillSprite);
        if (material != null) Destroy(material);
    }
}

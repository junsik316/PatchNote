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
    private Vector2 source;
    private LineRenderer outline;
    private SpriteRenderer fill;
    private Material material;
    private Sprite fillSprite;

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

    protected override void TryAttack()
    {
        if (pending || Time.time < nextAttackTime || player == null || bodyCollider == null)
            return;
        Bounds body = bodyCollider.bounds;
        float direction = player.position.x >= body.center.x ? 1f : -1f;
        area = BuildAttackArea(body, direction);
        if (!HasPlayerInArea())
        {
            // Do not repeatedly wind up for a target on another level.
            ChasePlayer();
            return;
        }
        source = body.center;
        fireAt = Time.time + Mathf.Max(0.1f, windup);
        BeginWindupPoise(attackPoiseDamageMultiplier);
        pending = true;
        if (outline != null)
        {
            outline.SetPosition(0, new Vector3(area.xMin, area.yMin, 0));
            outline.SetPosition(1, new Vector3(area.xMax, area.yMin, 0));
            outline.SetPosition(2, new Vector3(area.xMax, area.yMax, 0));
            outline.SetPosition(3, new Vector3(area.xMin, area.yMax, 0));
            outline.enabled = true;
        }
        UpdateFill(0f);
    }

    private bool HasPlayerInArea() => FindPlayerTarget() != null;

    private IDamagable FindPlayerTarget()
    {
        if (player == null || bodyCollider == null) return null;
        foreach (Collider2D hit in Physics2D.OverlapBoxAll(area.center, area.size, 0f))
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
        float height = area.height * progress;
        fill.enabled = pending && height > 0f;
        if (!fill.enabled) return;
        Transform t = fill.transform;
        t.position = new Vector3(area.center.x, area.yMin + height * 0.5f, 0f);
        t.rotation = Quaternion.identity;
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
            target.TryTakeDamage(attackDamage, source, hitHorizontalMultiplier,
                hitLiftMultiplier, hitControlMultiplier);
        return true;
    }

    protected override void CancelAttack()
    {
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

    protected virtual void OnDisable() => CancelAttack();
    protected virtual void OnDestroy()
    {
        if (fillSprite != null) Destroy(fillSprite);
        if (material != null) Destroy(material);
    }
}

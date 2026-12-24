using UnityEngine;

// Shared ground melee windup. The warning and hit query use the same locked rectangle.
public abstract class TelegraphedMeleeController : EnemyController
{
    [SerializeField, Min(0.1f)] private float windup = 0.7f;
    [SerializeField, Min(0f)] private float attackRecovery = 0.45f;
    [SerializeField, Min(0.1f)] protected float attackHeight = 1.35f;
    [SerializeField, Min(0f)] private float attackKnockbackMultiplier = 1f;
    [SerializeField, Min(0f)] private float attackLiftMultiplier = 1f;
    [SerializeField, Min(0f)] private float basicAttackPoiseDamageMultiplier = 1f;
    private bool pending;
    internal Rect ComboShape(Bounds body) => BuildAttackArea(body,1f);
    internal float ComboWindup => windup;
    public override bool IsAttackWindup => pending;
    private float fireAt, recoverAt;
    private Rect area;
    private float attackAngle;
    private Vector2 attackCenter;
    private Vector2 AttackPoint(Vector2 local) => attackCenter + (Vector2)(Quaternion.Euler(0, 0, attackAngle) * local);
    private LineRenderer outline;
    private Material material;
    private SpriteRenderer fill;
    private Sprite fillSprite;

    protected override void Awake()
    {
        base.Awake();
        Shader shader = Shader.Find("Sprites/Default");
        if (shader == null)
            shader = Shader.Find("Universal Render Pipeline/2D/Sprite-Unlit-Default");
        if (shader == null)
        {
            Debug.LogError("Chaser attack preview shader missing", this);
            return;
        }
        var visual = new GameObject("AttackTelegraph");
        visual.transform.SetParent(transform, false);
        outline = visual.AddComponent<LineRenderer>();
        material = new Material(shader);
        outline.sharedMaterial = material;
        outline.useWorldSpace = true;
        outline.loop = true;
        outline.positionCount = 4;
        outline.widthMultiplier = 0.055f;
        var sprite = GetComponentInChildren<SpriteRenderer>();
        if (sprite != null)
        {
            outline.sortingLayerID = sprite.sortingLayerID;
            outline.sortingOrder = sprite.sortingOrder + 5;
        }
        outline.enabled = false;

        var fillObject = new GameObject("AttackTelegraphFill");
        fillObject.transform.SetParent(visual.transform, false);
        fill = fillObject.AddComponent<SpriteRenderer>();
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

    protected virtual void Update()
    {
        if (pending)
            UpdateFill(Mathf.Clamp01(1f - (fireAt - Time.time) / Mathf.Max(0.01f, windup)));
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
        Vector3 parentScale = t.parent.lossyScale;
        t.localScale = new Vector3(area.width / Mathf.Max(0.0001f, Mathf.Abs(parentScale.x)),
            height / Mathf.Max(0.0001f, Mathf.Abs(parentScale.y)), 1f);
    }

    protected override bool InAttackEnvelope(float distance,float fraction)
    {
        if (player == null || bodyCollider == null) return false;
        Bounds body = bodyCollider.bounds;
        Rect shape = BuildAttackArea(body, 1f);
        shape.width *= fraction;
        Vector2 aim = (Vector2)player.position - (Vector2)body.center;
        if (aim.sqrMagnitude < .0001f) aim = Vector2.right;
        aim.Normalize();
        float angle = Mathf.Atan2(aim.y, aim.x) * Mathf.Rad2Deg;
        Vector2 center = (Vector2)body.center + aim * (Mathf.Min(body.extents.x, body.extents.y) + shape.width * .5f - .12f);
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
        if (pending || Time.time < nextAttackTime ||
            player == null || bodyCollider == null) return;
        Bounds body = bodyCollider.bounds;
        float direction = player.position.x >= body.center.x ? 1f : -1f;
        area = BuildAttackArea(body, 1f);
        Vector2 aim = (Vector2)player.position - (Vector2)body.center;
        if (aim.sqrMagnitude < .0001f) aim = Vector2.right * direction;
        aim.Normalize();
        attackAngle = Mathf.Atan2(aim.y, aim.x) * Mathf.Rad2Deg;
        attackCenter = (Vector2)body.center + aim * (Mathf.Min(body.extents.x, body.extents.y) + area.width * .5f - .12f);
        fireAt = StartParryWarning(windup);
        BeginWindupPoise(basicAttackPoiseDamageMultiplier);
        pending = true;
        if (outline != null)
        {
        outline.SetPosition(0, AttackPoint(new Vector2(-area.width * .5f, -area.height * .5f)));
        outline.SetPosition(1, AttackPoint(new Vector2(area.width * .5f, -area.height * .5f)));
        outline.SetPosition(2, AttackPoint(new Vector2(area.width * .5f, area.height * .5f)));
        outline.SetPosition(3, AttackPoint(new Vector2(-area.width * .5f, area.height * .5f)));
        outline.startColor = outline.endColor = new Color(1f, 0.55f, 0.15f, 0.85f);
        outline.widthMultiplier = 0.055f;
        outline.enabled = true;
        }
        UpdateFill(0f);
    }

    protected virtual Rect BuildAttackArea(Bounds body, float direction)
    {
        float width = Mathf.Max(0.1f, attackRange);
        float edge = body.center.x + direction * body.extents.x;
        return new Rect(direction > 0 ? edge - 0.12f : edge - width + 0.12f,
            body.center.y - attackHeight * 0.5f, width, attackHeight);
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
        if (Time.time < fireAt)
        {
            UpdateFill(Mathf.Clamp01(1f - (fireAt - Time.time) / Mathf.Max(0.01f, windup)));
            return true;
        }
        pending = false;
        ResetWindupPoise();
        if (outline != null) outline.enabled = false;
        if (fill != null) fill.enabled = false;
        recoverAt = Time.time + attackRecovery;
        nextAttackTime = Time.time + Mathf.Max(attackInterval, attackRecovery);
        PatchVfx.Play("EnemySlash",attackCenter,null,attackAngle,false,.16f, target: transform);
        foreach (Collider2D hit in Physics2D.OverlapBoxAll(attackCenter, area.size, attackAngle))
        {
            if (hit == null || hit.isTrigger || player == null ||
                (hit.transform != player && !hit.transform.IsChildOf(player))) continue;
            bool blocked = false;
            foreach (RaycastHit2D wall in Physics2D.LinecastAll(bodyCollider.bounds.center, hit.bounds.center))
                if (wall.collider != null && !wall.collider.isTrigger && wall.collider.CompareTag("Ground"))
                    { blocked = true; break; }
            if (blocked) continue;
            IDamagable target = player.GetComponentInParent<IDamagable>();
            if (target != null) { DealParryableDamage(target, EffectiveDamage, bodyCollider.bounds.center, attackKnockbackMultiplier, attackLiftMultiplier); break; }
        }
        CloseParryWarning();
        return true;
    }

    protected override void CancelAttack()
    {
        CloseParryWarning();
        if (pending) nextAttackTime = Time.time + attackInterval;
        pending = false;
        ResetWindupPoise();
        recoverAt = 0f;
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

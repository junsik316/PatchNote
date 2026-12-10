using UnityEngine;

// Chaser-only windup. A world-space rectangle is locked at start;
// the same rectangle is used for the single hit query.
public sealed class ChaserController : EnemyController
{
    public override EnemyArchetype Archetype => EnemyArchetype.Chaser;
    public override bool UsesPrefabProfile => true;
    [SerializeField, Min(0.1f)] private float windup = 0.7f;
    [SerializeField, Min(0f)] private float attackRecovery = 0.45f;
    [SerializeField, Min(0.1f)] private float attackHeight = 1.35f;
    private bool pending;
    private float fireAt, recoverAt;
    private Rect area;
    private LineRenderer outline;
    private Material material;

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
    }

    protected override void TryAttack()
    {
        if (pending || Time.time < nextAttackTime || outline == null ||
            player == null || bodyCollider == null) return;
        Bounds body = bodyCollider.bounds;
        float direction = player.position.x >= body.center.x ? 1f : -1f;
        float width = Mathf.Max(0.1f, attackRange);
        float edge = body.center.x + direction * body.extents.x;
        area = new Rect(direction > 0 ? edge - 0.12f : edge - width + 0.12f,
            body.center.y - attackHeight * 0.5f, width, attackHeight);
        fireAt = Time.time + windup;
        pending = true;
        outline.SetPosition(0, new Vector3(area.xMin, area.yMin, 0));
        outline.SetPosition(1, new Vector3(area.xMax, area.yMin, 0));
        outline.SetPosition(2, new Vector3(area.xMax, area.yMax, 0));
        outline.SetPosition(3, new Vector3(area.xMin, area.yMax, 0));
        outline.startColor = outline.endColor = new Color(1f, 0.55f, 0.15f, 0.85f);
        outline.enabled = true;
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
            float progress = Mathf.Clamp01(1f - (fireAt - Time.time) / windup);
            outline.widthMultiplier = Mathf.Lerp(0.055f, 0.13f, progress);
            return true;
        }
        pending = false;
        outline.enabled = false;
        recoverAt = Time.time + attackRecovery;
        nextAttackTime = Time.time + Mathf.Max(attackInterval, attackRecovery);
        foreach (Collider2D hit in Physics2D.OverlapBoxAll(area.center, area.size, 0f))
        {
            if (hit == null || hit.isTrigger || player == null ||
                (hit.transform != player && !hit.transform.IsChildOf(player))) continue;
            bool blocked = false;
            foreach (RaycastHit2D wall in Physics2D.LinecastAll(bodyCollider.bounds.center, hit.bounds.center))
                if (wall.collider != null && !wall.collider.isTrigger && wall.collider.CompareTag("Ground"))
                    { blocked = true; break; }
            if (blocked) continue;
            IDamagable target = player.GetComponentInParent<IDamagable>();
            if (target != null) { target.TakeDamage(attackDamage); break; }
        }
        return true;
    }

    protected override void CancelAttack()
    {
        if (pending) nextAttackTime = Time.time + attackInterval;
        pending = false;
        recoverAt = 0f;
        if (outline != null) outline.enabled = false;
    }
    private void OnDisable() => CancelAttack();
    private void OnDestroy() { if (material != null) Destroy(material); }
}

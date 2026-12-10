using UnityEngine;

// Runtime world-space bars shared by every EnemyLife; no prefab or Canvas
// references required. Positions are derived from the actual body collider.
[DisallowMultipleComponent]
[RequireComponent(typeof(EnemyLife))]
public sealed class EnemyStatusBars : MonoBehaviour
{
    [SerializeField, Min(0.1f)] private float minimumWidth = 1.2f;
    [SerializeField, Min(0.01f)] private float healthHeight = 0.13f;
    [SerializeField, Min(0.01f)] private float poiseHeight = 0.07f;
    [SerializeField, Min(0f)] private float verticalOffset = 0.20f;
    [SerializeField, Min(0f)] private float barGap = 0.05f;
    private EnemyLife life;
    private EnemyController enemy;
    private Collider2D body;
    private SpriteRenderer hpBack, hpFill, poiseBack, poiseFill;
    private Sprite barSprite;

    private void Awake()
    {
        life = GetComponent<EnemyLife>();
        enemy = GetComponent<EnemyController>();
        body = GetComponent<Collider2D>();
        SpriteRenderer main = GetComponent<SpriteRenderer>();
        if (main == null) main = GetComponentInChildren<SpriteRenderer>();
        Texture2D white = Texture2D.whiteTexture;
        barSprite = Sprite.Create(white, new Rect(0, 0, white.width, white.height),
            new Vector2(0.5f, 0.5f), white.width);
        hpBack = CreateBar("HealthBack", new Color32(30, 33, 39, 235), main, 10);
        hpFill = CreateBar("HealthFill", new Color32(226, 78, 85, 255), main, 11);
        poiseBack = CreateBar("PoiseBack", new Color32(30, 33, 39, 235), main, 10);
        poiseFill = CreateBar("PoiseFill", new Color32(235, 186, 89, 255), main, 11);
        Refresh();
    }

    private SpriteRenderer CreateBar(string label, Color tint, SpriteRenderer main, int order)
    {
        var go = new GameObject(label);
        go.transform.SetParent(transform, false);
        var renderer = go.AddComponent<SpriteRenderer>();
        renderer.sprite = barSprite;
        renderer.color = tint;
        if (main != null)
        {
            renderer.sortingLayerID = main.sortingLayerID;
            renderer.sortingOrder = main.sortingOrder + order;
        }
        else renderer.sortingOrder = order;
        return renderer;
    }

    private void LateUpdate() => Refresh();

    public void Refresh()
    {
        if (hpBack == null || life == null) return;
        bool alive = !life.IsDead;
        hpBack.enabled = alive;
        hpFill.enabled = alive;
        bool windingUp = alive && enemy != null && enemy.IsAttackPoiseActive;
        bool stunned = alive && enemy != null && enemy.IsPoiseStunned;
        bool showSecondary = windingUp || stunned;
        poiseBack.enabled = showSecondary;
        poiseFill.enabled = showSecondary;
        if (!alive) return;

        Bounds bounds = body != null ? body.bounds : new Bounds(transform.position, Vector3.one);
        float width = Mathf.Max(minimumWidth, bounds.size.x);
        float x = bounds.center.x;
        float y = bounds.max.y + verticalOffset + healthHeight * 0.5f;
        float z = transform.position.z;
        PositionBar(hpBack, x, y, z, width, healthHeight);
        SetFill(hpFill, x, y, z, width, healthHeight,
            Mathf.Clamp01(life.CurrentHealth / Mathf.Max(1f, life.MaxHealth)));
        if (!showSecondary) return;
        poiseFill.color = stunned ? new Color32(101, 183, 235, 255) :
            new Color32(235, 186, 89, 255);
        float py = y + healthHeight * 0.5f + barGap + poiseHeight * 0.5f;
        PositionBar(poiseBack, x, py, z, width, poiseHeight);
        SetFill(poiseFill, x, py, z, width, poiseHeight,
            stunned ? enemy.StunRemainingFraction : enemy.RemainingPoiseFraction);
    }

    private void SetFill(SpriteRenderer renderer, float x, float y, float z,
        float width, float height, float fraction)
    {
        float inner = Mathf.Max(0.01f, width - 0.04f);
        float filled = inner * Mathf.Clamp01(fraction);
        renderer.enabled = filled > 0.0001f;
        if (!renderer.enabled) return;
        PositionBar(renderer, x - inner * 0.5f + filled * 0.5f, y, z,
            filled, Mathf.Max(0.01f, height - 0.035f));
    }

    private void PositionBar(SpriteRenderer renderer, float x, float y, float z,
        float width, float height)
    {
        Transform t = renderer.transform;
        t.position = new Vector3(x, y, z);
        t.rotation = Quaternion.identity;
        // Keep a world-sized, left-anchored bar even when the enemy flips.
        Vector3 scale = transform.lossyScale;
        t.localScale = new Vector3(width / Mathf.Max(0.0001f, Mathf.Abs(scale.x)),
            height / Mathf.Max(0.0001f, Mathf.Abs(scale.y)), 1f);
    }

    private void OnDisable()
    {
        if (hpBack != null) hpBack.enabled = false;
        if (hpFill != null) hpFill.enabled = false;
        if (poiseBack != null) poiseBack.enabled = false;
        if (poiseFill != null) poiseFill.enabled = false;
    }

    private void OnDestroy()
    {
        foreach (SpriteRenderer renderer in new[] { hpBack, hpFill, poiseBack, poiseFill })
            if (renderer != null) Destroy(renderer.gameObject);
        if (barSprite != null) Destroy(barSprite);
    }
}

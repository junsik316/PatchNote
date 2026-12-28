using UnityEngine;

// Runtime world-space bars shared by every EnemyLife; no prefab or Canvas
// references required. Positions are derived from the actual body collider.
[DisallowMultipleComponent]
[RequireComponent(typeof(EnemyLife))]
public sealed class EnemyStatusBars : MonoBehaviour
{
    [SerializeField, Min(0.1f)] private float minimumWidth = 1.2f;
    [SerializeField, Min(0.01f)] private float healthHeight = 0.13f;
    private float PoiseHeight => healthHeight * 0.7f;
    [SerializeField, Min(0f)] private float verticalOffset = 0.20f;
    [SerializeField, Min(0f)] private float barGap = 0.02f;
    private EnemyLife life;
    private EnemyController enemy;
    private Collider2D body;
    private SpriteRenderer hpBack, hpFill, poiseBack, poiseFill;
    private Sprite barSprite, starSprite;
    private Texture2D starTexture;
    private readonly SpriteRenderer[] fragments = new SpriteRenderer[3];
    private readonly SpriteRenderer[] stars = new SpriteRenderer[3];
    private TextMesh stunText;
    private MeshRenderer stunTextRenderer;
    private Font stunFont;
    private bool ownsFont;
    private float stunStartedAt;
    private bool wasStunned;

    private SpriteRenderer diamond;
    private int readyFrame = -1, chosenFrame = -1;
    private static readonly Sprite[] executionIcons = new Sprite[3];

    internal void MarkExecutable(bool chosen)
    {
        readyFrame = Time.frameCount;
        if (chosen) chosenFrame = readyFrame;
    }

    // Point-filtered sprites, independent of UI fonts and camera projection.
    private static Sprite ExecutionIcon(int state)
    {
        if (executionIcons[state]) return executionIcons[state];
        var texture = new Texture2D(33, 33, TextureFormat.RGBA32, false)
        {
            filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp,
            hideFlags = HideFlags.HideAndDontSave
        };
        Color32 rim = state == 2 ? new Color32(255, 213, 79, 255) :
            state == 1 ? new Color32(255, 74, 68, 255) : new Color32(148, 149, 162, 225);
        Color32 ink = new Color32(22, 13, 32, 248);
        for (int y = -16; y <= 16; y++)
        for (int x = -16; x <= 16; x++)
        {
            int d = Mathf.Abs(x) + Mathf.Abs(y);
            Color32 pixel = new Color32(0, 0, 0, 0);
            if (d <= 16) pixel = d >= 15 || d <= 11 ? ink : rim;
            if (state == 2 && d <= 11)
            {
                pixel = new Color32(132, 24, 43, 255);
                int u = x - y, v = x + y;
                if (v >= -4 && v <= 9 && Mathf.Abs(u) <= Mathf.Min(2, 10 - v))
                    pixel = Color.white;
                if (v < -4 && v >= -10 && Mathf.Abs(u) <= 1) pixel = ink;
                if ((Mathf.Abs(v + 4) <= 1 && Mathf.Abs(u) <= 6) ||
                    (Mathf.Abs(v + 9) <= 1 && Mathf.Abs(u) <= 2)) pixel = rim;
            }
            texture.SetPixel(x + 16, y + 16, pixel);
        }
        texture.Apply(false, true);
        var sprite = Sprite.Create(texture, new Rect(0, 0, 33, 33), Vector2.one * .5f, 33f, 0, SpriteMeshType.FullRect);
        sprite.hideFlags = HideFlags.HideAndDontSave;
        return executionIcons[state] = sprite;
    }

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
        diamond = CreateBar("ExecutionDiamond", Color.white, main, 20);
        diamond.enabled = false;
        hpFill = CreateBar("HealthFill", new Color32(226, 78, 85, 255), main, 11);
        poiseBack = CreateBar("PoiseBack", new Color32(30, 33, 39, 235), main, 10);
        poiseFill = CreateBar("PoiseFill", new Color32(255, 219, 105, 255), main, 11);
        starSprite = CreateStarSprite();
        for (int i = 0; i < 3; i++)
        {
            fragments[i] = CreateBar("BrokenPoise" + i, new Color32(167, 177, 191, 255), main, 11);
            stars[i] = CreateBar("StunStar" + i, new Color32(255, 222, 126, 255), main, 13);
            stars[i].sprite = starSprite;
        }
        CreateStunText(main);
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

    private Sprite CreateStarSprite()
    {
        const int size = 48;
        starTexture = new Texture2D(size, size, TextureFormat.RGBA32, false);
        starTexture.filterMode = FilterMode.Bilinear;
        var pixels = new Color32[size * size];
        var vertices = new Vector2[10];
        for (int i = 0; i < 10; i++)
        {
            float angle = Mathf.PI * 0.5f + i * Mathf.PI / 5f;
            float radius = (i % 2 == 0) ? 0.46f : 0.20f;
            vertices[i] = new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * radius;
        }
        for (int y = 0; y < size; y++)
        for (int x = 0; x < size; x++)
        {
            Vector2 p = new Vector2((x + 0.5f) / size - 0.5f, (y + 0.5f) / size - 0.5f);
            bool inside = false;
            for (int i = 0, j = 9; i < 10; j = i++)
            {
                Vector2 a = vertices[i], b = vertices[j];
                if ((a.y > p.y) != (b.y > p.y) &&
                    p.x < (b.x - a.x) * (p.y - a.y) / (b.y - a.y) + a.x)
                    inside = !inside;
            }
            pixels[y * size + x] = new Color32(255, 255, 255, inside ? (byte)255 : (byte)0);
        }
        starTexture.SetPixels32(pixels);
        starTexture.Apply();
        return Sprite.Create(starTexture, new Rect(0, 0, size, size),
            new Vector2(0.5f, 0.5f), size);
    }

    private void CreateStunText(SpriteRenderer main)
    {
        var go = new GameObject("StunText");
        go.transform.SetParent(transform, false);
        stunText = go.AddComponent<TextMesh>();
        // Prefer installed Korean-capable fonts, with a readable fallback.
        stunFont = Font.CreateDynamicFontFromOSFont(
            new[] { "Malgun Gothic", "Apple SD Gothic Neo", "Noto Sans CJK KR", "Noto Sans KR" }, 48);
        ownsFont = stunFont != null;
        if (stunFont == null) stunFont = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        stunText.font = stunFont;
        stunText.text = stunFont != null && stunFont.HasCharacter('기') &&
            stunFont.HasCharacter('절') ? "기절!" : "STUN!";
        stunText.anchor = TextAnchor.MiddleCenter;
        stunText.alignment = TextAlignment.Center;
        stunText.fontSize = 48;
        stunText.characterSize = 0.065f;
        stunText.color = new Color32(255, 222, 126, 255);
        stunTextRenderer = go.GetComponent<MeshRenderer>();
        if (stunFont != null) stunTextRenderer.sharedMaterial = stunFont.material;
        stunTextRenderer.sortingLayerID = main != null ? main.sortingLayerID : 0;
        stunTextRenderer.sortingOrder = (main != null ? main.sortingOrder : 0) + 14;
        stunTextRenderer.enabled = false;
    }

    private void LateUpdate() => Refresh();

    public void Refresh()
    {
        if (hpBack == null || life == null) return;
        if (!enemy) enemy = GetComponent<EnemyController>();
        bool alive = !life.IsDead;
        hpBack.enabled = alive;
        hpFill.enabled = alive;
        bool hasPoise = alive && enemy != null;
        bool stunned = alive && enemy != null && enemy.IsPoiseStunned;
        poiseBack.enabled = hasPoise && !stunned;
        poiseFill.enabled = hasPoise && !stunned;
        if (stunned && !wasStunned) stunStartedAt = Time.time;
        wasStunned = stunned;
        foreach (var piece in fragments) piece.enabled = stunned;
        bool legacyStars = stunned && (enemy.v141 == null || !enemy.v141.emote);
        foreach (var star in stars) star.enabled = legacyStars;
        if (stunTextRenderer != null) stunTextRenderer.enabled = stunned;
        diamond.enabled = stunned && !life.LaunchPending && enemy.Archetype != EnemyArchetype.Boss &&
            (enemy.v141 == null || (!enemy.v141.Protected && !enemy.v141.elite)) && Time.timeScale > 0f;
        if (!alive) return;

        Bounds bounds = body != null ? body.bounds : new Bounds(transform.position, Vector3.one);
        float width = Mathf.Max(minimumWidth, bounds.size.x);
        float x = bounds.center.x;
        float ph = PoiseHeight;
        float py = bounds.max.y + verticalOffset + ph * 0.5f;
        float y = py + ph * 0.5f + barGap + healthHeight * 0.5f;
        float z = transform.position.z;
        if (diamond.enabled)
        {
            int state = chosenFrame == Time.frameCount ? 2 : readyFrame == Time.frameCount ? 1 : 0;
            diamond.sprite = ExecutionIcon(state);
            diamond.sortingOrder = hpBack.sortingOrder + (state == 2 ? 14 : 10);
            float size = state == 2 ? .94f + .04f * Mathf.Sin(Time.time * 9f) : state == 1 ? .72f : .59f;
            PositionBar(diamond, x, y + healthHeight * .5f + 1.25f, z, size, size);
            diamond.flipX = transform.lossyScale.x < 0f;
        }
        PositionBar(hpBack, x, y, z, width, healthHeight);
        SetFill(hpFill, x, y, z, width, healthHeight,
            Mathf.Clamp01(life.CurrentHealth / Mathf.Max(1f, life.MaxHealth)));
        if (!stunned)
        {
            PositionBar(poiseBack, x, py, z, width, ph);
            if (hasPoise) SetFill(poiseFill, x, py, z, width, ph, enemy.RemainingPoiseFraction);
            return;
        }

        float elapsed = Mathf.Max(0f, Time.time - stunStartedAt);
        float burst = 1f - Mathf.Exp(-elapsed * 18f);
        for (int i = 0; i < 3; i++)
        {
            float side = i - 1;
            float pieceWidth = width / 3f - 0.035f;
            PositionBar(fragments[i], x + side * (width / 3f + 0.035f * burst),
                py - Mathf.Abs(side) * 0.035f * burst, z, pieceWidth, ph);
            fragments[i].transform.rotation = Quaternion.Euler(0f, 0f, side * 16f * burst);
            float angle = elapsed * 6f + i * Mathf.PI * 2f / 3f;
            float orbitX = Mathf.Cos(angle) * width * 0.36f;
            float orbitY = Mathf.Sin(angle) * 0.09f;
            float size = Mathf.Lerp(0.16f, 0.24f, (Mathf.Sin(angle) + 1f) * 0.5f);
            PositionBar(stars[i], x + orbitX, y + healthHeight * 0.5f + 0.20f + orbitY, z, size, size);
        }
        if (stunText != null)
        {
            Transform t = stunText.transform;
            t.position = new Vector3(x, y + healthHeight * 0.5f + 0.43f + 0.07f * burst, z);
            t.rotation = Quaternion.identity;
            Vector3 scale = transform.lossyScale;
            t.localScale = new Vector3(1f / (Mathf.Abs(scale.x) < 0.0001f ? 1f : scale.x),
                1f / (Mathf.Abs(scale.y) < 0.0001f ? 1f : scale.y), 1f);
        }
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
        foreach (var piece in fragments) if (piece != null) piece.enabled = false;
        foreach (var star in stars) if (star != null) star.enabled = false;
        if (stunTextRenderer != null) stunTextRenderer.enabled = false;
        if (diamond) diamond.enabled = false;
        readyFrame = chosenFrame = -1;
        wasStunned = false;
    }

    private void OnDestroy()
    {
        foreach (SpriteRenderer renderer in new[] { hpBack, hpFill, poiseBack, poiseFill, diamond })
            if (renderer != null) Destroy(renderer.gameObject);
        foreach (var piece in fragments) if (piece != null) Destroy(piece.gameObject);
        foreach (var star in stars) if (star != null) Destroy(star.gameObject);
        if (stunText != null) Destroy(stunText.gameObject);
        if (ownsFont && stunFont != null) Destroy(stunFont);
        if (starSprite != null) Destroy(starSprite);
        if (starTexture != null) Destroy(starTexture);
        if (barSprite != null) Destroy(barSprite);
    }
}

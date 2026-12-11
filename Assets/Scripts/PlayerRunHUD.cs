using UnityEngine;
using UnityEngine.UI;
using UnityEngine.InputSystem;

// Runtime screen-space HUD; no scene or prefab edits required.
[DisallowMultipleComponent]
public sealed class PlayerRunHUD : MonoBehaviour
{
    private GameObject root, gameOverPanel;
    private RectTransform hpFill;
    private Text hpText, stageText;
    private Font font;
    private Playercontroller boundPlayer;
    private IDamagable health;

    private void Awake()
    {
        font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        root = new GameObject("PlayerRunHUD", typeof(RectTransform), typeof(Canvas),
            typeof(CanvasScaler), typeof(GraphicRaycaster));
        Canvas canvas = root.GetComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = 500;
        CanvasScaler scaler = root.GetComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920, 1080);
        scaler.matchWidthOrHeight = 0.5f;

        RectTransform box = ImageRect("Health", root.transform, new Color32(23,27,35,240), false);
        Place(box, new Vector2(0,1), new Vector2(0,1), new Vector2(28,-28), new Vector2(328,86));
        hpText = Label("HPText", box, "HP -- / --", 25, TextAnchor.MiddleLeft);
        Place(hpText.rectTransform, new Vector2(0,1), new Vector2(0,1), new Vector2(12,-5), new Vector2(304,35));
        RectTransform track = ImageRect("HealthTrack", box, new Color32(55,61,72,255), false);
        Place(track, new Vector2(0,1), new Vector2(0,1), new Vector2(12,-44), new Vector2(304,24));
        hpFill = ImageRect("HealthFill", track, new Color32(226,78,85,255), false);
        Stretch(hpFill);
        stageText = Label("Stage", root.transform, "STAGE 1", 24, TextAnchor.MiddleLeft);
        Place(stageText.rectTransform, new Vector2(0,1), new Vector2(0,1), new Vector2(28,-120), new Vector2(328,36));

        RectTransform veil = ImageRect("GameOver", root.transform, new Color32(10,13,20,220), true);
        Stretch(veil);
        gameOverPanel = veil.gameObject;
        RectTransform panel = ImageRect("Panel", veil, new Color32(30,35,45,255), true);
        Place(panel, new Vector2(.5f,.5f), new Vector2(.5f,.5f), Vector2.zero, new Vector2(480,280));
        Text title = Label("Title", panel, "GAME OVER", 52, TextAnchor.MiddleCenter);
        Place(title.rectTransform, new Vector2(.5f,1), new Vector2(.5f,1), new Vector2(0,-27), new Vector2(440,76));
        Text subtitle = Label("Hint", panel, "Start a new run", 25, TextAnchor.MiddleCenter);
        Place(subtitle.rectTransform, new Vector2(.5f,1), new Vector2(.5f,1), new Vector2(0,-104), new Vector2(440,42));
        RectTransform buttonRect = ImageRect("Retry", panel, new Color32(76,112,154,255), true);
        Place(buttonRect, new Vector2(.5f,0), new Vector2(.5f,0), new Vector2(0,48), new Vector2(254,62));
        Button retry = buttonRect.gameObject.AddComponent<Button>();
        retry.targetGraphic = buttonRect.GetComponent<Image>();
        retry.onClick.AddListener(Retry);
        Stretch(Label("RetryText", buttonRect, "RETRY [R]", 28, TextAnchor.MiddleCenter).rectTransform);
        gameOverPanel.SetActive(false);
    }

    private static RectTransform ImageRect(string name, Transform parent, Color color, bool raycast)
    {
        var go = new GameObject(name, typeof(RectTransform), typeof(Image));
        go.transform.SetParent(parent, false);
        Image image = go.GetComponent<Image>();
        image.color = color;
        image.raycastTarget = raycast;
        return go.GetComponent<RectTransform>();
    }

    private Text Label(string name, Transform parent, string value, int size, TextAnchor align)
    {
        var go = new GameObject(name, typeof(RectTransform), typeof(Text));
        go.transform.SetParent(parent, false);
        Text label = go.GetComponent<Text>();
        label.font = font;
        label.fontSize = size;
        label.text = value;
        label.color = Color.white;
        label.alignment = align;
        label.raycastTarget = false;
        return label;
    }

    private static void Stretch(RectTransform rect)
    {
        rect.anchorMin = Vector2.zero;
        rect.anchorMax = Vector2.one;
        rect.offsetMin = rect.offsetMax = Vector2.zero;
    }

    private static void Place(RectTransform rect, Vector2 anchor, Vector2 pivot,
        Vector2 position, Vector2 size)
    {
        rect.anchorMin = rect.anchorMax = anchor;
        rect.pivot = pivot;
        rect.anchoredPosition = position;
        rect.sizeDelta = size;
    }

    private void Update()
    {
        GameManager gm = GameManager.Instance;
        Playercontroller current = gm != null ? gm.Player : null;
        if (boundPlayer != current || (health == null && current != null))
        {
            boundPlayer = current;
            health = current != null ? current.GetComponentInChildren<IDamagable>() : null;
        }
        if (health != null)
        {
            hpFill.anchorMax = new Vector2(Mathf.Clamp01(health.CurrentHealth / health.MaxHealth), 1f);
            hpText.text = $"HP  {Mathf.CeilToInt(health.CurrentHealth)} / {Mathf.CeilToInt(health.MaxHealth)}";
        }
        else
        {
            hpFill.anchorMax = new Vector2(0f, 1f);
            hpText.text = "HP  -- / --";
        }
        stageText.text = gm != null && gm.mapManager != null ? $"STAGE {gm.mapManager.stageNumber}" : "STAGE --";
        bool over = gm != null && gm.IsGameOver;
        if (gameOverPanel.activeSelf != over) gameOverPanel.SetActive(over);
        if (over && Keyboard.current != null && Keyboard.current.rKey.wasPressedThisFrame)
            Retry();
    }

    private void Retry()
    {
        if (GameManager.Instance != null) GameManager.Instance.RestartRun();
    }

    private void OnEnable() { if (root != null) root.SetActive(true); }
    private void OnDisable() { if (root != null) root.SetActive(false); }
    private void OnDestroy() { if (root != null) Destroy(root); }
}

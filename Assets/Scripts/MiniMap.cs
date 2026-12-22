using UnityEngine;

public class MiniMap : MonoBehaviour
{
    [Header("미니맵 UI")]
    public RectTransform mapContent;

    [Header("미니맵 카메라")]
    public Camera miniMapCamera;
    public float miniCameraSize = 5f;
    [Range(1f, 2f)] public float mapPadding = 1.15f;

    [Header("플레이어 UI 갱신")]
    public RectTransform playerNodeUI;
    public MapManager mapManager;
    public MapMaker mapMaker;

    [Header("전체 지도 확대/축소")]
    [SerializeField, Min(0.01f)] private float zoomSensitivity = 1f;
    private const float MinZoomSize = 3f;
    private const float DefaultMaxZoomSize = 90f;
    private float minZoomSize = MinZoomSize;
    private float maxZoomSize = DefaultMaxZoomSize;
    private bool isFullMapOpen;

    private SpriteRenderer paper;
    private Sprite paperSprite;
    private Texture2D paperTexture;

    private void CreatePaper()
    {
        // Render behind the graph in the same camera, independent of pan and zoom.
        const int size = 256;
        var pixels = new Color32[size * size];
        var random = new System.Random(315);
        for (int y = 0; y < size; y++)
        for (int x = 0; x < size; x++)
        {
            int dx = Mathf.Min(x, size - 1 - x);
            int dy = Mathf.Min(y, size - 1 - y);
            int edge = Mathf.Min(dx, dy);
            float grain = (Mathf.PerlinNoise(x * .046f, y * .046f) - .5f) * .16f
                + random.Next(-3, 4) * .007f;
            Color tone = Color.Lerp(new Color32(244, 231, 199, 255),
                new Color32(189, 146, 92, 255), .1f + grain + .65f * Mathf.Exp(-edge / 9f));
            if (edge < 2 || edge == 6 || (dx <= 13 && dy <= 13 && dx + dy == 17))
                tone = new Color32(106, 75, 48, 255);
            else if (edge == 2 || edge == 5) tone = new Color32(248, 221, 162, 255);
            pixels[x + y * size] = tone;
        }
        paperTexture = new Texture2D(size, size, TextureFormat.RGBA32, false)
            { name = "Map parchment", wrapMode = TextureWrapMode.Clamp };
        paperTexture.SetPixels32(pixels);
        paperTexture.Apply(false, true);
        paperSprite = Sprite.Create(paperTexture, new Rect(0, 0, size, size),
            Vector2.one * .5f, size, 0, SpriteMeshType.FullRect);
        var sheet = new GameObject("Map parchment");
        sheet.layer = mapContent ? mapContent.gameObject.layer :
            playerNodeUI ? playerNodeUI.gameObject.layer : gameObject.layer;
        sheet.transform.SetParent(miniMapCamera.transform, false);
        paper = sheet.AddComponent<SpriteRenderer>();
        paper.sprite = paperSprite;
        paper.sortingOrder = -32000;
        FitPaper();
    }

    private void FitPaper()
    {
        if (!paper || !miniMapCamera) return;
        float depth = Mathf.Lerp(miniMapCamera.nearClipPlane, miniMapCamera.farClipPlane, .98f);
        float height = 2f * miniMapCamera.orthographicSize;
        paper.transform.localPosition = Vector3.forward * depth;
        Vector3 scale = miniMapCamera.transform.lossyScale;
        paper.transform.localScale = new Vector3(height * miniMapCamera.aspect / Mathf.Abs(scale.x),
            height / Mathf.Abs(scale.y), 1f);
    }

    private void OnDestroy()
    {
        if (paper) Destroy(paper.gameObject);
        if (paperSprite) Destroy(paperSprite);
        if (paperTexture) Destroy(paperTexture);
    }

    private void Start()
    {
        if (miniMapCamera == null) return;
        CreatePaper();
        // The old 100x100 sprite was drawn over the room icon. Keep it as a
        // small player marker above the new two-line text instead.
        if (playerNodeUI != null && playerNodeUI.childCount > 0 &&
            playerNodeUI.GetChild(0) is RectTransform marker)
        {
            marker.sizeDelta = new Vector2(24f, 24f);
            marker.anchoredPosition = new Vector2(0f, 63f);
        }
        ExitFullMapMode();
    }

    private void LateUpdate()
    {
        UpdatePlayerNodeUI();
        if (!isFullMapOpen) FollowPlayer();
        FitPaper();
    }

    private void UpdatePlayerNodeUI()
    {
        if (mapManager == null || mapManager.currentNode == null ||
            mapMaker == null || playerNodeUI == null) return;
        RectTransform currentRoomUI = mapMaker.GetNodeUI(mapManager.currentNode);
        if (currentRoomUI != null) playerNodeUI.position = currentRoomUI.position;
    }

    private void FollowPlayer()
    {
        if (playerNodeUI == null || miniMapCamera == null) return;
        Vector3 local = miniMapCamera.transform.InverseTransformPoint(playerNodeUI.position);
        PanCamera(new Vector2(local.x, local.y));
    }

    public void EnterFullMapMode()
    {
        isFullMapOpen = true;
        if (mapMaker != null) mapMaker.SetFullMapMode(true);
        UpdatePlayerNodeUI();
        FitFullMap();
    }

    public void ExitFullMapMode()
    {
        isFullMapOpen = false;
        if (mapMaker != null) mapMaker.SetFullMapMode(false);
        if (miniMapCamera != null) miniMapCamera.orthographicSize = miniCameraSize;
        UpdatePlayerNodeUI();
        FollowPlayer();
    }

    public void FitFullMap()
    {
        CenterOnMap();
        SetFullMapCameraSize();
    }

    private bool TryGetBounds(out Vector2 min, out Vector2 max)
    {
        min = max = Vector2.zero;
        if (miniMapCamera == null) return false;
        if (mapMaker != null && mapMaker.TryGetMapBounds(miniMapCamera, out min, out max))
        {
            if (playerNodeUI != null && playerNodeUI.childCount > 0 &&
                playerNodeUI.GetChild(0) is RectTransform marker && marker.gameObject.activeInHierarchy)
            {
                var markerCorners = new Vector3[4];
                marker.GetWorldCorners(markerCorners);
                foreach (Vector3 corner in markerCorners)
                {
                    Vector3 local = miniMapCamera.transform.InverseTransformPoint(corner);
                    min = Vector2.Min(min, new Vector2(local.x, local.y));
                    max = Vector2.Max(max, new Vector2(local.x, local.y));
                }
            }
            return true;
        }
        if (mapContent == null) return false;
        var corners = new Vector3[4];
        mapContent.GetWorldCorners(corners);
        min = new Vector2(float.PositiveInfinity, float.PositiveInfinity);
        max = new Vector2(float.NegativeInfinity, float.NegativeInfinity);
        foreach (Vector3 corner in corners)
        {
            Vector3 local = miniMapCamera.transform.InverseTransformPoint(corner);
            min = Vector2.Min(min, new Vector2(local.x, local.y));
            max = Vector2.Max(max, new Vector2(local.x, local.y));
        }
        return true;
    }

    public void CenterOnMap()
    {
        if (TryGetBounds(out Vector2 min, out Vector2 max))
            PanCamera((min + max) * 0.5f);
    }

    public static float CalculateFitSize(Vector2 boundsSize, float aspect, float padding)
    {
        return Mathf.Max(0.01f, Mathf.Max(boundsSize.y * 0.5f,
            boundsSize.x / (2f * Mathf.Max(0.01f, aspect))) * Mathf.Clamp(padding, 1f, 2f));
    }

    public void SetFullMapCameraSize()
    {
        if (!TryGetBounds(out Vector2 min, out Vector2 max)) return;
        float fittedSize = CalculateFitSize(max - min, miniMapCamera.aspect, mapPadding);
        // No fixed 90-unit clamp can crop a wide/large generated map.
        minZoomSize = Mathf.Min(MinZoomSize, fittedSize);
        maxZoomSize = Mathf.Max(DefaultMaxZoomSize, fittedSize * 2f);
        miniMapCamera.orthographicSize = fittedSize;
    }

    public void ZoomCamera(float amount)
    {
        if (!isFullMapOpen || miniMapCamera == null) return;
        miniMapCamera.orthographicSize = Mathf.Clamp(
            miniMapCamera.orthographicSize * Mathf.Exp(-amount * zoomSensitivity * 0.18f),
            minZoomSize, maxZoomSize);
    }

    public void MoveCameraByUIDelta(Vector2 delta, Vector2 displaySize)
    {
        if (!isFullMapOpen || miniMapCamera == null || displaySize.x <= 0f || displaySize.y <= 0f)
            return;
        float height = miniMapCamera.orthographicSize * 2f;
        PanCamera(new Vector2(-delta.x * height * miniMapCamera.aspect / displaySize.x,
            -delta.y * height / displaySize.y));
    }

    private void PanCamera(Vector2 offset)
    {
        miniMapCamera.transform.position += miniMapCamera.transform.right * offset.x +
            miniMapCamera.transform.up * offset.y;
    }
}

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

    private void Start()
    {
        if (miniMapCamera == null) return;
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

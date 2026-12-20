using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using UnityEngine.InputSystem;

public class MiniMapDrag : MonoBehaviour,
    IPointerDownHandler, IDragHandler, IPointerClickHandler
{
    [Header("지도 연결")]
    public MiniMap miniMap;

    [Header("지도 UI")]
    public RectTransform miniMapPanel;
    public RawImage mapDisplay;
    public RectTransform gameCanvas;

    [Header("버튼")]
    public Button expandButton;
    public Button closeButton;

    [Header("RenderTexture")]
    public RenderTexture mapRenderTexture;

    [Header("해상도")]
    public Vector2Int miniResolution = new Vector2Int(512, 512);
    public Vector2Int fullResolution = new Vector2Int(1920, 1080);

    [Header("지도 드래그")]
    private Vector2 previousPointerPosition;
    private bool dragged;
    private readonly Vector3[] displayCorners = new Vector3[4];
    private float lastDisplayAspect = -1f;

    // Hover is detected on the visible RenderTexture rather than on
    // NodeUI, which belongs to the off-screen MapCanvas.
    private MapTree.Node hoveredNode;
    private bool isFullMapOpen = false;

    [Header("확대 설정")]
    public float zoomSpeed = 10f;

    private float previousTimeScale;

    // MiniMapPanel 원래 상태
    private Vector2 panelOriginalSize;
    private Vector2 panelOriginalPosition;
    private Vector2 panelOriginalAnchorMin;
    private Vector2 panelOriginalAnchorMax;
    private Vector2 panelOriginalOffsetMin;
    private Vector2 panelOriginalOffsetMax;
    private Vector2 panelOriginalPivot;

    // RawImage 원래 상태
    private Vector2 originalSize;
    private Vector2 originalPosition;
    private Vector2 originalAnchorMin;
    private Vector2 originalAnchorMax;
    private Vector2 originalOffsetMin;
    private Vector2 originalOffsetMax;
    private Vector3 originalScale;

    private void Start()
    {
        // MiniMapPanel 원래 상태 저장
        panelOriginalSize = miniMapPanel.sizeDelta;
        panelOriginalPosition = miniMapPanel.anchoredPosition;
        panelOriginalAnchorMin = miniMapPanel.anchorMin;
        panelOriginalAnchorMax = miniMapPanel.anchorMax;
        panelOriginalOffsetMin = miniMapPanel.offsetMin;
        panelOriginalOffsetMax = miniMapPanel.offsetMax;
        panelOriginalPivot = miniMapPanel.pivot;

        // RawImage 원래 상태 저장
        RectTransform rect = mapDisplay.rectTransform;

        originalSize = rect.sizeDelta;
        originalPosition = rect.anchoredPosition;
        originalAnchorMin = rect.anchorMin;
        originalAnchorMax = rect.anchorMax;
        originalOffsetMin = rect.offsetMin;
        originalOffsetMax = rect.offsetMax;
        originalScale = rect.localScale;

        expandButton.onClick.AddListener(OpenFullMap);
        closeButton.onClick.AddListener(CloseFullMap);
        Canvas.ForceUpdateCanvases();
        SynchronizeDisplayAspect();
    }

    private void Update()
    {
        if (SynchronizeDisplayAspect() && isFullMapOpen)
            miniMap.FitFullMap();
        if (!isFullMapOpen)
            return;

        if (Mouse.current == null)
        {
            ClearHoveredNode();
            return;
        }

        float scroll = Mouse.current.scroll.ReadValue().y;
        

        if (scroll != 0)
        {
            // Desktop wheels often report +/-120; touchpads can report small deltas.
            float steps = Mathf.Abs(scroll) >= 120f ? scroll / 120f : Mathf.Clamp(scroll, -4f, 4f);
            miniMap.ZoomCamera(steps * zoomSpeed * 0.1f);
        }
        UpdateHoveredNode(Mouse.current.position.ReadValue());
    }

    // 전체 맵 열기
    public void OpenFullMap()
    {
        if (isFullMapOpen)
            return;

        isFullMapOpen = true;

        previousTimeScale = Time.timeScale;
        Time.timeScale = 0f;

        // MiniMapPanel 확장
        miniMapPanel.anchorMin = Vector2.zero;
        miniMapPanel.anchorMax = Vector2.one;
        miniMapPanel.pivot = new Vector2(0.5f, 0.5f);
        miniMapPanel.offsetMin = Vector2.zero;
        miniMapPanel.offsetMax = Vector2.zero;

        // RawImage 확장
        RectTransform rect = mapDisplay.rectTransform;

        rect.anchorMin = Vector2.zero;
        rect.anchorMax = Vector2.one;
        rect.offsetMin = Vector2.zero;
        rect.offsetMax = Vector2.zero;
        rect.localScale = Vector3.one;
        Canvas.ForceUpdateCanvases();
        SynchronizeDisplayAspect();

        // 카메라 전체 지도 모드 진입
        miniMap.EnterFullMapMode();
        ClearHoveredNode();

        closeButton.gameObject.SetActive(true);
        expandButton.gameObject.SetActive(false);
    }

    // 전체 맵 닫기
    public void CloseFullMap()
    {
        if (!isFullMapOpen)
            return;

        isFullMapOpen = false;
        ClearHoveredNode();

        // MiniMapPanel 복구
        miniMapPanel.anchorMin = panelOriginalAnchorMin;
        miniMapPanel.anchorMax = panelOriginalAnchorMax;
        miniMapPanel.pivot = panelOriginalPivot;
        miniMapPanel.sizeDelta = panelOriginalSize;
        miniMapPanel.anchoredPosition = panelOriginalPosition;
        miniMapPanel.offsetMin = panelOriginalOffsetMin;
        miniMapPanel.offsetMax = panelOriginalOffsetMax;

        // RawImage 복구
        RectTransform rect = mapDisplay.rectTransform;

        rect.anchorMin = originalAnchorMin;
        rect.anchorMax = originalAnchorMax;
        rect.sizeDelta = originalSize;
        rect.anchoredPosition = originalPosition;
        rect.offsetMin = originalOffsetMin;
        rect.offsetMax = originalOffsetMax;
        rect.localScale = originalScale;
        Canvas.ForceUpdateCanvases();
        SynchronizeDisplayAspect();

        // 카메라 미니맵 모드 복귀
        miniMap.ExitFullMapMode();

        Time.timeScale = previousTimeScale;

        closeButton.gameObject.SetActive(false);
        expandButton.gameObject.SetActive(true);
    }

    private Camera DisplayCamera()
    {
        Canvas rootCanvas = mapDisplay != null ? mapDisplay.canvas : null;
        if (rootCanvas != null) rootCanvas = rootCanvas.rootCanvas;
        return rootCanvas != null && rootCanvas.renderMode != RenderMode.ScreenSpaceOverlay
            ? rootCanvas.worldCamera : null;
    }

    private bool TryGetViewport(Vector2 screenPoint, out Vector2 viewport)
    {
        viewport = Vector2.zero;
        if (mapDisplay == null) return false;
        RectTransform rect = mapDisplay.rectTransform;
        if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(
            rect, screenPoint, DisplayCamera(), out Vector2 localPoint))
            return false;
        Rect bounds = rect.rect;
        if (bounds.width <= 0f || bounds.height <= 0f || !bounds.Contains(localPoint))
            return false;
        Vector2 normalized = Rect.PointToNormalized(bounds, localPoint);
        Rect uv = mapDisplay.uvRect;
        viewport = new Vector2(uv.x + normalized.x * uv.width,
            uv.y + normalized.y * uv.height);
        return true;
    }

    private MapTree.Node NodeAt(Vector2 screenPoint)
    {
        if (miniMap == null || miniMap.mapMaker == null || miniMap.miniMapCamera == null ||
            !TryGetViewport(screenPoint, out Vector2 viewport)) return null;
        return miniMap.mapMaker.GetNodeAtViewportPoint(miniMap.miniMapCamera, viewport);
    }

    private void UpdateHoveredNode(Vector2 screenPoint)
    {
        MapTree.Node target = NodeAt(screenPoint);
        if (target == hoveredNode) return;
        hoveredNode = target;
        if (miniMap != null && miniMap.mapMaker != null)
            miniMap.mapMaker.SetHoveredNode(target);
    }

    // Click selects the *actual* node at pointer-up. Drag never selects.
    // Right click on the map clears the plan without closing the full map.
    public void OnPointerClick(PointerEventData eventData)
    {
        if (!isFullMapOpen || miniMap == null || miniMap.mapManager == null) return;
        if (eventData.button == PointerEventData.InputButton.Right)
        {
            if (TryGetViewport(eventData.position, out _))
                miniMap.mapManager.ClearReservedRoute();
            return;
        }
        if (eventData.button != PointerEventData.InputButton.Left || dragged) return;
        MapTree.Node node = NodeAt(eventData.position);
        if (node != null) miniMap.mapManager.TryReserveMapNode(node);
    }

    private void ClearHoveredNode()
    {
        hoveredNode = null;
        if (miniMap != null && miniMap.mapMaker != null)
            miniMap.mapMaker.SetHoveredNode(null);
    }

    // Keep the RenderTexture aspect equal to the displayed pixel aspect;
    // room shape controls camera fitting, never image stretching.
    public static Vector2Int CalculateRenderResolution(Vector2Int cap, float aspect)
    {
        aspect = Mathf.Max(0.01f, aspect);
        int maxWidth = Mathf.Max(1, cap.x);
        int maxHeight = Mathf.Max(1, cap.y);
        int width = Mathf.Clamp(Mathf.RoundToInt(Mathf.Min(maxWidth, maxHeight * aspect)), 1, maxWidth);
        int height = Mathf.Clamp(Mathf.RoundToInt(width / aspect), 1, maxHeight);
        return new Vector2Int(width, height);
    }

    private bool SynchronizeDisplayAspect()
    {
        if (mapDisplay == null || mapRenderTexture == null ||
            miniMap == null || miniMap.miniMapCamera == null) return false;
        mapDisplay.rectTransform.GetWorldCorners(displayCorners);
        Camera uiCamera = DisplayCamera();
        Vector2 bottomLeft = RectTransformUtility.WorldToScreenPoint(uiCamera, displayCorners[0]);
        Vector2 topLeft = RectTransformUtility.WorldToScreenPoint(uiCamera, displayCorners[1]);
        Vector2 bottomRight = RectTransformUtility.WorldToScreenPoint(uiCamera, displayCorners[3]);
        float width = Vector2.Distance(bottomLeft, bottomRight);
        float height = Vector2.Distance(bottomLeft, topLeft);
        if (width < 1f || height < 1f) return false;
        float aspect = width / height;
        Vector2Int size = CalculateRenderResolution(isFullMapOpen ? fullResolution : miniResolution, aspect);
        bool changed = Mathf.Abs(aspect - lastDisplayAspect) > 0.001f;
        if (mapRenderTexture.width != size.x || mapRenderTexture.height != size.y ||
            !mapRenderTexture.IsCreated())
        {
            mapRenderTexture.Release();
            mapRenderTexture.width = size.x;
            mapRenderTexture.height = size.y;
            mapRenderTexture.Create();
            changed = true;
        }
        // Explicit camera aspect also handles small RT rounding errors.
        miniMap.miniMapCamera.aspect = aspect;
        if (changed) lastDisplayAspect = aspect;
        return changed;
    }

    // 마우스 클릭 시작 위치 저장
    public void OnPointerDown(PointerEventData eventData)
    {
        if (!isFullMapOpen || eventData.button != PointerEventData.InputButton.Left)
            return;
        dragged = false;

        RectTransform rect = mapDisplay.rectTransform;

        RectTransformUtility.ScreenPointToLocalPointInRectangle(
            rect,
            eventData.position,
            eventData.pressEventCamera,
            out previousPointerPosition
        );
    }

    // 마우스 드래그
    public void OnDrag(PointerEventData eventData)
    {
        if (!isFullMapOpen || eventData.button != PointerEventData.InputButton.Left)
            return;
        dragged = true;

        RectTransform rect = mapDisplay.rectTransform;

        if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(
            rect,
            eventData.position,
            eventData.pressEventCamera,
            out Vector2 currentPointerPosition))
            return;

        Vector2 delta = currentPointerPosition - previousPointerPosition;

        // MiniMap에 카메라 이동 요청
        miniMap.MoveCameraByUIDelta(delta, rect.rect.size);

        previousPointerPosition = currentPointerPosition;
    }
}
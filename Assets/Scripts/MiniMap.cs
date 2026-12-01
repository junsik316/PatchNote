using Unity.VisualScripting;
using UnityEngine;

public class MiniMap : MonoBehaviour
{
    [Header("吏")]
    public RectTransform mapContent;

    [Header("移대")]
    public Camera miniMapCamera;
    public float miniCameraSize = 5f;
    public float mapPadding = 1.1f;

    [Header("�댁 ")]
    public RectTransform playerNodeUI;
    public MapManager mapManager;
    public MapMaker mapMaker;

    [Header("전체 지도 확대/축소")]
    [SerializeField, Min(0.01f)]
    private float zoomSensitivity = 1f;

    private const float MinZoomSize = 3f;
    private const float MaxZoomSize = 90f;

    private const float ZoomLevelLimit = 10f;

    private float zoomLevel = 0f;

    private bool isFullMapOpen = false;

    private void Start()
    {
        miniMapCamera.orthographicSize = miniCameraSize;
        EnterFullMapMode();
        ExitFullMapMode();
        miniMapCamera.gameObject.SetActive(false);
        miniMapCamera.gameObject.SetActive(true);
    }

    private void LateUpdate()
    {
        if (isFullMapOpen)
            return;

        UpdatePlayerNodeUI();
        FollowPlayer();
    }

    //  諛⑹ 留寃 �댁  대
    private void UpdatePlayerNodeUI()
    {
        if (mapManager.currentNode == null)
            return;

        RectTransform currentRoomUI =
            mapMaker.GetNodeUI(mapManager.currentNode);

        if (currentRoomUI == null)
            return;

        playerNodeUI.position = currentRoomUI.position;
    }

    // �댁 移 異�
    private void FollowPlayer()
    {
        if (playerNodeUI == null)
            return;

        Vector3 targetPosition = playerNodeUI.position;

        miniMapCamera.transform.position = new Vector3(
            targetPosition.x,
            targetPosition.y,
            miniMapCamera.transform.position.z
        );
    }

    // �泥 留 紐⑤ 吏
    public void EnterFullMapMode()
    {
        isFullMapOpen = true;

        CenterOnMap();
        SetFullMapCameraSize();
    }

    // �泥 留 紐⑤ 醫猷
    public void ExitFullMapMode()
    {
        isFullMapOpen = false;

        miniMapCamera.orthographicSize = miniCameraSize;

        UpdatePlayerNodeUI();
        FollowPlayer();
    }

    // 留듭 以ъ쇰 移대 대
    public void CenterOnMap()
    {
        Vector3[] corners = new Vector3[4];
        mapContent.GetWorldCorners(corners);

        Vector3 center = (corners[0] + corners[2]) / 2f;

        miniMapCamera.transform.position = new Vector3(
            center.x,
            center.y,
            miniMapCamera.transform.position.z
        );
    }

    // �泥 吏媛 移대쇱 ㅼ댁ㅻ濡  ш린 怨
    public void SetFullMapCameraSize()
    {
        Vector3[] corners = new Vector3[4];
        mapContent.GetWorldCorners(corners);

        float width = Vector3.Distance(corners[0], corners[3]);
        float height = Vector3.Distance(corners[0], corners[1]);

        float aspect = miniMapCamera.aspect;

        float sizeByHeight = height / 2f;
        float sizeByWidth = width / (2f * aspect);

        float fittedSize =
            Mathf.Max(sizeByHeight, sizeByWidth) * mapPadding;

        // 점근선에 너무 가까우면 스크롤 반응이 둔해지므로
        // 초기 크기만 범위 안쪽으로 제한한다.
        float initialSize = Mathf.Clamp(
            fittedSize,
            MinZoomSize + 0.5f,
            MaxZoomSize - 0.5f
        );

        // 로지스틱 함수의 역함수로 초기 zoomLevel 계산
        float t = (initialSize - MinZoomSize) /
                  (MaxZoomSize - MinZoomSize);

        zoomLevel = Mathf.Log((1f - t) / t);

        ApplyFullMapZoom();
    }

    // 마우스 스크롤에 따라 줌 좌표만 변경
    public void ZoomCamera(float amount)
    {
        if (!isFullMapOpen)
            return;

        zoomLevel = Mathf.Clamp(
            zoomLevel + amount * zoomSensitivity,
            -ZoomLevelLimit,
            ZoomLevelLimit
        );

        ApplyFullMapZoom();
    }


    // UI 드래그 거리를 카메라 이동으로 변환
    public void MoveCameraByUIDelta(Vector2 delta, Vector2 displaySize)
    {
        if (!isFullMapOpen || displaySize.x <= 0 || displaySize.y <= 0)
            return;

        float worldPerUnitY =
            (miniMapCamera.orthographicSize * 2f) / displaySize.y;

        float worldPerUnitX =
            (miniMapCamera.orthographicSize * 2f * miniMapCamera.aspect)
            / displaySize.x;

        Vector3 movement =
            -miniMapCamera.transform.right * delta.x * worldPerUnitX
            - miniMapCamera.transform.up * delta.y * worldPerUnitY;

        miniMapCamera.transform.position += movement;
    }

    //확대 함수   
    private void ApplyFullMapZoom()
    {
        float size = MinZoomSize +
            (MaxZoomSize - MinZoomSize) /
            (1f + Mathf.Exp(zoomLevel));

        miniMapCamera.orthographicSize = size;
    }
}
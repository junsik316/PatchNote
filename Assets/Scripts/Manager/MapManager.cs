
using System.Collections.Generic;
using UnityEngine;

public class MapManager : MonoBehaviour
{
    private List<MapTree.Node> mapNodes =
        new List<MapTree.Node>();

    public MapTree.Node currentNode;

    [Header("맵 관리")]
    public MapTree mapTree;
    public RoomMaker roomMaker;
    public MapMaker mapMaker;
    public MiniMap miniMap;
    public CardManager cardManager;

    [Header("적 관리")]
    public RoomEnemySpawner enemySpawner;

    // 방별 데이터 저장
    private Dictionary<MapTree.Node, RoomData> roomDataDictionary =
        new Dictionary<MapTree.Node, RoomData>();

    [Header("스테이지 상태")]
    public bool isStageCleared = false;
    public bool isStageChecking = false;

    [Header("현재 스테이지")]
    [Min(1)] public int stageNumber = 1;

    [Header("플레이어 관리")]
    public GameObject playerPrefab;

    private void Awake()
    {
        if (enemySpawner != null)
        {
            enemySpawner.AllEnemiesDefeated +=
                OnAllEnemiesDefeated;
        }
    }

    private void Start()
    {
        if (CardManager.Instance != null)
            cardManager = CardManager.Instance;
        if (GameManager.Instance != null)
            GameManager.Instance.mapManager = this;
        InitializeMap(false);
    }

    private void OnDestroy()
    {
        if (enemySpawner != null)
        {
            enemySpawner.AllEnemiesDefeated -=
                OnAllEnemiesDefeated;
        }
    }

    private void InitializeMap(bool reusePlayer)
    {
        if (mapTree == null || roomMaker == null)
        {
            Debug.LogError("MapManager: MapTree or RoomMaker reference missing.", this);
            return;
        }

        // Old RoomData entries belong to nodes from the previous map.
        roomDataDictionary.Clear();
        mapTree.GenerateMap();

        mapNodes = mapTree.GetRooms();
        currentNode = mapTree.GetStartNode();
        PrepareRoomState();

        Vector3 startPos = roomMaker.GenerateRoom(currentNode);
        Playercontroller player = reusePlayer && GameManager.Instance != null
            ? GameManager.Instance.Player : null;

        if (player == null)
        {
            if (playerPrefab == null)
            {
                Debug.LogError("MapManager: Player prefab is not configured.", this);
                return;
            }

            GameObject playerObject = Instantiate(playerPrefab,
                startPos, Quaternion.identity);
            player = playerObject.GetComponent<Playercontroller>();

            if (player != null && GameManager.Instance != null)
                GameManager.Instance.RegisterPlayer(player);
        }
        else
        {
            player.transform.position = startPos;
            Rigidbody2D body = player.GetComponent<Rigidbody2D>();
            if (body != null)
            {
                body.linearVelocity = Vector2.zero;
                body.angularVelocity = 0f;
            }
        }

        if (player != null)
            player.cardManager = cardManager;

        SpawnCurrentRoomEnemies();

        if (mapMaker != null)
            mapMaker.GenerateMapUI(mapNodes, currentNode);
    }

    private void AdvanceStage()
    {
        Debug.Log($"Boss cleared. Entering stage {stageNumber + 1}.");

        if (enemySpawner != null)
            enemySpawner.ClearEnemies();

        stageNumber++;
        InitializeMap(true);

        if (miniMap != null)
        {
            // Existing MiniMap follows the player on the next LateUpdate.
            miniMap.CenterOnMap();
        }
    }

    // 방에 들어갈 때 클리어 기록 복원
    private void PrepareRoomState()
    {
        RoomData data = GetRoomData(currentNode);

        // 시작 방은 보상 없이 문을 열어 둠
        if (currentNode == mapTree.GetStartNode())
            data.isCleared = true;

        isStageCleared = data.isCleared;
        isStageChecking = false;
    }

    public List<MapTree.Node> GetConnectedRooms()
    {
        return currentNode.connections;
    }

    public void SetCurrentRoom(MapTree.Node node)
    {
        if (node == null)
            return;

        // 이전 방의 적 제거
        if (enemySpawner != null)
            enemySpawner.ClearEnemies();

        currentNode = node;

        // 해당 방의 클리어 여부 복원
        PrepareRoomState();

        // 기존 방 구조 생성 또는 불러오기
        Vector3 spawnPos =
            roomMaker.GenerateRoom(currentNode);

        Playercontroller player = GameManager.Instance.Player;

        if (player != null)
        {
            player.transform.position = spawnPos;
        }

        // 미클리어 방에서만 적 생성
        SpawnCurrentRoomEnemies();

        if (miniMap != null)
        {
            // miniMap.UpdatePlayerNodeUI();
        }
    }

    private void SpawnCurrentRoomEnemies()
    {
        // 이전에 클리어한 방은 적 생성 X
        if (isStageCleared)
            return;

        Playercontroller player = GameManager.Instance.Player;

        if (enemySpawner == null || player == null)
        {
            Debug.LogWarning("적 생성에 필요한 참조가 없습니다.");
            return;
        }

        enemySpawner.SpawnEnemies(
            currentNode,
            roomMaker.platforms,
            roomMaker.tilemap,
            player.transform
        );

        int enemyCount =
            enemySpawner.GetAliveEnemyCount();

        if (enemyCount > 0)
        {
            isStageChecking = true;
        }
        else
        {
            // A boss room must never auto-clear when a boss prefab/rule
            // is not set. That would skip the entire boss encounter.
            if (currentNode.type == MapTree.NodeType.boss)
            {
                Debug.LogError("MapManager: Boss room has no spawned boss. Check Boss spawn rule.", this);
                isStageChecking = false;
                return;
            }

            // Non-boss rooms without enemies retain the previous behavior.
            ClearStage();
        }
    }

    public RoomData GetRoomData(MapTree.Node node)
    {
        if (!roomDataDictionary.ContainsKey(node))
        {
            RoomData data = new RoomData();
            data.node = node;

            roomDataDictionary.Add(node, data);
        }

        return roomDataDictionary[node];
    }

    // 마지막 적 사망 이벤트
    private void OnAllEnemiesDefeated()
    {
        if (!isStageChecking || isStageCleared)
            return;

        ClearStage();
    }

    private void ClearStage()
    {
        if (currentNode == null || isStageCleared)
            return;

        RoomData data = GetRoomData(currentNode);

        // 이미 클리어된 방이면 중복 실행 방지
        if (data.isCleared)
            return;

        // 클리어 상태 저장
        data.isCleared = true;

        isStageCleared = true;
        isStageChecking = false;

        Debug.Log(
            $"스테이지 클리어: {currentNode.type}"
        );

        if (currentNode.type == MapTree.NodeType.boss)
        {
            // Boss completion replaces the map instead of opening doors.
            AdvanceStage();
            return;
        }

        // 문 개방
        OpenDoors();

        // 카드 선택 화면 표시 (최초 1회)
        if (cardManager != null)
            cardManager.ShowCardSelection(currentNode);
    }

    private void OpenDoors()
    {
        roomMaker.SetAllDoorsOpen(true);
    }

    private void Update()
    {
        // 테스트: C키를 누르면 현재 방의 적 전부 처치
        if (Input.GetKeyDown(KeyCode.C) &&
            isStageChecking &&
            !isStageCleared)
        {
            if (enemySpawner != null)
                enemySpawner.KillAllEnemies();
        }
    }
}

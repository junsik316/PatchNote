using System.Collections.Generic;
using UnityEngine;

public class MapManager : MonoBehaviour
{
    private List<MapTree.Node> mapNodes = new List<MapTree.Node>();
    public MapTree.Node currentNode;
    public MapRoutePlanner RoutePlanner { get; } = new MapRoutePlanner();

    public bool TryReserveMapNode(MapTree.Node node)
    {
        if (node == null || !mapNodes.Contains(node) || !RoutePlanner.Select(currentNode, node))
            return false;
        RefreshReservedRoute();
        return true;
    }

    public void ClearReservedRoute()
    {
        RoutePlanner.Reset(currentNode);
        RefreshReservedRoute();
    }

    private void RefreshReservedRoute()
    {
        if (mapMaker != null) mapMaker.SetReservedRoute(RoutePlanner.Nodes);
    }

    [Header("맵 관리")]
    public MapTree mapTree;
    public RoomMaker roomMaker;
    public bool useSkyBackground = true;
    public MapMaker mapMaker;
    public MiniMap miniMap;
    public CardManager cardManager;

    [Header("적 관리")]
    public RoomEnemySpawner enemySpawner;

    private Dictionary<MapTree.Node, RoomData> roomDataDictionary =
        new Dictionary<MapTree.Node, RoomData>();

    // Reading sky bounds must not create a room or run the platform planner.
    internal int CurrentRoomWidth
    {
        get
        {
            if (currentNode == null || !roomDataDictionary.TryGetValue(currentNode, out var room) ||
                room == null) return 0;
            return room.v15Layout != null && room.v15Layout.roomSize.x > 0
                ? room.v15Layout.roomSize.x : room.roomSize.x;
        }
    }

    [Header("스테이지 상태")]
    public bool isStageCleared = false;
    public bool isStageChecking = false;

    [Header("현재 스테이지")]
    [Min(1)] public int stageNumber = 1;

    [Header("Generation seed")]
    [Tooltip("Replay the same stage graphs and room seeds on each new run.")]
    public bool useFixedRunSeed;
    public int fixedRunSeed;
    public int RunSeed { get; private set; }
    public int StageSeed { get; private set; }

    private void BeginRunSeed()
    {
        RunSeed = useFixedRunSeed ? fixedRunSeed : GenerationSeed.NewRunSeed();
        Debug.Log($"[RunSeed] run={RunSeed}", this);
    }

    [Header("플레이어 관리")]
    public GameObject playerPrefab;

    [Header("문 이동")]
    [Min(0f)] public float doorTravelCooldown = 0.35f;
    private float nextDoorTravelTime;
    private bool isTransitioning;

    private void Awake()
    {
        if (enemySpawner != null)
            enemySpawner.AllEnemiesDefeated += OnAllEnemiesDefeated;
    }

    private void Start()
    {
        if (CardManager.Instance != null)
            cardManager = CardManager.Instance;
        if (GameManager.Instance != null)
            GameManager.Instance.mapManager = this;
        BeginRunSeed();
        InitializeMap(false);
    }

    private void OnDestroy()
    {
        if (enemySpawner != null)
            enemySpawner.AllEnemiesDefeated -= OnAllEnemiesDefeated;
    }

    private Playercontroller GetRegisteredPlayer()
    {
        return GameManager.Instance != null ? GameManager.Instance.Player : null;
    }

    private void InitializeMap(bool reusePlayer)
    {
        if (mapTree == null || roomMaker == null)
        {
            Debug.LogError("MapManager: MapTree or RoomMaker reference missing.", this);
            return;
        }

        roomDataDictionary.Clear();
        StageSeed = GenerationSeed.Derive(RunSeed, GenerationSeed.Stream.Stage, stageNumber);
        mapTree.GenerateMap(StageSeed);
        mapNodes = mapTree.GetRooms();
        Debug.Log($"[StageSeed] run={RunSeed} stage={stageNumber} seed={StageSeed} rooms={mapNodes.Count}", this);
        currentNode = mapTree.GetStartNode();
        RoutePlanner.Reset(currentNode);
        PrepareRoomState();

        Playercontroller player = reusePlayer ? GetRegisteredPlayer() : null;
        PlayerPhysicsEffects effects = player != null ? player.GetComponent<PlayerPhysicsEffects>() : null;
        Vector3 startPos = effects != null
            ? roomMaker.GenerateRoomForGravity(currentNode, effects.PendingGravityScale)
            : roomMaker.GenerateRoom(currentNode);
        if (effects != null) effects.ApplyPendingGravity();
        if (player == null)
        {
            if (playerPrefab == null)
            {
                Debug.LogError("MapManager: Player prefab is not configured.", this);
                return;
            }

            GameObject playerObject = Instantiate(playerPrefab, startPos, Quaternion.identity);
            player = playerObject.GetComponent<Playercontroller>();
            if (player != null && GameManager.Instance != null)
                GameManager.Instance.RegisterPlayer(player);
        }
        else
        {
            player.TeleportForRoomTransition(startPos);
        }

        if (player != null)
            player.cardManager = cardManager;

        Physics2D.SyncTransforms();
        SpawnCurrentRoomEnemies();
        if (mapMaker != null)
            mapMaker.GenerateMapUI(mapNodes, currentNode);
        RefreshReservedRoute();
        nextDoorTravelTime = Time.unscaledTime + doorTravelCooldown;
    }

    public bool CanRestartRun => mapTree != null && roomMaker != null &&
        roomMaker.tilemap != null && roomMaker.tileset != null &&
        GetRegisteredPlayer() != null &&
        GetRegisteredPlayer().GetComponentInChildren<IDamagable>() != null;

    public bool RestartRun()
    {
        if (!CanRestartRun) return false;
        Playercontroller player = GetRegisteredPlayer();
        isTransitioning = true;
        isStageChecking = false;
        try
        {
            if (enemySpawner != null) enemySpawner.ClearEnemies();
            stageNumber = 1;
            BeginRunSeed();
            isStageCleared = false;
            player.GetComponentInChildren<IDamagable>().ResetForNewRun();
            SwordAttack sword = player.GetComponent<SwordAttack>();
            if (sword != null) sword.ResetForNewRun();
            InitializeMap(true);
            if (miniMap != null) miniMap.ExitFullMapMode();
            return true;
        }
        finally { isTransitioning = false; }
    }

    private void AdvanceStage()
    {
        Debug.Log($"Boss cleared. Entering stage {stageNumber + 1}.");
        if (enemySpawner != null)
            enemySpawner.ClearEnemies();

        stageNumber++;
        InitializeMap(true);
        if (miniMap != null)
            miniMap.CenterOnMap();
    }

    private void PrepareRoomState()
    {
        RoomData data = GetRoomData(currentNode);
        currentNode.isVisited = true;
        if (currentNode == mapTree.GetStartNode())
            data.isCleared = true;
        isStageCleared = data.isCleared;
        isStageChecking = false;
    }

    public List<MapTree.Node> GetConnectedRooms()
    {
        return currentNode != null ? currentNode.connections : new List<MapTree.Node>();
    }

    // Only an open, nearby door belonging to this room can request travel.
    public bool TryTravelThroughDoor(Door door, Playercontroller player)
    {
        if (isTransitioning || Time.unscaledTime < nextDoorTravelTime ||
            Time.timeScale <= 0f || door == null || player == null ||
            !door.isOpen || !door.IsPlayerInRange(player) ||
            currentNode == null || door.SourceRoom != currentNode ||
            !isStageCleared || currentNode.type == MapTree.NodeType.boss ||
            roomMaker == null || mapTree == null ||
            player != GetRegisteredPlayer())
            return false;

        MapTree.Node destination = door.targetRoom;
        if (destination == null || currentNode.connections == null ||
            !currentNode.connections.Contains(destination))
        {
            Debug.LogWarning("MapManager: Rejected door with invalid destination.", this);
            return false;
        }

        return ChangeRoom(destination, currentNode, player);
    }

    // Retained for older code paths. Do not use for door interactions; it
    // requires the current room to be cleared and the rooms to be adjacent.
    public void SetCurrentRoom(MapTree.Node node)
    {
        Playercontroller player = GetRegisteredPlayer();
        if (node == null || player == null || currentNode == null ||
            !isStageCleared || currentNode.connections == null ||
            !currentNode.connections.Contains(node) ||
            isTransitioning || Time.unscaledTime < nextDoorTravelTime ||
            Time.timeScale <= 0f)
            return;

        ChangeRoom(node, currentNode, player);
    }

    private bool ChangeRoom(MapTree.Node destination, MapTree.Node from,
        Playercontroller player)
    {
        if (destination == null || roomMaker == null || player == null ||
            roomMaker.tilemap == null || roomMaker.tileset == null ||
            isTransitioning)
            return false;

        isTransitioning = true;
        nextDoorTravelTime = Time.unscaledTime + doorTravelCooldown;
        try
        {
            if (enemySpawner != null)
                enemySpawner.ClearEnemies();

            currentNode = destination;
            PrepareRoomState();
            PlayerPhysicsEffects effects = player.GetComponent<PlayerPhysicsEffects>();
            Vector3 spawnPos = effects != null
                ? roomMaker.GenerateRoomForGravity(currentNode, effects.PendingGravityScale)
                : roomMaker.GenerateRoom(currentNode);
            if (effects != null) effects.ApplyPendingGravity();

            // Target a door linking BACK to the origin, not the room's
            // arbitrary starting platform. Works for first visit and re-entry.
            if (currentNode.type != MapTree.NodeType.boss)
            {
                if (roomMaker.TryGetDoorArrivalPosition(from, out Vector3 backDoorSpawn))
                    spawnPos = backDoorSpawn;
                else
                    Debug.LogWarning(
                        "MapManager: No return door found. Using safe room start spawn.", this);
            }

            player.TeleportForRoomTransition(spawnPos);
            Physics2D.SyncTransforms();
            SpawnCurrentRoomEnemies();
            RoutePlanner.Arrive(currentNode);
            RefreshReservedRoute();
            // MiniMap.LateUpdate already follows mapManager.currentNode.
            return true;
        }
        finally
        {
            isTransitioning = false;
        }
    }

    private void SpawnCurrentRoomEnemies()
    {
        Playercontroller player = GetRegisteredPlayer();
        if (roomMaker != null)
        {
            roomMaker.BindV15Player(player);
            roomMaker.ApplyLegacyTerrainArt(currentNode);
        }
        if (useSkyBackground && player != null)
            PatchnoteSky.TryAttach(player.GetComponentInChildren<Camera>());
        if (isStageCleared)
            return;

        if (enemySpawner == null || player == null)
        {
            Debug.LogWarning("적 생성에 필요한 참조가 없습니다.", this);
            return;
        }

        enemySpawner.SpawnEnemies(
            currentNode, roomMaker.platforms, roomMaker.tilemap, player.transform, stageNumber);

        int enemyCount = enemySpawner.GetAliveEnemyCount();
        if (enemyCount > 0)
        {
            isStageChecking = true;
        }
        else
        {
            if (currentNode.type == MapTree.NodeType.boss)
            {
                Debug.LogError(
                    "MapManager: Boss room has no spawned boss. Check Boss spawn rule.", this);
                isStageChecking = false;
                return;
            }
            ClearStage();
        }
    }

    public RoomData GetRoomData(MapTree.Node node)
    {
        if (!roomDataDictionary.TryGetValue(node, out RoomData data))
        {
            data = new RoomData { node = node, roomSeed = node.roomSeed };
            roomDataDictionary.Add(node, data);
        }
        RoomPlatformPlanner.EnsurePlan(data);
        return data;
    }

    private void OnAllEnemiesDefeated()
    {
        // Clearing previous enemies during a door transition must not
        // accidentally clear the destination or trigger a card reward.
        if ((GameManager.Instance != null && GameManager.Instance.IsGameOver) ||
            isTransitioning || !isStageChecking || isStageCleared)
            return;
        ClearStage();
    }

    private void ClearStage()
    {
        if ((GameManager.Instance != null && GameManager.Instance.IsGameOver) ||
            currentNode == null || isStageCleared)
            return;

        RoomData data = GetRoomData(currentNode);
        if (data.isCleared)
            return;

        data.isCleared = true;
        isStageCleared = true;
        isStageChecking = false;
        Debug.Log($"스테이지 클리어: {currentNode.type}");

        if (currentNode.type == MapTree.NodeType.boss)
        {
            AdvanceStage();
            return;
        }

        var player = GetRegisteredPlayer();
        if (player != null) player.GetComponent<SwordAttack>()?.GrantRoomWeapon();
        OpenDoors();
        if (cardManager != null)
            cardManager.ShowCardSelection(currentNode);
    }

    private void OpenDoors()
    {
        roomMaker.SetAllDoorsOpen(true);
    }

    private void Update()
    {
        if (GameManager.Instance != null && GameManager.Instance.IsGameOver) return;
        if (!isTransitioning && roomMaker != null) roomMaker.RecoverV15Player(GetRegisteredPlayer());
        if (Input.GetKeyDown(KeyCode.C) && isStageChecking && !isStageCleared)
        {
            if (enemySpawner != null)
                enemySpawner.KillAllEnemies();
        }
    }
}

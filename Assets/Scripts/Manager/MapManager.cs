using System.Collections.Generic;
using UnityEngine;

public class MapManager : MonoBehaviour
{
    private List<MapTree.Node> mapNodes = new List<MapTree.Node>();
    public MapTree.Node currentNode;

    [Header("맵 관리")]
    public MapTree mapTree;
    public RoomMaker roomMaker;
    public MapMaker mapMaker;
    public MiniMap miniMap;
    public CardManager cardManager;

    [Header("적 관리")]
    public RoomEnemySpawner enemySpawner;

    private Dictionary<MapTree.Node, RoomData> roomDataDictionary =
        new Dictionary<MapTree.Node, RoomData>();

    [Header("스테이지 상태")]
    public bool isStageCleared = false;
    public bool isStageChecking = false;

    [Header("현재 스테이지")]
    [Min(1)] public int stageNumber = 1;

    [Header("World seed")]
    public bool useFixedWorldSeed;
    public int worldSeed;
    public int ActiveWorldSeed { get; private set; }
    private MapGenerationContext runMapSettings;

    private void BeginRunSeed()
    {
        ActiveWorldSeed = useFixedWorldSeed ? worldSeed : SeedUtility.NewWorldSeed();
        worldSeed = ActiveWorldSeed;
        runMapSettings = mapTree != null ?
            mapTree.CaptureGenerationContext(ActiveWorldSeed, stageNumber) : null;
        Debug.Log($"[WorldGen] WorldSeed={ActiveWorldSeed}");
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
        if (runMapSettings == null)
            runMapSettings = mapTree.CaptureGenerationContext(ActiveWorldSeed, stageNumber);
        var stageSettings = runMapSettings.Snapshot();
        stageSettings.StageNumber = stageNumber;
        mapTree.GenerateMap(stageSettings);
        Debug.Log($"[WorldGen] Stage={stageNumber} StageSeed={stageSettings.StageSeed}");
        mapNodes = mapTree.GetRooms();
        currentNode = mapTree.GetStartNode();
        PrepareRoomState();

        Vector3 startPos = roomMaker.GenerateRoom(currentNode);
        Playercontroller player = reusePlayer ? GetRegisteredPlayer() : null;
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
        nextDoorTravelTime = Time.unscaledTime + doorTravelCooldown;
    }

    public bool CanRestartRun => mapTree != null && roomMaker != null &&
        roomMaker.tilemap != null && roomMaker.tileset != null &&
        GetRegisteredPlayer() != null &&
        GetRegisteredPlayer().GetComponentInChildren<IDamagable>() != null;

    public bool RestartRun()
    {
        if (!CanRestartRun) return false;
#if UNITY_EDITOR
        IsV12PreviewActive=false;V12PreviewResult=null;v12OriginalRoom=null;
#endif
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
#if UNITY_EDITOR
        if(IsV12PreviewActive)return false;
#endif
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
#if UNITY_EDITOR
        if(IsV12PreviewActive)return;
#endif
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
            Vector3 spawnPos = roomMaker.GenerateRoom(currentNode);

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
        if (isStageCleared)
            return;

        Playercontroller player = GetRegisteredPlayer();
        if (enemySpawner == null || player == null)
        {
            Debug.LogWarning("적 생성에 필요한 참조가 없습니다.", this);
            return;
        }

        if (roomMaker.ActiveV13Plan != null)
            enemySpawner.SpawnV13Enemies(currentNode, roomMaker.ActiveV13Plan,
                roomMaker.V13PreviewOrigin, player.transform);
        else
            enemySpawner.SpawnEnemies(
                currentNode, roomMaker.platforms, roomMaker.tilemap, player.transform);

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
            data = new RoomData { node = node, roomId = node.roomId, roomSeed = node.roomSeed };
            if (node.type != MapTree.NodeType.boss && mapTree != null &&
                mapTree.LastGenerationContext != null && node.roomId >= 0)
                data.graphContext = mapTree.CreateRoomGraphContext(node);
            roomDataDictionary.Add(node, data);
        }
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

        OpenDoors();
        if (cardManager != null)
            cardManager.ShowCardSelection(currentNode);
    }

    private void OpenDoors()
    {
        roomMaker.SetAllDoorsOpen(true);
    }

#if UNITY_EDITOR
    public bool IsV12PreviewActive { get; private set; }
    public RoomMaker.V12PhysicalResult V12PreviewResult { get; private set; }
    public Vector2Int V12PreviewOffset { get; private set; }
    private MapTree.Node v12OriginalRoom;

    public bool ShowV12Preview(MapTree.Node node,bool fields,out string failure,RoomTopologyType? topologyOverride=null)
    {
        failure=null;
        var player=GetRegisteredPlayer();
        if(!Application.isPlaying||player==null||roomMaker==null||node==null||
            !mapNodes.Contains(node)||isTransitioning)
        {failure="Enter Play Mode and wait for the room to initialize.";return false;}
        isTransitioning=true;
        try
        {
            if(!roomMaker.TryShowV12Preview(node,fields,out var result,out var spawn,out var offset,out failure,topologyOverride))return false;
            EnterTerrainPreview(node,player,spawn);
            V12PreviewResult=result;V12PreviewOffset=offset;
            return true;
        }
        finally{isTransitioning=false;}
    }

    // Share the original-room guard and restore path across preview versions.
    private void EnterTerrainPreview(MapTree.Node node,Playercontroller player,Vector3 spawn)
    {
        if(!IsV12PreviewActive)v12OriginalRoom=currentNode;
        IsV12PreviewActive=true;V12PreviewResult=null;V12PreviewOffset=Vector2Int.zero;
        isStageChecking=false;
        if(enemySpawner!=null)enemySpawner.ClearEnemies();
        currentNode=node;
        player.TeleportForRoomTransition(spawn);
        Physics2D.SyncTransforms();
    }

    public bool ShowV13Preview(MapTree.Node node,RoomV13TerrainRoute path,out string failure)
    {
        var player=GetRegisteredPlayer();
        if(!Application.isPlaying || player==null || roomMaker==null || node==null ||
           node.type==MapTree.NodeType.boss || !mapNodes.Contains(node) || isTransitioning)
        {failure="Select a non-boss room in Play Mode.";return false;}
        isTransitioning=true;
        try
        {
            if(!roomMaker.TryShowV13Preview(node,path,out var spawn,out failure,player.transform))return false;
            EnterTerrainPreview(node,player,spawn);
            return true;
        }
        finally{isTransitioning=false;}
    }

    public void ExitV12Preview()
    {
        if(!IsV12PreviewActive||isTransitioning)return;
        var player=GetRegisteredPlayer();
        if(player==null||v12OriginalRoom==null)return;
        isTransitioning=true;
        try
        {
            currentNode=v12OriginalRoom;
            IsV12PreviewActive=false;V12PreviewResult=null;v12OriginalRoom=null;
            PrepareRoomState();
            player.TeleportForRoomTransition(roomMaker.GenerateRoom(currentNode));
            Physics2D.SyncTransforms();SpawnCurrentRoomEnemies();
            nextDoorTravelTime=Time.unscaledTime+doorTravelCooldown;
        }
        finally{isTransitioning=false;}
    }
#endif

    private void Update()
    {
#if UNITY_EDITOR
        if(IsV12PreviewActive)return;
#endif
        if (GameManager.Instance != null && GameManager.Instance.IsGameOver) return;
        // The bottom boundary sits below a jumpable return to the route.
        // Let ground impact damage resolve, then recover survivors at the entry.
        if (roomMaker != null && roomMaker.ActiveV13Plan != null && !isTransitioning)
        {
            float floorLimit = roomMaker.tilemap.CellToWorld(Vector3Int.zero).y + 2f;
            var player = GetRegisteredPlayer();
            if (player != null && player.transform.position.y < floorLimit)
                player.TeleportForRoomTransition(roomMaker.V13Entry);
            if (isStageChecking && enemySpawner != null)
                enemySpawner.RemoveFallenEnemies(floorLimit);
        }
        if (Input.GetKeyDown(KeyCode.C) && isStageChecking && !isStageCleared)
        {
            if (enemySpawner != null)
                enemySpawner.KillAllEnemies();
        }
    }
}

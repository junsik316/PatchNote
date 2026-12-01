using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Tilemaps;

// Builds room geometry; stage progression belongs to MapManager.
public class RoomMaker : MonoBehaviour
{
    public enum RoomLayoutType { Staircase, Zigzag, Branch, BossArena }

    [System.Serializable]
    public class Platform
    {
        public enum PlatformType { Normal, Door }
        public enum PlatformElement { None, Enemy, Item }

        public List<PlatformElement> elements = new List<PlatformElement>();
        public PlatformType type;
        // position is the centre of the TOP surface, not the block centre.
        public Vector2Int position;
        public int width;
        public int thickness = 1;
        public MapTree.Node targetNode;

        public Platform(Vector2Int position, int width, PlatformType type, int thickness = 1)
        {
            this.position = position;
            this.width = width;
            this.type = type;
            this.thickness = Mathf.Max(1, thickness);
        }

        public RectInt Bounds
        {
            get
            {
                int left = position.x - width / 2;
                return new RectInt(left, position.y - thickness + 1, width, thickness);
            }
        }
    }

    [Header("Dependencies")]
    public MapTree mapTree;
    public MapManager mapManager;
    public Tilemap tilemap;
    public TileSet tileset;
    public GameObject doorPrefab;

    [Header("Current room (runtime)")]
    public Vector2Int Mapsize = new Vector2Int(80, 100);
    public List<Platform> platforms = new List<Platform>();
    public List<Vector2Int> platformPositions = new List<Vector2Int>();

    [Header("Platform dimensions")]
    public int StartPlatformWidth = 10;
    public int NormalPlatformMinWidth = 5;
    public int NormalPlatformMaxWidth = 9;
    public int DoorPlatformWidth = 8;
    public int PlatformMargin = 5;

    [Header("Conservative base-jump validation (no card effects)")]
    public int MaxJumpDistance = 15;
    public int MaxJumpHeight = 6;
    public int MinPlatformHeight = 2;
    [Min(0.1f)] public float BaseMoveSpeed = 5f;
    [Min(0.1f)] public float BaseJumpImpulse = 10f;
    [Min(0.1f)] public float BaseGravity = 9.81f;
    [Range(0.1f, 1f)] public float JumpSafetyFactor = 0.7f;

    [Header("Legacy grid values (no longer used for main route)")]
    public int GridCellWidth = 15;
    public int GridCellHeight = 12;
    public int PositionJitterX = 4;
    public int PositionJitterY = 3;

    private readonly List<GameObject> spawnedDoors = new List<GameObject>();
    private readonly List<Platform> reachablePlatforms = new List<Platform>();
    private readonly List<Platform> mainPath = new List<Platform>();
    private MapTree.Node currentNode;

    public Vector3 GenerateRoom(MapTree.Node node)
    {
        if (node == null || mapManager == null || mapTree == null ||
            tilemap == null || tileset == null)
        {
            Debug.LogError("RoomMaker: Missing room or required dependency.", this);
            return Vector3.zero;
        }

        currentNode = node;
        ClearPreviousRoom();

        RoomData data = mapManager.GetRoomData(node);
        if (data.isGenerated)
        {
            LoadRoomData(data);
        }
        else
        {
            Mapsize = ChooseRoomSize(node.type);
            RoomLayoutType layout = node.type == MapTree.NodeType.boss
                ? RoomLayoutType.BossArena : ChooseLayout(node.type);

            if (layout != RoomLayoutType.BossArena)
            {
                bool generated = false;
                for (int retry = 0; retry < 8 && !generated; retry++)
                {
                    if (!GenerateNormalPlatforms(layout))
                        continue;

                    AssignDoorPlatforms();
                    generated = ValidateDoorReachability();
                }

                if (!generated)
                {
                    Debug.LogError("RoomMaker: Failed to build a valid route after 8 attempts. Room was not saved.", this);
                    return Vector3.zero;
                }

                PlacePlatformElements();
            }

            data.roomSize = Mapsize;
            data.layoutType = layout;
            SaveRoomData(data);
        }

        DrawRoomBoundary();
        DrawPlatforms();
        CreateDoorsFromPlatforms();

        // Boss arenas have no floating platforms and no ordinary doors.
        if (node.type == MapTree.NodeType.boss)
            return tilemap.GetCellCenterWorld(new Vector3Int(Mapsize.x / 4, 1, 0))
                + Vector3.up * 1.5f;

        if (platforms.Count == 0)
        {
            Debug.LogError("RoomMaker: No start platform.", this);
            return Vector3.zero;
        }

        return tilemap.GetCellCenterWorld(new Vector3Int(
            platforms[0].position.x, platforms[0].position.y + 1, 0))
            + Vector3.up * 1.5f;
    }

    private Vector2Int ChooseRoomSize(MapTree.NodeType type)
    {
        switch (type)
        {
            case MapTree.NodeType.boss:
                return new Vector2Int(Random.Range(100, 141), Random.Range(45, 71));
            case MapTree.NodeType.reward:
                return new Vector2Int(Random.Range(55, 81), Random.Range(90, 121));
            case MapTree.NodeType.elite:
                return new Vector2Int(Random.Range(90, 121), Random.Range(70, 101));
            default:
                return new Vector2Int(Random.Range(65, 91), Random.Range(65, 101));
        }
    }

    private RoomLayoutType ChooseLayout(MapTree.NodeType type)
    {
        int roll = Random.Range(0, 100);
        switch (type)
        {
            case MapTree.NodeType.reward:
                return roll < 65 ? RoomLayoutType.Staircase : RoomLayoutType.Zigzag;
            case MapTree.NodeType.hard:
                return roll < 15 ? RoomLayoutType.Staircase :
                    roll < 75 ? RoomLayoutType.Zigzag : RoomLayoutType.Branch;
            case MapTree.NodeType.elite:
                return roll < 10 ? RoomLayoutType.Staircase :
                    roll < 30 ? RoomLayoutType.Zigzag : RoomLayoutType.Branch;
            default:
                return roll < 40 ? RoomLayoutType.Staircase :
                    roll < 75 ? RoomLayoutType.Zigzag : RoomLayoutType.Branch;
        }
    }

    private bool GenerateNormalPlatforms(RoomLayoutType layout)
    {
        platforms.Clear();
        reachablePlatforms.Clear();
        mainPath.Clear();
        platformPositions.Clear();

        int startY = Mathf.Max(PlatformMargin, 5);
        Platform start = new Platform(
            new Vector2Int(Mapsize.x / 2, startY),
            Mathf.Max(StartPlatformWidth, DoorPlatformWidth),
            Platform.PlatformType.Normal, 3);
        AddReachable(start, true);

        int exits = currentNode.connections != null ? currentNode.connections.Count : 0;
        float targetRatio = currentNode.type == MapTree.NodeType.reward ? 0.75f : 0.55f;
        int targetY = Mathf.RoundToInt(Mapsize.y * targetRatio);
        int direction = Random.value < 0.5f ? -1 : 1;

        // Incremental verified path: every accepted next platform must be
        // reachable from the previous one using baseline (unmodified) jump.
        for (int step = 0; step < 70; step++)
        {
            if (mainPath.Count >= exits + 3 &&
                mainPath[mainPath.Count - 1].position.y >= targetY)
                break;

            Platform previous = mainPath[mainPath.Count - 1];
            Platform next = null;

            for (int attempt = 0; attempt < 65; attempt++)
            {
                int side = direction;
                if (attempt > 16 && Random.value < 0.5f)
                    side = -side;

                int rise = Random.Range(2, 4);
                int dx = Random.Range(9, 15);
                int x = previous.position.x + side * dx;
                int y = previous.position.y + rise;
                int width = Random.Range(
                    Mathf.Max(6, DoorPlatformWidth),
                    Mathf.Max(7, NormalPlatformMaxWidth + 4) + 1);
                int thickness = Random.Range(2, 6);

                Platform candidate = new Platform(
                    new Vector2Int(x, y), width, Platform.PlatformType.Normal, thickness);
                if (!IsInsideRoom(candidate) || !HasClearSpace(candidate) ||
                    !CanJump(previous, candidate))
                    continue;

                next = candidate;
                direction = side;
                break;
            }

            if (next == null)
                break;

            AddReachable(next, true);

            // Zigzags swap sides regularly; staircase only turns at walls.
            if (layout == RoomLayoutType.Zigzag && step % 3 == 2)
                direction = -direction;
            else if (layout == RoomLayoutType.Branch && step % 5 == 4)
                direction = -direction;
            else if (next.position.x < PlatformMargin + 15 ||
                     next.position.x > Mapsize.x - PlatformMargin - 15)
                direction = -direction;
        }

        // Extra thick terrain starts from a randomly chosen reachable platform.
        // Each accepted child becomes another possible parent.
        int branchTarget = Mathf.Clamp(
            Mapsize.x * Mapsize.y / 850,
            layout == RoomLayoutType.Branch ? 8 : 4,
            layout == RoomLayoutType.Branch ? 24 : 16);

        for (int i = 0; i < branchTarget; i++)
        {
            bool placed = false;
            for (int attempt = 0; attempt < 45; attempt++)
            {
                Platform parent = reachablePlatforms[Random.Range(0, reachablePlatforms.Count)];
                int side = Random.value < 0.5f ? -1 : 1;
                int x = parent.position.x + side * Random.Range(9, 17);
                int y = parent.position.y + Random.Range(-3, 4);
                int width = Random.Range(
                    Mathf.Max(5, NormalPlatformMinWidth),
                    Mathf.Max(7, NormalPlatformMaxWidth + 6) + 1);
                int thickness = Random.Range(2, 8);
                Platform candidate = new Platform(
                    new Vector2Int(x, y), width, Platform.PlatformType.Normal, thickness);

                if (!IsInsideRoom(candidate) || !HasClearSpace(candidate) ||
                    !CanJump(parent, candidate))
                    continue;

                AddReachable(candidate, false);
                placed = true;
                break;
            }

            // This is optional decoration; failed placements are deliberately skipped.
            if (!placed)
                continue;
        }

        // The mandatory route is explicitly constructed from reachable hops.
        // Doors are only placed on mainPath, never on unverified random locations.
        if (mainPath.Count < exits + 1)
        {
            Debug.LogError("RoomMaker: Not enough reachable platforms for all exits.", this);
            return false;
        }

        return true;
    }

    private void AddReachable(Platform platform, bool partOfMainPath)
    {
        platforms.Add(platform);
        reachablePlatforms.Add(platform);
        platformPositions.Add(platform.position);
        if (partOfMainPath)
            mainPath.Add(platform);
    }

    private bool IsInsideRoom(Platform platform)
    {
        RectInt rect = platform.Bounds;
        return rect.xMin >= PlatformMargin &&
               rect.xMax <= Mapsize.x - PlatformMargin &&
               rect.yMin >= 2 &&
               rect.yMax <= Mapsize.y - PlatformMargin - 2;
    }

    private bool HasClearSpace(Platform candidate)
    {
        // Keep a small gap around solid terrain for the player collider.
        RectInt padded = candidate.Bounds;
        padded.xMin -= 1;
        padded.xMax += 1;
        padded.yMin -= 1;
        padded.yMax += 2;

        foreach (Platform existing in platforms)
        {
            if (padded.Overlaps(existing.Bounds))
                return false;
        }

        return true;
    }

    private bool CanJump(Platform from, Platform to)
    {
        float deltaY = to.position.y - from.position.y;
        float maxRise = BaseJumpImpulse * BaseJumpImpulse /
            (2f * BaseGravity);
        if (deltaY > Mathf.Min(MaxJumpHeight, maxRise * JumpSafetyFactor))
            return false;

        // Descending crossing of the destination platform's top surface.
        float discriminant = BaseJumpImpulse * BaseJumpImpulse -
            2f * BaseGravity * deltaY;
        if (discriminant < 0f)
            return false;

        float time = (BaseJumpImpulse + Mathf.Sqrt(discriminant)) /
            BaseGravity;

        // Landing may happen anywhere on the platform's upper face.
        float centreDistance = Mathf.Abs(from.position.x - to.position.x);
        float edgeGap = Mathf.Max(0f,
            centreDistance - from.width * 0.5f - to.width * 0.5f);

        float possibleDistance = Mathf.Min(MaxJumpDistance,
            BaseMoveSpeed * time * JumpSafetyFactor);

        // These are solid Tilemap blocks, not one-way platforms.
        // An upward destination must have lateral approach space, or the
        // player would hit its underside while still rising.
        if (deltaY > 0f && edgeGap < 1f)
            return false;

        // Avoid assuming the player can stand on a zero-width tip.
        return edgeGap + 1f <= possibleDistance;
    }

    private void AssignDoorPlatforms()
    {
        if (currentNode.connections == null)
            return;

        int count = currentNode.connections.Count;
        if (mainPath.Count <= count)
        {
            Debug.LogError("RoomMaker: No valid path for every door.", this);
            return;
        }

        // Distribute exits along the reachable main route, preferring upper
        // platforms without accidentally choosing the spawn platform.
        for (int i = 0; i < count; i++)
        {
            int index = Mathf.Clamp(
                mainPath.Count - count + i,
                1, mainPath.Count - 1);
            Platform doorPlatform = mainPath[index];
            doorPlatform.type = Platform.PlatformType.Door;
            doorPlatform.targetNode = currentNode.connections[i];
            // The platform was created wide enough; do not widen it after validation.
        }
    }

    // Validate the entire platform graph from the spawn location after
    // all main, optional and door platforms have been placed.
    // This is a conservative jump-model check, not a physics simulation.
    private bool ValidateDoorReachability()
    {
        if (platforms.Count == 0)
            return false;

        HashSet<Platform> reached = new HashSet<Platform>();
        Queue<Platform> pending = new Queue<Platform>();
        pending.Enqueue(platforms[0]);
        reached.Add(platforms[0]);

        while (pending.Count > 0)
        {
            Platform current = pending.Dequeue();
            foreach (Platform candidate in platforms)
            {
                if (reached.Contains(candidate))
                    continue;

                if (!CanJump(current, candidate))
                    continue;

                reached.Add(candidate);
                pending.Enqueue(candidate);
            }
        }

        int doorCount = 0;
        foreach (Platform platform in platforms)
        {
            if (platform.type != Platform.PlatformType.Door)
                continue;

            if (!reached.Contains(platform) || platform.targetNode == null)
                return false;

            doorCount++;
        }

        return currentNode.connections != null &&
            doorCount == currentNode.connections.Count;
    }

    private void PlacePlatformElements()
    {
        for (int i = 1; i < platforms.Count; i++)
        {
            Platform platform = platforms[i];
            if (platform.type == Platform.PlatformType.Door)
                continue;

            int roll = Random.Range(0, 100);
            if (roll < 45)
                platform.elements.Add(Platform.PlatformElement.Enemy);
            else if (roll < 65)
                platform.elements.Add(Platform.PlatformElement.Item);
        }
    }

    private void DrawRoomBoundary()
    {
        for (int x = 0; x < Mapsize.x; x++)
        {
            for (int y = 0; y < Mapsize.y; y++)
            {
                if (x == 0 || x == Mapsize.x - 1 ||
                    y == 0 || y == Mapsize.y - 2)
                    tilemap.SetTile(new Vector3Int(x, y, 0), tileset.ground);
            }
        }
    }

    private void DrawPlatforms()
    {
        foreach (Platform platform in platforms)
        {
            RectInt bounds = platform.Bounds;
            for (int x = bounds.xMin; x < bounds.xMax; x++)
                for (int y = bounds.yMin; y < bounds.yMax; y++)
                    tilemap.SetTile(new Vector3Int(x, y, 0), tileset.ground);
        }
    }

    private void ClearPreviousRoom()
    {
        tilemap.ClearAllTiles();
        foreach (GameObject door in spawnedDoors)
            if (door != null) Destroy(door);
        spawnedDoors.Clear();
        platforms.Clear();
        platformPositions.Clear();
        reachablePlatforms.Clear();
        mainPath.Clear();
    }

    private void SaveRoomData(RoomData data)
    {
        data.platforms.Clear();
        foreach (Platform platform in platforms)
        {
            Platform copy = new Platform(platform.position, platform.width,
                platform.type, platform.thickness);
            copy.elements = new List<Platform.PlatformElement>(platform.elements);
            copy.targetNode = platform.targetNode;
            data.platforms.Add(copy);
        }
        data.isGenerated = true;
    }

    private void LoadRoomData(RoomData data)
    {
        Mapsize = data.roomSize;
        platforms.Clear();
        platformPositions.Clear();
        foreach (Platform saved in data.platforms)
        {
            Platform copy = new Platform(saved.position, saved.width,
                saved.type, saved.thickness);
            copy.elements = new List<Platform.PlatformElement>(saved.elements);
            copy.targetNode = saved.targetNode;
            platforms.Add(copy);
            platformPositions.Add(copy.position);
        }
    }

    private void CreateDoorsFromPlatforms()
    {
        if (currentNode.type == MapTree.NodeType.boss)
            return;

        RoomData data = mapManager.GetRoomData(currentNode);
        foreach (Platform platform in platforms)
        {
            if (platform.type != Platform.PlatformType.Door ||
                platform.targetNode == null)
                continue;

            if (doorPrefab == null)
            {
                Debug.LogError("RoomMaker: Door prefab not configured.", this);
                return;
            }

            Vector3 worldPos = tilemap.GetCellCenterWorld(
                new Vector3Int(platform.position.x, platform.position.y + 1, 0));
            GameObject doorObject = Instantiate(doorPrefab,
                worldPos + Vector3.up * 1.5f, Quaternion.identity);
            Door door = doorObject.GetComponent<Door>();
            if (door == null)
            {
                Debug.LogError("RoomMaker: Door prefab needs Door.", doorObject);
                Destroy(doorObject);
                continue;
            }

            door.Initialize(platform.targetNode, this, mapManager);
            if (data.isCleared) door.OpenDoor();
            else door.CloseDoor();
            spawnedDoors.Add(doorObject);
        }
    }

    public void SetAllDoorsOpen(bool isOpen)
    {
        foreach (GameObject doorObject in spawnedDoors)
        {
            if (doorObject == null) continue;
            Door door = doorObject.GetComponent<Door>();
            if (door == null) continue;
            if (isOpen) door.OpenDoor();
            else door.CloseDoor();
        }
    }
}

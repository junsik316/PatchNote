using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Tilemaps;

// Generates only traversable terrain. Stage changes remain MapManager's job.
public partial class RoomMaker : MonoBehaviour
{
    // Legacy values retained for saved snapshots. New rooms select connectivity, not shape.
    public enum RoomLayoutType { Staircase, Zigzag, Branch, BossArena, SafeFallback,
        SingleRoute, SeparateRoutes, IntersectingRoutes, GraphTerrain }

    // Existing enum values stay in order for already serialized rooms.
    public enum PlatformShape
    {
        Solid, Tapered, LeftStep, RightStep, Rugged,
        InnerArch, LeftNotch, RightNotch,
        NoiseCarved // Added at end to preserve saved enum values.
    }

    public enum GeneratedBlockKind { None, Structural, Destructible, WoodBridge }

    [System.Serializable]
    public class Platform
    {
        public enum PlatformType { Normal, Door }
        public enum PlatformElement { None, Enemy, Item }

        public List<PlatformElement> elements = new List<PlatformElement>();
        public PlatformType type;
        // Centre tile of the TOP row, not the centre of the whole solid.
        public Vector2Int position;
        public int width;
        public int thickness = 1;
        public PlatformShape shape;
        // Saved with the platform so re-entering a room draws identical noise-carved tiles.
        public int noiseSeed;
        // Logical node identity and local top offsets (zero or negative).
        // Legacy platforms have no profile and keep their original geometry.
        public int graphNodeId = -1;
        // Additional logical nodes represented by this physical platform.
        public List<int> sharedGraphNodeIds = new List<int>();
        public int sharedDifficultySpent;
        // Region membership is independent of the encounter representative.
        public List<int> terrainRegionIds = new List<int>();
        public bool RepresentsGraphNode(int id) => graphNodeId == id || sharedGraphNodeIds.Contains(id);
        // Positive logical node ID + 1; 0 is ordinary terrain.
        // 1=root, 2=permanent deck, 3=physical wing. Saved across visits.
        public int connectiveGroup;
        public int connectivePart;
        public int[] surfaceOffsets;
        // Number of removed bottom tiles in each column (saved, local).
        public int[] bottomTrim;
        public GeneratedBlockKind generatedBlockKind;
        public bool isFloorRecovery;
        public MapTree.Node targetNode;
        public List<int> enemyRuleSlots = new List<int>();
        public string structureKind;
        public int structureGroup;
        public RectInt structureFootprint;
        public List<int> mainRouteIds = new List<int>();
        public List<int> mainRouteOrders = new List<int>();

        public Platform(Vector2Int position, int width, PlatformType type,
            int thickness = 1, PlatformShape shape = PlatformShape.Solid,
            int noiseSeed = 0)
        {
            this.position = position;
            this.width = Mathf.Max(1, width);
            this.type = type;
            this.thickness = Mathf.Max(1, thickness);
            this.shape = shape;
            this.noiseSeed = noiseSeed;
        }

        public RectInt Bounds => new RectInt(
            position.x - width / 2,
            position.y - thickness + 1,
            width,
            thickness);
    }

    // An already-verified flight path. A negative secondJumpTime means
    // the player lands using only the first of their available jumps.
    private struct JumpArc
    {
        public float startX;
        public float velocityX;
        public float duration;
        public float startFeetY;
        public float secondJumpTime;
        public float jumpVelocity;
        public float gravity;

        public JumpArc(float startX, float velocityX, float duration,
            float startFeetY, float secondJumpTime, float jumpVelocity, float gravity)
        {
            this.startX = startX;
            this.velocityX = velocityX;
            this.duration = duration;
            this.startFeetY = startFeetY;
            this.secondJumpTime = secondJumpTime;
            this.jumpVelocity = jumpVelocity;
            this.gravity = gravity;
        }
    }

    private struct BaseMovementProfile
    {
        public float walkSpeed;
        public float runMultiplier;
        // AddForce(Impulse) = impulse / Rigidbody2D.mass delta velocity.
        public float jumpVelocity;
        public float gravity;
        public int maxJumpCount;

        public float RunSpeed => walkSpeed * runMultiplier;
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

    [Header("Baseline movement (without card effects)")]
    public int MaxJumpDistance = 15;
    public int MaxJumpHeight = 6;
    [Tooltip("Requested minimum difference between nearby platform top surfaces. The generator limits it to the baseline jump height.")]
    [Min(1)] public int MinPlatformHeight = 4;
    [Tooltip("Minimum number of empty tile rows between nearby vertically stacked solid blocks.")]
    [Min(0)] public int MinVerticalClearance = 2;
    [Tooltip("Horizontal gap (tiles) within which height spacing rules are applied.")]
    [Min(0)] public int VerticalSpacingCheckDistance = 3;
    [Min(0.1f)] public float BaseMoveSpeed = 5f;
    [Min(0.1f)] public float BaseJumpImpulse = 10f;
    [Min(0.1f)] public float BaseGravity = 9.81f;
    [Range(0.1f, 1f)] public float JumpSafetyFactor = 0.8f;
    [Header("Baseline running and jump count")]
    [Tooltip("Fallback when no player prefab is assigned. Player prefab values take precedence.")]
    [Min(1f)] public float BaseRunMultiplier = 2f;
    [Tooltip("Default jump count INCLUDING the ground jump. Two means double jump.")]
    [Range(1, 2)] public int BaseJumpCount = 2;
    [Tooltip("Maximum upward rise when using both baseline jumps; 0 disables this cap.")]
    [Min(0)] public int MaxDoubleJumpRise = 12;
    [Tooltip("Minimum fraction of a jump's max horizontal reach favoured by the MAIN route.")]
    [Range(0.3f, 0.9f)] public float MainRouteJumpRatio = 0.70f;

    [Header("Player hitbox (match prefab, world units)")]
    [Min(0.1f)] public float PlayerWidth = 1f;
    [Min(0.1f)] public float PlayerHeight = 1f;
    [Min(0.01f)] public float CollisionMargin = 0.12f;

    [Header("Area distribution")]
    [Range(2, 8)] public int CoverageColumns = 4;
    [Range(2, 10)] public int CoverageRows = 6;
    [Tooltip("How much usable room area is needed for one optional platform. Older scene values below 1000 are limited internally to avoid crowding.")]
    [Min(1)] public int ExtraPlatformAreaPerNode = 1200;
    [Tooltip("Absolute limit for optional platforms. Also limited by main-path length.")]
    [Min(0)] public int MaxExtraPlatforms = 10;
    [Tooltip("Density multiplier for optional platforms (main path and doors are unaffected).")]
    [Range(0f, 1f)] public float OptionalPlatformDensity = 0.85f;
    [Tooltip("Prefer landing jumps that use this proportion of the actual safe horizontal reach.")]
    [Range(0.6f, 0.95f)] public float PreferredOptionalJumpRatio = 0.85f;
    [Tooltip("Chance of proposing a near-maximum-range jump rather than a short one.")]
    [Range(0f, 1f)] public float LongJumpCandidateChance = 0.88f;
    [Header("Optional platform spacing / Poisson-like sampling")]
    [Tooltip("Minimum two-dimensional distance between the SOLID rectangles of optional platforms and existing terrain. Main-route platforms are exempt.")]
    [Min(1)] public int OptionalMinEdgeDistance = 5;
    [Tooltip("Small chance to create a nearby, same-height ledge for optional merging.")]
    [Range(0f, 0.25f)] public float OptionalMergeShelfChance = 0.08f;

    [Header("Noise-guided optional distribution")]
    [Tooltip("Low-frequency Perlin field: lower values make broad, correlated regions.")]
    [Range(0.005f, 0.08f)] public float DistributionNoiseScale = 0.018f;
    [Tooltip("Weight of noise among accepted candidates. Jump distance remains the highest priority.")]
    [Range(0f, 0.3f)] public float DistributionNoiseWeight = 0.15f;
    [Tooltip("Extra noise offset. The room also randomizes its own offset on generation.")]
    public int DistributionNoiseSeed = 31415;

    [Header("Inward pixel carving")]
    [Tooltip("High-frequency Perlin noise along side walls and underside. Does not change landing row.")]
    [Range(0.08f, 1f)] public float CarvingNoiseScale = 0.37f;
    [Tooltip("How deeply the rectangular footprint is carved inward.")]
    [Range(0f, 1f)] public float CarvingStrength = 0.7f;
    [Range(1, 3)] public int SolidTopLayers = 2;

    [Min(1)] public int CandidateTries = 45;
    [Range(0.65f, 0.95f)] public float MainRouteHeightRatio = 0.86f;
    [Min(4)] public int TopEmptyMargin = 12;

    [Header("Occasional platform merging")]
    [Range(0f, 1f)] public float PlatformMergeChance = 0.38f;
    [Min(0)] public int MaxMergeHorizontalGap = 3;
    [Min(8)] public int MaxMergedPlatformWidth = 30;
    [Min(0)] public int MaxMergesPerRoom = 6;

    [Header("Legacy grid parameters (unused; retained for scene compatibility)")]
    public int GridCellWidth = 15;
    public int GridCellHeight = 12;
    public int PositionJitterX = 4;
    public int PositionJitterY = 3;

    private readonly List<GameObject> spawnedDoors = new List<GameObject>();
    private readonly List<Platform> reachablePlatforms = new List<Platform>();
    private readonly List<Platform> mainPath = new List<Platform>();
    // A placement is accepted only if it preserves EVERY previously accepted jump.
    private readonly List<JumpArc> protectedJumps = new List<JumpArc>();
    private MapTree.Node currentNode;
    private RectInt entryWalkwayBounds;
    private int entryTopY;
    // Y of the solid floor tile; zero in boss rooms and older snapshots.
    private int floorTileY;
    private int entryRouteDirection = 1;
    private float densityNoiseOffsetX;
    private float densityNoiseOffsetY;
    private BaseMovementProfile movement;
    [Range(0f,1f)] public float OutsidePlacementWeight = 0.3f;
    [Range(0f,1f)] public float StructureChance = 0.8f;
    [Min(3)] public int MainRouteSteps = 7;
    private int extraRouteCount;
    [Header("Floor recovery / empty-space infill")]
    [Min(0)] public int DensityPlatformLimit = 28;
    [Min(60)] public int DensityAreaPerPlatform = 220;
    [Min(1)] public int DensityMinEdgeDistance = 2;
    private int infillCount;
    private int floorRecoveryLinks;
    private int FloorClearanceRow => floorTileY + 1 +
        Mathf.CeilToInt(PlayerHeight + CollisionMargin);
    [Header("Shared routes / generation diagnostics")]
    [Min(0)] public int SharedRouteSteps = 2;
    [Range(0f, 1f)] public float IntersectingRouteChance = 0.65f;
    [Min(0.5f)] public float PreferredRoomAspect = 1.25f;
    private int routeFallbackCount;
    public bool LogRoomGeneration = true;
    [Min(8)] public int PreferredDoorSpacing = 36;
    private readonly List<RectInt> reservedStructures = new List<RectInt>();

    [Header("Structure footprint preview (no collision)")]
    public bool ShowStructureFootprints = true;
    [Range(0.05f, 0.8f)] public float StructureFootprintOpacity = 0.32f;
    private Tilemap structurePreview;
    private Texture2D structurePreviewTexture;
    private Sprite structurePreviewSprite;
    private readonly Dictionary<string, Tile> structurePreviewTiles =
        new Dictionary<string, Tile>();
    private readonly List<int> pendingEnemyRules = new List<int>();

    // Read BASE values from the player prefab rather than the player's current
    // card-modified stats. Optional extra jumps from cards are never mandatory.
    private void CacheBaseMovementProfile()
    {
        movement = new BaseMovementProfile
        {
            walkSpeed = Mathf.Max(0.1f, BaseMoveSpeed),
            runMultiplier = Mathf.Max(1f, BaseRunMultiplier),
            jumpVelocity = Mathf.Max(0.1f, BaseJumpImpulse),
            gravity = Mathf.Max(0.1f, BaseGravity),
            maxJumpCount = Mathf.Clamp(BaseJumpCount, 1, 2)
        };

        if (mapManager == null || mapManager.playerPrefab == null)
            return;

        GameObject prefab = mapManager.playerPrefab;
        PlayerPhysicsEffects effects = prefab.GetComponent<PlayerPhysicsEffects>();
        Playercontroller controller = prefab.GetComponent<Playercontroller>();
        Rigidbody2D body = prefab.GetComponent<Rigidbody2D>();
        BoxCollider2D box = prefab.GetComponent<BoxCollider2D>();

        if (effects != null)
        {
            movement.walkSpeed = Mathf.Max(0.1f, effects.baseMoveSpeed);
            movement.jumpVelocity = Mathf.Max(0.1f, effects.baseJumpForce);
            movement.maxJumpCount = Mathf.Clamp(effects.baseMaxJumpCount, 1, 2);
        }
        if (controller != null)
            movement.runMultiplier = Mathf.Max(1f, controller.runMultiplier);
        if (body != null)
        {
            movement.jumpVelocity /= Mathf.Max(0.01f, body.mass);
            movement.gravity = Mathf.Max(0.1f,
                Mathf.Abs(Physics2D.gravity.y * body.gravityScale));
        }
        if (box != null)
        {
            PlayerWidth = Mathf.Max(0.1f,
                box.size.x * Mathf.Abs(prefab.transform.localScale.x));
            PlayerHeight = Mathf.Max(0.1f,
                box.size.y * Mathf.Abs(prefab.transform.localScale.y));
        }
    }

    public Vector3 GenerateRoom(MapTree.Node node)
    {
        if (node == null || mapManager == null || mapTree == null ||
            tilemap == null || tileset == null)
        {
            Debug.LogError("RoomMaker: required room references are missing.", this);
            return Vector3.zero;
        }

        currentNode = node;
        CacheBaseMovementProfile();
        ClearPreviousRoom();
        RoomData data = mapManager.GetRoomData(node);
        if (data == null)
        {
            Debug.LogError("RoomMaker: MapManager returned null RoomData.", this);
            return Vector3.zero;
        }

        bool hasUsableSnapshot = data.isGenerated &&
            data.roomSize.x > 0 && data.roomSize.y > 0 &&
            (node.type == MapTree.NodeType.boss ||
                (data.platforms != null && data.platforms.Count > 0));

        if (!hasUsableSnapshot && UseV13Rooms && node.type != MapTree.NodeType.boss &&
            TryPlayV13(data, out Vector3 v13Spawn))
            return v13Spawn;

        if (hasUsableSnapshot)
        {
            LoadRoomData(data);
        }
        else
        {
            GenerateFreshRoomData(node, data);
        }

        if (LogRoomGeneration) LogGeneratedRoom(data, hasUsableSnapshot);
        DrawRoomBoundary();
        DrawPlatforms();
        DrawStructureFootprints();
        CreateDoorsFromPlatforms();

        if (node.type == MapTree.NodeType.boss)
        {
            return tilemap.GetCellCenterWorld(
                new Vector3Int(Mapsize.x / 4, 1, 0)) + Vector3.up * 1.5f;
        }

        // A non-boss room always starts with a walkable entry segment.
        Platform start = platforms[0];
        return tilemap.GetCellCenterWorld(new Vector3Int(
            start.position.x, start.position.y + 1, 0)) + Vector3.up * 1.5f;
    }

    // Shared by gameplay and the editor diagnostic; no rendering or door
    // instantiation here. Always called with a fresh room and clean state.
    private void GenerateFreshRoomData(MapTree.Node node, RoomData data)
    {
        RoomLayoutType layout;
        if (node.type == MapTree.NodeType.boss)
        {
            layout = RoomLayoutType.BossArena;
            if (UseGraphTerrainGeneration)
            {
                var random = new SeededRandom(SeedUtility.Derive(node.roomSeed, SeedDomain.Layout));
                Mapsize = new Vector2Int(random.Next(100, 141), random.Next(45, 71));
            }
            else Mapsize = ChooseRoomSize(node.type);
        }
        else
        {
            PlanEnemyRules();
            if (UseGraphTerrainGeneration && data.graphContext != null)
            {
                layout = TryGenerateGraphTerrain(data) ?
                    RoomLayoutType.GraphTerrain : RoomLayoutType.SafeFallback;
                if (layout == RoomLayoutType.SafeFallback) GenerateSafeGraphFallback();
            }
            else
            {
                Mapsize = ChooseRoomSize(node.type);
                layout = ChooseLayout(node.type);
                try { GenerateNormalPlatforms(layout); }
                catch (System.InvalidOperationException ex)
                {
                    Debug.LogWarning("[RoomGen] Legacy placement failed: " + ex.Message, this);
                    layout = RoomLayoutType.SafeFallback;
                    GenerateSafeGraphFallback();
                }
            }
            PlacePlatformElements();
            CompactGeneratedBounds();
        }

        data.roomSize = Mapsize;
        data.layoutType = layout;
        SaveRoomData(data);
    }

#if UNITY_EDITOR
    // Only call on an isolated temporary RoomMaker. The original scene's
    // MapManager is read solely for the player profile and enemy rules.
    public RoomData GenerateRoomForDiagnostics(MapTree.Node node)
    {
        if (node == null || node.type == MapTree.NodeType.boss ||
            mapTree == null || mapManager == null || !UseGraphTerrainGeneration)
            throw new System.InvalidOperationException("Graph diagnostics require a non-boss node and configured graph generator.");
        currentNode = node;
        ResetGraphPlacement();
        CacheBaseMovementProfile();
        var data = new RoomData
        {
            node = node, roomId = node.roomId, roomSeed = node.roomSeed,
            graphContext = mapTree.CreateRoomGraphContext(node)
        };
        GenerateFreshRoomData(node, data);
        return data;
    }
#endif

    private Vector2Int ChooseRoomSize(MapTree.NodeType type)
    {
        switch (type)
        {
            case MapTree.NodeType.boss:
                return new Vector2Int(Random.Range(100, 141), Random.Range(45, 71));
            default:
                // Temporary working envelope, never a final size limit.
                return new Vector2Int(40, 40);
        }
    }

    private RoomLayoutType ChooseLayout(MapTree.NodeType type)
    {
        int exits = currentNode.connections == null ? 0 : currentNode.connections.Count;
        if (exits <= 1) return RoomLayoutType.SingleRoute;
        return Random.value < IntersectingRouteChance
            ? RoomLayoutType.IntersectingRoutes : RoomLayoutType.SeparateRoutes;
    }

    private void GenerateNormalPlatforms(RoomLayoutType layout)
    {
        platforms.Clear();
        reachablePlatforms.Clear();
        mainPath.Clear();
        protectedJumps.Clear();
        reservedStructures.Clear();
        platformPositions.Clear();
        densityNoiseOffsetX = Random.Range(10f, 15000f);
        densityNoiseOffsetY = Random.Range(10f, 15000f);
        floorTileY = 0;
        int exits = currentNode.connections == null ? 0 : currentNode.connections.Count;
        int steps = Mathf.Max(3, MainRouteSteps);
        int horizontalBudget = Mathf.CeilToInt(SafeHorizontalReach(0f)) +
            Mathf.Max(DoorPlatformWidth, NormalPlatformMaxWidth) + 8;
        entryTopY = Mathf.Max(FloorClearanceRow, Mathf.Min(6, MaximumSafeRise() - 1));
        Platform start = new Platform(new Vector2Int(
            PlatformMargin + 8 + (steps + 6) * horizontalBudget, entryTopY),
            Mathf.Max(10, StartPlatformWidth), Platform.PlatformType.Normal,
            Mathf.Clamp(entryTopY - FloorClearanceRow + 1, 1, 3));
        ExpandWorkingBounds(start);
        AddPlatform(start, true);
        ProtectFloorRecovery(start);
        entryTopY = start.position.y;
        entryWalkwayBounds = new RectInt(start.Bounds.xMin, entryTopY + 1,
            start.width, Mathf.CeilToInt(PlayerHeight + CollisionMargin));
        List<Platform> doors = new List<Platform>();
        List<Platform> trunk = new List<Platform> { start };
        List<List<Platform>> routes = new List<List<Platform>>();
        routeFallbackCount = 0;
        bool intersect = layout == RoomLayoutType.IntersectingRoutes;
        int sharedSteps = intersect ? Mathf.Clamp(SharedRouteSteps, 1, steps - 1) : 0;
        for (int t = 0; t < sharedSteps; t++)
        {
            Platform parent = trunk[trunk.Count - 1];
            Vector2 goal = (Vector2)start.position + new Vector2(
                Random.Range(-5f, 5f), (t + 1) * MaximumSafeRise() * 0.8f);
            if (!TryGrowDoorStep(parent, goal, doors, false, out Platform next)) break;
            trunk.Add(next);
        }
        AddEncounterTerrain();
        // A reachable encounter can become a common junction, but only in the
        // intersecting mode. The route membership is assigned after acceptance.
        if (intersect && TryReuseRoutePlatform(trunk[trunk.Count-1], Vector2.up,
            trunk, out Platform encounterHub, true))
            trunk.Add(encounterHub);

        for (int i = 0; i < Mathf.Max(1, exits); i++)
        {
            // Some routes share a prefix, others split early and may reconnect.
            int prefix = intersect && i > 0 && i % 2 == 0 ? 1 : trunk.Count;
            List<Platform> route = new List<Platform>(trunk.GetRange(0, prefix));
            Platform end = route[route.Count - 1];
            Vector2 goal = ChooseDoorGoal(start, doors, steps);
            bool joined = false;
            int branchSteps = Mathf.Max(2, steps - (route.Count - 1));
            for (int step = 0; step < branchSteps + 5; step++)
            {
                bool endpoint = step >= branchSteps - 1;
                if (step >= branchSteps && IsDoorSeparated(end, doors) && IsDoorEndpoint(end) && end.mainRouteIds.Count == 0) break;
                Vector2 heading = (goal - (Vector2)end.position).normalized;
                if (heading.sqrMagnitude < 0.01f) heading = Vector2.up;
                Platform next;
                bool reuse = false;
                // Attempt a genuine reconnection after diverging. The reused
                // platform must have a previously recorded route membership.
                if (intersect && i > 0 && step >= 1 && !endpoint && !joined)
                {
                    reuse = TryReuseRoutePlatform(end, heading, route, out next,
                        false, true, true);
                    if (reuse) joined = true;
                }
                else next = null;
                if (!reuse && !endpoint)
                    reuse = TryReuseRoutePlatform(end, heading, route, out next,
                        false, intersect);
                if (!reuse && !TryGrowDoorStep(end, goal, doors, endpoint, out next))
                    break;
                route.Add(next);
                end = next;
            }
            if (i >= exits) { MarkRoute(route, i); continue; }

            if (end == start || !IsDoorEndpoint(end) || end.mainRouteIds.Count > 0)
            {
                // Prefer an additional checked hop; otherwise shorten the
                // actual route to an existing suitable endpoint.
                if (TryGrowDoorStep(end, goal, doors, true, out Platform next))
                { route.Add(next); end = next; }
                else
                {
                    int last = route.FindLastIndex(p => p != start && IsDoorEndpoint(p) &&
                        p.mainRouteIds.Count == 0);
                    if (last >= 0)
                    { route.RemoveRange(last + 1, route.Count - last - 1); end = route[last]; }
                    else
                    {
                        // Last resort: attach a new validated shelf to a known
                        // route, not an unrecorded arbitrary reachable platform.
                        List<Platform> fallback = null;
                        foreach (List<Platform> prior in routes)
                        {
                            for (int k = prior.Count - 2; k >= 0; k--)
                            {
                                if (!TryGrowDoorStep(prior[k], goal, doors, true, out next)) continue;
                                fallback = prior.GetRange(0, k + 1);
                                fallback.Add(next);
                                break;
                            }
                            if (fallback != null) break;
                        }
                        if (fallback == null && TryGrowDoorStep(start, goal, doors, true, out next))
                            fallback = new List<Platform> { start, next };
                        if (fallback == null)
                            throw new System.InvalidOperationException("RoomMaker: could not connect door " + i);
                        route = fallback; end = route[route.Count - 1];
                        routeFallbackCount++;
                    }
                }
            }
            MarkRoute(route, i);
            routes.Add(route);
            if (route.Count - 1 < steps || !IsDoorSeparated(end, doors))
                Debug.LogWarning("RoomMaker: door " + i +
                    " used a short route or relaxed preferred separation.", this);
            end.type = Platform.PlatformType.Door;
            end.targetNode = currentNode.connections[i];
            doors.Add(end);
        }
        extraRouteCount = 0;
        int targetRoutes = Random.Range(2, 4);
        for (int i = 0; i < targetRoutes; i++)
            if (TryAddLoop()) extraRouteCount++;
        if (extraRouteCount < targetRoutes)
            Debug.LogWarning("RoomMaker: generated " + extraRouteCount +
                " of " + targetRoutes + " requested alternate routes.", this);
        FillInteriorGaps();
    }

    // The continuous floor is an actual landing surface. Use short proxy
    // segments beside the start ledge to test a real jump from it.
    private void ProtectFloorRecovery(Platform start)
    {
        floorRecoveryLinks = 0;
        int top = start.position.y;
        for (int y = top; y >= FloorClearanceRow; y--)
        {
            start.position.y = y;
            start.thickness = Mathf.Clamp(y - FloorClearanceRow + 1, 1, 3);
            for (int side = -1; side <= 1; side += 2)
            {
                for (int gap = 1; gap <= 12; gap += 2)
                {
                    int width = 8;
                    int x = side < 0 ? start.Bounds.xMin - gap - width / 2 :
                        start.Bounds.xMax + gap + width / 2;
                    var floorPad = new Platform(new Vector2Int(x, floorTileY),
                        width, Platform.PlatformType.Normal, 1);
                    ExpandWorkingBounds(floorPad);
                    if (!TryFindJump(floorPad, start, out JumpArc arc)) continue;
                    protectedJumps.Add(arc);
                    floorRecoveryLinks++;
                    break;
                }
            }
            if (floorRecoveryLinks > 0)
            {
                platformPositions[0] = start.position;
                return;
            }
        }
        // If the configured baseline cannot jump around even a thin low
        // shelf, make the start part of the continuous floor instead.
        start.position.y = floorTileY;
        start.thickness = 1;
        start.shape = PlatformShape.Solid;
        platformPositions[0] = start.position;
        Debug.LogWarning("RoomMaker: floor-connected start fallback.", this);
    }

    private float EmptyGapScore(Platform candidate)
    {
        RectInt b = candidate.Bounds;
        float nearest = 1000f;
        int nearby = 0;
        foreach (Platform p in platforms)
        {
            RectInt a = p.Bounds;
            float dx = Mathf.Max(0f, Mathf.Max(a.xMin-b.xMax, b.xMin-a.xMax));
            float dy = Mathf.Max(0f, Mathf.Max(a.yMin-b.yMax, b.yMin-a.yMax));
            float d = Mathf.Sqrt(dx*dx+dy*dy);
            nearest = Mathf.Min(nearest, d);
            if (d < 18f) nearby++;
        }
        if (nearest < DensityMinEdgeDistance) return -1f;
        return 2f * Mathf.Min(nearest, 18f) / 18f +
            1f / (1f + nearby) + 0.25f * DistributionNoise(candidate.position);
    }

    // Sample actual empty space inside the already-generated bounding box,
    // never the oversized temporary workspace. Infill does not grow the room.
    private void FillInteriorGaps()
    {
        infillCount = 0;
        if (platforms.Count == 0 || DensityPlatformLimit <= 0) return;
        int left = int.MaxValue, right = int.MinValue, top = 0;
        foreach (Platform p in platforms)
        {
            left = Mathf.Min(left, p.Bounds.xMin);
            right = Mathf.Max(right, p.Bounds.xMax);
            top = Mathf.Max(top, p.Bounds.yMax);
        }
        int bottom = FloorClearanceRow;
        int budget = Mathf.Clamp(Mathf.CeilToInt((right-left) *
            Mathf.Max(0, top-bottom) / (float)Mathf.Max(60, DensityAreaPerPlatform))
            - platforms.Count, 0, DensityPlatformLimit);
        // Small rooms get some infill too if a candidate fits.
        budget = Mathf.Min(DensityPlatformLimit, Mathf.Max(5, budget));
        int misses = 0;
        for (int i = 0; i < budget && misses < 3; i++)
        {
            var candidates = new List<KeyValuePair<Platform, float>>();
            for (int attempt = 0; attempt < Mathf.Max(60, CandidateTries * 2); attempt++)
            {
                int width = Random.Range(5, Mathf.Max(7, NormalPlatformMaxWidth + 1));
                int minX = left + width / 2, maxX = right - (width-width/2);
                if (maxX < minX || top <= bottom) continue;
                var p = new Platform(new Vector2Int(Random.Range(minX, maxX + 1),
                    Random.Range(bottom, top)), width, Platform.PlatformType.Normal,
                    Random.Range(1, 4), RandomShape(), Random.Range(1, int.MaxValue));
                if (!IsInsideRoom(p) || !HasClearSpace(p) ||
                    !KeepsEntryWalkwayClear(p) || IntersectsStructureReservation(p.Bounds) ||
                    !RespectsVerticalSpacing(p)) continue;
                float score = EmptyGapScore(p);
                if (score >= 0f) candidates.Add(new KeyValuePair<Platform,float>(p, score));
            }
            candidates.Sort((a,b) => b.Value.CompareTo(a.Value));
            bool accepted = false;
            foreach (var candidate in candidates)
            {
                Platform p = candidate.Key;
                if (BlocksProtectedJump(p)) continue;
                var parents = new List<Platform>(reachablePlatforms);
                parents.Sort((a,b) => Vector2Int.Distance(a.position,p.position)
                    .CompareTo(Vector2Int.Distance(b.position,p.position)));
                int checkedParents = 0;
                foreach (Platform parent in parents)
                {
                    if (checkedParents++ >= 6) break;
                    if (!TryFindJump(parent,p,out JumpArc forward) ||
                        !TryFindJump(p,parent,out JumpArc back)) continue;
                    AddPlatform(p,false);
                    protectedJumps.Add(forward);
                    protectedJumps.Add(back);
                    infillCount++;
                    accepted = true;
                    break;
                }
                if (accepted) break;
            }
            if (accepted) misses = 0; else misses++;
        }
    }

    private bool IsDoorEndpoint(Platform p)
    {
        return p != null && p.type == Platform.PlatformType.Normal &&
            p.structureGroup == 0 && p.enemyRuleSlots.Count == 0 &&
            !p.elements.Contains(Platform.PlatformElement.Item);
    }

    private void MarkRoute(List<Platform> route, int id)
    {
        for (int i = 0; i < route.Count; i++)
        {
            Platform p = route[i];
            if (p.mainRouteIds.Contains(id)) continue;
            p.mainRouteIds.Add(id);
            p.mainRouteOrders.Add(i);
        }
    }

    private bool TryReuseRoutePlatform(Platform from, Vector2 heading,
        List<Platform> route, out Platform next, bool requireEncounter = false,
        bool allowShared = true, bool requireShared = false)
    {
        next = null;
        JumpArc forward = default(JumpArc), reverse = default(JumpArc);
        float best = float.NegativeInfinity;
        foreach (Platform candidate in reachablePlatforms)
        {
            if (candidate == from || route.Contains(candidate) ||
                candidate.type == Platform.PlatformType.Door || candidate.width < 5) continue;
            bool shared = candidate.mainRouteIds.Count > 0;
            if ((!allowShared && shared) || (requireShared && !shared)) continue;
            bool encounter = candidate.structureGroup != 0 || candidate.enemyRuleSlots.Count > 0;
            if (requireEncounter && !encounter) continue;
            if (!encounter && !mainPath.Contains(candidate)) continue;
            Vector2 delta = (Vector2)(candidate.position - from.position);
            float alignment = Vector2.Dot(delta.normalized, heading);
            if (alignment < (requireShared ? -0.45f : 0.1f) || delta.magnitude < 3f) continue;
            if (!TryFindJump(from, candidate, out JumpArc a) ||
                !TryFindJump(candidate, from, out JumpArc b)) continue;
            float score = alignment * 3f + (encounter ? 2f : 0f) +
                (shared ? 1.5f : 0f) + Random.value;
            if (score <= best) continue;
            best = score; next = candidate; forward = a; reverse = b;
        }
        if (next == null) return false;
        if (!mainPath.Contains(next)) mainPath.Add(next);
        protectedJumps.Add(forward);
        protectedJumps.Add(reverse);
        return true;
    }

    // Goal is a sampled point, not an angle or fixed staircase. Prefer doors
    // distributed in two dimensions while penalizing excessive width.
    private Vector2 ChooseDoorGoal(Platform start, List<Platform> doors, int steps)
    {
        float height = Mathf.Max(PreferredDoorSpacing * 0.8f,
            steps * Mathf.Max(3f, MaximumSafeRise() * 0.8f));
        float halfWidth = Mathf.Max(PreferredDoorSpacing * 0.55f,
            height * PreferredRoomAspect * 0.5f);
        Vector2 best = (Vector2)start.position + Vector2.up * height;
        float bestScore = float.NegativeInfinity;
        for (int i = 0; i < 32; i++)
        {
            Vector2 p = (Vector2)start.position + new Vector2(
                Random.Range(-halfWidth, halfWidth),
                Random.Range(height * 0.35f, height * 1.4f));
            float sep = PreferredDoorSpacing * 1.5f;
            foreach (Platform door in doors) sep = Mathf.Min(sep,
                Vector2.Distance(p, (Vector2)door.position));
            float score = 4f * Mathf.Min(sep / Mathf.Max(1, PreferredDoorSpacing), 1.5f)
                - CompactnessPenalty(p) + Random.value;
            if (score > bestScore) { bestScore = score; best = p; }
        }
        return best;
    }

    private float CompactnessPenalty(Vector2 candidate)
    {
        float left = candidate.x, right = candidate.x, top = candidate.y;
        foreach (Platform p in platforms)
        { left = Mathf.Min(left, p.Bounds.xMin); right = Mathf.Max(right, p.Bounds.xMax);
          top = Mathf.Max(top, p.Bounds.yMax); }
        float width = right - left, height = Mathf.Max(12f, top - floorTileY);
        float aspect = width / height;
        return Mathf.Max(0f, aspect - PreferredRoomAspect) * 3f;
    }

    private bool IsDoorSeparated(Platform candidate, List<Platform> doors)
    {
        foreach (Platform door in doors)
            if (Vector2Int.Distance(candidate.position, door.position) <
                PreferredDoorSpacing) return false;
        return true;
    }

    private bool TryGrowDoorStep(Platform parent, Vector2 goal,
        List<Platform> doors, bool endpoint, out Platform placed)
    {
        placed = null;
        JumpArc forward = default(JumpArc), reverse = default(JumpArc);
        float best = float.NegativeInfinity;
        float oldDistance = Vector2.Distance((Vector2)parent.position, goal);
        int safeRise = MaximumSafeRise();
        for (int attempt = 0; attempt < Mathf.Max(60, CandidateTries * 2); attempt++)
        {
            int width = Random.Range(Mathf.Max(8, DoorPlatformWidth),
                Mathf.Max(Mathf.Max(8, DoorPlatformWidth), NormalPlatformMaxWidth + 5) + 1);
            // All directions remain candidates, including descending and short
            // staggered jumps. No persistent horizontal bias.
            int rise = Random.Range(-safeRise, safeRise + 1);
            int side = Random.value < 0.5f ? -1 : 1;
            int reach = Mathf.Max(2, Mathf.FloorToInt(SafeHorizontalReach(rise) * 0.8f));
            int dx = side * ((parent.width + width) / 2 + Random.Range(2, reach + 1));
            if (attempt % 2 == 0 && Mathf.Abs(rise) >= EffectiveMinPlatformRise())
                dx = side * Random.Range(2, Mathf.Max(3, (parent.width + width) / 2 + 1));
            Platform p = new Platform(parent.position + new Vector2Int(dx, rise),
                width, Platform.PlatformType.Normal, Random.Range(2, 5),
                PlatformShape.NoiseCarved, Random.Range(1, int.MaxValue));
            if (p.Bounds.xMin < PlatformMargin || p.Bounds.yMin < FloorClearanceRow) continue;
            ExpandWorkingBounds(p);
            if (!CanPlaceConnected(parent, p, out JumpArc a) ||
                !TryFindJump(p, parent, out JumpArc b)) continue;
            float progress = oldDistance - Vector2.Distance((Vector2)p.position, goal);
            float score = 5f * Mathf.Clamp(progress / Mathf.Max(6f, SafeHorizontalReach(0f)), -1f, 1f)
                - CompactnessPenalty((Vector2)p.position) +
                0.2f * EmptyGapScore(p) + DistributionNoise(p.position) + Random.value;
            if (endpoint)
            {
                float distance = PreferredDoorSpacing;
                foreach (Platform door in doors)
                    distance = Mathf.Min(distance, Vector2Int.Distance(p.position, door.position));
                score += 8f * distance / Mathf.Max(1, PreferredDoorSpacing);
            }
            if (score <= best) continue;
            best = score; placed = p; forward = a; reverse = b;
        }
        if (placed == null) return false;
        AddPlatform(placed, true);
        protectedJumps.Add(forward);
        protectedJumps.Add(reverse);
        return true;
    }

    private void ExpandWorkingBounds(Platform p)
    {
        Mapsize.x = Mathf.Max(Mapsize.x, p.Bounds.xMax + PlatformMargin + 4);
        Mapsize.y = Mathf.Max(Mapsize.y, p.Bounds.yMax + TopEmptyMargin +
            MaximumSafeRise() + Mathf.CeilToInt(PlayerHeight) + 4);
    }

    private void CompactGeneratedBounds()
    {
        int right = 0, top = 0, left = int.MaxValue;
        foreach (Platform p in platforms)
        {
            left = Mathf.Min(left, p.Bounds.xMin);
            right = Mathf.Max(right, p.Bounds.xMax);
            top = Mathf.Max(top, p.Bounds.yMax);
            if (p.structureFootprint.width > 0)
            {
                RectInt footprint = GetStructureFootprint(p);
                left = Mathf.Min(left, footprint.xMin);
                right = Mathf.Max(right, footprint.xMax);
                top = Mathf.Max(top, footprint.yMax);
            }
        }
        Mapsize = new Vector2Int(right + PlatformMargin + 4,
            top + Mathf.Max(TopEmptyMargin, MaximumSafeRise() +
                Mathf.CeilToInt(PlayerHeight) + 5));
        // Preserve flight paths that rise above the highest platform.
        foreach (JumpArc arc in protectedJumps)
            for (int i = 0; i <= 60; i++)
            {
                Rect body = PlayerRectAt(arc, arc.duration * i / 60f);
                left = Mathf.Min(left, Mathf.FloorToInt(body.xMin));
                Mapsize.x = Mathf.Max(Mapsize.x, Mathf.CeilToInt(body.xMax) + 3);
                Mapsize.y = Mathf.Max(Mapsize.y, Mathf.CeilToInt(body.yMax) + 4);
            }
        int shift = Mathf.Max(0, left - PlatformMargin - 2);
        if (shift > 0)
        {
            platformPositions.Clear();
            foreach (Platform p in platforms)
            {
                p.position -= new Vector2Int(shift, 0);
                if (p.structureFootprint.width > 0)
                {
                    RectInt bounds = p.structureFootprint;
                    bounds.x -= shift;
                    p.structureFootprint = bounds;
                }
                platformPositions.Add(p.position);
            }
            for (int i = 0; i < protectedJumps.Count; i++)
            {
                JumpArc arc = protectedJumps[i]; arc.startX -= shift; protectedJumps[i] = arc;
            }
            for (int i = 0; i < reservedStructures.Count; i++)
            { RectInt bounds = reservedStructures[i]; bounds.x -= shift; reservedStructures[i] = bounds; }
            entryWalkwayBounds.x -= shift;
            Mapsize.x -= shift;
        }
    }

    private void PlanEnemyRules()
    {
        pendingEnemyRules.Clear();
        if (mapManager.enemySpawner == null ||
            !System.Enum.TryParse(currentNode.type.ToString(), true,
                out EnemyRoomType type)) return;
        var rules = mapManager.enemySpawner.spawnRules;
        for (int i = 0; i < rules.Count; i++)
            if (rules[i].roomType == type && rules[i].enemyPrefab != null)
                for (int j = 0; j < rules[i].count; j++)
                    pendingEnemyRules.Add(i);
    }

    // Height-indexed landing envelope, not an ellipse. Exact flight checks
    // still decide whether a candidate is valid.
    private int ReachOverlap(Platform candidate)
    {
        int count = 0;
        foreach (Platform p in reachablePlatforms)
        {
            int rise = candidate.position.y - p.position.y;
            if (rise > MaximumSafeRise()) continue;
            int gap = Mathf.Max(0, Mathf.Max(p.Bounds.xMin - candidate.Bounds.xMax,
                candidate.Bounds.xMin - p.Bounds.xMax));
            if (gap + PlayerWidth + CollisionMargin <= SafeHorizontalReach(rise))
                count++;
        }
        return count;
    }

    private float FieldWeight(Platform p, bool upper)
    {
        float nearest = float.PositiveInfinity;
        foreach (Platform anchor in mainPath)
            nearest = Mathf.Min(nearest, Vector2Int.Distance(anchor.position, p.position));
        bool preferred = nearest <= SafeHorizontalReach(0) &&
            (!upper || p.position.y >= entryTopY + MaximumSafeRise());
        float placement = preferred ? 1f : OutsidePlacementWeight;
        return placement * (0.2f + 0.5f * Mathf.Min(ReachOverlap(p), 3) / 3f +
            0.3f * DistributionNoise(p.position));
    }

    private bool TryFieldPlatform(int width, bool upper, bool loop, out Platform placed)
    {
        placed = null;
        JumpArc forward = default(JumpArc), reverse = default(JumpArc),
            second = default(JumpArc), secondReverse = default(JumpArc);
        float total = 0f;
        for (int attempt = 0; attempt < Mathf.Max(45, CandidateTries * 3); attempt++)
        {
            Platform parent = reachablePlatforms[Random.Range(0, reachablePlatforms.Count)];
            int rise = Random.Range(-MaximumSafeRise(), MaximumSafeRise() + 1);
            int gap = Random.Range(2, Mathf.Max(3, Mathf.FloorToInt(SafeHorizontalReach(rise))));
            int side = Random.value < 0.5f ? -1 : 1;
            Platform candidate = new Platform(new Vector2Int(parent.position.x +
                side * ((parent.width + width) / 2 + gap), parent.position.y + rise),
                width, Platform.PlatformType.Normal, Random.Range(2, 5),
                PlatformShape.NoiseCarved, Random.Range(1, int.MaxValue));
            if (candidate.Bounds.xMin < PlatformMargin ||
                candidate.Bounds.yMin < 2) continue;
            ExpandWorkingBounds(candidate);
            if (!CanPlaceConnected(parent, candidate, out JumpArc a) ||
                !TryFindJump(candidate, parent, out JumpArc back)) continue;
            JumpArc otherArc = default(JumpArc), otherBack = default(JumpArc);
            if (loop)
            {
                bool found = false;
                foreach (Platform other in reachablePlatforms)
                {
                    if (other == parent || !mainPath.Contains(other) || !mainPath.Contains(parent)) continue;
                    if (TryFindJump(candidate, other, out otherArc) &&
                        TryFindJump(other, candidate, out otherBack))
                    { found = true; break; }
                }
                if (!found) continue;
            }
            float weight = FieldWeight(candidate, upper);
            total += weight;
            if (weight > 0f && Random.value * total < weight)
            {
                placed = candidate; forward = a; reverse = back; second = otherArc; secondReverse = otherBack;
            }
        }
        if (placed == null) return false;
        AddPlatform(placed, false);
        protectedJumps.Add(forward);
        protectedJumps.Add(reverse);
        if (loop) { protectedJumps.Add(second); protectedJumps.Add(secondReverse); }
        return true;
    }

    private bool TryAddLoop()
    {
        return TryFieldPlatform(Random.Range(6, 11), false, true, out Platform ignored);
    }

    private string ChooseStructure()
    {
        string[] kinds = { "Camp", "Outpost", "Storage", "Mineshaft", "Stronghold", "Treasury" };
        int[] weights;
        switch (currentNode.type)
        {
            case MapTree.NodeType.hard: weights = new[] {25,30,10,20,15,0}; break;
            case MapTree.NodeType.elite: weights = new[] {5,15,5,10,50,15}; break;
            case MapTree.NodeType.reward: weights = new[] {0,0,40,10,0,50}; break;
            default: weights = new[] {50,20,20,8,2,0}; break;
        }
        int roll = Random.Range(0, 100);
        for (int i = 0; i < weights.Length; i++)
        { roll -= weights[i]; if (roll < 0) return kinds[i]; }
        return kinds[0];
    }

    private bool IntersectsStructureReservation(RectInt bounds)
    {
        foreach (RectInt reservation in reservedStructures)
            if (reservation.Overlaps(bounds)) return true;
        return false;
    }

    // An independent template is a group of solid tile platforms, not a
    // decoration attached to a pre-existing shelf. All members are tentative
    // until the complete footprint and every connection have been checked.
    private bool TryPlaceStructure(string kind, int width, int group, out Platform anchor)
    {
        anchor = null;
        int shelfWidth = Mathf.Max(6, width / 2);
        int rise = Mathf.Max(1, Mathf.Min(MaximumSafeRise(), EffectiveMinPlatformRise() + 1));
        int gap = Mathf.Max(2, Mathf.Min(5, Mathf.FloorToInt(SafeHorizontalReach(rise) * 0.35f)));
        for (int attempt = 0; attempt < Mathf.Max(40, CandidateTries * 2); attempt++)
        {
            Platform parent = reachablePlatforms[Random.Range(0, reachablePlatforms.Count)];
            int side = Random.value < 0.5f ? -1 : 1;
            int dy = Random.Range(0, MaximumSafeRise() + 1);
            int separation = Random.Range(2, Mathf.Max(3, Mathf.FloorToInt(SafeHorizontalReach(dy) * 0.75f)));
            Vector2Int pos = parent.position + new Vector2Int(side *
                ((parent.width + width) / 2 + separation), dy);
            Platform first = new Platform(pos, width, Platform.PlatformType.Normal,
                3, PlatformShape.Solid);
            // Each type has a distinct secondary shelf/block arrangement.
            int offset = (width + shelfWidth) / 2 + gap;
            int secondRise = kind == "Stronghold" || kind == "Storage" ||
                kind == "Treasury" ? 0 : rise;
            Platform second = new Platform(pos + new Vector2Int(side * offset, secondRise),
                shelfWidth, Platform.PlatformType.Normal, kind == "Outpost" ? 5 : 3,
                PlatformShape.Solid);
            List<Platform> parts = new List<Platform> { first, second };
            if (kind == "Outpost" || kind == "Mineshaft" || kind == "Stronghold")
            {
                int thirdRise = kind == "Stronghold" ? 0 : rise;
                Platform third = new Platform(second.position +
                    new Vector2Int(side * (shelfWidth + gap), thirdRise),
                    shelfWidth, Platform.PlatformType.Normal, 3, PlatformShape.Solid);
                parts.Add(third);
            }
            // Stronghold: a continuous solid bridge joins the two outer pads.
            if (kind == "Stronghold")
            {
                int xMin = side > 0 ? first.Bounds.xMax : second.Bounds.xMax;
                int xMax = side > 0 ? second.Bounds.xMin : first.Bounds.xMin;
                if (xMax > xMin)
                {
                    // Walking connection is verified by continuous top tiles,
                    // rather than treating the narrow bridge as a jump target.
                    Platform bridge = new Platform(new Vector2Int(xMin + (xMax - xMin) / 2,
                        first.position.y), xMax - xMin, Platform.PlatformType.Normal, 1);
                    parts.Add(bridge);
                }
            }
            int left = int.MaxValue, right = int.MinValue, bottom = int.MaxValue, top = int.MinValue;
            foreach (Platform part in parts)
            {
                ExpandWorkingBounds(part);
                left = Mathf.Min(left, part.Bounds.xMin);
                right = Mathf.Max(right, part.Bounds.xMax);
                bottom = Mathf.Min(bottom, part.Bounds.yMin);
                top = Mathf.Max(top, part.Bounds.yMax);
            }
            RectInt area = new RectInt(left, bottom, right-left,
                top-bottom + Mathf.CeilToInt(PlayerHeight + CollisionMargin) + 2);
            Mapsize.y = Mathf.Max(Mapsize.y, area.yMax + TopEmptyMargin + 2);
            if (left < PlatformMargin || bottom < 2 ||
                IntersectsStructureReservation(area) || area.Overlaps(entryWalkwayBounds))
                continue;
            if (Random.value > Mathf.Clamp01(FieldWeight(first, false))) continue;
            bool clear = true;
            foreach (Platform existing in platforms)
            {
                RectInt occupied = existing.Bounds;
                occupied.yMax += Mathf.CeilToInt(PlayerHeight + CollisionMargin);
                if (area.Overlaps(occupied)) { clear = false; break; }
            }
            if (!clear) continue;
            foreach (Platform part in parts)
                if (!IsInsideRoom(part) || !HasClearSpace(part) ||
                    BlocksProtectedJump(part)) { clear = false; break; }
            if (!clear) continue;
            // Validate with the complete proposed geometry present. Roll back
            // the temporary collection on every rejection.
            platforms.AddRange(parts);
            List<JumpArc> arcs = new List<JumpArc>();
            if (TryFindJump(parent, first, out JumpArc a) &&
                TryFindJump(first, parent, out JumpArc b))
            { arcs.Add(a); arcs.Add(b); }
            else clear = false;
            for (int i = 1; clear && i < parts.Count; i++)
            {
                if (kind == "Stronghold" && (i == 1 || i == 3)) continue;
                Platform from = parts[i-1], to = parts[i];
                if (TryFindJump(from, to, out JumpArc f) &&
                    TryFindJump(to, from, out JumpArc back))
                { arcs.Add(f); arcs.Add(back); }
                else clear = false;
            }
            platforms.RemoveRange(platforms.Count - parts.Count, parts.Count);
            if (!clear) continue;
            foreach (Platform part in parts)
            {
                part.structureGroup = group;
                AddPlatform(part, false);
            }
            first.structureKind = kind;
            first.structureFootprint = area;
            reservedStructures.Add(area);
            protectedJumps.AddRange(arcs);
            if (kind == "Stronghold" || kind == "Treasury")
                second.elements.Add(Platform.PlatformElement.Item);
            anchor = first;
            return true;
        }
        return false;
    }

    private void AddEncounterTerrain()
    {
        int cursor = 0, group = 0;
        while (cursor < pendingEnemyRules.Count)
        {
            int count = Mathf.Min(4, pendingEnemyRules.Count - cursor);
            string kind = Random.value < StructureChance ? ChooseStructure() : null;
            int width = Mathf.Max(10, count * 4 + 4);
            Platform p = null;
            if (kind != null && !TryPlaceStructure(kind, width, ++group, out p))
                Debug.LogWarning("RoomMaker: no valid footprint for " + kind + ".", this);
            if (p == null && !TryFieldPlatform(width, false, false, out p))
            {
                p = mainPath[0];
                foreach (Platform candidate in mainPath)
                    if (candidate.type == Platform.PlatformType.Normal && candidate != mainPath[0] &&
                        candidate.enemyRuleSlots.Count == 0) { p = candidate; break; }
                Debug.LogWarning("RoomMaker: encounter shelf fallback; spacing may be reduced.", this);
            }
            if (!p.elements.Contains(Platform.PlatformElement.Enemy))
                p.elements.Add(Platform.PlatformElement.Enemy);
            for (int i = 0; i < count; i++)
                p.enemyRuleSlots.Add(pendingEnemyRules[cursor++]);
        }
        if (currentNode.type == MapTree.NodeType.reward)
        {
            Platform reward;
            if (TryPlaceStructure(ChooseStructure(), 10, ++group, out reward) ||
                TryFieldPlatform(10, true, false, out reward))
                if (!reward.elements.Contains(Platform.PlatformElement.Item))
                    reward.elements.Add(Platform.PlatformElement.Item);
        }
    }

    private void BuildEntryRoute()
    {
        int exits = currentNode.connections == null ? 0 : currentNode.connections.Count;
        int margin = Mathf.Max(2, PlatformMargin);
        int padWidth = Mathf.Max(8, DoorPlatformWidth,
            Mathf.CeilToInt(PlayerWidth + CollisionMargin * 2f + 3f));
        int startWidth = Mathf.Max(StartPlatformWidth, padWidth);
        int walkwayWidth = startWidth + exits * padWidth;

        // Reserve a full-width launch corridor BESIDE the doorway strip.
        // Without this, the entry headroom and thick ascending platforms
        // fight for the same space and rooms end up with doors only.
        int launchCorridor = Mathf.Max(20,
            Mathf.CeilToInt(SafeHorizontalReach(0f) * 0.95f) + 5);
        Mapsize.x = Mathf.Max(Mapsize.x,
            walkwayWidth + 2 * margin + launchCorridor + 4);
        entryTopY = Mathf.Max(5, margin);

        entryRouteDirection = 1;
        int cursor = margin + 2;
        int firstX = cursor;
        for (int i = 0; i <= exits; i++)
        {
            int width = i == 0 ? startWidth : padWidth;
            Platform p = new Platform(new Vector2Int(cursor + width / 2, entryTopY),
                width, Platform.PlatformType.Normal, 3, PlatformShape.Solid);
            if (i > 0)
            {
                p.type = Platform.PlatformType.Door;
                p.targetNode = currentNode.connections[i - 1];
            }
            AddPlatform(p, true);
            cursor += width;
        }

        // Reserving the headroom above this entire strip means that adding
        // overhead blocks cannot invalidate any of the guaranteed walking links.
        entryWalkwayBounds = new RectInt(firstX, entryTopY + 1,
            walkwayWidth, Mathf.CeilToInt(PlayerHeight + CollisionMargin));
    }

    private bool CanPlaceConnected(Platform parent, Platform candidate, out JumpArc arc)
    {
        arc = default(JumpArc);
        if (!IsInsideRoom(candidate) || !HasClearSpace(candidate) ||
            !RespectsVerticalSpacing(candidate) ||
            !KeepsEntryWalkwayClear(candidate) ||
            BlocksProtectedJump(candidate) || IntersectsStructureReservation(candidate.Bounds))
            return false;

        return TryFindJump(parent, candidate, out arc);
    }

    // A nearby higher/lower platform must feel like a new jump, not an
    // almost touching shelf. Same-level ledges are allowed: they can form
    // separate stepping stones or be merged into a single wide terrace.
    private int MaximumSafeRise()
    {
        float singleRise = movement.jumpVelocity * movement.jumpVelocity /
            (2f * movement.gravity);
        float maximumRise = singleRise * movement.maxJumpCount *
            JumpSafetyFactor;
        int configuredLimit = movement.maxJumpCount > 1
            ? (MaxDoubleJumpRise <= 0 ? int.MaxValue : MaxDoubleJumpRise)
            : MaxJumpHeight;
        return Mathf.Max(1, Mathf.FloorToInt(Mathf.Min(
            configuredLimit, maximumRise)));
    }

    private int EffectiveMinPlatformRise()
    {
        // Clamp required rise to the baseline run + two-jump reach.
        // A designer setting must not make upward generation impossible.
        return Mathf.Clamp(MinPlatformHeight, 1, MaximumSafeRise());
    }

    private bool RespectsVerticalSpacing(Platform candidate,
        Platform ignoredA = null, Platform ignoredB = null)
    {
        RectInt candidateBounds = candidate.Bounds;
        foreach (Platform existing in platforms)
        {
            if (existing == ignoredA || existing == ignoredB)
                continue;

            RectInt existingBounds = existing.Bounds;
            int horizontalGap = Mathf.Max(0, Mathf.Max(
                candidateBounds.xMin - existingBounds.xMax,
                existingBounds.xMin - candidateBounds.xMax));

            if (horizontalGap > VerticalSpacingCheckDistance)
                continue;

            int topDifference = Mathf.Abs(
                candidate.position.y - existing.position.y);
            if (topDifference > 0 &&
                topDifference < EffectiveMinPlatformRise())
                return false;

            // Count empty tile rows between bounding rectangles.
            if (candidateBounds.yMin >= existingBounds.yMax)
            {
                if (candidateBounds.yMin - existingBounds.yMax <
                    MinVerticalClearance)
                    return false;
            }
            else if (existingBounds.yMin >= candidateBounds.yMax)
            {
                if (existingBounds.yMin - candidateBounds.yMax <
                    MinVerticalClearance)
                    return false;
            }
        }
        return true;
    }

    private bool KeepsEntryWalkwayClear(Platform candidate)
    {
        RectInt b = candidate.Bounds;
        // Conservatively preserve the ground-level player corridor. This
        // includes the player's HEAD, not only their feet.
        return !b.Overlaps(entryWalkwayBounds);
    }

    private void FillEmptySpace(RoomLayoutType layout)
    {
        // The main route is fully secured BEFORE optional terrain is considered.
        // Rather than filling the room uniformly, use a hard minimum footprint
        // separation and pick a few physically reachable candidates based on:
        // 60% long-jump preference, 25% sparse-sector coverage, 15% Perlin field.
        int extraCount = CalculateOptionalPlatformBudget(layout);
        for (int i = 0; i < extraCount; i++)
        {
            Platform best = null;
            JumpArc bestArc = default(JumpArc);
            float bestScore = float.NegativeInfinity;
            bool tryMergeShelf = MaxMergeHorizontalGap > 0 &&
                Random.value < OptionalMergeShelfChance;

            int attempts = Mathf.Max(8, CandidateTries) * 3;
            for (int attempt = 0; attempt < attempts; attempt++)
            {
                Platform parent = reachablePlatforms[
                    Random.Range(0, reachablePlatforms.Count)];
                int side = Random.value < 0.5f ? -1 : 1;
                int width = Random.Range(
                    Mathf.Max(5, NormalPlatformMinWidth),
                    Mathf.Max(9, NormalPlatformMaxWidth + 6) + 1);
                int thickness = Random.Range(3, 8);

                int rise;
                if (tryMergeShelf && Random.value < 0.50f)
                {
                    rise = 0;
                }
                else
                {
                    int minRise = EffectiveMinPlatformRise();
                    rise = Random.value < 0.70f
                        ? Random.Range(minRise, MaximumSafeRise() + 1)
                        : -Random.Range(minRise, Mathf.Max(minRise + 1, 7));
                }

                float safeReach = SafeHorizontalReach(rise);
                bool mergeable = tryMergeShelf && rise == 0;
                int gap = SampleOptionalHorizontalGap(safeReach, mergeable);
                if (gap < 0)
                    continue;

                // Keep a clear horizontal flight corridor when not merging.
                // RectInt bounds include the entire height of a thick block.
                int dx = (parent.width + width) / 2 + gap;
                Platform candidate = new Platform(
                    new Vector2Int(parent.position.x + side * dx,
                        parent.position.y + rise),
                    width, Platform.PlatformType.Normal, thickness,
                    RandomShape(), Random.Range(1, int.MaxValue));

                if (!CanPlaceConnected(parent, candidate, out JumpArc arc))
                    continue;
                if (!RespectsOptionalDiskSpacing(candidate, parent, mergeable))
                    continue;

                // Values are normalized before weighting. The noise is a
                // variation signal, NOT permission to break a valid jump.
                float jump = OptionalJumpWeight(parent, candidate, arc);
                float empty = Mathf.Clamp01(CoverageScore(candidate) / 27f);
                float noise = DistributionNoise(candidate.position);
                float noiseWeight = Mathf.Clamp(DistributionNoiseWeight, 0f, 0.30f);
                float baseWeight = 1f - noiseWeight;
                float score = baseWeight * (
                    0.60f / 0.85f * jump +
                    0.25f / 0.85f * empty) + noiseWeight * noise;

                // A small amount of controlled merging creates broad terraces,
                // but it never overrides physical or clearance requirements.
                if (mergeable && gap <= MaxMergeHorizontalGap)
                    score += 0.07f;
                score -= NearbyPlatformCrowdingPenalty(candidate, parent) * 0.01f;
                score += Random.value * 0.015f;

                if (score > bestScore)
                {
                    bestScore = score;
                    best = candidate;
                    bestArc = arc;
                }
            }

            // Extra platforms are OPTIONAL. If no candidate can be reached
            // safely, the finished main route and all its exits remain valid.
            if (best == null)
                continue;

            AddPlatform(best, false);
            protectedJumps.Add(bestArc);
        }
    }

    // Poisson-disk-like hard-core distance check for varied-size rectangles.
    // Unlike checking only centre points, this uses closest RECTANGLE edges,
    // so a long platform cannot overlap the clearance of a tiny one.
    private bool RespectsOptionalDiskSpacing(
        Platform candidate, Platform parent, bool allowMergeShelf)
    {
        RectInt b = candidate.Bounds;
        float minDistance = Mathf.Max(1, OptionalMinEdgeDistance);
        float minimumSquared = minDistance * minDistance;

        foreach (Platform other in platforms)
        {
            if (allowMergeShelf && other == parent &&
                other.position.y == candidate.position.y)
                continue;

            RectInt a = other.Bounds;
            float gapX = Mathf.Max(0f, Mathf.Max(
                a.xMin - b.xMax, b.xMin - a.xMax));
            float gapY = Mathf.Max(0f, Mathf.Max(
                a.yMin - b.yMax, b.yMin - a.yMax));
            if (gapX * gapX + gapY * gapY < minimumSquared)
                return false;
        }
        return true;
    }

    // Low-frequency noise is smooth across broad room regions. It only
    // affects ranking among candidates that already passed jump validation.
    private float DistributionNoise(Vector2Int position)
    {
        float scale = Mathf.Max(0.005f, DistributionNoiseScale);
        float seedX = DistributionNoiseSeed * 0.1271f;
        float seedY = DistributionNoiseSeed * 0.1927f;
        return Mathf.Clamp01(Mathf.PerlinNoise(
            (position.x + densityNoiseOffsetX + seedX) * scale,
            (position.y + densityNoiseOffsetY + seedY) * scale));
    }

    private int CalculateOptionalPlatformBudget(RoomLayoutType layout)
    {
        int margin = Mathf.Max(2, PlatformMargin);
        float width = Mathf.Max(0, Mapsize.x - margin * 2);
        float height = Mathf.Max(0, Mapsize.y - margin * 2);
        float availableArea = width * height;

        // Each established block occupies not only solid tiles but also a
        // small envelope of playable air above and below it.
        foreach (Platform p in platforms)
        {
            availableArea -= p.width *
                (p.thickness + PlayerHeight + MinVerticalClearance + 2f);
        }
        availableArea -= entryWalkwayBounds.width * entryWalkwayBounds.height;
        availableArea = Mathf.Max(0f, availableArea);

        // Clamp old serialized 480-type settings so existing scenes don't
        // silently revert to the over-crowded generator.
        float areaPerPlatform = Mathf.Max(1400, ExtraPlatformAreaPerNode);
        int areaBudget = Mathf.FloorToInt(
            availableArea / areaPerPlatform * OptionalPlatformDensity);

        int exits = currentNode.connections == null
            ? 0 : currentNode.connections.Count;
        int climbCount = Mathf.Max(0, mainPath.Count - (exits + 1));
        int routeBudget = Mathf.CeilToInt(climbCount * 0.30f);
        int count = Mathf.Min(areaBudget, routeBudget);
        if (layout == RoomLayoutType.Branch && count > 0)
            count += 1;

        return Mathf.Clamp(count, 0, Mathf.Min(MaxExtraPlatforms, 8));
    }

    // Maximum safe horizontal travel at the requested landing elevation,
    // using RUN speed and up to TWO baseline jumps. The actual jump trajectory
    // and all solid collisions are checked separately in TryFindJump.
    private float SafeHorizontalReach(float rise)
    {
        if(graphMotion==null)return SafeHorizontalReachUncached(rise);
        var key=(rise,movement.jumpVelocity,movement.gravity,movement.walkSpeed,
            movement.runMultiplier,movement.maxJumpCount,(float)MaxJumpDistance,JumpSafetyFactor);
        if(graphMotion.Reach.TryGetValue(key,out float value))
        {currentGraphReport.ReachCacheHits++;return value;}
        currentGraphReport.ReachCacheMisses++;
        value=SafeHorizontalReachUncached(rise);
        graphMotion.Reach[key]=value;return value;
    }

    private float SafeHorizontalReachUncached(float rise)
    {
        if (movement.jumpVelocity <= 0f || movement.gravity <= 0f)
            return 0f;

        float longest = SolveLandingTime(rise, -1f);
        if (movement.maxJumpCount >= 2)
        {
            float apex = movement.jumpVelocity / movement.gravity;
            for (int i = 0; i < 5; i++)
            {
                float secondAt = apex * (0.55f + 0.23f * i);
                longest = Mathf.Max(longest, SolveLandingTime(rise, secondAt));
            }
        }

        // MaxJumpDistance is retained as a PER-JUMP designer limit. An
        // unmodified double jump may traverse up to twice that distance.
        float designerCap = Mathf.Max(1, MaxJumpDistance) *
            movement.maxJumpCount;
        return Mathf.Min(designerCap,
            longest * movement.RunSpeed * JumpSafetyFactor);
    }

    // Descending crossing time of the target ledge's top surface. A second
    // airborne jump RESETS vertical speed (matching Playercontroller).
    private float SolveLandingTime(float rise, float secondJumpTime)
    {
        if(graphMotion==null)return SolveLandingTimeUncached(rise,secondJumpTime);
        var key=(rise,secondJumpTime,movement.jumpVelocity,movement.gravity);
        if(graphMotion.LandingTimes.TryGetValue(key,out float value))
        {currentGraphReport.LandingCacheHits++;return value;}
        currentGraphReport.LandingCacheMisses++;
        value=SolveLandingTimeUncached(rise,secondJumpTime);
        graphMotion.LandingTimes[key]=value;return value;
    }

    private float SolveLandingTimeUncached(float rise,float secondJumpTime)
    {
        float v = movement.jumpVelocity;
        float g = movement.gravity;
        if (v <= 0f || g <= 0f) return 0f;
        if (secondJumpTime < 0f)
        {
            float d = v * v - 2f * g * rise;
            return d < 0f ? 0f : (v + Mathf.Sqrt(d)) / g;
        }

        // The second jump preserves current height but resets vertical speed.
        float firstHeight = v * secondJumpTime -
            0.5f * g * secondJumpTime * secondJumpTime;
        float d2 = v * v - 2f * g * (rise - firstHeight);
        if (d2 < 0f) return 0f;
        return secondJumpTime + (v + Mathf.Sqrt(d2)) / g;
    }

    private int SampleOptionalHorizontalGap(float safeReach, bool mergeShelf)
    {
        // Body width plus safety margins consume horizontal travel even
        // when the apparent gap between two ledges is small.
        float bodySpan = PlayerWidth + CollisionMargin * 2f;
        int maxGap = Mathf.FloorToInt(safeReach - bodySpan - 0.25f);
        if (maxGap < 1)
            return -1;

        if (mergeShelf)
            return Random.Range(1,
                Mathf.Min(maxGap, MaxMergeHorizontalGap) + 1);

        float ratio = Random.value < LongJumpCandidateChance
            ? Random.Range(Mathf.Max(0.5f, PreferredOptionalJumpRatio - 0.12f),
                Mathf.Min(0.98f, PreferredOptionalJumpRatio + 0.12f))
            : Random.Range(0.30f, 0.78f);

        return Mathf.Clamp(Mathf.RoundToInt(safeReach * ratio - bodySpan),
            1, maxGap);
    }

    private float OptionalJumpWeight(Platform parent, Platform candidate,
        JumpArc arc)
    {
        float reachable = SafeHorizontalReach(
            candidate.position.y - parent.position.y);
        if (reachable <= 0.01f)
            return 0f;

        RectInt a = parent.Bounds;
        RectInt b = candidate.Bounds;
        float gap = Mathf.Max(0f,
            Mathf.Max(b.xMin - a.xMax, a.xMin - b.xMax));
        // The horizontal gap (plus a player-width safety allowance) is the
        // challenge perceived by the player, not the centre-to-centre span.
        float requiredReach = gap + PlayerWidth + CollisionMargin * 2f;
        float fraction = requiredReach / reachable;
        float deviation = (fraction - PreferredOptionalJumpRatio) / 0.16f;

        // Gaussian peak near the desired fraction; trivial jumps get
        // exponentially small scores. An arc MUST already be valid.
        return Mathf.Exp(-0.5f * deviation * deviation);
    }

    private float NearbyPlatformCrowdingPenalty(Platform candidate,
        Platform parent)
    {
        float penalty = 0f;
        RectInt b = candidate.Bounds;
        foreach (Platform other in platforms)
        {
            if (other == parent)
                continue;
            RectInt a = other.Bounds;
            float horizontalGap = Mathf.Max(0f,
                Mathf.Max(b.xMin - a.xMax, a.xMin - b.xMax));
            float verticalDifference = Mathf.Abs(
                other.position.y - candidate.position.y);

            if (horizontalGap < 4f && verticalDifference < 7f)
                penalty += (4f - horizontalGap) * 4f;
        }
        return penalty;
    }

    // Merge only platforms whose top rows are on the SAME elevation.
    // A merge can only add solid geometry, so test it against ALL previously
    // protected jump arcs and the entry walkway before committing.
    private void MergeNearbyPlatforms()
    {
        int exits = currentNode.connections == null
            ? 0 : currentNode.connections.Count;
        int reservedEntryCount = exits + 1;
        int mergedCount = 0;
        int mergeLimit = Mathf.Min(MaxMergesPerRoom, 2);

        for (int i = reservedEntryCount;
            i < platforms.Count && mergedCount < mergeLimit; i++)
        {
            Platform first = platforms[i];
            if (first.type == Platform.PlatformType.Door)
                continue;

            bool didMerge = false;
            for (int j = reservedEntryCount; j < platforms.Count; j++)
            {
                Platform second = platforms[j];
                if (second == first ||
                    second.type == Platform.PlatformType.Door ||
                    (mainPath.Contains(first) && mainPath.Contains(second)))
                    continue;

                if (first.position.y != second.position.y ||
                    Random.value >= Mathf.Min(PlatformMergeChance, 0.20f))
                    continue;

                RectInt a = first.Bounds;
                RectInt b = second.Bounds;
                int horizontalGap = Mathf.Max(0, Mathf.Max(
                    a.xMin - b.xMax, b.xMin - a.xMax));
                if (horizontalGap > MaxMergeHorizontalGap)
                    continue;

                int xMin = Mathf.Min(a.xMin, b.xMin);
                int xMax = Mathf.Max(a.xMax, b.xMax);
                int width = xMax - xMin;
                if (width > MaxMergedPlatformWidth)
                    continue;

                // Both originals fit inside the combined solid rectangle.
                // The final shape is carved inward *after* validating that
                // larger solid, therefore it cannot add hidden collisions.
                Platform united = new Platform(
                    new Vector2Int(xMin + width / 2, first.position.y),
                    width, Platform.PlatformType.Normal,
                    Mathf.Max(first.thickness, second.thickness),
                    PlatformShape.Solid);

                if (!IsInsideRoom(united) ||
                    !ClearExcept(united, first, second) ||
                    !RespectsVerticalSpacing(united, first, second) ||
                    !KeepsEntryWalkwayClear(united) ||
                    BlocksProtectedJump(united))
                    continue;

                // Keep the main-path object when one is involved. This
                // preserves the platform references used to place doors.
                Platform keep = mainPath.Contains(first) ? first :
                    mainPath.Contains(second) ? second : first;
                Platform remove = keep == first ? second : first;

                keep.position = united.position;
                keep.width = united.width;
                keep.thickness = united.thickness;
                keep.shape = Random.value < 0.8f
                    ? PlatformShape.NoiseCarved : PlatformShape.InnerArch;
                keep.noiseSeed = Random.Range(1, int.MaxValue);

                platforms.Remove(remove);
                reachablePlatforms.Remove(remove);
                platformPositions.Remove(remove.position);
                mergedCount++;
                didMerge = true;
                break;
            }

            if (didMerge)
            {
                // Collection indices changed; revisit the affected area.
                i = reservedEntryCount - 1;
            }
        }

        // Public platformPositions must reflect the merged geometry.
        platformPositions.Clear();
        foreach (Platform p in platforms)
            platformPositions.Add(p.position);
    }

    private bool ClearExcept(Platform candidate,
        Platform ignoredA, Platform ignoredB)
    {
        RectInt bounds = candidate.Bounds;
        int horizontalPadding = Mathf.CeilToInt(
            PlayerWidth * 0.5f + CollisionMargin);
        bounds.xMin -= horizontalPadding;
        bounds.xMax += horizontalPadding;
        bounds.yMin -= 1;
        bounds.yMax += Mathf.CeilToInt(PlayerHeight + CollisionMargin);
        foreach (Platform existing in platforms)
        {
            if (existing == ignoredA || existing == ignoredB)
                continue;
            if (bounds.Overlaps(existing.Bounds))
                return false;
        }
        return true;
    }

    private PlatformShape RandomShape()
    {
        // The rectangle is a safety footprint. The resulting visual terrain
        // is carved INWARD, mostly with pixel-grid noise.
        int roll = Random.Range(0, 100);
        if (roll < 52) return PlatformShape.NoiseCarved;
        if (roll < 61) return PlatformShape.Solid;
        if (roll < 70) return PlatformShape.Tapered;
        if (roll < 77) return PlatformShape.LeftStep;
        if (roll < 84) return PlatformShape.RightStep;
        if (roll < 91) return PlatformShape.InnerArch;
        if (roll < 96) return PlatformShape.LeftNotch;
        return PlatformShape.RightNotch;
    }

    private float CoverageScore(Platform candidate)
    {
        int cols = Mathf.Max(2, CoverageColumns);
        int rows = Mathf.Max(2, CoverageRows);
        int column = Mathf.Clamp(candidate.position.x * cols /
            Mathf.Max(1, Mapsize.x), 0, cols - 1);
        int row = Mathf.Clamp(candidate.position.y * rows /
            Mathf.Max(1, Mapsize.y), 0, rows - 1);

        int sectorCount = 0;
        float nearest = 30f;
        foreach (Platform p in platforms)
        {
            int c = Mathf.Clamp(p.position.x * cols / Mathf.Max(1, Mapsize.x),
                0, cols - 1);
            int r = Mathf.Clamp(p.position.y * rows / Mathf.Max(1, Mapsize.y),
                0, rows - 1);
            if (c == column && r == row)
                sectorCount++;
            nearest = Mathf.Min(nearest,
                Vector2Int.Distance(candidate.position, p.position));
        }

        // High score for underpopulated sectors; the nearest-neighbour
        // term discourages blocks from clustering in one small patch.
        return 18f / (1f + sectorCount) + Mathf.Min(24f, nearest) * 0.4f;
    }

    private void AddPlatform(Platform p, bool isMain)
    {
        platforms.Add(p);
        reachablePlatforms.Add(p);
        platformPositions.Add(p.position);
        if (isMain)
            mainPath.Add(p);
    }

    private bool IsInsideRoom(Platform p)
    {
        RectInt b = p.Bounds;
        return b.xMin >= PlatformMargin &&
            b.xMax <= Mapsize.x - PlatformMargin &&
            b.yMin >= FloorClearanceRow &&
            b.yMax <= Mapsize.y - PlatformMargin - 2;
    }

    private bool HasClearSpace(Platform candidate)
    {
        RectInt bounds = candidate.Bounds;
        bounds.xMin -= Mathf.CeilToInt(PlayerWidth * 0.5f + CollisionMargin);
        bounds.xMax += Mathf.CeilToInt(PlayerWidth * 0.5f + CollisionMargin);
        bounds.yMin -= 1;
        bounds.yMax += Mathf.CeilToInt(PlayerHeight + CollisionMargin);

        foreach (Platform other in platforms)
            if (bounds.Overlaps(other.Bounds))
                return false;
        return true;
    }

    private bool TryFindJump(Platform from, Platform to, out JumpArc arc)
    {
        arc = default(JumpArc);
        if (from == to) return false;
        foreach (var a in RoomTerrainGeometry.Surfaces(from))
            foreach (var b in RoomTerrainGeometry.Surfaces(to))
                if (TrySurfaceJump(from, a, to, b, out arc)) return true;
        return false;
    }

    // Same-platform jumps are allowed for adjacent terrain surface segments.
    private bool TrySurfaceJump(Platform from, RoomTerrainGeometry.Surface a,
        Platform to, RoomTerrainGeometry.Surface b, out JumpArc arc)
    {
        if (graphCollision == null || graphCollision.JumpResults == null)
            return TrySurfaceJumpUncached(from,a,to,b,out arc);
        var key = (graphCollision.State,from,from.position,to,to.position,
            a.MinX,a.MaxX,a.TopY,b.MinX,b.MaxX,b.TopY);
        if(graphCollision.JumpResults.TryGetValue(key,out var saved))
        {
            currentGraphReport.JumpCacheHits++;
            arc=saved.arc;return saved.ok;
        }
        currentGraphReport.JumpCacheMisses++;
        bool ok=TrySurfaceJumpUncached(from,a,to,b,out arc);
        // Bounded attempt-local cache; never rely on a hash alone.
        if(graphCollision.JumpResults.Count>=32768)graphCollision.JumpResults.Clear();
        graphCollision.JumpResults[key]=(ok,arc);
        return ok;
    }

    private bool TrySurfaceJumpUncached(Platform from, RoomTerrainGeometry.Surface a,
        Platform to, RoomTerrainGeometry.Surface b, out JumpArc arc,bool preferHigh=false,
        List<JumpArc> alternatives=null,int alternativeLimit=1)
    {
        arc = default(JumpArc);
        if (movement.walkSpeed <= 0f || movement.jumpVelocity <= 0f || movement.gravity <= 0f)
            return false;
        float rise = b.TopY - a.TopY;
        if (rise > MaximumSafeRise()) return false;
        float half = PlayerWidth * .5f + CollisionMargin;
        float aMin = a.MinX + half, aMax = a.MaxX - half;
        float bMin = b.MinX + half, bMax = b.MaxX - half;
        if (aMin >= aMax || bMin >= bMax) return false;
        float gap = Mathf.Max(0f, Mathf.Max(a.MinX - b.MaxX, b.MinX - a.MaxX));
        float safeReach = SafeHorizontalReach(rise);
        if (gap > safeReach) return false;
        float ac = (aMin + aMax) * .5f, bc = (bMin + bMax) * .5f;
        float nearA = Mathf.Clamp(bc, aMin, aMax), nearB = Mathf.Clamp(ac, bMin, bMax);
        float[] takeoffs = { nearA, ac, (nearA + ac) * .5f, aMin, aMax };
        float[] landings = { nearB, bc, (nearB + bc) * .5f, bMin, bMax };
        int takeoffCount=takeoffs.Length,landingCount=landings.Length;
        if(graphMotion!=null)
        {
            takeoffCount=CompactJumpPoints(takeoffs);landingCount=CompactJumpPoints(landings);
            currentGraphReport.DuplicateEndpoints+=10-takeoffCount-landingCount;
        }
        float apex = movement.jumpVelocity / movement.gravity;
        int modes = movement.maxJumpCount >= 2 ? 6 : 1;
        // Apex-adjacent reset first in rescue; original order otherwise.
        bool found=false;
        for (int order = 0; order < modes; order++)
        {
            int mode=preferHigh&&modes==6?
                (order==0?3:order==1?2:order==2?4:order==3?1:order==4?5:0):order;
            float secondAt = mode == 0 ? -1f : apex * (.55f + (mode - 1) * .23f);
            if (secondAt >= 2f * apex) continue;
            float duration = SolveLandingTime(rise, secondAt);
            if (duration <= .1f) continue;
            MotionSamples samples=null;
            bool modeFound=false;
            for(int i=0;i<takeoffCount&&!modeFound;i++)
                for(int j=0;j<landingCount;j++)
                {
                    float x=takeoffs[i],y=landings[j];
                    float vx = (y - x) / duration;
                    if (Mathf.Abs(vx) > movement.RunSpeed * JumpSafetyFactor ||
                        Mathf.Abs(y - x) > safeReach) continue;
                    var proposed = new JumpArc(x, vx, duration, a.TopY + 1f,
                        secondAt, movement.jumpVelocity, movement.gravity);
                    if(graphMotion!=null)
                    {
                        if(samples==null)samples=GetMotionSamples(proposed);
                        currentGraphReport.MotionArcTrials++;
                    }
                    if (!JumpIsClear(proposed, from, to,samples)) continue;
                    if(alternatives==null){arc=proposed;return true;}
                    if(!found)arc=proposed;
                    found=true;
                    alternatives.Add(proposed);
                    if(alternatives.Count>=alternativeLimit)return true;
                    modeFound=true;break;
                }
        }
        return found;
    }

    // Check the ACTUAL pixel geometry, including the player's head, along
    // both jump segments. Each accepted path is preserved for later platforms.
    private bool JumpIsClear(JumpArc arc, Platform from, Platform to,MotionSamples samples)
    {
        int steps = Mathf.Max(60, Mathf.CeilToInt(arc.duration / 0.025f));
        var index=graphCollision;
        bool testTo=index==null||!index.Members.Contains(to);
        bool testFrom=index==null||!index.Members.Contains(from);
        float half=PlayerWidth*.5f+CollisionMargin;
        for (int i = 0; i <= steps; i++)
        {
            Rect body;
            if(samples==null)body=PlayerRectAt(arc,arc.duration*i/steps);
            else
            {
                // Fill only samples actually reached; many failed arcs
                // collide early. Use the original absolute-Y expression
                // and Rect height, not relative displacement + startY.
                if(i>=samples.Filled)
                {
                    float time=arc.duration*i/steps;
                    samples.Times[i]=time;
                    samples.Bodies[i]=PlayerRectAt(arc,time);
                    samples.Filled=i+1;
                    currentGraphReport.MotionSamplesBuilt++;
                }
                body=samples.Bodies[i];
                float x=arc.startX+arc.velocityX*samples.Times[i];
                float left=x-half,right=x+half;
                body.x=left;body.width=right-left;
                currentGraphReport.MotionSamplesUsed++;
            }
            if (body.xMin < 1f || body.xMax > Mapsize.x - 1f ||
                body.yMin < floorTileY + 1f || body.yMax > Mapsize.y - 2f)
                return false;

            if (index != null)
            {
                // Membership is constant throughout a flight test.
                if (IndexedBodyHits(body,index.Solids) ||
                    (testTo && IntersectsPlatform(body,to)) ||
                    (testFrom && IntersectsPlatform(body,from)))
                    return false;
            }
            else
            {
                if (IntersectsPlatform(body, to) || IntersectsPlatform(body, from))
                    return false;
                foreach (Platform other in platforms)
                    if (other != from && other != to && IntersectsPlatform(body, other))
                        return false;
            }
        }
        return true;
    }

    private Rect PlayerRectAt(JumpArc arc, float time)
    {
        float x = arc.startX + arc.velocityX * time;
        float feet;
        if (arc.secondJumpTime >= 0f && time >= arc.secondJumpTime)
        {
            float t1 = arc.secondJumpTime;
            float h1 = arc.jumpVelocity * t1 -
                0.5f * arc.gravity * t1 * t1;
            float t2 = time - t1;
            feet = arc.startFeetY + h1 +
                arc.jumpVelocity * t2 - 0.5f * arc.gravity * t2 * t2;
        }
        else
            feet = arc.startFeetY + arc.jumpVelocity * time -
                0.5f * arc.gravity * time * time;
        float half = PlayerWidth * 0.5f + CollisionMargin;
        return Rect.MinMaxRect(x - half, feet + CollisionMargin,
            x + half, feet + PlayerHeight + CollisionMargin);
    }

    private bool BlocksProtectedJump(Platform candidate,bool recordOwners=true)
    {
        if(graphCollision!=null)
        {
            SyncProtectedIndex();
            RectInt box=candidate.Bounds;
            for(int y=box.yMin;y<box.yMax;y++)
            for(int x=box.xMin;x<box.xMax;x++)
                if(graphCollision.Protected.ContainsKey(new Vector2Int(x,y)) &&
                    PlatformHasTile(candidate,x,y))
                {
                    if(recordOwners&&graphCollision.OwnerCells!=null)RecordProtectedOwners(candidate);
                    return true;
                }
            return false;
        }
        foreach (JumpArc jump in protectedJumps)
        {
            int steps = Mathf.Max(60,
                Mathf.CeilToInt(jump.duration / 0.025f));
            for (int i = 0; i <= steps; i++)
            {
                Rect body = PlayerRectAt(jump, jump.duration * i / steps);
                if (IntersectsPlatform(body, candidate))
                    return true;
            }
        }
        return false;
    }

    private bool IntersectsPlatform(Rect body, Platform platform)
    {
        RectInt box = platform.Bounds;
        if (body.xMin >= box.xMax || body.xMax <= box.xMin ||
            body.yMin >= box.yMax || body.yMax <= box.yMin)
            return false;

        // Exact same open-edge tile intersection, but visit only columns
        // and rows that can intersect the body. Profile columns are solid
        // continuous intervals between trim and top.
        if(UseGraphTerrainGeneration && GraphOptimizeCollision)
        {
            int x0=Mathf.Max(box.xMin,Mathf.FloorToInt(body.xMin));
            int x1=Mathf.Min(box.xMax,Mathf.CeilToInt(body.xMax));
            int y0=Mathf.Max(box.yMin,Mathf.FloorToInt(body.yMin));
            int y1=Mathf.Min(box.yMax,Mathf.CeilToInt(body.yMax));
            if(x0>=x1||y0>=y1)return false;
            if(platform.surfaceOffsets!=null&&platform.surfaceOffsets.Length==platform.width)
            {
                for(int x=x0;x<x1;x++)
                {
                    int i=x-box.xMin;
                    int top=platform.position.y+platform.surfaceOffsets[i];
                    int trim=platform.bottomTrim!=null&&platform.bottomTrim.Length==platform.width?
                        Mathf.Clamp(platform.bottomTrim[i],0,Mathf.Max(0,top-box.yMin)):0;
                    if(Mathf.Max(y0,box.yMin+trim)<Mathf.Min(y1,top+1))return true;
                }
                return false;
            }
            for(int y=y0;y<y1;y++)
            for(int x=x0;x<x1;x++)
                if(PlatformHasTile(platform,x,y))return true;
            return false;
        }

        // Reference implementation for A/B verification and legacy rooms.
        for (int y = box.yMin; y < box.yMax; y++)
        {
            if (body.yMin >= y + 1f || body.yMax <= y)
                continue;
            for (int x = box.xMin; x < box.xMax; x++)
            {
                if (body.xMin >= x + 1f || body.xMax <= x)
                    continue;
                if (PlatformHasTile(platform, x, y))
                    return true;
            }
        }
        return false;
    }

    private bool PlatformHasTile(Platform p, int x, int y)
    {
        RectInt b = p.Bounds;
        if (x < b.xMin || x >= b.xMax || y < b.yMin || y >= b.yMax)
            return false;

        if (p.surfaceOffsets != null && p.surfaceOffsets.Length == p.width)
            return RoomTerrainGeometry.HasProfileTile(p, x, y);

        int depth = p.position.y - y;
        if (p.shape == PlatformShape.NoiseCarved)
            return NoiseCarvedHasTile(p, x, y, depth, b);

        int leftTrim = 0;
        int rightTrim = 0;
        if (depth > 0 && p.width >= 7)
        {
            switch (p.shape)
            {
                case PlatformShape.Tapered:
                    leftTrim = rightTrim = Mathf.Min(2, (depth + 1) / 2);
                    break;
                case PlatformShape.LeftStep:
                    leftTrim = Mathf.Min(3, depth);
                    break;
                case PlatformShape.RightStep:
                    rightTrim = Mathf.Min(3, depth);
                    break;
                case PlatformShape.Rugged:
                    leftTrim = (depth + p.position.x) % 3;
                    rightTrim = (depth + p.position.y + 3) % 3;
                    break;
                case PlatformShape.LeftNotch:
                    if (p.thickness >= 4 && depth >= 1 && depth < p.thickness - 1)
                        leftTrim = Mathf.Min(3, p.width / 4);
                    break;
                case PlatformShape.RightNotch:
                    if (p.thickness >= 4 && depth >= 1 && depth < p.thickness - 1)
                        rightTrim = Mathf.Min(3, p.width / 4);
                    break;
            }
        }

        if (x < b.xMin + leftTrim || x >= b.xMax - rightTrim)
            return false;

        // Hollow out the underside from WITHIN a rectangular base. The top
        // row stays entirely solid so doors, enemies and landing remain safe.
        if (p.shape == PlatformShape.InnerArch && p.thickness >= 4 &&
            p.width >= 8 && depth >= p.thickness / 2)
        {
            int centre = b.xMin + p.width / 2;
            int cavityHalfWidth = Mathf.Min(3, (p.width - 4) / 2);
            if (x >= centre - cavityHalfWidth && x < centre + cavityHalfWidth)
                return false;
        }
        return true;
    }

    // Perlin detail is sampled ON THE PIXEL GRID, not drawn as a curve.
    // Top landing layers remain intact; only the interior sides and bottom
    // are removed. A central spine is always preserved.
    private bool NoiseCarvedHasTile(
        Platform p, int x, int y, int depth, RectInt bounds)
    {
        int topLayers = Mathf.Clamp(SolidTopLayers, 1, 3);
        if (depth < topLayers || p.thickness <= topLayers + 1 ||
            p.width < 7 || CarvingStrength <= 0f)
            return true;

        float scale = Mathf.Max(0.08f, CarvingNoiseScale);
        float seed = p.noiseSeed == 0
            ? Mathf.Abs(p.position.x * 13 + p.position.y * 19)
            : (p.noiseSeed & 65535);
        float noiseX = seed * 0.01321f;
        float noiseY = seed * 0.02177f;
        float depthProgress = (float)(depth - topLayers + 1) /
            Mathf.Max(1, p.thickness - topLayers);

        // Each side evolves continuously in depth, then snaps to tile cells.
        float leftNoise = Mathf.PerlinNoise(
            noiseX + depth * scale, noiseY + 2.3f);
        float rightNoise = Mathf.PerlinNoise(
            noiseX + 13.7f, noiseY + depth * scale);
        int maxTrim = Mathf.Min((p.width - 4) / 2, 4);
        int leftCut = Mathf.FloorToInt(
            maxTrim * CarvingStrength * depthProgress *
            Mathf.Lerp(0.4f, 1.4f, leftNoise));
        int rightCut = Mathf.FloorToInt(
            maxTrim * CarvingStrength * depthProgress *
            Mathf.Lerp(0.4f, 1.4f, rightNoise));

        // Never carve away the central supportive column.
        if (x < bounds.xMin + leftCut || x >= bounds.xMax - rightCut)
            return false;

        // Add a few smaller inward pockets along the bottom edge without
        // thinning the top surface or cutting the entire block in two.
        if (depth >= p.thickness - 2 &&
            x > bounds.xMin + leftCut && x < bounds.xMax - rightCut - 1)
        {
            int center = bounds.xMin + p.width / 2;
            if (Mathf.Abs(x - center) >= 2)
            {
                float pocketNoise = Mathf.PerlinNoise(
                    noiseX + (x - bounds.xMin) * scale,
                    noiseY + depth * scale + 9.1f);
                if (pocketNoise < 0.20f * CarvingStrength)
                    return false;
            }
        }

        return true;
    }

    private void AssignDoorPlatforms()
    {
        int exits = currentNode.connections == null ? 0 : currentNode.connections.Count;
        if (exits == 0)
            return;

        // Move the reserved doors onto reachable upper platforms when there
        // are enough; otherwise the continuous entry route remains valid.
        int seedCount = exits + 1;
        if (mainPath.Count - seedCount < exits)
            return;

        for (int i = 0; i < exits; i++)
            if (mainPath[mainPath.Count - exits + i].enemyRuleSlots.Count > 0)
                return; // keep the original reserved doors as a group

        for (int i = 1; i <= exits; i++)
        {
            mainPath[i].type = Platform.PlatformType.Normal;
            mainPath[i].targetNode = null;
        }
        for (int i = 0; i < exits; i++)
        {
            Platform door = mainPath[mainPath.Count - exits + i];
            door.type = Platform.PlatformType.Door;
            door.targetNode = currentNode.connections[i];
        }
    }

    private void PlacePlatformElements()
    {
        // Keep the existing reward markers. Ensure a non-start combat/reward room
        // also has a reachable exploration reward if no structure supplied one.
        if (currentNode == mapTree.GetStartNode() || currentNode.type == MapTree.NodeType.boss) return;
        foreach (Platform p in platforms)
            if (p.elements.Contains(Platform.PlatformElement.Item)) return;
        Platform best = null;
        float score = float.NegativeInfinity;
        foreach (Platform p in platforms)
        {
            if (p == platforms[0] || p.type == Platform.PlatformType.Door ||
                p.enemyRuleSlots.Count != 0 || p.width < 4 ||
                (p.generatedBlockKind != GeneratedBlockKind.None || p.isFloorRecovery)) continue;
            float value = (p.mainRouteIds.Count == 0 ? 25f : 0f) +
                Vector2Int.Distance(p.position, platforms[0].position) * 0.25f;
            if (value > score) { score = value; best = p; }
        }
        if (best != null) best.elements.Add(Platform.PlatformElement.Item);
    }

    private void DrawRoomBoundary()
    {
        // Do not keep the original y=0 floor or side walls below it
        // after the usable room has been shortened.
        for (int x = 0; x < Mapsize.x; x++)
            for (int y = floorTileY; y < Mapsize.y; y++)
                if (x == 0 || x == Mapsize.x - 1 || y == floorTileY ||
                    y == Mapsize.y - 2)
                    tilemap.SetTile(new Vector3Int(x, y, 0), tileset.ground);
    }

    public TileBase GraphWoodBridgeTile;
    private Tile runtimeWoodBridgeTile;
    private Sprite runtimeWoodBridgeSprite;
    private Texture2D runtimeWoodBridgeTexture;

    // A self-contained placeholder: opaque 16px plank with a bright top,
    // dark seams and staggered grain. Grid collider matches the solid deck.
    private TileBase GetWoodBridgeTile()
    {
        if(GraphWoodBridgeTile!=null)return GraphWoodBridgeTile;
        if(runtimeWoodBridgeTile!=null)return runtimeWoodBridgeTile;
        const int size=16;
        runtimeWoodBridgeTexture=new Texture2D(size,size,TextureFormat.RGBA32,false);
        runtimeWoodBridgeTexture.name="Generated Wood Bridge Texture";
        runtimeWoodBridgeTexture.filterMode=FilterMode.Point;
        runtimeWoodBridgeTexture.wrapMode=TextureWrapMode.Clamp;
        var pixels=new Color32[size*size];
        for(int y=0;y<size;y++)
        for(int x=0;x<size;x++)
        {
            Color32 c=new Color32(157,100,55,255);
            if(y==15)c=new Color32(218,165,100,255);
            else if(y==0||y==5||y==10)c=new Color32(91,54,33,255);
            else if(x==(y<5?4:y<10?11:2))c=new Color32(111,68,38,255);
            else if((x+3*y)%11==0)c=new Color32(186,126,70,255);
            else if((x+7*y)%17==0)c=new Color32(132,80,43,255);
            pixels[y*size+x]=c;
        }
        runtimeWoodBridgeTexture.SetPixels32(pixels);runtimeWoodBridgeTexture.Apply();
        runtimeWoodBridgeSprite=Sprite.Create(runtimeWoodBridgeTexture,new Rect(0,0,size,size),new Vector2(.5f,.5f),size);
        runtimeWoodBridgeTile=ScriptableObject.CreateInstance<Tile>();
        runtimeWoodBridgeTile.name="Generated Wood Bridge";
        runtimeWoodBridgeTile.sprite=runtimeWoodBridgeSprite;
        runtimeWoodBridgeTile.colliderType=Tile.ColliderType.Grid;
        return runtimeWoodBridgeTile;
    }

    private void DrawPlatforms()
    {
        foreach (Platform p in platforms)
        {
            RectInt box = p.Bounds;
            for (int y = box.yMin; y < box.yMax; y++)
                for (int x = box.xMin; x < box.xMax; x++)
                    if (PlatformHasTile(p, x, y))
                    {
                        var tile = p.generatedBlockKind == GeneratedBlockKind.WoodBridge ? GetWoodBridgeTile() :
                            p.generatedBlockKind == GeneratedBlockKind.Structural && GraphStructuralTile != null ?
                            GraphStructuralTile : p.generatedBlockKind == GeneratedBlockKind.Destructible && GraphDestructibleTile != null ?
                            GraphDestructibleTile : tileset.ground;
                        tilemap.SetTile(new Vector3Int(x, y, 0), tile);
                    }
        }
    }

    // Provisional local footprint of a future structure template.
    // The lower edge sits on the host platform's top surface.
    // This is deliberately visual-only: it is NOT reserved collision geometry.
    public RectInt GetStructureFootprint(Platform p)
    {
        return p.structureFootprint;
    }

    private Color StructureFootprintColor(string kind)
    {
        Color c;
        switch (kind)
        {
            case "Camp": c = new Color(0.42f, 0.78f, 0.53f); break;
            case "Outpost": c = new Color(0.36f, 0.67f, 0.95f); break;
            case "Storage": c = new Color(0.78f, 0.53f, 0.31f); break;
            case "Mineshaft": c = new Color(0.60f, 0.58f, 0.55f); break;
            case "Stronghold": c = new Color(0.66f, 0.48f, 0.92f); break;
            case "Treasury": c = new Color(0.96f, 0.80f, 0.29f); break;
            default: c = Color.white; break;
        }
        c.a = StructureFootprintOpacity;
        return c;
    }

    private void EnsureStructurePreview()
    {
        if (structurePreview != null) return;
        GameObject go = new GameObject("StructureFootprintPreview",
            typeof(Tilemap), typeof(TilemapRenderer));
        go.layer = tilemap.gameObject.layer;
        go.transform.SetParent(tilemap.transform.parent, false);
        go.transform.localPosition = tilemap.transform.localPosition;
        go.transform.localRotation = tilemap.transform.localRotation;
        go.transform.localScale = tilemap.transform.localScale;
        structurePreview = go.GetComponent<Tilemap>();
        structurePreview.tileAnchor = tilemap.tileAnchor;
        structurePreview.orientation = tilemap.orientation;
        structurePreview.orientationMatrix = tilemap.orientationMatrix;
        TilemapRenderer renderer = go.GetComponent<TilemapRenderer>();
        TilemapRenderer terrainRenderer = tilemap.GetComponent<TilemapRenderer>();
        if (terrainRenderer != null)
        {
            renderer.sortingLayerID = terrainRenderer.sortingLayerID;
            renderer.sortingOrder = terrainRenderer.sortingOrder + 1;
        }
        // No TilemapCollider2D, Rigidbody2D or composite collider.
        structurePreviewTexture = new Texture2D(16, 16, TextureFormat.RGBA32, false);
        structurePreviewTexture.name = "Structure footprint tile (runtime)";
        structurePreviewTexture.filterMode = FilterMode.Point;
        structurePreviewTexture.wrapMode = TextureWrapMode.Clamp;
        Color[] pixels = new Color[16 * 16];
        for (int y = 0; y < 16; y++)
            for (int x = 0; x < 16; x++)
                pixels[y * 16 + x] = new Color(1f, 1f, 1f,
                    x == 0 || y == 0 ? 0.55f : 1f);
        structurePreviewTexture.SetPixels(pixels);
        structurePreviewTexture.Apply();
        structurePreviewSprite = Sprite.Create(structurePreviewTexture,
            new Rect(0, 0, 16, 16), new Vector2(0.5f, 0.5f), 16f);
    }

    private Tile GetStructurePreviewTile(string kind)
    {
        if (!structurePreviewTiles.TryGetValue(kind, out Tile previewTile))
        {
            previewTile = ScriptableObject.CreateInstance<Tile>();
            previewTile.sprite = structurePreviewSprite;
            previewTile.colliderType = Tile.ColliderType.None;
            previewTile.flags = TileFlags.None;
            structurePreviewTiles.Add(kind, previewTile);
        }
        previewTile.color = StructureFootprintColor(kind);
        return previewTile;
    }

    private void DrawStructureFootprints()
    {
        if (structurePreview != null) structurePreview.ClearAllTiles();
        if (!ShowStructureFootprints || currentNode.type == MapTree.NodeType.boss)
            return;
        foreach (Platform p in platforms)
        {
            if (string.IsNullOrEmpty(p.structureKind) || p.structureFootprint.width <= 0) continue;
            EnsureStructurePreview();
            RectInt bounds = GetStructureFootprint(p);
            Tile previewTile = GetStructurePreviewTile(p.structureKind);
            for (int y = bounds.yMin; y < bounds.yMax; y++)
                for (int x = bounds.xMin; x < bounds.xMax; x++)
                {
                    if (x <= 0 || x >= Mapsize.x - 1 ||
                        y <= floorTileY || y >= Mapsize.y - 2) continue;
                    structurePreview.SetTile(new Vector3Int(x, y, 0), previewTile);
                }
        }
    }

    private void OnDestroy()
    {
        ClearV13Preview();
        if(runtimeWoodBridgeTile!=null)Destroy(runtimeWoodBridgeTile);
        if(runtimeWoodBridgeSprite!=null)Destroy(runtimeWoodBridgeSprite);
        if(runtimeWoodBridgeTexture!=null)Destroy(runtimeWoodBridgeTexture);
        if (structurePreview != null) Destroy(structurePreview.gameObject);
        foreach (Tile previewTile in structurePreviewTiles.Values)
            if (previewTile != null) Destroy(previewTile);
        structurePreviewTiles.Clear();
        if (structurePreviewSprite != null) Destroy(structurePreviewSprite);
        if (structurePreviewTexture != null) Destroy(structurePreviewTexture);
    }

    private void ClearPreviousRoom()
    {
        ClearV13Preview();
        if (structurePreview != null) structurePreview.ClearAllTiles();
        tilemap.ClearAllTiles();
        foreach (GameObject door in spawnedDoors)
        {
            if (door == null) continue;
            // Disable immediately: Destroy is deferred until the frame ends.
            door.SetActive(false);
            Destroy(door);
        }
        spawnedDoors.Clear();
        floorTileY = 0;
        reservedStructures.Clear();
        platforms.Clear();
        platformPositions.Clear();
        reachablePlatforms.Clear();
        mainPath.Clear();
        protectedJumps.Clear();
    }

    private void SaveRoomData(RoomData data)
    {
        data.floorTileY = floorTileY;
        data.platforms.Clear();
        foreach (Platform p in platforms)
        {
            Platform copy = new Platform(p.position, p.width, p.type,
                p.thickness, p.shape, p.noiseSeed);
            copy.graphNodeId = p.graphNodeId;
            copy.sharedGraphNodeIds = new List<int>(p.sharedGraphNodeIds ?? new List<int>());
            copy.sharedDifficultySpent = p.sharedDifficultySpent;
            copy.terrainRegionIds = new List<int>(p.terrainRegionIds ?? new List<int>());
            copy.connectiveGroup = p.connectiveGroup;
            copy.connectivePart = p.connectivePart;
            copy.generatedBlockKind = p.generatedBlockKind;
            copy.isFloorRecovery = p.isFloorRecovery;
            copy.bottomTrim = p.bottomTrim == null ? null : (int[])p.bottomTrim.Clone();
            copy.surfaceOffsets = p.surfaceOffsets == null ? null : (int[])p.surfaceOffsets.Clone();
            copy.elements = new List<Platform.PlatformElement>(p.elements);
            copy.targetNode = p.targetNode;
            copy.enemyRuleSlots = new List<int>(p.enemyRuleSlots);
            copy.structureKind = p.structureKind;
            copy.structureGroup = p.structureGroup;
            copy.structureFootprint = p.structureFootprint;
            copy.mainRouteIds = new List<int>(p.mainRouteIds);
            copy.mainRouteOrders = new List<int>(p.mainRouteOrders);
            data.platforms.Add(copy);
        }
        data.isGenerated = true;
    }

    private void LoadRoomData(RoomData data)
    {
        Mapsize = data.roomSize;
        floorTileY = currentNode.type == MapTree.NodeType.boss ? 0 :
            Mathf.Clamp(data.floorTileY, 0, Mathf.Max(0, Mapsize.y - 3));
        foreach (Platform saved in data.platforms)
        {
            Platform copy = new Platform(saved.position, saved.width,
                saved.type, saved.thickness, saved.shape, saved.noiseSeed);
            copy.graphNodeId = saved.graphNodeId;
            copy.sharedGraphNodeIds = new List<int>(saved.sharedGraphNodeIds ?? new List<int>());
            copy.sharedDifficultySpent = saved.sharedDifficultySpent;
            copy.terrainRegionIds = new List<int>(saved.terrainRegionIds ?? new List<int>());
            copy.connectiveGroup = saved.connectiveGroup;
            copy.connectivePart = saved.connectivePart;
            copy.generatedBlockKind = saved.generatedBlockKind;
            copy.isFloorRecovery = saved.isFloorRecovery;
            copy.bottomTrim = saved.bottomTrim == null ? null : (int[])saved.bottomTrim.Clone();
            copy.surfaceOffsets = saved.surfaceOffsets == null ? null : (int[])saved.surfaceOffsets.Clone();
            copy.elements = new List<Platform.PlatformElement>(saved.elements);
            copy.targetNode = saved.targetNode;
            copy.enemyRuleSlots = new List<int>(saved.enemyRuleSlots ?? new List<int>());
            copy.structureKind = saved.structureKind;
            copy.structureGroup = saved.structureGroup;
            copy.structureFootprint = saved.structureFootprint;
            copy.mainRouteIds = new List<int>(saved.mainRouteIds ?? new List<int>());
            copy.mainRouteOrders = new List<int>(saved.mainRouteOrders ?? new List<int>());
            platforms.Add(copy);
            platformPositions.Add(copy.position);
        }
    }

    private void LogGeneratedRoom(RoomData data, bool restored)
    {
        int doors = 0, shared = 0, encounters = 0, routeEncounters = 0, structures = 0;
        var routeLengths = new Dictionary<int, int>();
        var doorList = new List<Platform>();
        foreach (Platform p in platforms)
        {
            if (p.type == Platform.PlatformType.Door) { doors++; doorList.Add(p); }
            if (p.mainRouteIds.Count > 1 && p != platforms[0]) shared++;
            if (!string.IsNullOrEmpty(p.structureKind)) structures++;
            bool encounter = p.enemyRuleSlots.Count > 0 || p.structureGroup != 0;
            if (encounter) { encounters++; if (p.mainRouteIds.Count > 0) routeEncounters++; }
            foreach (int id in p.mainRouteIds)
                routeLengths[id] = routeLengths.TryGetValue(id, out int n) ? n + 1 : 1;
        }
        float separation = float.PositiveInfinity;
        for (int i = 0; i < doorList.Count; i++)
            for (int j = i + 1; j < doorList.Count; j++)
                separation = Mathf.Min(separation, Vector2Int.Distance(doorList[i].position, doorList[j].position));
        string topology = data.layoutType == RoomLayoutType.GraphTerrain && data.terrainGraph != null ?
            data.terrainGraph.Topology.ToString() :
            data.layoutType == RoomLayoutType.BossArena ? "BossArena" :
            routeLengths.Count == 0 ? "UnknownLegacy" :
            doors <= 1 ? "SingleRoute" : shared > 0 ? "IntersectingRoutes" : "SeparateRoutes";
        int reconnections = CountRouteReconnections();
        LogRouteTopologyMatch(data, topology, restored);
        var log = new System.Text.StringBuilder();
        log.Append($"[RoomGen] {(restored ? "Restored" : "Generated")} type={currentNode.type} layout={data.layoutType} topology={topology} size={Mapsize} doors={doors} sharedPlatforms={shared} encounterPlatforms={encounters} onMainRoute={routeEncounters} structures={structures}");
        log.Append($" aspect={Mapsize.x / (float)Mathf.Max(1, Mapsize.y - floorTileY):F2} reconnections={(restored && data.layoutType != RoomLayoutType.SingleRoute && data.layoutType != RoomLayoutType.SeparateRoutes && data.layoutType != RoomLayoutType.IntersectingRoutes ? "n/a" : reconnections.ToString())} routeFallbacks={(restored ? "n/a" : routeFallbackCount.ToString())}");
        log.Append($" infillPlatforms={(restored ? "n/a" : infillCount.ToString())} floorRecoveryLinks={(restored ? "n/a" : floorRecoveryLinks.ToString())}");
        log.Append($" minDoorDistance={(float.IsInfinity(separation) ? "n/a" : separation.ToString("F1"))} alternateRoutes={(restored ? "n/a" : extraRouteCount.ToString())}");
        foreach (var pair in routeLengths) log.Append($" route{pair.Key}Platforms={pair.Value}");
        foreach (Platform p in platforms)
        {
            if (p.enemyRuleSlots.Count == 0 && p.type != Platform.PlatformType.Door && string.IsNullOrEmpty(p.structureKind)) continue;
            log.Append($"\n  platform {p.position} width={p.width} kind={p.structureKind ?? "Natural"} door={p.type == Platform.PlatformType.Door} routes=[{string.Join(",", p.mainRouteIds)}] enemies=[");
            var rules = mapManager.enemySpawner != null ? mapManager.enemySpawner.spawnRules : null;
            foreach (int index in p.enemyRuleSlots)
                if (rules != null && index >= 0 && index < rules.Count) log.Append(rules[index].archetype).Append(' ');
            log.Append(']');
        }
        Debug.Log(log.ToString(), this);
    }

    // Shared prefix alone does not count as a split-and-rejoin.
    // Compare the ordered paths reconstructed from saved membership.
    private int CountRouteReconnections()
    {
        var paths = new Dictionary<int, List<KeyValuePair<int, Platform>>>();
        foreach (Platform p in platforms)
            for (int i = 0; i < p.mainRouteIds.Count && i < p.mainRouteOrders.Count; i++)
            {
                int id = p.mainRouteIds[i];
                if (!paths.TryGetValue(id, out var list))
                    paths[id] = list = new List<KeyValuePair<int, Platform>>();
                list.Add(new KeyValuePair<int, Platform>(p.mainRouteOrders[i], p));
            }
        var ids = new List<int>(paths.Keys);
        foreach (var list in paths.Values) list.Sort((a,b) => a.Key.CompareTo(b.Key));
        int count = 0;
        for (int i = 0; i < ids.Count; i++)
            for (int j = i+1; j < ids.Count; j++)
            {
                var a = paths[ids[i]]; var b = paths[ids[j]];
                int prefix = 0;
                while (prefix < a.Count && prefix < b.Count && a[prefix].Value == b[prefix].Value) prefix++;
                var later = new HashSet<Platform>();
                for (int k = prefix; k < a.Count; k++) later.Add(a[k].Value);
                bool wasShared = false;
                for (int k = prefix; k < b.Count; k++)
                {
                    bool isShared = later.Contains(b[k].Value);
                    if (isShared && !wasShared) count++;
                    wasShared = isShared;
                }
            }
        return count;
    }

    private void LogRouteTopologyMatch(RoomData data, string actual, bool restored)
    {
        if (restored) return;
        if ((data.layoutType == RoomLayoutType.IntersectingRoutes ||
             data.layoutType == RoomLayoutType.SeparateRoutes) &&
             data.layoutType.ToString() != actual)
            Debug.LogWarning("[RoomGen] Requested topology " + data.layoutType +
                " but generated " + actual, this);
    }

    private void CreateDoorsFromPlatforms()
    {
        if (currentNode.type == MapTree.NodeType.boss)
            return;

        RoomData data = mapManager.GetRoomData(currentNode);
        foreach (Platform p in platforms)
        {
            if (p.type != Platform.PlatformType.Door || p.targetNode == null)
                continue;

            if (doorPrefab == null)
            {
                Debug.LogError("RoomMaker: doorPrefab is not assigned.", this);
                return;
            }

            Vector3 point = tilemap.GetCellCenterWorld(
                new Vector3Int(p.position.x, p.position.y + 1, 0));
            CreateDoor(p.targetNode, point + Vector3.up * 0.3f, data.isCleared);
        }
    }

    private void CreateDoor(MapTree.Node target, Vector3 position, bool cleared)
    {
        GameObject doorObject = Instantiate(doorPrefab, position, Quaternion.identity);
        Door door = doorObject.GetComponent<Door>();
        if (door == null)
        {
            Debug.LogError("RoomMaker: doorPrefab must have Door.", doorObject);
            Destroy(doorObject);
            return;
        }
        door.Initialize(currentNode, target, mapManager);
        if (cleared) door.OpenDoor();
        else door.CloseDoor();
        spawnedDoors.Add(doorObject);
    }

    // The arrival position is calculated from the platform carrying the door
    // that leads BACK to the previous room. No new RoomData field is required.
    public bool TryGetDoorArrivalPosition(MapTree.Node previousRoom,
        out Vector3 position)
    {
        position = Vector3.zero;
        if (previousRoom == null || tilemap == null ||
            currentNode == null || currentNode.type == MapTree.NodeType.boss)
            return false;

        if (ActiveV13Plan != null)
        {
            int index = currentNode.connections.IndexOf(previousRoom);
            if (index < 0) return false;
            position = V13SurfaceCenter(ActiveV13Plan.Doors[index]) +
                Vector3.up * (PlayerHeight * .5f + .1f);
            return true;
        }

        foreach (Platform platform in platforms)
        {
            if (platform.type != Platform.PlatformType.Door ||
                platform.targetNode != previousRoom)
                continue;

            position = tilemap.GetCellCenterWorld(new Vector3Int(
                platform.position.x, platform.position.y + 1, 0)) +
                Vector3.up * 1.5f;
            return true;
        }

        return false;
    }

    public void SetAllDoorsOpen(bool isOpen)
    {
        foreach (GameObject doorObject in spawnedDoors)
        {
            if (doorObject == null)
                continue;
            Door door = doorObject.GetComponent<Door>();
            if (door == null)
                continue;
            if (isOpen)
                door.OpenDoor();
            else
                door.CloseDoor();
        }
    }
}

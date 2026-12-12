using System.Collections.Generic;
using UnityEngine;

// Physical graph generation lives separately from legacy room construction.
public partial class RoomMaker
{
    [Header("Graph terrain generation (experimental)")]
    public bool UseGraphTerrainGeneration = true;
    [Min(1)] public int GraphMinDoorSpacing = 18;
    [Range(1, 5)] public int GraphPlacementAttempts = 3;
    [Min(100)] public int GraphPlacementChecks = 1800;
    [Range(0, 16)] public int GraphMaxRouteBridges = 8;
    public const int GraphPlacementVersion = 3;

    private void ResetGraphPlacement()
    {
        platforms.Clear();
        reachablePlatforms.Clear();
        mainPath.Clear();
        platformPositions.Clear();
        protectedJumps.Clear();
        reservedStructures.Clear();
        floorTileY = 0;
        entryWalkwayBounds = default(RectInt);
        routeFallbackCount = 0;
        extraRouteCount = 0;
        infillCount = 0;
        floorRecoveryLinks = 0;
    }

    private List<int>[] AllocateGraphEncounters(RoomTerrainGraph graph)
    {
        var slots = new List<int>[graph.Nodes.Count];
        for (int i = 0; i < slots.Length; i++) slots[i] = new List<int>();
        if (currentNode == mapTree.GetStartNode()) return slots;
        var candidates = new List<TerrainGraphNode>();
        foreach (var n in graph.Nodes)
            if (n.Role != TerrainNodeRole.Door && n.Role != TerrainNodeRole.Start)
                candidates.Add(n);
        if (candidates.Count == 0) candidates.Add(graph.Nodes[graph.EntryNodeId]);
        candidates.Sort((a,b) =>
        {
            int c = (b.Role == TerrainNodeRole.Hub).CompareTo(a.Role == TerrainNodeRole.Hub);
            if (c != 0) return c;
            c = b.Difficulty.CompareTo(a.Difficulty);
            if (c != 0) return c;
            c = SeedUtility.Derive(graph.EncounterSeed, a.Id).CompareTo(
                SeedUtility.Derive(graph.EncounterSeed, b.Id));
            return c != 0 ? c : a.Id.CompareTo(b.Id);
        });
        int cursor = 0, group = 0;
        while (cursor < pendingEnemyRules.Count)
        {
            int id = candidates[group++ % candidates.Count].Id;
            int count = Mathf.Min(4, pendingEnemyRules.Count - cursor);
            for (int i = 0; i < count; i++) slots[id].Add(pendingEnemyRules[cursor++]);
        }
        return slots;
    }

    private bool TryGenerateGraphTerrain(RoomData data)
    {
        data.graphPlacementVersion = GraphPlacementVersion;
        data.graphPlacementAttempt = -1;
        data.graphPlacementFailure = null;
        RoomTerrainGraph graph;
        try { graph = RoomTerrainGraphGenerator.Generate(data.graphContext); }
        catch (System.ArgumentException e)
        { data.graphPlacementFailure = e.Message; return false; }
        catch (System.InvalidOperationException e)
        { data.graphPlacementFailure = e.Message; return false; }
        catch (System.NotSupportedException e)
        { data.graphPlacementFailure = e.Message; return false; }
        data.terrainGraph = graph;
        var slots = AllocateGraphEncounters(graph);
        int safeRise = MaximumSafeRise();
        int landingWidth = Mathf.CeilToInt(PlayerWidth + 2f * CollisionMargin) + 2;
        int attempts = Mathf.Clamp(GraphPlacementAttempts, 1, 5);
        for (int attempt = 0; attempt < attempts; attempt++)
        {
            ResetGraphPlacement();
            var shapes = new Platform[graph.Nodes.Count];
            int widest = 0;
            foreach (var n in graph.Nodes)
            {
                int encounterWidth = slots[n.Id].Count == 0 ? 0 :
                    slots[n.Id].Count * 4 + 4;
                var p = RoomTerrainGeometry.Generate(n, attempt,
                    NormalPlatformMinWidth, NormalPlatformMaxWidth, DoorPlatformWidth,
                    StartPlatformWidth, landingWidth, safeRise, encounterWidth,
                    CarvingStrength, CarvingNoiseScale, SolidTopLayers);
                if (n.Role == TerrainNodeRole.Door)
                    p.targetNode = currentNode.connections[n.DoorIndex];
                if (slots[n.Id].Count > 0)
                {
                    p.enemyRuleSlots.AddRange(slots[n.Id]);
                    p.elements.Add(Platform.PlatformElement.Enemy);
                }
                shapes[n.Id] = p;
                widest = Mathf.Max(widest, p.width);
            }
            // Finite search envelope is a computational budget, not the final room size.
            int extent = (shapes.Length + 2) *
                (widest + Mathf.CeilToInt(SafeHorizontalReach(0f)) + PlatformMargin + 8);
            Mapsize = new Vector2Int(extent * 2, (shapes.Length + 3) *
                (safeRise + widest + 8) + TopEmptyMargin);
            var marks = new Dictionary<Platform, int>();
            bool success = RoomGraphPlatformPlacer.TryPlace(graph, shapes,
                extent, floorTileY, FloorClearanceRow, Mathf.Max(1, GraphMinDoorSpacing), safeRise,
                PlayerWidth + 2f * CollisionMargin, Mathf.CeilToInt(PlayerHeight + CollisionMargin),
                SafeHorizontalReach, attempt, Mathf.Clamp(GraphPlacementChecks, 100, 20000),
                Mathf.Clamp(GraphMaxRouteBridges, 0, 16),
                (id, p, neighbours) => AcceptGraphPlatform(p, neighbours, marks),
                p => UndoGraphPlatform(p, marks), out int checks,
                out var physicalRoutes, out string placementReason);
            if (!success)
            {
                data.graphPlacementFailure = placementReason + ", checks=" + checks;
                continue;
            }

            // Retain original node IDs; list index zero is the expected spawn pad.
            var entry = shapes[graph.EntryNodeId];
            platforms.Remove(entry); platforms.Insert(0, entry);
            platformPositions.Clear();
            foreach (var p in platforms) platformPositions.Add(p.position);
            entryTopY = entry.position.y;
            for (int i = 0; i < graph.Routes.Count; i++)
            {
                MarkRoute(physicalRoutes[i], i);
            }
            CompactGeneratedBounds();
            if (!ValidateGraphTerrain(graph, shapes, physicalRoutes, out string reason))
            {
                data.graphPlacementFailure = reason;
                continue;
            }
            data.graphPlacementAttempt = attempt;
            data.graphPlacementFailure = null;
            extraRouteCount = graph.Edges.Count - graph.Nodes.Count + 1;
            floorRecoveryLinks = 1;
            if (UseGraphSupplementaryTerrain) GenerateGraphSupplementaryTerrain(graph);
            if (LogRoomGeneration)
                Debug.Log($"[RoomGraph] seed={graph.Seed} topology={graph.Topology} attempt={attempt} checks={checks}", this);
            return true;
        }
        Debug.LogWarning($"[RoomGraph] seed={graph.Seed} topology={graph.Topology} failed: {data.graphPlacementFailure}. Using safe floor room.", this);
        return false;
    }

    private bool AcceptGraphPlatform(Platform p, List<Platform> neighbours,
        Dictionary<Platform,int> marks)
    {
        bool root = neighbours.Count == 0 && platforms.Count == 0;
        if (root)
        {
            if (p.Bounds.xMin < PlatformMargin || p.Bounds.xMax >= Mapsize.x - PlatformMargin ||
                p.position.y != floorTileY) return false;
        }
        else
        {
            if (!IsInsideRoom(p) || BlocksProtectedJump(p)) return false;
            RectInt b = p.Bounds;
            int h = Mathf.CeilToInt(PlayerHeight + CollisionMargin);
            int w = Mathf.CeilToInt(PlayerWidth * .5f + CollisionMargin);
            b.xMin -= w; b.xMax += w; b.yMin -= h; b.yMax += h;
            foreach (var other in platforms)
                if (b.Overlaps(other.Bounds)) return false;
        }

        var arcs = new List<JumpArc>();
        if (!CollectInternalArcs(p, arcs)) return false;
        foreach (var other in neighbours)
        {
            if (!TryFindJump(other, p, out JumpArc forward) ||
                !TryFindJump(p, other, out JumpArc reverse)) return false;
            arcs.Add(forward); arcs.Add(reverse);
        }
        marks.Add(p, protectedJumps.Count);
        AddPlatform(p, true);
        protectedJumps.AddRange(arcs);
        return true;
    }

    private void UndoGraphPlatform(Platform p, Dictionary<Platform,int> marks)
    {
        int from = marks[p];
        protectedJumps.RemoveRange(from, protectedJumps.Count - from);
        marks.Remove(p);
        platforms.Remove(p);
        mainPath.Remove(p);
        reachablePlatforms.Remove(p);
        platformPositions.RemoveAt(platformPositions.Count - 1);
    }

    private bool CollectInternalArcs(Platform p, List<JumpArc> arcs)
    {
        var surfaces = RoomTerrainGeometry.Surfaces(p);
        float bodySpan = PlayerWidth + 2f * CollisionMargin;
        foreach (var s in surfaces)
            if (s.Width <= bodySpan) return false;
        for (int i = 1; i < surfaces.Count; i++)
        {
            if (!TrySurfaceJump(p, surfaces[i-1], p, surfaces[i], out JumpArc forward) ||
                !TrySurfaceJump(p, surfaces[i], p, surfaces[i-1], out JumpArc reverse)) return false;
            arcs.Add(forward); arcs.Add(reverse);
        }
        return true;
    }

    private bool ValidateGraphTerrain(RoomTerrainGraph graph, Platform[] shapes,
        List<List<Platform>> physicalRoutes, out string reason)
    {
        reason = null;
        if (!RoomTerrainGraphGenerator.Validate(graph, currentNode.connections.Count, out reason))
            return false;
        if (platforms.Count < graph.Nodes.Count || platforms[0] != shapes[graph.EntryNodeId] ||
            physicalRoutes.Count != graph.Routes.Count)
        { reason = "missing graph platforms or entry"; return false; }
        bool floorConnected = false;
        var doors = new List<Platform>();
        foreach (var n in graph.Nodes)
        {
            Platform p = shapes[n.Id];
            if (p.graphNodeId != n.Id || !platforms.Contains(p) ||
                p.surfaceOffsets == null || p.surfaceOffsets.Length != p.width)
            { reason = "invalid graph platform"; return false; }
            if (p.position.y == floorTileY && p.thickness == 1) floorConnected = true;
            else if (!IsInsideRoom(p)) { reason = "platform out of bounds"; return false; }
            if (!CollectInternalArcs(p, new List<JumpArc>()))
            { reason = "internal surface connection failed at " + n.Id; return false; }
            if (n.Role == TerrainNodeRole.Door)
            {
                if (p.type != Platform.PlatformType.Door ||
                    p.targetNode != currentNode.connections[n.DoorIndex])
                { reason = "door binding mismatch"; return false; }
                foreach (var other in doors)
                    if (Vector2Int.Distance(p.position, other.position) < Mathf.Max(1, GraphMinDoorSpacing))
                    { reason = "door spacing failed"; return false; }
                doors.Add(p);
            }
        }
        if (!floorConnected) { reason = "missing floor recovery"; return false; }
        // Every original route must appear in order in its physical chain.
        // Any inserted connector subdivides an original logical edge;
        // every actual consecutive pair is validated in both directions.
        var represented = new HashSet<Platform>(shapes);
        for (int i = 0; i < physicalRoutes.Count; i++)
        {
            var path = physicalRoutes[i];
            var logical = graph.Routes[i].NodeIds;
            int next = 0;
            if (path.Count < logical.Count || path[0] != shapes[logical[0]] ||
                path[path.Count-1] != shapes[logical[logical.Count-1]])
            { reason = "physical route endpoints " + i; return false; }
            for (int j = 0; j < path.Count; j++)
            {
                var p = path[j];
                if (!platforms.Contains(p)) { reason = "missing route platform " + i; return false; }
                if (p.graphNodeId >= 0)
                {
                    if (next >= logical.Count || p != shapes[logical[next++]])
                    { reason = "logical route order " + i; return false; }
                }
                else if (!represented.Add(p) || !IsInsideRoom(p) ||
                    p.type != Platform.PlatformType.Normal || p.surfaceOffsets == null ||
                    p.surfaceOffsets.Length != p.width)
                { reason = "invalid bridge in route " + i; return false; }
                if (j > 0 && (!TryFindJump(path[j-1], p, out _) ||
                    !TryFindJump(p, path[j-1], out _)))
                { reason = "physical route edge " + i + ":" + j; return false; }
            }
            if (next != logical.Count) { reason = "missing logical node " + i; return false; }
        }
        if (represented.Count != platforms.Count)
        { reason = "unrepresented physical platform"; return false; }
        return true;
    }

    // Last resort: a continuous floor, all doors, and all original enemy
    // rule slots. Explicitly NOT a realization of the requested topology.
    private void GenerateSafeGraphFallback()
    {
        ResetGraphPlacement();
        int x = Mathf.Max(4, PlatformMargin + 4);
        int width = Mathf.Max(StartPlatformWidth, 10);
        var start = new Platform(new Vector2Int(x + width / 2, 0), width,
            Platform.PlatformType.Normal);
        AddPlatform(start, true); x += width + 2;
        if (currentNode != mapTree.GetStartNode())
        {
            int cursor = 0;
            while (cursor < pendingEnemyRules.Count)
            {
                int count = Mathf.Min(4, pendingEnemyRules.Count - cursor);
                width = Mathf.Max(10, count * 4 + 4);
                var p = new Platform(new Vector2Int(x + width / 2, 0), width,
                    Platform.PlatformType.Normal);
                for (int i = 0; i < count; i++) p.enemyRuleSlots.Add(pendingEnemyRules[cursor++]);
                p.elements.Add(Platform.PlatformElement.Enemy);
                AddPlatform(p, true); x += width + 2;
            }
            width = 8;
            var reward = new Platform(new Vector2Int(x + width / 2, 0), width,
                Platform.PlatformType.Normal);
            reward.elements.Add(Platform.PlatformElement.Item);
            AddPlatform(reward, true); x += width + 2;
        }
        for (int i = 0; i < currentNode.connections.Count; i++)
        {
            width = Mathf.Max(8, DoorPlatformWidth);
            var door = new Platform(new Vector2Int(x + width / 2, 0), width,
                Platform.PlatformType.Door);
            door.targetNode = currentNode.connections[i];
            AddPlatform(door, true);
            MarkRoute(new List<Platform> { start, door }, i);
            x += Mathf.Max(width + 2, GraphMinDoorSpacing);
        }
        Mapsize = new Vector2Int(x + PlatformMargin + 4, 30);
        entryTopY = 0;
        floorRecoveryLinks = 1;
    }
}

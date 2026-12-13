using System.Collections.Generic;
using UnityEngine;
using Stopwatch = System.Diagnostics.Stopwatch;

// Physical graph generation lives separately from legacy room construction.
public partial class RoomMaker
{
    [Header("Graph terrain generation (experimental)")]
    public bool UseGraphTerrainGeneration = true;
    [Min(1)] public int GraphMinDoorSpacing = 18;
    [Range(1, 5)] public int GraphPlacementAttempts = 3;
    [Min(100)] public int GraphPlacementChecks = 1800;
    [Range(0, 16)] public int GraphMaxRouteBridges = 8;
    [Range(8, 128)] public int GraphAnchorRelaxIterations = 64;
    [Min(1)] public int GraphConnectionEntryWidth = 6;
    [Min(0)] public int GraphConnectionEdgeMargin = 6;
    public bool GraphReserveJumpSpaces = true;
    [Min(0f)] public float GraphReservationPenalty = 2f;
    public bool GraphCaptureDebugSnapshot = false;
    public bool GraphOptimizeCollision = true;
    public bool GraphOptimizeJumpMotion = true;
    public bool GraphCacheJumpResults = false;
    public bool GraphRouteRecovery = true;
    [Range(0,4)] public int GraphRouteRecoveryPasses = 3;
    [Min(0)] public int GraphRouteRecoveryChecks = 600;
    public bool GraphProtectedOwnerRecovery = true;
    [Range(0,3)] public int GraphProtectedOwnerPasses = 2;
    [Min(0)] public int GraphProtectedOwnerChecks = 1200;
    public bool GraphFlexibleRecovery = true;
    [Range(0,3)] public int GraphFlexibleAttempts = 2;
    [Min(0)] public int GraphFlexibleArcSearchLimit = 384;
    [Range(1,8)] public int GraphFlexibleAlternatives = 4;
    public bool GraphPreferHighArcs = true;
    public bool GraphAnchorSpaceRecovery = true;
    [Range(0,3)] public int GraphAnchorSpaceAttempts = 2;
    [Range(1,3)] public int GraphAnchorSpacePasses = 2;
    public bool GraphNodeSplitRecovery = true;
    [Range(5,12)] public int GraphNodeSplitMinDegree = 5;
    [Range(0,3)] public int GraphNodeSplitAttempts = 2;
    [Min(4)] public int GraphConnectiveBridgeWidth = 8;
    public bool GraphSplitEarly = true;
    [Min(100)] public int GraphSplitPlacementChecks = 1200;
    [Range(0,2)] public int GraphSplitRecoveryPasses = 1;
    [Min(0)] public int GraphSplitRecoveryChecks = 300;
    public bool GraphJointEntranceRecovery = true;
    public bool GraphJointEntrancesOnInitialAttempts = false;
    [Header("v9 route-space planning")]
    public bool GraphRouteSpacePlanning = true;
    // Keep the last verified v8.6 search as an independent safety net.
    public bool GraphRouteSpaceLegacyJointFallback = false;
    public bool GraphSharedHubPlanning = true; // legacy Inspector name: shared approach platforms
    [Range(2,3)] public int GraphSharedHubMaxNeighbours = 3;
    public const int GraphPlacementVersion = 20;
    public bool GraphRegionPlanning = true;
    public const int GraphCollisionOptimizationRevision = 3;

    // Physics-only templates, scoped to one generation attempt. They can
    // survive geometry rollback/translation because absolute start height
    // and all inputs used by the vertical formula are part of the key.
    // This is NOT a runtime/card-effect cache.
    private sealed class JumpMotionCache
    {
        public readonly Dictionary<(float,float,float,float),float> LandingTimes=
            new Dictionary<(float,float,float,float),float>();
        public readonly Dictionary<(float,float,float,float,float,int,float,float),float> Reach=
            new Dictionary<(float,float,float,float,float,int,float,float),float>();
        public readonly Dictionary<(float,float,float,float,float,float,float),MotionSamples> Vertical=
            new Dictionary<(float,float,float,float,float,float,float),MotionSamples>();
    }

    private sealed class MotionSamples
    {
        public readonly float[] Times;
        public readonly Rect[] Bodies;
        public int Filled;
        public MotionSamples(int count){Times=new float[count];Bodies=new Rect[count];}
    }
    private JumpMotionCache graphMotion;
    // Attempt-local, keyed by exact object identity and absolute positions.
    // A witness never substitutes for a fresh solid collision check.
    private Dictionary<(Platform,Vector2Int,Platform,Vector2Int),JumpArc> graphEntranceWitnesses;

    private MotionSamples GetMotionSamples(JumpArc arc)
    {
        var key=(arc.startFeetY,arc.duration,arc.secondJumpTime,
            arc.jumpVelocity,arc.gravity,PlayerHeight,CollisionMargin);
        if(graphMotion.Vertical.TryGetValue(key,out var samples))
        {currentGraphReport.MotionHits++;return samples;}
        currentGraphReport.MotionMisses++;
        // Limit memory, including on exceptionally tall rooms.
        if(graphMotion.Vertical.Count>=2048)graphMotion.Vertical.Clear();
        samples=new MotionSamples(Mathf.Max(60,Mathf.CeilToInt(arc.duration/.025f))+1);
        graphMotion.Vertical.Add(key,samples);return samples;
    }

    private static int CompactJumpPoints(float[] points)
    {
        int count=0;
        for(int i=0;i<points.Length;i++)
        {
            float p=points[i];bool duplicate=false;
            for(int j=0;j<count;j++)if(points[j]==p){duplicate=true;break;}
            if(!duplicate)points[count++]=p;
        }
        return count;
    }

    // Active in fixed-coordinate mandatory search or separately rebuilt
    // for supplementary terrain after compaction. Never survives coordinate
    // translation. Supplementary temporary solids are removed in finally.
    // Jump result memoization remains mandatory-search only.
    // One required directed connection per protected arc slot.
    private sealed class GraphArcBinding
    {
        public Platform From,To;
        public bool Internal;
        public RoomTerrainGeometry.Surface A,B;
        public List<JumpArc> Alternatives;
    }
    private struct GraphArcChange
    {
        public int Slot;
        public JumpArc Old,Next;
    }

    private sealed class GraphCollisionState
    {
        public readonly Dictionary<Vector2Int,int> Solids=new Dictionary<Vector2Int,int>();
        public readonly Dictionary<Vector2Int,int> Protected=new Dictionary<Vector2Int,int>();
        public readonly HashSet<Platform> Members=new HashSet<Platform>();
        public readonly List<Vector2Int[]> ArcCells=new List<Vector2Int[]>();
        // Allocated only for the mandatory ChordedRing search. One entry
        // per protected arc, including anchor-internal arcs (owner -1).
        public List<int> ArcOwners;
        public List<GraphArcBinding> ArcBindings;
        public readonly Dictionary<Platform,List<GraphArcChange>> ArcUndo=
            new Dictionary<Platform,List<GraphArcChange>>();
        public Dictionary<Vector2Int,List<int>> OwnerCells;
        public readonly HashSet<int> BlockingOwners=new HashSet<int>();
        public readonly Stack<int> Parents=new Stack<int>();
        public Dictionary<(int,Platform,Vector2Int,Platform,Vector2Int,int,int,int,int,int,int),
            (bool ok,JumpArc arc)> JumpResults;
        public int State,NextState;
    }
    private GraphCollisionState graphCollision;

    private static void ChangeCell(Dictionary<Vector2Int,int> cells,Vector2Int cell,int delta)
    {
        cells.TryGetValue(cell,out int count);
        count+=delta;
        if(count==0)cells.Remove(cell);else cells[cell]=count;
    }

    private void IndexPlatform(Platform p,int delta)
    {
        if(graphCollision==null)return;
        RectInt b=p.Bounds;
        for(int y=b.yMin;y<b.yMax;y++)
        for(int x=b.xMin;x<b.xMax;x++)
            if(PlatformHasTile(p,x,y))
                ChangeCell(graphCollision.Solids,new Vector2Int(x,y),delta);
        if(delta>0)
        {
            graphCollision.Members.Add(p);
            if(graphCollision.JumpResults!=null)
            {
                graphCollision.Parents.Push(graphCollision.State);
                graphCollision.State=++graphCollision.NextState;
            }
        }
        else
        {
            graphCollision.Members.Remove(p);
            if(graphCollision.JumpResults!=null)
                graphCollision.State=graphCollision.Parents.Pop();
        }
    }

    private static bool IndexedBodyHits(Rect body,Dictionary<Vector2Int,int> cells)
    {
        int x0=Mathf.FloorToInt(body.xMin),x1=Mathf.CeilToInt(body.xMax);
        int y0=Mathf.FloorToInt(body.yMin),y1=Mathf.CeilToInt(body.yMax);
        for(int y=y0;y<y1;y++)
        for(int x=x0;x<x1;x++)
            if(cells.ContainsKey(new Vector2Int(x,y)))return true;
        return false;
    }

    private void SyncProtectedIndex()
    {
        var index=graphCollision;
        for(int i=index.ArcCells.Count;i<protectedJumps.Count;i++)
        {
            JumpArc arc=protectedJumps[i];
            var cells=new HashSet<Vector2Int>();
            int steps=Mathf.Max(60,Mathf.CeilToInt(arc.duration/.025f));
            for(int k=0;k<=steps;k++)
            {
                Rect body=PlayerRectAt(arc,arc.duration*k/steps);
                int x0=Mathf.FloorToInt(body.xMin),x1=Mathf.CeilToInt(body.xMax);
                int y0=Mathf.FloorToInt(body.yMin),y1=Mathf.CeilToInt(body.yMax);
                for(int y=y0;y<y1;y++)for(int x=x0;x<x1;x++)
                    cells.Add(new Vector2Int(x,y));
            }
            var unique=new Vector2Int[cells.Count];cells.CopyTo(unique);
            index.ArcCells.Add(unique);
            foreach(var cell in unique)
            {
                ChangeCell(index.Protected,cell,1);
                if(index.OwnerCells!=null)
                {
                    if(!index.OwnerCells.TryGetValue(cell,out var owners))
                        index.OwnerCells.Add(cell,owners=new List<int>());
                    owners.Add(index.ArcOwners[i]);
                }
            }
            currentGraphReport.IndexedArcs++;
        }
    }

    private void TrimProtectedIndex(int mark)
    {
        if(graphCollision==null)return;
        var index=graphCollision;
        for(int i=index.ArcCells.Count-1;i>=mark;i--)
        {
            foreach(var cell in index.ArcCells[i])
            {
                ChangeCell(index.Protected,cell,-1);
                if(index.OwnerCells!=null)
                {
                    // Indexed arcs are appended and removed as a suffix;
                    // each arc contributes a cell at most once.
                    var owners=index.OwnerCells[cell];
                    owners.RemoveAt(owners.Count-1);
                    if(owners.Count==0)index.OwnerCells.Remove(cell);
                }
            }
            index.ArcCells.RemoveAt(i);
        }
    }

    private void StampGraphArcOwners()
    {
        var owners=graphCollision?.ArcOwners;
        if(owners==null)return;
        while(owners.Count<protectedJumps.Count)
            owners.Add(currentGraphReport.ActiveProtectedJob);
    }

    // Called only after an exact protected-tile collision. Count each
    // owner once per rejected candidate, not once per cell or arc.
    private void RecordProtectedOwners(Platform candidate)
    {
        var index=graphCollision;
        var seen=index.BlockingOwners;seen.Clear();
        RectInt box=candidate.Bounds;
        for(int y=box.yMin;y<box.yMax;y++)
        for(int x=box.xMin;x<box.xMax;x++)
            if(index.OwnerCells.TryGetValue(new Vector2Int(x,y),out var owners)&&
                PlatformHasTile(candidate,x,y))
                foreach(int owner in owners)seen.Add(owner);
        if(seen.Count==0)return;
        currentGraphReport.OwnerTrackedRejects++;
        foreach(int owner in seen)
        {
            currentGraphReport.ProtectedOwnerVotes.TryGetValue(owner,out int count);
            currentGraphReport.ProtectedOwnerVotes[owner]=count+1;
            currentGraphReport.OwnerVotes++;
        }
    }

    public sealed class GraphDiagnostic
    {
        public readonly List<RoomGraphPlatformPlacer.Report> Attempts=new List<RoomGraphPlatformPlacer.Report>();
        public long ShapeTicks,FloorTicks,FinalValidationTicks,SupplementaryTicks;
        public RoomGraphPlatformPlacer.Snapshot Snapshot;
    }
    public GraphDiagnostic LastGraphDiagnostic {get;private set;}
    private RoomGraphPlatformPlacer.Report currentGraphReport;

    private List<Vector2[]> CaptureGraphJumps()
    {
        var result=new List<Vector2[]>();
        foreach(var arc in protectedJumps)
        {
            var points=new Vector2[17];
            for(int i=0;i<points.Length;i++)
                points[i]=PlayerRectAt(arc,arc.duration*i/(points.Length-1)).center;
            result.Add(points);
        }
        return result;
    }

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
        try {return TryGenerateGraphTerrainCore(data);}
        finally {graphMotion=null;graphEntranceWitnesses=null;graphCollision=null;currentGraphReport=null;}
    }

    private bool TryGenerateGraphTerrainCore(RoomData data)
    {
        LastGraphDiagnostic=new GraphDiagnostic();currentGraphReport=null;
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
        var degrees = new int[graph.Nodes.Count];
        foreach(var edge in graph.Edges){degrees[edge.A]++;degrees[edge.B]++;}
        var encounterWidths = new int[graph.Nodes.Count];
        var spawner = mapManager.enemySpawner;
        if(spawner != null)
        {
            foreach(var n in graph.Nodes)
            {
                var types = new List<EnemyArchetype>();
                foreach(int index in slots[n.Id])
                {
                    if(index<0||index>=spawner.spawnRules.Count)continue;
                    var rule=spawner.spawnRules[index];
                    if(rule.enemyPrefab==null)continue;
                    types.Add(rule.enemyPrefab.UsesPrefabProfile?
                        rule.enemyPrefab.Archetype:rule.archetype);
                }
                encounterWidths[n.Id]=RoomTerrainGeometry.EncounterWidth(types,
                    spawner.edgePadding,spawner.formationGap);
            }
        }
        int safeRise = MaximumSafeRise();
        int landingWidth = Mathf.CeilToInt(PlayerWidth + 2f * CollisionMargin) + 2;
        int attempts = Mathf.Clamp(GraphPlacementAttempts, 1, 5);
        int flexibleAttempts=GraphOptimizeCollision&&GraphRouteRecovery&&GraphFlexibleRecovery?
            Mathf.Clamp(GraphFlexibleAttempts,0,3):0;
        int originalAttempts=attempts+flexibleAttempts;
        int anchorSpaceAttempts=flexibleAttempts>0&&GraphAnchorSpaceRecovery?
            Mathf.Clamp(GraphAnchorSpaceAttempts,0,3):0;
        int spaceEnd=originalAttempts+anchorSpaceAttempts;
        // High-degree center anchors only. The original logical graph,
        // routes, difficulty and enemy budget remain untouched.
        int splitNode=graph.CenterNodeId;
        int splitAttempts=GraphNodeSplitRecovery&&flexibleAttempts>0&&splitNode>=0&&
            degrees[splitNode]>=Mathf.Clamp(GraphNodeSplitMinDegree,5,12)?
            Mathf.Clamp(GraphNodeSplitAttempts,0,3):0;
        // Insert the bounded split sequence after the first original
        // attempt, or at the end for an order-only comparison. Every
        // original v8.3 attempt retains its seed and its full budget.
        int splitInsert=GraphSplitEarly?1:spaceEnd;
        int sharedAttempts=GraphRouteSpacePlanning&&GraphSharedHubPlanning&&splitNode>=0&&
            graph.Nodes[splitNode].Role==TerrainNodeRole.Hub&&degrees[splitNode]>=3?1:0;
        int regionAttempts=GraphRouteSpacePlanning&&GraphRegionPlanning?1:0;
        int routeSpaceAttempts=(GraphRouteSpacePlanning?1+sharedAttempts:0)+regionAttempts;
        for (int attempt = 0; attempt < routeSpaceAttempts+spaceEnd+splitAttempts; attempt++)
        {
            bool routeSpaces=attempt<routeSpaceAttempts;
            bool regionPlan=attempt<regionAttempts;
            bool sharedHub=!regionPlan&&attempt<regionAttempts+sharedAttempts;
            int legacyAttempt=attempt-routeSpaceAttempts;
            int splitStage=!routeSpaces&&legacyAttempt>=splitInsert&&legacyAttempt<splitInsert+splitAttempts?
                legacyAttempt-splitInsert+1:0;
            int originalIndex=legacyAttempt>=splitInsert+splitAttempts?legacyAttempt-splitAttempts:legacyAttempt;
            int anchorSpaceStage=routeSpaces||splitStage>0||originalIndex<originalAttempts?0:originalIndex-originalAttempts+1;
            int seedAttempt=routeSpaces?0:splitStage>0?attempts+(splitStage-1)%flexibleAttempts:
                anchorSpaceStage==0?originalIndex:attempts+(anchorSpaceStage-1)%flexibleAttempts;
            int flexibleStage=seedAttempt<attempts?0:seedAttempt-attempts+1;
            graphMotion=null;
            graphEntranceWitnesses=null;
            ResetGraphPlacement();
            long phaseStart=Stopwatch.GetTimestamp();
            var shapes = new Platform[graph.Nodes.Count+(splitStage>0?2:0)];
            int widest = 0;
            foreach (var n in graph.Nodes)
            {
                int encounterWidth = Mathf.Max(encounterWidths[n.Id],
                    slots[n.Id].Count == 0 ? 0 : slots[n.Id].Count * 4 + 4);
                var p = RoomTerrainGeometry.Generate(n, seedAttempt,
                    NormalPlatformMinWidth, NormalPlatformMaxWidth, DoorPlatformWidth,
                    StartPlatformWidth, landingWidth, safeRise, encounterWidth,
                    CarvingStrength, CarvingNoiseScale, SolidTopLayers,
                    splitStage>0&&n.Id==splitNode?(degrees[n.Id]+1)/2:degrees[n.Id],
                    GraphConnectionEntryWidth,GraphConnectionEdgeMargin);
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
            if(splitStage>0)
            {
                // Root retains its identity, door binding and original
                // encounter slots. Flatten only the rescue compound so
                // the deck has a continuous, permanent walking surface.
                var root=shapes[splitNode];
                root.surfaceOffsets=new int[root.width];
                root.bottomTrim=null;root.shape=PlatformShape.Solid;
                root.connectiveGroup=splitNode+1;root.connectivePart=1;
                int wingDegree=degrees[splitNode]/2;
                int wingWidth=Mathf.Max(landingWidth,Mathf.Max(1,GraphConnectionEntryWidth)*wingDegree+
                    Mathf.Max(0,GraphConnectionEdgeMargin));
                var wing=new Platform(Vector2Int.zero,wingWidth,Platform.PlatformType.Normal,2);
                wing.surfaceOffsets=new int[wing.width];
                wing.connectiveGroup=root.connectiveGroup;wing.connectivePart=3;
                int deckWidth=Mathf.Max(landingWidth,Mathf.Clamp(GraphConnectiveBridgeWidth,4,32));
                var deck=new Platform(Vector2Int.zero,deckWidth,Platform.PlatformType.Normal,1);
                deck.surfaceOffsets=new int[deck.width];
                deck.connectiveGroup=root.connectiveGroup;deck.connectivePart=2;
                deck.generatedBlockKind=GeneratedBlockKind.WoodBridge;
                deck.structureKind="ConnectiveBridge";
                shapes[graph.Nodes.Count]=wing;shapes[graph.Nodes.Count+1]=deck;
                widest=Mathf.Max(widest,Mathf.Max(wing.width,deck.width));
            }
            RoomTerrainGraph placementGraph=graph;
            Platform[] logicalShapes=shapes;
            if(sharedHub)
            {
                if(!TryPlanSharedApproaches(graph,shapes,landingWidth,out placementGraph,out shapes,out logicalShapes))continue;
                foreach(var p in shapes)widest=Mathf.Max(widest,p.width);
            }
            // Widths are final before anchor optimization. All profiles
            // still pass the existing internal and external jump checks.
            // Finite search envelope is a computational budget, not the final room size.
            int extent = (shapes.Length + 2) *
                (widest + Mathf.CeilToInt(SafeHorizontalReach(0f)) + PlatformMargin + 8);
            // A finite working envelope, not the actual floor/ceiling.
            // Center the anchor system vertically so lower ring paths can
            // extend downward as freely as upper ones can extend upward.
            Mapsize = new Vector2Int(extent * 2, extent * 2 + TopEmptyMargin);
            LastGraphDiagnostic.ShapeTicks+=Stopwatch.GetTimestamp()-phaseStart;
            currentGraphReport=new RoomGraphPlatformPlacer.Report{FlexibleStage=flexibleStage,AnchorSpaceStage=anchorSpaceStage,
                SplitStage=splitStage,SplitNode=splitStage>0?splitNode:-1,SplitDegree=splitStage>0?degrees[splitNode]:0,RouteSpaceAttempt=routeSpaces&&!regionPlan,RegionAttempt=regionPlan};
            LastGraphDiagnostic.Attempts.Add(currentGraphReport);
            if(regionPlan)currentGraphReport.JobFailures.Add("v10 region-first primary planning, seedAttempt=0");
            else if(routeSpaces)currentGraphReport.JobFailures.Add("v9 route-space fallback planning, seedAttempt=0");
            currentGraphReport.SharedHubAttempt=sharedHub;
            if(sharedHub)
            {
                foreach(var p in shapes)if(p.sharedGraphNodeIds.Count>0)
                {
                    currentGraphReport.SharedHubMembers+=p.sharedGraphNodeIds.Count+1;
                    currentGraphReport.SharedHubDifficultySpent+=p.sharedDifficultySpent;
                }
            }
            if(sharedHub)currentGraphReport.JobFailures.Add($"shared approaches members={currentGraphReport.SharedHubMembers} difficultySpent={currentGraphReport.SharedHubDifficultySpent} physicalNodes={shapes.Length}/{graph.Nodes.Count}");
            if(flexibleStage>0)currentGraphReport.JobFailures.Add($"flexible rescue stage={flexibleStage} seedAttempt={seedAttempt}");
            if(anchorSpaceStage>0)currentGraphReport.JobFailures.Add($"anchor space rescue stage={anchorSpaceStage} seedAttempt={seedAttempt}");
            if(splitStage>0)currentGraphReport.JobFailures.Add($"node split rescue stage={splitStage} seedAttempt={seedAttempt} node={splitNode} degree={degrees[splitNode]}");
            if(GraphOptimizeCollision&&GraphOptimizeJumpMotion)graphMotion=new JumpMotionCache();
            var marks = new Dictionary<Platform, int>();
            bool success;
            int checks;
            List<List<Platform>> physicalRoutes;
            string placementReason;
            graphCollision=GraphOptimizeCollision?new GraphCollisionState():null;
            bool ownerRecovery=graphCollision!=null&&GraphRouteRecovery&&GraphProtectedOwnerRecovery&&
                (graph.Topology==RoomTopologyType.ChordedRing||flexibleStage>0);
            if(ownerRecovery)
            {
                graphCollision.ArcOwners=new List<int>();
                graphCollision.OwnerCells=new Dictionary<Vector2Int,List<int>>();
            }
            if(flexibleStage>0)graphCollision.ArcBindings=new List<GraphArcBinding>();
            if(graphCollision!=null&&GraphCacheJumpResults&&flexibleStage==0)
                graphCollision.JumpResults=new Dictionary<(int,Platform,Vector2Int,Platform,Vector2Int,int,int,int,int,int,int),(bool,JumpArc)>();
            try
            {
            success = RoomGraphPlatformPlacer.TryPlace(placementGraph, shapes,
                extent, extent, FloorClearanceRow, Mathf.Max(1, GraphMinDoorSpacing), safeRise,
                PlayerWidth + 2f * CollisionMargin, Mathf.CeilToInt(PlayerHeight + CollisionMargin),
                SafeHorizontalReach, seedAttempt, Mathf.Clamp(splitStage>0?GraphSplitPlacementChecks:GraphPlacementChecks, 100, 20000),
                Mathf.Clamp(GraphMaxRouteBridges, 0, 16),
                Mathf.Clamp(GraphAnchorRelaxIterations, 8, 128),GraphReserveJumpSpaces,
                Mathf.Max(0f,GraphReservationPenalty),GraphCaptureDebugSnapshot,currentGraphReport,
                GraphCaptureDebugSnapshot? (System.Func<List<Vector2[]>>)CaptureGraphJumps:null,
                (id, p, neighbours) => AcceptGraphPlatform(p, neighbours, marks),
                p => UndoGraphPlatform(p, marks), ProtectGraphConnection,
                ()=>protectedJumps.Count,TrimGraphArcs,
                GraphRouteRecovery?(splitStage>0?Mathf.Clamp(GraphSplitRecoveryPasses,0,2):Mathf.Clamp(GraphRouteRecoveryPasses,0,4)):0,
                Mathf.Clamp(splitStage>0?GraphSplitRecoveryChecks:GraphRouteRecoveryChecks,0,20000),
                ownerRecovery&&splitStage==0?Mathf.Clamp(GraphProtectedOwnerPasses,0,3):0,
                Mathf.Clamp(GraphProtectedOwnerChecks,0,20000),flexibleStage,anchorSpaceStage,
                Mathf.Clamp(GraphAnchorSpacePasses,1,3),splitStage,splitNode,IsInsideRoom,
                !routeSpaces&&(!GraphRouteSpacePlanning||GraphRouteSpaceLegacyJointFallback)&&GraphJointEntranceRecovery&&
                    (splitStage>0||flexibleStage>0||anchorSpaceStage>0||GraphJointEntrancesOnInitialAttempts),routeSpaces,
                PreviewGraphSplitLinks,out checks,
                out physicalRoutes, out placementReason);
            }
            finally { graphCollision=null; }
            LastGraphDiagnostic.Snapshot=currentGraphReport.DebugSnapshot;
            if (!success)
            {
                data.graphPlacementFailure = placementReason + ", checks=" + checks;
                continue;
            }

            // Establish a real floor only after all mandatory terrain exists.
            phaseStart=Stopwatch.GetTimestamp();
            bool floorOK=FinalizeGraphFloor(out Platform recovery);
            LastGraphDiagnostic.FloorTicks+=Stopwatch.GetTimestamp()-phaseStart;
            if (!floorOK)
            {
                currentGraphReport.JobFailures.Add("phase=floor recovery failed");
                currentGraphReport.AttemptFailure="floor recovery connection failed";
                data.graphPlacementFailure = "floor recovery connection failed";
                if(LastGraphDiagnostic.Snapshot!=null)LastGraphDiagnostic.Snapshot.Failure=data.graphPlacementFailure;
                continue;
            }

            // Retain original node IDs; list index zero is the expected spawn pad.
            var entry = logicalShapes[graph.EntryNodeId];
            platforms.Remove(entry); platforms.Insert(0, entry);
            platformPositions.Clear();
            foreach (var p in platforms) platformPositions.Add(p.position);
            entryTopY = entry.position.y;
            for (int i = 0; i < graph.Routes.Count; i++)
            {
                MarkRoute(physicalRoutes[i], i);
            }
            phaseStart=Stopwatch.GetTimestamp();
            CompactGeneratedBounds();
            bool valid=ValidateGraphTerrain(graph, logicalShapes, physicalRoutes, recovery, slots, out string reason);
            LastGraphDiagnostic.FinalValidationTicks+=Stopwatch.GetTimestamp()-phaseStart;
            if (!valid)
            {
                currentGraphReport.JobFailures.Add("phase=final validation reason="+reason);
                currentGraphReport.AttemptFailure=reason;
                data.graphPlacementFailure = reason;
                if(LastGraphDiagnostic.Snapshot!=null)LastGraphDiagnostic.Snapshot.Failure=reason;
                continue;
            }
            data.graphPlacementAttempt = attempt;
            currentGraphReport.RouteSpaceSuccess=routeSpaces&&!regionPlan;
            currentGraphReport.RegionSuccess=regionPlan;
            currentGraphReport.SharedHubSuccess=sharedHub;
            currentGraphReport.FlexibleRoomSuccess=flexibleStage>0;
            currentGraphReport.AnchorSpaceRoomSuccess=anchorSpaceStage>0;
            currentGraphReport.SplitRoomSuccess=splitStage>0;
            data.graphPlacementFailure = null;
            extraRouteCount = graph.Edges.Count - graph.Nodes.Count + 1;
            floorRecoveryLinks = 1;
            phaseStart=Stopwatch.GetTimestamp();
            if (UseGraphSupplementaryTerrain) GenerateGraphSupplementaryTerrain(graph);
            LastGraphDiagnostic.SupplementaryTicks+=Stopwatch.GetTimestamp()-phaseStart;
            currentGraphReport=null;
            if (LogRoomGeneration)
                Debug.Log($"[RoomGraph] seed={graph.Seed} topology={graph.Topology} attempt={attempt} checks={checks}", this);
            return true;
        }
        currentGraphReport=null;
        Debug.LogWarning($"[RoomGraph] seed={graph.Seed} topology={graph.Topology} failed: {data.graphPlacementFailure}. Using safe floor room.", this);
        return false;
    }

    private bool FlexibleArcs => graphCollision!=null&&graphCollision.ArcBindings!=null;

    private bool FindGraphArc(Platform from,Platform to,out JumpArc arc)
    {
        if(currentGraphReport!=null&&currentGraphReport.ReuseEntranceWitnesses&&graphEntranceWitnesses!=null&&
            graphEntranceWitnesses.TryGetValue((from,from.position,to,to.position),out var witness))
        {
            if(JumpIsClear(witness,from,to,null))
            {currentGraphReport.EntranceArcHits++;arc=witness;return true;}
            currentGraphReport.EntranceArcRejects++;
        }
        if(!FlexibleArcs||!GraphPreferHighArcs)return TryFindJump(from,to,out arc);
        foreach(var a in RoomTerrainGeometry.Surfaces(from))
        foreach(var b in RoomTerrainGeometry.Surfaces(to))
            if(TrySurfaceJumpUncached(from,a,to,b,out arc,true))return true;
        arc=default(JumpArc);return false;
    }

    private float GraphArcPeak(JumpArc a)
    {
        float apex=a.jumpVelocity/a.gravity;
        float first=Mathf.Min(apex,a.secondJumpTime>=0?a.secondJumpTime:a.duration);
        float height=a.jumpVelocity*first-.5f*a.gravity*first*first;
        if(a.secondJumpTime>=0)
        {
            float t=a.secondJumpTime,second=Mathf.Min(apex,a.duration-t);
            height=Mathf.Max(height,a.jumpVelocity*t-.5f*a.gravity*t*t+
                a.jumpVelocity*second-.5f*a.gravity*second*second);
        }
        return a.startFeetY+height;
    }

    // A bounded witness pool is a hint, never a proof of current clearance.
    // Every reused arc must pass the exact current solid index again.
    private bool FindReplacementArc(int slot,out JumpArc arc)
    {
        var binding=graphCollision.ArcBindings[slot];
        if(binding.Alternatives==null)binding.Alternatives=new List<JumpArc>();
        var pool=binding.Alternatives;
        bool found=false;arc=default(JumpArc);
        float best=float.NegativeInfinity;
        foreach(var option in pool)
        {
            float score=GraphPreferHighArcs?GraphArcPeak(option):0f;
            if(found&&score<=best)continue;
            if(!JumpIsClear(option,binding.From,binding.To,null))continue;
            arc=option;best=score;found=true;
        }
        if(found){currentGraphReport.FlexibleAlternativeHits++;return true;}
        if(currentGraphReport.FlexibleArcSearches>=Mathf.Clamp(GraphFlexibleArcSearchLimit,0,20000))
        {currentGraphReport.FlexibleLimitRejects++;return false;}
        currentGraphReport.FlexibleArcSearches++;
        var options=new List<JumpArc>();
        int limit=Mathf.Clamp(GraphFlexibleAlternatives,1,8);
        if(binding.Internal)
            TrySurfaceJumpUncached(binding.From,binding.A,binding.To,binding.B,out arc,GraphPreferHighArcs,options,limit);
        else
        {
            foreach(var a in RoomTerrainGeometry.Surfaces(binding.From))
            {
                foreach(var b in RoomTerrainGeometry.Surfaces(binding.To))
                {
                    TrySurfaceJumpUncached(binding.From,a,binding.To,b,out arc,GraphPreferHighArcs,options,limit);
                    if(options.Count>=limit)break;
                }
                if(options.Count>=limit)break;
            }
        }
        if(options.Count==0)return false;
        arc=options[0];
        foreach(var option in options)
            if(GraphPreferHighArcs&&GraphArcPeak(option)>GraphArcPeak(arc))arc=option;
        pool.Clear();
        pool.Add(arc);
        if(limit>1)pool.Add(protectedJumps[slot]);
        foreach(var option in options)
        {
            if(pool.Count>=limit)break;
            if(!pool.Contains(option))pool.Add(option);
        }
        return true;
    }

    private bool PrepareGraphArcChanges(Platform candidate,out List<GraphArcChange> changes)
    {
        changes=new List<GraphArcChange>();
        var index=graphCollision;
        RectInt box=candidate.Bounds;
        var slots=new List<int>();
        // ArcCells were synchronized by BlocksProtectedJump; they use
        // precisely the existing sampled body-tile collision contract.
        for(int slot=0;slot<index.ArcCells.Count;slot++)
        {
            foreach(var cell in index.ArcCells[slot])
            {
                if(!box.Contains(cell)||!PlatformHasTile(candidate,cell.x,cell.y))continue;
                slots.Add(slot);break;
            }
        }
        if(slots.Count==0)return false;
        currentGraphReport.FlexibleConflictCandidates++;
        IndexPlatform(candidate,1);
        try
        {
            foreach(int slot in slots)
            {
                if(!FindReplacementArc(slot,out JumpArc next))return false;
                changes.Add(new GraphArcChange{Slot=slot,Old=protectedJumps[slot],Next=next});
            }
            return true;
        }
        finally {IndexPlatform(candidate,-1);}
    }

    private void ApplyGraphArcChanges(List<GraphArcChange> changes,bool restore)
    {
        if(changes==null||changes.Count==0)return;
        // Preserve the suffix-based owner-index ordering contract.
        TrimProtectedIndex(changes[0].Slot);
        foreach(var change in changes)
            protectedJumps[change.Slot]=restore?change.Old:change.Next;
    }

    private bool AcceptGraphPlatform(Platform p, List<Platform> neighbours,
        Dictionary<Platform,int> marks)
    {
        if (!IsInsideRoom(p)){currentGraphReport.BoundsRejects++;return false;}
        long stamp=Stopwatch.GetTimestamp();
        bool flexible=FlexibleArcs;
        bool blocked=BlocksProtectedJump(p,!flexible);
        currentGraphReport.ProtectedTicks+=Stopwatch.GetTimestamp()-stamp;
        if (blocked&&!flexible){currentGraphReport.ProtectedRejects++;return false;}
        RectInt b = p.Bounds;
        int h = Mathf.CeilToInt(PlayerHeight + CollisionMargin);
        int w = Mathf.CeilToInt(PlayerWidth * .5f + CollisionMargin);
        b.xMin -= w; b.xMax += w; b.yMin -= h; b.yMax += h;
        foreach (var other in platforms)
            if (b.Overlaps(other.Bounds)&&!IsConnectiveSeam(p,other)){currentGraphReport.ClearanceRejects++;return false;}

        var arcs = new List<JumpArc>();
        var bindings=flexible?new List<GraphArcBinding>():null;
        List<GraphArcChange> changes=null;
        stamp=Stopwatch.GetTimestamp();
        try
        {
            if (!CollectInternalArcs(p, arcs,bindings)){currentGraphReport.JumpRejects++;return false;}
            foreach (var other in neighbours)
            {
                if (!FindGraphArc(other, p, out JumpArc forward) ||
                    !FindGraphArc(p, other, out JumpArc reverse)){currentGraphReport.JumpRejects++;return false;}
                arcs.Add(forward); arcs.Add(reverse);
                if(bindings!=null)
                {
                    bindings.Add(new GraphArcBinding{From=other,To=p});
                    bindings.Add(new GraphArcBinding{From=p,To=other});
                }
            }
            if(blocked&&!PrepareGraphArcChanges(p,out changes))
            {
                if(graphCollision.OwnerCells!=null)RecordProtectedOwners(p);
                currentGraphReport.ProtectedRejects++;
                return false;
            }
        }
        finally { currentGraphReport.JumpTicks+=Stopwatch.GetTimestamp()-stamp; }
        marks.Add(p, protectedJumps.Count);
        AddPlatform(p, true);
        IndexPlatform(p,1);
        if(changes!=null&&changes.Count>0)
        {
            ApplyGraphArcChanges(changes,false);
            graphCollision.ArcUndo.Add(p,changes);
            currentGraphReport.FlexibleAcceptedCandidates++;
            currentGraphReport.FlexibleArcReplacements+=changes.Count;
        }
        protectedJumps.AddRange(arcs);
        if(bindings!=null)graphCollision.ArcBindings.AddRange(bindings);
        StampGraphArcOwners();
        return true;
    }

    // Handles a segment of two already anchored logical nodes. Their
    // connection is verified with the entire placed geometry present.
    private bool ProtectGraphConnection(Platform a, Platform b)
    {
        long stamp=Stopwatch.GetTimestamp();
        try
        {
            if (!FindGraphArc(a,b,out JumpArc forward) ||
                !FindGraphArc(b,a,out JumpArc reverse)){currentGraphReport.JumpRejects++;return false;}
            protectedJumps.Add(forward);
            protectedJumps.Add(reverse);
            if(FlexibleArcs)
            {
                graphCollision.ArcBindings.Add(new GraphArcBinding{From=a,To=b});
                graphCollision.ArcBindings.Add(new GraphArcBinding{From=b,To=a});
            }
            StampGraphArcOwners();
            return true;
        }
        finally {currentGraphReport.JumpTicks+=Stopwatch.GetTimestamp()-stamp;}
    }

    private bool TryGraphFloorConnection(Platform target, out JumpArc forward, out JumpArc reverse)
    {
        forward=default(JumpArc);reverse=default(JumpArc);
        int width=Mathf.Max(8,Mathf.CeilToInt(PlayerWidth+2f*CollisionMargin)+2);
        int reach=Mathf.FloorToInt(SafeHorizontalReach(0f));
        // The virtual pad is a sampling window on the real continuous
        // floor, not a saved platform or an extra logical node.
        for(int gap=1;gap<=Mathf.Max(2,reach);gap+=2)
        for(int side=-1;side<=1;side+=2)
        {
            int x=side<0?target.Bounds.xMin-gap-(width-width/2):
                target.Bounds.xMax+gap+width/2;
            var pad=new Platform(new Vector2Int(x,floorTileY),width,Platform.PlatformType.Normal);
            if(pad.Bounds.xMin<1||pad.Bounds.xMax>Mapsize.x-1)continue;
            if(TryFindJump(pad,target,out forward)&&TryFindJump(target,pad,out reverse))
                return true;
        }
        return false;
    }

    private bool FinalizeGraphFloor(out Platform recovery)
    {
        recovery=null;
        if(platforms.Count==0)return false;
        int bottom=int.MaxValue;
        foreach(var p in platforms)bottom=Mathf.Min(bottom,p.Bounds.yMin);
        int head=Mathf.CeilToInt(PlayerHeight+CollisionMargin);
        // Keep a standing-height gap under the lowest bounding box.
        // The temporary floor is deliberately not used as a door anchor.
        floorTileY=bottom-head-1;
        if(floorTileY<0)return false;
        var targets=new List<Platform>(platforms);
        targets.Sort((a,b)=>
        {
            int cmp=a.Bounds.yMin.CompareTo(b.Bounds.yMin);
            return cmp!=0?cmp:a.position.x.CompareTo(b.position.x);
        });
        bool connected=false;
        foreach(var target in targets)
        {
            if(target.Bounds.yMin-floorTileY>MaximumSafeRise()+1)break;
            if(!TryGraphFloorConnection(target,out JumpArc up,out JumpArc down))continue;
            protectedJumps.Add(up);protectedJumps.Add(down);connected=true;break;
        }
        if(!connected)
        {
            // One thin recovery ledge, only if direct recovery is impossible.
            // Its two connections must be valid with every platform present.
            int width=Mathf.Max(5,Mathf.CeilToInt(PlayerWidth+2f*CollisionMargin)+3);
            int low=FloorClearanceRow;
            int high=floorTileY+MaximumSafeRise();
            foreach(var target in targets)
            {
                if(target.Bounds.yMin-floorTileY>MaximumSafeRise()*2+1)break;
                for(int y=low;y<=high&&!connected;y++)
                for(int gap=2;gap<=12&&!connected;gap+=2)
                for(int side=-1;side<=1&&!connected;side+=2)
                {
                    int x=side<0?target.Bounds.xMin-gap-(width-width/2):
                        target.Bounds.xMax+gap+width/2;
                    var step=new Platform(new Vector2Int(x,y),width,Platform.PlatformType.Normal);
                    step.surfaceOffsets=new int[width];step.isFloorRecovery=true;
                    if(!IsInsideRoom(step)||!HasClearSpace(step)||BlocksProtectedJump(step)||
                        !GraphProtectedWalking(step))continue;
                    platforms.Add(step);
                    JumpArc up=default(JumpArc),down=default(JumpArc),
                        f=default(JumpArc),r=default(JumpArc);
                    bool ok;
                    try
                    {
                        ok=TryGraphFloorConnection(step,out up,out down)&&
                            TryFindJump(step,target,out f)&&TryFindJump(target,step,out r);
                    }
                    finally { platforms.RemoveAt(platforms.Count-1); }
                    if(!ok)continue;
                    AddPlatform(step,true);recovery=step;
                    protectedJumps.Add(up);protectedJumps.Add(down);
                    protectedJumps.Add(f);protectedJumps.Add(r);connected=true;
                }
                if(connected)break;
            }
        }
        if(!connected)return false;

        // Translate all geometry and protected jump start heights together;
        // save a conventional floor at Y=0 for rendering/minimap/revisits.
        int shift=floorTileY;
        foreach(var p in platforms)p.position-=new Vector2Int(0,shift);
        for(int i=0;i<protectedJumps.Count;i++)
        {
            JumpArc arc=protectedJumps[i];arc.startFeetY-=shift;protectedJumps[i]=arc;
        }
        Mapsize.y-=shift;floorTileY=0;
        platformPositions.Clear();
        foreach(var p in platforms)platformPositions.Add(p.position);
        return true;
    }

    private void TrimGraphArcs(int mark)
    {
        TrimProtectedIndex(mark);
        var owners=graphCollision?.ArcOwners;
        if(owners!=null&&owners.Count>mark)owners.RemoveRange(mark,owners.Count-mark);
        var bindings=graphCollision?.ArcBindings;
        if(bindings!=null&&bindings.Count>mark)bindings.RemoveRange(mark,bindings.Count-mark);
        protectedJumps.RemoveRange(mark,protectedJumps.Count-mark);
    }

    private void UndoGraphPlatform(Platform p, Dictionary<Platform,int> marks)
    {
        int from = marks[p];
        TrimGraphArcs(from);
        IndexPlatform(p,-1);
        if(FlexibleArcs&&graphCollision.ArcUndo.TryGetValue(p,out var changes))
        {
            ApplyGraphArcChanges(changes,true);
            graphCollision.ArcUndo.Remove(p);
            currentGraphReport.FlexibleArcRestores+=changes.Count;
        }
        marks.Remove(p);
        platforms.Remove(p);
        mainPath.Remove(p);
        reachablePlatforms.Remove(p);
        platformPositions.RemoveAt(platformPositions.Count - 1);
    }

    private bool CollectInternalArcs(Platform p, List<JumpArc> arcs,List<GraphArcBinding> bindings=null)
    {
        var surfaces = RoomTerrainGeometry.Surfaces(p);
        float bodySpan = PlayerWidth + 2f * CollisionMargin;
        foreach (var s in surfaces)
            if (s.Width <= bodySpan) return false;
        for (int i = 1; i < surfaces.Count; i++)
        {
            JumpArc forward,reverse;
            bool high=bindings!=null&&GraphPreferHighArcs;
            if(high)
            {
                if(!TrySurfaceJumpUncached(p,surfaces[i-1],p,surfaces[i],out forward,true)||
                    !TrySurfaceJumpUncached(p,surfaces[i],p,surfaces[i-1],out reverse,true))return false;
            }
            else if (!TrySurfaceJump(p, surfaces[i-1], p, surfaces[i], out forward) ||
                !TrySurfaceJump(p, surfaces[i], p, surfaces[i-1], out reverse)) return false;
            arcs.Add(forward); arcs.Add(reverse);
            if(bindings!=null)
            {
                bindings.Add(new GraphArcBinding{From=p,To=p,Internal=true,A=surfaces[i-1],B=surfaces[i]});
                bindings.Add(new GraphArcBinding{From=p,To=p,Internal=true,A=surfaces[i],B=surfaces[i-1]});
            }
        }
        return true;
    }

    // Touching is permitted only at an exact, coplanar root/deck or
    // deck/wing seam. No ordinary platform can bypass clearance.
    public static bool IsConnectiveSeam(Platform a,Platform b)
    {
        if(a.connectiveGroup<=0||a.connectiveGroup!=b.connectiveGroup||
            a.position.y!=b.position.y)return false;
        bool parts=(a.connectivePart==2&&(b.connectivePart==1||b.connectivePart==3))||
            (b.connectivePart==2&&(a.connectivePart==1||a.connectivePart==3));
        return parts&&(a.Bounds.xMax==b.Bounds.xMin||b.Bounds.xMax==a.Bounds.xMin);
    }

    // Preview only: the caller has not committed any platforms. Register
    // the candidate solids together, without changing reachable platforms,
    // protected arcs, route markers or encounter data. Always undo the index
    // in reverse order, before the caller restores temporary positions.
    private bool[] PreviewGraphSplitLinks(List<Platform> geometry,List<(Platform,Platform)> links)
    {
        var result=new bool[links.Count];
        if(platforms.Count!=0||protectedJumps.Count!=0)return result;
        int count=0;
        try
        {
            foreach(var p in geometry)
            {
                platforms.Add(p);count++;
                IndexPlatform(p,1);
            }
            for(int i=0;i<links.Count;i++)
            {
                var a=links[i].Item1;var b=links[i].Item2;
                if(IsConnectiveSeam(a,b))
                {
                    float feet=a.position.y+1f+CollisionMargin;
                    var walk=Rect.MinMaxRect(Mathf.Min(a.Bounds.xMin,b.Bounds.xMin),feet,
                        Mathf.Max(a.Bounds.xMax,b.Bounds.xMax),feet+PlayerHeight);
                    bool clear=movement.walkSpeed>0f&&walk.xMin>=1&&walk.xMax<=Mapsize.x-1&&
                        walk.yMin>=floorTileY+1&&walk.yMax<=Mapsize.y-2;
                    foreach(var p in platforms)if(clear&&IntersectsPlatform(walk,p)){clear=false;break;}
                    result[i]=clear;
                }
                else if(currentGraphReport!=null&&currentGraphReport.CaptureEntranceWitnesses)
                {
                    // Preserve ordinary high-arc preference for flexible stages.
                    if(FindGraphArc(a,b,out var forward)&&FindGraphArc(b,a,out var reverse))
                    {
                        result[i]=true;
                        if(graphEntranceWitnesses==null)graphEntranceWitnesses=new Dictionary<(Platform,Vector2Int,Platform,Vector2Int),JumpArc>();
                        if(graphEntranceWitnesses.Count<256)
                        {
                            graphEntranceWitnesses[(a,a.position,b,b.position)]=forward;
                            graphEntranceWitnesses[(b,b.position,a,a.position)]=reverse;
                        }
                    }
                }
                else result[i]=TryFindJump(a,b,out _)&&TryFindJump(b,a,out _);
            }
            return result;
        }
        finally
        {
            for(int i=count-1;i>=0;i--){IndexPlatform(geometry[i],-1);platforms.RemoveAt(platforms.Count-1);}
        }
    }

    private bool ValidateConnectiveBridge(Platform root,Platform wing,Platform deck)
    {
        if(root==null||wing==null||deck==null||root.connectivePart!=1||wing.connectivePart!=3||
            deck.connectivePart!=2||root.connectiveGroup<=0||
            root.connectiveGroup!=wing.connectiveGroup||root.connectiveGroup!=deck.connectiveGroup||
            root.Bounds.Overlaps(wing.Bounds)||root.Bounds.Overlaps(deck.Bounds)||wing.Bounds.Overlaps(deck.Bounds)||
            wing.graphNodeId!=-1||deck.graphNodeId!=-1||
            wing.type!=Platform.PlatformType.Normal||deck.type!=Platform.PlatformType.Normal||
            wing.enemyRuleSlots.Count!=0||deck.enemyRuleSlots.Count!=0||
            wing.elements.Count!=0||deck.elements.Count!=0||
            deck.generatedBlockKind!=GeneratedBlockKind.WoodBridge)return false;
        float span=PlayerWidth+2f*CollisionMargin;
        foreach(var p in new[]{root,wing,deck})
        {
            if(!platforms.Contains(p)||!IsInsideRoom(p)||p.width<=span||
                p.surfaceOffsets==null||p.surfaceOffsets.Length!=p.width)return false;
            for(int x=p.Bounds.xMin;x<p.Bounds.xMax;x++)
                if(!PlatformHasTile(p,x,p.position.y))return false;
        }
        // Flat deck has a continuous solid top. Other forms retain actual
        // gaps and must pass the base-motion solver in both directions.
        if(IsConnectiveSeam(root,deck)&&IsConnectiveSeam(wing,deck))
        {
            if(movement.walkSpeed<=0f)return false;
            float left=Mathf.Min(root.Bounds.xMin,wing.Bounds.xMin);
            float right=Mathf.Max(root.Bounds.xMax,wing.Bounds.xMax);
            float feet=root.position.y+1f+CollisionMargin;
            Rect walk=Rect.MinMaxRect(left,feet,right,feet+PlayerHeight);
            if(walk.xMin<1||walk.xMax>Mapsize.x-1||walk.yMin<floorTileY+1||
                walk.yMax>Mapsize.y-2)return false;
            foreach(var p in platforms)if(IntersectsPlatform(walk,p))return false;
            return true;
        }
        return TryFindJump(root,deck,out _)&&TryFindJump(deck,root,out _)&&
            TryFindJump(deck,wing,out _)&&TryFindJump(wing,deck,out _);
    }

    // Private quotient graph for physical placement only. Logical graph, seed,
    // per-node difficulty and route identities remain the original RoomData.
    private bool TryPlanSharedApproaches(RoomTerrainGraph graph, Platform[] original,int landingWidth,
        out RoomTerrainGraph placement,out Platform[] compact,out Platform[] logical)
    {
        placement=graph;compact=original;logical=original;
        int hub=graph.CenterNodeId;
        var candidates=new List<int>();
        foreach(var edge in graph.Edges)
        {
            int id=edge.A==hub?edge.B:edge.B==hub?edge.A:-1;
            if(id<0||graph.Nodes[id].Role!=TerrainNodeRole.Normal||id==graph.EntryNodeId)continue;
            if(!candidates.Contains(id))candidates.Add(id);
        }
        // Prefer simple degree-two nodes from different spokes; do not
        // contract a door, junction, start, ring or shortcut.
        candidates.RemoveAll(id=>
        {
            int degree=0;foreach(var e in graph.Edges)if(e.A==id||e.B==id)degree++;
            return degree!=2;
        });
        // Pair/triple adjacent spokes in original route order; keep the
        // central arena independent. Each group has its own physical node.
        candidates.Sort((a,b)=>
        {
            int ra=graph.Routes.FindIndex(r=>r.NodeIds.Contains(a));
            int rb=graph.Routes.FindIndex(r=>r.NodeIds.Contains(b));
            int c=ra.CompareTo(rb);return c!=0?c:a.CompareTo(b);
        });
        if(candidates.Count<2)return false;
        var representative=new Dictionary<int,int>();
        logical=(Platform[])original.Clone();
        int limit=Mathf.Clamp(GraphSharedHubMaxNeighbours,2,3);
        for(int start=0;start<candidates.Count;)
        {
            int count=Mathf.Min(limit,candidates.Count-start);
            if(candidates.Count-start==limit+1&&limit==3)count=2;
            if(count<2)break;
            int rootId=candidates[start];var root=original[rootId];
            var mergedSlots=new List<int>();int width=landingWidth,thickness=1,difficulty=0;
            var external=new HashSet<int>();
            var group=candidates.GetRange(start,count);
            foreach(int id in group)
            {
                var p=original[id];width=Mathf.Max(width,p.width);
                thickness=Mathf.Max(thickness,p.thickness);
                difficulty+=graph.Nodes[id].Difficulty-1;mergedSlots.AddRange(p.enemyRuleSlots);
                foreach(var e in graph.Edges)
                {
                    int other=e.A==id?e.B:e.B==id?e.A:-1;
                    if(other>=0&&!group.Contains(other))external.Add(other);
                }
            }
            var types=new List<EnemyArchetype>();var spawner=mapManager.enemySpawner;
            if(spawner!=null)foreach(int index in mergedSlots)
            {
                if(index<0||index>=spawner.spawnRules.Count)continue;
                var rule=spawner.spawnRules[index];if(rule.enemyPrefab==null)continue;
                types.Add(rule.enemyPrefab.UsesPrefabProfile?rule.enemyPrefab.Archetype:rule.archetype);
            }
            width=Mathf.Max(width,mergedSlots.Count*4+4,
                external.Count*Mathf.Max(landingWidth,GraphConnectionEntryWidth)+GraphConnectionEdgeMargin);
            if(spawner!=null)width=Mathf.Max(width,RoomTerrainGeometry.EncounterWidth(types,spawner.edgePadding,spawner.formationGap));
            var shared=new Platform(Vector2Int.zero,width,Platform.PlatformType.Normal,thickness,PlatformShape.Solid,root.noiseSeed);
            shared.graphNodeId=rootId;shared.sharedDifficultySpent=difficulty;
            shared.sharedGraphNodeIds.AddRange(group.GetRange(1,count-1));
            shared.surfaceOffsets=new int[width];shared.enemyRuleSlots.AddRange(mergedSlots);
            if(mergedSlots.Count>0)shared.elements.Add(Platform.PlatformElement.Enemy);
            RoomTerrainGeometry.CarveUnderside(shared,root.noiseSeed,CarvingStrength,CarvingNoiseScale,SolidTopLayers);
            foreach(int id in group){logical[id]=shared;representative[id]=rootId;}
            start+=count;
        }
        var map=new int[original.Length];var list=new List<Platform>();
        placement=new RoomTerrainGraph{Topology=graph.Topology,Seed=graph.Seed,Context=graph.Context,
            LayoutSeed=graph.LayoutSeed,RouteSeed=graph.RouteSeed,TargetDifficulty=graph.TargetDifficulty};
        foreach(var n in graph.Nodes)
        {
            if(representative.TryGetValue(n.Id,out int rootId)&&rootId!=n.Id)continue;
            map[n.Id]=list.Count;list.Add(logical[n.Id]);
            placement.Nodes.Add(new TerrainGraphNode{Id=map[n.Id],Role=n.Role,DoorIndex=n.DoorIndex,
                TerrainType=n.TerrainType,Difficulty=n.Difficulty,AttributeSeed=n.AttributeSeed,TerrainSeed=n.TerrainSeed});
        }
        foreach(var pair in representative)map[pair.Key]=map[pair.Value];
        placement.CenterNodeId=map[hub];placement.EntryNodeId=map[graph.EntryNodeId];
        var seen=new HashSet<(int,int)>();
        foreach(var e in graph.Edges)
        {
            int a=map[e.A],b=map[e.B];if(a==b)continue;
            var key=(Mathf.Min(a,b),Mathf.Max(a,b));
            if(seen.Add(key))placement.Edges.Add(new TerrainGraphEdge{A=a,B=b,RouteSeed=e.RouteSeed});
        }
        foreach(var r in graph.Routes)
        {
            var route=new TerrainGraphRoute{Kind=r.Kind};
            foreach(int id in r.NodeIds)
            {
                int physical=map[id];
                if(route.NodeIds.Count==0||route.NodeIds[route.NodeIds.Count-1]!=physical)route.NodeIds.Add(physical);
            }
            if(route.NodeIds.Count<2)return false;
            placement.Routes.Add(route);
        }
        compact=list.ToArray();return true;
    }

    private bool ValidateGraphTerrain(RoomTerrainGraph graph, Platform[] shapes,
        List<List<Platform>> physicalRoutes, Platform recovery, List<int>[] expectedSlots, out string reason)
    {
        reason = null;
        if (!RoomTerrainGraphGenerator.Validate(graph, currentNode.connections.Count, out reason))
            return false;
        var logicalPlatforms=new HashSet<Platform>();
        foreach(var n in graph.Nodes)logicalPlatforms.Add(shapes[n.Id]);
        if (platforms.Count < logicalPlatforms.Count || platforms[0] != shapes[graph.EntryNodeId] ||
            physicalRoutes.Count != graph.Routes.Count)
        { reason = "missing graph platforms or entry"; return false; }
        var doors = new List<Platform>();
        var validated=new HashSet<Platform>();
        foreach (var n in graph.Nodes)
        {
            Platform p = shapes[n.Id];
            if (!p.RepresentsGraphNode(n.Id) || !platforms.Contains(p) ||
                p.surfaceOffsets == null || p.surfaceOffsets.Length != p.width)
            { reason = "invalid graph platform"; return false; }
            if (!IsInsideRoom(p)) { reason = "platform out of bounds"; return false; }
            if(currentGraphReport.RegionAttempt&&!p.terrainRegionIds.Contains(n.Id))
            {reason="missing logical region membership";return false;}
            if (validated.Add(p) && !CollectInternalArcs(p, new List<JumpArc>()))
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
        foreach(var p in logicalPlatforms)
        {
            var expected=new List<int>();
            foreach(var n in graph.Nodes)if(shapes[n.Id]==p)expected.AddRange(expectedSlots[n.Id]);
            var actual=new List<int>(p.enemyRuleSlots);expected.Sort();actual.Sort();
            if(expected.Count!=actual.Count){reason="graph encounter count mismatch";return false;}
            for(int k=0;k<expected.Count;k++)if(expected[k]!=actual[k]){reason="graph encounter slot mismatch";return false;}
            if(p.sharedGraphNodeIds.Count==0)continue;
            if(p.graphNodeId==graph.CenterNodeId||graph.Nodes[p.graphNodeId].Role!=TerrainNodeRole.Normal||p.type!=Platform.PlatformType.Normal||p.sharedGraphNodeIds.Count<1||p.sharedGraphNodeIds.Count>2)
            {reason="invalid shared hub";return false;}
            int difficulty=graph.Nodes[p.graphNodeId].Difficulty-1;
            bool rootAdjacent=false;foreach(var e in graph.Edges)if(e.A==p.graphNodeId&&e.B==graph.CenterNodeId||e.B==p.graphNodeId&&e.A==graph.CenterNodeId)rootAdjacent=true;
            if(!rootAdjacent){reason="shared approach root not adjacent to hub";return false;}
            var unique=new HashSet<int>();
            foreach(int id in p.sharedGraphNodeIds)
            {
                if(id<0||id>=graph.Nodes.Count||id==p.graphNodeId||!unique.Add(id)||shapes[id]!=p||graph.Nodes[id].Role!=TerrainNodeRole.Normal)
                {reason="invalid shared member";return false;}
                bool adjacent=false;foreach(var e in graph.Edges)if(e.A==id&&e.B==graph.CenterNodeId||e.B==id&&e.A==graph.CenterNodeId)adjacent=true;
                if(!adjacent){reason="nonadjacent shared member";return false;}
                difficulty+=graph.Nodes[id].Difficulty-1;
            }
            if(difficulty!=p.sharedDifficultySpent){reason="shared difficulty mismatch";return false;}
            if(RoomTerrainGeometry.EncounterSurface(p).Width<Mathf.Max(1,p.enemyRuleSlots.Count*4+4))
            {reason="shared encounter surface too narrow";return false;}
            if(movement.walkSpeed<=0f){reason="shared platform requires walking";return false;}
        }
        Platform splitRoot=null,splitWing=null,splitDeck=null;
        if(shapes.Length!=graph.Nodes.Count)
        {
            if(shapes.Length!=graph.Nodes.Count+2||graph.CenterNodeId<0)
            {reason="invalid split shape count";return false;}
            splitRoot=shapes[graph.CenterNodeId];
            splitWing=shapes[graph.Nodes.Count];splitDeck=shapes[graph.Nodes.Count+1];
            if(!ValidateConnectiveBridge(splitRoot,splitWing,splitDeck))
            {reason="connective bridge final movement validation failed";return false;}
        }
        // Every original route must appear in order in its physical chain.
        // The same wing/deck may implement multiple incident routes, but
        // ordinary inserted jump connectors still must be unique.
        var represented = new HashSet<Platform>();
        foreach(var n in graph.Nodes)represented.Add(shapes[n.Id]);
        int splitRoutes=0;
        var regionTransitions=new Dictionary<Platform,(int,int)>();
        for (int i = 0; i < physicalRoutes.Count; i++)
        {
            var path = physicalRoutes[i];
            var logical = new List<int>();
            foreach(int id in graph.Routes[i].NodeIds)
                if(logical.Count==0||shapes[logical[logical.Count-1]]!=shapes[id])logical.Add(id);
            int next = 0;
            if (path.Count < logical.Count || path[0] != shapes[logical[0]] ||
                path[path.Count-1] != shapes[logical[logical.Count-1]])
            { reason = "physical route endpoints " + i; return false; }
            bool splitPrefix=splitRoot!=null&&path.Count>=4&&path[0]==splitRoot&&
                path[1]==splitDeck&&path[2]==splitWing;
            bool splitSuffix=splitRoot!=null&&path.Count>=4&&path[path.Count-1]==splitRoot&&
                path[path.Count-2]==splitDeck&&path[path.Count-3]==splitWing;
            if(splitPrefix||splitSuffix)splitRoutes++;
            for (int j = 0; j < path.Count; j++)
            {
                var p = path[j];
                if (!platforms.Contains(p)) { reason = "missing route platform " + i; return false; }
                if (p.graphNodeId >= 0)
                {
                    if (next >= logical.Count || p != shapes[logical[next++]])
                    { reason = "logical route order " + i; return false; }
                }
                else if(p==splitWing||p==splitDeck)
                {
                    bool correct=splitPrefix&&(j==1||j==2)||splitSuffix&&(j==path.Count-2||j==path.Count-3);
                    if(!correct){reason="invalid connective route order "+i;return false;}
                    represented.Add(p);
                }
                else if(currentGraphReport.RegionAttempt&&p.terrainRegionIds.Count>0)
                {
                    // A physical transition can belong to both adjacent
                    // logical regions and be reused by their required routes.
                    if(next<=0||next>=logical.Count||p.terrainRegionIds.Count!=2||
                        p.enemyRuleSlots.Count!=0||p.type!=Platform.PlatformType.Normal||
                        !IsInsideRoom(p)||p.surfaceOffsets==null||p.surfaceOffsets.Length!=p.width||
                        !p.terrainRegionIds.Contains(logical[next-1])||!p.terrainRegionIds.Contains(logical[next]))
                    {reason="invalid region transition "+i;return false;}
                    int a=Mathf.Min(logical[next-1],logical[next]),b=Mathf.Max(logical[next-1],logical[next]);
                    if(regionTransitions.TryGetValue(p,out var owner)&&(owner.Item1!=a||owner.Item2!=b))
                    {reason="region transition ownership mismatch";return false;}
                    regionTransitions[p]=(a,b);represented.Add(p);
                }
                else if (!represented.Add(p) || !IsInsideRoom(p) ||
                    p.type != Platform.PlatformType.Normal || p.surfaceOffsets == null ||
                    p.surfaceOffsets.Length != p.width)
                { reason = "invalid bridge in route " + i; return false; }
                // The two shared internal links were validated once above.
                bool internalLink=j>0&&splitRoot!=null&&
                    ((p==splitDeck&&(path[j-1]==splitRoot||path[j-1]==splitWing))||
                    (path[j-1]==splitDeck&&(p==splitRoot||p==splitWing)));
                if (j > 0 && !internalLink &&
                    (!TryFindJump(path[j-1], p, out _) ||
                    !TryFindJump(p, path[j-1], out _)))
                { reason = "physical route edge " + i + ":" + j; return false; }
            }
            if (next != logical.Count) { reason = "missing logical node " + i; return false; }
        }
        if(splitRoot!=null&&splitRoutes!=currentGraphReport.SplitWingRoutes)
        {reason="connective route allocation mismatch";return false;}
        if (recovery != null)
        {
            if (!platforms.Contains(recovery) || !recovery.isFloorRecovery ||
                !IsInsideRoom(recovery) || !represented.Add(recovery))
            { reason = "invalid floor recovery ledge"; return false; }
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

using System;
using System.Collections.Generic;
using UnityEngine;

// v11 data contract: rooms own each record once. Membership is by ID,
// not by platform count or a single parent. No generation or runtime AI
// dependency is required to inspect this saved hierarchy.
[Serializable]
public sealed class RoomSpatialHierarchy
{
    public const int SchemaVersion = 1;
    public int Version = SchemaVersion;
    public List<SpatialRoute> Routes = new List<SpatialRoute>();
    public List<SpatialRegion> Regions = new List<SpatialRegion>();
    public List<PhysicalNode> PhysicalNodes = new List<PhysicalNode>();
    public List<PhysicalLink> Links = new List<PhysicalLink>();
    public int EntryPhysicalId = -1;
    public List<RegionEncounterAllocation> EncounterAllocations = new List<RegionEncounterAllocation>();
    public List<SpatialOverlap> Overlaps = new List<SpatialOverlap>();
    public int MissingSharedRegions;
    public int UnrelatedOverlapArea;
    public int SelectedLayoutVariant = -1;
    public int SharedPortPairs, SeparatePortPairs, UnresolvedPortPairs;
    public List<SharedTerrainCandidate> SharedTerrainCandidates = new List<SharedTerrainCandidate>();

    [Serializable]
    public sealed class SpatialRoute
    {
        public int Id;
        public TerrainRouteKind Kind;
        public List<int> RegionIds = new List<int>();
        public List<int> PhysicalPath = new List<int>();
        public float PreferredLength;
        public List<RouteSpaceSample> SpaceSamples = new List<RouteSpaceSample>();
        public List<RectInt> CorridorCells = new List<RectInt>();
    }

    [Serializable]
    public sealed class RouteSpaceSample
    {
        public int RegionId;
        public Vector2 Center;
        public RectInt Window;
    }

    public enum OverlapKind { SharedRegion, AdjacentRegions, UnrelatedRegions }

    [Serializable]
    public sealed class SpatialOverlap
    {
        public int RegionA, RegionB;
        public OverlapKind Kind;
        public RectInt Cells;
    }

    [Serializable]
    public sealed class SpatialRegion
    {
        public int Id;
        public TerrainNodeRole Role;
        public PlannedTerrainType TerrainType;
        public int DifficultyBudget;
        public RoomRegionDemand Demand;
        public List<int> LogicalNodeIds = new List<int>();
        public List<int> RouteIds = new List<int>();
        public List<RectInt> Cells = new List<RectInt>();
        public bool SharedWindowFeasible;
        public List<RegionPort> Ports = new List<RegionPort>();
        public List<int> PhysicalNodeIds = new List<int>();
        // An encounter belongs to one region even when its platform is shared.
        public List<int> EncounterSlots = new List<int>();
        public bool IsCombat => EncounterSlots.Count > 0;
    }

    public enum PortKind { Unresolved, SharedLanding, SeparateLanding }

    [Serializable]
    public sealed class RegionPort
    {
        public int TargetRegionId;
        public RectInt LandingArea;
        public PortKind Kind;
        public int ConnectionId = -1;
        public bool ReusesLandingSpace;
        public Vector2 ApproachDirection;
        public List<int> PhysicalNodeIds = new List<int>();
    }

    public enum SharedTerrainKind { CommonSurface, SpanningSurface, Compound }

    [Serializable]
    public sealed class SharedTerrainCandidate
    {
        public int ConnectionId;
        public int RegionA, RegionB;
        public SharedTerrainKind Kind;
        public RectInt SurfaceWindow;
        public RectInt RegionAWindow, RegionBWindow;
        public int RequiredCombatWidth;
        public int CombatOwnerRegionId = -1;
        public float OverlapRatio;
        public bool CoversAllPorts;
        // Alternatives may conflict; selection and actual physics are later stages.
    }

    [Serializable]
    public sealed class PhysicalNode
    {
        public int Id;
        public int SavedPlatformIndex = -1;
        public int TransitionConnectionId = -1;
        public List<int> RegionIds = new List<int>();
        public int CombatOwnerRegionId = -1;
    }

    // One record per logical region, even when surfaces are shared.
    [Serializable]
    public sealed class RegionEncounterAllocation
    {
        public int RegionId;
        public int DifficultyBudget;
        public int PhysicalNodeId = -1;
        public RectInt CombatSurface;
        public List<int> EncounterSlots = new List<int>();
    }

    [Serializable]
    public sealed class PhysicalLink
    {
        public int A, B;
        // True only after both directions have passed the movement validator.
        public bool BidirectionalVerified;
        // Conservative tile envelope of both sampled player-body trajectories.
        public List<Vector2Int> ReservedAirCells = new List<Vector2Int>();
    }

    // Logical projection only. No Platform instances are created here.
    // Spatial cells, ports and physical graph are populated by later stages.
    public static RoomSpatialHierarchy FromLogicalGraph(RoomTerrainGraph graph, List<int>[] slots)
    {
        if(graph==null)throw new ArgumentNullException(nameof(graph));
        if(slots==null||slots.Length!=graph.Nodes.Count)
            throw new ArgumentException("Encounter allocation must match logical graph.",nameof(slots));
        var result=new RoomSpatialHierarchy();
        var byId=new Dictionary<int,SpatialRegion>();
        foreach(var node in graph.Nodes)
        {
            var region=new SpatialRegion{Id=node.Id,Role=node.Role,TerrainType=node.TerrainType,
                DifficultyBudget=Math.Max(0,node.Difficulty-1)};
            region.LogicalNodeIds.Add(node.Id);
            region.EncounterSlots.AddRange(slots[node.Id]);
            byId.Add(region.Id,region);result.Regions.Add(region);
        }
        for(int i=0;i<graph.Routes.Count;i++)
        {
            var source=graph.Routes[i];
            var route=new SpatialRoute{Id=i,Kind=source.Kind};
            foreach(int id in source.NodeIds)
            {
                route.RegionIds.Add(id);
                var region=byId[id];
                if(!region.RouteIds.Contains(i))region.RouteIds.Add(i);
            }
            result.Routes.Add(route);
        }
        foreach(var edge in graph.Edges)
        {
            byId[edge.A].Ports.Add(new RegionPort{TargetRegionId=edge.B});
            byId[edge.B].Ports.Add(new RegionPort{TargetRegionId=edge.A});
        }
        return result;
    }
}

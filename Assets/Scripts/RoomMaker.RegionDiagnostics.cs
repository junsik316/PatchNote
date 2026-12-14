#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Diagnostics;
using UnityEngine;

public partial class RoomMaker
{
    public sealed class RegionDiagnosticResult
    {
        public RoomTerrainGraph Graph;
        public RoomSpatialHierarchy Hierarchy;
        public List<Platform> Terrain=new List<Platform>();
        public string Stage,Failure;
        public readonly Dictionary<string,double> PhaseMs=new Dictionary<string,double>();
        public float[] SafeReach;
        public int SafeRise;
        public bool Success=>Failure==null&&Stage=="complete";
    }

    // Isolated editor preview, using the same world contexts, enemy rules
    // and baseline movement profile as the legacy placement benchmark.
    // No legacy generation, tile rendering, fallback or room-cache writes.
    public RegionDiagnosticResult GenerateRegionRoomForDiagnostics(MapTree.Node node)
    {
        if(node==null||node.type==MapTree.NodeType.boss||mapTree==null||mapManager==null)
            throw new InvalidOperationException("Requires an isolated configured non-boss room.");
        var result=new RegionDiagnosticResult();
        long start=Stopwatch.GetTimestamp();
        void Phase(string name)
        {
            long now=Stopwatch.GetTimestamp();
            if(result.Stage!=null)result.PhaseMs[result.Stage]=(now-start)*1000.0/Stopwatch.Frequency;
            result.Stage=name;start=now;
        }
        currentNode=node;
        ResetGraphPlacement();
        CacheBaseMovementProfile();
        try
        {
            Phase("11.1 graph and hierarchy");
            var graph=RoomTerrainGraphGenerator.Generate(mapTree.CreateRoomGraphContext(node));
            result.Graph=graph;
            PlanEnemyRules();
            var slots=AllocateGraphEncounters(graph);
            var h=RoomSpatialHierarchy.FromLogicalGraph(graph,slots);
            result.Hierarchy=h;
            int rise=MaximumSafeRise();
            float reach=SafeHorizontalReach(0f);
            result.SafeRise=rise;result.SafeReach=new float[2*rise+1];
            for(int dy=-rise;dy<=rise;dy++)result.SafeReach[dy+rise]=SafeHorizontalReach(dy);
            float Reach(int dy)=>Mathf.Abs(dy)>rise?0f:result.SafeReach[dy+rise];
            int head=Mathf.CeilToInt(PlayerHeight+CollisionMargin);
            int landing=Mathf.CeilToInt(PlayerWidth+2f*CollisionMargin)+2;
            Phase("11.2 demand");
            var widths=new int[graph.Nodes.Count];
            var spawner=mapManager.enemySpawner;
            if(spawner!=null)
            {
                foreach(var n in graph.Nodes)
                {
                    var types=new List<EnemyArchetype>();
                    foreach(int id in slots[n.Id])
                    {
                        var rule=spawner.spawnRules[id];
                        if(rule.enemyPrefab!=null)types.Add(rule.enemyPrefab.UsesPrefabProfile?
                            rule.enemyPrefab.Archetype:rule.archetype);
                    }
                    widths[n.Id]=RoomTerrainGeometry.EncounterWidth(types,spawner.edgePadding,spawner.formationGap);
                }
            }
            RoomRegionDemandPlanner.Calculate(h,widths,landing,rise,reach,head,
                DoorPlatformWidth,StartPlatformWidth,GraphConnectionEntryWidth,GraphConnectionEdgeMargin);
            Phase("11.3-4 layout and overlap");
            RoomRegionOverlapPlanner.PlanBest(graph,h,reach,rise);
            if(h.MissingSharedRegions!=0){result.Failure="unresolved shared windows: "+h.MissingSharedRegions;return result;}
            Phase("11.5 ports");
            RoomRegionPortPlanner.Allocate(h,head);
            if(h.UnresolvedPortPairs!=0){result.Failure="unresolved ports: "+h.UnresolvedPortPairs;return result;}
            Phase("11.6 shared candidates");
            RoomSharedTerrainPlanner.Analyze(h,head);
            Phase("11.7 terrain");
            bool built=RoomRegionTerrainBuilder.TryBuild(h,graph.EntryNodeId,graph.LayoutSeed,head,
                out var terrain,out var failure,rise,Reach,CheckRegionLinks);
            result.Terrain=terrain;
            if(!built){result.Failure=failure;return result;}
            Phase("11.8 compound");
            if(!RoomRegionCompoundBuilder.TryConnect(h,terrain,graph.LayoutSeed,head,rise,Reach,24,out failure,CheckRegionLinks))
            {result.Failure=failure;return result;}
            Phase("11.9 network");
            if(!RoomRegionNetworkBuilder.TryConnect(h,terrain,graph.LayoutSeed,head,rise,Reach,24,out failure,CheckRegionLinks))
            {result.Failure=failure;return result;}
            Phase("11.10 airspace");
            if(!TryReserveRegionAirspace(h,terrain,out failure))
            {result.Failure=failure;return result;}
            Phase("11.11 encounters");
            if(!RoomRegionEncounterPlanner.TryAllocate(h,terrain,spawner==null?0:spawner.spawnRules.Count,out failure))
            {result.Failure=failure;return result;}
            Phase("invariants");
            int budget=0,slotCount=0;
            foreach(var a in h.EncounterAllocations){budget+=a.DifficultyBudget;slotCount+=a.EncounterSlots.Count;}
            int expected=0;foreach(var a in slots)expected+=a.Count;
            if(budget!=graph.DifficultySpent||slotCount!=expected||
                h.Links.Exists(l=>!l.BidirectionalVerified||l.ReservedAirCells.Count==0))
            {result.Failure="budget or verification invariant";return result;}
            Phase("complete");
            return result;
        }
        finally
        {
            if(result.Stage!=null&&result.Stage!="complete")
                result.PhaseMs[result.Stage]=(Stopwatch.GetTimestamp()-start)*1000.0/Stopwatch.Frequency;
            ResetGraphPlacement();
            graphMotion=null;graphEntranceWitnesses=null;graphCollision=null;currentGraphReport=null;
        }
    }
}
#endif

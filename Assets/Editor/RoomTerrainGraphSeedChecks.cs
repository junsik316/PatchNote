using System;
using UnityEditor;
using UnityEngine;

// No external test packages required. Run from the Unity Editor menu.
public static class RoomTerrainGraphSeedChecks
{
    [MenuItem("PatchNote/Diagnostics/Run room graph seed checks")]
    public static void Run()
    {
        int cases = 0;
        foreach (RoomTopologyType topology in Enum.GetValues(typeof(RoomTopologyType)))
        for (int doors = 0; doors <= 7; doors++)
        {
            if (!RoomTerrainGraphGenerator.Supports(topology, doors)) continue;
            for (int seed = -32; seed < 32; seed++)
            {
                var context = new RoomGraphGenerationContext
                {
                    WorldSeed = seed, RoomId = 4, AutoChooseTopology = false,
                    Topology = topology, DoorCount = doors, TargetDifficulty = 1
                };
                var a = RoomTerrainGraphGenerator.Generate(context);
                var b = RoomTerrainGraphGenerator.Generate(a.Context);
                Require(JsonUtility.ToJson(a) == JsonUtility.ToJson(b), "replay mismatch");
                context.TargetDifficulty = 5;
                var hard = RoomTerrainGraphGenerator.Generate(context);
                Require(a.Context.TargetDifficulty == 1, "context mutated");
                Require(a.Topology == hard.Topology && a.EntryNodeId == hard.EntryNodeId &&
                    a.CenterNodeId == hard.CenterNodeId && a.Nodes.Count == hard.Nodes.Count &&
                    a.Edges.Count == hard.Edges.Count && a.Routes.Count == hard.Routes.Count,
                    "difficulty changed graph structure");
                for (int i = 0; i < a.Nodes.Count; i++)
                    Require(a.Nodes[i].Role == hard.Nodes[i].Role &&
                        a.Nodes[i].DoorIndex == hard.Nodes[i].DoorIndex &&
                        a.Nodes[i].TerrainSeed == hard.Nodes[i].TerrainSeed,
                        "difficulty changed node identity or seed");
                for (int i = 0; i < a.Edges.Count; i++)
                    Require(a.Edges[i].A == hard.Edges[i].A && a.Edges[i].B == hard.Edges[i].B &&
                        a.Edges[i].RouteSeed == hard.Edges[i].RouteSeed &&
                        a.Edges[i].RouteSeed == SeedUtility.Edge(a.Seed, a.Edges[i].B, a.Edges[i].A),
                        "edge identity or seed changed");
                context.DifficultyBudget = 0;
                var free = RoomTerrainGraphGenerator.Generate(context);
                Require(free.DifficultySpent == 0, "zero budget exceeded");
                context.DifficultyBudget = 3;
                var small = RoomTerrainGraphGenerator.Generate(context);
                context.DifficultyBudget = 12;
                var larger = RoomTerrainGraphGenerator.Generate(context);
                Require(small.DifficultySpent <= 3 && larger.DifficultySpent <= 12, "budget exceeded");
                for (int i = 0; i < small.Nodes.Count; i++)
                    Require(free.Nodes[i].Difficulty == 1 &&
                        small.Nodes[i].Difficulty <= larger.Nodes[i].Difficulty &&
                        small.Nodes[i].TerrainSeed == larger.Nodes[i].TerrainSeed, "budget monotonicity");
                context.MaxNodeDifficulty = 1;
                Require(RoomTerrainGraphGenerator.Generate(context).DifficultySpent == 0, "node cap violated");
                if (topology == RoomTopologyType.Convergence)
                {
                    Require(free.PreferredDifficultyShortfall == 2 &&
                        free.Nodes[free.CenterNodeId].Difficulty == 1, "hub budget shortfall");
                    Require(small.Nodes[small.CenterNodeId].Difficulty >= 3 &&
                        small.PreferredDifficultyShortfall == 0, "hub preferred floor not funded");
                }
                foreach (var n in larger.Nodes)
                {
                    var p = TerrainRoleProfile.Find(larger.Context.RoleProfiles, n.Role);
                    Require(n.Difficulty <= p.MaxDifficulty &&
                        p.TerrainWeights[(int)n.TerrainType] > 0, "role policy violated");
                }
                cases++;
            }
        }
        var auto = new RoomGraphGenerationContext
        {
            WorldSeed = int.MinValue, RoomId = 7, DoorCount = 4,
            TopologyWeights = new[] { 0, 0, 0, 0, 1 }
        };
        var chosen = RoomTerrainGraphGenerator.Generate(auto);
        auto.TopologyWeights[4] = 0;
        Require(chosen.Topology == RoomTopologyType.ChordedRing &&
            chosen.Context.TopologyWeights[4] == 1, "topology selection or snapshot mismatch");
        Require(JsonUtility.ToJson(chosen) ==
            JsonUtility.ToJson(RoomTerrainGraphGenerator.Generate(chosen.Context)), "auto replay mismatch");
        var legacy = RoomTerrainGraphGenerator.Generate(RoomTopologyType.Ring, 2, 3, -7);
        Require(legacy.Seed == -7 && JsonUtility.ToJson(legacy) ==
            JsonUtility.ToJson(RoomTerrainGraphGenerator.Generate(legacy.Context)), "explicit seed replay mismatch");
        Require(SeedUtility.Attempt(123, 0) == SeedUtility.Attempt(123, 0) &&
            SeedUtility.Attempt(123, 0) != SeedUtility.Attempt(123, 1), "attempt seed mismatch");
        var rng = new SeededRandom(0);
        Require(rng.NextUInt() == 0x92CA2F0Eu, "fixed PRNG reference vector changed");
        RunRoleChecks();
        RunSurfaceWidthChecks();
        RunRegionDemandChecks();
        RunSharedTerrainCandidateChecks();
        RunPhysicalTerrainChecks();
        RunCompoundTerrainChecks();
        RunRegionNetworkChecks();
        RunRegionAirspaceChecks();
        RunRegionEncounterChecks();
        RunWorldChecks();
        Debug.Log("[RoomGraphSeedChecks] Passed " + cases + " topology/door/seed cases plus replay checks.");
    }

    private static void RunRegionEncounterChecks()
    {
        var h=new RoomSpatialHierarchy();
        var terrain=new System.Collections.Generic.List<RoomMaker.Platform>();
        for(int i=0;i<2;i++)
        {
            var r=new RoomSpatialHierarchy.SpatialRegion{Id=i,Role=TerrainNodeRole.Normal,
                DifficultyBudget=i+2,SharedWindowFeasible=true,
                Demand=new RoomRegionDemand{MinimumLandingWidth=4,CombatSurfaceWidth=i==0?12:0,
                    ContinuousCombatWidth=i==0?12:0}};
            r.Cells.Add(new RectInt(0,0,20,12));r.PhysicalNodeIds.Add(0);
            h.Regions.Add(r);
        }
        h.Regions[0].EncounterSlots.AddRange(new[]{1,1});
        var shared=new RoomMaker.Platform(new Vector2Int(10,2),20,RoomMaker.Platform.PlatformType.Normal);
        shared.surfaceOffsets=new int[20];shared.terrainRegionIds.AddRange(new[]{0,1});
        shared.enemyRuleSlots.AddRange(new[]{1,1});
        shared.elements.Add(RoomMaker.Platform.PlatformElement.Enemy);terrain.Add(shared);
        var owner=new RoomSpatialHierarchy.PhysicalNode{Id=0,SavedPlatformIndex=0,CombatOwnerRegionId=0};
        owner.RegionIds.AddRange(new[]{0,1});h.PhysicalNodes.Add(owner);
        var extra=new RoomMaker.Platform(new Vector2Int(5,9),4,RoomMaker.Platform.PlatformType.Normal);
        extra.surfaceOffsets=new int[4];extra.terrainRegionIds.Add(0);terrain.Add(extra);
        var member=new RoomSpatialHierarchy.PhysicalNode{Id=1,SavedPlatformIndex=1};
        member.RegionIds.Add(0);h.PhysicalNodes.Add(member);h.Regions[0].PhysicalNodeIds.Add(1);
        var bridge=new RoomMaker.Platform(new Vector2Int(25,3),4,RoomMaker.Platform.PlatformType.Normal);
        bridge.surfaceOffsets=new int[4];terrain.Add(bridge);
        h.PhysicalNodes.Add(new RoomSpatialHierarchy.PhysicalNode{Id=2,SavedPlatformIndex=2,TransitionConnectionId=0});
        Require(RoomRegionEncounterPlanner.TryAllocate(h,terrain,2,out var failure),
            "region encounter allocation: "+failure);
        Require(h.EncounterAllocations.Count==2&&h.EncounterAllocations[0].DifficultyBudget==2&&
            h.EncounterAllocations[1].DifficultyBudget==3,"difficulty conserved across shared/split terrain");
        Require(h.EncounterAllocations[0].PhysicalNodeId==0&&h.EncounterAllocations[0].CombatSurface.width==20&&
            h.EncounterAllocations[0].EncounterSlots.Count==2&&h.EncounterAllocations[1].PhysicalNodeId==-1,
            "single combat owner, repeated rule slots preserved");
        Require(RoomRegionEncounterPlanner.TryAllocate(h,terrain,2,out failure)&&
            h.EncounterAllocations.Count==2,"encounter replay");
        extra.enemyRuleSlots.Add(1);
        Require(!RoomRegionEncounterPlanner.TryAllocate(h,terrain,2,out failure)&&
            h.EncounterAllocations.Count==2&&h.EncounterAllocations[0].EncounterSlots.Count==2,
            "unowned encounter rollback");
        extra.enemyRuleSlots.Clear();
        h.Regions[0].Demand.ContinuousCombatWidth=21;
        Require(!RoomRegionEncounterPlanner.TryAllocate(h,terrain,2,out failure)&&
            h.EncounterAllocations[0].CombatSurface.width==20,"insufficient combat surface rollback");
        h.Regions[0].Demand.ContinuousCombatWidth=12;
        bridge.enemyRuleSlots.Add(1);
        Require(!RoomRegionEncounterPlanner.TryAllocate(h,terrain,2,out failure),
            "transition must not receive encounters");
    }

    private static void RunRegionAirspaceChecks()
    {
        var go=new GameObject("RegionAirspaceSeedCheck");
        try
        {
            var maker=go.AddComponent<RoomMaker>();
            maker.BaseMoveSpeed=5f;maker.BaseRunMultiplier=2f;
            maker.BaseJumpImpulse=10f;maker.BaseGravity=9.81f;
            maker.BaseJumpCount=2;maker.PlayerWidth=1f;maker.PlayerHeight=1f;
            var h=new RoomSpatialHierarchy();
            var terrain=new System.Collections.Generic.List<RoomMaker.Platform>();
            for(int i=0;i<2;i++)
            {
                var p=new RoomMaker.Platform(new Vector2Int(-12+i*8,-5),6,
                    RoomMaker.Platform.PlatformType.Normal);
                p.surfaceOffsets=new int[6];terrain.Add(p);
                h.PhysicalNodes.Add(new RoomSpatialHierarchy.PhysicalNode{Id=i,SavedPlatformIndex=i});
            }
            h.Links.Add(new RoomSpatialHierarchy.PhysicalLink{A=0,B=1});
            var original=terrain[0].position;
            var oldSize=maker.Mapsize;
            Require(maker.TryReserveRegionAirspace(h,terrain,out var failure),
                "region airspace: "+failure);
            var link=h.Links[0];
            Require(link.BidirectionalVerified&&link.ReservedAirCells.Count>0,
                "airspace bidirectional reservation");
            Require(terrain[0].position==original&&maker.platforms.Count==0&&maker.Mapsize==oldSize,
                "airspace preview restores planning coordinates and room state");
            var cell=link.ReservedAirCells[0];
            var obstruction=new RoomMaker.Platform(cell,1,RoomMaker.Platform.PlatformType.Normal);
            Require(maker.BlocksRegionAirspace(h,obstruction),"reserved airspace intrusion");
            obstruction.position=new Vector2Int(10000,10000);
            Require(!maker.BlocksRegionAirspace(h,obstruction),"unrelated solid does not block airspace");
            int count=link.ReservedAirCells.Count;
            Require(maker.TryReserveRegionAirspace(h,terrain,out failure)&&
                link.ReservedAirCells.Count==count,"airspace replay");
            terrain[1].position=new Vector2Int(1000,-5);
            h.Links.Add(new RoomSpatialHierarchy.PhysicalLink{A=1,B=0});
            Require(!maker.TryReserveRegionAirspace(h,terrain,out failure)&&
                link.BidirectionalVerified&&link.ReservedAirCells.Count==count,
                "invalid preview leaves prior reservation unchanged");
            h.Links.RemoveAt(1);
            Require(!maker.TryReserveRegionAirspace(h,terrain,out failure)&&
                link.BidirectionalVerified&&link.ReservedAirCells.Count==count&&maker.platforms.Count==0,
                "unreachable preview is transactional");
        }
        finally{UnityEngine.Object.DestroyImmediate(go);}
    }

    private static void RunRegionNetworkChecks()
    {
        // Shared landing, direct jump, and one transition bridge.
        foreach(int gap in new[]{0,8,20})
        {
            var h=new RoomSpatialHierarchy();
            var terrain=new System.Collections.Generic.List<RoomMaker.Platform>();
            var route=new RoomSpatialHierarchy.SpatialRoute{Id=0,Kind=TerrainRouteKind.Main};
            h.Routes.Add(route);
            for(int i=0;i<2;i++)
            {
                int id=gap==0?0:i;
                var r=new RoomSpatialHierarchy.SpatialRegion{Id=i,Role=TerrainNodeRole.Normal,
                    SharedWindowFeasible=true,Demand=new RoomRegionDemand{MinimumLandingWidth=4}};
                var cell=new RectInt(i*gap,0,12,16);
                r.Cells.Add(cell);r.PhysicalNodeIds.Add(id);r.RouteIds.Add(0);h.Regions.Add(r);
                var port=new RoomSpatialHierarchy.RegionPort{TargetRegionId=1-i,ConnectionId=0,
                    Kind=gap==0?RoomSpatialHierarchy.PortKind.SharedLanding:RoomSpatialHierarchy.PortKind.SeparateLanding};
                port.PhysicalNodeIds.Add(id);r.Ports.Add(port);
                route.RegionIds.Add(i);
                route.SpaceSamples.Add(new RoomSpatialHierarchy.RouteSpaceSample{RegionId=i,Window=cell});
                if(i==0||gap!=0)
                {
                    var p=new RoomMaker.Platform(new Vector2Int(4+i*gap,4),4,RoomMaker.Platform.PlatformType.Normal);
                    p.surfaceOffsets=new int[4];terrain.Add(p);
                    h.PhysicalNodes.Add(new RoomSpatialHierarchy.PhysicalNode{Id=id,SavedPlatformIndex=id});
                }
                terrain[id].terrainRegionIds.Add(i);h.PhysicalNodes[id].RegionIds.Add(i);
            }
            h.EntryPhysicalId=0;
            int original=terrain.Count;
            if(gap==8)
            {
                int calls=0;
                Require(!RoomRegionNetworkBuilder.TryConnect(h,terrain,123,3,8,dy=>10f,0,
                    out var rejected,(geometry,edges)=>{calls++;return false;})&&calls>0&&
                    terrain.Count==original&&h.Links.Count==0&&route.PhysicalPath.Count==0,
                    "exact network rejection must be transactional");
            }
            if(gap==20)
                Require(!RoomRegionNetworkBuilder.TryConnect(h,terrain,123,3,8,dy=>10f,0,out var blocked)&&
                    terrain.Count==original&&h.PhysicalNodes.Count==original&&
                    route.PhysicalPath.Count==0&&h.Links.Count==0,"network failure rollback");
            Require(RoomRegionNetworkBuilder.TryConnect(h,terrain,123,3,8,dy=>10f,4,out var failure),
                "network connect: "+failure);
            int expected=gap==0?1:gap==8?2:3;
            Require(terrain.Count==expected&&h.PhysicalNodes.Count==expected&&
                h.Links.Count==expected-1&&route.PhysicalPath.Count==expected,
                "network physical count");
            Require(route.PhysicalPath[0]==0&&route.PhysicalPath[expected-1]==(gap==0?0:1),
                "network route endpoints");
            foreach(var link in h.Links)Require(!link.BidirectionalVerified,"network coarse verification");
            if(gap==20)Require(h.PhysicalNodes[2].TransitionConnectionId==0&&
                h.PhysicalNodes[2].RegionIds.Count==0&&terrain[2].enemyRuleSlots.Count==0,
                "transition ownership");
        }
    }

    private static void RunCompoundTerrainChecks()
    {
        foreach(int gap in new[]{8,20})
        {
            var h=new RoomSpatialHierarchy();
            var r=new RoomSpatialHierarchy.SpatialRegion{Id=0,Role=TerrainNodeRole.Hub,
                SharedWindowFeasible=true,Demand=new RoomRegionDemand{MinimumLandingWidth=4}};
            r.Cells.Add(new RectInt(0,0,40,16));h.Regions.Add(r);
            var terrain=new System.Collections.Generic.List<RoomMaker.Platform>();
            for(int i=0;i<2;i++)
            {
                var p=new RoomMaker.Platform(new Vector2Int(4+i*gap,4),4,
                    RoomMaker.Platform.PlatformType.Normal);
                p.surfaceOffsets=new int[4];p.terrainRegionIds.Add(0);terrain.Add(p);
                var node=new RoomSpatialHierarchy.PhysicalNode{Id=i,SavedPlatformIndex=i};
                node.RegionIds.Add(0);h.PhysicalNodes.Add(node);r.PhysicalNodeIds.Add(i);
            }
            h.EntryPhysicalId=0;
            if(gap==8)
            {
                int calls=0;
                Require(!RoomRegionCompoundBuilder.TryConnect(h,terrain,123,3,8,dy=>10f,0,
                    out var rejected,(geometry,edges)=>{calls++;return false;})&&calls>0&&
                    terrain.Count==2&&h.Links.Count==0&&r.PhysicalNodeIds.Count==2,
                    "exact compound rejection must be transactional");
            }
            if(gap==20)
                Require(!RoomRegionCompoundBuilder.TryConnect(h,terrain,123,3,8,dy=>10f,0,out var blocked)
                    &&terrain.Count==2&&h.PhysicalNodes.Count==2&&h.Links.Count==0&&
                    r.PhysicalNodeIds.Count==2,"compound failure must be transactional");
            Require(RoomRegionCompoundBuilder.TryConnect(h,terrain,123,3,8,dy=>10f,4,out var failure),
                "compound connection: "+failure);
            int expected=gap==8?2:3;
            Require(terrain.Count==expected&&h.PhysicalNodes.Count==expected&&
                r.PhysicalNodeIds.Count==expected&&h.Links.Count==expected-1,
                "compound bridge count");
            foreach(var link in h.Links)
                Require(!link.BidirectionalVerified,"coarse link must not claim exact verification");
            if(gap==20)Require(terrain[2].enemyRuleSlots.Count==0&&
                terrain[2].terrainRegionIds.Count==1&&terrain[2].terrainRegionIds[0]==0,
                "bridge region membership");
        }
    }

    private static void RunPhysicalTerrainChecks()
    {
        var hierarchy=new RoomSpatialHierarchy();
        for(int i=0;i<2;i++)
        {
            var r=new RoomSpatialHierarchy.SpatialRegion{Id=i,Role=TerrainNodeRole.Normal,
                SharedWindowFeasible=true,Demand=new RoomRegionDemand
                {MinimumWidth=6,MinimumLandingWidth=4,PortLandingWidth=6}};
            r.Cells.Add(new RectInt(i*4,0,16,12));
            r.Ports.Add(new RoomSpatialHierarchy.RegionPort{TargetRegionId=1-i});
            hierarchy.Regions.Add(r);
        }
        RoomRegionPortPlanner.Allocate(hierarchy,3);
        RoomSharedTerrainPlanner.Analyze(hierarchy,3);
        Require(RoomRegionTerrainBuilder.TryBuild(hierarchy,0,123,3,out var terrain,out var failure),
            "shared physical build: "+failure);
        Require(terrain.Count==1&&hierarchy.PhysicalNodes.Count==1&&
            hierarchy.PhysicalNodes[0].RegionIds.Count==2&&terrain[0].graphNodeId==-1&&
            hierarchy.EntryPhysicalId==0&&hierarchy.Links.Count==0,"shared physical identity");
        foreach(var r in hierarchy.Regions)
            Require(r.PhysicalNodeIds.Count==1&&r.Ports[0].PhysicalNodeIds.Count==1,
                "shared physical membership");
        // Regression: the shared surface must use the allocated port height,
        // not the bottom of the larger common window.
        foreach(var r in hierarchy.Regions)
        {
            var w=r.Ports[0].LandingArea;
            Require(terrain[0].position.y>=w.yMin&&terrain[0].position.y<w.yMax,
                "shared surface must land within both reciprocal ports");
        }
        var spaced=new RoomSpatialHierarchy();
        for(int i=0;i<2;i++)
        {
            var r=new RoomSpatialHierarchy.SpatialRegion{Id=i,Role=TerrainNodeRole.Normal,
                SharedWindowFeasible=true,Demand=new RoomRegionDemand
                {MinimumLandingWidth=6,PortLandingWidth=6}};
            r.Cells.Add(new RectInt(i*24,0,18,8));spaced.Regions.Add(r);
        }
        Require(RoomRegionTerrainBuilder.TryBuild(spaced,0,123,3,out var separated,out failure)
            &&separated.Count==2,"spaced physical build: "+failure);
        Require(separated[1].Bounds.xMin==36,"prefer farthest valid edge placement");
        // Route-first realization must consult the exact witness before
        // committing landings and preserve deterministic physical membership.
        var paired=new RoomSpatialHierarchy();
        var route=new RoomSpatialHierarchy.SpatialRoute{Id=0,Kind=TerrainRouteKind.Main};
        paired.Routes.Add(route);
        for(int i=0;i<2;i++)
        {
            var r=new RoomSpatialHierarchy.SpatialRegion{Id=i,Role=TerrainNodeRole.Normal,
                SharedWindowFeasible=true,Demand=new RoomRegionDemand
                {MinimumLandingWidth=4,PortLandingWidth=4}};
            r.Cells.Add(new RectInt(i*18,0,12,12));
            r.Ports.Add(new RoomSpatialHierarchy.RegionPort{TargetRegionId=1-i,
                ConnectionId=0,Kind=RoomSpatialHierarchy.PortKind.SeparateLanding,
                LandingArea=new RectInt(i==0?8:18,2,4,4)});
            paired.Regions.Add(r);route.RegionIds.Add(i);r.RouteIds.Add(0);
        }
        int exactCalls=0;
        Require(RoomRegionTerrainBuilder.TryBuild(paired,0,123,3,out var pairTerrain,out failure,
            8,dy=>12f,(geometry,edges)=>
            {
                exactCalls++;
                return geometry.Count==2&&edges.Count==1&&edges[0].A!=edges[0].B;
            })&&exactCalls>0&&pairTerrain.Count==2&&paired.Links.Count==0,
            "route-first exact witness and independent physical identities");
        foreach(var r in paired.Regions)
            Require(r.Ports[0].PhysicalNodeIds.Count==1,"route-first reciprocal landing coverage");
        var isolated=new RoomSpatialHierarchy();
        var region=new RoomSpatialHierarchy.SpatialRegion{Id=0,Role=TerrainNodeRole.Start,
            SharedWindowFeasible=true,Demand=new RoomRegionDemand
            {MinimumWidth=10,MinimumLandingWidth=4,PortLandingWidth=6}};
        region.Cells.Add(new RectInt(0,0,18,8));isolated.Regions.Add(region);
        Require(RoomRegionTerrainBuilder.TryBuild(isolated,0,123,3,out var single,out failure)&&
            single.Count==1&&single[0].width>=10,"isolated physical entry");
        var bad=new RoomSpatialHierarchy();
        var invalid=new RoomSpatialHierarchy.SpatialRegion{Id=0,Role=TerrainNodeRole.Normal,
            SharedWindowFeasible=true,Demand=new RoomRegionDemand
            {MinimumLandingWidth=6,PortLandingWidth=6}};
        invalid.Cells.Add(new RectInt(0,0,2,2));bad.Regions.Add(invalid);
        Require(!RoomRegionTerrainBuilder.TryBuild(bad,0,123,3,out var rejected,out failure)&&
            rejected.Count==0&&bad.PhysicalNodes.Count==0&&bad.EntryPhysicalId==-1,
            "failed realization must be transactional");
    }

    private static void RunSharedTerrainCandidateChecks()
    {
        var hierarchy=new RoomSpatialHierarchy();
        for(int i=0;i<2;i++)
        {
            var r=new RoomSpatialHierarchy.SpatialRegion{Id=i,Role=TerrainNodeRole.Normal,
                SharedWindowFeasible=true,Demand=new RoomRegionDemand
                {MinimumLandingWidth=4,PortLandingWidth=6,ContinuousCombatWidth=0}};
            r.Cells.Add(new RectInt(i*4,0,16,12));
            r.Ports.Add(new RoomSpatialHierarchy.RegionPort{TargetRegionId=1-i});
            hierarchy.Regions.Add(r);
        }
        RoomRegionPortPlanner.Allocate(hierarchy,3);
        RoomSharedTerrainPlanner.Analyze(hierarchy,3);
        Require(hierarchy.SharedTerrainCandidates.Count==1&&
            hierarchy.SharedTerrainCandidates[0].Kind==RoomSpatialHierarchy.SharedTerrainKind.CommonSurface,
            "common surface candidate");
        hierarchy.Regions[1].Cells[0]=new RectInt(13,0,16,12);
        RoomRegionPortPlanner.Allocate(hierarchy,3);
        RoomSharedTerrainPlanner.Analyze(hierarchy,3);
        Require(hierarchy.SharedTerrainCandidates.Count==1&&
            hierarchy.SharedTerrainCandidates[0].Kind==RoomSpatialHierarchy.SharedTerrainKind.SpanningSurface,
            "spanning surface candidate");
        hierarchy.Regions[1].Cells[0]=new RectInt(13,10,16,12);
        RoomRegionPortPlanner.Allocate(hierarchy,3);
        RoomSharedTerrainPlanner.Analyze(hierarchy,3);
        Require(hierarchy.SharedTerrainCandidates.Count==1&&
            hierarchy.SharedTerrainCandidates[0].Kind==RoomSpatialHierarchy.SharedTerrainKind.Compound,
            "compound candidate");
        hierarchy.Regions[0].EncounterSlots.Add(0);
        hierarchy.Regions[1].EncounterSlots.Add(1);
        RoomSharedTerrainPlanner.Analyze(hierarchy,3);
        Require(hierarchy.SharedTerrainCandidates.Count==0,"independent combat ownership");
        hierarchy.Regions[0].EncounterSlots.Clear();
        hierarchy.Regions[1].EncounterSlots.Clear();
        hierarchy.Regions[1].Role=TerrainNodeRole.Door;
        RoomSharedTerrainPlanner.Analyze(hierarchy,3);
        Require(hierarchy.SharedTerrainCandidates.Count==0,"terminal sharing forbidden");
    }

    private static void RunRegionDemandChecks()
    {
        foreach(RoomTopologyType topology in Enum.GetValues(typeof(RoomTopologyType)))
        for(int doors=0;doors<=7;doors++)
        {
            if(!RoomTerrainGraphGenerator.Supports(topology,doors))continue;
            var graph=RoomTerrainGraphGenerator.Generate(topology,doors,3,123);
            var slots=new System.Collections.Generic.List<int>[graph.Nodes.Count];
            var widths=new int[slots.Length];
            foreach(var n in graph.Nodes)
            {
                slots[n.Id]=new System.Collections.Generic.List<int>();
                if(n.Role!=TerrainNodeRole.Door&&n.Role!=TerrainNodeRole.Start)
                {slots[n.Id].Add(0);widths[n.Id]=16;}
            }
            var hierarchy=RoomSpatialHierarchy.FromLogicalGraph(graph,slots);
            RoomRegionDemandPlanner.Calculate(hierarchy,widths,4,8,12f,3,8,10,6,6);
            int budget=0,ports=0;
            foreach(var region in hierarchy.Regions)
            {
                var d=region.Demand;
                budget+=region.DifficultyBudget;ports+=d.PortCount;
                Require(d.MinimumWidth>=4&&d.MinimumHeight>=5&&
                    d.PreferredWidth>=d.MinimumWidth&&d.PreferredHeight>=d.MinimumHeight,
                    "region demand bounds");
                Require(d.PortCount==region.Ports.Count&&d.MinimumWidth>=d.ContinuousCombatWidth,
                    "region demand capacity");
                Require(!region.IsCombat||d.CombatSurfaceWidth>=16,"region combat demand");
            }
            Require(budget==graph.DifficultySpent&&ports==2*graph.Edges.Count,
                "region logical accounting");
            Require(hierarchy.PhysicalNodes.Count==0&&hierarchy.Links.Count==0,
                "region demand created physical graph");
            string first=JsonUtility.ToJson(hierarchy);
            RoomRegionDemandPlanner.Calculate(hierarchy,widths,4,8,12f,3,8,10,6,6);
            Require(first==JsonUtility.ToJson(hierarchy),"region demand replay");
            RoomRouteSpacePlanner.Plan(graph,hierarchy,12f,8);
            foreach(var route in hierarchy.Routes)
            {
                Require(route.SpaceSamples.Count==route.RegionIds.Count&&
                    route.CorridorCells.Count==2*route.RegionIds.Count-1&&
                    route.PreferredLength>0,"route spatial coverage");
                for(int i=0;i<route.SpaceSamples.Count;i++)
                {
                    var sample=route.SpaceSamples[i];
                    var demand=hierarchy.Regions[sample.RegionId].Demand;
                    Require(sample.RegionId==route.RegionIds[i]&&
                        sample.Window.width>=demand.MinimumWidth&&
                        sample.Window.height>=demand.MinimumHeight,
                        "route sample demand or order");
                }
            }
            if(doors==0)Require(hierarchy.Regions[0].Cells.Count==1,"isolated entry region");
            if((topology==RoomTopologyType.Ring||topology==RoomTopologyType.ChordedRing)&&doors==2)
            {
                var a=hierarchy.Routes[0];var b=hierarchy.Routes[1];
                Vector2 direction=a.SpaceSamples[a.SpaceSamples.Count-1].Center-a.SpaceSamples[0].Center;
                Vector2 origin=a.SpaceSamples[0].Center;
                Vector2 av=a.SpaceSamples[1].Center-origin,bv=b.SpaceSamples[1].Center-origin;
                Require((direction.x*av.y-direction.y*av.x)*(direction.x*bv.y-direction.y*bv.x)<0,
                    "two-door ring corridors must occupy opposite sides");
            }
            Require(hierarchy.PhysicalNodes.Count==0&&hierarchy.Links.Count==0,
                "route planning created physical nodes");
            first=JsonUtility.ToJson(hierarchy);
            RoomRouteSpacePlanner.Plan(graph,hierarchy,12f,8);
            Require(first==JsonUtility.ToJson(hierarchy),"route space replay");
            RoomRouteSpacePlanner.Plan(graph,hierarchy,12f,8,1);
            RoomRouteSpacePlanner.Plan(graph,hierarchy,12f,8);
            Require(first==JsonUtility.ToJson(hierarchy),"route variant contaminated replay");
            RoomRegionOverlapPlanner.PlanBest(graph,hierarchy,12f,8);
            Require(hierarchy.SelectedLayoutVariant>=0&&hierarchy.SelectedLayoutVariant<6,
                "invalid selected route variant");
            Require(hierarchy.MissingSharedRegions==0,"required region windows not resolved");
            int shared=0,expectedShared=0,unrelatedArea=0;
            foreach(var region in hierarchy.Regions)
            {
                Require(region.SharedWindowFeasible&&region.Cells.Count==1,
                    "region space not resolved");
                Require(region.Cells[0].width>=region.Demand.MinimumWidth&&
                    region.Cells[0].height>=region.Demand.MinimumHeight,"resolved region too small");
                if(region.RouteIds.Count>1)expectedShared++;
            }
            foreach(var overlap in hierarchy.Overlaps)
            {
                Require(overlap.Cells.width>0&&overlap.Cells.height>0,"empty overlap");
                var aRegion=hierarchy.Regions[overlap.RegionA];
                var bRegion=hierarchy.Regions[overlap.RegionB];
                bool adjacent=aRegion.Ports.Exists(p=>p.TargetRegionId==bRegion.Id);
                if(overlap.Kind==RoomSpatialHierarchy.OverlapKind.SharedRegion)
                {Require(aRegion==bRegion&&aRegion.RouteIds.Count>1,"invalid shared region");shared++;}
                else
                {
                    Require(aRegion!=bRegion&&adjacent==
                        (overlap.Kind==RoomSpatialHierarchy.OverlapKind.AdjacentRegions),
                        "overlap changed topology");
                    if(!adjacent)unrelatedArea+=overlap.Cells.width*overlap.Cells.height;
                }
            }
            Require(shared==expectedShared&&unrelatedArea==hierarchy.UnrelatedOverlapArea,
                "overlap accounting");
            Require(hierarchy.PhysicalNodes.Count==0&&hierarchy.Links.Count==0,
                "overlap planning created physical graph");
            string resolved=JsonUtility.ToJson(hierarchy);
            RoomRegionOverlapPlanner.PlanBest(graph,hierarchy,12f,8);
            Require(resolved==JsonUtility.ToJson(hierarchy),"overlap selection replay");
            RoomRegionPortPlanner.Allocate(hierarchy,3);
            Require(hierarchy.SharedPortPairs+hierarchy.SeparatePortPairs+
                hierarchy.UnresolvedPortPairs==graph.Edges.Count,"port pair accounting");
            Require(hierarchy.UnresolvedPortPairs==0,"missing landing window");
            var connectionIds=new System.Collections.Generic.HashSet<int>();
            foreach(var region in hierarchy.Regions)
            foreach(var port in region.Ports)
            {
                var other=hierarchy.Regions[port.TargetRegionId];
                var reverse=other.Ports.Find(p=>p.TargetRegionId==region.Id);
                Require(reverse!=null&&reverse.ConnectionId==port.ConnectionId&&
                    reverse.Kind==port.Kind&&port.ConnectionId>=0,"reciprocal port mismatch");
                Require((port.ApproachDirection+reverse.ApproachDirection).sqrMagnitude<.0001f&&
                    Mathf.Abs(port.ApproachDirection.sqrMagnitude-1f)<.0001f,"port approach mismatch");
                Require(port.LandingArea.width>=region.Demand.PortLandingWidth&&
                    port.LandingArea.height>=4&&region.Cells.Exists(c=>
                        RoomRegionOverlapPlanner.Intersect(c,port.LandingArea).Equals(port.LandingArea)),
                    "port window capacity or containment");
                if(port.Kind==RoomSpatialHierarchy.PortKind.SharedLanding)
                    Require(port.LandingArea.Equals(reverse.LandingArea)&&
                        region.Role!=TerrainNodeRole.Door&&region.Role!=TerrainNodeRole.Start&&
                        other.Role!=TerrainNodeRole.Door&&other.Role!=TerrainNodeRole.Start,
                        "invalid shared port");
                if(region.Id<other.Id)Require(connectionIds.Add(port.ConnectionId),"duplicate connection id");
            }
            Require(connectionIds.Count==graph.Edges.Count,"connection count");
            Require(hierarchy.PhysicalNodes.Count==0&&hierarchy.Links.Count==0,
                "port planning created physical nodes");
            string allocated=JsonUtility.ToJson(hierarchy);
            RoomRegionPortPlanner.Allocate(hierarchy,3);
            Require(allocated==JsonUtility.ToJson(hierarchy),"port allocation replay");
            RoomRegionOverlapPlanner.PlanBest(graph,hierarchy,12f,8);
            RoomRegionPortPlanner.Allocate(hierarchy,3);
            Require(allocated==JsonUtility.ToJson(hierarchy),"port allocation upstream replay");
            RoomSharedTerrainPlanner.Analyze(hierarchy,3);
            foreach(var candidate in hierarchy.SharedTerrainCandidates)
            {
                var aRegion=hierarchy.Regions[candidate.RegionA];
                var bRegion=hierarchy.Regions[candidate.RegionB];
                Require(aRegion.Ports.Exists(p=>p.TargetRegionId==bRegion.Id&&
                    p.ConnectionId==candidate.ConnectionId),"candidate must preserve logical adjacency");
                Require(!(aRegion.IsCombat&&bRegion.IsCombat)&&
                    candidate.OverlapRatio>0f&&candidate.OverlapRatio<=1f,
                    "candidate ownership or overlap");
            }
            string candidates=JsonUtility.ToJson(hierarchy);
            RoomSharedTerrainPlanner.Analyze(hierarchy,3);
            Require(candidates==JsonUtility.ToJson(hierarchy),"shared terrain replay");
            RoomRegionPortPlanner.Allocate(hierarchy,3);
            Require(hierarchy.SharedTerrainCandidates.Count==0,"stale terrain candidates");
            Require(hierarchy.PhysicalNodes.Count==0&&hierarchy.Links.Count==0,
                "candidate planning created physical nodes");
        }
    }

    private static void RunSurfaceWidthChecks()
    {
        var hub=new TerrainGraphNode{Id=0,Role=TerrainNodeRole.Hub,
            Difficulty=5,TerrainType=PlannedTerrainType.Hill,TerrainSeed=123};
        int charge=RoomTerrainGeometry.EncounterWidth(new[]{EnemyArchetype.Charger},1,.35f);
        int chase=RoomTerrainGeometry.EncounterWidth(new[]{EnemyArchetype.Chaser},1,.35f);
        Require(charge>chase && charge>=16,"charger width");
        for(int degree=2;degree<=9;degree++)
        {
            var p=RoomTerrainGeometry.Generate(hub,0,5,9,8,10,4,8,charge,
                .7f,.37f,2,degree,6,6);
            var q=RoomTerrainGeometry.Generate(hub,0,5,9,8,10,4,8,charge,
                .7f,.37f,2,degree,6,6);
            Require(p.surfaceOffsets.Length==p.width&&p.bottomTrim.Length==p.width,
                "width profile mismatch");
            Require(p.width==q.width&&string.Join(",",p.surfaceOffsets)==string.Join(",",q.surfaceOffsets),
                "width replay mismatch");
            Require(RoomTerrainGeometry.EncounterSurface(p).Width>=Math.Max(charge,24),
                "hub arena capacity");
            if(degree>=3)Require(p.width>=degree*6+6,"hub connection capacity");
            foreach(var s in RoomTerrainGeometry.Surfaces(p))
                Require(s.Width>=4,"landing width");
        }
        var door=new TerrainGraphNode{Role=TerrainNodeRole.Door,Difficulty=1,
            TerrainType=PlannedTerrainType.Flat,TerrainSeed=321};
        var ordinary=RoomTerrainGeometry.Generate(door,0,5,9,8,10,4,8,0,0f,.37f,2,2,6,6);
        var central=RoomTerrainGeometry.Generate(door,0,5,9,8,10,4,8,0,0f,.37f,2,5,6,6);
        Require(ordinary.width==8&&central.width>=36,"central door capacity");
    }

    private static void RunRoleChecks()
    {
        int flatHubs = 0;
        for (int seed = 0; seed < 512; seed++)
        {
            var context = new RoomGraphGenerationContext
            {
                WorldSeed = seed, DoorCount = 4, AutoChooseTopology = false,
                Topology = RoomTopologyType.Convergence, TargetDifficulty = 3, DifficultyBudget = 12
            };
            var graph = RoomTerrainGraphGenerator.Generate(context);
            var hub = graph.Nodes[graph.CenterNodeId];
            Require(hub.Difficulty >= 3 && hub.Difficulty <= 5, "hub difficulty range");
            if (hub.TerrainType == PlannedTerrainType.Flat) flatHubs++;
        }
        Require(flatHubs >= 256 && flatHubs <= 448, "hub flat preference distribution");
        var custom = new RoomGraphGenerationContext
        {
            DoorCount = 4, AutoChooseTopology = false,
            Topology = RoomTopologyType.Convergence, DifficultyBudget = 12
        };
        var profile = TerrainRoleProfile.Find(custom.RoleProfiles, TerrainNodeRole.Hub);
        profile.TerrainWeights = new[] { 0, 0, 0, 100, 0 };
        profile.PreferredMinDifficulty = profile.MaxDifficulty = 4;
        var fixedHub = RoomTerrainGraphGenerator.Generate(custom);
        Require(fixedHub.Nodes[fixedHub.CenterNodeId].TerrainType == PlannedTerrainType.Valley &&
            fixedHub.Nodes[fixedHub.CenterNodeId].Difficulty == 4, "custom hub profile");
        profile.TerrainWeights[3] = 0;
        Require(TerrainRoleProfile.Find(fixedHub.Context.RoleProfiles, TerrainNodeRole.Hub)
            .TerrainWeights[3] == 100, "role profile snapshot mutated");
        Require(JsonUtility.ToJson(fixedHub) == JsonUtility.ToJson(
            RoomTerrainGraphGenerator.Generate(fixedHub.Context)), "role profile replay");
        var ring = RoomTerrainGraphGenerator.Generate(RoomTopologyType.ChordedRing, 4, 3, 12);
        Require(ring.Nodes.Exists(n => n.Role == TerrainNodeRole.Ring) &&
            ring.Nodes.Exists(n => n.Role == TerrainNodeRole.Shortcut), "ring role assignment");
    }

    private static void RunWorldChecks()
    {
        var go = new GameObject("Temporary world graph test");
        try
        {
            var map = go.AddComponent<MapTree>();
            for (int seed = -16; seed < 16; seed++)
            for (int stage = 1; stage <= 3; stage++)
            {
                var context = map.CaptureGenerationContext(seed, stage);
                map.GenerateMap(context);
                string first = WorldSignature(map);
                var graphs = new string[map.GetRooms().Count];
                for (int i = graphs.Length - 1; i >= 0; i--)
                {
                    var n = map.GetRooms()[i];
                    if (n.type == MapTree.NodeType.boss) continue;
                    var input = map.CreateRoomGraphContext(n);
                    Require(input.ResolveRoomSeed() == n.roomSeed &&
                        input.DifficultyBudget == n.terrainDifficultyBudget, "world-room context mismatch");
                    graphs[i] = JsonUtility.ToJson(RoomTerrainGraphGenerator.Generate(input));
                }
                map.GenerateMap(context);
                Require(first == WorldSignature(map), "world graph replay mismatch");
                for (int i = 0; i < graphs.Length; i++)
                {
                    var n = map.GetRooms()[i];
                    if (n.type == MapTree.NodeType.boss) continue;
                    Require(graphs[i] == JsonUtility.ToJson(RoomTerrainGraphGenerator.Generate(
                        map.CreateRoomGraphContext(n))), "room visitation order changed graph");
                }
            }
        }
        finally { UnityEngine.Object.DestroyImmediate(go); }
    }

    private static string WorldSignature(MapTree map)
    {
        var s = new System.Text.StringBuilder(JsonUtility.ToJson(map.LastGenerationContext));
        foreach (var n in map.GetRooms())
        {
            s.Append('|').Append(n.roomId).Append(':').Append(n.roomSeed)
                .Append(':').Append(n.type).Append(':').Append(n.isMainRoute)
                .Append(':').Append(n.branchLength).Append(':').Append(n.mainRouteLength)
                .Append(':').Append(n.targetDifficulty).Append(':').Append(n.terrainDifficultyBudget);
            foreach (var next in n.connections) s.Append(',').Append(next.roomId);
        }
        return s.ToString();
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException("[RoomGraphSeedChecks] " + message);
    }
}

using System;
using System.Collections.Generic;
using System.Linq;

// Room-local landing surfaces. Door indices match MapTree.Node.connections.
public sealed class RoomV13PlayPlan
{
    public readonly V13Box[] Doors;
    public readonly List<V13Box> Enemies=new List<V13Box>();

    public RoomV13PlayPlan(RoomV12Graph graph,RoomV13TerrainRoute route)
    {
        Doors=new V13Box[graph.DoorCount];
        var candidates=new List<(int rank,double share,V13Box pad)>();
        foreach(var placed in route.Areas)
        {
            var area=placed.Area;
            var node=graph.Nodes[area.NodeId];
            if(node.Type==RoomV12NodeType.Door)
                Doors[node.DoorIndex]=placed.World(area.Platforms[0].Pad(0));

            // Spread the first wave across combat areas before reusing an area.
            // Keep terminal side platforms as a reserve for small rooms.
            int rank=placed.Terminal ? int.MaxValue/2 : 0;
            foreach(var p in area.Platforms.OrderByDescending(p=>p.CombatShare))
            {
                if(p.Kind!=V13PlatformKind.Center && p.Kind!=V13PlatformKind.Growth) continue;
                if(p==area.Platforms[0] && (placed.Terminal || area.NodeId==graph.EntryId)) continue;
                candidates.Add((rank++,p.CombatShare,placed.World(p.Pad(0))));
            }
        }
        foreach(var c in candidates.OrderBy(c=>c.rank).ThenByDescending(c=>c.share))
            Enemies.Add(c.pad);
    }

    // Shared with the editor so identical seeds use the same budgets and routes.
    public static RoomV13RoomBudgetPolicy Policy(double c,double m,double density)=>new RoomV13RoomBudgetPolicy{
        Distribution=new RoomV13BudgetProfile{
            CombatConcentration=2,MovementSuppression=2,HubDegreeThreshold=3,
            CombatReference=100,MovementReference=100,HubMovementLimit=5,
            RestCombatLimit=5,RestMovementLimit=5,CombinedDifficultyLimit=1},
        CombatPerArea=c,MovementPerArea=m,CombatExponent=1,MovementExponent=1,ReferenceAreaCount=10,
        CenterDensity=density,CenterWeight=4,StructuralWeight=1,
        NormalCombatMaxFactor=1.5,CenterCombatMaxFactor=4,RestCombatMaxFactor=.3,SpecialCombatMaxFactor=8,
        NormalMovementFactor=1,CenterMovementFactor=.2,RestMovementFactor=.1,SpecialMovementFactor=.5,
        CenterCountTolerance=1,MaxAttempts=8,PreferRest=true,RequireRest=false,RequireSeparatedCenters=true};

    public static RoomV13CompositionPolicy CompositionPolicy(int fixture)
    {
        return new RoomV13CompositionPolicy{
            MinBonus=fixture==2?2:fixture==3?1:0,
            MaxBonus=fixture==2?4:fixture==3?2:0,
            MaxBaseExtra=fixture==4?2:12,MaxAreas=24,
            DiffuseWeight=fixture==2 ? .4:1,
            SeparatedWeight=fixture==2?1.5:1,
            MixedWeight=fixture==2?1.5:1,
            EliteException=new RoomV13BudgetException{CombinedDifficultyLimit=1.5,HubMovementLimit=50}};
    }

    public static RoomV12RouteLengthPolicy RoutePolicy(int fixture)
    {
        double[] main={2,2,2.8,2,1},radial={1.6,2,2.6,2.4,1},
            branch={1.6,2,2.6,2.4,1},connector={2,2,3,2,1},cycle={2,2,2.8,2,1};
        // Start matches Common so start suppression can be compared directly.
        if(fixture==0)fixture=1;
        return new RoomV12RouteLengthPolicy{Main=main[fixture],Radial=radial[fixture],Branch=branch[fixture],
            Connector=connector[fixture],Cycle=cycle[fixture],ChordProduct=12,MaxAreas=24,RequireArea=fixture==3};
    }

    public static RoomV13CompositionResult Compose(RoomTopologyType topology,int doors,int seed,
        MapTree.NodeType type,bool start)
    {
        var budgets=new RoomV13RoomBudgetPolicies{Start=Policy(10,8,.2),Common=Policy(10,8,.2),
            Hard=Policy(16,10,.25),Elite=Policy(24,12,.3),Reward=Policy(2,6,0)};
        int f=start ? 0 : type==MapTree.NodeType.hard ? 2 : type==MapTree.NodeType.elite ? 3 :
            type==MapTree.NodeType.reward ? 4 : 1;
        var composition=CompositionPolicy(f);
        composition.Routes=RoutePolicy(f);
        return RoomV13CompositionPlanner.GenerateRoutes(topology,doors,seed,type,start,budgets,composition);
    }

}

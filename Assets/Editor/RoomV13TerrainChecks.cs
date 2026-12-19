using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using static RoomV13GameplayPlanChecks;

public static class RoomV13TerrainChecks
{
    internal static RoomV13CompositionResult Compose(RoomTopologyType topology,int doors,int seed,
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

    internal static List<int> Path(RoomV12Route route,int seam)
    {
        var result=new List<int>();
        for(int i=0;i<route.NodeIds.Count;i++)
            result.Add(route.NodeIds[(i+seam)%route.NodeIds.Count]);
        return result;
    }

    static void Require(bool condition,string message)
    {
        if(!condition) throw new InvalidOperationException(message);
    }

    static void Near(double actual,double expected,string message)
        => Require(Math.Abs(actual-expected)<1e-7,message+" "+actual+" != "+expected);

    static void Boundaries()
    {
        var body=new V13Motion();
        var policy=new V13TerrainPolicy();
        var jump=new RoomV13Jump(body);
        Near(jump.Cost(.8*jump.Reach(0),0),2.56,"Horizontal fatigue");
        Near(jump.Cost(.8*jump.Reach(.8*body.Rise),.8*body.Rise),4.1216,"Diagonal fatigue");
        Require(double.IsInfinity(jump.Cost(1,body.Rise+.25)),"Over-height credit");
        Near(policy.NextChance(.4,4,10),.7,"Recovery");
        Near(policy.NextChance(.7,1,10),.6,"Decay");
        Near(policy.NextChance(.7,1,20),.5,"Total budget decay");
        Near(policy.NextChance(.7,0,20),.7,"Free extension");
        Near(policy.NextChance(.45,1,20),.4,"Baseline");
        var rng=new SeededRandom(-1);
        for(int i=0;i<200;i++)
        {
            double remaining=.15+i*.03;
            double cost=policy.SampleCost(rng,.85,remaining);
            Require(cost>=.15 && cost<=Math.Min(5,remaining),"Truncation");
        }
        var a=new V13Box(-5,-1,0,0);
        var b=new V13Box(16,-1,21,0);
        var solids=new List<V13Box>{a,b};
        Require(jump.TryCross(a,b,solids,out var flight) && flight.SecondAt>0,"Double jump");
        Require(flight.TakeoffAfter>0 && flight.Sweep.Count>2,"Run-up and sweep");
        Near(flight.StartX-flight.RunStartX,body.Speed*flight.TakeoffAfter,"Takeoff timing");
        Require(flight.Clear(solids),"Self-collision");
        double Arc(double t) => t*(body.Jump-body.Gravity*t*.5);
        double first=Arc(flight.SecondAt);
        double apex=first+Arc(body.Jump/body.Gravity);
        Near(first+Arc(flight.Duration-flight.SecondAt),flight.EndY,"Landing height");
        Require(flight.Sweep.Exists(box=>Math.Abs(box.Top-apex-body.BodyHeight-body.Margin)<1e-7),
            "Apex omitted between samples");
        for(int i=0;i<=300;i++)
        {
            double t=i*flight.Duration/300;
            double x=flight.StartX+(flight.EndX-flight.StartX)*t/flight.Duration;
            double y=t<flight.SecondAt ? Arc(t) : first+Arc(t-flight.SecondAt);
            Require(flight.Sweep.Exists(box=>box.Left<=x-body.Half+1e-7 && box.Right>=x+body.Half-1e-7 &&
                box.Bottom<=y+1e-7 && box.Top>=y+body.BodyHeight+body.Margin-1e-7),"Incomplete flight sweep");
        }
        var single=new RoomV13Jump(new V13Motion{Jumps=1});
        Require(!single.TryCross(a,b,solids,out _),"Single jump overreach");
        solids.Add(new V13Box(-6,3,22,4));
        Require(!flight.Clear(solids) && !jump.TryCross(a,b,solids,out _),"Ceiling");
        Require(!jump.TryCross(a,new V13Box(2,-2,3,0),new[]{a},out _),"Narrow pad");

        var room=Compose(RoomTopologyType.Convergence,3,13,MapTree.NodeType.common,false);
        int id=room.Graph.GrowthRootId;
        var budget=room.Plan.Budgets[id];
        budget.MovementBudget=0;
        var zero=new RoomV13AreaGrowth(body,policy).Generate(room,id);
        Require(zero.Spent==0 && zero.Platforms.Count==1+zero.Ports.Count,"Zero budget");
        budget.MovementBudget=100;
        var limited=new RoomV13AreaGrowth(body,new V13TerrainPolicy{MaxGrowth=1}).Generate(room,id);
        Require(limited.GrowthLimited && limited.Spent<=5,"Iteration limit");
        var small=new V13Motion{MaxStep=0};
        var flat=RoomV13Platform.Make(-13,true,small,policy,.5);
        foreach(var g in flat.Groups)
            for(int k=0;k<g.Width;k++) Require(flat.TopQ[g.Start+k]==g.BaseQ,"Disabled step assist");
        var withBumps=RoomV13Platform.Make(-13,true,body,new V13TerrainPolicy{MicroChance=1},.5);
        Require(withBumps.Groups.Exists(g=>
        {
            for(int x=g.Start;x<g.Start+g.Width;x++)
                if(Math.Abs(withBumps.TopQ[x]-g.BaseQ)==1) return true;
            return false;
        }),"Quarter relief missing");
        var boss=Compose(RoomTopologyType.Separate,1,3,MapTree.NodeType.boss,false);
        bool rejected=false;
        try{new RoomV13AreaGrowth(body,policy).Generate(boss,0);}
        catch(ArgumentException){rejected=true;}
        Require(rejected,"Authored boss");
    }

    static void CheckArea(V13Area area,RoomV13CompositionResult room,V13Motion body,double exitCost)
    {
        var node=room.Graph.Nodes[area.NodeId];
        var budget=room.Plan.Budgets[area.NodeId];
        Near(area.Combat,budget.CombatBudget,"C input");
        Near(area.Movement,budget.MovementBudget,"M input");
        Require(area.Ports.Count==node.Degree,"Missing port");
        foreach(var e in room.Graph.Edges)
            if(e.A==node.Id || e.B==node.Id)
                Require(area.PortTo(e.A==node.Id ? e.B : e.A)!=null,"Wrong port");
        double combat=0,move=exitCost;
        int growth=0,paid=0;
        foreach(var p in area.Platforms)
        {
            if(p.Kind==V13PlatformKind.Center) Require(p.Width>=40 && p.Width<=60,"Center width");
            if(p.Kind==V13PlatformKind.Growth) growth++;
            combat+=p.CombatShare;
            int x=0;
            foreach(var g in p.Groups)
            {
                Require(g.Start==x && g.PadStart>=x && g.PadWidth>=body.Pad &&
                    g.PadStart+g.PadWidth<=x+g.Width,"Invalid group");
                if(p.Kind==V13PlatformKind.Growth)
                    Require(g.Width>=body.Pad && g.Width<=2*body.Pad,"Random width");
                for(int i=x;i<x+g.Width;i++)
                {
                    if(i>=g.PadStart && i<g.PadStart+g.PadWidth)
                        Require(p.TopQ[i]==g.BaseQ,"Broken landing");
                    if(i>x) Require(Math.Abs(p.TopQ[i]-p.TopQ[i-1])<=1,"Microstep");
                    Require(p.TopQ[i]>p.BottomQ,"Inverted geometry");
                }
                x+=g.Width;
            }
            Require(x==p.Width,"Width accounting");
        }
        foreach(var link in area.Links)
        {
            Require(link.Clear(area.Solids),"Late collision");
            if(link.From==link.To) Require(link.Cost==0,"Internal movement charge");
            if(link.Cost>0)
            {
                paid++;
                Require(link.Cost<=5 && link.Reverse!=null && link.Forward!=null,"Bidirectional cap");
                Near(link.Cost,Math.Max(link.Forward.Cost,link.Reverse.Cost),"Directional cost");
            }
            move+=link.Cost;
        }
        Require(paid==growth,"Missing paid jump");
        Near(combat,area.Combat,"C shares");
        Near(area.Spent,move,"M accounting");
        Require(area.Spent<=area.Movement+1e-8,"M overrun");
    }

    static string Signature(RoomV13TerrainRoute r)
    {
        var s=new StringBuilder();
        foreach(var a in r.Areas)
        {
            s.Append(a.X).Append('/').Append(a.YQ).Append('/').Append(a.Area.Spent);
            foreach(var p in a.Area.Platforms)
                s.Append('|').Append(p.X).Append('/').Append(p.YQ).Append('/').Append(string.Join(",",p.TopQ));
        }
        return s.ToString();
    }

#if UNITY_EDITOR
    [UnityEditor.MenuItem("PatchNote/Diagnostics/Run v13.9 terrain checks")]
#endif
    public static void Run()
    {
        Boundaries();
        var motion=new V13Motion();
        var policy=new V13TerrainPolicy();
        int rooms=0,routes=0,modules=0,bridges=0,jumps=0,limited=0;
        var csv=new StringBuilder("topology,doors,fixture,seed,route,node,role,platforms,ports,combat,movement,spent,remaining,limited,exitCost\n");
        var types=new[]{MapTree.NodeType.common,MapTree.NodeType.common,MapTree.NodeType.hard,
            MapTree.NodeType.elite,MapTree.NodeType.reward};
        foreach(RoomTopologyType topology in Enum.GetValues(typeof(RoomTopologyType)))
        for(int doors=0;doors<=6;doors++)
        {
            if(!RoomV12GraphGenerator.Supports(topology,doors)) continue;
            for(int seed=0;seed<2;seed++)
            for(int f=0;f<types.Length;f++)
            {
                var room=Compose(topology,doors,seed,types[f],f==0);
                Require(room.Plan.Status==RoomV13PlanStatus.Success,"Fixture failed");
                rooms++;
                foreach(var route in room.Graph.Routes)
                {
                    var ids=Path(route,route.Closed ? seed : 0);
                    var result=RoomV13TerrainRoute.Build(room,ids,motion,policy);
                    routes++;
                    Require(result.Areas.Count==ids.Count && result.Crossings.Count==ids.Count-1,"Path coverage");
                    Require(result.EntryIndex==ids.IndexOf(room.Graph.EntryId) &&
                        result.GrowthRootIndex==ids.IndexOf(room.Graph.GrowthRootId),"Root and entry");
                    if(seed==0 && f==1)
                        Require(Signature(result)==Signature(RoomV13TerrainRoute.Build(room,ids,motion,policy)),"Nondeterminism");
                    for(int i=0;i<ids.Count;i++)
                    {
                        var placed=result.Areas[i];
                        var a=placed.Area;
                        var exit=i<result.Crossings.Count ? result.Crossings[i] : null;
                        double cost=exit?.Cost ?? 0;
                        CheckArea(a,room,motion,cost);
                        modules++;
                        if(a.GrowthLimited) limited++;
                        if(f==0) Require(a.Combat==0,"Combat in start");
                        if(exit!=null)
                        {
                            var next=result.Areas[i+1];
                            var from=placed.World(a.PortTo(next.Area.NodeId).Surface);
                            var to=next.World(next.Area.PortTo(a.NodeId).Surface);
                            if(exit.Bridge!=null)
                            {
                                bridges++;
                                Require(cost==0 && from.Right==exit.Bridge.X && to.Left==exit.Bridge.End &&
                                    from.Top==to.Top && to.Top==exit.Bridge.Top(0),"Disconnected bridge");
                            }
                            else
                            {
                                jumps++;
                                Require(cost>0 && exit.Forward.Clear(result.Solids) &&
                                    exit.Reverse.Clear(result.Solids),"Blocked port flight");
                            }
                        }
                        csv.AppendLine(string.Format(CultureInfo.InvariantCulture,
                            "{0},{1},{2},{3},{4},{5},{6},{7},{8},{9:R},{10:R},{11:R},{12:R},{13},{14:R}",
                            topology,doors,f,seed,route.Id,a.NodeId,a.Role,a.Platforms.Count,a.Ports.Count,
                            a.Combat,a.Movement,a.Spent,a.Remaining,a.GrowthLimited,cost));
                    }
                }
            }
        }
        Require(jumps>0 && bridges>0,"Port coverage");
        Directory.CreateDirectory("Library/PatchNote");
        File.WriteAllText("Library/PatchNote/v13-terrain.csv",csv.ToString());
        string summary=$"V13.9 terrain passed: {rooms} plans, {routes} paths, {modules} modules, "+
            $"{bridges} bridges, {jumps} port jumps, {limited} limited.";
#if UNITY_EDITOR
        UnityEngine.Debug.Log(summary);
#else
        Console.WriteLine(summary);
#endif
    }
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using static RoomV13PlayPlan;

public static class RoomV13TerrainChecks
{
    internal static RoomV13CompositionResult Compose(RoomTopologyType topology,int doors,int seed,
        MapTree.NodeType type,bool start) => RoomV13PlayPlan.Compose(topology,doors,seed,type,start);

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

    static void ReachChecks()
    {
        var body=new V13Motion();
        var area=new V13Area();
        var map=new RoomV13ReachMap(area,body,new RoomV13Jump(body),32);
        void Add(int x,int q)
        {
            var p=V13Platform.Flat(V13PlatformKind.Growth,4,x,q);
            p.BottomQ=-2;
            area.Platforms.Add(p);
            p.AddSolids(area.Solids);
            map.Publish(area.Platforms.Count-1);
        }
        Add(-10,0);
        Add(6,0);
        var options=map.Cells[(-2,0)];
        Require(options.Exists(o=>o.Source==0 && o.Safe) && options.Exists(o=>o.Source==1 && o.Safe),
            "Lost overlapping approaches");
        double cost=options.Find(o=>o.Source==1).SafeCost;
        Require(options.Exists(o=>o.Safe && o.MinimumCost<o.SafeCost),"Safety cost missing");
        Add(-10,8);
        Require(map.Rechecked>0 && !options.Exists(o=>o.Source==0),"Launch under ceiling");
        Near(options.Find(o=>o.Source==1).SafeCost,cost,"Unrelated approach changed");
        Add(-2,0);
        Require(!map.Cells.ContainsKey((-2,0)),"Occupied landing");
    }

    static void Boundaries()
    {
        var body=new V13Motion();
        var policy=new V13TerrainPolicy();
        var jump=new RoomV13Jump(body);
        Near(jump.Cost(.8*jump.Reach(0),0),2.56,"Horizontal fatigue");
        Near(jump.Cost(.8*jump.Reach(.8*body.Rise),.8*body.Rise),4.1216,"Diagonal fatigue");
        Require(double.IsInfinity(jump.Cost(1,body.Rise+.25)),"Over-height credit");
        Near(policy.Debit(10,5),.5,"Five percent of ten");
        Near(policy.Debit(100,5),5,"Five percent of one hundred");
        Require(policy.RecoveryFloor(2)>policy.RecoveryFloor(20),"Difficulty weighting");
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
        var levels=new V13Area();
        levels.Ports.Add(new V13Port{Surface=new V13Box(0,-1,4,0)});
        levels.Ports.Add(new V13Port{Surface=new V13Box(10,5,14,6)});
        Require(levels.PortHeightGap()>body.PhysicalSingleRise,"Missing double jump gap");
        levels.Platforms.Add(V13Platform.Flat(V13PlatformKind.Growth,4,5,12));
        Near(levels.PortHeightGap(),3,"Intermediate shelf bypass");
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
        Require(zero.Spent==0 && zero.Platforms.Count==1 && zero.Ports.TrueForAll(p=>p.Platform==0),"Zero budget");
        budget.MovementBudget=100;
        var limited=new RoomV13AreaGrowth(body,new V13TerrainPolicy{MaxGrowth=1}).Generate(room,id);
        Require(limited.GrowthLimited && limited.Spent<=5,"Iteration limit");
        Require(zero.Side==limited.Side && limited.Side==policy.AreaSide,"Difficulty changed area size");
        budget.MovementBudget=2;
        var low=new RoomV13AreaGrowth(body,new V13TerrainPolicy{FillCells=2}).Generate(room,id);
        Require(low.Side==limited.Side && low.Difficulty<limited.Difficulty &&
            low.Filled>=2 && !low.GrowthLimited && low.Remaining>0,"Coverage stop");
        var sample=new[]{new V13PlacedArea{Area=limited},new V13PlacedArea{Area=low}};
        var sparse=new RoomV13Grid(sample,new V13TerrainPolicy{PlatformsPerCell=.5});
        var dense=new RoomV13Grid(sample,new V13TerrainPolicy{PlatformsPerCell=2});
        Require(sparse.Columns*sparse.Rows>dense.Columns*dense.Rows,"Density did not change partitions");
        Require(sparse.Index(sparse.Left,sparse.Bottom)==0 && sparse.Index(sparse.Right,sparse.Top)==-1,
            "Grid boundary ownership");
        var small=new V13Motion{MaxStep=0};
        var flat=RoomV13Platform.Make(-13,true,small,policy,.5);
        foreach(var g in flat.Groups)
            for(int k=0;k<g.Width;k++) Require(flat.TopQ[g.Start+k]==g.BaseQ,"Disabled step assist");
        var withBumps=RoomV13Platform.Make(-13,true,body,new V13TerrainPolicy{MicroChance=1,CenterMin=40,CenterMax=60},.5);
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
            if(p.Kind==V13PlatformKind.Center) Require(p.Width>=body.Pad && p.Width<=area.Side,"Center width");
            if(p.Kind==V13PlatformKind.Growth) growth++;
            combat+=p.CombatShare;
            if(p.Kind==V13PlatformKind.Ramp)
            {
                for(int i=1;i<p.Width;i++)
                    Require(Math.Abs(p.Top(i)-p.Top(i-1))<=body.MaxStep,"Unwalkable ramp");
                continue;
            }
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
                if(area.Platforms[link.To].Kind==V13PlatformKind.Growth)
                {
                    paid++;
                    foreach(var flight in new[]{link.Forward,link.Reverse})
                    {
                        Require(flight.Precision>0 && flight.Precision<=5,"Invalid control difficulty");
                        Require(flight.SecondAt<0 || flight.Window>=.08,"Timing window too narrow");
                    }
                    Near(link.SafeCost,link.Cost,"Safe movement debit");
                    Require(link.MinimumCost<=link.SafeCost+1e-8,"Minimum exceeds safe cost");
                }
                Require(link.Cost<=5 && link.Reverse!=null && link.Forward!=null,"Bidirectional cap");
                Near(link.Cost,Math.Max(link.Forward.Cost,link.Reverse.Cost),"Directional cost");
            }
            double precision=area.Platforms[link.To].Kind==V13PlatformKind.Growth ?
                Math.Max(link.Forward.Precision,link.Reverse.Precision) : 0;
            Near(link.Debit,area.Movement*.05*precision/5,"Precision debit");
            move+=link.Debit;
        }
        Require(paid==growth,"Missing paid jump");
        Near(combat,area.Combat,"C shares");
        Near(area.Spent,move,"M accounting");
        Require(area.Spent<=area.Movement+1e-8,"M overrun");
    }

    // Interior jump origins are no longer necessarily the outermost pad.
    static bool OnPad(V13Platform p,double x,double y,V13Motion body)
    {
        for(int i=0;i<p.Groups.Count;i++)
        {
            var b=p.Pad(i);
            if(Math.Abs(b.Top-y)<1e-7 && x>=b.Left+body.Half-1e-7 && x<=b.Right-body.Half+1e-7)
                return true;
        }
        return false;
    }

    sealed class GrowthCoverage
    {
        public RoomV13TerrainRoute Last;
        public int FieldCount,FieldRooms;
        public int Diagonals,Vertical,Extensions,Relief,StepsWithin;
        public int Compact,Total,DirectRooms,DirectEdges,Bridges,InnerPorts;
        public readonly StringBuilder Rooms=new StringBuilder("topology,doors,fixture,seed,packed,width,height,platforms,columns,rows,pitch,occupied,outside,ramps,bridges,field\n");
        public readonly StringBuilder Ports=new StringBuilder("topology,doors,fixture,seed,packed,from,to,kind,fromPad,toPad,goalX,goalY,score,effort,debit,fromX,fromY,toX,toY\n");
        public int Stacked,Turns,Interior,Normal,HighPorts,Flat,Steps,HighSteps;
        public readonly StringBuilder Reach=new StringBuilder("topology,doors,fixture,seed,node,parent,child,minimumCost,safeCost,forwardCost,reverseCost,launchX,launchY,landingX,landingY,horizontalDelay,secondAt,reverseDelay,reverseSecondAt,debit,window,precision,returnWindow,returnPrecision\n");
        public readonly StringBuilder Areas=new StringBuilder("topology,doors,fixture,seed,node,role,left,bottom,right,top,ports,movement,spent,combat,portHeightGap,aboveSingleApex,side,coreWidth,coreHeight,aspect,reachCells,safeCells,rechecked,difficulty,filled,limited\n");
        public void Check(V13Area area,V13Motion body)
        {
            for(int i=0;i<area.Platforms.Count;i++)
            {
                var p=area.Platforms[i];
                foreach(var g in p.Groups)
                    for(int col=g.Start;col<g.Start+g.Width;col++)
                        if(p.TopQ[col]!=g.BaseQ) Relief++;
                for(int g=1;g<p.Groups.Count;g++)
                {
                    if(p.Groups[g].BaseQ==p.Groups[g-1].BaseQ) continue;
                    StepsWithin++;
                    Require(area.Links.Exists(l=>l.From==i && l.To==i && l.Forward!=null &&
                        l.Reverse!=null && l.Debit==0),"Missing free return for height group");
                }
            }
            bool normal=area.Role==RoomV13GameplayRole.Normal;
            if(normal)
            {
                Normal++;
                if(area.PortHeightGap()>body.PhysicalSingleRise) HighPorts++;
            }
            var parents=new Dictionary<int,V13Link>();
            foreach(var l in area.Links)
            {
                var p=area.Platforms[l.From];var q=area.Platforms[l.To];
                if(l.From==l.To || q.Kind!=V13PlatformKind.Growth) continue;
                var f=l.Forward;var r=l.Reverse;
                double delta=f.EndY-f.StartY;
                if(normal)
                {
                    Steps++;
                    if(delta==0) Flat++;
                    if(Math.Abs(delta)>body.PhysicalSingleRise) HighSteps++;
                }
                if(Math.Abs(delta)>body.PhysicalSingleRise)
                    Require((delta>0 ? f : r).SecondAt>=0,"Uphill jump exceeds physical single apex");
                Require(OnPad(p,f.StartX,f.StartY,body) && OnPad(q,f.EndX,f.EndY,body) &&
                    OnPad(q,r.StartX,r.StartY,body) && OnPad(p,r.EndX,r.EndY,body),"Jump missed a pad");
                int dir=Math.Sign(f.EndX-f.StartX);
                if(parents.TryGetValue(l.From,out var prev) &&
                    Math.Sign(prev.Forward.EndX-prev.Forward.StartX)!=dir) Turns++;
                parents.Add(l.To,l);
                var edge=p.Edge(dir);
                if(f.StartX<edge.Left || f.StartX>edge.Right) Interior++;
                for(int i=0;i<l.To;i++)
                {
                    var other=area.Platforms[i];
                    if(q.X>=other.End || other.X>=q.End) continue;
                    Stacked++;
                    break;
                }
            }
        }
    }

    static void CheckWhole(RoomV13CompositionResult room,V13Motion body,V13TerrainPolicy policy,
        GrowthCoverage coverage,int fixture,int seed)
    {
        var result=RoomV13TerrainRoom.Build(room,body,policy);
        var play=new RoomV13PlayPlan(room.Graph,result);
        Require(play.Doors.Length==room.Graph.DoorCount,"Door count");
        foreach(var node in room.Graph.Nodes)
            if(node.Type==RoomV12NodeType.Door)
            {
                var a=result.Areas[node.Id];
                Require(play.Doors[node.DoorIndex].Equals(a.World(a.Area.Platforms[0].Pad(0))),"Wrong destination pad");
            }
        var occupied=new HashSet<V13Box>(play.Doors);
        Require(occupied.Count==play.Doors.Length,"Shared door");
        var entry=result.Areas[result.EntryIndex];
        occupied.Add(entry.World(entry.Area.Platforms[0].Pad(0)));
        foreach(var b in play.Enemies) Require(occupied.Add(b),"Overlapping encounter");
        Require(play.Enemies.Count>0,"No enemy pads");
        coverage.Last=result;
        if(!result.Packed) coverage.DirectRooms++;
        var grid=result.Grid;
        var pads=new HashSet<V13Box>();
        foreach(var a in result.Areas)
            foreach(var p in a.Area.Platforms)
                for(int i=0;i<p.Groups.Count;i++) pads.Add(a.World(p.Pad(i)));
        foreach(var shelf in result.Field)
        {
            var b=shelf.Platform.Pad(0);
            int cell=grid.Index(b.Left,b.Bottom);
            Require(cell>=0 && grid.Index(b.Right-.001,b.Top)==cell &&
                grid.Count(cell%grid.Columns,cell/grid.Columns)==0,"Field outside free cell");
            Require(pads.Contains(shelf.Source) && pads.Add(b) && result.Solids.Contains(b),"Disconnected field");
            Near(shelf.Forward.EndY,b.Top,"Field landing");
            Near(shelf.Reverse.EndY,shelf.Source.Top,"Field return");
        }
        coverage.FieldCount+=result.Field.Count;
        if(result.Field.Count>0) coverage.FieldRooms++;
        if(seed==0 && fixture==0)
        {
            var off=RoomV13TerrainRoom.Build(room,body,new V13TerrainPolicy{FieldDensity=0});
            Require(off.Field.Count==0 && Signature(off)==Signature(result),"Field changed main route");
        }
        int platforms=0,ramps=0;
        double leftEdge=double.MaxValue,rightEdge=double.MinValue,bottomEdge=double.MaxValue,topEdge=double.MinValue;
        foreach(var placed in result.Areas)
        {
            platforms+=placed.Area.Platforms.Count;
            ramps+=placed.Area.Platforms.FindAll(p=>p.Kind==V13PlatformKind.Ramp).Count;
        }
        foreach(var box in result.Solids)
        {
            leftEdge=Math.Min(leftEdge,box.Left);rightEdge=Math.Max(rightEdge,box.Right);
            bottomEdge=Math.Min(bottomEdge,box.Bottom);topEdge=Math.Max(topEdge,box.Top);
        }
        if(grid!=null)
        {
            int counted=grid.Outside;
            for(int y=0;y<grid.Rows;y++)
            for(int x=0;x<grid.Columns;x++) counted+=grid.Count(x,y);
            Require(counted==platforms && grid.Occupied>0,"Stale density grid");
            foreach(var placed in result.Areas)
                Require(grid.Count((int)(placed.X/grid.Pitch),(int)(placed.YQ*.25/grid.RowHeight))==
                    placed.Area.Platforms.Count,"Wrong platform owner");
            Require(grid.Outside==0 && grid.Occupied==result.Areas.Count,"Reserved cell ownership");
            foreach(var placed in result.Areas)
            {
                var bounds=placed.Footprint();
                Require(bounds.Left>=placed.X-grid.Pitch*.5 && bounds.Right<=placed.X+grid.Pitch*.5 &&
                    bounds.Top<=placed.YQ*.25+grid.RowHeight*.5 && bounds.Bottom>=placed.YQ*.25-grid.RowHeight*.5,
                    "Solid leaks into adjacent cell");
                coverage.Extensions+=placed.Area.Platforms.FindAll(p=>p.Groups.Count>1).Count;
            }
        }
        coverage.Rooms.AppendLine(string.Format(CultureInfo.InvariantCulture,
            "{0},{1},{2},{3},{4},{5},{6},{7},{8},{9},{10},{11},{12},{13},{14},{15}",
            room.Graph.Topology,room.Graph.DoorCount,fixture,seed,result.Packed,rightEdge-leftEdge,topEdge-bottomEdge,
            platforms,grid?.Columns,grid?.Rows,grid?.Pitch,grid?.Occupied,grid?.Outside,ramps,
            result.Crossings.FindAll(c=>c.Bridge!=null).Count,result.Field.Count));
        if(seed==0 && fixture==1)
            Require(Signature(result)==Signature(RoomV13TerrainRoom.Build(room,body,policy)),"Unstable room");
        var graph=room.Graph;
        Require(result.Areas.Count==graph.Nodes.Count && result.Crossings.Count==graph.Edges.Count,
            "Room lost a node or edge");
        Require(result.Areas[result.EntryIndex].Area.NodeId==graph.EntryId &&
            result.Areas[result.GrowthRootIndex].Area.NodeId==graph.GrowthRootId,"Room entry/root");
        var nodes=new Dictionary<int,V13PlacedArea>();
        var charges=new double[graph.Nodes.Count];
        foreach(var a in result.Areas) nodes.Add(a.Area.NodeId,a);
        var edges=new HashSet<(int,int)>();
        foreach(var c in result.Crossings)
        {
            int left=c.FromNode,right=c.ToNode;
            Require(edges.Add((Math.Min(left,right),Math.Max(left,right))),"Duplicate logical edge");
            var from=nodes[left];var to=nodes[right];
            var a=from.World(from.Area.PortTo(right).Surface);
            var b=to.World(to.Area.PortTo(left).Surface);
            if(c.Walk) Require((a.Right==b.Left || b.Right==a.Left) && a.Top==b.Top,"Broken walk");
            else if(c.Bridge!=null)
                Require(a.Right==c.Bridge.X && b.Left==c.Bridge.End && a.Top==b.Top &&
                    c.Bridge.Top(0)==a.Top,"Room bridge missed the port");
            else
            {
                Require(c.Forward.StartX>=a.Left && c.Forward.StartX<=a.Right &&
                    c.Forward.EndX>=b.Left && c.Forward.EndX<=b.Right &&
                    c.Reverse.StartX>=b.Left && c.Reverse.StartX<=b.Right &&
                    c.Reverse.EndX>=a.Left && c.Reverse.EndX<=a.Right,"Translated jump missed the port");
                Near(c.Forward.StartY,a.Top,"Translated takeoff");
                Near(c.Reverse.StartY,b.Top,"Translated return");
            }
            Near(c.Debit,0,"Paid port");
            int dx=Math.Abs(from.X-to.X),dy=Math.Abs(from.YQ-to.YQ);
            Require((dx==0 || dx==grid.Pitch) && (dy==0 || dy==4*grid.RowHeight),"Nonadjacent edge");
            Require((dy==0)==(c.Bridge!=null),"Incorrect bridge direction");
            if(dy>0)
            {
                Require(c.Forward.SecondAt>0 && c.Reverse.Clear(result.Solids),"Missing double jump");
                if(dx>0)
                {
                    coverage.Diagonals++;
                    Require(c.Score>=.85 && c.Score<=.95,"Diagonal range");
                }
                else
                {
                    coverage.Vertical++;
                    Require((a.Left-from.X)*(b.Left-to.X)<0,"Vertical port not staggered");
                }
            }
            if(c.Bridge!=null) coverage.Bridges++;
            else if(!c.Walk && !c.Support) coverage.DirectEdges++;

            var core=from.World(from.Area.CoreBounds());
            if(a.Left>core.Left && a.Right<core.Right) coverage.InnerPorts++;
            coverage.Ports.AppendLine(string.Format(CultureInfo.InvariantCulture,
                "{0},{1},{2},{3},{4},{5},{6},{7},{8},{9},{10:R},{11:R},{12:R},{13:R},{14:R},{15:R},{16:R},{17:R},{18:R}",
                graph.Topology,graph.DoorCount,fixture,seed,result.Packed,left,right,
                c.Bridge!=null ? "bridge" : dx==0 ? "vertical" : "diagonal",
                from.Area.PortTo(right).Platform,to.Area.PortTo(left).Platform,c.GoalX,c.GoalY,c.Score,
                c.Cost,c.Debit,(a.Left+a.Right)/2,a.Top,(b.Left+b.Right)/2,b.Top));
            charges[left]+=c.Debit;
        }
        bool Joined(int a,int b) => edges.Contains((Math.Min(a,b),Math.Max(a,b)));
        foreach(var r in graph.Routes)
        {
            for(int i=1;i<r.NodeIds.Count;i++)
                Require(Joined(r.NodeIds[i-1],r.NodeIds[i]),"Missing route segment "+r.Kind);
            if(r.Closed) Require(Joined(r.NodeIds[r.NodeIds.Count-1],r.NodeIds[0]),"Open ring");
        }
        int rank=graph.Topology==RoomTopologyType.ChordedRing ? 2 : graph.Topology==RoomTopologyType.Ring ? 1 : 0;
        Require(edges.Count-nodes.Count+1==rank,"Cycle count");
        foreach(var placed in result.Areas)
        {
            var a=placed.Area;
            CheckArea(a,room,body,charges[a.NodeId]);
            coverage.Check(a,body);
            var bounds=placed.Footprint();
            foreach(var local in a.Solids)
            {
                var b=placed.World(local);
                Require(bounds.Left<=b.Left && bounds.Bottom<=b.Bottom &&
                    bounds.Right>=b.Right && bounds.Top>=b.Top,"Area outline missed a solid");
            }
            var pad=placed.World(a.Platforms[0].Pad(0));
            Require(result.NearestArea((pad.Left+pad.Right)*.5,pad.Top)==placed,"Wrong preview area");
            var core=a.CoreBounds();
            double w=core.Right-core.Left,h=core.Top-core.Bottom;
            double aspect=Math.Max(w/h,h/w);
            if(!placed.Terminal)
            {
                Require(w<=a.Side && a.SafeCells<=a.ReachCells,"Invalid area bounds or map");
                coverage.Total++;
                if(aspect<=1.5) coverage.Compact++;
            }
            coverage.Areas.AppendLine(string.Format(CultureInfo.InvariantCulture,
                "{0},{1},{2},{3},{4},{5},{6},{7},{8},{9},{10},{11:R},{12:R},{13:R},{14},{15},{16},{17},{18},{19:R},{20},{21},{22},{23:R},{24},{25}",
                graph.Topology,graph.DoorCount,fixture,seed,a.NodeId,a.Role,bounds.Left,bounds.Bottom,
                bounds.Right,bounds.Top,a.Ports.Count,a.Movement,a.Spent,a.Combat,
                a.PortHeightGap(),a.PortHeightGap()>body.PhysicalSingleRise,
                a.Side,w,h,aspect,a.ReachCells,a.SafeCells,a.Rechecked,a.Difficulty,a.Filled,a.GrowthLimited));
            var reachable=new HashSet<int>{0};
            foreach(var link in a.Links)
            {
                // The growth tree records parents before children. For a walk,
                // verify actual contact including the far end of a reversed ramp.
                if(link.From==link.To) continue;
                Require(reachable.Contains(link.From),"Disconnected local link");
                reachable.Add(link.To);
                var p=a.Platforms[link.From];var q=a.Platforms[link.To];
                if(q.Kind==V13PlatformKind.Growth)
                {
                    var forward=link.Forward;
                    var reverse=link.Reverse;
                    Require(forward.LandingSpeed<=body.SafeLandingSpeed && reverse.LandingSpeed<=body.SafeLandingSpeed,
                        "Unsafe impact");
                    coverage.Reach.AppendLine(string.Format(CultureInfo.InvariantCulture,
                        "{0},{1},{2},{3},{4},{5},{6},{7:R},{8:R},{9:R},{10:R},{11:R},{12:R},{13:R},{14:R},{15:R},{16:R},{17:R},{18:R},{19:R},{20:R},{21:R},{22:R},{23:R}",
                        graph.Topology,graph.DoorCount,fixture,seed,a.NodeId,link.From,link.To,
                        link.MinimumCost,link.SafeCost,forward.Cost,reverse.Cost,forward.StartX,forward.StartY,
                        forward.EndX,forward.EndY,forward.HorizontalDelay,forward.SecondAt,reverse.HorizontalDelay,reverse.SecondAt,link.Debit,forward.Window,forward.Precision,reverse.Window,reverse.Precision));
                }
                if(link.Forward==null)
                {
                    if(q.End==p.X){var tmp=p;p=q;q=tmp;}
                    Require(p.End==q.X && Math.Abs(p.Top(p.Width-1)-q.Top(0))<=body.MaxStep,
                        "Walk edge is not continuous");
                }
            }
            Require(reachable.Count==a.Platforms.Count,"Unreachable platform");
            foreach(var port in a.Ports) Require(reachable.Contains(port.Platform),"Unreachable port");
        }
        Require(result.Clear(),"Blocked connection after assembly");
    }

    static string Signature(RoomV13TerrainRoute r)
    {
        var s=new StringBuilder();
        foreach(var a in r.Areas)
        {
            s.Append(a.X).Append('/').Append(a.YQ).Append('/').Append(a.Area.Spent);
            foreach(var p in a.Area.Platforms)
                s.Append('|').Append(p.BottomQ).Append('/').Append(p.X).Append('/').Append(p.YQ).Append('/').Append(string.Join(",",p.TopQ));
        }
        return s.ToString();
    }

#if UNITY_EDITOR
    [UnityEditor.MenuItem("PatchNote/Diagnostics/Check V13.9 live room")]
    static void CheckLiveRoom()
    {
        Require(UnityEngine.Application.isPlaying,"Enter Play Mode first");
        var maker=RoomPlacementChecks.FindSource();
        Require(maker!=null && maker.ActiveV13Plan!=null,"Enter a V13 gameplay room outside preview");
        var manager=maker.mapManager;
        var node=manager.currentNode;
        bool cleared=manager.GetRoomData(node).isCleared;
        var targets=new HashSet<MapTree.Node>();
        foreach(var door in UnityEngine.Object.FindObjectsByType<Door>(UnityEngine.FindObjectsSortMode.None))
        {
            Require(door.SourceRoom==node && node.connections.Contains(door.targetRoom) &&
                targets.Add(door.targetRoom),"Unexpected door");
            Require(door.isOpen==cleared,"Door lock disagrees with room state");
            Require(maker.TryGetDoorArrivalPosition(door.targetRoom,out var arrival) &&
                UnityEngine.Vector3.Distance(door.transform.position,arrival)<1f,"Return door mismatch");
        }
        Require(targets.Count==node.connections.Count,"Missing door");
        int alive=manager.enemySpawner.GetAliveEnemyCount();
        Require(cleared ? alive==0 : alive>0,"Enemy count disagrees with clear state");
        UnityEngine.Debug.Log($"V13 live room passed: doors={targets.Count}, alive={alive}, cleared={cleared}");
    }

    [UnityEditor.MenuItem("PatchNote/Diagnostics/Check V13.9 preview collider")]
    static void CheckPreviewCollider()
    {
        var route=new RoomV13TerrainRoute();
        var area=new V13Area{NodeId=17,Role=RoomV13GameplayRole.Normal};
        var placed=new V13PlacedArea{Area=area,X=-3,YQ=5};
        route.Areas.Add(placed);
        area.Solids.Add(new V13Box(0,-.5,2,0));
        area.Solids.Add(new V13Box(2,-.25,4,.25));
        area.Solids.Add(new V13Box(0,3,3,3.5));
        foreach(var b in area.Solids) route.Solids.Add(placed.World(b));
        var go=new UnityEngine.GameObject("V13 collider check");
        try
        {
            go.transform.position=new UnityEngine.Vector3(-9,6,0);
            go.AddComponent<UnityEngine.Rigidbody2D>().bodyType=UnityEngine.RigidbodyType2D.Static;
            var ground=RoomMaker.BuildV13Rectangles(go,route,7,11);
            var origin=(UnityEngine.Vector2)go.transform.position+new UnityEngine.Vector2(7,11);
            string failure=RoomMaker.VerifyV13Surface(ground,route,origin);
            Require(failure==null,"Quarter-step fallback failed: "+failure);
            var shift=UnityEngine.Vector2.up*.25f;
            var low=RoomMaker.VerifyV13Surface(ground,route,origin+shift);
            var high=RoomMaker.VerifyV13Surface(ground,route,origin-shift);
            Require(low!=null && low.Contains("A17") && low.Contains("below=False"),"Missed low collider");
            Require(high!=null && high.Contains("A17") && high.Contains("above=True"),"Missed high collider");
            UnityEngine.Debug.Log("V13.9 quarter-step collider checks passed.");
        }
        finally
        {
            go.SetActive(false);
            if(UnityEngine.Application.isPlaying) UnityEngine.Object.Destroy(go);
            else UnityEngine.Object.DestroyImmediate(go);
        }
    }

    [UnityEditor.MenuItem("PatchNote/Diagnostics/Run v13.9 terrain checks")]
#endif
    public static void Run()
    {
        Boundaries();
        ReachChecks();

        var motion=new V13Motion();
        var policy=new V13TerrainPolicy();
        int rooms=0,routes=0,modules=0,bridges=0,jumps=0,limited=0;
        var coverage=new GrowthCoverage();
        var csv=new StringBuilder("topology,doors,fixture,seed,route,node,role,platforms,ports,combat,movement,spent,remaining,limited,exitCost,exitDebit\n");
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
                CheckWhole(room,motion,policy,coverage,f,seed);
                rooms++;
                foreach(var route in room.Graph.Routes)
                {
                    var ids=Path(route,route.Closed ? seed : 0);
                    var result=coverage.Last.SelectPath(ids);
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
                        CheckArea(a,room,motion,exit?.Debit ?? 0);
                        modules++;
                        if(a.GrowthLimited) limited++;
                        if(f==0) Require(a.Combat==0,"Combat in start");
                        if(exit!=null)
                        {
                            var next=result.Areas[i+1];
                            var from=placed.World(a.PortTo(next.Area.NodeId).Surface);
                            var to=next.World(next.Area.PortTo(a.NodeId).Surface);
                            if(exit.Walk) Require(from.Right==to.Left && from.Top==to.Top,"Broken strip walk");
                            else if(exit.Bridge!=null)
                            {
                                bridges++;
                                Require(cost==0 && Math.Min(from.Right,to.Right)==exit.Bridge.X && Math.Max(to.Left,from.Left)==exit.Bridge.End &&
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
                            "{0},{1},{2},{3},{4},{5},{6},{7},{8},{9:R},{10:R},{11:R},{12:R},{13},{14:R},{15:R}",
                            topology,doors,f,seed,route.Id,a.NodeId,a.Role,a.Platforms.Count,a.Ports.Count,
                            a.Combat,a.Movement,a.Spent,a.Remaining,a.GrowthLimited,cost,exit?.Debit ?? 0));
                    }
                }
            }
        }
        Require(coverage.Steps>0 && coverage.HighSteps*2>coverage.Steps,"Too few required double jumps");
        Require(coverage.FieldCount>0,"No optional platforms");
        Require(coverage.Relief>0 && coverage.StepsWithin>0,"Flat platform regression");
        Require(coverage.Extensions>0 && coverage.Diagonals>0 && coverage.Vertical>0 &&
            coverage.Bridges>0 && coverage.DirectRooms==rooms,"Incomplete reservation coverage");
        Directory.CreateDirectory("Library/PatchNote");
        File.WriteAllText("Library/PatchNote/v13-layout.csv",coverage.Rooms.ToString());
        File.WriteAllText("Library/PatchNote/v13-ports.csv",coverage.Ports.ToString());
        File.WriteAllText("Library/PatchNote/v13-reach.csv",coverage.Reach.ToString());
        File.WriteAllText("Library/PatchNote/v13-areas.csv",coverage.Areas.ToString());
        File.WriteAllText("Library/PatchNote/v13-terrain.csv",csv.ToString());
        string summary=$"V13.9 passed {rooms} rooms, {routes} paths, {coverage.Bridges} horizontal, "+
            $"{coverage.Diagonals} diagonal, {coverage.Vertical} vertical, {coverage.Extensions} extensions. "+
            $"Extra {coverage.FieldCount} in {coverage.FieldRooms} rooms. Terrain {coverage.StepsWithin} steps, {coverage.Relief} relief columns. Normal {coverage.HighSteps}/{coverage.Steps} above single apex.";
#if UNITY_EDITOR
        UnityEngine.Debug.Log(summary);
        // Keep the generated CSVs available even if Unity rejects a collider.
        CheckPreviewCollider();
#else
        Console.WriteLine(summary);
#endif
    }
}

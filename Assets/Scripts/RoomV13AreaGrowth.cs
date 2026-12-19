using System;
using System.Collections.Generic;

public sealed class V13Link
{
    public int From, To;
    public V13Flight Forward, Reverse;
    // Local target displacement from the launch pad centre, in tiles.
    public double MinimumCost,SafeCost,Debit;
    public double ForkGoalX,ForkGoalY,ForkScore;
    public bool PreferredJump;
    public double Cost => From==To || Forward==null ? 0 : Math.Max(Forward.Cost,Reverse.Cost);
    public bool Clear(IReadOnlyList<V13Box> solids) =>
        Forward==null || (Forward.Clear(solids) && Reverse.Clear(solids));
}

public sealed class V13Port
{
    public int Neighbor, Side, Platform;
    public V13Box Surface;
}

public sealed class V13Area
{
    public int NodeId, Seed;
    public RoomV13GameplayRole Role;
    public double Combat, Movement, Spent, Roughness, Difficulty;
    public int Filled;
    public double Remaining => Math.Max(0,Movement-Spent);
    public bool GrowthLimited;
    // Keep both port banks separated even after adding recovery jumps.
    internal int ClimbSide,LowQ,HighQ;
    public int Side,ReachCells,SafeCells,Rechecked;
    public V13Box CoreBounds()
    {
        int left=int.MaxValue,right=int.MinValue,lo=int.MaxValue,hi=int.MinValue;
        foreach(var p in Platforms)
        {
            if(p.Kind!=V13PlatformKind.Center && p.Kind!=V13PlatformKind.Growth && p.Kind!=V13PlatformKind.Terminal) continue;
            left=Math.Min(left,p.X);right=Math.Max(right,p.End);
            lo=Math.Min(lo,p.YQ+p.BottomQ);hi=Math.Max(hi,p.HighestQ);
        }
        return new V13Box(left,lo*.25,right,hi*.25);
    }

    // Conservative local test: even the most generous single jump cannot
    // cross an empty height interval between the lowest and highest ports.
    public double PortHeightGap()
    {
        if(Ports.Count<2) return 0;
        double lo=Ports[0].Surface.Top,hi=lo;
        foreach(var port in Ports){lo=Math.Min(lo,port.Surface.Top);hi=Math.Max(hi,port.Surface.Top);}
        var levels=new SortedSet<double>{lo,hi};
        foreach(var p in Platforms)
            foreach(int h in p.TopQ)
            {
                double top=(p.YQ+h)*.25;
                if(lo<top && top<hi) levels.Add(top);
            }
        double last=lo,gap=0;
        foreach(double top in levels){gap=Math.Max(gap,top-last);last=top;}
        return gap;
    }
    public readonly List<V13Platform> Platforms=new List<V13Platform>();
    public readonly List<V13Box> Solids=new List<V13Box>();
    public readonly List<V13Link> Links=new List<V13Link>();
    public readonly List<V13Port> Ports=new List<V13Port>();
    public V13Port PortTo(int node) => Ports.Find(p=>p.Neighbor==node);
}

// A local origin, a tree of reachable pads and a shared spending cap.
// The caller supplies the incident edges; route placement happens after growth.
public sealed class RoomV13AreaGrowth
{
    readonly V13Motion body;
    readonly V13TerrainPolicy policy;
    readonly RoomV13Jump solver;

    public RoomV13AreaGrowth(V13Motion body,V13TerrainPolicy policy)
    {
        this.body=body;
        this.policy=policy ?? throw new ArgumentNullException(nameof(policy));
        policy.Validate();
        solver=new RoomV13Jump(body,policy.HorizontalPower);
    }

    public V13Area Generate(RoomV13CompositionResult room,int id,int previous=-1,int next=-1)
        => Generate(room,id,previous,next,false,0);

    internal V13Area Generate(RoomV13CompositionResult room,int id,int previous,int next,
        bool deferOtherPorts,double junctionCost)
    {
        if(room==null || room.AuthoredBoss || room.Graph==null || room.Plan==null ||
           room.Graph.Version!=RoomV12Graph.RouteSchemaVersion || room.Plan.Status!=RoomV13PlanStatus.Success)
            throw new ArgumentException("A successful V13 route composition is required.");
        var node=room.Graph.Nodes[id];
        var neighbors=new List<int>();
        foreach(var e in room.Graph.Edges)
        {
            if(e.A==id) neighbors.Add(e.B);
            if(e.B==id) neighbors.Add(e.A);
        }
        if((previous>=0 && !neighbors.Contains(previous)) || (next>=0 && !neighbors.Contains(next)) ||
           (previous>=0 && previous==next)) throw new ArgumentException("Invalid path neighbors.");
        var b=room.Plan.Budgets[id];
        if(b.NodeId!=id || !(b.MovementBudget>=0 && b.MovementBudget<double.MaxValue &&
            b.CombatBudget>=0 && b.CombatBudget<double.MaxValue))
            throw new ArgumentException("Invalid node budget.");
        var area=new V13Area{NodeId=id,Seed=node.Seed,Role=room.Plan.Roles[id],
            Combat=b.CombatBudget,Movement=b.MovementBudget};
        if(node.Type!=RoomV12NodeType.Area && (area.Movement!=0 || area.Combat!=0))
            throw new ArgumentException("Terminal owns a nonzero budget.");
        // Shared forks are part of this node. Reserve their already solved
        // bidirectional cost once, before spending the rest on local growth.
        if(junctionCost>area.Movement+1e-8)
            throw new InvalidOperationException("Insufficient junction budget at node "+id);
        area.Spent=junctionCost;
        area.Difficulty=policy.Difficulty(area.Movement);
        area.Roughness=Math.Min(1,policy.Roughness*(.6+.6*area.Difficulty+.05*node.Degree));
        int seed=SeedUtility.Derive(node.Seed,SeedDomain.Terrain);
        area.Side=Math.Max(3*body.Pad,policy.AreaSide);
        if(node.Type==RoomV12NodeType.Area)
        {
            AddCenter(area,seed);
            var field=new RoomV13GrowthQuality(body,solver,room.Graph.Topology!=RoomTopologyType.Ring &&
                room.Graph.Topology!=RoomTopologyType.ChordedRing);
            field.Record(area.Platforms[0],-1,policy.RecoveryFloor(area.Movement));
            var map=new RoomV13ReachMap(area,body,solver,area.Side);
            map.Publish(0);
            area.Filled=field.Coverage(area.Side);
            while(area.Movement>0 && area.Filled<policy.FillCells &&
                  area.Remaining>=policy.Debit(area.Movement,policy.MinJumpCost))
            {
                int i=area.Platforms.Count;
                if(i>policy.MaxGrowth || !Extend(area,map,field,SeedUtility.Derive(seed,i)))
                {area.GrowthLimited=true;break;}
                area.Filled=field.Coverage(area.Side);
            }
            area.ReachCells=map.Cells.Count;area.Rechecked=map.Rechecked;
            foreach(var cell in map.Cells.Values) if(cell.Exists(o=>o.Safe)) area.SafeCells++;
            AssignCombat(area);
        }
        else
        {
            int width=Math.Max(body.Pad,node.Type==RoomV12NodeType.Start ? 10 : 8);
            Append(area,V13Platform.Flat(V13PlatformKind.Terminal,width,-width/2),null);
        }

        // Bind ports to edge pads once core growth is final. Assign the active
        // route last so its outgoing pads are the outermost on each side.
        foreach(int neighbor in neighbors)
            if(!deferOtherPorts && neighbor!=previous && neighbor!=next)
                AddPort(area,area.Ports.Count%2==0 ? -1 : 1,neighbor);
        if(previous>=0) AddPort(area,-1,previous);
        if(next>=0) AddPort(area,1,next);
        return area;
    }

    static void AssignCombat(V13Area area)
    {
        // Relative intensity for a later encounter pass. No enemy objects or
        // synthetic movement charges are introduced to consume combat points.
        int capacity=0;
        foreach(var p in area.Platforms)
            foreach(var g in p.Groups) capacity+=g.PadWidth;
        foreach(var p in area.Platforms)
            foreach(var g in p.Groups) p.CombatShare+=area.Combat*((double)g.PadWidth/capacity);
    }

    void AddCenter(V13Area area,int seed)
    {
        for(int attempt=0;attempt<12;attempt++)
        {
            var p=RoomV13Platform.Make(SeedUtility.Attempt(seed,attempt),true,body,policy,area.Roughness,false,area.Side);
            p.X=-p.Width/2;
            p.YQ=-(p.HighestQ+p.LowestQ)/2;
            if(attempt<6 && p.Groups.Count>1 && p.HighestQ-p.LowestQ<3*body.SingleRise) continue;
            var solids=new List<V13Box>();
            p.AddSolids(solids);
            var links=InternalLinks(p,0,solids);
            if(links==null) continue;
            Append(area,p,links);
            return;
        }
        throw new InvalidOperationException("No traversable center at node "+area.NodeId);
    }

    static void Append(V13Area area,V13Platform p,List<V13Link> links)
    {
        area.Platforms.Add(p);
        p.AddSolids(area.Solids);
        if(links!=null) area.Links.AddRange(links);
    }

    V13Link Connect(int a,int b,V13Box from,V13Box to,List<V13Box> solids)
    {
        if((from.Right==to.Left || to.Right==from.Left) && Math.Abs(from.Top-to.Top)<=body.MaxStep)
            return new V13Link{From=a,To=b};
        if(!solver.TryCross(from,to,solids,out var forward) ||
           !solver.TryCross(to,from,solids,out var reverse)) return null;
        return new V13Link{From=a,To=b,Forward=forward,Reverse=reverse};
    }

    List<V13Link> InternalLinks(V13Platform p,int index,List<V13Box> solids)
    {
        var links=new List<V13Link>();
        for(int i=1;i<p.Groups.Count;i++)
        {
            var link=Connect(index,index,p.Pad(i-1),p.Pad(i),solids);
            if(link==null) return null;
            links.Add(link);
        }
        return links;
    }

    sealed class Choice
    {
        public V13ReachOption Route;
        public double Score;
        public int Order;
    }

    // Rank cells across the entire area. The cheapest safe incoming route
    // supplies the parent, never a random parent chosen before the search.
    bool Extend(V13Area area,RoomV13ReachMap map,RoomV13GrowthQuality field,int key)
    {
        int index=area.Platforms.Count;
        double available=Math.Min(5,area.Remaining/policy.Debit(area.Movement,5)*5);
        double easy=field.Easy(index-1);
        double target=policy.SampleCost(new SeededRandom(key),easy,available);
        bool high=index==1 && body.Jumps>1 && area.Role==RoomV13GameplayRole.Normal &&
            available>=3.3 && body.Rise>body.PhysicalSingleRise &&
            new SeededRandom(SeedUtility.Attempt(key,31)).NextDouble()<Math.Min(1,1.8*area.Difficulty);
        if(high) target=Math.Min(available,Math.Max(target,3.7));
        double best=double.NegativeInfinity;
        V13Platform selected=null;
        List<V13Link> accepted=null;
        var choices=new List<Choice>();
        var rng=new SeededRandom(key);
        var footprint=area.CoreBounds();
        double width=footprint.Right-footprint.Left,height=footprint.Top-footprint.Bottom;
        double heading=(height<width ? Math.PI*.5 : 0)+(rng.NextDouble()<.5-.4*policy.VerticalBias ? Math.PI : 0);
        int order=0;
        foreach(var pair in map.Cells)
        {
            V13ReachOption route=null;
            foreach(var o in pair.Value)
                if(o.Safe && (route==null || o.SafeCost<route.SafeCost)) route=o;
            if(route==null || route.SafeCost>available || route.SafeCost<policy.MinJumpCost) continue;
            var b=route.Landing;
            if(area.HighQ!=0 && b.Top*4>area.LowQ && b.Top*4<area.HighQ) continue;
            double w=Math.Max(footprint.Right,b.Right)-Math.Min(footprint.Left,b.Left);
            double h=Math.Max(footprint.Top,b.Top)-Math.Min(footprint.Bottom,b.Bottom);
            double costError=route.SafeCost-target;
            double score=-11*Math.Abs(Math.Log(w/h))-costError*costError
                +field.Fill(b,area.Side)+rng.NextDouble()*.15;
            if(high && b.Top-footprint.Top>body.PhysicalSingleRise) score+=6;
            choices.Add(new Choice{Route=route,Score=score,Order=order++});
        }
        choices.Sort((a,b)=>a.Score==b.Score ? a.Order.CompareTo(b.Order) : b.Score.CompareTo(a.Score));
        int tested=0;
        foreach(var choice in choices)
        {
            var o=choice.Route;
            var b=o.Landing;
            int dir=b.Left>=o.Launch.Right ? 1 : -1;
            // Always include the protected interval itself. Also test a
            // seeded profile extending away from the incoming flight.
            for(int variant=0;variant<2;variant++)
            {
                var p=variant==0 ? V13Platform.Flat(V13PlatformKind.Growth,body.Pad) :
                    RoomV13Platform.Make(SeedUtility.Attempt(key,choice.Order),false,body,policy,area.Roughness,true);
                if(variant==0) p.BottomQ=-2;
                var pad=p.Edge(-dir);
                p.X=(int)(dir>0 ? b.Left-pad.Left : b.Right-pad.Right);
                p.YQ=(int)(4*(b.Top-pad.Top));
                int half=area.Side/2;
                if(p.X< -half || p.End>area.Side-half || p.HighestQ>2*area.Side || p.LowestQ< -2*area.Side) continue;
                if(area.HighQ!=0)
                {
                    bool upper=p.LowestQ>=area.HighQ;
                    if(!upper && p.HighestQ>area.LowQ) continue;
                    if(p.End>footprint.Right && upper!=(area.ClimbSide>0)) continue;
                    if(p.X<footprint.Left && upper!=(area.ClimbSide<0)) continue;
                }
                var fresh=new List<V13Box>();
                p.AddSolids(fresh);
                if(fresh.Exists(box=>!map.Fits(box))) continue;
                var solids=new List<V13Box>(area.Solids);solids.AddRange(fresh);
                var link=map.Confirm(o,index,solids);
                if(link==null || link.Cost>available) continue;
                double dy=b.Top-o.Launch.Top;
                double safe=Math.Min(solver.Reach(dy),solver.Reach(-dy));
                double score=choice.Score+field.Score(o.Source,p,o.Launch,b,link.Cost,target,heading,safe,area.Solids,fresh);
                if(score<=best) continue;
                var links=InternalLinks(p,index,solids);
                if(links==null) continue;
                links.Add(link);best=score;selected=p;accepted=links;
            }
            if(++tested>=policy.Candidates && selected!=null) break;
        }
        if(selected==null) return false;
        var step=accepted[accepted.Count-1];
        if(high && selected.LowestQ*.25-footprint.Top>body.PhysicalSingleRise &&
            (selected.End>=footprint.Right || selected.X<=footprint.Left))
        {
            area.LowQ=(int)(4*footprint.Top);area.HighQ=selected.LowestQ;
            area.ClimbSide=selected.End>=footprint.Right ? 1 : -1;
        }
        Append(area,selected,accepted);
        step.Debit=policy.Debit(area.Movement,step.Cost);
        area.Spent+=step.Debit;
        field.Record(selected,step.From,policy.NextChance(easy,step.Cost,area.Movement,policy.RecoveryFloor(area.Movement)));
        map.Publish(index);
        return true;
    }

    // Reuse the outer landing surfaces rather than adding width for ports.
    static void AddPort(V13Area area,int side,int neighbor)
    {
        int best=0;
        for(int i=1;i<area.Platforms.Count;i++)
        {
            var a=area.Platforms[i];var b=area.Platforms[best];
            int advance=side>0 ? a.End-b.End : b.X-a.X;
            if(advance>0 || (advance==0 && (area.ClimbSide==side ? a.HighestQ>b.HighestQ : a.LowestQ<b.LowestQ)))
                best=i;
        }
        area.Ports.Add(new V13Port{Platform=best,Neighbor=neighbor,Side=side,Surface=area.Platforms[best].Edge(side)});
    }
}

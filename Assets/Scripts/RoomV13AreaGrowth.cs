using System;
using System.Collections.Generic;

public sealed class V13Link
{
    public int From, To;
    public V13Flight Forward, Reverse;
    // Local target displacement from the launch pad centre, in tiles.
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
    public double Combat, Movement, Spent, Roughness, ReservedForExit;
    public double Remaining => Math.Max(0,Movement-Spent);
    public bool GrowthLimited;
    // Keep both port banks separated even after adding recovery jumps.
    internal int ClimbSide,LowQ,HighQ;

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

    sealed class Front
    {
        public int Side, Index;
    }

    public V13Area Generate(RoomV13CompositionResult room,int id,int previous=-1,int next=-1,bool reserveExit=false)
        => Generate(room,id,previous,next,reserveExit,false,0);

    internal V13Area Generate(RoomV13CompositionResult room,int id,int previous,int next,
        bool reserveExit,bool deferOtherPorts,double junctionCost)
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
        area.Roughness=Math.Min(1,policy.Roughness*(.6+.6*area.Movement/(area.Movement+8)+.05*node.Degree));
        int seed=SeedUtility.Derive(node.Seed,SeedDomain.Terrain);
        var left=new Front{Side=-1};
        var right=new Front{Side=1};
        if(node.Type==RoomV12NodeType.Area)
        {
            AddCenter(area,seed);
            var field=new RoomV13GrowthQuality(body,solver,room.Graph.Topology!=RoomTopologyType.Ring &&
                room.Graph.Topology!=RoomTopologyType.ChordedRing);
            field.Record(area.Platforms[0],-1,policy.EasyChance);
            double reserve=Math.Min(area.Remaining,Math.Min(5,area.Movement*policy.PortBudgetFraction));
            if(reserveExit && next>=0 && reserve>=policy.MinJumpCost)
                area.ReservedForExit=reserve;
            int start=TryClimb(area,field,left,right,SeedUtility.Derive(seed,0)) ? 2 : 1;
            for(int i=start;i<=policy.MaxGrowth && area.Remaining-area.ReservedForExit>=policy.MinJumpCost;i++)
            {
                if(!Extend(area,field,left,right,SeedUtility.Derive(seed,i))) break;
            }
            area.GrowthLimited=area.Remaining-area.ReservedForExit>=policy.MinJumpCost;
            AssignCombat(area);
        }
        else
        {
            int width=Math.Max(body.Pad,node.Type==RoomV12NodeType.Start ? 10 : 8);
            Append(area,V13Platform.Flat(V13PlatformKind.Terminal,width,-width/2),null);
        }

        // Reserve dedicated ports only once core growth is final. Assign the active
        // route last so its outgoing pads are the outermost on each side.
        foreach(int neighbor in neighbors)
            if(!deferOtherPorts && neighbor!=previous && neighbor!=next)
                AddPort(area,area.Ports.Count%2==0 ? left : right,neighbor);
        if(previous>=0) AddPort(area,left,previous);
        if(next>=0) AddPort(area,right,next);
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
            var p=RoomV13Platform.Make(SeedUtility.Attempt(seed,attempt),true,body,policy,area.Roughness);
            p.X=-p.Width/2;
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

    // Make a high step part of the through route. Rank viable placements
    // using the same terrain score as ordinary growth. Tight budgets retain
    // the normal sampler; no free jump and no changes to the player's physics.
    bool TryClimb(V13Area area,RoomV13GrowthQuality field,Front left,Front right,int key)
    {
        if(body.Jumps<2 || area.Role!=RoomV13GameplayRole.Normal) return false;
        double available=area.Remaining-area.ReservedForExit;
        int minQ=(int)Math.Ceiling(4*(body.PhysicalSingleRise+.25));
        int maxQ=Math.Min((int)(4*body.Rise),solver.MaxRiseQ(Math.Min(available,5)));
        if(maxQ<minQ) return false;
        var rng=new SeededRandom(key);
        var center=area.Platforms[0];
        int side=rng.Next(2)==0 ? -1 : 1;
        double target=solver.Cost(2*body.Half+2,rng.Next(minQ,maxQ+1)*.25);
        int lower=center.HighestQ;
        // A takeoff from an interior peak allows the new shelf to overhang
        // the center. Choose the closest peak to each exit independently.
        V13Box Peak(int dir)
        {
            var pad=center.Edge(dir);
            for(int k=0;k<center.Groups.Count;k++)
            {
                var candidate=center.Pad(dir<0 ? k : center.Groups.Count-1-k);
                if(candidate.Top>pad.Top) pad=candidate;
            }
            return pad;
        }
        var west=Peak(-1);var east=Peak(1);
        var best=double.NegativeInfinity;
        V13Platform selected=null;
        List<V13Link> accepted=null;
        for(int i=0;i<policy.Candidates;i++)
        {
            int dir=i%2==0 ? side : -side;
            var from=i<2 ? center.Edge(dir) : dir>0 ? east : west;
            int riseQ=i<2 ? maxQ : rng.Next(minQ,maxQ+1);
            if(4*from.Top+riseQ<lower+minQ) continue;
            var p=RoomV13Platform.Make(SeedUtility.Attempt(key,i),false,body,policy,area.Roughness,true);
            int inset=dir>0 ? center.End-(int)from.Right : (int)from.Left-center.X;
            int gap=Math.Max(rng.Next(3,body.Pad+6),inset-p.Width+1);
            if(gap>solver.Reach(.25*riseQ)) continue;
            p.X=dir>0 ? (int)from.Right+gap : (int)from.Left-gap-p.Width;
            if(dir>0 ? p.End<=center.End : p.X>=center.X) continue;
            p.YQ=(int)(4*from.Top)+riseQ-(int)(4*p.Edge(-dir).Top);
            if(p.LowestQ<lower+minQ) continue;
            var to=p.Edge(-dir);
            var fresh=new List<V13Box>();
            p.AddSolids(fresh);
            if(!Fits(area,fresh)) continue;
            var solids=new List<V13Box>(area.Solids);
            solids.AddRange(fresh);
            var link=Connect(0,1,from,to,solids);
            if(link==null || link.Cost>available || link.Forward.SecondAt<0) continue;
            double safe=Math.Min(solver.Reach(riseQ*.25),solver.Reach(-riseQ*.25));
            double score=field.Score(0,p,from,to,link.Cost,target,Math.PI/2,safe,area.Solids,fresh);
            if(score<=best) continue;
            var links=InternalLinks(p,1,solids);
            if(links==null) continue;
            links.Add(link);best=score;selected=p;accepted=links;
        }
        if(selected==null) return false;
        Append(area,selected,accepted);
        area.Spent+=accepted[accepted.Count-1].Cost;
        area.ClimbSide=selected.End>center.End ? 1 : -1;
        area.LowQ=lower;area.HighQ=lower+minQ;
        (area.ClimbSide>0 ? right : left).Index=1;
        field.Record(selected,0,policy.NextChance(field.Easy(0),accepted[accepted.Count-1].Cost,area.Movement));
        return true;
    }

    // Port anchors follow the envelope, independently of the growth tree.
    bool Extend(V13Area area,RoomV13GrowthQuality field,Front left,Front right,int key)
    {
        var rng=new SeededRandom(key);
        double available=area.Remaining-area.ReservedForExit;
        int index=area.Platforms.Count;
        double angle=rng.NextDouble()*2*Math.PI;
        double heading=Math.Atan2(Math.Sin(angle)+policy.VerticalBias,Math.Cos(angle));
        int side=Math.Cos(heading)>0 ? 1 : -1,up=Math.Sin(heading)>0 ? 1 : -1;
        double best=double.NegativeInfinity;
        V13Platform selected=null;
        List<V13Link> accepted=null;
        int source=-1;
        // Use a common quantile so scoring multiple parents cannot keep
        // rerolling the budget until it finds a more expensive jump.
        int costSeed=SeedUtility.Attempt(key,policy.Candidates);
        bool small=available<=2*policy.MinJumpCost;
        var targets=new double[index];
        for(int i=0;i<policy.Candidates;i++)
        {
            // Keep two affordable exits, then also try interior landing pads,
            // both faces of earlier platforms, and turns back over the tree.
            int dir=((i+i/4)%2==0) ? side : -side;
            // At the minimum charge the feasible gaps become discrete.
            // Sweep exposed pads on both sides before retrying interior pads.
            bool sweep=small && i<10;
            bool retry=selected==null && i>=policy.Candidates-2;
            int parent=i<2 || sweep || retry ? (dir>0 ? right.Index : left.Index) :
                i%4==2 ? index-1 : i%4==3 ? 0 : rng.Next(index);
            var origin=area.Platforms[parent];
            if(targets[parent]==0) targets[parent]=policy.SampleCost(new SeededRandom(costSeed),field.Easy(parent),available);
            double target=targets[parent];
            double aim=small || retry ? Math.Min(5,available) : target;
            int maxQ=solver.MaxRiseQ(aim);
            bool vertical=i>=2 && i%4!=0 && !small && !retry;
            int dyQ=i<2 || retry ? 0 : small ? (i%2==0 ? 1 : -1)*Math.Min(maxQ,i/2) :
                vertical ? (i%3==0 ? -up : up)*Math.Max(0,maxQ-rng.Next(2)) : rng.Next(-maxQ,maxQ+1);
            // Explore diagonals on the exposed sides too. Retain two flat
            // recovery candidates for the last few tenths of a point.
            if(i<2 && !small && !retry && maxQ>=2 && (available>.5 || i==0))
            {
                int sign=area.ClimbSide==0 ? (i==0 ? up : -up) : dir*area.ClimbSide;
                dyQ=sign*rng.Next(Math.Max(1,maxQ/2),maxQ+1);
            }
            int gap=vertical ? rng.Next(1,body.Pad+1) : solver.SuggestGap(aim,dyQ,small || retry || i<2);
            if(gap==0) continue;
            var p=RoomV13Platform.Make(SeedUtility.Attempt(key,i),false,body,policy,area.Roughness,vertical);
            var from=vertical && dyQ>0 ? origin.Pad(rng.Next(origin.Groups.Count)) : origin.Edge(dir);
            var landing=vertical && dyQ<0 ? p.Pad(rng.Next(p.Groups.Count)) : p.Edge(-dir);
            p.X=(int)(dir>0 ? from.Right+gap-landing.Left : from.Left-gap-landing.Right);
            p.YQ=(int)(4*(from.Top-landing.Top))+dyQ;
            if(area.ClimbSide!=0)
            {
                bool high=p.LowestQ>=area.HighQ;
                if(!high && p.HighestQ>area.LowQ) continue;
                // Do not let a low shelf take over the high exit (or vice versa).
                if(p.End>area.Platforms[right.Index].End && high!=(area.ClimbSide>0)) continue;
                if(p.X<area.Platforms[left.Index].X && high!=(area.ClimbSide<0)) continue;
            }
            var to=landing.Offset(p.X,p.YQ*.25);
            var fresh=new List<V13Box>();
            p.AddSolids(fresh);
            if(!Fits(area,fresh)) continue;
            var solids=new List<V13Box>(area.Solids);
            solids.AddRange(fresh);
            var link=Connect(parent,index,from,to,solids);
            if(link==null || link.Cost>available || link.Cost<policy.MinJumpCost) continue;
            double safe=Math.Min(solver.Reach(dyQ*.25),solver.Reach(-dyQ*.25));
            double score=field.Score(parent,p,from,to,link.Cost,target,heading,safe,area.Solids,fresh);
            if(score<=best) continue;
            var links=InternalLinks(p,index,solids);
            if(links==null) continue;
            links.Add(link);
            best=score; selected=p; accepted=links;source=parent;
        }
        if(selected==null) return false;
        double cost=accepted[accepted.Count-1].Cost;
        Append(area,selected,accepted);
        area.Spent+=cost;
        field.Record(selected,source,policy.NextChance(field.Easy(source),cost,area.Movement));
        if(selected.X<area.Platforms[left.Index].X) left.Index=index;
        if(selected.End>area.Platforms[right.Index].End) right.Index=index;
        return true;
    }

    bool Fits(V13Area area,List<V13Box> fresh)
    {
        foreach(var b in fresh)
            foreach(var a in area.Solids)
                if(a.Left<b.Right && b.Left<a.Right &&
                   Math.Max(b.Bottom-a.Top,a.Bottom-b.Top)<body.BodyHeight+body.Margin)
                    return false;
        return !area.Links.Exists(link=>!link.Clear(fresh));
    }

    void AddPort(V13Area area,Front front,int neighbor)
    {
        int side=front.Side;
        var edge=area.Platforms[front.Index].Edge(side);
        int x=side>0 ? (int)edge.Right : (int)edge.Left-body.Pad;
        var port=V13Platform.Flat(V13PlatformKind.Port,body.Pad,x,(int)(4*edge.Top));
        var fresh=new List<V13Box>();
        port.AddSolids(fresh);
        if(area.Links.Exists(link=>!link.Clear(fresh)))
            throw new InvalidOperationException("Port blocks a reserved jump.");
        int index=area.Platforms.Count;
        area.Links.Add(new V13Link{From=front.Index,To=index});
        Append(area,port,null);
        area.Ports.Add(new V13Port{Platform=index,Neighbor=neighbor,Side=side,Surface=port.Edge(side)});
        front.Index=index;
    }
}

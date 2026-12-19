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
    public readonly List<V13Platform> Platforms=new List<V13Platform>();
    public readonly List<V13Box> Solids=new List<V13Box>();
    public readonly List<V13Link> Links=new List<V13Link>();
    public readonly List<V13Port> Ports=new List<V13Port>();
    public V13Port PortTo(int node) => Ports.Find(p=>p.Neighbor==node);
}

// A local origin, two independent growth fronts and a shared spending cap.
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
        public double Easy, Slope;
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
        var rng=new SeededRandom(SeedUtility.Derive(node.Seed,SeedDomain.Layout));
        var left=new Front{Side=-1,Easy=policy.EasyChance,Slope=rng.NextDouble()-.5};
        var right=new Front{Side=1,Easy=policy.EasyChance,Slope=rng.NextDouble()-.5};
        if(node.Type==RoomV12NodeType.Area)
        {
            AddCenter(area,seed);
            double reserve=Math.Min(area.Remaining,Math.Min(5,area.Movement*policy.PortBudgetFraction));
            if(reserveExit && next>=0 && reserve>=policy.MinJumpCost)
                area.ReservedForExit=reserve;
            for(int i=1;i<=policy.MaxGrowth && area.Remaining-area.ReservedForExit>=policy.MinJumpCost;i++)
            {
                // Continue an existing route more often than branching.
                var first=rng.NextDouble()<.72 ? right : left;
                var other=first==left ? right : left;
                int key=SeedUtility.Derive(seed,i);
                if(!Extend(area,first,key) && !Extend(area,other,SeedUtility.Attempt(key,1))) break;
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

    // Evaluate several directions and gaps against one sampled target. X always
    // advances past the occupied frontier; uphill/downhill remain soft preferences.
    bool Extend(V13Area area,Front front,int key)
    {
        var rng=new SeededRandom(key);
        double available=area.Remaining-area.ReservedForExit;
        double target=policy.SampleCost(rng,front.Easy,available);
        int dir=front.Side, index=area.Platforms.Count;
        var from=area.Platforms[front.Index].Edge(dir);
        double best=double.MaxValue;
        V13Platform selected=null;
        List<V13Link> accepted=null;
        for(int i=0;i<policy.Candidates;i++)
        {
            // Near the lower cost limit a randomly rounded gap can miss all
            // affordable steps. Sweep the last few feasible rises in that case.
            bool small=available<=2*policy.MinJumpCost;
            double aim=small ? available : target;
            int maxQ=solver.MaxRiseQ(aim);
            int dyQ=small ? (i%2==0 ? 1 : -1)*Math.Min(maxQ,(i+1)/2) :
                i==0 ? 0 : rng.Next(-maxQ,maxQ+1);
            int gap=solver.SuggestGap(aim,dyQ,small || i==0);
            if(gap==0) continue;
            var p=RoomV13Platform.Make(SeedUtility.Attempt(key,i),false,body,policy,area.Roughness);
            p.X=dir>0 ? (int)from.Right+gap : (int)from.Left-gap-p.Width;
            p.YQ=(int)(4*from.Top)+dyQ-(int)(4*p.Edge(-dir).Top);
            var fresh=new List<V13Box>();
            p.AddSolids(fresh);
            if(area.Links.Exists(link=>!link.Clear(fresh))) continue;
            var solids=new List<V13Box>(area.Solids);
            solids.AddRange(fresh);
            var linkTo=Connect(front.Index,index,from,p.Edge(-dir),solids);
            if(linkTo==null || linkTo.Cost>available || linkTo.Cost<policy.MinJumpCost) continue;
            double slope=dyQ/(4*body.Rise);
            double goal=front.Slope+policy.VerticalBias-.10*from.Top/body.Rise;
            double score=Math.Abs(target-linkTo.Cost)+.35*Math.Abs(slope-goal);
            if(score>=best) continue;
            var links=InternalLinks(p,index,solids);
            if(links==null) continue;
            links.Add(linkTo);
            best=score; selected=p; accepted=links;
        }
        if(selected==null) return false;
        double cost=accepted[accepted.Count-1].Cost;
        Append(area,selected,accepted);
        area.Spent+=cost;
        front.Easy=policy.NextChance(front.Easy,cost,area.Movement);
        front.Index=index;
        return true;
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

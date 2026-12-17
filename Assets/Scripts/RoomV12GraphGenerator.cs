using System;
using System.Collections.Generic;

// V12 logical contract. No Unity, coordinates, platform count or terrain shape.
// A nonterminal Area is one future combat-area ownership unit.
public enum RoomV12NodeType { Start, Door, Area, Reward }
public enum RoomV12GrowthKind { Seed, Extend, Branch, Join }
public enum RoomV12RouteKind { Main, Radial, Branch, Connector, Cycle, Shortcut }

[Serializable]
public sealed class RoomV12RouteSegment
{
    // Ordered nodes including endpoints. AddedAreaIds excludes shared/core hubs.
    public List<int> NodeIds=new List<int>();
    public List<int> AddedAreaIds=new List<int>();
    public double PreferredAreas;
    public int MinimumAreas, SampledAreas;
    public int ActualAreas=>AddedAreaIds.Count;
}

[Serializable]
public sealed class RoomV12Route
{
    public int Id;
    public RoomV12RouteKind Kind;
    public bool Closed;
    // Closed routes do not repeat the first node at the end.
    public List<int> NodeIds=new List<int>();
    public List<RoomV12RouteSegment> Segments=new List<RoomV12RouteSegment>();
}

[Serializable]
public sealed class RoomV12RouteLengthPolicy
{
    // Desired additional/interior Area counts per segment, not physical meters.
    public double Main=2, Radial=2, Branch=2, Connector=2, Cycle=2, ChordProduct=12;
    public int MaxAreas=24;
    public bool RequireArea;
}

[Serializable]
public sealed class RoomV12Node
{
    public int Id, Seed, Degree;
    public RoomV12NodeType Type;
    public int DoorIndex=-1;
    public List<int> RouteIds=new List<int>();
    public bool IsHub;
    public bool IsIntersection=>RouteIds.Count>1;
}

[Serializable]
public sealed class RoomV12Edge
{
    public int A, B, Seed;
}

[Serializable]
public sealed class RoomV12Growth
{
    public RoomV12GrowthKind Kind;
    public List<int> NodeIds=new List<int>();
    public List<int> DependencyStepIds=new List<int>();
}

[Serializable]
public sealed class RoomV12Graph
{
    public const int SchemaVersion=1;
    public const int RouteSchemaVersion=2;
    public int Version=SchemaVersion;
    public int GrowthRootId=-1;
    public int OuterShortestEdges, ShortcutEdges;
    public List<RoomV12Route> Routes=new List<RoomV12Route>();
    public int Seed, EntryId, DoorCount, AreaCount, RewardCount, HubDegree;
    public RoomTopologyType Topology;
    public List<RoomV12Node> Nodes=new List<RoomV12Node>();
    public List<RoomV12Edge> Edges=new List<RoomV12Edge>();
    public List<RoomV12Growth> Growth=new List<RoomV12Growth>();
}

public static class RoomV12GraphGenerator
{
    // Area count is explicit: the next budget stage will choose it.
    // A zero-area topology is rejected when its structural minimum is larger.
    public static bool Supports(RoomTopologyType topology,int doors)
    {
        switch(topology)
        {
            case RoomTopologyType.Separate:return doors>=0;
            case RoomTopologyType.Convergence:
            case RoomTopologyType.Branching:return doors>=1;
            case RoomTopologyType.Ring:return doors>=2;
            case RoomTopologyType.ChordedRing:return doors>=3;
            default:return false;
        }
    }
    public static int MinimumAreas(RoomTopologyType topology,int doors)
    {
        if(!Supports(topology,doors))
            throw new ArgumentException("Unsupported topology or door count.");
        switch(topology)
        {
            case RoomTopologyType.Separate: return doors==0?0:1;
            case RoomTopologyType.Convergence: return 1;
            case RoomTopologyType.Branching: return 2;
            case RoomTopologyType.Ring: return doors;
            case RoomTopologyType.ChordedRing: return doors+1;
            default: throw new ArgumentException("Unknown topology.");
        }
    }

    public static RoomV12Graph Generate(RoomTopologyType topology,int doors,int areas,int seed,int hubDegree=3)
    {
        if(areas<MinimumAreas(topology,doors)||areas>4096||doors>4096)
            throw new ArgumentOutOfRangeException(nameof(areas));
        var g=new RoomV12Graph{Topology=topology,DoorCount=doors,AreaCount=areas,Seed=seed};
        int terminals=doors+(doors==1?1:0);
        if(topology==RoomTopologyType.Convergence)g.HubDegree=Math.Max(3,Math.Max(terminals,hubDegree));
        if(topology==RoomTopologyType.Branching)g.HubDegree=Math.Max(4,terminals);
        g.RewardCount=Math.Max(0,g.HubDegree-terminals);
        if(g.HubDegree>4096)throw new ArgumentOutOfRangeException(nameof(hubDegree));
        var rng=new SeededRandom(SeedUtility.Derive(seed,SeedDomain.GraphStructure));
        var builder=new Builder(g);
        // Allocate the exact area count across growth segments, not a random
        // per-route node count. The skeleton minimum is reserved first.
        int segments=topology==RoomTopologyType.Separate?Math.Max(1,doors-(doors>=2?1:0)):
            (topology==RoomTopologyType.Branching||topology==RoomTopologyType.Convergence)?g.HubDegree:
            topology==RoomTopologyType.ChordedRing?doors+1:doors;
        var extra=new int[segments];
        for(int i=MinimumAreas(topology,doors);i<areas;i++)extra[rng.Next(segments)]++;
        int entry=builder.Seed(doors>=2?RoomV12NodeType.Door:RoomV12NodeType.Start,doors>=2?0:-1);
        g.EntryId=entry;
        if(topology==RoomTopologyType.Separate)
        {
            int tail=entry;
            if(doors==0)builder.Extend(tail,extra[0],null,-1);
            else if(doors==1)builder.Extend(tail,1+extra[0],RoomV12NodeType.Door,0);
            else for(int i=1;i<doors;i++)
                tail=builder.Extend(tail,extra[i-1]+(i==1?1:0),RoomV12NodeType.Door,i);
        }
        else if(topology==RoomTopologyType.Convergence||topology==RoomTopologyType.Branching)
        {
            int hub=builder.Extend(entry,1+extra[0],null,-1);
            int second=topology==RoomTopologyType.Branching?builder.Extend(hub,1,null,-1):hub;
            int nextDoor=doors>=2?1:0;
            for(int i=1;i<g.HubDegree;i++)
            {
                int parent=topology==RoomTopologyType.Branching&&i>=2?second:hub;
                if(nextDoor<doors)builder.Extend(parent,extra[i],RoomV12NodeType.Door,nextDoor++);
                else builder.Extend(parent,extra[i],RoomV12NodeType.Reward,-1);
            }
        }
        else
        {
            // Grow the first arc sequence; close the final arc against the
            // existing entry. Every arc has its own Area, including two-door rings.
            var ringAreas=new List<int>();
            int tail=entry;
            for(int i=1;i<doors;i++)
            {
                int before=g.Nodes.Count;
                tail=builder.Extend(tail,1+extra[i-1],RoomV12NodeType.Door,i);
                ringAreas.Add(before);
            }
            int last=g.Nodes.Count;
            builder.Join(tail,entry,1+extra[doors-1]);
            ringAreas.Add(last);
            if(topology==RoomTopologyType.ChordedRing)
            {
                int a=rng.Next(ringAreas.Count);
                int b=(a+ringAreas.Count/2)%ringAreas.Count;
                builder.Join(ringAreas[a],ringAreas[b],1+extra[doors]);
            }
        }
        if(!Validate(g,out string reason))throw new InvalidOperationException(reason);
        return g;
    }

    // V13.7 route-first generation. The fixed-count Generate entry point is
    // unchanged, including its EntryId-based Growth replay.
    public static RoomV12Graph GenerateRoutes(RoomTopologyType topology,int doors,int seed,
        RoomV12RouteLengthPolicy policy,int hubDegree=3)
    {
        int minimum=MinimumAreas(topology,doors);
        if(doors>4096||hubDegree>4096)throw new ArgumentOutOfRangeException(nameof(doors));
        if(policy==null)throw new ArgumentNullException(nameof(policy));
        foreach(double v in new[]{policy.Main,policy.Radial,policy.Branch,policy.Connector,policy.Cycle,policy.ChordProduct})
            if(double.IsNaN(v)||double.IsInfinity(v)||v<0||v>4096)throw new ArgumentException("Invalid route length.");
        // A three-door minimal ring cannot support a strictly shorter one-Area chord.
        int required=minimum+(topology==RoomTopologyType.ChordedRing&&doors==3?1:0);
        if(policy.RequireArea)required=Math.Max(1,required);
        if(policy.MaxAreas<required||policy.MaxAreas>4096)throw new ArgumentException("Area cap below route minimum or above graph limit.");
        var g=new RoomV12Graph{Version=RoomV12Graph.RouteSchemaVersion,Topology=topology,DoorCount=doors,Seed=seed};
        int terminals=doors+(doors==1?1:0);
        if(topology==RoomTopologyType.Convergence)g.HubDegree=Math.Max(3,Math.Max(terminals,hubDegree));
        if(topology==RoomTopologyType.Branching)g.HubDegree=Math.Max(4,terminals);
        g.RewardCount=Math.Max(0,g.HubDegree-terminals);
        var rng=new SeededRandom(SeedUtility.Derive(seed,SeedDomain.GraphStructure));
        var builder=new Builder(g);
        var lengths=new List<RoomV12RouteSegment>();
        Func<double,int,RoomV12RouteSegment> sample=(preferred,min)=>{
            // Stochastic rounding plus symmetric triangular integer jitter.
            int k=(int)Math.Floor(preferred);
            if(rng.NextDouble()<preferred-k)k++;
            k+=rng.Next(2)-rng.Next(2);
            var s=new RoomV12RouteSegment{PreferredAreas=preferred,MinimumAreas=min,SampledAreas=Math.Max(min,k)};
            lengths.Add(s);return s;
        };
        int core=0;
        if(topology==RoomTopologyType.Separate)
        {
            int count=Math.Max(1,doors-1);
            for(int i=0;i<count;i++)sample(policy.Main,i==0&&(doors>0||policy.RequireArea)?1:0);
        }
        else if(topology==RoomTopologyType.Convergence||topology==RoomTopologyType.Branching)
        {
            core=topology==RoomTopologyType.Branching?2:1;
            if(core==2)sample(policy.Connector,0);
            for(int i=0;i<g.HubDegree;i++)sample(core==2?policy.Branch:policy.Radial,0);
        }
        else
        {
            for(int i=0;i<doors;i++)sample(policy.Cycle,1);
            // Reserve one extra outer Area on a seeded arc when three doors
            // would otherwise make the shortest possible chord only a tie.
            if(topology==RoomTopologyType.ChordedRing&&doors==3)
            {
                var s=lengths[rng.Next(doors)];
                s.MinimumAreas=2;s.SampledAreas=Math.Max(2,s.SampledAreas);
            }
        }
        int reserve=topology==RoomTopologyType.ChordedRing?1:0;
        // Protect every route minimum; cap remaining expansion by seeded
        // round-robin passes, one increment per route per pass.
        var actual=new int[lengths.Count];int used=core+reserve;
        for(int i=0;i<actual.Length;i++){actual[i]=lengths[i].MinimumAreas;used+=actual[i];}
        if(used>policy.MaxAreas)throw new ArgumentException("Route minima exceed cap.");
        int offset=rng.Next(lengths.Count);
        while(used<policy.MaxAreas)
        {
            bool progressed=false;
            for(int j=0;j<actual.Length&&used<policy.MaxAreas;j++)
            {
                int i=(j+offset)%actual.Length;
                if(actual[i]>=lengths[i].SampledAreas)continue;
                actual[i]++;used++;progressed=true;
            }
            if(!progressed)break;
        }
        Func<RoomV12RouteKind,bool,RoomV12Route> route=(kind,closed)=>{
            var r=new RoomV12Route{Id=g.Routes.Count,Kind=kind,Closed=closed};
            g.Routes.Add(r);return r;
        };
        // Capture the actual builder step, not a post-hoc graph path search.
        Func<RoomV12Route,RoomV12RouteSegment,int,int,RoomV12NodeType?,int,int,int> extend=
            (r,s,from,count,end,door,excludedCore)=>{
                int before=g.Nodes.Count,steps=g.Growth.Count;
                int tail=builder.Extend(from,count,end,door);
                if(g.Growth.Count==steps)s.NodeIds.Add(from);
                else s.NodeIds.AddRange(g.Growth[g.Growth.Count-1].NodeIds);
                for(int id=before;id<g.Nodes.Count;id++)
                    if(g.Nodes[id].Type==RoomV12NodeType.Area&&id!=excludedCore)s.AddedAreaIds.Add(id);
                AddSegment(r,s);return tail;
            };
        if(topology==RoomTopologyType.Separate)
        {
            int entry=builder.Seed(doors>=2?RoomV12NodeType.Door:RoomV12NodeType.Start,doors>=2?0:-1);
            g.EntryId=g.GrowthRootId=entry;
            var r=route(RoomV12RouteKind.Main,false);
            int tail=entry;
            for(int i=0;i<lengths.Count;i++)
                tail=extend(r,lengths[i],tail,actual[i],doors==0?(RoomV12NodeType?)null:RoomV12NodeType.Door,doors==0?-1:doors==1?0:i+1,-1);
        }
        else if(topology==RoomTopologyType.Convergence||topology==RoomTopologyType.Branching)
        {
            int hub=builder.Seed(RoomV12NodeType.Area,-1),second=hub,firstArm=0;
            g.GrowthRootId=hub;g.Nodes[hub].IsHub=true;
            if(core==2)
            {
                var connector=route(RoomV12RouteKind.Connector,false);
                // The newly created final Area is the second shared/core hub.
                second=extend(connector,lengths[0],hub,actual[0]+1,null,-1,g.Nodes.Count+actual[0]);
                g.Nodes[second].IsHub=true;firstArm=1;
            }
            int nextDoor=0;
            for(int i=0;i<g.HubDegree;i++)
            {
                int parent=core==2&&i>=2?second:hub;
                var kind=core==2?RoomV12RouteKind.Branch:RoomV12RouteKind.Radial;
                RoomV12NodeType end;
                int door=-1;
                if(i==0&&doors==1)end=RoomV12NodeType.Start;
                else if(nextDoor<doors){end=RoomV12NodeType.Door;door=nextDoor++;}
                else end=RoomV12NodeType.Reward;
                int tail=extend(route(kind,false),lengths[firstArm+i],parent,actual[firstArm+i],end,door,-1);
                if(i==0)g.EntryId=tail;
            }
        }
        else
        {
            int entry=builder.Seed(RoomV12NodeType.Door,0),tail=entry;
            g.EntryId=g.GrowthRootId=entry;
            var outer=route(RoomV12RouteKind.Cycle,true);
            for(int i=0;i<doors-1;i++)tail=extend(outer,lengths[i],tail,actual[i],RoomV12NodeType.Door,i+1,-1);
            int before=g.Nodes.Count;
            builder.Join(tail,entry,actual[doors-1]);
            var closing=lengths[doors-1];
            closing.NodeIds.AddRange(g.Growth[g.Growth.Count-1].NodeIds);
            for(int id=before;id<g.Nodes.Count;id++)closing.AddedAreaIds.Add(id);
            AddSegment(outer,closing);
            outer.NodeIds.RemoveAt(outer.NodeIds.Count-1);
            if(topology==RoomTopologyType.ChordedRing)
            {
                var positions=new List<int>();
                for(int i=0;i<outer.NodeIds.Count;i++)if(g.Nodes[outer.NodeIds[i]].Type==RoomV12NodeType.Area)positions.Add(i);
                int a=positions[rng.Next(positions.Count)],b=-1,best=-1;
                foreach(int pos in positions)
                {
                    int dist=Math.Abs(pos-a);dist=Math.Min(dist,outer.NodeIds.Count-dist);
                    if(dist>best){best=dist;b=pos;}
                }
                if(best<3)throw new InvalidOperationException("No strictly shorter chord can be constructed.");
                int from=outer.NodeIds[a],to=outer.NodeIds[b];
                double preferred=policy.ChordProduct/(best-1);
                int requested=Math.Max(1,(int)Math.Round(preferred,MidpointRounding.AwayFromZero));
                int count=Math.Min(Math.Min(best-2,requested),policy.MaxAreas-(used-reserve));
                var shortcut=route(RoomV12RouteKind.Shortcut,false);
                var s=new RoomV12RouteSegment{MinimumAreas=1,PreferredAreas=preferred,SampledAreas=requested};
                before=g.Nodes.Count;builder.Join(from,to,count);
                s.NodeIds.AddRange(g.Growth[g.Growth.Count-1].NodeIds);
                for(int id=before;id<g.Nodes.Count;id++)s.AddedAreaIds.Add(id);
                AddSegment(shortcut,s);
                g.OuterShortestEdges=best;g.ShortcutEdges=count+1;
            }
        }
        foreach(var node in g.Nodes)
        {
            if(node.Type==RoomV12NodeType.Area){g.AreaCount++;node.IsHub=node.Degree>=3;}
        }
        foreach(var r in g.Routes)foreach(int id in r.NodeIds)g.Nodes[id].RouteIds.Add(r.Id);
        if(!Validate(g,out string reason))throw new InvalidOperationException(reason);
        return g;
    }

    static void AddSegment(RoomV12Route r,RoomV12RouteSegment s)
    {
        if(r.NodeIds.Count>0&&r.NodeIds[r.NodeIds.Count-1]!=s.NodeIds[0])
            throw new InvalidOperationException("Route segments are not contiguous.");
        for(int i=r.NodeIds.Count==0?0:1;i<s.NodeIds.Count;i++)r.NodeIds.Add(s.NodeIds[i]);
        r.Segments.Add(s);
    }

    sealed class Builder
    {
        readonly RoomV12Graph g;
        readonly List<int> createdBy=new List<int>();
        public Builder(RoomV12Graph graph){g=graph;}
        int Add(RoomV12NodeType type,int door=-1)
        {
            int id=g.Nodes.Count;
            g.Nodes.Add(new RoomV12Node{Id=id,Type=type,DoorIndex=door,
                Seed=SeedUtility.Derive(g.Seed,id)});
            createdBy.Add(g.Growth.Count);return id;
        }
        void Edge(int a,int b)
        {
            g.Edges.Add(new RoomV12Edge{A=a,B=b,Seed=SeedUtility.Edge(g.Seed,a,b)});
            g.Nodes[a].Degree++;g.Nodes[b].Degree++;
        }
        public int Seed(RoomV12NodeType type,int door)
        {
            int id=Add(type,door);
            var step=new RoomV12Growth{Kind=RoomV12GrowthKind.Seed};
            step.NodeIds.Add(id);g.Growth.Add(step);return id;
        }
        RoomV12Growth Begin(int from,RoomV12GrowthKind kind)
        {
            var step=new RoomV12Growth{Kind=kind};
            step.NodeIds.Add(from);step.DependencyStepIds.Add(createdBy[from]);return step;
        }
        int Append(RoomV12Growth step,RoomV12NodeType type,int door=-1)
        {
            int id=Add(type,door);Edge(step.NodeIds[step.NodeIds.Count-1],id);
            step.NodeIds.Add(id);return id;
        }
        public int Extend(int from,int count,RoomV12NodeType? end,int door)
        {
            if(count==0&&!end.HasValue)return from;
            var step=Begin(from,g.Nodes[from].Degree>=1&&g.Nodes[from].Type==RoomV12NodeType.Area?
                RoomV12GrowthKind.Branch:RoomV12GrowthKind.Extend);
            for(int i=0;i<count;i++)Append(step,RoomV12NodeType.Area);
            if(end.HasValue)Append(step,end.Value,door);
            g.Growth.Add(step);return step.NodeIds[step.NodeIds.Count-1];
        }
        public void Join(int from,int target,int count)
        {
            var step=Begin(from,RoomV12GrowthKind.Join);
            if(!step.DependencyStepIds.Contains(createdBy[target]))step.DependencyStepIds.Add(createdBy[target]);
            for(int i=0;i<count;i++)Append(step,RoomV12NodeType.Area);
            Edge(step.NodeIds[step.NodeIds.Count-1],target);step.NodeIds.Add(target);
            g.Growth.Add(step);
        }
    }

    static long Key(int a,int b)=>((long)Math.Min(a,b)<<32)|(uint)Math.Max(a,b);
    public static bool Validate(RoomV12Graph g,out string reason)
    {
        reason=null;
        if(g==null||(g.Version!=RoomV12Graph.SchemaVersion&&g.Version!=RoomV12Graph.RouteSchemaVersion)||g.Nodes.Count==0||
            !Supports(g.Topology,g.DoorCount)||
            g.EntryId<0||g.EntryId>=g.Nodes.Count)
        {reason="invalid graph header";return false;}
        int n=g.Nodes.Count,areas=0,starts=0,rewards=0;
        var doors=new HashSet<int>();var degree=new int[n];
        for(int i=0;i<n;i++)
        {
            var node=g.Nodes[i];
            if(node==null||node.Id!=i||node.Seed!=SeedUtility.Derive(g.Seed,i)||
                !Enum.IsDefined(typeof(RoomV12NodeType),node.Type))
            {reason="invalid node";return false;}
            if(node.Type==RoomV12NodeType.Door)
            {
                if(node.DoorIndex<0||node.DoorIndex>=g.DoorCount||!doors.Add(node.DoorIndex))
                {reason="invalid door";return false;}
            }
            else
            {
                if(node.DoorIndex!=-1){reason="unexpected door index";return false;}
                if(node.Type==RoomV12NodeType.Area)areas++;else if(node.Type==RoomV12NodeType.Reward)rewards++;else starts++;
            }
        }
        if(doors.Count!=g.DoorCount||rewards!=g.RewardCount||areas!=g.AreaCount||areas<MinimumAreas(g.Topology,g.DoorCount)||starts!=(g.DoorCount<2?1:0)||
            g.Nodes[g.EntryId].Type!=(g.DoorCount<2?RoomV12NodeType.Start:RoomV12NodeType.Door))
        {reason="node count or entry mismatch";return false;}
        var edges=new HashSet<long>();
        foreach(var e in g.Edges)
        {
            if(e==null||e.A<0||e.B<0||e.A>=n||e.B>=n||e.A==e.B||
                !edges.Add(Key(e.A,e.B))||e.Seed!=SeedUtility.Edge(g.Seed,e.A,e.B))
            {reason="invalid edge";return false;}
            degree[e.A]++;degree[e.B]++;
        }
        for(int i=0;i<n;i++)if(degree[i]!=g.Nodes[i].Degree||(g.Nodes[i].Type==RoomV12NodeType.Reward&&degree[i]!=1))
        {reason="degree mismatch";return false;}
        int cycles=g.Topology==RoomTopologyType.Ring?1:g.Topology==RoomTopologyType.ChordedRing?2:0;
        if(edges.Count-n+1!=cycles){reason="cycle count mismatch";return false;}
        int hubs=0,maxDegree=0;
        foreach(var node in g.Nodes)
        {
            maxDegree=Math.Max(maxDegree,node.Degree);
            if(node.Type==RoomV12NodeType.Area&&node.Degree>=3)hubs++;
        }
        if((g.Topology==RoomTopologyType.Separate||g.Topology==RoomTopologyType.Ring)&&maxDegree>2)
        {reason="unexpected branch";return false;}
        if((g.Topology==RoomTopologyType.Convergence&&(maxDegree!=g.HubDegree||hubs!=1))||
            (g.Topology==RoomTopologyType.Branching&&hubs!=2))
        {reason="invalid junction";return false;}
        if(g.Topology==RoomTopologyType.ChordedRing&&hubs!=2)
        {reason="invalid chord junctions";return false;}
        // Replay the growth program. Every new node is introduced once and
        // every Join must end on an already realized node.
        var owner=new Dictionary<int,int>();var replayEdges=new HashSet<long>();
        var replayDegree=new int[n];
        for(int s=0;s<g.Growth.Count;s++)
        {
            var step=g.Growth[s];
            if(step==null||step.NodeIds.Count==0||!Enum.IsDefined(typeof(RoomV12GrowthKind),step.Kind))
            {reason="invalid growth";return false;}
            foreach(int id in step.NodeIds)if(id<0||id>=n)
            {reason="growth index";return false;}
            int from=step.NodeIds[0],last=step.NodeIds[step.NodeIds.Count-1];
            if(s==0)
            {
                if(step.Kind!=RoomV12GrowthKind.Seed||step.NodeIds.Count!=1||from!=(g.Version==RoomV12Graph.RouteSchemaVersion?g.GrowthRootId:g.EntryId)||
                    step.DependencyStepIds.Count!=0)
                {reason="invalid seed step";return false;}
                owner.Add(from,s);continue;
            }
            if(step.Kind==RoomV12GrowthKind.Seed||step.NodeIds.Count<2||!owner.ContainsKey(from))
            {reason="growth from unrealized node";return false;}
            bool join=step.Kind==RoomV12GrowthKind.Join;
            if(join&&(from==last||!owner.ContainsKey(last)))
            {reason="invalid join target";return false;}
            var deps=new HashSet<int>{owner[from]};
            if(join)deps.Add(owner[last]);
            if(step.DependencyStepIds.Count!=deps.Count||!deps.SetEquals(step.DependencyStepIds))
            {reason="invalid dependencies";return false;}
            if(!join)
            {
                var expected=g.Nodes[from].Type==RoomV12NodeType.Area&&replayDegree[from]>=1?
                    RoomV12GrowthKind.Branch:RoomV12GrowthKind.Extend;
                if(step.Kind!=expected){reason="growth kind mismatch";return false;}
            }
            for(int i=1;i<step.NodeIds.Count;i++)
            {
                int id=step.NodeIds[i],prior=step.NodeIds[i-1];
                if(!(join&&i==step.NodeIds.Count-1))
                {
                    if(owner.ContainsKey(id)){reason="duplicate growth node";return false;}
                    owner.Add(id,s);
                }
                long key=Key(prior,id);
                if(!edges.Contains(key)||!replayEdges.Add(key))
                {reason="growth edge mismatch";return false;}
                replayDegree[prior]++;replayDegree[id]++;
            }
        }
        if(owner.Count!=n||!edges.SetEquals(replayEdges))
        {reason="incomplete growth replay";return false;}
        if(g.Version==RoomV12Graph.RouteSchemaVersion&&!ValidateRoutes(g,edges,out reason))return false;
        return true;
    }

    static bool ValidateRoutes(RoomV12Graph g,HashSet<long> edges,out string reason)
    {
        reason="invalid route metadata";
        if(g.GrowthRootId<0||g.GrowthRootId>=g.Nodes.Count||g.Routes==null||g.Routes.Count==0)return false;
        int n=g.Nodes.Count;
        var membership=new HashSet<int>[n];for(int i=0;i<n;i++)membership[i]=new HashSet<int>();
        var covered=new HashSet<long>();var owned=new HashSet<int>();
        for(int i=0;i<g.Routes.Count;i++)
        {
            var r=g.Routes[i];
            if(r==null||r.Id!=i||!Enum.IsDefined(typeof(RoomV12RouteKind),r.Kind)||r.NodeIds==null||
                r.NodeIds.Count==0||r.Segments==null||r.Segments.Count==0||r.Closed!=(r.Kind==RoomV12RouteKind.Cycle))return false;
            var ids=new HashSet<int>();var reconstructed=new List<int>();
            for(int j=0;j<r.NodeIds.Count;j++)
            {
                int id=r.NodeIds[j];
                if(id<0||id>=n||!ids.Add(id))return false;
                membership[id].Add(i);
                if(j>0){long key=Key(r.NodeIds[j-1],id);if(!edges.Contains(key))return false;covered.Add(key);}
            }
            if(r.Closed)
            {
                long key=Key(r.NodeIds[0],r.NodeIds[r.NodeIds.Count-1]);
                if(!edges.Contains(key))return false;covered.Add(key);
            }
            foreach(var s in r.Segments)
            {
                if(s==null||s.NodeIds==null||s.NodeIds.Count==0||s.AddedAreaIds==null||
                    s.MinimumAreas<0||s.SampledAreas<s.MinimumAreas||s.ActualAreas<s.MinimumAreas||
                    s.ActualAreas>s.SampledAreas||double.IsNaN(s.PreferredAreas)||double.IsInfinity(s.PreferredAreas)||s.PreferredAreas<0)return false;
                if(reconstructed.Count>0&&reconstructed[reconstructed.Count-1]!=s.NodeIds[0])return false;
                for(int j=reconstructed.Count==0?0:1;j<s.NodeIds.Count;j++)reconstructed.Add(s.NodeIds[j]);
                var segmentIds=new HashSet<int>(s.NodeIds);
                foreach(int id in s.AddedAreaIds)
                    if(id<0||id>=n||!segmentIds.Contains(id)||g.Nodes[id].Type!=RoomV12NodeType.Area||!owned.Add(id))return false;
            }
            if(r.Closed)
            {
                if(reconstructed.Count<2||reconstructed[0]!=reconstructed[reconstructed.Count-1])return false;
                reconstructed.RemoveAt(reconstructed.Count-1);
            }
            if(reconstructed.Count!=r.NodeIds.Count)return false;
            for(int j=0;j<reconstructed.Count;j++)if(reconstructed[j]!=r.NodeIds[j])return false;
        }
        if(!covered.SetEquals(edges))return false;
        int core=0;
        for(int i=0;i<n;i++)
        {
            var node=g.Nodes[i];
            if(node.RouteIds==null||node.RouteIds.Count==0||node.RouteIds.Count!=membership[i].Count||
                !membership[i].SetEquals(node.RouteIds)||node.IsHub!=(node.Type==RoomV12NodeType.Area&&node.Degree>=3))return false;
            if(node.Type==RoomV12NodeType.Area&&!owned.Contains(i))
            {
                if(!node.IsHub||(g.Topology!=RoomTopologyType.Convergence&&g.Topology!=RoomTopologyType.Branching))return false;
                core++;
            }
        }
        if(core!=(g.Topology==RoomTopologyType.Convergence?1:g.Topology==RoomTopologyType.Branching?2:0)||
            core+owned.Count!=g.AreaCount)return false;
        if(g.Topology==RoomTopologyType.Convergence||g.Topology==RoomTopologyType.Branching)
        {
            if(!g.Nodes[g.GrowthRootId].IsHub||g.GrowthRootId==g.EntryId||
                g.Routes.Count!=g.HubDegree+(g.Topology==RoomTopologyType.Branching?1:0))return false;
            for(int i=0;i<g.Routes.Count;i++)
            {
                var r=g.Routes[i];var expected=g.Topology==RoomTopologyType.Convergence?RoomV12RouteKind.Radial:
                    i==0?RoomV12RouteKind.Connector:RoomV12RouteKind.Branch;
                if(r.Kind!=expected||r.Segments.Count!=1||!g.Nodes[r.NodeIds[0]].IsHub)return false;
                bool connector=r.Kind==RoomV12RouteKind.Connector;
                if(connector?!g.Nodes[r.NodeIds[r.NodeIds.Count-1]].IsHub:
                    g.Nodes[r.NodeIds[r.NodeIds.Count-1]].Type==RoomV12NodeType.Area)return false;
            }
        }
        else
        {
            if(g.GrowthRootId!=g.EntryId)return false;
            int count=g.Topology==RoomTopologyType.ChordedRing?2:1;
            if(g.Routes.Count!=count||g.Routes[0].Kind!=(g.Topology==RoomTopologyType.Separate?RoomV12RouteKind.Main:RoomV12RouteKind.Cycle))return false;
        }
        if(g.Topology==RoomTopologyType.ChordedRing)
        {
            var outer=g.Routes[0];var chord=g.Routes[1];
            if(chord.Kind!=RoomV12RouteKind.Shortcut||chord.NodeIds.Count<3||chord.Segments.Count!=1)return false;
            int a=outer.NodeIds.IndexOf(chord.NodeIds[0]),b=outer.NodeIds.IndexOf(chord.NodeIds[chord.NodeIds.Count-1]);
            if(a<0||b<0||a==b||!g.Nodes[outer.NodeIds[a]].IsHub||!g.Nodes[outer.NodeIds[b]].IsHub)return false;
            for(int j=1;j<chord.NodeIds.Count-1;j++)if(g.Nodes[chord.NodeIds[j]].RouteIds.Count!=1)return false;
            int shortest=Math.Abs(a-b);shortest=Math.Min(shortest,outer.NodeIds.Count-shortest);
            if(g.OuterShortestEdges!=shortest||g.ShortcutEdges!=chord.NodeIds.Count-1||g.ShortcutEdges>=shortest)return false;
        }
        else if(g.OuterShortestEdges!=0||g.ShortcutEdges!=0)return false;
        reason=null;return true;
    }
}

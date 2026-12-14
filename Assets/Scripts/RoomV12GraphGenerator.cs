using System;
using System.Collections.Generic;

// V12 logical contract. No Unity, coordinates, platform count or terrain shape.
// A nonterminal Area is one future combat-area ownership unit.
public enum RoomV12NodeType { Start, Door, Area, Reward }
public enum RoomV12GrowthKind { Seed, Extend, Branch, Join }

[Serializable]
public sealed class RoomV12Node
{
    public int Id, Seed, Degree;
    public RoomV12NodeType Type;
    public int DoorIndex=-1;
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
    public int Version=SchemaVersion;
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
        if(g==null||g.Version!=RoomV12Graph.SchemaVersion||g.Nodes.Count==0||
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
                if(step.Kind!=RoomV12GrowthKind.Seed||step.NodeIds.Count!=1||from!=g.EntryId||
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
        return true;
    }
}

using System;
using System.Collections.Generic;
using System.Linq;

// Each node owns one cell. Reserve the entire graph before generating solids.
internal sealed class RoomV13Reservation
{
    public readonly (int x,int y)[] Cells;
    public readonly Dictionary<(int,int),int> Banks=new Dictionary<(int,int),int>();
    public int Width,Height;
    readonly List<int>[] neighbors;
    readonly int[,] dist;
    readonly List<int> order=new List<int>();
    readonly bool[] used;
    readonly HashSet<(int,int)> occupied=new HashSet<(int,int)>();
    int fuel;
    readonly int seed;

    public RoomV13Reservation(RoomV12Graph graph,V13TerrainPolicy policy)
    {
        seed=graph.Seed;
        int n=graph.Nodes.Count;
        Cells=new (int,int)[n];used=new bool[n];dist=new int[n,n];
        neighbors=Enumerable.Range(0,n).Select(i=>new List<int>()).ToArray();
        foreach(var edge in graph.Edges)
        {neighbors[edge.A].Add(edge.B);neighbors[edge.B].Add(edge.A);}
        for(int i=0;i<n;i++)
        for(int j=0;j<n;j++) dist[i,j]=i==j ? 0 : neighbors[i].Contains(j) ? 1 : n;
        for(int k=0;k<n;k++)
        for(int i=0;i<n;i++)
        for(int j=0;j<n;j++) dist[i,j]=Math.Min(dist[i,j],dist[i,k]+dist[k,j]);
        foreach(var route in graph.Routes.OrderByDescending(r=>r.Kind==RoomV12RouteKind.Shortcut))
            foreach(int id in route.NodeIds) if(!order.Contains(id)) order.Add(id);
        if(graph.Topology==RoomTopologyType.Branching || graph.Topology==RoomTopologyType.Convergence)
        {
            order.Clear();order.Add(graph.GrowthRootId);
            for(int k=0;k<order.Count;k++)
                foreach(int v in neighbors[order[k]]) if(!order.Contains(v)) order.Add(v);
        }
        while(order.Count<n)
        {
            int pick=order.FindIndex(a=>neighbors[a].Exists(b=>!order.Contains(b)));
            if(pick<0) throw new InvalidOperationException("Disconnected routes");
            order.Add(neighbors[order[pick]].Find(b=>!order.Contains(b)));
        }
        // A chord may precede the first node listed on the outer cycle.
        for(int i=1;i<n;i++)
        {
            int j=i;
            while(!neighbors[order[j]].Exists(b=>order.IndexOf(b)<i)) j++;
            int id=order[j];order.RemoveAt(j);order.Insert(i,id);
        }
        for(int attempt=0;attempt<8;attempt++)
        {
            double area=n/policy.RouteOccupancy;
            Width=Math.Max(3,(int)Math.Ceiling(Math.Sqrt(area*policy.RoomAspect)))+attempt/2;
            Height=Math.Max(3,(int)Math.Ceiling(area/Width))+attempt/2;
            fuel=30000;
            if(Search(0,attempt)) return;
        }
        throw new InvalidOperationException("No contiguous reservation for seed "+seed);
    }

    static int Distance((int x,int y) a,(int x,int y) b)=>Math.Max(Math.Abs(a.x-b.x),Math.Abs(a.y-b.y));

    bool Search(int index,int attempt)
    {
        if(--fuel<0) return false;
        if(index==order.Count) return AssignBanks();
        int id=order[index],parent=neighbors[id].Find(i=>used[i]);
        var origin=index==0 ? (x:Width/2,y:Height/2) : Cells[parent];
        var choices=new List<(int x,int y,double score)>();
        int radius=index==0 ? Math.Max(Width,Height) : 1;
        var rng=new SeededRandom(SeedUtility.Attempt(seed,index+attempt*order.Count));
        for(int x=Math.Max(0,origin.x-radius);x<=Math.Min(Width-1,origin.x+radius);x++)
        for(int y=Math.Max(0,origin.y-radius);y<=Math.Min(Height-1,origin.y+radius);y++)
        {
            if(occupied.Contains((x,y))) continue;
            bool fits=true;
            double score=rng.NextDouble()*.55;
            for(int k=0;k<index;k++)
            {
                int prev=order[k],d=Distance((x,y),Cells[prev]);
                if(d>dist[id,prev]){fits=false;break;}
                if(d==1 && dist[id,prev]>1) score-=1;
                if(dist[id,prev]==2) score+=.4*d;
            }
            if(!fits) continue;
            if(index==0 && neighbors[id].Count>=3) score-=Distance((x,y),origin);
            if(index>0 && x!=origin.x && y!=origin.y) score+=.2;
            choices.Add((x,y,score));
        }
        foreach(var c in choices.OrderByDescending(c=>c.score))
        {
            Cells[id]=(c.x,c.y);occupied.Add(Cells[id]);used[id]=true;
            if((index==0 || AssignBanks()) && Search(index+1,attempt)) return true;
            used[id]=false;occupied.Remove(Cells[id]);
            if(fuel<0) break;
        }
        return false;
    }

    // Opposing shelves cannot occupy the same horizontal bank at a seam.
    bool AssignBanks()
    {
        Banks.Clear();
        var seams=new HashSet<(int,int,int,int)>();
        var pairs=new List<(int a,int b)>();
        foreach(int a in order)
        foreach(int b in neighbors[a]) if(used[a] && used[b] && Cells[a].y<Cells[b].y) pairs.Add((a,b));
        foreach(var pair in pairs.OrderBy(p=>Cells[p.a].x==Cells[p.b].x))
        {
            int a=pair.a,b=pair.b;
            var u=Cells[a];var v=Cells[b];
            int d=v.x-u.x;
            bool Free(int side)=>!seams.Contains((u.x,u.y,side,-1))&&!seams.Contains((v.x,u.y,-side,1));
            if(d==0) d=Free(1) ? 1 : -1;
            if(!Free(d)) return false;
            seams.Add((u.x,u.y,d,1));seams.Add((v.x,u.y,-d,-1));
            Banks[(a,b)]=d;Banks[(b,a)]=-d;
        }
        return true;
    }
}

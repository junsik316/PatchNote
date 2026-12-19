using System;
using System.Collections.Generic;

public sealed class V13PlacedArea
{
    public V13Area Area;
    public int X, YQ;
    public bool Terminal => Area.Role==RoomV13GameplayRole.Terminal;
    public string Label => Terminal ? $"T{Area.NodeId}" : $"A{Area.NodeId}  {Area.Role}";

    // World here means room coordinates, before the Unity preview offset.
    public V13Box Footprint()
    {
        double x0=double.MaxValue,y0=double.MaxValue,x1=double.MinValue,y1=double.MinValue;
        foreach(var b in Area.Solids)
        {
            x0=Math.Min(x0,b.Left);x1=Math.Max(x1,b.Right);
            y0=Math.Min(y0,b.Bottom);y1=Math.Max(y1,b.Top);
        }
        return World(new V13Box(x0,y0,x1,y1));
    }

    public V13Box World(V13Box local) => local.Offset(X,YQ*.25);
}

public sealed class V13Crossing
{
    public int FromNode, ToNode;
    public V13Platform Bridge;
    public V13Flight Forward, Reverse;
    public double Cost => Bridge!=null ? 0 : Math.Max(Forward.Cost,Reverse.Cost);
}

// Physical room or isolated path. Crossings reference logical node IDs,
// never positions in Areas (a hub can be reached from several directions).
public sealed class RoomV13TerrainRoute
{
    public readonly List<V13PlacedArea> Areas=new List<V13PlacedArea>();
    public readonly List<V13Crossing> Crossings=new List<V13Crossing>();
    public readonly List<V13Box> Solids=new List<V13Box>();
    public int EntryIndex=-1, GrowthRootIndex=-1;

    // Use actual terrain rather than an enclosing rectangle in stacked rooms.
    public V13PlacedArea NearestArea(double x,double y)
    {
        V13PlacedArea nearest=null;
        double best=double.PositiveInfinity;
        foreach(var a in Areas)
            foreach(var local in a.Area.Solids)
            {
                var b=a.World(local);
                double dx=Math.Max(0,Math.Max(b.Left-x,x-b.Right));
                double dy=Math.Max(0,Math.Max(b.Bottom-y,y-b.Top));
                double d=dx*dx+dy*dy;
                if(d<best){best=d;nearest=a;}
            }
        return nearest;
    }

    public static RoomV13TerrainRoute Build(RoomV13CompositionResult room,IReadOnlyList<int> ids,
        V13Motion body,V13TerrainPolicy policy)
        => BuildStrip(room,ids,body,policy,-1,-1,null);

    internal static RoomV13TerrainRoute BuildStrip(RoomV13CompositionResult room,IReadOnlyList<int> ids,
        V13Motion body,V13TerrainPolicy policy,int left,int right,IReadOnlyDictionary<int,double> junctions)
    {
        if(room==null || room.Graph==null || room.AuthoredBoss)
            throw new ArgumentException("A generated non-boss room is required.");
        if(ids==null || ids.Count==0) throw new ArgumentException("Empty path.");
        var growth=new RoomV13AreaGrowth(body,policy);
        var solver=new RoomV13Jump(body,policy.HorizontalPower);
        var route=new RoomV13TerrainRoute();
        var seen=new HashSet<int>();
        for(int i=0;i<ids.Count;i++)
        {
            int id=ids[i], prev=i==0 ? left : ids[i-1], next=i+1<ids.Count ? ids[i+1] : right;
            if(!seen.Add(id)) throw new ArgumentException("A module cannot be placed twice.");
            bool jump=i+1<ids.Count && new SeededRandom(SeedUtility.Edge(room.Graph.Seed,id,next)).NextDouble()<policy.PortJumpChance;
            double cost=0;
            bool hub=junctions!=null && junctions.TryGetValue(id,out cost);
            var current=new V13PlacedArea{Area=growth.Generate(room,id,prev,next,jump,hub,cost)};
            if(i>0) route.Attach(route.Areas[i-1],current,solver,policy);
            route.Areas.Add(current);
            foreach(var box in current.Area.Solids) route.Solids.Add(current.World(box));
            if(id==room.Graph.EntryId) route.EntryIndex=i;
            if(id==room.Graph.GrowthRootId) route.GrowthRootIndex=i;
        }
        if(!route.Clear()) throw new InvalidOperationException("Translation invalidated a protected flight.");
        return route;
    }

    void Attach(V13PlacedArea source,V13PlacedArea dest,RoomV13Jump solver,V13TerrainPolicy policy)
    {
        var a=source.Area;
        var b=dest.Area;
        var from=source.World(a.PortTo(b.NodeId).Surface);
        var local=b.PortTo(a.NodeId).Surface;
        var rng=new SeededRandom(SeedUtility.Edge(a.Seed,a.NodeId,b.NodeId));
        var crossing=new V13Crossing{FromNode=a.NodeId,ToNode=b.NodeId};
        // Let a reserved jump absorb a sub-minimum remainder, never a second jump.
        double cap=a.ReservedForExit>0 ? Math.Min(5,Math.Min(a.Remaining,a.ReservedForExit+policy.MinJumpCost)) : 0;
        int dx=(int)(from.Right-local.Left),dyQ=(int)(4*(from.Top-local.Top));
        if(cap>0)
        {
            double best=double.MaxValue;
            int bestX=0,bestY=0;
            // Translation preserves every local height and every internal witness.
            for(int i=0;i<policy.Candidates;i++)
            {
                int maxQ=solver.MaxRiseQ(cap);
                int riseQ=(i%2==0 ? 1 : -1)*Math.Min(maxQ,(i+1)/2);
                int gap=solver.SuggestGap(cap,riseQ,true);
                if(gap==0) continue;
                var target=local.Offset(dx+gap,(dyQ+riseQ)*.25);
                if(!solver.TryCross(from,target,Solids,out var f) || !solver.TryCross(target,from,Solids,out var r)) continue;
                double cost=Math.Max(f.Cost,r.Cost);
                if(cost>cap || cost<policy.MinJumpCost || cap-cost>=best) continue;
                var fresh=new List<V13Box>();
                foreach(var box in b.Solids) fresh.Add(box.Offset(dx+gap,(dyQ+riseQ)*.25));
                if(!f.Clear(fresh) || !r.Clear(fresh)) continue;
                best=cap-cost; bestX=dx+gap; bestY=dyQ+riseQ;
                crossing.Forward=f; crossing.Reverse=r;
            }
            if(crossing.Forward!=null)
            {
                dest.X=bestX; dest.YQ=bestY;
                a.Spent+=crossing.Cost;
            }
        }
        if(crossing.Forward==null)
        {
            int width=rng.Next(policy.BridgeMin,policy.BridgeMax+1);
            dest.X=dx+width; dest.YQ=dyQ;
            crossing.Bridge=V13Platform.Flat(V13PlatformKind.Bridge,width,(int)from.Right,(int)(from.Top*4));
            crossing.Bridge.AddSolids(Solids);
        }
        a.ReservedForExit=0;
        a.GrowthLimited=a.Remaining>=policy.MinJumpCost;
        Crossings.Add(crossing);
    }

    public bool Clear()
    {
        foreach(var crossing in Crossings)
            if(crossing.Bridge==null && (!crossing.Forward.Clear(Solids) || !crossing.Reverse.Clear(Solids)))
                return false;
        foreach(var placed in Areas)
            foreach(var link in placed.Area.Links)
                if(link.Forward!=null && (!Clear(placed,link.Forward) || !Clear(placed,link.Reverse))) return false;
        return true;
    }

    bool Clear(V13PlacedArea placed,V13Flight flight)
    {
        foreach(var local in flight.Sweep)
        {
            var world=placed.World(local);
            foreach(var solid in Solids) if(world.Overlaps(solid)) return false;
        }
        return true;
    }
}

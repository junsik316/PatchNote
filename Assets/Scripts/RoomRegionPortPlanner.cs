using System;
using System.Collections.Generic;
using UnityEngine;

// Allocate landing windows before physical terrain exists. SharedLanding
// means a common candidate window, not a verified platform or movement link.
public static class RoomRegionPortPlanner
{
    public static void Reset(RoomSpatialHierarchy hierarchy)
    {
        hierarchy.SharedTerrainCandidates.Clear();
        hierarchy.SharedPortPairs=hierarchy.SeparatePortPairs=hierarchy.UnresolvedPortPairs=0;
        foreach(var r in hierarchy.Regions)foreach(var p in r.Ports)
        {
            p.Kind=RoomSpatialHierarchy.PortKind.Unresolved;
            p.ConnectionId=-1;p.LandingArea=default(RectInt);
            p.ApproachDirection=Vector2.zero;p.ReusesLandingSpace=false;
            p.PhysicalNodeIds.Clear();
        }
    }

    public static void Allocate(RoomSpatialHierarchy hierarchy,int headClearance)
    {
        if(hierarchy==null)throw new ArgumentNullException(nameof(hierarchy));
        if(hierarchy.PhysicalNodes.Count!=0||hierarchy.Links.Count!=0)
            throw new InvalidOperationException("Allocate ports before terrain realization.");
        Reset(hierarchy);
        var byId=new Dictionary<int,RoomSpatialHierarchy.SpatialRegion>();
        var regions=new List<RoomSpatialHierarchy.SpatialRegion>(hierarchy.Regions);
        regions.Sort((a,b)=>a.Id.CompareTo(b.Id));
        foreach(var r in regions)
        {
            if(r.Demand==null||r.Cells.Count==0)
                throw new InvalidOperationException("Resolve region space before allocating ports.");
            byId.Add(r.Id,r);
        }
        int connection=0;
        foreach(var a in regions)
        {
            var ports=new List<RoomSpatialHierarchy.RegionPort>(a.Ports);
            ports.Sort((x,y)=>x.TargetRegionId.CompareTo(y.TargetRegionId));
            foreach(var pa in ports)
            {
                if(pa.TargetRegionId<=a.Id)continue;
                var b=byId[pa.TargetRegionId];
                var pb=b.Ports.Find(p=>p.TargetRegionId==a.Id);
                if(pb==null)throw new InvalidOperationException("Missing reciprocal region port.");
                pa.ConnectionId=pb.ConnectionId=connection++;
                int height=Mathf.Max(2,headClearance+1);
                int wa=Mathf.Max(a.Demand.MinimumLandingWidth,a.Demand.PortLandingWidth);
                int wb=Mathf.Max(b.Demand.MinimumLandingWidth,b.Demand.PortLandingWidth);
                if(!a.SharedWindowFeasible||!b.SharedWindowFeasible)
                {hierarchy.UnresolvedPortPairs++;continue;}
                Vector2 ca=a.Cells[0].center,cb=b.Cells[0].center;
                Vector2 direction=cb-ca;
                if(direction.sqrMagnitude<.001f)direction=Vector2.right;
                pa.ApproachDirection=direction.normalized;
                pb.ApproachDirection=-pa.ApproachDirection;
                // Door/start bindings remain independent physical terminals.
                bool mayShare=!Terminal(a)&&!Terminal(b);
                RectInt best=default(RectInt);float bestCost=float.PositiveInfinity;
                if(mayShare)
                foreach(var ac in a.Cells)foreach(var bc in b.Cells)
                {
                    var overlap=RoomRegionOverlapPlanner.Intersect(ac,bc);
                    int width=Mathf.Max(wa,wb);
                    if(!Fits(overlap,width,height))continue;
                    foreach(var candidate in Candidates(overlap,width,height,(ca+cb)*.5f))
                    {
                        float cost=LandingCost(a,candidate,cb)+LandingCost(b,candidate,ca);
                        // Reuse one landing for multiple ports only as an
                        // explicit candidate; prefer independent windows.
                        if(cost<bestCost){bestCost=cost;best=candidate;}
                    }
                }
                if(best.width>0)
                {
                    Set(a,pa,best,RoomSpatialHierarchy.PortKind.SharedLanding);
                    Set(b,pb,best,RoomSpatialHierarchy.PortKind.SharedLanding);
                    hierarchy.SharedPortPairs++;continue;
                }
                bool foundA=Choose(a,wa,height,cb,out var landingA);
                bool foundB=Choose(b,wb,height,ca,out var landingB);
                if(!foundA||!foundB){hierarchy.UnresolvedPortPairs++;continue;}
                Set(a,pa,landingA,RoomSpatialHierarchy.PortKind.SeparateLanding);
                Set(b,pb,landingB,RoomSpatialHierarchy.PortKind.SeparateLanding);
                hierarchy.SeparatePortPairs++;
            }
        }
        // Mark both participants in any reused window, not just the last
        // port assigned. Future physical realization must check capacity.
        foreach(var r in regions)
        for(int i=0;i<r.Ports.Count;i++)for(int j=i+1;j<r.Ports.Count;j++)
        {
            var a=r.Ports[i];var b=r.Ports[j];
            if(a.Kind==RoomSpatialHierarchy.PortKind.Unresolved||b.Kind==RoomSpatialHierarchy.PortKind.Unresolved)continue;
            if(a.LandingArea.Overlaps(b.LandingArea))a.ReusesLandingSpace=b.ReusesLandingSpace=true;
        }
    }

    static bool Terminal(RoomSpatialHierarchy.SpatialRegion r)
        =>r.Role==TerrainNodeRole.Door||r.Role==TerrainNodeRole.Start;

    static bool Fits(RectInt r,int w,int h)=>r.width>=w&&r.height>=h;

    static IEnumerable<RectInt> Candidates(RectInt cell,int w,int h,Vector2 target)
    {
        int maxX=cell.xMax-w,maxY=cell.yMax-h;
        int tx=Mathf.Clamp(Mathf.RoundToInt(target.x-w*.5f),cell.xMin,maxX);
        int ty=Mathf.Clamp(Mathf.RoundToInt(target.y-h*.5f),cell.yMin,maxY);
        var xs=new[]{tx,cell.xMin,maxX,(cell.xMin+maxX)/2};
        var ys=new[]{ty,cell.yMin,maxY,(cell.yMin+maxY)/2};
        var seen=new HashSet<RectInt>();
        foreach(int x in xs)foreach(int y in ys)
        {
            var r=new RectInt(x,y,w,h);
            if(seen.Add(r))yield return r;
        }
    }

    static float LandingCost(RoomSpatialHierarchy.SpatialRegion region,RectInt window,Vector2 target)
    {
        float cost=Vector2.Distance(window.center,target);
        foreach(var p in region.Ports)
        {
            if(p.Kind==RoomSpatialHierarchy.PortKind.Unresolved)continue;
            var overlap=RoomRegionOverlapPlanner.Intersect(window,p.LandingArea);
            cost+=4f*overlap.width*overlap.height;
        }
        return cost;
    }

    static bool Choose(RoomSpatialHierarchy.SpatialRegion region,int width,int height,
        Vector2 target,out RectInt best)
    {
        best=default(RectInt);float cost=float.PositiveInfinity;
        foreach(var cell in region.Cells)
        {
            if(!Fits(cell,width,height))continue;
            foreach(var candidate in Candidates(cell,width,height,target))
            {
                float score=LandingCost(region,candidate,target);
                if(score<cost){cost=score;best=candidate;}
            }
        }
        return best.width>0;
    }

    static void Set(RoomSpatialHierarchy.SpatialRegion region,RoomSpatialHierarchy.RegionPort port,
        RectInt area,RoomSpatialHierarchy.PortKind kind)
    {
        port.LandingArea=area;port.Kind=kind;
    }
}

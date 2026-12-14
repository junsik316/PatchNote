using System;
using System.Collections.Generic;
using UnityEngine;

// Route-level skeleton: solve constrained junctions before ordinary segments.
// Region density and encounter selection are deliberately not part of this pass.
public static class RoomRouteTerrainBuilder
{
    public static bool TryBuild(RoomSpatialHierarchy h,int entry,int seed,int head,int rise,
        Func<int,float> reach,Func<List<RoomMaker.Platform>,List<RoomSpatialHierarchy.PhysicalLink>,bool> exact,
        out List<RoomMaker.Platform> terrain,out string failure)
    {
        terrain=new List<RoomMaker.Platform>();failure=null;
        if(!h.Regions.Exists(r=>r.Id==entry)){failure="missing skeleton entry";return false;}
        if(h.PhysicalNodes.Count!=0||h.Links.Count!=0||reach==null||exact==null)
        {failure="invalid skeleton input";return false;}
        var regions=new List<RoomSpatialHierarchy.SpatialRegion>(h.Regions);
        var byId=new Dictionary<int,RoomSpatialHierarchy.SpatialRegion>();
        foreach(var r in regions)byId.Add(r.Id,r);
        // Include logical sharing and actual corridor overlap. Geometric
        // overlap alone never grants permission to share a physical node.
        var pressure=new Dictionary<int,int>();
        foreach(var r in regions)
        {
            if(r.Cells.Count!=1||!r.SharedWindowFeasible||r.Demand==null)
            {failure="unresolved skeleton region "+r.Id;return false;}
            int count=0;
            foreach(var route in h.Routes)
                if(route.CorridorCells.Exists(c=>c.Overlaps(r.Cells[0])))count++;
            pressure[r.Id]=Mathf.Max(count,r.RouteIds.Count);
        }
        regions.Sort((a,b)=>{
            int c=pressure[b.Id].CompareTo(pressure[a.Id]);if(c!=0)return c;
            c=b.Ports.Count.CompareTo(a.Ports.Count);if(c!=0)return c;
            c=a.Cells[0].width.CompareTo(b.Cells[0].width);return c!=0?c:a.Id.CompareTo(b.Id);
        });
        // A minimal region traversal surface is a candidate, not a required
        // representative: additional surfaces are permitted when necessary.
        // Keep encounter width constraints for compatibility with the current
        // spatial demand planner, but do not allocate enemies here.
        var membership=new List<List<int>>();
        var links=new List<RoomSpatialHierarchy.PhysicalLink>();
        foreach(var r in regions)
        {
            var cell=r.Cells[0];
            int width=Mathf.Max(r.Demand.MinimumLandingWidth,r.Demand.PortLandingWidth);
            bool terminal=r.Role==TerrainNodeRole.Start||r.Role==TerrainNodeRole.Door;
            if(terminal)width=Mathf.Max(width,r.Demand.MinimumWidth);
            if(width>cell.width||cell.height<head+1)
            {terrain.Clear();failure="skeleton capacity "+r.Id;return false;}
            // Reuse compatible existing junction surfaces only when all
            // participating regions are logically adjacent.
            int reused=-1;
            if(!terminal)
            for(int i=0;i<terrain.Count;i++)
            {
                var p=terrain[i];bool compatible=true;
                foreach(int id in membership[i])
                {
                    var other=byId[id];
                    if(other.Role==TerrainNodeRole.Start||other.Role==TerrainNodeRole.Door||
                        !r.Ports.Exists(port=>port.TargetRegionId==id)){compatible=false;break;}
                }
                if(!compatible)continue;
                foreach(var other in regions)
                    if(other.Id!=r.Id&&!membership[i].Contains(other.Id)&&
                        !r.Ports.Exists(port=>port.TargetRegionId==other.Id)&&
                        other.Cells.Exists(c=>c.Overlaps(p.Bounds))){compatible=false;break;}
                if(!compatible)continue;
                var overlap=RoomRegionOverlapPlanner.Intersect(cell,p.Bounds);
                if(overlap.width>=width&&overlap.height>0&&p.position.y+head<cell.yMax)
                {reused=i;break;}
            }
            if(reused>=0){membership[reused].Add(r.Id);continue;}
            RoomMaker.Platform best=null;List<RoomSpatialHierarchy.PhysicalLink> bestLinks=null;
            int bestConnections=-1;float bestGap=float.NegativeInfinity;
            var choices=new List<RoomMaker.Platform>();
            var seen=new HashSet<RectInt>();
            foreach(int w in new[]{width,Mathf.Min(cell.width,Mathf.Max(width,r.Demand.MinimumWidth)),cell.width})
            {
                int xmax=cell.xMax-w,ymax=cell.yMax-head-1;
                var xs=new List<int>{cell.xMin,xmax,(cell.xMin+xmax)/2};
                var ys=new List<int>{cell.yMin,ymax,(cell.yMin+ymax)/2};
                foreach(var port in r.Ports)
                {
                    xs.Add(Mathf.Clamp(port.LandingArea.xMin,cell.xMin,xmax));
                    xs.Add(Mathf.Clamp(port.LandingArea.xMax-w,cell.xMin,xmax));
                    ys.Add(Mathf.Clamp(port.LandingArea.yMin,cell.yMin,ymax));
                }
                foreach(int x in xs)foreach(int y in ys)
                {
                    var p=new RoomMaker.Platform(new Vector2Int(x+w/2,y),w,
                        r.Role==TerrainNodeRole.Door?RoomMaker.Platform.PlatformType.Door:RoomMaker.Platform.PlatformType.Normal,
                        1,RoomMaker.PlatformShape.Solid,SeedUtility.Derive(seed,terrain.Count));
                    p.surfaceOffsets=new int[w];
                    if(seen.Add(p.Bounds)&&Fits(p,r,regions,terrain,head))choices.Add(p);
                }
            }
            // Rank cheaply before exact validation, with a bounded budget.
            var currentTerrain=terrain;
            choices.Sort((a,b)=>Score(b,r,currentTerrain,membership,rise,reach).CompareTo(Score(a,r,currentTerrain,membership,rise,reach)));
            int tries=0;
            foreach(var p in choices)
            {
                if(tries++>=24)break;
                var geometry=new List<RoomMaker.Platform>(terrain){p};
                if(links.Count>0&&!exact(geometry,links))continue;
                var accepted=new List<RoomSpatialHierarchy.PhysicalLink>(links);
                int connections=0;float gap=0;
                for(int i=0;i<terrain.Count;i++)
                {
                    if(!membership[i].Exists(id=>r.Ports.Exists(port=>port.TargetRegionId==id))||
                        !Reach(p,terrain[i],rise,reach))continue;
                    var edge=new RoomSpatialHierarchy.PhysicalLink{A=i,B=terrain.Count};
                    accepted.Add(edge);
                    if(!exact(geometry,accepted)){accepted.RemoveAt(accepted.Count-1);continue;}
                    connections++;gap+=Gap(p,terrain[i]);
                }
                if(connections>bestConnections||(connections==bestConnections&&gap>bestGap))
                {best=p;bestLinks=accepted;bestConnections=connections;bestGap=gap;}
            }
            if(best==null){terrain.Clear();failure="skeleton junction "+r.Id;return false;}
            terrain.Add(best);membership.Add(new List<int>{r.Id});links=bestLinks;
        }
        // Keep entry physical index zero for existing consumers.
        int first=membership.FindIndex(m=>m.Contains(entry));
        if(first>0)
        {
            var p=terrain[first];terrain.RemoveAt(first);terrain.Insert(0,p);
            var m=membership[first];membership.RemoveAt(first);membership.Insert(0,m);
            foreach(var e in links)
            {
                int a=e.A==first?0:e.A<first?e.A+1:e.A;
                int b=e.B==first?0:e.B<first?e.B+1:e.B;
                e.A=Mathf.Min(a,b);e.B=Mathf.Max(a,b);
            }
        }
        // Publish only after all surfaces are staged. Ports bind to a
        // traversal surface in their region; original landing windows remain
        // planning preferences for this route-level pass.
        for(int i=0;i<terrain.Count;i++)
        {
            var n=new RoomSpatialHierarchy.PhysicalNode{Id=i,SavedPlatformIndex=i};
            n.RegionIds.AddRange(membership[i]);terrain[i].terrainRegionIds.AddRange(membership[i]);
            h.PhysicalNodes.Add(n);
            foreach(int id in membership[i])
            {
                var r=byId[id];r.PhysicalNodeIds.Add(i);
                foreach(var port in r.Ports)port.PhysicalNodeIds.Add(i);
                if(id==entry)h.EntryPhysicalId=i;
            }
        }
        h.Links.AddRange(links);
        // Existing network search fills corridor gaps, preserving all
        // accepted edges via the exact callback. No extra density terrain.
        return RoomRegionNetworkBuilder.TryConnect(h,terrain,seed,head,rise,reach,48,out failure,exact);
    }

    static float Score(RoomMaker.Platform p,RoomSpatialHierarchy.SpatialRegion r,
        List<RoomMaker.Platform> terrain,List<List<int>> membership,int rise,Func<int,float> reach)
    {
        float score=0;
        for(int i=0;i<terrain.Count;i++)
        {
            if(!membership[i].Exists(id=>r.Ports.Exists(port=>port.TargetRegionId==id)))continue;
            float gap=Gap(p,terrain[i]);
            score+=Reach(p,terrain[i],rise,reach)?1000+gap:-gap;
        }
        foreach(var port in r.Ports)
            if(p.Bounds.xMin<=port.LandingArea.xMin&&p.Bounds.xMax>=port.LandingArea.xMax&&
                p.position.y>=port.LandingArea.yMin&&p.position.y<port.LandingArea.yMax)score+=10;
        return score;
    }
    static float Gap(RoomMaker.Platform a,RoomMaker.Platform b)
    {
        float x=Mathf.Max(0,Mathf.Max(a.Bounds.xMin-b.Bounds.xMax,b.Bounds.xMin-a.Bounds.xMax));
        float y=a.position.y-b.position.y;return Mathf.Sqrt(x*x+y*y);
    }
    static bool Reach(RoomMaker.Platform a,RoomMaker.Platform b,int rise,Func<int,float> reach)
    {
        int dy=b.position.y-a.position.y;
        float x=Mathf.Max(0,Mathf.Max(a.Bounds.xMin-b.Bounds.xMax,b.Bounds.xMin-a.Bounds.xMax));
        return Mathf.Abs(dy)<=rise&&x+1<=Mathf.Min(reach(dy),reach(-dy));
    }
    static bool Fits(RoomMaker.Platform p,RoomSpatialHierarchy.SpatialRegion r,
        List<RoomSpatialHierarchy.SpatialRegion> regions,List<RoomMaker.Platform> terrain,int head)
    {
        var b=p.Bounds;var clearance=new RectInt(b.xMin,b.yMin,b.width,b.height+head);
        foreach(var other in regions)
            if(other.Id!=r.Id&&!r.Ports.Exists(port=>port.TargetRegionId==other.Id)&&
                other.Cells.Exists(c=>c.Overlaps(b)))return false;
        foreach(var q in terrain)
        {
            var o=q.Bounds;var space=new RectInt(o.xMin,o.yMin,o.width,o.height+head);
            if(clearance.Overlaps(o)||space.Overlaps(b))return false;
        }
        return true;
    }
}

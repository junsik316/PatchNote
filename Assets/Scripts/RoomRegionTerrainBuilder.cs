using System;
using System.Collections.Generic;
using UnityEngine;

// v11 first physical realization. All coordinates remain in planning space.
// No legacy representative, room mutation, or asserted jump link is used.
// A failed build is transactional: the hierarchy is left unrealized.
public static class RoomRegionTerrainBuilder
{
    sealed class Draft
    {
        public RoomMaker.Platform Platform;
        public List<int> Regions=new List<int>();
        public int Owner=-1;
    }

    public static bool TryBuild(RoomSpatialHierarchy hierarchy,int entryRegionId,int seed,
        int headClearance,out List<RoomMaker.Platform> terrain,out string failure)
    {
        if(hierarchy==null)throw new ArgumentNullException(nameof(hierarchy));
        terrain=new List<RoomMaker.Platform>();failure=null;
        if(hierarchy.PhysicalNodes.Count!=0||hierarchy.Links.Count!=0)
        {failure="hierarchy already realized";return false;}
        var drafts=new List<Draft>();
        var regions=new List<RoomSpatialHierarchy.SpatialRegion>(hierarchy.Regions);
        regions.Sort((a,b)=>a.Id.CompareTo(b.Id));
        var byId=new Dictionary<int,RoomSpatialHierarchy.SpatialRegion>();
        foreach(var r in regions)
        {
            byId.Add(r.Id,r);
            if(!r.SharedWindowFeasible||r.Demand==null||r.Cells.Count!=1)
            {failure="unresolved region "+r.Id;return false;}
            foreach(var port in r.Ports)
                if(port.Kind==RoomSpatialHierarchy.PortKind.Unresolved)
                {failure="unresolved port "+r.Id;return false;}
        }
        if(!byId.ContainsKey(entryRegionId)){failure="missing entry region";return false;}
        int head=Mathf.Max(1,headClearance);
        var candidates=new List<RoomSpatialHierarchy.SharedTerrainCandidate>(hierarchy.SharedTerrainCandidates);
        candidates.Sort((a,b)=>
        {
            int c=b.CoversAllPorts.CompareTo(a.CoversAllPorts);
            if(c!=0)return c;
            c=b.OverlapRatio.CompareTo(a.OverlapRatio);
            return c!=0?c:a.ConnectionId.CompareTo(b.ConnectionId);
        });
        // Reserve compatible shared surfaces first. No transitive merging
        // across unrelated regions and no encounter duplication.
        var shared=new HashSet<int>();
        foreach(var c in candidates)
        {
            if(c.Kind==RoomSpatialHierarchy.SharedTerrainKind.Compound||
                shared.Contains(c.RegionA)||shared.Contains(c.RegionB))continue;
            var a=byId[c.RegionA];var b=byId[c.RegionB];
            if(Terminal(a)||Terminal(b)||a.IsCombat&&b.IsCombat)continue;
            var window=c.SurfaceWindow;
            int owner=a.IsCombat?a.Id:b.IsCombat?b.Id:-1;
            int width=Mathf.Max(a.Demand.MinimumLandingWidth,b.Demand.MinimumLandingWidth);
            width=Mathf.Max(width,c.RequiredCombatWidth);
            if(window.width<width||window.height<head+1)continue;
            // Cover the local capacity of both members, not merely the
            // total length of a spanning rectangle.
            var d=Make(window.xMin,window.width,window.yMin,seed,drafts.Count);
            d.Regions.Add(a.Id);d.Regions.Add(b.Id);d.Owner=owner;
            if(!Capacity(d.Platform,a,Required(a))||!Capacity(d.Platform,b,Required(b))||
                !Fits(d,drafts,regions,head))continue;
            drafts.Add(d);shared.Add(a.Id);shared.Add(b.Id);
        }
        // Terminals get exactly one surface; other regions get surfaces
        // driven by uncovered port and combat requirements.
        foreach(var r in regions)
        {
            if(Terminal(r))
            {
                if(!AddWithin(r,r.Cells[0],Required(r),r.IsCombat?r.Id:-1,
                    drafts,regions,head,seed,true))
                {failure="terminal terrain "+r.Id;return false;}
                continue;
            }
            if(r.IsCombat&&!drafts.Exists(d=>d.Owner==r.Id))
            {
                if(!AddWithin(r,r.Cells[0],Required(r),r.Id,drafts,regions,head,seed,false))
                {failure="combat terrain "+r.Id;return false;}
            }
            foreach(var p in r.Ports)
            {
                if(drafts.Exists(d=>d.Regions.Contains(r.Id)&&Covers(d.Platform,p.LandingArea)))continue;
                if(!AddWithin(r,p.LandingArea,r.Demand.PortLandingWidth,-1,
                    drafts,regions,head,seed,false))
                {
                    // A port is a spatial target, not an obligatory solid.
                    // Do not silently move it or claim it is fulfilled.
                    failure="port terrain "+r.Id+"-"+p.TargetRegionId;return false;
                }
            }
            if(!drafts.Exists(d=>d.Regions.Contains(r.Id))&&
                !AddWithin(r,r.Cells[0],Required(r),-1,drafts,regions,head,seed,false))
            {failure="empty region "+r.Id;return false;}
        }
        // A terminal may serve several ports on a single flat surface.
        // Its unserved ports must be repaired by the later connection stage.
        foreach(var r in regions)
        {
            if(Terminal(r))continue;
            foreach(var p in r.Ports)
                if(!drafts.Exists(d=>d.Regions.Contains(r.Id)&&Covers(d.Platform,p.LandingArea)))
                {failure="unserved port "+r.Id;return false;}
        }
        // Entry first for existing room consumers, IDs otherwise independent
        // of logical region identity.
        int entry=drafts.FindIndex(d=>d.Regions.Contains(entryRegionId));
        if(entry<0){failure="entry terrain absent";return false;}
        var first=drafts[entry];drafts.RemoveAt(entry);drafts.Insert(0,first);
        foreach(var r in regions)
        {
            r.PhysicalNodeIds.Clear();
            foreach(var p in r.Ports)p.PhysicalNodeIds.Clear();
        }
        for(int i=0;i<drafts.Count;i++)
        {
            var d=drafts[i];var p=d.Platform;
            p.terrainRegionIds.AddRange(d.Regions);
            if(d.Owner>=0)
            {
                p.enemyRuleSlots.AddRange(byId[d.Owner].EncounterSlots);
                if(p.enemyRuleSlots.Count>0)p.elements.Add(RoomMaker.Platform.PlatformElement.Enemy);
            }
            var node=new RoomSpatialHierarchy.PhysicalNode
            {Id=i,SavedPlatformIndex=i,CombatOwnerRegionId=d.Owner};
            node.RegionIds.AddRange(d.Regions);hierarchy.PhysicalNodes.Add(node);
            foreach(int id in d.Regions)
            {
                var r=byId[id];r.PhysicalNodeIds.Add(i);
                foreach(var port in r.Ports)if(Covers(p,port.LandingArea))port.PhysicalNodeIds.Add(i);
            }
            terrain.Add(p);
        }
        hierarchy.EntryPhysicalId=0;
        return true;
    }

    static bool Terminal(RoomSpatialHierarchy.SpatialRegion r)
        =>r.Role==TerrainNodeRole.Door||r.Role==TerrainNodeRole.Start;

    static int Required(RoomSpatialHierarchy.SpatialRegion r)
        =>Mathf.Max(r.Demand.MinimumLandingWidth,
            Mathf.Max(r.Demand.PortLandingWidth,r.Demand.ContinuousCombatWidth));

    static Draft Make(int x,int width,int y,int seed,int index)
    {
        var p=new RoomMaker.Platform(new Vector2Int(x+width/2,y),width,
            RoomMaker.Platform.PlatformType.Normal,1,RoomMaker.PlatformShape.Solid,
            SeedUtility.Derive(seed,index));
        p.surfaceOffsets=new int[width];
        return new Draft{Platform=p};
    }

    static bool Covers(RoomMaker.Platform p,RectInt w)
    {
        var b=p.Bounds;
        return b.xMin<=w.xMin&&b.xMax>=w.xMax&&p.position.y>=w.yMin&&p.position.y<w.yMax;
    }

    static bool Capacity(RoomMaker.Platform p,RoomSpatialHierarchy.SpatialRegion r,int width)
    {
        foreach(var c in r.Cells)
            if(p.position.y>=c.yMin&&p.position.y<c.yMax&&
                Mathf.Min(p.Bounds.xMax,c.xMax)-Mathf.Max(p.Bounds.xMin,c.xMin)>=width)return true;
        return false;
    }

    static bool Fits(Draft draft,List<Draft> drafts,List<RoomSpatialHierarchy.SpatialRegion> regions,int head)
    {
        var b=draft.Platform.Bounds;
        var clearance=new RectInt(b.xMin,b.yMin,b.width,b.height+head);
        foreach(var d in drafts)
        {
            var other=d.Platform.Bounds;
            var space=new RectInt(other.xMin,other.yMin,other.width,other.height+head);
            if(clearance.Overlaps(other)||space.Overlaps(b))return false;
        }
        foreach(var r in regions)
        {
            if(draft.Regions.Contains(r.Id))continue;
            // An incidental solid inside an unrelated region could create
            // an unintended shortcut. Adjacent regions are allowed here;
            // exact movement/topology validation is still required.
            bool adjacent=true;
            foreach(int id in draft.Regions)
                if(!r.Ports.Exists(p=>p.TargetRegionId==id)){adjacent=false;break;}
            if(adjacent)continue;
            foreach(var cell in r.Cells)if(b.Overlaps(cell))return false;
        }
        return true;
    }

    static bool AddWithin(RoomSpatialHierarchy.SpatialRegion r,RectInt window,int required,int owner,
        List<Draft> drafts,List<RoomSpatialHierarchy.SpatialRegion> regions,int head,int seed,bool terminal)
    {
        int width=Mathf.Max(1,required);
        if(terminal)width=Mathf.Max(width,r.Demand.MinimumWidth);
        if(window.width<width||window.height<head+1)return false;
        int lastY=window.yMax-head-1;
        // Prefer one wide surface for terminal/encounter capacity; use
        // narrow independent port surfaces elsewhere.
        int preferred=terminal||owner>=0?window.width:width;
        for(int pass=0;pass<2;pass++)
        {
            int w=pass==0?preferred:width;
            if(pass==1&&w==preferred)break;
            int minX=window.xMin,maxX=window.xMax-w;
            int[] xs={(minX+maxX)/2,minX,maxX};
            int[] ys={window.yMin,lastY,(window.yMin+lastY)/2};
            foreach(int y in ys)foreach(int x in xs)
            {
                var d=Make(x,w,y,seed,drafts.Count);
                d.Regions.Add(r.Id);d.Owner=owner;
                if(terminal&&r.Role==TerrainNodeRole.Door)d.Platform.type=RoomMaker.Platform.PlatformType.Door;
                if(!Fits(d,drafts,regions,head))continue;
                drafts.Add(d);return true;
            }
        }
        return false;
    }
}

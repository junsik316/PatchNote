using System;
using System.Collections.Generic;
using UnityEngine;

// Connect the physical members of each region without requiring a hub
// representative. Links are coarse candidates until the exact validator runs.
public static class RoomRegionCompoundBuilder
{
    sealed class Edge
    {
        public int A,B;
        public float Distance;
    }

    public static bool TryConnect(RoomSpatialHierarchy hierarchy,List<RoomMaker.Platform> terrain,
        int seed,int headClearance,int safeRise,Func<int,float> safeReach,
        int bridgeBudget,out string failure,Func<List<RoomMaker.Platform>,List<RoomSpatialHierarchy.PhysicalLink>,bool> exact=null)
    {
        failure=null;
        if(hierarchy==null||terrain==null||safeReach==null)throw new ArgumentNullException();
        if(hierarchy.PhysicalNodes.Count!=terrain.Count||hierarchy.Links.Count!=0)
        {failure="invalid compound input";return false;}
        int original=terrain.Count,head=Mathf.Max(1,headClearance),rise=Mathf.Max(1,safeRise);
        var work=new List<RoomMaker.Platform>(terrain);
        var links=new List<RoomSpatialHierarchy.PhysicalLink>();
        var additions=new List<RoomSpatialHierarchy.PhysicalNode>();
        var regions=new List<RoomSpatialHierarchy.SpatialRegion>(hierarchy.Regions);
        regions.Sort((a,b)=>a.Id.CompareTo(b.Id));
        for(int i=0;i<original;i++)
            if(hierarchy.PhysicalNodes[i].Id!=i||hierarchy.PhysicalNodes[i].SavedPlatformIndex!=i)
            {failure="noncanonical physical indices";return false;}
        foreach(var region in regions)
        {
            var ids=new List<int>(region.PhysicalNodeIds);
            ids.Sort();
            if(ids.Count==0){failure="empty compound region "+region.Id;return false;}
            foreach(int id in ids)
                if(id<0||id>=original){failure="invalid region member";return false;}
            var groups=new Dictionary<int,int>();
            foreach(int id in ids)groups[id]=id;
            var edges=new List<Edge>();
            for(int i=0;i<ids.Count;i++)for(int j=i+1;j<ids.Count;j++)
                edges.Add(new Edge{A=ids[i],B=ids[j],Distance=Gap(work[ids[i]],work[ids[j]])});
            // Long feasible jumps first, avoiding redundant short links.
            edges.Sort((a,b)=>Compare(a,b,true));
            foreach(var e in edges)
            {
                if(groups[e.A]==groups[e.B]||!Reach(work[e.A],work[e.B],rise,safeReach))continue;
                if(!CheckCandidate(work,links,e.A,e.B,null,exact))continue;
                AddLink(links,e.A,e.B);Join(groups,ids,e.A,e.B);
            }
            // For remaining components try the closest pairs, minimizing
            // bridge count before maximizing spacing between new surfaces.
            edges.Sort((a,b)=>Compare(a,b,false));
            while(!Connected(groups,ids))
            {
                bool joined=false;
                int remaining=Mathf.Max(0,bridgeBudget-additions.Count);
                for(int count=1;count<=Mathf.Min(6,remaining)&&!joined;count++)
                foreach(var e in edges)
                {
                    if(groups[e.A]==groups[e.B])continue;
                    if(!TryBridge(region,regions,work,e.A,e.B,count,seed,head,rise,safeReach,out var chain,links,exact))continue;
                    int previous=e.A;
                    foreach(var p in chain)
                    {
                        int id=work.Count;work.Add(p);
                        var node=new RoomSpatialHierarchy.PhysicalNode{Id=id,SavedPlatformIndex=id};
                        node.RegionIds.Add(region.Id);additions.Add(node);
                        AddLink(links,previous,id);previous=id;
                    }
                    AddLink(links,previous,e.B);Join(groups,ids,e.A,e.B);
                    joined=true;break;
                }
                if(!joined){failure="compound region disconnected "+region.Id;return false;}
            }
        }
        // No mutation until all regions can be connected.
        foreach(var node in additions)
        {
            hierarchy.PhysicalNodes.Add(node);
            var region=regions.Find(r=>r.Id==node.RegionIds[0]);
            region.PhysicalNodeIds.Add(node.Id);
            terrain.Add(work[node.Id]);
        }
        hierarchy.Links.AddRange(links);
        return true;
    }

    static int Compare(Edge a,Edge b,bool descending)
    {
        int c=descending?b.Distance.CompareTo(a.Distance):a.Distance.CompareTo(b.Distance);
        if(c!=0)return c;
        c=a.A.CompareTo(b.A);return c!=0?c:a.B.CompareTo(b.B);
    }

    static void Join(Dictionary<int,int> groups,List<int> ids,int a,int b)
    {
        int from=groups[b],to=groups[a];
        foreach(int id in ids)if(groups[id]==from)groups[id]=to;
    }

    static bool Connected(Dictionary<int,int> groups,List<int> ids)
    {
        foreach(int id in ids)if(groups[id]!=groups[ids[0]])return false;
        return true;
    }

    static float Gap(RoomMaker.Platform a,RoomMaker.Platform b)
    {
        float dx=Mathf.Max(0,Mathf.Max(a.Bounds.xMin-b.Bounds.xMax,b.Bounds.xMin-a.Bounds.xMax));
        float dy=a.position.y-b.position.y;
        return Mathf.Sqrt(dx*dx+dy*dy);
    }

    static bool Reach(RoomMaker.Platform a,RoomMaker.Platform b,int rise,Func<int,float> reach)
    {
        int dy=b.position.y-a.position.y;
        if(Mathf.Abs(dy)>rise)return false;
        float gap=Mathf.Max(0,Mathf.Max(a.Bounds.xMin-b.Bounds.xMax,b.Bounds.xMin-a.Bounds.xMax));
        return gap+1<=Mathf.Min(reach(dy),reach(-dy));
    }

    static void AddLink(List<RoomSpatialHierarchy.PhysicalLink> links,int a,int b)
    {
        int lo=Mathf.Min(a,b),hi=Mathf.Max(a,b);
        if(!links.Exists(e=>e.A==lo&&e.B==hi))
            links.Add(new RoomSpatialHierarchy.PhysicalLink{A=lo,B=hi,BidirectionalVerified=false});
    }

    static bool TryBridge(RoomSpatialHierarchy.SpatialRegion region,
        List<RoomSpatialHierarchy.SpatialRegion> regions,List<RoomMaker.Platform> work,
        int a,int b,int count,int seed,int head,int rise,Func<int,float> reach,
        out List<RoomMaker.Platform> best,List<RoomSpatialHierarchy.PhysicalLink> links,
        Func<List<RoomMaker.Platform>,List<RoomSpatialHierarchy.PhysicalLink>,bool> exact)
    {
        best=null;float bestScore=float.NegativeInfinity;
        int width=Mathf.Max(3,region.Demand.MinimumLandingWidth);
        Vector2 start=work[a].position,end=work[b].position;
        // Straight and staggered chains; all solids and overhead clearance
        // must fit inside this region. No out-of-region shortcut.
        for(int form=0;form<5;form++)
        {
            var chain=new List<RoomMaker.Platform>();
            var previous=work[a];float score=float.PositiveInfinity;
            bool valid=true;
            for(int k=1;k<=count;k++)
            {
                float t=k/(float)(count+1);
                Vector2 pos=Vector2.Lerp(start,end,t);
                if(form>0)pos.y+=Mathf.Sin(Mathf.PI*t)*rise*.25f*((form+1)/2)*(form%2==1?1:-1);
                var p=new RoomMaker.Platform(Vector2Int.RoundToInt(pos),width,
                    RoomMaker.Platform.PlatformType.Normal,1,RoomMaker.PlatformShape.Solid,
                    SeedUtility.Derive(seed,work.Count+k-1));
                p.surfaceOffsets=new int[width];p.terrainRegionIds.Add(region.Id);
                if(!Fits(p,region,regions,work,chain,head)||!Reach(previous,p,rise,reach))
                {valid=false;break;}
                score=Mathf.Min(score,Gap(previous,p));chain.Add(p);previous=p;
            }
            if(!valid||!Reach(previous,work[b],rise,reach))continue;
            score=Mathf.Min(score,Gap(previous,work[b]));
            if(score>bestScore&&CheckCandidate(work,links,a,b,chain,exact)){bestScore=score;best=chain;}
        }
        return best!=null;
    }

    static bool CheckCandidate(List<RoomMaker.Platform> work,List<RoomSpatialHierarchy.PhysicalLink> links,
        int a,int b,List<RoomMaker.Platform> chain,
        Func<List<RoomMaker.Platform>,List<RoomSpatialHierarchy.PhysicalLink>,bool> exact)
    {
        if(exact==null)return true;
        var geometry=new List<RoomMaker.Platform>(work);
        var edges=new List<RoomSpatialHierarchy.PhysicalLink>(links);
        int previous=a;
        if(chain!=null)foreach(var p in chain)
        {
            int id=geometry.Count;geometry.Add(p);AddLink(edges,previous,id);previous=id;
        }
        AddLink(edges,previous,b);return exact(geometry,edges);
    }

    static bool Fits(RoomMaker.Platform p,RoomSpatialHierarchy.SpatialRegion region,
        List<RoomSpatialHierarchy.SpatialRegion> regions,List<RoomMaker.Platform> work,
        List<RoomMaker.Platform> chain,int head)
    {
        var b=p.Bounds;
        var clearance=new RectInt(b.xMin,b.yMin,b.width,b.height+head);
        if(!region.Cells.Exists(c=>RoomRegionOverlapPlanner.Intersect(c,clearance).Equals(clearance)))return false;
        foreach(var r in regions)
        {
            if(r.Id==region.Id||region.Ports.Exists(port=>port.TargetRegionId==r.Id))continue;
            foreach(var c in r.Cells)if(b.Overlaps(c))return false;
        }
        foreach(var list in new[]{work,chain})foreach(var other in list)
        {
            var o=other.Bounds;
            var space=new RectInt(o.xMin,o.yMin,o.width,o.height+head);
            if(clearance.Overlaps(o)||space.Overlaps(b))return false;
        }
        return true;
    }
}

using System;
using System.Collections.Generic;
using UnityEngine;

// Connect reciprocal ports, then reconstruct each logical route through its
// own region members. Coarse links are not exact movement verification.
public static class RoomRegionNetworkBuilder
{
    public static bool TryConnect(RoomSpatialHierarchy h,List<RoomMaker.Platform> terrain,
        int seed,int headClearance,int safeRise,Func<int,float> safeReach,int bridgeBudget,
        out string failure,Func<List<RoomMaker.Platform>,List<RoomSpatialHierarchy.PhysicalLink>,bool> exact=null)
    {
        failure=null;
        if(h==null||terrain==null||safeReach==null)throw new ArgumentNullException();
        int original=terrain.Count,head=Mathf.Max(1,headClearance),rise=Mathf.Max(1,safeRise);
        if(original!=h.PhysicalNodes.Count||h.EntryPhysicalId<0||h.EntryPhysicalId>=original||
            h.Routes.Exists(r=>r.PhysicalPath.Count!=0))
        {failure="invalid network input";return false;}
        var work=new List<RoomMaker.Platform>(terrain);
        var links=new List<RoomSpatialHierarchy.PhysicalLink>(h.Links);
        var nodes=new List<RoomSpatialHierarchy.PhysicalNode>();
        var paths=new Dictionary<int,List<int>>();
        var regions=new Dictionary<int,RoomSpatialHierarchy.SpatialRegion>();
        foreach(var r in h.Regions)regions.Add(r.Id,r);
        for(int i=0;i<original;i++)
            if(h.PhysicalNodes[i].Id!=i||h.PhysicalNodes[i].SavedPlatformIndex!=i)
            {failure="noncanonical physical ids";return false;}
        foreach(var r in h.Regions)
        foreach(var p in r.Ports)
        {
            if(p.TargetRegionId<=r.Id)continue;
            var other=regions[p.TargetRegionId];
            var reverse=other.Ports.Find(q=>q.TargetRegionId==r.Id);
            if(reverse==null||p.ConnectionId<0||reverse.ConnectionId!=p.ConnectionId||
                p.Kind==RoomSpatialHierarchy.PortKind.Unresolved||reverse.Kind!=p.Kind||
                paths.ContainsKey(p.ConnectionId))
            {failure="invalid reciprocal port";return false;}
            var left=Members(r,p);var right=Members(other,reverse);
            if(left.Count==0||right.Count==0)
            {failure="unbound port "+p.ConnectionId;return false;}
            List<int> selected=null;float best=-1;
            foreach(int a in left)foreach(int b in right)
                if(a==b){selected=new List<int>{a};break;}
            if(selected==null)
            {
                foreach(int a in left)foreach(int b in right)
                {
                    if(!Reach(work[a],work[b],rise,safeReach))continue;
                    float score=Gap(work[a],work[b]);
                    if(score>best&&CheckCandidate(work,links,a,b,null,exact)){best=score;selected=new List<int>{a,b};}
                }
            }
            if(selected==null)
            {
                int remaining=Mathf.Min(6,Mathf.Max(0,bridgeBudget-nodes.Count));
                for(int count=1;count<=remaining&&selected==null;count++)
                {
                    List<RoomMaker.Platform> chainBest=null;int from=-1,to=-1;
                    best=-1;
                    foreach(int a in left)foreach(int b in right)
                    for(int form=0;form<5;form++)
                    {
                        var chain=new List<RoomMaker.Platform>();var previous=work[a];
                        float score=float.PositiveInfinity;bool valid=true;
                        for(int k=1;k<=count;k++)
                        {
                            float t=k/(float)(count+1);
                            Vector2 pos=Vector2.Lerp(work[a].position,work[b].position,t);
                            if(form>0)pos.y+=Mathf.Sin(Mathf.PI*t)*rise*.25f*((form+1)/2)*(form%2==1?1:-1);
                            int width=Mathf.Max(3,Mathf.Max(r.Demand.MinimumLandingWidth,other.Demand.MinimumLandingWidth));
                            var q=new RoomMaker.Platform(Vector2Int.RoundToInt(pos),width,
                                RoomMaker.Platform.PlatformType.Normal,1,RoomMaker.PlatformShape.Solid,
                                SeedUtility.Derive(seed,work.Count+k-1));
                            q.surfaceOffsets=new int[width];
                            if(!Fits(q,r,other,h,work,chain,head)||!Reach(previous,q,rise,safeReach))
                            {valid=false;break;}
                            score=Mathf.Min(score,Gap(previous,q));chain.Add(q);previous=q;
                        }
                        if(!valid||!Reach(previous,work[b],rise,safeReach))continue;
                        score=Mathf.Min(score,Gap(previous,work[b]));
                        if(score>best&&CheckCandidate(work,links,a,b,chain,exact)){best=score;chainBest=chain;from=a;to=b;}
                    }
                    if(chainBest==null)continue;
                    selected=new List<int>{from};
                    foreach(var q in chainBest)
                    {
                        int id=work.Count;work.Add(q);selected.Add(id);
                        // Transition ownership is separate from region membership:
                        // these solids may occupy the gap between region cells.
                        var node=new RoomSpatialHierarchy.PhysicalNode{Id=id,SavedPlatformIndex=id,
                            TransitionConnectionId=p.ConnectionId};
                        nodes.Add(node);
                    }
                    selected.Add(to);
                }
            }
            if(selected==null){failure="disconnected port "+p.ConnectionId;return false;}
            for(int i=1;i<selected.Count;i++)AddLink(links,selected[i-1],selected[i]);
            paths.Add(p.ConnectionId,selected);
        }
        var routePaths=new List<List<int>>();
        foreach(var route in h.Routes)
        {
            var path=new List<int>();
            for(int i=0;i<route.RegionIds.Count-1;i++)
            {
                var r=regions[route.RegionIds[i]];
                int target=route.RegionIds[i+1];
                var port=r.Ports.Find(p=>p.TargetRegionId==target);
                if(port==null||!paths.TryGetValue(port.ConnectionId,out var canonical))
                {failure="missing route connection";return false;}
                var step=new List<int>(canonical);
                if(r.Id>target)step.Reverse();
                if(path.Count>0)
                {
                    var inside=FindPath(path[path.Count-1],step[0],r.PhysicalNodeIds,links);
                    if(inside==null){failure="route internal disconnect";return false;}
                    Append(path,inside);
                }
                Append(path,step);
            }
            if(path.Count==0&&route.RegionIds.Count==1)
            {
                var members=regions[route.RegionIds[0]].PhysicalNodeIds;
                if(members.Count==0){failure="empty route region";return false;}
                path.Add(members[0]);
            }
            routePaths.Add(path);
        }
        var all=new List<int>();for(int i=0;i<work.Count;i++)all.Add(i);
        if(Reachable(h.EntryPhysicalId,all,links).Count!=work.Count)
        {failure="room physical graph disconnected";return false;}
        foreach(var n in nodes){h.PhysicalNodes.Add(n);terrain.Add(work[n.Id]);}
        h.Links.Clear();h.Links.AddRange(links);
        for(int i=0;i<h.Routes.Count;i++)h.Routes[i].PhysicalPath.AddRange(routePaths[i]);
        return true;
    }

    // Validate the complete candidate chain together with every previously
    // accepted edge, so adding a bridge cannot silently obstruct an old jump.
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
        AddLink(edges,previous,b);
        return exact(geometry,edges);
    }

    static List<int> Members(RoomSpatialHierarchy.SpatialRegion r,RoomSpatialHierarchy.RegionPort p)
    {
        var ids=new List<int>();
        foreach(int id in p.PhysicalNodeIds)if(r.PhysicalNodeIds.Contains(id)&&!ids.Contains(id))ids.Add(id);
        ids.Sort();return ids;
    }
    static void Append(List<int> path,List<int> part)
    {
        foreach(int id in part)if(path.Count==0||path[path.Count-1]!=id)path.Add(id);
    }
    static float Gap(RoomMaker.Platform a,RoomMaker.Platform b)
    {
        float dx=Mathf.Max(0,Mathf.Max(a.Bounds.xMin-b.Bounds.xMax,b.Bounds.xMin-a.Bounds.xMax));
        float dy=a.position.y-b.position.y;return Mathf.Sqrt(dx*dx+dy*dy);
    }
    static bool Reach(RoomMaker.Platform a,RoomMaker.Platform b,int rise,Func<int,float> reach)
    {
        int dy=b.position.y-a.position.y;
        float gap=Mathf.Max(0,Mathf.Max(a.Bounds.xMin-b.Bounds.xMax,b.Bounds.xMin-a.Bounds.xMax));
        return Mathf.Abs(dy)<=rise&&gap+1<=Mathf.Min(reach(dy),reach(-dy));
    }
    static void AddLink(List<RoomSpatialHierarchy.PhysicalLink> links,int a,int b)
    {
        int lo=Mathf.Min(a,b),hi=Mathf.Max(a,b);
        if(lo!=hi&&!links.Exists(e=>e.A==lo&&e.B==hi))
            links.Add(new RoomSpatialHierarchy.PhysicalLink{A=lo,B=hi});
    }
    static Dictionary<int,int> Reachable(int start,List<int> allowed,List<RoomSpatialHierarchy.PhysicalLink> links)
    {
        var parents=new Dictionary<int,int>();var set=new HashSet<int>(allowed);
        if(!set.Contains(start))return parents;
        var queue=new Queue<int>();queue.Enqueue(start);parents.Add(start,-1);
        while(queue.Count>0)
        {
            int a=queue.Dequeue();
            foreach(var e in links)
            {
                int b=e.A==a?e.B:e.B==a?e.A:-1;
                if(!set.Contains(b)||parents.ContainsKey(b))continue;
                parents.Add(b,a);queue.Enqueue(b);
            }
        }
        return parents;
    }
    static List<int> FindPath(int a,int b,List<int> allowed,List<RoomSpatialHierarchy.PhysicalLink> links)
    {
        var parents=Reachable(a,allowed,links);
        if(!parents.ContainsKey(b))return null;
        var path=new List<int>();
        for(int id=b;id>=0;id=parents[id])path.Add(id);
        path.Reverse();return path;
    }
    static bool Fits(RoomMaker.Platform p,RoomSpatialHierarchy.SpatialRegion a,
        RoomSpatialHierarchy.SpatialRegion b,RoomSpatialHierarchy h,List<RoomMaker.Platform> work,
        List<RoomMaker.Platform> chain,int head)
    {
        var solid=p.Bounds;var clearance=new RectInt(solid.xMin,solid.yMin,solid.width,solid.height+head);
        // Limit transitions to the original route corridor for this edge.
        bool contained=false;
        foreach(var route in h.Routes)
        for(int i=1;i<route.SpaceSamples.Count;i++)
        {
            var x=route.SpaceSamples[i-1];var y=route.SpaceSamples[i];
            if(!((x.RegionId==a.Id&&y.RegionId==b.Id)||(x.RegionId==b.Id&&y.RegionId==a.Id)))continue;
            var c=new RectInt(Mathf.Min(x.Window.xMin,y.Window.xMin),Mathf.Min(x.Window.yMin,y.Window.yMin),
                Mathf.Max(x.Window.xMax,y.Window.xMax)-Mathf.Min(x.Window.xMin,y.Window.xMin),
                Mathf.Max(x.Window.yMax,y.Window.yMax)-Mathf.Min(x.Window.yMin,y.Window.yMin));
            if(RoomRegionOverlapPlanner.Intersect(c,clearance).Equals(clearance))contained=true;
        }
        if(!contained)return false;
        foreach(var r in h.Regions)
        {
            if(r.Id==a.Id||r.Id==b.Id)continue;
            foreach(var c in r.Cells)if(solid.Overlaps(c))return false;
        }
        foreach(var list in new[]{work,chain})foreach(var q in list)
        {
            var o=q.Bounds;var space=new RectInt(o.xMin,o.yMin,o.width,o.height+head);
            if(clearance.Overlaps(o)||space.Overlaps(solid))return false;
        }
        return true;
    }
}

using System;
using System.Collections.Generic;
using UnityEngine;

// Doors and shared junctions are fixed first. Each route is then realized
// independently, from both ends, using actual surface reach envelopes.
public static class RoomGraphPlatformPlacer
{
    private struct Candidate { public Vector2Int Position; public float Score; }

    private static float RouteSpan(TerrainGraphRoute route, RoomMaker.Platform[] shapes, float gap)
    {
        float length=0;
        for(int i=1;i<route.NodeIds.Count;i++)
            length+=(shapes[route.NodeIds[i-1]].width+shapes[route.NodeIds[i]].width)*.5f+gap;
        return length;
    }

    public static bool TryPlace(RoomTerrainGraph graph, RoomMaker.Platform[] shapes,
        int rootX,int originY,int minBottom,int doorSpacing,int safeRise,
        float bodySpan,int headClearance,Func<float,float> safeReach,
        int attempt,int maxChecks,int maxBridges,int relaxIterations,
        Func<int,RoomMaker.Platform,List<RoomMaker.Platform>,bool> accept,
        Action<RoomMaker.Platform> undo,Func<RoomMaker.Platform,RoomMaker.Platform,bool> connect,out int checks,
        out List<List<RoomMaker.Platform>> physicalRoutes,out string failure)
    {
        var s=new Search(graph,shapes,rootX,originY,minBottom,doorSpacing,safeRise,
            bodySpan,headClearance,safeReach,attempt,maxChecks,maxBridges,relaxIterations,accept,undo,connect);
        bool ok=s.Run();
        checks=s.Checks;physicalRoutes=s.Routes;failure=s.Failure;
        if(!ok)s.Rollback(0);
        return ok;
    }

    private sealed class Search
    {
        readonly RoomTerrainGraph g;
        readonly RoomMaker.Platform[] shapes;
        readonly int rootX,originY,minBottom,doorSpacing,rise,head,attempt,budget,maxBridges,relaxIterations;
        readonly float body,gap;
        readonly Func<int,RoomMaker.Platform,List<RoomMaker.Platform>,bool> accept;
        readonly Action<RoomMaker.Platform> undo;
        readonly Func<RoomMaker.Platform,RoomMaker.Platform,bool> connect;
        readonly float[] reach;
        readonly List<RoomMaker.Platform> placed=new List<RoomMaker.Platform>();
        readonly HashSet<RoomMaker.Platform> placedSet=new HashSet<RoomMaker.Platform>();
        readonly Dictionary<RoomMaker.Platform,List<RoomTerrainGeometry.Surface>> surfaces=
            new Dictionary<RoomMaker.Platform,List<RoomTerrainGeometry.Surface>>();
        readonly Vector2[] hints;
        public readonly List<List<RoomMaker.Platform>> Routes=new List<List<RoomMaker.Platform>>();
        public int Checks;
        public string Failure;
        int routeDeadline;
        sealed class Job
        {
            public int RouteIndex, Id;
            public TerrainGraphRoute Route;
        }
        struct Interval
        {
            public int Min,Max;
            public Interval(int min,int max){Min=min;Max=max;}
        }
        readonly List<Job> jobs=new List<Job>();
        Vector2 ringCenter;

        public Search(RoomTerrainGraph graph,RoomMaker.Platform[] shapes,int rootX,int originY,
            int minBottom,int doorSpacing,int rise,float body,int head,Func<float,float> safeReach,
            int attempt,int budget,int maxBridges,int relaxIterations,
            Func<int,RoomMaker.Platform,List<RoomMaker.Platform>,bool> accept,Action<RoomMaker.Platform> undo,
            Func<RoomMaker.Platform,RoomMaker.Platform,bool> connect)
        {
            g=graph;this.shapes=shapes;this.rootX=rootX;this.originY=originY;this.minBottom=minBottom;
            this.doorSpacing=doorSpacing;this.rise=rise;this.body=body;this.head=head;
            this.attempt=attempt;this.budget=budget;this.maxBridges=maxBridges;
            this.accept=accept;this.undo=undo;this.connect=connect;this.relaxIterations=relaxIterations;
            reach=new float[2*rise+1];
            for(int y=-rise;y<=rise;y++)reach[y+rise]=Mathf.Min(safeReach(y),safeReach(-y));
            gap=Mathf.Max(2f,Mathf.Min(reach[rise]*.32f,9f));
            hints=new Vector2[shapes.Length];
            foreach(var p in shapes) Cache(p);
        }

        void Cache(RoomMaker.Platform p)
        {
            Vector2Int old=p.position;p.position=Vector2Int.zero;
            surfaces[p]=RoomTerrainGeometry.Surfaces(p);p.position=old;
        }

        // Formulas are expressed in relative coordinates, using actual
        // platform widths and the current player's movement envelope.
        List<int> AnchorHints()
        {
            int n=g.Context.DoorCount;
            var rng=new SeededRandom(SeedUtility.Attempt(g.LayoutSeed,attempt));
            var anchors=new List<int>();
            for(int i=0;i<n;i++) anchors.Add(i);
            if(!anchors.Contains(g.EntryNodeId))anchors.Add(g.EntryNodeId);
            if(g.CenterNodeId>=0&&!anchors.Contains(g.CenterNodeId))anchors.Add(g.CenterNodeId);
            if(n==0)return anchors;
            float sum=0;int count=0;
            foreach(var r in g.Routes)
                if(r.Kind!=TerrainRouteKind.Chord){sum+=RouteSpan(r,shapes,gap);count++;}
            float span=Mathf.Max(doorSpacing+4,sum/Mathf.Max(1,count)*.78f);
            float mirror=rng.Next(2)==0?1f:-1f;
            float variation=.93f+.14f*(float)rng.NextDouble();
            span*=variation;
            if(n==1)
            {
                hints[g.EntryNodeId]=Vector2.zero;
                hints[0]=new Vector2(mirror*span,Mathf.Max(4,rise*.8f));
            }
            else if(g.Topology==RoomTopologyType.Separate&&g.CenterNodeId<0)
            {
                float x=0;
                for(int i=0;i<n;i++)
                {
                    hints[i]=new Vector2(mirror*x,(i%2)*Mathf.Max(3,rise*.55f));
                    if(i<g.Routes.Count)x+=Mathf.Max(doorSpacing,RouteSpan(g.Routes[i],shapes,gap)*.82f);
                }
            }
            else if(g.Topology==RoomTopologyType.Branching)
            {
                int trunk=g.Routes[0].NodeIds[0];
                hints[g.CenterNodeId]=Vector2.zero;
                hints[trunk]=new Vector2(-mirror*span*1.15f,-rise);
                int k=0;
                for(int i=0;i<n;i++)
                {
                    if(i==trunk)continue;
                    float angle=(k++/(float)Mathf.Max(1,n-2)-.5f)*1.65f;
                    float r=Mathf.Max(span,doorSpacing*(n-1)/1.6f);
                    hints[i]=new Vector2(mirror*r*Mathf.Cos(angle),r*.78f*Mathf.Sin(angle));
                }
            }
            else if(g.Topology==RoomTopologyType.Convergence||
                (g.Topology==RoomTopologyType.Separate&&g.CenterNodeId>=0))
            {
                int spokes=n-(g.CenterNodeId<n?1:0),k=0;
                float radius=Mathf.Max(span,doorSpacing*Mathf.Max(1,spokes)/3.5f);
                float rotation=(float)rng.NextDouble()*.55f-.275f;
                hints[g.CenterNodeId]=Vector2.zero;
                for(int i=0;i<n;i++)
                {
                    if(i==g.CenterNodeId)continue;
                    float a=rotation+2*Mathf.PI*k++/Mathf.Max(1,spokes);
                    hints[i]=new Vector2(mirror*radius*Mathf.Cos(a),radius*.72f*Mathf.Sin(a));
                }
            }
            else // ring and chorded ring
            {
                if(n==2)
                {
                    hints[0]=Vector2.zero;hints[1]=new Vector2(mirror*span,rise*.6f);
                }
                else
                {
                    float angleStep=2*Mathf.PI/n;
                    float radius=Mathf.Max(span/(2*Mathf.Sin(Mathf.PI/n)),
                        doorSpacing/(1.3f*Mathf.Sin(Mathf.PI/n)));
                    float rotation=-Mathf.PI*.5f+((float)rng.NextDouble()-.5f)*.28f;
                    for(int i=0;i<n;i++)
                    {
                        float a=rotation+i*angleStep;
                        hints[i]=new Vector2(mirror*radius*Mathf.Cos(a),radius*.65f*Mathf.Sin(a));
                    }
                }
            }
            return anchors;
        }

        bool IsPad(int id)=>g.Nodes[id].Role==TerrainNodeRole.Door||g.Nodes[id].Role==TerrainNodeRole.Start;

        // A chord endpoint may be an interior ring node. Promote it before
        // optimizing the anchors, and split its original ring route at that
        // exact node. The logical graph is never rewritten.
        void BuildJobs(List<int> anchors)
        {
            var extra=new List<int>();
            foreach(var r in g.Routes)
                if(r.Kind==TerrainRouteKind.Chord)
                {
                    int a=r.NodeIds[0],b=r.NodeIds[r.NodeIds.Count-1];
                    if(!anchors.Contains(a)&&!extra.Contains(a))extra.Add(a);
                    if(!anchors.Contains(b)&&!extra.Contains(b))extra.Add(b);
                }
            foreach(int id in extra)
            {
                foreach(var r in g.Routes)
                {
                    if(r.Kind==TerrainRouteKind.Chord)continue;
                    int k=r.NodeIds.IndexOf(id);
                    if(k<=0||k>=r.NodeIds.Count-1)continue;
                    float t=k/(float)(r.NodeIds.Count-1);
                    hints[id]=Vector2.Lerp(hints[r.NodeIds[0]],hints[r.NodeIds[r.NodeIds.Count-1]],t);
                    break;
                }
                anchors.Add(id);
            }
            for(int ri=0;ri<g.Routes.Count;ri++)
            {
                var r=g.Routes[ri];
                int start=0;
                for(int i=1;i<r.NodeIds.Count;i++)
                {
                    if(!anchors.Contains(r.NodeIds[i]))continue;
                    var segment=new TerrainGraphRoute{Kind=r.Kind};
                    for(int j=start;j<=i;j++)segment.NodeIds.Add(r.NodeIds[j]);
                    jobs.Add(new Job{RouteIndex=ri,Id=jobs.Count,Route=segment});
                    start=i;
                }
            }
            // The chord claims real solid geometry and verified flight arcs
            // first; the ring must route around them.
            jobs.Sort((a,b)=>
            {
                int priority=(b.Route.Kind==TerrainRouteKind.Chord).CompareTo(a.Route.Kind==TerrainRouteKind.Chord);
                return priority!=0?priority:a.Id.CompareTo(b.Id);
            });
        }

        void Relax(List<int> anchors)
        {
            var initial=(Vector2[])hints.Clone();
            var force=new Vector2[hints.Length];
            // Node widths and route lengths differ. Shape hints are a soft
            // prior; per-segment reach, clearance and door spacing dominate.
            for(int pass=0;pass<relaxIterations;pass++)
            {
                Array.Clear(force,0,force.Length);
                foreach(int id in anchors)force[id]=(initial[id]-hints[id])*.035f;
                foreach(var job in jobs)
                {
                    var r=job.Route;
                    int a=r.NodeIds[0],b=r.NodeIds[r.NodeIds.Count-1];
                    Vector2 d=hints[b]-hints[a];
                    float length=RouteSpan(r,shapes,gap);
                    float maxX=0,maxY=0;
                    for(int k=1;k<r.NodeIds.Count;k++)
                    {
                        var p=shapes[r.NodeIds[k-1]];var q=shapes[r.NodeIds[k]];
                        maxX+=(p.width+q.width)*.5f+Mathf.Max(0,reach[rise]-body);
                        maxY+=rise-MinSurface(p)-MinSurface(q);
                    }
                    float preferred=Mathf.Max(4,length*(r.Kind==TerrainRouteKind.Chord?.70f:.78f));
                    // Anisotropic distance: large vertical separation costs
                    // more than horizontal distance in a platforming game.
                    Vector2 metric=new Vector2(d.x,d.y*1.45f);
                    float m=metric.magnitude;
                    Vector2 dir=m>.001f?metric/m:Vector2.right;
                    float error=m-preferred;
                    if(error<0)error*=.45f;
                    Vector2 f=new Vector2(dir.x,dir.y*1.45f)*error*.13f;
                    f.x+=Mathf.Sign(d.x)*Mathf.Max(0,Mathf.Abs(d.x)-maxX*.88f)*.28f;
                    f.y+=Mathf.Sign(d.y)*Mathf.Max(0,Mathf.Abs(d.y)-maxY*.85f)*.35f;
                    if(r.Kind==TerrainRouteKind.Chord)f.y+=d.y*.035f;
                    force[a]+=f;force[b]-=f;
                }
                for(int i=0;i<anchors.Count;i++)
                for(int j=i+1;j<anchors.Count;j++)
                {
                    int a=anchors[i],b=anchors[j];
                    Vector2 d=hints[b]-hints[a];
                    float len=d.magnitude;
                    Vector2 dir=len>.001f?d/len:Vector2.right;
                    float min=shapes[a].type==RoomMaker.Platform.PlatformType.Door&&
                        shapes[b].type==RoomMaker.Platform.PlatformType.Door?doorSpacing+1:0;
                    Vector2 push=dir*Mathf.Max(0,min-len)*.45f;
                    float sx=(shapes[a].width+shapes[b].width)*.5f+Mathf.CeilToInt(body*.5f)+2;
                    float sy=Mathf.Max(shapes[a].thickness,shapes[b].thickness)+head+2;
                    float ox=sx-Mathf.Abs(d.x),oy=sy-Mathf.Abs(d.y);
                    if(ox>0&&oy>0)
                    {
                        if(ox<oy)push.x+=(d.x<0?-1:1)*ox*.45f;
                        else push.y+=(d.y<0?-1:1)*oy*.45f;
                    }
                    force[a]-=push;force[b]+=push;
                }
                float damping=Mathf.Lerp(.85f,.28f,pass/(float)Mathf.Max(1,relaxIterations-1));
                foreach(int id in anchors)hints[id]+=Vector2.ClampMagnitude(force[id],Mathf.Max(2,rise))*damping;
            }
        }

        bool PlaceAnchors()
        {
            var anchors=AnchorHints();
            BuildJobs(anchors);
            Relax(anchors);
            // No door is pinned to a floor. Translate the whole relative
            // layout into the middle of the temporary search workspace.
            Vector2 center=Vector2.zero;
            foreach(int id in anchors)center+=hints[id];
            center/=Mathf.Max(1,anchors.Count);
            foreach(int id in anchors)
            {
                var p=shapes[id];
                Vector2 pos=hints[id]-center+new Vector2(rootX,originY);
                p.position=new Vector2Int(Mathf.RoundToInt(pos.x),Mathf.RoundToInt(pos.y));
                hints[id]=p.position;
            }
            // A small discrete correction handles rounding of continuous
            // forces. No hard floor exists in the planned room yet.
            for(int pass=0;pass<16;pass++)
            {
                bool moved=false;
                for(int i=0;i<anchors.Count;i++)
                for(int j=i+1;j<anchors.Count;j++)
                {
                    var a=shapes[anchors[i]];var b=shapes[anchors[j]];
                    int min=a.type==RoomMaker.Platform.PlatformType.Door&&b.type==RoomMaker.Platform.PlatformType.Door?doorSpacing:0;
                    if(!Crowded(a,b)&&Vector2Int.Distance(a.position,b.position)>=min)continue;
                    Vector2 d=(Vector2)(b.position-a.position);
                    Vector2 dir=d.sqrMagnitude>.001f?d.normalized:Vector2.right;
                    Vector2Int shift=new Vector2Int(Mathf.RoundToInt(dir.x*2),Mathf.RoundToInt(dir.y*2));
                    a.position-=shift;b.position+=shift;moved=true;
                }
                if(!moved)break;
            }
            ringCenter=Vector2.zero;
            for(int i=0;i<g.Context.DoorCount;i++)ringCenter+=(Vector2)shapes[i].position;
            ringCenter/=Mathf.Max(1,g.Context.DoorCount);
            foreach(int id in anchors)
            {
                var p=shapes[id];hints[id]=p.position;
                foreach(var q in placed)
                    if(p.type==RoomMaker.Platform.PlatformType.Door&&q.type==RoomMaker.Platform.PlatformType.Door&&
                        Vector2Int.Distance(p.position,q.position)<doorSpacing)
                    {Failure="anchor spacing";return false;}
                if(!Commit(p,new List<RoomMaker.Platform>()))
                {Failure="anchor placement node "+id;return false;}
            }
            return true;
        }

        public bool Run()
        {
            routeDeadline=budget;
            if(!PlaceAnchors())return false;
            for(int i=0;i<g.Routes.Count;i++)Routes.Add(new List<RoomMaker.Platform>());
            var used=new int[g.Routes.Count];
            for(int i=0;i<jobs.Count;i++)
            {
                var job=jobs[i];var route=job.Route;
                if(!ConnectRoute(job,i,maxBridges-used[job.RouteIndex],out var path))
                {Failure="route "+job.RouteIndex+" "+route.Kind+" segment "+job.Id+" connection exhausted";return false;}
                used[job.RouteIndex]+=path.Count-route.NodeIds.Count;
                var full=Routes[job.RouteIndex];
                for(int k=full.Count==0?0:1;k<path.Count;k++)full.Add(path[k]);
            }
            return true;
        }

        bool Commit(RoomMaker.Platform p,List<RoomMaker.Platform> neighbours)
        {
            if(Checks>=budget||Checks>=routeDeadline)return false;
            Checks++;
            if(!accept(p.graphNodeId,p,neighbours))return false;
            placed.Add(p);placedSet.Add(p);return true;
        }

        public void Rollback(int mark)
        {
            while(placed.Count>mark)
            {
                var p=placed[placed.Count-1];placed.RemoveAt(placed.Count-1);
                placedSet.Remove(p);undo(p);
            }
        }

        bool Crowded(RoomMaker.Platform a,RoomMaker.Platform b)
        {
            RectInt r=a.Bounds;
            int pad=Mathf.CeilToInt(body*.5f);
            r.xMin-=pad;r.xMax+=pad;r.yMin-=head;r.yMax+=head;
            return r.Overlaps(b.Bounds);
        }

        bool CanReach(RoomMaker.Platform a,RoomMaker.Platform b)
        {
            foreach(var sa in surfaces[a])
            foreach(var sb in surfaces[b])
            {
                if(sa.Width<=body||sb.Width<=body)continue;
                int dy=b.position.y+sb.TopY-a.position.y-sa.TopY;
                if(Mathf.Abs(dy)>rise)continue;
                int amin=a.position.x+sa.MinX,amax=a.position.x+sa.MaxX;
                int bmin=b.position.x+sb.MinX,bmax=b.position.x+sb.MaxX;
                float d=Mathf.Max(0,Mathf.Max(amin-bmax+body,bmin-amax+body));
                if(d<=reach[dy+rise]+.001f)return true;
            }
            return false;
        }

        RoomMaker.Platform Bridge(int route,int index)
        {
            int seed=SeedUtility.Derive(SeedUtility.Derive(g.RouteSeed,route),index);
            int width=Mathf.Max(5,Mathf.CeilToInt(body)+3);
            // Thin, permanent connector for the floor approach and tight
            // gaps; no enemies or new logical difficulty node.
            var p=new RoomMaker.Platform(Vector2Int.zero,width,RoomMaker.Platform.PlatformType.Normal,
                1,RoomMaker.PlatformShape.Solid,seed);
            p.surfaceOffsets=new int[width];Cache(p);return p;
        }

        List<RoomMaker.Platform> Expanded(TerrainGraphRoute route,int index,int extra)
        {
            var result=new List<RoomMaker.Platform>();
            int edges=route.NodeIds.Count-1;
            int cursor=0;
            for(int i=0;i<edges;i++)
            {
                result.Add(shapes[route.NodeIds[i]]);
                // Start/end bridges get priority when connecting a floor pad.
                int n=extra/edges+(i<extra%edges?1:0);
                for(int k=0;k<n;k++)result.Add(Bridge(index,cursor++));
            }
            result.Add(shapes[route.NodeIds[edges]]);
            return result;
        }

        Vector2[] PathHints(List<RoomMaker.Platform> path,TerrainGraphRoute route,int variant)
        {
            var result=new Vector2[path.Count];
            Vector2 a=path[0].position,b=path[path.Count-1].position;
            Vector2 normal=new Vector2(-(b-a).y,(b-a).x).normalized;
            float bend=0;
            if(route.Kind==TerrainRouteKind.Ring)
            {
                if(g.Context.DoorCount==2)
                    bend=Mathf.Max(rise+head+4,Vector2.Distance(a,b)*.30f);
                else
                {
                    float sign=Vector2.Dot((a+b)*.5f-ringCenter,normal)<0?-1:1;
                    bend=sign*Mathf.Max(3,rise*.7f);
                }
                bend*=1f+.16f*(variant%3);
            }
            else if(variant%3!=0)
                bend=(variant%3==1?1f:-1f)*Mathf.Max(2,rise*.4f);
            for(int i=0;i<path.Count;i++)
            {
                float t=i/(float)(path.Count-1);
                result[i]=Vector2.Lerp(a,b,t)+normal*bend*Mathf.Sin(t*Mathf.PI);
                if(i>0&&i<path.Count-1)
                    result[i].y=Mathf.Max(minBottom+path[i].thickness-1,result[i].y);
            }
            return result;
        }

        int JobWeight(Job job)
        {
            int edges=job.Route.NodeIds.Count-1;
            return Mathf.Max(1,edges)*(job.Route.Kind==TerrainRouteKind.Chord?3:
                job.Route.Kind==TerrainRouteKind.Ring?2:1);
        }

        bool ConnectRoute(Job job,int order,int bridgeLimit,out List<RoomMaker.Platform> path)
        {
            path=null;
            var route=job.Route;
            int mark=placed.Count, available=budget-Checks, weight=0;
            for(int i=order;i<jobs.Count;i++)weight+=JobWeight(jobs[i]);
            int local=Mathf.Min(available,Mathf.Max(64,available*JobWeight(job)/Mathf.Max(1,weight)));
            int end=Mathf.Min(budget,Checks+local);
            int baseExtra=0;
            var first=shapes[route.NodeIds[0]];var last=shapes[route.NodeIds[route.NodeIds.Count-1]];
            float span=0,vertical=0;
            for(int i=1;i<route.NodeIds.Count;i++)
            {
                var a=shapes[route.NodeIds[i-1]];var b=shapes[route.NodeIds[i]];
                span+=(a.width+b.width)*.5f+reach[rise];
                vertical+=rise-MinSurface(a)-MinSurface(b);
            }
            float dx=Mathf.Abs(first.position.x-last.position.x),dy=Mathf.Abs(first.position.y-last.position.y);
            if(dx>span)baseExtra=Mathf.CeilToInt((dx-span)/Mathf.Max(1,reach[rise]+5));
            if(dy>vertical)baseExtra=Mathf.Max(baseExtra,Mathf.CeilToInt((dy-vertical)/Mathf.Max(1,rise)));
            baseExtra=Mathf.Min(bridgeLimit,baseExtra);
            int variants=Mathf.Min(6,Mathf.Max(3,bridgeLimit-baseExtra+1));
            for(int v=0;v<variants&&Checks<end;v++)
            {
                int extra=Mathf.Min(bridgeLimit,baseExtra+v);
                var candidate=Expanded(route,job.Id,extra);
                var goals=PathHints(candidate,route,v);
                routeDeadline=Mathf.Min(end,Checks+Mathf.Max(20,(end-Checks)/Mathf.Max(1,variants-v)));
                bool ok;
                if(candidate.Count==2)
                {
                    Checks++;
                    ok=CanReach(first,last)&&connect(first,last);
                }
                else ok=Grow(candidate,goals,1,candidate.Count-2,v%2==0,job.Id,v);
                if(ok){path=candidate;routeDeadline=budget;return true;}
                Rollback(mark);
                foreach(var p in candidate)if(p.graphNodeId<0)surfaces.Remove(p);
            }
            routeDeadline=budget;
            return false;
        }

        bool Grow(List<RoomMaker.Platform> path,Vector2[] goals,int l,int r,bool left,int route,int variant)
        {
            if(l>r)return true;
            if(Checks>=routeDeadline)return false;
            int id=left?l:r;
            var p=path[id];var a=path[l-1];var b=path[r+1];
            var near=left?a:b;var far=left?b:a;
            var neighbours=new List<RoomMaker.Platform>{near};
            if(l==r)neighbours.Add(far);
            int mark=placed.Count;
            foreach(var c in Candidates(p,near,far,goals[id],r-l,path,left?l+1:l,left?r:r-1,route,variant,id))
            {
                if(Checks>=routeDeadline)break;
                p.position=c.Position;
                if(!Commit(p,neighbours))continue;
                if(Grow(path,goals,left?l+1:l,left?r:r-1,!left,route,variant))return true;
                Rollback(mark);
            }
            return false;
        }

        // For a fixed candidate Y, intersect the usable landing intervals
        // of the actual surface pairs. These are optimistic envelopes only;
        // Commit still checks the full player flight and collision geometry.
        List<Interval> ReachIntervals(RoomMaker.Platform source,RoomMaker.Platform p,int y)
        {
            var list=new List<Interval>();
            float half=body*.5f;
            foreach(var a in surfaces[source])
            foreach(var b in surfaces[p])
            {
                if(a.Width<=body||b.Width<=body)continue;
                int dy=y+b.TopY-source.position.y-a.TopY;
                if(Mathf.Abs(dy)>rise)continue;
                float r=reach[dy+rise];
                int l=Mathf.CeilToInt(source.position.x+a.MinX+half-r-b.MaxX+half);
                int h=Mathf.FloorToInt(source.position.x+a.MaxX-half+r-b.MinX-half);
                if(l<=h)list.Add(new Interval(l,h));
            }
            list.Sort((a,b)=>a.Min.CompareTo(b.Min));
            var merged=new List<Interval>();
            foreach(var v in list)
            {
                if(merged.Count==0||v.Min>merged[merged.Count-1].Max+1)merged.Add(v);
                else
                {
                    var old=merged[merged.Count-1];
                    merged[merged.Count-1]=new Interval(old.Min,Mathf.Max(old.Max,v.Max));
                }
            }
            return merged;
        }

        static List<Interval> Intersect(List<Interval> a,List<Interval> b)
        {
            var result=new List<Interval>();
            foreach(var x in a)foreach(var y in b)
            {
                int l=Mathf.Max(x.Min,y.Min),h=Mathf.Min(x.Max,y.Max);
                if(l<=h)result.Add(new Interval(l,h));
            }
            return result;
        }

        static List<Interval> Subtract(List<Interval> source,int min,int max)
        {
            var result=new List<Interval>();
            foreach(var r in source)
            {
                if(max<r.Min||min>r.Max){result.Add(r);continue;}
                if(r.Min<min)result.Add(new Interval(r.Min,min-1));
                if(r.Max>max)result.Add(new Interval(max+1,r.Max));
            }
            return result;
        }

        List<Candidate> Candidates(RoomMaker.Platform p,RoomMaker.Platform near,RoomMaker.Platform far,
            Vector2 goal,int remaining,List<RoomMaker.Platform> path,int lo,int hi,int route,int variant,int index)
        {
            var result=new List<Candidate>();
            int minY=Mathf.Max(minBottom+p.thickness-1,near.position.y-rise+MinSurface(near)-MaxSurface(p));
            int maxY=near.position.y+rise-MinSurface(p);
            if(remaining==0)
            {
                minY=Mathf.Max(minY,far.position.y-rise+MinSurface(far)-MaxSurface(p));
                maxY=Mathf.Min(maxY,far.position.y+rise-MinSurface(p));
            }
            float remainingX=(p.width+far.width)*.5f+(remaining+1)*reach[rise];
            float remainingY=(remaining+1)*rise-MinSurface(p)-MinSurface(far);
            for(int j=lo;j<=hi;j++)
            {remainingX+=path[j].width;remainingY-=2*MinSurface(path[j]);}
            int seed=SeedUtility.Derive(SeedUtility.Attempt(g.LayoutSeed,attempt),
                SeedUtility.Derive(route,variant*257+index));
            var rng=new SeededRandom(SeedUtility.Derive(SeedUtility.Derive(seed,near.position.x),
                SeedUtility.Derive(near.position.y,far.position.x)));
            int pad=Mathf.CeilToInt(body*.5f),halfWidth=p.width/2;
            int minX=Mathf.CeilToInt(far.position.x-remainingX),maxX=Mathf.FloorToInt(far.position.x+remainingX);
            for(int y=minY;y<=maxY;y++)
            {
                if(Mathf.Abs(y-far.position.y)>remainingY)continue;
                var ranges=ReachIntervals(near,p,y);
                if(remaining==0)ranges=Intersect(ranges,ReachIntervals(far,p,y));
                ranges=Intersect(ranges,new List<Interval>{new Interval(minX,maxX)});
                // Remove occupied X ranges on this row without scanning each tile.
                foreach(var q in placed)
                {
                    RectInt b=q.Bounds;
                    if(y+1+head<=b.yMin||y-p.thickness+1-head>=b.yMax)continue;
                    int forbiddenMin=b.xMin-(p.width-halfWidth)-pad+1;
                    int forbiddenMax=b.xMax+halfWidth+pad-1;
                    ranges=Subtract(ranges,forbiddenMin,forbiddenMax);
                    if(ranges.Count==0)break;
                }
                foreach(var r in ranges)
                {
                    var seen=new HashSet<int>();
                    int preferred=Mathf.Clamp(Mathf.RoundToInt(goal.x),r.Min,r.Max);
                    // Sample the nearest point, boundaries and a few seeded
                    // interior points. Never enumerate the whole interval.
                    for(int k=0;k<7;k++)
                    {
                        int x=k==0?preferred:k==1?r.Min:k==2?r.Max:k==3?
                            r.Min+(r.Max-r.Min)/2:rng.Next(r.Min,r.Max+1);
                        if(!seen.Add(x))continue;
                        p.position=new Vector2Int(x,y);
                        float noise=RoomTerrainGeometry.ValueNoise(SeedUtility.Derive(seed,y),x*.21f);
                        float d=Vector2.Distance(p.position,goal);
                        float progress=Vector2.Distance(p.position,far.position)/(remaining+1);
                        result.Add(new Candidate{Position=p.position,Score=d+progress*.25f+noise*2f});
                    }
                }
            }
            result.Sort((a,b)=>
            {
                int c=a.Score.CompareTo(b.Score);if(c!=0)return c;
                c=a.Position.x.CompareTo(b.Position.x);return c!=0?c:a.Position.y.CompareTo(b.Position.y);
            });
            if(result.Count>48)result.RemoveRange(48,result.Count-48);
            return result;
        }

        int MinSurface(RoomMaker.Platform p)
        {
            int min=0;foreach(var s in surfaces[p])min=Mathf.Min(min,s.TopY);return min;
        }
        int MaxSurface(RoomMaker.Platform p)
        {
            int max=int.MinValue;foreach(var s in surfaces[p])max=Mathf.Max(max,s.TopY);return max;
        }
    }
}

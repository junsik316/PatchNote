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
        int rootX,int floorY,int minBottom,int doorSpacing,int safeRise,
        float bodySpan,int headClearance,Func<float,float> safeReach,
        int attempt,int maxChecks,int maxBridges,
        Func<int,RoomMaker.Platform,List<RoomMaker.Platform>,bool> accept,
        Action<RoomMaker.Platform> undo,out int checks,
        out List<List<RoomMaker.Platform>> physicalRoutes,out string failure)
    {
        var s=new Search(graph,shapes,rootX,floorY,minBottom,doorSpacing,safeRise,
            bodySpan,headClearance,safeReach,attempt,maxChecks,maxBridges,accept,undo);
        bool ok=s.Run();
        checks=s.Checks;physicalRoutes=s.Routes;failure=s.Failure;
        if(!ok)s.Rollback(0);
        return ok;
    }

    private sealed class Search
    {
        readonly RoomTerrainGraph g;
        readonly RoomMaker.Platform[] shapes;
        readonly int rootX,floor,minBottom,doorSpacing,rise,head,attempt,budget,maxBridges;
        readonly float body,gap;
        readonly Func<int,RoomMaker.Platform,List<RoomMaker.Platform>,bool> accept;
        readonly Action<RoomMaker.Platform> undo;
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

        public Search(RoomTerrainGraph graph,RoomMaker.Platform[] shapes,int rootX,int floor,
            int minBottom,int doorSpacing,int rise,float body,int head,Func<float,float> safeReach,
            int attempt,int budget,int maxBridges,
            Func<int,RoomMaker.Platform,List<RoomMaker.Platform>,bool> accept,Action<RoomMaker.Platform> undo)
        {
            g=graph;this.shapes=shapes;this.rootX=rootX;this.floor=floor;this.minBottom=minBottom;
            this.doorSpacing=doorSpacing;this.rise=rise;this.body=body;this.head=head;
            this.attempt=attempt;this.budget=budget;this.maxBridges=maxBridges;
            this.accept=accept;this.undo=undo;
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

        bool PlaceAnchors()
        {
            var anchors=AnchorHints();
            int root=g.EntryNodeId;
            foreach(int id in anchors)
                if(IsPad(id)&&hints[id].y<hints[root].y)root=id;
            Vector2 rootHint=hints[root];
            // The floor recovery pad must be a start/door; never thicken it.
            shapes[root].thickness=1;shapes[root].bottomTrim=null;
            // All anchors keep fixed positions during route search. Expand the
            // layout gently on later room attempts, not during route growth.
            float spread=1f+attempt*.08f;
            foreach(int id in anchors)
            {
                var p=shapes[id];
                Vector2 pos=(hints[id]-rootHint)*spread+new Vector2(rootX,floor);
                int y=id==root?floor:Mathf.Max(minBottom+p.thickness-1,Mathf.RoundToInt(pos.y));
                p.position=new Vector2Int(Mathf.RoundToInt(pos.x),y);
                hints[id]=p.position;
            }
            // Resolve minimum door spacing before any physical anchor is committed.
            // Keep the floor pad fixed; radial nudges are deterministic.
            for(int pass=0;pass<12;pass++)
            {
                bool moved=false;
                for(int i=0;i<anchors.Count;i++)
                for(int j=i+1;j<anchors.Count;j++)
                {
                    int a=anchors[i],b=anchors[j];
                    var pa=shapes[a];var pb=shapes[b];
                    int min=pa.type==RoomMaker.Platform.PlatformType.Door&&
                        pb.type==RoomMaker.Platform.PlatformType.Door?doorSpacing:0;
                    if(!Crowded(pa,pb)&&Vector2Int.Distance(pa.position,pb.position)>=min)continue;
                    int move=b==root?a:b,stay=move==a?b:a;
                    var p=shapes[move];var q=shapes[stay];
                    int sign=p.position.x<q.position.x?-1:1;
                    p.position+=new Vector2Int(sign*Mathf.Max(2,Mathf.CeilToInt(body)),0);
                    hints[move]=p.position;moved=true;
                }
                if(!moved)break;
            }
            anchors.Remove(root);anchors.Insert(0,root);
            foreach(int id in anchors)
            {
                var p=shapes[id];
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
            for(int i=0;i<g.Routes.Count;i++)
            {
                var route=g.Routes[i];
                int first=route.NodeIds[0],last=route.NodeIds[route.NodeIds.Count-1];
                // A chord endpoint inside the ring has been placed by its
                // earlier ring route. Shared junctions are already anchors.
                if(!placedSet.Contains(shapes[first])||!placedSet.Contains(shapes[last]))
                {Failure="route endpoint not anchored "+i;return false;}
                if(!ConnectRoute(route,i,out var path))
                {Failure="route "+i+" "+route.Kind+" connection exhausted";return false;}
                Routes.Add(path);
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
            float bend=0;
            if(route.Kind==TerrainRouteKind.Ring&&g.Context.DoorCount==2)
                bend=Mathf.Max(rise+head+4,Vector2.Distance(a,b)*.30f);
            else if(variant%3!=0) bend=(variant%3==1?1f:-1f)*Mathf.Max(3,rise*.7f);
            Vector2 normal=new Vector2(-(b-a).y,(b-a).x).normalized;
            for(int i=0;i<path.Count;i++)
            {
                float t=i/(float)(path.Count-1);
                result[i]=Vector2.Lerp(a,b,t)+normal*bend*Mathf.Sin(t*Mathf.PI);
                if(i>0&&i<path.Count-1)
                    result[i].y=Mathf.Max(minBottom+path[i].thickness-1,result[i].y);
            }
            return result;
        }

        bool ConnectRoute(TerrainGraphRoute route,int index,out List<RoomMaker.Platform> path)
        {
            path=null;
            int mark=placed.Count;
            int remainingRoutes=g.Routes.Count-index;
            int available=budget-Checks;
            // Preserve a fair share for following routes. Earlier successful
            // routes remain fixed while the current one retries locally.
            int local=Mathf.Min(available,Mathf.Max(96,available/Mathf.Max(1,remainingRoutes)));
            int end=Mathf.Min(budget,Checks+local);
            int baseExtra=0;
            var first=shapes[route.NodeIds[0]];var last=shapes[route.NodeIds[route.NodeIds.Count-1]];
            float span=0,vertical=0;
            for(int i=1;i<route.NodeIds.Count;i++)
            {
                span+=(shapes[route.NodeIds[i-1]].width+shapes[route.NodeIds[i]].width)*.5f+reach[rise];
                vertical+=rise;
            }
            float delta=Mathf.Abs(first.position.x-last.position.x);
            float dy=Mathf.Abs(first.position.y-last.position.y);
            if(delta>span)baseExtra=Mathf.CeilToInt((delta-span)/Mathf.Max(1,reach[rise]+5));
            if(dy>vertical)baseExtra=Mathf.Max(baseExtra,Mathf.CeilToInt((dy-vertical)/Mathf.Max(1,rise)));
            baseExtra=Mathf.Min(maxBridges,baseExtra);
            // Give a thin floor approach a chance early, rather than spending
            // the entire budget on a thick natural platform at floor level.
            bool floorEnd=first.position.y==floor||last.position.y==floor;
            if(floorEnd&&maxBridges>0)baseExtra=Mathf.Max(baseExtra,1);
            int variants=Mathf.Max(1,Mathf.Min(6,maxBridges-baseExtra+2));
            for(int v=0;v<variants&&Checks<end;v++)
            {
                int extra=Mathf.Min(maxBridges,baseExtra+v);
                var candidate=Expanded(route,index,extra);
                // If the only floor end is the last node, put the first
                // extra connector adjacent to it, not the other endpoint.
                if(floorEnd&&first.position.y!=floor&&last.position.y==floor&&extra>0)
                {
                    for(int k=1;k<candidate.Count-1;k++)
                        if(candidate[k].graphNodeId<0)
                        {var bridge=candidate[k];candidate.RemoveAt(k);candidate.Insert(candidate.Count-1,bridge);break;}
                }
                var goals=PathHints(candidate,route,v);
                routeDeadline=Mathf.Min(end,Checks+Mathf.Max(20,(end-Checks)/Mathf.Max(1,variants-v)));
                if(Grow(candidate,goals,1,candidate.Count-2,v%2==0,index,v))
                {path=candidate;routeDeadline=budget;return true;}
                Rollback(mark);
                foreach(var p in candidate)
                    if(p.graphNodeId<0)surfaces.Remove(p);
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

        List<Candidate> Candidates(RoomMaker.Platform p,RoomMaker.Platform near,RoomMaker.Platform far,
            Vector2 goal,int remaining,List<RoomMaker.Platform> path,int lo,int hi,int route,int variant,int index)
        {
            var result=new List<Candidate>();
            int minY=Mathf.Max(minBottom+p.thickness-1,
                near.position.y-rise+MinSurface(near)-MaxSurface(p));
            // The local top offsets are nonpositive; account for their relief.
            int maxY=near.position.y+rise-MinSurface(p);
            int horizontal=Mathf.CeilToInt(reach[rise]+(near.width+p.width)*.5f+2);
            int minX=near.position.x-horizontal,maxX=near.position.x+horizontal;
            if(remaining==0)
            {
                minY=Mathf.Max(minY,far.position.y-rise+MinSurface(far)-MaxSurface(p));
                maxY=Mathf.Min(maxY,far.position.y+rise-MinSurface(p));
                int h=Mathf.CeilToInt(reach[rise]+(far.width+p.width)*.5f+2);
                minX=Mathf.Max(minX,far.position.x-h);maxX=Mathf.Min(maxX,far.position.x+h);
            }
            // Necessary reach bound for the still-unrealized chain.
            float remainingX=(p.width+far.width)*.5f+(remaining+1)*reach[rise];
            float remainingY=(remaining+1)*rise-MinSurface(p)-MinSurface(far);
            for(int j=lo;j<=hi;j++)
            {remainingX+=path[j].width;remainingY-=MinSurface(path[j]);}
            int seed=SeedUtility.Derive(SeedUtility.Attempt(g.LayoutSeed,attempt),
                SeedUtility.Derive(route,variant*257+index));
            for(int y=minY;y<=maxY;y++)
            for(int x=minX;x<=maxX;x++)
            {
                if(Mathf.Abs(x-far.position.x)>remainingX||Mathf.Abs(y-far.position.y)>remainingY)continue;
                p.position=new Vector2Int(x,y);
                if(!CanReach(near,p)||(remaining==0&&!CanReach(far,p)))continue;
                bool clear=true;
                foreach(var q in placed)if(Crowded(p,q)){clear=false;break;}
                if(!clear)continue;
                float noise=RoomTerrainGeometry.ValueNoise(SeedUtility.Derive(seed,y),x*.21f);
                float d=Vector2.Distance(p.position,goal);
                float progress=Vector2.Distance(p.position,far.position)/(remaining+1);
                // Geometry dominates; noise breaks ties and varies paths.
                result.Add(new Candidate{Position=p.position,Score=d+progress*.25f+noise*2f});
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

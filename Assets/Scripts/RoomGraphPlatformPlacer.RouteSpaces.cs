using System;
using System.Collections.Generic;
using UnityEngine;
using Stopwatch = System.Diagnostics.Stopwatch;

public static partial class RoomGraphPlatformPlacer
{
    private sealed partial class Search
    {
        // v9: a route owns a broad, movable planning corridor, not a narrow
        // exclusion strip around a guessed jump. No shape is committed while
        // the corridor and its endpoints are being optimized.
        sealed class RouteSpace
        {
            public Job Job;
            public Vector2[] Center;
            public float HalfWidth,HalfHeight;
            public float PreferredLength;
            public Vector2 StartDirection,EndDirection;
            public readonly List<RectInt> Regions=new List<RectInt>();
        }
        readonly List<RouteSpace> routeSpaces=new List<RouteSpace>();
        List<int>[] routeNeighbours;
        Vector2Int[] routePrior;
        bool[] routeAnchor;

        static Vector2Int Tile(Vector2 p)=>new Vector2Int(Mathf.RoundToInt(p.x),Mathf.RoundToInt(p.y));

        void InitRouteSpaces(List<int> anchors,int variant)
        {
            routeSpaces.Clear();
            // Hints are only a topology-shaped initial guess. All logical
            // nodes, including every door and hub, remain movable.
            Vector2 center=Vector2.zero;
            foreach(int id in anchors)center+=hints[id];
            center/=Mathf.Max(1,anchors.Count);
            foreach(int id in anchors)
            {
                Vector2 d=hints[id]-center;
                float sx=variant==1?1.12f:variant==2?.90f:1f;
                float sy=variant==1?.85f:variant==2?1.23f:1f;
                shapes[id].position=Tile(new Vector2(rootX+d.x*sx,originY+d.y*sy));
            }
            UpdateRingCenter();
            foreach(var job in jobs)
            {
                var ids=job.Route.NodeIds;
                var path=new List<RoomMaker.Platform>();
                float widest=0;
                foreach(int id in ids){path.Add(shapes[id]);widest=Mathf.Max(widest,shapes[id].width);}
                var centerline=PathHints(path,job.Route,variant==0?0:variant);
                float length=0;
                for(int i=1;i<path.Count;i++)
                    length+=(path[i-1].width+path[i].width)*.5f+Mathf.Max(body+1,reach[rise]*.37f);
                var space=new RouteSpace{Job=job,Center=centerline,PreferredLength=length,
                    StartDirection=(centerline[1]-centerline[0]).normalized,
                    EndDirection=(centerline[centerline.Length-2]-centerline[centerline.Length-1]).normalized,
                    HalfWidth=widest*.5f+body+Mathf.Max(3,reach[rise]*.27f),
                    HalfHeight=head+Mathf.Max(3,rise*.65f)};
                routeSpaces.Add(space);
                // Allocate the corridor before laying out its platforms.
                RefreshRegions(space);
                for(int i=1;i<ids.Count-1;i++)
                    if(!routeAnchor[ids[i]])shapes[ids[i]].position=Tile(centerline[i]);
            }
            for(int i=0;i<shapes.Length;i++)routePrior[i]=shapes[i].position;
        }

        void RefreshRegions(RouteSpace space)
        {
            space.Regions.Clear();
            for(int i=1;i<space.Center.Length;i++)
            {
                Vector2 a=space.Center[i-1],b=space.Center[i];
                int x0=Mathf.FloorToInt(Mathf.Min(a.x,b.x)-space.HalfWidth);
                int x1=Mathf.CeilToInt(Mathf.Max(a.x,b.x)+space.HalfWidth);
                int y0=Mathf.FloorToInt(Mathf.Min(a.y,b.y)-space.HalfHeight);
                int y1=Mathf.CeilToInt(Mathf.Max(a.y,b.y)+space.HalfHeight);
                space.Regions.Add(new RectInt(x0,y0,Mathf.Max(1,x1-x0),Mathf.Max(1,y1-y0)));
            }
        }

        void ReflowRouteSpaces()
        {
            foreach(var space in routeSpaces)
            {
                var ids=space.Job.Route.NodeIds;
                Vector2 left=shapes[ids[0]].position,right=shapes[ids[ids.Count-1]].position;
                Vector2 dl=left-space.Center[0],dr=right-space.Center[ids.Count-1];
                for(int i=1;i<ids.Count-1;i++)
                {
                    Vector2 shifted=space.Center[i]+Vector2.Lerp(dl,dr,i/(float)(ids.Count-1));
                    space.Center[i]=Vector2.Lerp(shifted,shapes[ids[i]].position,.35f);
                }
                space.Center[0]=left;space.Center[ids.Count-1]=right;
                RefreshRegions(space);
            }
        }

        float RouteEdgeCost(int id,int other)
        {
            var a=shapes[id];var b=shapes[other];
            Vector2 d=(Vector2)(a.position-b.position);
            float horizontal=Mathf.Max(0,Mathf.Abs(d.x)-(a.width+b.width)*.5f);
            float target=Mathf.Max(body+1,reach[rise]*.37f);
            float usage=horizontal/Mathf.Max(1,reach[rise]);
            float vertical=Mathf.Abs(d.y)/Mathf.Max(1,rise);
            float result=3f*Mathf.Pow(Mathf.Max(0,usage-.65f),2)+4f*Mathf.Pow(Mathf.Max(0,vertical-.60f),2);
            result+=.35f*Mathf.Abs(horizontal-target)/Mathf.Max(1,target);
            // A vertical approach can work, but perfectly stacked platforms
            // tend to block takeoff/landing even when a reach envelope passes.
            if(Mathf.Abs(d.x)<(a.width+b.width)*.35f)
                result+=1.2f*(1f-Mathf.Abs(d.x)/Mathf.Max(1,(a.width+b.width)*.35f));
            if(!CanReach(a,b))result+=80f+4f*(usage+vertical);
            return result;
        }

        float PairCost(int id,int other)
        {
            var a=shapes[id];var b=shapes[other];
            RectInt x=SpaceFootprint(a),y=b.Bounds;
            int w=Mathf.Min(x.xMax,y.xMax)-Mathf.Max(x.xMin,y.xMin);
            int h=Mathf.Min(x.yMax,y.yMax)-Mathf.Max(x.yMin,y.yMin);
            float cost=w>0&&h>0?100f+2f*w*h:0f;
            if(a.type==RoomMaker.Platform.PlatformType.Door&&b.type==RoomMaker.Platform.PlatformType.Door)
            {
                float missing=doorSpacing-Vector2Int.Distance(a.position,b.position);
                if(missing>0)cost+=100f+missing*missing;
            }
            return cost;
        }

        float RouteNodeCost(int id)
        {
            report.RouteSpaceScores++;
            var p=shapes[id];
            float score=inside(p)?0:100000f;
            for(int j=0;j<shapes.Length;j++)if(j!=id)score+=PairCost(id,j);
            foreach(int other in routeNeighbours[id])score+=RouteEdgeCost(id,other);
            score+=.018f*Vector2Int.Distance(p.position,routePrior[id]);
            foreach(var space in routeSpaces)
            {
                var ids=space.Job.Route.NodeIds;
                int at=ids.IndexOf(id);
                if(at>=0)
                {
                    // Endpoints may move freely against a weak topology
                    // prior. Intermediate nodes stay near their broad lane.
                    if(at>0&&at<ids.Count-1)
                        score+=.10f*Vector2.Distance(p.position,space.Center[at])/Mathf.Max(1,space.HalfWidth);
                    if(at==0||at==ids.Count-1)
                    {
                        int near=at==0?1:ids.Count-2;
                        Vector2 direction=(Vector2)(shapes[ids[near]].position-p.position);
                        Vector2 expected=at==0?space.StartDirection:space.EndDirection;
                        if(direction.sqrMagnitude>.01f&&expected.sqrMagnitude>.01f)
                            score+=.35f*(1f-Vector2.Dot(direction.normalized,expected));
                        float length=0;
                        for(int k=1;k<ids.Count;k++)
                            length+=Vector2Int.Distance(shapes[ids[k-1]].position,shapes[ids[k]].position);
                        score+=.25f*Mathf.Abs(length-space.PreferredLength)/Mathf.Max(1,space.PreferredLength);
                    }
                    continue;
                }
                // A foreign solid in another route's interior corridor
                // incurs a soft cost; overlapping AIR corridors do not.
                float penalty=0;
                for(int k=1;k<space.Center.Length;k++)
                {
                    if(!space.Regions[k-1].Overlaps(p.Bounds))continue;
                    Vector2 a=space.Center[k-1],d=space.Center[k]-a;
                    float t=d.sqrMagnitude>.01f?Mathf.Clamp01(Vector2.Dot((Vector2)p.position-a,d)/d.sqrMagnitude):0;
                    if(t<.18f||t>.82f)continue;
                    Vector2 delta=(Vector2)p.position-(a+t*d);
                    float dist=new Vector2(delta.x/space.HalfWidth,delta.y/space.HalfHeight).magnitude;
                    penalty=Mathf.Max(penalty,Mathf.Max(0,1f-dist)*2f);
                }
                score+=penalty;
            }
            return score;
        }

        float RoutePlanCost()
        {
            float cost=0;
            for(int i=0;i<shapes.Length;i++)cost+=RouteNodeCost(i);
            return cost;
        }

        bool RoutePlanFits()
        {
            for(int i=0;i<shapes.Length;i++)
            {
                if(!inside(shapes[i]))return false;
                for(int j=i+1;j<shapes.Length;j++)if(PairCost(i,j)>0||PairCost(j,i)>0)return false;
                foreach(int j in routeNeighbours[i])if(j>i&&!CanReach(shapes[i],shapes[j]))return false;
            }
            return true;
        }

        void SweepRoutePlan(int passes,int variant,bool[] focus=null)
        {
            // Gauss-Seidel local descent, all nodes (not just landings).
            // Coarse work is bounded independently of exact jump probes.
            for(int pass=0;pass<passes;pass++)
            {
                int step=Mathf.Max(1,Mathf.RoundToInt(rise*(pass<2?.50f:pass<4?.25f:.13f)));
                bool moved=false;
                // Visit the most constrained platforms first. Count feasible
                // local positions using only hard geometric constraints; use
                // degree and the original sweep direction for stable ties.
                var order=new List<int>();
                var feasible=new int[shapes.Length];
                for(int id=0;id<shapes.Length;id++)
                {
                    if(focus!=null&&!focus[id])continue;
                    order.Add(id);
                    var p=shapes[id];var origin=p.position;
                    try
                    {
                        for(int y=-1;y<=1;y++)for(int x=-1;x<=1;x++)
                        {
                            p.position=origin+new Vector2Int(x*step,y*step);
                            if(!inside(p))continue;
                            bool fits=true;
                            for(int j=0;j<shapes.Length&&fits;j++)
                                if(j!=id&&(PairCost(id,j)>0||PairCost(j,id)>0))fits=false;
                            foreach(int j in routeNeighbours[id])
                                if(fits&&!CanReach(p,shapes[j]))fits=false;
                            if(fits)feasible[id]++;
                        }
                    }
                    finally{p.position=origin;}
                }
                bool forward=(pass+variant)%2==0;
                order.Sort((a,b)=>
                {
                    int c=feasible[a].CompareTo(feasible[b]);
                    if(c!=0)return c;
                    c=routeNeighbours[b].Count.CompareTo(routeNeighbours[a].Count);
                    return c!=0?c:forward?a.CompareTo(b):b.CompareTo(a);
                });
                foreach(int id in order)
                {
                    var p=shapes[id];var start=p.position;var best=start;
                    float score=RouteNodeCost(id);
                    for(int y=-1;y<=1;y++)for(int x=-1;x<=1;x++)
                    {
                        if(x==0&&y==0)continue;
                        p.position=start+new Vector2Int(x*step,y*step);
                        float cost=RouteNodeCost(id);
                        if(cost<score-.0001f){score=cost;best=p.position;}
                    }
                    p.position=best;
                    if(best!=start){moved=true;report.RouteSpaceMoves++;}
                }
                ReflowRouteSpaces();report.RouteSpaceSweeps++;
                if(!moved&&pass>=4)break;
            }
        }

        // Exact checks are performed with ALL proposed solids indexed at
        // once, not just the endpoints of a route. Store positive witnesses
        // using the existing attempt-local v8.7 mechanism.
        bool[] PreviewRoutePlan(List<RoomMaker.Platform> geometry,List<(RoomMaker.Platform,RoomMaker.Platform)> links)
        {
            long stamp=Stopwatch.GetTimestamp();
            report.CaptureEntranceWitnesses=true;
            bool[] result;
            try{result=preview(geometry,links);}
            finally
            {
                report.CaptureEntranceWitnesses=false;
                report.RouteSpacePreviewTicks+=Stopwatch.GetTimestamp()-stamp;
            }
            report.RouteSpacePreviews++;report.RouteSpaceLinks+=links.Count;
            foreach(bool ok in result)if(ok)report.RouteSpacePassed++;
            return result;
        }

        void PublishRouteSpaces(List<int> anchors)
        {
            reservations.Clear();anchorBounds.Clear();
            foreach(int id in anchors)anchorBounds.Add(shapes[id].Bounds);
            foreach(var space in routeSpaces)
                foreach(var b in space.Regions)reservations.Add(new Reservation{JobId=space.Job.Id,RouteId=space.Job.RouteIndex,Kind=space.Job.Route.Kind,Bounds=b});
            report.Regions=reservations.Count;report.Jobs=jobs.Count;
            var cells=new Dictionary<Vector2Int,int>();var overlaps=new HashSet<Vector2Int>();
            int lx=int.MaxValue,ly=int.MaxValue,hx=int.MinValue,hy=int.MinValue;
            foreach(var r in reservations)
            {
                var b=r.Bounds;lx=Mathf.Min(lx,b.xMin);ly=Mathf.Min(ly,b.yMin);hx=Mathf.Max(hx,b.xMax);hy=Mathf.Max(hy,b.yMax);
                for(int y=b.yMin;y<b.yMax;y++)for(int x=b.xMin;x<b.xMax;x++)
                {
                    var cell=new Vector2Int(x,y);
                    if(cells.TryGetValue(cell,out int owner)){if(owner!=r.JobId)overlaps.Add(cell);}
                    else cells.Add(cell,r.JobId);
                }
            }
            report.Area=cells.Count;report.Overlap=overlaps.Count;
            report.PlanArea=lx<=hx&&ly<=hy?(long)(hx-lx)*(hy-ly):0;
            if(capture)
            {
                deepest=Capture();
                foreach(var p in shapes)deepest.Platforms.Add(p.Bounds);
            }
        }

        // v10: route windows are the design variables. A logical junction
        // is realized only in the intersection of its incident windows.
        // No physical platform is committed during region optimization.
        sealed class RegionLane
        {
            public Job Job;
            public Vector2 A,B;
            public float Bend;
            public float Length;
            public float[] T;
            public float[] HalfX,HalfY;
        }
        readonly List<RegionLane> regionLanes=new List<RegionLane>();
        sealed class TerrainRegion
        {
            public int Id;
            public RectInt Bounds;
            public readonly List<RoomMaker.Platform> Terrain=new List<RoomMaker.Platform>();
            public readonly Dictionary<int,RoomMaker.Platform> Ports=new Dictionary<int,RoomMaker.Platform>();
        }
        readonly Dictionary<int,TerrainRegion> terrainRegions=new Dictionary<int,TerrainRegion>();

        void AllocateTerrainRegions()
        {
            terrainRegions.Clear();
            foreach(var n in g.Nodes)
            {
                var p=shapes[n.Id];
                RectInt bounds=p.Bounds;
                int px=Mathf.Max(3,Mathf.CeilToInt(reach[rise]*.45f));
                int py=Mathf.Max(head+2,Mathf.CeilToInt(rise*.8f));
                bounds.xMin-=px;bounds.xMax+=px;bounds.yMin-=py;bounds.yMax+=py;
                var region=new TerrainRegion{Id=n.Id,Bounds=bounds};
                region.Terrain.Add(p);terrainRegions.Add(n.Id,region);
            }
            // Partition each corridor at the midpoint between logical
            // regions. The landing window and half-corridor form a region,
            // not a demand for a single physical platform.
            foreach(var lane in regionLanes)
            {
                var ids=lane.Job.Route.NodeIds;
                for(int k=0;k<ids.Count;k++)
                {
                    var region=terrainRegions[ids[k]];
                    Vector2 p=RegionPoint(lane,k);
                    Vector2 lo=p,hi=p;
                    if(k>0){var q=(p+RegionPoint(lane,k-1))*.5f;lo=Vector2.Min(lo,q);hi=Vector2.Max(hi,q);}
                    if(k+1<ids.Count){var q=(p+RegionPoint(lane,k+1))*.5f;lo=Vector2.Min(lo,q);hi=Vector2.Max(hi,q);}
                    var b=region.Bounds;
                    b.xMin=Mathf.Min(b.xMin,Mathf.FloorToInt(lo.x-lane.HalfX[k]));
                    b.xMax=Mathf.Max(b.xMax,Mathf.CeilToInt(hi.x+lane.HalfX[k]));
                    b.yMin=Mathf.Min(b.yMin,Mathf.FloorToInt(lo.y-lane.HalfY[k]));
                    b.yMax=Mathf.Max(b.yMax,Mathf.CeilToInt(hi.y+lane.HalfY[k]));
                    region.Bounds=b;
                }
            }
        }

        static bool RegionContains(RectInt bounds,RectInt solid)
            =>solid.xMin>=bounds.xMin&&solid.xMax<=bounds.xMax&&solid.yMin>=bounds.yMin&&solid.yMax<=bounds.yMax;

        bool RegionTransitionContains(int a,int b,RoomMaker.Platform p)
        {
            var ra=terrainRegions[a].Bounds;var rb=terrainRegions[b].Bounds;
            // A transition may span the common boundary, but not the
            // empty corners of the union's bounding rectangle.
            for(int x=p.Bounds.xMin;x<p.Bounds.xMax;x++)
                for(int y=p.Bounds.yMin;y<p.Bounds.yMax;y++)
                    if(!ra.Contains(new Vector2Int(x,y))&&!rb.Contains(new Vector2Int(x,y)))return false;
            return true;
        }

        int RegionConnectorBudget(int a,int b)
        {
            var ra=terrainRegions[a].Bounds;var rb=terrainRegions[b].Bounds;
            float span=Vector2Int.Distance(shapes[a].position,shapes[b].position);
            int step=Mathf.Max(2,Mathf.FloorToInt(Mathf.Min(reach[rise]*.6f,rise*.65f)));
            // Per-connection spatial budget, independent of legacy bridge cap.
            return Mathf.Clamp(Mathf.CeilToInt(span/step)+2,2,10);
        }
        Vector2 RegionPoint(RegionLane lane,int k)
        {
            float t=lane.T[k];
            Vector2 d=lane.B-lane.A;
            Vector2 normal=d.sqrMagnitude>.01f?new Vector2(-d.y,d.x).normalized:Vector2.up;
            return Vector2.Lerp(lane.A,lane.B,t)+normal*lane.Bend*Mathf.Sin(Mathf.PI*t);
        }
        void InitRegionLanes(int variant)
        {
            regionLanes.Clear();
            Vector2 mean=Vector2.zero;
            int count=0;
            foreach(var job in jobs)
            {
                var ids=job.Route.NodeIds;
                mean+=hints[ids[0]]+hints[ids[ids.Count-1]];count+=2;
            }
            mean/=Mathf.Max(1,count);
            float sx=variant%3==0?1f:variant%3==1?1.35f:.82f;
            float sy=variant%3==0?1f:variant%3==1?.85f:1.35f;
            Vector2 Seed(int id)
            {
                Vector2 d=hints[id]-mean;
                return new Vector2(rootX+d.x*sx,originY+d.y*sy);
            }
            foreach(var job in jobs)
            {
                var ids=job.Route.NodeIds;
                int n=ids.Count;
                var lane=new RegionLane{Job=job,A=Seed(ids[0]),B=Seed(ids[n-1]),
                    T=new float[n],HalfX=new float[n],HalfY=new float[n]};
                for(int k=1;k<n;k++)
                {
                    var a=shapes[ids[k-1]];var b=shapes[ids[k]];
                    lane.T[k]=lane.T[k-1]+(a.width+b.width)*.5f+Mathf.Max(body+1,reach[rise]*.32f);
                }
                lane.Length=Mathf.Max(1,lane.T[n-1]);
                for(int k=0;k<n;k++)
                {
                    lane.T[k]/=lane.Length;
                    // These windows describe allowable landing centers,
                    // not physical solids. Full platform clearance is checked below.
                    lane.HalfX[k]=Mathf.Max(2,reach[rise]*.32f);
                    lane.HalfY[k]=Mathf.Max(2,rise*.38f);
                }
                if(job.Route.Kind==TerrainRouteKind.Ring)
                {
                    Vector2 d=lane.B-lane.A;
                    Vector2 normal=d.sqrMagnitude>.01f?new Vector2(-d.y,d.x).normalized:Vector2.up;
                    float sign=Vector2.Dot((lane.A+lane.B)*.5f-new Vector2(rootX,originY),normal)<0?-1:1;
                    if(g.Context.DoorCount==2)sign=1;
                    lane.Bend=sign*Mathf.Max(rise*.7f,Vector2.Distance(lane.A,lane.B)*.18f);
                }
                else if(variant>=3)lane.Bend=(job.Id%2==0?1:-1)*rise*.6f;
                regionLanes.Add(lane);
            }
        }

        // Intersect all incident route landing windows. The center of the
        // common feasible interval is the emergent junction location.
        // Missing intersections remain a hard penalty during optimization.
        float RealizeRegions(out int missing,out int junctions)
        {
            int n=shapes.Length;
            var lo=new Vector2[n];var hi=new Vector2[n];var sum=new Vector2[n];var counts=new int[n];
            for(int id=0;id<n;id++)
            {
                lo[id]=new Vector2(float.NegativeInfinity,float.NegativeInfinity);
                hi[id]=new Vector2(float.PositiveInfinity,float.PositiveInfinity);
            }
            float cost=0;missing=0;junctions=0;
            foreach(var lane in regionLanes)
            {
                var ids=lane.Job.Route.NodeIds;
                float length=0;Vector2 last=lane.A;
                for(int k=0;k<ids.Count;k++)
                {
                    int id=ids[k];Vector2 p=RegionPoint(lane,k);
                    var half=new Vector2(lane.HalfX[k],lane.HalfY[k]);
                    lo[id]=Vector2.Max(lo[id],p-half);hi[id]=Vector2.Min(hi[id],p+half);
                    sum[id]+=p;counts[id]++;
                    if(k>0)length+=Vector2.Distance(last,p);
                    last=p;
                }
                cost+=.15f*Mathf.Abs(length-lane.Length)/Mathf.Max(1,lane.Length);
            }
            for(int id=0;id<n;id++)
            {
                if(counts[id]==0)
                {
                    // A zero-door room can contain only its entry.
                    shapes[id].position=new Vector2Int(rootX,originY);
                    continue;
                }
                if(counts[id]>1)junctions++;
                float dx=Mathf.Max(0,lo[id].x-hi[id].x),dy=Mathf.Max(0,lo[id].y-hi[id].y);
                if(dx>0||dy>0){missing++;cost+=100+dx*dx+dy*dy;}
                Vector2 p=sum[id]/counts[id];
                p.x=dx>0?(lo[id].x+hi[id].x)*.5f:Mathf.Clamp(p.x,lo[id].x,hi[id].x);
                p.y=dy>0?(lo[id].y+hi[id].y)*.5f:Mathf.Clamp(p.y,lo[id].y,hi[id].y);
                shapes[id].position=Tile(p);
                // Rounding must not create a junction outside the common window.
                if(dx==0&&dy==0&&(shapes[id].position.x<lo[id].x||shapes[id].position.x>hi[id].x||
                    shapes[id].position.y<lo[id].y||shapes[id].position.y>hi[id].y))
                {missing++;cost+=100;}
            }
            return cost;
        }

        float RegionLayoutCost(out int missing,out int junctions,out int bounds,out int crowded,out int unreachable)
        {
            report.RegionScores++;
            float cost=RealizeRegions(out missing,out junctions);
            bounds=0;crowded=0;unreachable=0;
            for(int i=0;i<shapes.Length;i++)
            {
                if(!inside(shapes[i])){bounds++;cost+=100000;}
                for(int j=i+1;j<shapes.Length;j++)
                {
                    float pair=PairCost(i,j)+PairCost(j,i);
                    if(pair>0){crowded++;cost+=pair;}
                }
                foreach(int j in routeNeighbours[i])if(j>i)
                {
                    if(!CanReach(shapes[i],shapes[j]))unreachable++;
                    // A logical edge is a corridor demand, not a single jump.
                    // Penalize estimated connector demand instead of direct reach.
                    Vector2 delta=(Vector2)(shapes[i].position-shapes[j].position);
                    float horizontal=Mathf.Max(0,Mathf.Abs(delta.x)-(shapes[i].width+shapes[j].width)*.5f);
                    cost+=2f*Mathf.Max(0,horizontal/Mathf.Max(1,reach[rise])-.7f)
                        +2f*Mathf.Max(0,Mathf.Abs(delta.y)/Mathf.Max(1,rise)-.65f);
                }
            }
            return cost;
        }

        // Move or deform whole corridors. Endpoints are region endpoints,
        // not committed hub/door positions. Junctions are recomputed after
        // each proposal. Work is bounded by a fixed number of evaluations.
        void OptimizeRegionLanes(int variant,int passes)
        {
            for(int pass=0;pass<passes;pass++)
            {
                float step=Mathf.Max(1,rise*(pass<2?.8f:pass<4?.4f:.2f));
                for(int index=0;index<regionLanes.Count;index++)
                {
                    var lane=regionLanes[(pass+variant)%2==0?index:regionLanes.Count-1-index];
                    Vector2 a=lane.A,b=lane.B,bestA=a,bestB=b;
                    float bend=lane.Bend,bestBend=bend;
                    float best=RegionLayoutCost(out _,out _,out _,out _,out _);
                    for(int mode=0;mode<4;mode++)
                    for(int direction=0;direction<(mode==3?2:8);direction++)
                    {
                        lane.A=a;lane.B=b;lane.Bend=bend;
                        float angle=direction*Mathf.PI*.25f;
                        Vector2 delta=new Vector2(Mathf.Cos(angle),Mathf.Sin(angle))*step;
                        if(mode==0){lane.A+=delta;lane.B+=delta;}
                        else if(mode==1)lane.A+=delta;
                        else if(mode==2)lane.B+=delta;
                        else lane.Bend+=direction==0?step:-step;
                        float score=RegionLayoutCost(out _,out _,out _,out _,out _);
                        if(score<best-.0001f)
                        {best=score;bestA=lane.A;bestB=lane.B;bestBend=lane.Bend;}
                    }
                    if(bestA!=a||bestB!=b||bestBend!=bend)report.RegionMoves++;
                    lane.A=bestA;lane.B=bestB;lane.Bend=bestBend;
                }
                report.RegionSweeps++;
            }
            RealizeRegions(out _,out _);
        }

        void PublishRegionLanes(List<int> anchors)
        {
            routeSpaces.Clear();
            foreach(var lane in regionLanes)
            {
                var ids=lane.Job.Route.NodeIds;
                var line=new Vector2[ids.Count];float widest=0;
                for(int k=0;k<ids.Count;k++){line[k]=RegionPoint(lane,k);widest=Mathf.Max(widest,shapes[ids[k]].width);}
                var space=new RouteSpace{Job=lane.Job,Center=line,PreferredLength=lane.Length,
                    HalfWidth=widest*.5f+lane.HalfX[0],HalfHeight=head+lane.HalfY[0]};
                RefreshRegions(space);routeSpaces.Add(space);
            }
            PublishRouteSpaces(anchors);
        }

        // A region owns an encounter representative plus any physical
        // traversal platforms needed by its incident connections. Connector
        // count is determined by geometry, never by the logical node count.
        bool RegionConnectorFits(RoomMaker.Platform p,List<RoomMaker.Platform> geometry)
        {
            if(!inside(p))return false;
            foreach(var other in geometry)
                if(Crowded(p,other)||Crowded(other,p))return false;
            return true;
        }

        // Search a bounded lattice of landing sites in the two assigned
        // regions, then find a short chain in the physical reach graph.
        // The sites are not fixed samples along a representative-to-
        // representative line. Each link must clear the full solid set.
        bool BuildRegionConnection(int a,int b,int route,int limit,List<RoomMaker.Platform> geometry,
            out List<RoomMaker.Platform> chain,bool forceConnector=false)
        {
            chain=new List<RoomMaker.Platform>{shapes[a]};
            var from=shapes[a];var to=shapes[b];
            if(!forceConnector&&CanReach(from,to)&&CanReach(to,from)){chain.Add(to);return true;}
            if(limit<=0)return false;
            var ra=terrainRegions[a].Bounds;var rb=terrainRegions[b].Bounds;
            int x0=Mathf.Min(ra.xMin,rb.xMin),x1=Mathf.Max(ra.xMax,rb.xMax);
            int y0=Mathf.Min(ra.yMin,rb.yMin),y1=Mathf.Max(ra.yMax,rb.yMax);
            int dx=Mathf.Max(2,Mathf.CeilToInt((x1-x0)/18f));
            int dy=Mathf.Max(2,Mathf.CeilToInt((y1-y0)/14f));
            var positions=new HashSet<Vector2Int>();
            var sites=new List<RoomMaker.Platform>{from,to};
            var probe=Bridge(route,0);
            void AddSite(Vector2Int pos)
            {
                if(!positions.Add(pos)||sites.Count>=240)return;
                probe.position=pos;report.RegionConnectorProbes++;
                if(!RegionTransitionContains(a,b,probe)||!RegionConnectorFits(probe,geometry))return;
                var p=Bridge(route,sites.Count);p.position=pos;
                bool inA=RegionContains(ra,p.Bounds),inB=RegionContains(rb,p.Bounds);
                if(inA||!inB)p.terrainRegionIds.Add(a);
                if(inB||!inA)p.terrainRegionIds.Add(b);
                sites.Add(p);
            }
            // Near-port samples first; lattice covers the rest of the region.
            Vector2 start=from.position,end=to.position;
            for(int k=1;k<=limit;k++)
                for(int j=1;j<=k;j++)
                {
                    var q=Tile(Vector2.Lerp(start,end,j/(float)(k+1)));
                    AddSite(q);AddSite(q+new Vector2Int(dx,dy));AddSite(q-new Vector2Int(dx,dy));
                    AddSite(q+new Vector2Int(-dx,dy));AddSite(q+new Vector2Int(dx,-dy));
                }
            for(int y=y0;y<y1;y+=dy)for(int x=x0;x<x1;x+=dx)AddSite(new Vector2Int(x,y));
            surfaces.Remove(probe);
            // Bounded beam search: retain alternatives so one blocked
            // landing does not freeze the rest of the connection.
            var frontier=new List<List<int>>{new List<int>{0}};
            List<int> answer=null;
            for(int depth=0;depth<=limit&&frontier.Count>0&&answer==null;depth++)
            {
                var next=new List<List<int>>();
                foreach(var path in frontier)
                {
                    int last=path[path.Count-1];var p=sites[last];
                    if((!forceConnector||path.Count>1)&&CanReach(p,to)&&CanReach(to,p))
                    {answer=path;break;}
                    if(depth==limit)continue;
                    var options=new List<int>();
                    for(int j=2;j<sites.Count;j++)
                    {
                        if(path.Contains(j)||!CanReach(p,sites[j])||!CanReach(sites[j],p))continue;
                        bool fits=true;
                        foreach(int prior in path)if(prior>=2&&(Crowded(sites[j],sites[prior])||Crowded(sites[prior],sites[j]))){fits=false;break;}
                        if(fits)options.Add(j);
                    }
                    options.Sort((i,j)=>
                    {
                        int c=Vector2Int.Distance(sites[i].position,to.position).CompareTo(Vector2Int.Distance(sites[j].position,to.position));
                        return c!=0?c:i.CompareTo(j);
                    });
                    for(int j=0;j<Mathf.Min(6,options.Count);j++)
                    {var candidate=new List<int>(path);candidate.Add(options[j]);next.Add(candidate);}
                }
                next.Sort((i,j)=>
                {
                    int c=Vector2Int.Distance(sites[i[i.Count-1]].position,to.position).CompareTo(Vector2Int.Distance(sites[j[j.Count-1]].position,to.position));
                    return c!=0?c:i[i.Count-1].CompareTo(j[j.Count-1]);
                });
                if(next.Count>12)next.RemoveRange(12,next.Count-12);
                frontier=next;
            }
            var retained=new HashSet<RoomMaker.Platform>();
            if(answer!=null)
            {
                for(int k=1;k<answer.Count;k++)
                {
                    var p=sites[answer[k]];geometry.Add(p);chain.Add(p);retained.Add(p);
                    foreach(int id in p.terrainRegionIds)terrainRegions[id].Terrain.Add(p);
                }
                chain.Add(to);
                terrainRegions[a].Ports[b]=chain[1];terrainRegions[b].Ports[a]=chain[chain.Count-2];
            }
            for(int i=2;i<sites.Count;i++)if(!retained.Contains(sites[i]))surfaces.Remove(sites[i]);
            if(answer==null)report.JobFailures.Add($"region connection {a}-{b} failed sites={sites.Count-2} budget={limit} delta={to.position-from.position}");
            return answer!=null;
        }

        bool RealizeRegionTerrain(List<RoomMaker.Platform> geometry,
            List<(RoomMaker.Platform,RoomMaker.Platform)> links,
            List<List<RoomMaker.Platform>> routes)
        {
            geometry.Clear();geometry.AddRange(shapes);links.Clear();routes.Clear();
            AllocateTerrainRegions();
            var chains=new Dictionary<(int,int),List<RoomMaker.Platform>>();
            // Resolve each undirected logical edge once; repeated route
            // occurrences reuse the same physical transition.
            var ordered=new List<TerrainGraphEdge>(g.Edges);
            ordered.Sort((x,y)=>
            {
                int c=Vector2Int.Distance(shapes[y.A].position,shapes[y.B].position)
                    .CompareTo(Vector2Int.Distance(shapes[x.A].position,shapes[x.B].position));
                if(c!=0)return c;
                c=x.A.CompareTo(y.A);return c!=0?c:x.B.CompareTo(y.B);
            });
            foreach(var edge in ordered)
            {
                int a=Mathf.Min(edge.A,edge.B),b=Mathf.Max(edge.A,edge.B);
                int remaining=Mathf.Max(0,Mathf.Min(128,g.Edges.Count*6)-(geometry.Count-shapes.Length));
                if(!BuildRegionConnection(a,b,a*shapes.Length+b,Mathf.Min(remaining,RegionConnectorBudget(a,b)),geometry,out var chain))
                {report.RegionConnectionFailures++;return false;}
                chains[(a,b)]=chain;
                for(int k=1;k<chain.Count;k++)links.Add((chain[k-1],chain[k]));
            }
            foreach(var route in g.Routes)
            {
                var path=new List<RoomMaker.Platform>{shapes[route.NodeIds[0]]};
                for(int k=1;k<route.NodeIds.Count;k++)
                {
                    int a=route.NodeIds[k-1],b=route.NodeIds[k];
                    if(!chains.TryGetValue((Mathf.Min(a,b),Mathf.Max(a,b)),out var chain))return false;
                    if(a<b)for(int j=1;j<chain.Count;j++)path.Add(chain[j]);
                    else for(int j=chain.Count-2;j>=0;j--)path.Add(chain[j]);
                }
                routes.Add(path);
            }
            return true;
        }

        public bool RunRegionPlan()
        {
            report.RegionAttempt=true;routeDeadline=budget;
            long start=Stopwatch.GetTimestamp();
            // Topology hints seed corridors only: no anchor geometry is placed.
            var anchors=AnchorHints();BuildJobs(anchors);
            routeNeighbours=new List<int>[shapes.Length];
            for(int i=0;i<shapes.Length;i++)routeNeighbours[i]=new List<int>();
            var geometry=new List<RoomMaker.Platform>(shapes);
            var links=new List<(RoomMaker.Platform,RoomMaker.Platform)>();
            var physical=new List<List<RoomMaker.Platform>>();
            foreach(var e in g.Edges)
            {
                routeNeighbours[e.A].Add(e.B);routeNeighbours[e.B].Add(e.A);
            }
            foreach(var n in g.Nodes)shapes[n.Id].terrainRegionIds.Add(n.Id);
            bool found=false;
            for(int variant=0;variant<6&&!found;variant++)
            {
                InitRegionLanes(variant);report.RegionLayouts++;
                OptimizeRegionLanes(variant,6);
                float cost=RegionLayoutCost(out int missing,out int junctions,out int bounds,out int crowded,out int unreachable);
                report.RegionJunctions=junctions;
                report.JobFailures.Add($"v10 region form={variant} cost={cost:F2} missingOverlap={missing} junctions={junctions} bounds={bounds} crowdedPairs={crowded} unreachableEdges={unreachable}");
                if(missing!=0||bounds!=0||crowded!=0)continue;
                foreach(var p in geometry)if(p.graphNodeId<0)surfaces.Remove(p);
                if(!RealizeRegionTerrain(geometry,links,physical))continue;
                report.RegionCoarsePassed++;
                report.RegionPhysicalPlatforms=geometry.Count;
                report.JobFailures.Add($"v10 region realization logical={shapes.Length} physical={geometry.Count} connectors={geometry.Count-shapes.Length}");
                var result=PreviewRoutePlan(geometry,links);
                int passed=0;foreach(bool ok in result)if(ok)passed++;
                report.JobFailures.Add($"v10 region exact={passed}/{links.Count}");
                found=passed==links.Count;
            }
            report.AnchorTicks+=Stopwatch.GetTimestamp()-start;
            start=Stopwatch.GetTimestamp();
            if(found||capture)PublishRegionLanes(anchors);
            report.ReservationTicks+=Stopwatch.GetTimestamp()-start;
            if(!found){Failure="v10 region plan infeasible";return false;}
            report.ReuseEntranceWitnesses=true;
            try
            {
                foreach(var p in geometry)
                {
                    var neighbours=new List<RoomMaker.Platform>();
                    foreach(var edge in links)
                    {
                        var other=edge.Item1==p?edge.Item2:edge.Item2==p?edge.Item1:null;
                        if(other!=null&&placedSet.Contains(other)&&!neighbours.Contains(other))neighbours.Add(other);
                    }
                    if(!Commit(p,neighbours)){Failure="v10 region commit physical platform";return false;}
                }
            }
            finally{report.ReuseEntranceWitnesses=false;}
            Routes.AddRange(physical);
            foreach(var job in jobs)resolved.Add(job.Id);
            return true;
        }

        public bool RunRouteSpaces()
        {
            report.RouteSpaceAttempt=true;routeDeadline=budget;
            long start=Stopwatch.GetTimestamp();
            var anchors=AnchorHints();BuildJobs(anchors);
            routeNeighbours=new List<int>[shapes.Length];routePrior=new Vector2Int[shapes.Length];routeAnchor=new bool[shapes.Length];
            for(int i=0;i<shapes.Length;i++)routeNeighbours[i]=new List<int>();
            foreach(int id in anchors)routeAnchor[id]=true;
            var geometry=new List<RoomMaker.Platform>(shapes);
            var links=new List<(RoomMaker.Platform,RoomMaker.Platform)>();
            var edges=new List<(int,int)>();
            foreach(var edge in g.Edges)
            {
                routeNeighbours[edge.A].Add(edge.B);routeNeighbours[edge.B].Add(edge.A);
                edges.Add((edge.A,edge.B));links.Add((shapes[edge.A],shapes[edge.B]));
            }
            bool found=false;
            // Three deterministic corridor forms, six sweeps each, with
            // at most one additional physics-guided repair per form.
            report.RouteSpaceBestCost=float.MaxValue;
            for(int variant=0;variant<3&&!found;variant++)
            {
                InitRouteSpaces(anchors,variant);report.RouteSpaceLayouts++;
                float initial=RoutePlanCost();
                if(variant==0)report.RouteSpaceInitialCost=initial;
                SweepRoutePlan(6,variant);
                float cost=RoutePlanCost();report.RouteSpaceBestCost=Mathf.Min(report.RouteSpaceBestCost,cost);
                if(!RoutePlanFits()){report.JobFailures.Add($"route space form={variant} coarse infeasible cost={cost:F2}");continue;}
                var result=PreviewRoutePlan(geometry,links);
                int passed=0;foreach(bool ok in result)if(ok)passed++;
                report.JobFailures.Add($"route space form={variant} cost={cost:F2} exact={passed}/{links.Count}");
                if(passed==links.Count){found=true;break;}
                // Failed physical edges drive a second local design pass.
                // Probe alternate positions of their endpoints (including
                // anchors) and nearby solids, rather than extending a route
                // search deadline. A changed geometry requires a new preview.
                var focus=new bool[shapes.Length];
                for(int i=0;i<edges.Count;i++)
                {
                    if(i<result.Length&&result[i])continue;
                    var edge=edges[i];focus[edge.Item1]=focus[edge.Item2]=true;
                    Vector2 mid=((Vector2)shapes[edge.Item1].position+shapes[edge.Item2].position)*.5f;
                    for(int j=0;j<shapes.Length;j++)
                        if(Vector2.Distance(shapes[j].position,mid)<reach[rise]+rise)focus[j]=true;
                    // Move the prior toward a distinct approach, so a
                    // second descent is not just the identical local minimum.
                    int id=routeAnchor[edge.Item1]&&!routeAnchor[edge.Item2]?edge.Item2:edge.Item1;
                    Vector2 d=(Vector2)(shapes[edge.Item2].position-shapes[edge.Item1].position);
                    Vector2 normal=d.sqrMagnitude>.01f?new Vector2(-d.y,d.x).normalized:Vector2.right;
                    Vector2Int shift=Tile(normal*Mathf.Max(2,rise*.35f)*(variant%2==0?1:-1));
                    shapes[id].position+=shift;routePrior[id]+=shift;
                }
                ReflowRouteSpaces();report.RouteSpaceRepairs++;
                SweepRoutePlan(4,variant+1,focus);
                cost=RoutePlanCost();report.RouteSpaceBestCost=Mathf.Min(report.RouteSpaceBestCost,cost);
                if(!RoutePlanFits())continue;
                result=PreviewRoutePlan(geometry,links);passed=0;foreach(bool ok in result)if(ok)passed++;
                report.JobFailures.Add($"route space repair form={variant} cost={cost:F2} exact={passed}/{links.Count}");
                found=passed==links.Count;
            }
            report.AnchorTicks+=Stopwatch.GetTimestamp()-start;
            start=Stopwatch.GetTimestamp();
            if(found||capture)PublishRouteSpaces(anchors);
            report.ReservationTicks+=Stopwatch.GetTimestamp()-start;
            if(!found){Failure="route space skeleton infeasible";return false;}
            // Full geometry has passed the exact edge preview. Commit using
            // existing internal-surface and protected-arc constraints, then
            // revalidate every cached witness against the current index.
            report.ReuseEntranceWitnesses=true;
            try
            {
                for(int i=0;i<shapes.Length;i++)
                {
                    var neighbours=new List<RoomMaker.Platform>();
                    foreach(int other in routeNeighbours[i])if(placedSet.Contains(shapes[other]))neighbours.Add(shapes[other]);
                    if(!Commit(shapes[i],neighbours)){Failure="route space commit node "+i;return false;}
                }
            }
            finally{report.ReuseEntranceWitnesses=false;}
            foreach(var route in g.Routes)
            {
                var path=new List<RoomMaker.Platform>();
                foreach(int id in route.NodeIds)path.Add(shapes[id]);
                Routes.Add(path);
            }
            foreach(var job in jobs)resolved.Add(job.Id);
            report.JobFailures.Add("route space full skeleton committed; floor and final validation pending");
            return true;
        }
    }
}

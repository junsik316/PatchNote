using System;
using System.Collections.Generic;
using UnityEngine;
using Stopwatch = System.Diagnostics.Stopwatch;

// Doors and shared junctions are fixed first. Each route is then realized
// independently, from both ends, using actual surface reach envelopes.
public static partial class RoomGraphPlatformPlacer
{
    public sealed class Reservation
    {
        public int JobId,RouteId;
        public TerrainRouteKind Kind;
        public RectInt Bounds;
    }
    public sealed class Snapshot
    {
        public int Seed,Attempt,FailedJob=-1;
        public string Failure;
        public readonly List<RectInt> Platforms=new List<RectInt>();
        public readonly List<RectInt> Anchors=new List<RectInt>();
        public readonly List<Reservation> Regions=new List<Reservation>();
        public readonly List<Vector2> Ports=new List<Vector2>();
        public readonly List<Vector2[]> Jumps=new List<Vector2[]>();
        public readonly List<RectInt> Rejected=new List<RectInt>();
        public readonly List<int> ResolvedJobs=new List<int>();
    }
    public sealed class Report
    {
        public int Regions,Jobs,RelaxedJobs;
        public long Area,Overlap,PlanArea,ReleasedArea;
        public long CollisionPositions,ReachPositions,ReservationRejects,ReservationPenalties,
            Samples,CommitRejects,ProtectedRejects,JumpRejects,BoundsRejects,ClearanceRejects;
        public long AnchorTicks,ReservationTicks,CandidateTicks,ValidationTicks;
        public long ProtectedTicks,JumpTicks,JumpCacheHits,JumpCacheMisses,IndexedArcs;
        public long MotionHits,MotionMisses,LandingCacheHits,LandingCacheMisses,ReachCacheHits,ReachCacheMisses,
            DuplicateEndpoints,MotionArcTrials,MotionSamplesBuilt,MotionSamplesUsed;
        public long SliceQueries,SliceFullEntries,SliceReturnedEntries;
        public int FailedJob=-1;
        public int RouteRollbacks,ReopenedJobs,RecoveryPasses,RecoveryChecks;
        public bool Recovered;
        public int ActiveProtectedJob=-1;
        public readonly Dictionary<int,int> ProtectedOwnerVotes=new Dictionary<int,int>();
        public long OwnerTrackedRejects,OwnerVotes;
        public int OwnerGuidedRollbacks,OwnerRecoveryChecks;
        public bool OwnerRecovered;
        public int SplitStage,SplitNode=-1,SplitDegree,SplitWingRoutes,SplitLayouts;
        public bool SplitRoomSuccess;
        public string SplitShape="none",AttemptFailure;
        public int SplitLinkChecks,AttemptChecks,AttemptBudget;
        public long SplitForwardProbes;
        public int SplitRelaxations,SplitPreviewLayouts,SplitPreviewLinks,SplitPreviewPassed;
        public long SplitPreviewTicks;
        public bool RouteSpaceAttempt,RouteSpaceSuccess;
        public bool RegionAttempt,RegionSuccess;
        public int RegionLayouts,RegionSweeps,RegionMoves,RegionJunctions,RegionCoarsePassed;
        public long RegionScores;
        public int RegionConnectorProbes,RegionConnectionFailures,RegionPhysicalPlatforms;
        public bool SharedHubAttempt,SharedHubSuccess;
        public int SharedHubMembers,SharedHubDifficultySpent;
        public int RouteSpaceLayouts,RouteSpaceSweeps,RouteSpaceMoves,RouteSpacePreviews,RouteSpaceLinks,RouteSpacePassed,RouteSpaceRepairs;
        public long RouteSpaceScores,RouteSpacePreviewTicks;
        public float RouteSpaceInitialCost,RouteSpaceBestCost;
        public bool CaptureEntranceWitnesses,ReuseEntranceWitnesses;
        public int EntrancePreviewLinks,EntrancePreviewPassed,EntranceSeeds,EntranceRoutes,EntranceSuccesses,EntranceRollbacks,EntranceChecks,EntranceBorrowChecks;
        public long EntrancePreviewTicks,EntranceArcHits,EntranceArcRejects;
        public int AnchorSpaceStage,AnchorSpaceEvaluations,AnchorSpaceMoves;
        public long AnchorSpaceProbes;
        public int AnchorSpaceBeforeAssigned,AnchorSpaceAfterAssigned,AnchorSpaceDemands;
        public float AnchorSpaceBeforeScore,AnchorSpaceAfterScore;
        public bool AnchorSpaceRoomSuccess;
        public int FlexibleStage;
        public bool FlexibleRoomSuccess;
        public long FlexibleConflictCandidates,FlexibleArcSearches,FlexibleAlternativeHits,
            FlexibleAcceptedCandidates,FlexibleArcReplacements,FlexibleArcRestores,FlexibleLimitRejects;
        public long EmptyCandidateLists,DirectReachRejects,DeadlineStops;
        public readonly List<string> JobFailures=new List<string>();
        public Snapshot DebugSnapshot;
        public string Summary()=> $"regions={Regions} union={Area} overlap={Overlap} plan={PlanArea} released={ReleasedArea} samples={Samples} reach-pruned={ReachPositions} collision-pruned={CollisionPositions} reservation-rejects={ReservationRejects} reservation-penalties={ReservationPenalties} commit-rejects={CommitRejects} protected={ProtectedRejects} jump={JumpRejects} bounds={BoundsRejects} clearance={ClearanceRejects} relaxed={RelaxedJobs}";
    }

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
        int attempt,int maxChecks,int maxBridges,int relaxIterations,bool useReservations,float reservationPenalty,bool capture,Report report,Func<List<Vector2[]>> captureJumps,
        Func<int,RoomMaker.Platform,List<RoomMaker.Platform>,bool> accept,
        Action<RoomMaker.Platform> undo,Func<RoomMaker.Platform,RoomMaker.Platform,bool> connect,
        Func<int> arcMark,Action<int> trimArcs,int recoveryPasses,int recoveryChecks,
        int ownerPasses,int ownerChecks,int flexibleStage,int anchorSpaceStage,int anchorSpacePasses,
        int splitStage,int splitNode,Func<RoomMaker.Platform,bool> inside,bool jointEntrances,bool routeSpaces,
        Func<List<RoomMaker.Platform>,List<(RoomMaker.Platform,RoomMaker.Platform)>,bool[]> preview,out int checks,
        out List<List<RoomMaker.Platform>> physicalRoutes,out string failure)
    {
        var s=new Search(graph,shapes,rootX,originY,minBottom,doorSpacing,safeRise,
            bodySpan,headClearance,safeReach,attempt,maxChecks,maxBridges,relaxIterations,accept,undo,connect,useReservations,reservationPenalty,capture,report,captureJumps,arcMark,trimArcs,recoveryPasses,recoveryChecks,ownerPasses,ownerChecks,flexibleStage,anchorSpaceStage,anchorSpacePasses,splitStage,splitNode,inside,jointEntrances,preview);
        bool ok=report.RegionAttempt?s.RunRegionPlan():routeSpaces?s.RunRouteSpaces():s.Run();
        if(ok)s.CompleteSplitRoutes();
        checks=s.Checks;physicalRoutes=s.Routes;failure=s.Failure;
        report.AttemptChecks=checks;report.AttemptBudget=s.Budget;report.AttemptFailure=ok?null:failure;
        report.RecoveryChecks=s.RecoveryWork;
        s.Finish(ok);
        if(!ok)s.Rollback(0);
        return ok;
    }

    private sealed partial class Search
    {
        readonly RoomTerrainGraph g;
        readonly RoomMaker.Platform[] shapes;
        readonly int rootX,originY,minBottom,doorSpacing,rise,head,attempt,maxBridges,relaxIterations;
        int budget;
        public int Budget=>budget;
        readonly int recoveryPasses,recoveryChecks,ownerPasses,ownerChecks,flexibleStage;
        int ownerPass;
        readonly int anchorSpaceStage,anchorSpacePasses,splitStage,splitNode;
        int WingId=>g.Nodes.Count;
        int DeckId=>g.Nodes.Count+1;
        bool HasSplit=>splitStage>0&&splitNode>=0;
        readonly Func<RoomMaker.Platform,bool> inside;
        readonly Func<List<RoomMaker.Platform>,List<(RoomMaker.Platform,RoomMaker.Platform)>,bool[]> preview;
        readonly Dictionary<int,int> splitPressure=new Dictionary<int,int>();
        readonly bool jointEntrances;
        readonly Dictionary<int,Vector2Int?[]> entranceSeeds=new Dictionary<int,Vector2Int?[]>();
        readonly List<Reservation> entranceFootprints=new List<Reservation>();
        readonly Dictionary<TerrainGraphRoute,Vector2?[]> approachGoals=new Dictionary<TerrainGraphRoute,Vector2?[]>();
        readonly Dictionary<int,RoomMaker.Platform> spaceBridges=new Dictionary<int,RoomMaker.Platform>();
        readonly Func<int> arcMark;
        readonly Action<int> trimArcs;
        int recoveryPass;
        sealed class Checkpoint
        {
            public int Placed,Arcs,RouteCount,Used;
        }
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
        public int RecoveryWork;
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
        readonly bool useReservations,capture;
        readonly float reservationPenalty;
        readonly Report report;
        readonly Func<List<Vector2[]>> captureJumps;
        readonly List<Reservation> reservations=new List<Reservation>();
        readonly HashSet<int> resolved=new HashSet<int>();
        readonly List<RectInt> anchorBounds=new List<RectInt>();
        readonly List<Vector2> ports=new List<Vector2>();
        readonly List<RectInt> rejected=new List<RectInt>();
        readonly Dictionary<int,Vector2[]> jobPorts=new Dictionary<int,Vector2[]>();
        int activeJob=-1,bestDepth=-1;
        Snapshot deepest;

        public Search(RoomTerrainGraph graph,RoomMaker.Platform[] shapes,int rootX,int originY,
            int minBottom,int doorSpacing,int rise,float body,int head,Func<float,float> safeReach,
            int attempt,int budget,int maxBridges,int relaxIterations,
            Func<int,RoomMaker.Platform,List<RoomMaker.Platform>,bool> accept,Action<RoomMaker.Platform> undo,
            Func<RoomMaker.Platform,RoomMaker.Platform,bool> connect,bool useReservations,float reservationPenalty,bool capture,Report report,Func<List<Vector2[]>> captureJumps,
            Func<int> arcMark,Action<int> trimArcs,int recoveryPasses,int recoveryChecks,
            int ownerPasses,int ownerChecks,int flexibleStage,int anchorSpaceStage,int anchorSpacePasses,
            int splitStage,int splitNode,Func<RoomMaker.Platform,bool> inside,bool jointEntrances,
            Func<List<RoomMaker.Platform>,List<(RoomMaker.Platform,RoomMaker.Platform)>,bool[]> preview)
        {
            g=graph;this.shapes=shapes;this.rootX=rootX;this.originY=originY;this.minBottom=minBottom;
            this.doorSpacing=doorSpacing;this.rise=rise;this.body=body;this.head=head;
            this.attempt=attempt;this.budget=budget;this.maxBridges=maxBridges;
            this.arcMark=arcMark;this.trimArcs=trimArcs;
            this.recoveryPasses=recoveryPasses;this.recoveryChecks=recoveryChecks;
            this.ownerPasses=ownerPasses;this.ownerChecks=ownerChecks;this.flexibleStage=flexibleStage;
            this.anchorSpaceStage=anchorSpaceStage;this.anchorSpacePasses=anchorSpacePasses;this.inside=inside;
            this.splitStage=splitStage;this.splitNode=splitNode;this.preview=preview;this.jointEntrances=jointEntrances;
            this.accept=accept;this.undo=undo;this.connect=connect;this.relaxIterations=relaxIterations;
            this.useReservations=useReservations;this.reservationPenalty=reservationPenalty;
            this.capture=capture;this.report=report;this.captureJumps=captureJumps;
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

        // A chord endpoint may be an interior ring node. Promote it before
        // optimizing the anchors, and split its original ring route at that
        // exact node. The logical graph is never rewritten.
        void BuildJobs(List<int> anchors)
        {
            var extra=new List<int>();
            // Shared approaches are junctions even when their original role is Normal.
            for(int id=0;id<shapes.Length;id++)
                if(shapes[id].sharedGraphNodeIds.Count>0&&!anchors.Contains(id))extra.Add(id);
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

        bool Compound(int id)=>HasSplit&&(id==splitNode||id==WingId||id==DeckId);

        void Relax(List<int> anchors,bool fixedCompound=false)
        {
            var initial=(Vector2[])hints.Clone();
            var force=new Vector2[hints.Length];
            // Node widths and route lengths differ. Shape hints are a soft
            // prior; per-segment reach, clearance and door spacing dominate.
            int iterations=fixedCompound?Mathf.Min(24,relaxIterations):relaxIterations;
            for(int pass=0;pass<iterations;pass++)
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
                    if(fixedCompound&&Compound(a)&&Compound(b))continue;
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
                float damping=Mathf.Lerp(.85f,.28f,pass/(float)Mathf.Max(1,iterations-1));
                foreach(int id in anchors)
                    if(!fixedCompound||!Compound(id))hints[id]+=Vector2.ClampMagnitude(force[id],Mathf.Max(2,rise))*damping;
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
                // Fresh rescue layout, not mutation of committed anchors.
                float expansion=flexibleStage>=2?1.14f:1f;
                Vector2 pos=(hints[id]-center)*expansion+new Vector2(rootX,originY);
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
            if(HasSplit&&!PrepareSplit(anchors))
            {Failure="no valid connective bridge layout";return false;}
            if(anchorSpaceStage>0&&!HasSplit)OptimizeAnchorSpace(anchors);
            else if(jointEntrances&&!HasSplit&&AnchorLayoutFits(anchors))
            {
                var original=new Vector2Int[shapes.Length];
                foreach(int id in anchors)original[id]=shapes[id].position;
                var eval=EvaluateAnchorSpace(anchors,original);
                PrepareJointEntrances(eval,anchors);
                foreach(var p in spaceBridges.Values)surfaces.Remove(p);
                spaceBridges.Clear();
            }
            UpdateRingCenter();
            foreach(int id in anchors)
            {
                var p=shapes[id];hints[id]=p.position;anchorBounds.Add(p.Bounds);
                foreach(var q in placed)
                    if(p.type==RoomMaker.Platform.PlatformType.Door&&q.type==RoomMaker.Platform.PlatformType.Door&&
                        Vector2Int.Distance(p.position,q.position)<doorSpacing)
                    {Failure="anchor spacing";return false;}
                if(!Commit(p,new List<RoomMaker.Platform>()))
                {Failure="anchor placement node "+id;return false;}
            }
            if(HasSplit)
            {
                // Commit all three pieces before validating the two internal links.
                // Any jump witness belongs to the fixed anchors, and survives
                // route rollback (but is trimmed when the entire attempt fails).
                var root=shapes[splitNode];var deck=shapes[DeckId];var wing=shapes[WingId];
                foreach(var pair in new[]{new[]{root,deck},new[]{deck,wing}})
                {
                    if(RoomMaker.IsConnectiveSeam(pair[0],pair[1]))continue;
                    if(Checks>=budget){Failure="connective link budget exhausted";return false;}
                    Checks++;report.SplitLinkChecks++;
                    long stamp=Stopwatch.GetTimestamp();
                    bool ok=connect(pair[0],pair[1]);
                    report.ValidationTicks+=Stopwatch.GetTimestamp()-stamp;
                    if(!ok){report.CommitRejects++;Failure="connective bridge internal jump failed";return false;}
                }
            }
            return true;
        }

        // The logical graph is immutable. Only the search jobs use the wing
        // as an endpoint. The saved original routes are extended through
        // the contiguous deck after all jobs have succeeded.
        sealed class SplitIncident
        {
            public Job Job;
            public TerrainGraphRoute Original,WingRoute;
            public int End,Other;
        }

        // Balanced assignment by relative approach distance in both axes.
        // The original route objects are never edited.
        void AssignSplitJobs(List<SplitIncident> incident,int keep)
        {
            Vector2 root=shapes[splitNode].position,wing=shapes[WingId].position;
            float Cost(SplitIncident entry)
            {
                Vector2 p=shapes[entry.Other].position;
                Vector2 a=p-root,b=p-wing;
                return new Vector2(a.x,a.y*1.45f).magnitude-new Vector2(b.x,b.y*1.45f).magnitude;
            }
            incident.Sort((a,b)=>
            {
                int c=Cost(a).CompareTo(Cost(b));
                return c!=0?c:a.Job.Id.CompareTo(b.Job.Id);
            });
            for(int i=0;i<incident.Count;i++)
            {
                var entry=incident[i];
                entry.Job.Route=i<keep?entry.Original:entry.WingRoute;
            }
        }

        // 0: flat walking deck. 1: staggered three-level jump bridge.
        // 2: separated same-height deck. Solid gaps retain approach lanes.
        void PositionSplit(Vector2Int center,int sign,int form,int elevation,int variant)
        {
            var root=shapes[splitNode];var wing=shapes[WingId];var deck=shapes[DeckId];
            int clearance=Mathf.CeilToInt(body*.5f)+1;
            int spacing=form==0?0:form==1?clearance:clearance+Mathf.Max(1,Mathf.RoundToInt(reach[rise]*.20f));
            int dy=form==1?elevation*Mathf.Max(1,Mathf.RoundToInt(rise*(variant==0?.35f:.65f))):0;
            if(form!=0&&variant>0)spacing+=Mathf.Max(1,Mathf.RoundToInt(reach[rise]*.12f));
            int left=center.x-(root.width+deck.width+wing.width+2*spacing)/2;
            var first=sign>0?root:wing;
            var last=sign>0?wing:root;
            first.position=new Vector2Int(left+first.width/2,center.y-dy);
            left+=first.width+spacing;
            deck.position=new Vector2Int(left+deck.width/2,center.y+(form==1&&variant>0?elevation:0));
            left+=deck.width+spacing;
            last.position=new Vector2Int(left+last.width/2,center.y+dy);
        }

        sealed class SplitLayout
        {
            public Vector2Int[] Positions;
            public TerrainGraphRoute[] Routes;
            public SpaceEvaluation Evaluation;
            public int Form,Keep;
            public float Score;
        }

        // Re-seed the original non-compound anchors relative to their newly
        // assigned endpoints, then solve the entire layout against those
        // endpoints and all three fixed bridge pieces.
        void RelaxSplitLayout(List<int> anchors,List<SplitIncident> incident,Vector2Int[] original)
        {
            foreach(var entry in incident)
            {
                int target=entry.Job.Route.NodeIds[entry.End];
                Vector2Int shift=shapes[target].position-original[splitNode];
                shapes[entry.Other].position=original[entry.Other]+shift;
            }
            foreach(int id in anchors)hints[id]=shapes[id].position;
            Relax(anchors,true);
            report.SplitRelaxations++;
            foreach(int id in anchors)
                if(!Compound(id))shapes[id].position=new Vector2Int(Mathf.RoundToInt(hints[id].x),Mathf.RoundToInt(hints[id].y));
            // Rounding correction moves the free anchor, never the bridge.
            for(int pass=0;pass<12;pass++)
            {
                bool changed=false;
                for(int i=0;i<anchors.Count;i++)
                for(int j=i+1;j<anchors.Count;j++)
                {
                    int a=anchors[i],b=anchors[j];
                    if(Compound(a)&&Compound(b))continue;
                    var p=shapes[a];var q=shapes[b];
                    bool doors=p.type==RoomMaker.Platform.PlatformType.Door&&q.type==RoomMaker.Platform.PlatformType.Door;
                    if(!Crowded(p,q)&&!Crowded(q,p)&&(!doors||Vector2Int.Distance(p.position,q.position)>=doorSpacing))continue;
                    Vector2 d=(Vector2)(q.position-p.position);
                    Vector2 dir=d.sqrMagnitude>.01f?d.normalized:Vector2.right;
                    var shift=new Vector2Int(Mathf.RoundToInt(dir.x*2),Mathf.RoundToInt(dir.y*2));
                    if(!Compound(a))p.position-=shift;
                    if(!Compound(b))q.position+=shift;
                    changed=true;
                }
                if(!changed)break;
            }
        }

        void RestoreSplitLayout(SplitLayout layout,List<int> anchors)
        {
            foreach(int id in anchors)shapes[id].position=layout.Positions[id];
            for(int i=0;i<jobs.Count;i++)jobs[i].Route=layout.Routes[i];
        }

        // Exact current-geometry jump checks on a small shortlist. All
        // allocated first landings coexist during the preview; no geometry
        // or protected arcs are committed by the callback.
        bool PreviewSplitLayout(SplitLayout layout,List<int> anchors,out int passed,out int total,out Dictionary<int,int> pressure)
        {
            RestoreSplitLayout(layout,anchors);
            var geometry=new List<RoomMaker.Platform>();
            foreach(int id in anchors)geometry.Add(shapes[id]);
            var links=new List<(RoomMaker.Platform,RoomMaker.Platform)>();
            var owners=new List<int>();
            links.Add((shapes[splitNode],shapes[DeckId]));owners.Add(-1);
            links.Add((shapes[DeckId],shapes[WingId]));owners.Add(-1);
            var old=new Dictionary<RoomMaker.Platform,Vector2Int>();
            pressure=new Dictionary<int,int>();
            foreach(var choice in layout.Evaluation.Choices)
            {
                var d=choice.Demand;var ids=d.Job.Route.NodeIds;int last=ids.Count-1;
                var source=shapes[ids[d.End==0?0:last]];
                var other=shapes[ids[d.End==0?last:0]];
                if(d.Direct){links.Add((source,other));owners.Add(d.Job.Id);continue;}
                if(choice.Option==null){pressure[d.Job.Id]=100;continue;}
                var p=last==1?spaceBridges[d.Job.Id]:shapes[ids[d.End==0?1:last-1]];
                if(!old.ContainsKey(p)){old.Add(p,p.position);geometry.Add(p);}
                p.position=choice.Option.Position;
                links.Add((source,p));owners.Add(d.Job.Id);
                if(d.Both){links.Add((p,other));owners.Add(d.Job.Id);}
                int free=Mathf.Min(20,choice.Free);
                pressure.TryGetValue(d.Job.Id,out int prev);
                pressure[d.Job.Id]=Mathf.Max(prev,20-free);
            }
            long stamp=Stopwatch.GetTimestamp();
            bool[] result;
            try{result=preview(geometry,links);}
            finally
            {
                foreach(var kv in old)kv.Key.position=kv.Value;
                report.SplitPreviewTicks+=Stopwatch.GetTimestamp()-stamp;
            }
            report.SplitPreviewLayouts++;
            total=links.Count-2;passed=0;
            report.SplitPreviewLinks+=links.Count;
            for(int i=0;i<result.Length;i++)
            {
                if(result[i]){report.SplitPreviewPassed++;if(i>=2)passed++;}
                else if(i>=2){pressure.TryGetValue(owners[i],out int prev);pressure[owners[i]]=prev+40;}
            }
            return result.Length==links.Count&&result[0]&&result[1];
        }

        bool PrepareSplit(List<int> anchors)
        {
            var incident=new List<SplitIncident>();
            foreach(var job in jobs)
            {
                var ids=job.Route.NodeIds;int last=ids.Count-1;
                int end=ids[0]==splitNode?0:ids[last]==splitNode?last:-1;
                if(end<0)continue;
                var route=new TerrainGraphRoute{Kind=job.Route.Kind};
                route.NodeIds.AddRange(ids);route.NodeIds[end]=WingId;
                incident.Add(new SplitIncident{Job=job,Original=job.Route,WingRoute=route,End=end,Other=ids[end==0?last:0]});
            }
            if(incident.Count!=report.SplitDegree||incident.Count<3)return false;
            var origin=shapes[splitNode].position;
            anchors.Add(WingId);anchors.Add(DeckId);
            var original=new Vector2Int[shapes.Length];
            foreach(int id in anchors)original[id]=id==WingId||id==DeckId?origin:shapes[id].position;
            var root=shapes[splitNode];var wing=shapes[WingId];var deck=shapes[DeckId];
            int balanced=(incident.Count+1)/2;
            var shortlist=new List<SplitLayout>();
            // At most 24 full relaxations: four forms, two orientations,
            // three allocations. Alternate relative gaps/heights by attempt.
            foreach(int form in new[]{0,1,2})
            foreach(int elevation in form==1?new[]{1,-1}:new[]{1})
            foreach(int sign in new[]{1,-1})
            for(int keep=Mathf.Max(2,balanced-1);keep<=Mathf.Min(incident.Count-2,balanced+1);keep++)
            {
                foreach(int id in anchors)shapes[id].position=original[id];
                PositionSplit(origin,sign,form,elevation,(splitStage-1)%2);
                report.SplitLayouts++;
                if(form!=0&&(!CanReach(root,deck)||!CanReach(deck,wing)))continue;
                AssignSplitJobs(incident,keep);
                RelaxSplitLayout(anchors,incident,original);
                if(!AnchorLayoutFits(anchors))continue;
                var trial=EvaluateAnchorSpace(anchors,original);
                float imbalance=Mathf.Abs(keep/(float)Mathf.Max(1,root.width)-(incident.Count-keep)/(float)Mathf.Max(1,wing.width));
                float score=trial.Score-.15f*imbalance-(form==0?0f:.015f);
                var layout=new SplitLayout{Positions=new Vector2Int[shapes.Length],
                    Routes=new TerrainGraphRoute[jobs.Count],Evaluation=trial,Form=form,Keep=keep,Score=score};
                foreach(int id in anchors)layout.Positions[id]=shapes[id].position;
                for(int i=0;i<jobs.Count;i++)layout.Routes[i]=jobs[i].Route;
                int at=shortlist.FindIndex(x=>score>x.Score+.0001f);
                if(at<0)shortlist.Add(layout);else shortlist.Insert(at,layout);
                if(shortlist.Count>4)shortlist.RemoveAt(shortlist.Count-1);
            }
            SplitLayout best=null;float bestScore=float.NegativeInfinity;
            int bestPassed=0,bestTotal=0;
            foreach(var layout in shortlist)
            {
                bool internalOK=PreviewSplitLayout(layout,anchors,out int passed,out int total,out var pressure);
                report.JobFailures.Add($"split preview form={layout.Form} root={layout.Keep} wing={incident.Count-layout.Keep} internal={internalOK} external={passed}/{total} score={layout.Score:F3}");
                if(!internalOK)continue;
                // Count verified links, not only the fraction of the
                // subset for which approximate landings were allocated.
                float score=layout.Score+4f*passed/Mathf.Max(1,layout.Evaluation.Demands*2);
                if(best!=null&&score<=bestScore+.0001f)continue;
                best=layout;bestScore=score;bestPassed=passed;bestTotal=total;
                splitPressure.Clear();foreach(var kv in pressure)splitPressure.Add(kv.Key,kv.Value);
            }
            if(best==null){report.JobFailures.Add("split preview: no valid internal bridge in shortlist");return false;}
            RestoreSplitLayout(best,anchors);
            UpdateRingCenter();
            foreach(var kv in best.Evaluation.Goals)approachGoals.Add(kv.Key,kv.Value);
            report.AnchorSpaceBeforeScore=best.Evaluation.Score;report.AnchorSpaceAfterScore=best.Evaluation.Score;
            report.AnchorSpaceBeforeAssigned=best.Evaluation.Assigned;report.AnchorSpaceAfterAssigned=best.Evaluation.Assigned;
            report.AnchorSpaceDemands=best.Evaluation.Demands;
            report.SplitShape=best.Form==0?"flat":best.Form==1?"staggered":"segmented";
            report.SplitWingRoutes=incident.Count-best.Keep;
            report.JobFailures.Add($"connective bridge node={splitNode} form={report.SplitShape} external root={best.Keep} wing={report.SplitWingRoutes} root={root.position} deck={deck.position} wingPosition={wing.position} preview={bestPassed}/{bestTotal} score={bestScore:F3}");
            // Route assembly currently appends segments in order. Reorder
            // only if every logical route is represented by a single job.
            var seen=new HashSet<int>();bool single=true;
            foreach(var job in jobs)if(!seen.Add(job.RouteIndex)){single=false;break;}
            if(single)jobs.Sort((a,b)=>
            {
                int c=(b.Route.Kind==TerrainRouteKind.Chord).CompareTo(a.Route.Kind==TerrainRouteKind.Chord);
                if(c!=0)return c;
                splitPressure.TryGetValue(a.Id,out int pa);splitPressure.TryGetValue(b.Id,out int pb);
                c=pb.CompareTo(pa);return c!=0?c:a.Id.CompareTo(b.Id);
            });
            report.JobFailures.Add("split job order="+string.Join(",",jobs.ConvertAll(j=>j.Id)));
            if(jointEntrances)PrepareJointEntrances(best.Evaluation,anchors);
            foreach(var p in spaceBridges.Values)surfaces.Remove(p);
            spaceBridges.Clear();
            return true;
        }

        bool JointRoute(Job job)=>jointEntrances&&(job.Route.Kind==TerrainRouteKind.Main||job.Route.Kind==TerrainRouteKind.Trunk);

        sealed class EntranceTrial
        {
            public Job Job;
            public RoomMaker.Platform Platform;
            public int End,FirstLink,LinkCount;
            public Vector2Int Position;
        }

        // Recheck the selected layout, with every proposed main-route
        // entrance present at once. Only real logical intermediates are
        // retained: generated connector identities vary across variants.
        void PrepareJointEntrances(SpaceEvaluation eval,List<int> anchors)
        {
            var geometry=new List<RoomMaker.Platform>();
            foreach(int id in anchors)geometry.Add(shapes[id]);
            var links=new List<(RoomMaker.Platform,RoomMaker.Platform)>();
            var old=new Dictionary<RoomMaker.Platform,Vector2Int>();
            var trials=new List<EntranceTrial>();
            foreach(var choice in eval.Choices)
            {
                var d=choice.Demand;var ids=d.Job.Route.NodeIds;int last=ids.Count-1;
                if(!JointRoute(d.Job)||last<2||choice.Option==null)continue;
                var p=shapes[ids[d.End==0?1:last-1]];
                if(old.ContainsKey(p)||geometry.Contains(p))continue;
                var source=shapes[ids[d.End==0?0:last]];
                var other=shapes[ids[d.End==0?last:0]];
                old.Add(p,p.position);geometry.Add(p);p.position=choice.Option.Position;
                var trial=new EntranceTrial{Job=d.Job,Platform=p,End=d.End,Position=p.position,FirstLink=links.Count,LinkCount=d.Both?2:1};
                links.Add((source,p));if(d.Both)links.Add((p,other));
                trials.Add(trial);
            }
            // For a three-edge segment, the two proposed entrances are
            // also its complete internal chain. Preview that link as well.
            foreach(var job in jobs)
            {
                if(!JointRoute(job)||job.Route.NodeIds.Count!=4)continue;
                var a=shapes[job.Route.NodeIds[1]];var b=shapes[job.Route.NodeIds[2]];
                if(old.ContainsKey(a)&&old.ContainsKey(b))links.Add((a,b));
            }
            if(links.Count==0)return;
            long stamp=Stopwatch.GetTimestamp();bool[] result;
            report.CaptureEntranceWitnesses=true;
            try{result=preview(geometry,links);}
            finally
            {
                report.CaptureEntranceWitnesses=false;
                foreach(var kv in old)kv.Key.position=kv.Value;
                report.EntrancePreviewTicks+=Stopwatch.GetTimestamp()-stamp;
            }
            report.EntrancePreviewLinks+=links.Count;
            foreach(bool ok in result)if(ok)report.EntrancePreviewPassed++;
            foreach(var trial in trials)
            {
                bool ok=true;
                for(int k=0;k<trial.LinkCount;k++)if(trial.FirstLink+k>=result.Length||!result[trial.FirstLink+k])ok=false;
                if(!ok)continue;
                if(!entranceSeeds.TryGetValue(trial.Job.Id,out var pair))entranceSeeds.Add(trial.Job.Id,pair=new Vector2Int?[2]);
                pair[trial.End]=trial.Position;
                if(trial.Job.Route.NodeIds.Count==3)pair[1]=trial.Position;
                var p=trial.Platform;Vector2Int pos=p.position;p.position=trial.Position;
                entranceFootprints.Add(new Reservation{JobId=trial.Job.Id,RouteId=trial.Job.RouteIndex,Kind=trial.Job.Route.Kind,Bounds=SpaceFootprint(p)});
                p.position=pos;report.EntranceSeeds++;
            }
            report.JobFailures.Add($"joint entrance preview={report.EntrancePreviewPassed}/{report.EntrancePreviewLinks} verified platforms={report.EntranceSeeds} routes={entranceSeeds.Count}");
        }

        // Preserve the rigid walkable compound during coordinate search.
        void MoveSpaceAnchor(int id,Vector2Int position)
        {
            var p=shapes[id];var delta=position-p.position;
            p.position=position;
            if(HasSplit&&id==splitNode)
            {
                shapes[WingId].position+=delta;
                shapes[DeckId].position+=delta;
            }
        }

        public void CompleteSplitRoutes()
        {
            if(!HasSplit)return;
            var root=shapes[splitNode];var wing=shapes[WingId];var deck=shapes[DeckId];
            foreach(var path in Routes)
            {
                if(path.Count==0)continue;
                if(path[0]==wing){path.Insert(0,deck);path.Insert(0,root);}
                else if(path[path.Count-1]==wing){path.Add(deck);path.Add(root);}
            }
        }

        // A coarse, deterministic forward check of entrance platforms.
        // All positions are temporary until the ordinary Commit/physics
        // path runs. A score is not a proof of jump or route feasibility.
        sealed class SpaceOption
        {
            public Vector2Int Position;
            public RectInt Footprint;
            public float Cost;
        }
        sealed class SpaceDemand
        {
            public Job Job;
            public int End;
            public bool Both,Direct;
            public readonly List<SpaceOption> Options=new List<SpaceOption>();
        }
        sealed class SpaceChoice
        {
            public SpaceDemand Demand;
            public SpaceOption Option;
            public int Free;
        }
        sealed class SpaceEvaluation
        {
            public readonly List<SpaceChoice> Choices=new List<SpaceChoice>();
            public float Score;
            public int Assigned,Demands;
            public readonly Dictionary<TerrainGraphRoute,Vector2?[]> Goals=new Dictionary<TerrainGraphRoute,Vector2?[]>();
        }

        void UpdateRingCenter()
        {
            ringCenter=Vector2.zero;
            for(int i=0;i<g.Context.DoorCount;i++)ringCenter+=(Vector2)shapes[i].position;
            ringCenter/=Mathf.Max(1,g.Context.DoorCount);
        }

        RectInt SpaceFootprint(RoomMaker.Platform p)
        {
            RectInt b=p.Bounds;
            int pad=Mathf.CeilToInt(body*.5f);
            b.xMin-=pad;b.xMax+=pad;b.yMin-=head;b.yMax+=head;
            return b;
        }

        bool AnchorLayoutFits(List<int> anchors)
        {
            for(int i=0;i<anchors.Count;i++)
            {
                var a=shapes[anchors[i]];
                if(!inside(a))return false;
                for(int j=i+1;j<anchors.Count;j++)
                {
                    var b=shapes[anchors[j]];
                    if(Crowded(a,b)||Crowded(b,a))return false;
                    if(a.type==RoomMaker.Platform.PlatformType.Door&&b.type==RoomMaker.Platform.PlatformType.Door&&
                        Vector2Int.Distance(a.position,b.position)<doorSpacing)return false;
                }
            }
            return true;
        }

        // Bounded second-landing lookahead. A missing continuation is a
        // soft penalty: the route search may insert ordinary connectors.
        float ForwardSpace(RoomMaker.Platform first,RoomMaker.Platform next,RoomMaker.Platform opposite,
            Vector2 desired,List<int> anchors,bool lastIntermediate)
        {
            Vector2Int old=next.position;
            int side=Mathf.CeilToInt((first.width+next.width)*.5f+body*.5f+1);
            int dy=Mathf.Max(2,Mathf.RoundToInt(rise*.5f));
            var target=new Vector2Int(Mathf.RoundToInt(desired.x),Mathf.RoundToInt(desired.y));
            var probes=new[]{target,first.position+new Vector2Int(-side,dy),
                first.position+new Vector2Int(side,dy),first.position+new Vector2Int(-side,-dy),
                first.position+new Vector2Int(side,-dy)};
            int valid=0;
            try
            {
                foreach(var pos in probes)
                {
                    report.SplitForwardProbes++;next.position=pos;
                    if(!inside(next)||!CanReach(first,next)||Crowded(first,next)||Crowded(next,first))continue;
                    bool blocked=false;
                    foreach(int id in anchors)
                        if(Crowded(next,shapes[id])||Crowded(shapes[id],next)){blocked=true;break;}
                    if(blocked)continue;
                    if(lastIntermediate&&!CanReach(next,opposite))continue;
                    valid++;
                }
            }
            finally{next.position=old;}
            return Mathf.Clamp01(valid/2f);
        }

        SpaceDemand ProbeEntrance(Job job,int end,List<int> anchors,Vector2[] goals)
        {
            var ids=job.Route.NodeIds;
            int last=ids.Count-1;
            var source=shapes[ids[end==0?0:last]];
            var opposite=shapes[ids[end==0?last:0]];
            var demand=new SpaceDemand{Job=job,End=end,Both=last<=2};
            RoomMaker.Platform p;
            if(last==1)
            {
                // Direct links need no independent platform when feasible;
                // this is optimistic reach only, verified later by physics.
                if(CanReach(source,opposite))
                {
                    demand.Direct=true;return demand;
                }
                if(!spaceBridges.TryGetValue(job.Id,out p))
                {p=Bridge(job.Id,0);spaceBridges.Add(job.Id,p);}
            }
            else p=shapes[ids[end==0?1:last-1]];
            Vector2 desired=last==1?((Vector2)source.position+opposite.position)*.5f:
                goals[end==0?1:last-1];
            Vector2Int original=p.position;
            int side=Mathf.CeilToInt((source.width+p.width)*.5f+body*.5f+1);
            int extra=Mathf.Max(2,Mathf.RoundToInt(reach[rise]*.55f));
            int vertical=Mathf.Max(2,Mathf.RoundToInt(rise*.45f));
            int[] xs={0,-side,side,-side-extra,side+extra};
            int[] ys={0,-vertical,vertical,-vertical*2,vertical*2};
            var seen=new HashSet<Vector2Int>();
            try
            {
                // Actual width/thickness/surfaces of the next logical node,
                // not empty tile count or a point-sized proxy.
                for(int k=-1;k<xs.Length*ys.Length;k++)
                {
                    Vector2Int position=k<0?new Vector2Int(Mathf.RoundToInt(desired.x),Mathf.RoundToInt(desired.y)):
                        source.position+new Vector2Int(xs[k%xs.Length],ys[k/xs.Length]);
                    if(!seen.Add(position))continue;
                    report.AnchorSpaceProbes++;
                    p.position=position;
                    if(!inside(p)||!CanReach(source,p))continue;
                    // A two-edge route shares one intermediate platform.
                    // If bridges are required the heuristic can be pessimistic.
                    if(demand.Both&&!CanReach(opposite,p))continue;
                    bool blocked=false;
                    foreach(int id in anchors)
                        if(Crowded(p,shapes[id])||Crowded(shapes[id],p)){blocked=true;break;}
                    if(blocked)continue;
                    Vector2 v=(Vector2)position-source.position;
                    Vector2 expected=desired-(Vector2)source.position;
                    float angle=v.sqrMagnitude>.01f&&expected.sqrMagnitude>.01f?
                        1f-Vector2.Dot(v.normalized,expected.normalized):0f;
                    float cost=Vector2.Distance(position,desired)/Mathf.Max(1,side+extra)+angle*.35f;
                    demand.Options.Add(new SpaceOption{Position=position,Footprint=SpaceFootprint(p),Cost=cost});
                }
            }
            finally {p.position=original;}
            demand.Options.Sort((a,b)=>
            {
                int c=a.Cost.CompareTo(b.Cost);if(c!=0)return c;
                c=a.Position.x.CompareTo(b.Position.x);return c!=0?c:a.Position.y.CompareTo(b.Position.y);
            });
            if(HasSplit&&last>=3)
            {
                // Only four cheapest first landings receive the expensive
                // second-landing probe. Retain only these candidates for
                // split scoring so unprobed options cannot win unfairly.
                if(demand.Options.Count>4)demand.Options.RemoveRange(4,demand.Options.Count-4);
                int nextIndex=end==0?2:last-2;
                try
                {
                    foreach(var option in demand.Options)
                    {
                        p.position=option.Position;
                        float forward=ForwardSpace(p,shapes[ids[nextIndex]],opposite,goals[nextIndex],anchors,last==3);
                        option.Cost+=(1f-forward)*.75f;
                    }
                }
                finally{p.position=original;}
                demand.Options.Sort((a,b)=>{int c=a.Cost.CompareTo(b.Cost);if(c!=0)return c;c=a.Position.x.CompareTo(b.Position.x);return c!=0?c:a.Position.y.CompareTo(b.Position.y);});
            }
            return demand;
        }

        SpaceEvaluation EvaluateAnchorSpace(List<int> anchors,Vector2Int[] original)
        {
            report.AnchorSpaceEvaluations++;
            UpdateRingCenter();
            var eval=new SpaceEvaluation();
            var demands=new List<SpaceDemand>();
            float lengthCost=0f,moveCost=0f;
            foreach(int id in anchors)moveCost+=Vector2Int.Distance(shapes[id].position,original[id]);
            foreach(var job in jobs)
            {
                var route=job.Route;
                var path=new List<RoomMaker.Platform>();
                foreach(int id in route.NodeIds)path.Add(shapes[id]);
                var goals=PathHints(path,route,0);
                demands.Add(ProbeEntrance(job,0,anchors,goals));
                if(path.Count>3)demands.Add(ProbeEntrance(job,1,anchors,goals));
                float span=Mathf.Max(1,RouteSpan(route,shapes,gap));
                Vector2 d=(Vector2)(path[path.Count-1].position-path[0].position);
                float ratio=new Vector2(d.x,d.y*1.45f).magnitude/span;
                lengthCost+=Mathf.Max(0,ratio-.90f)+Mathf.Max(0,.35f-ratio)*.5f;
            }
            eval.Demands=demands.Count;
            if(demands.Count==0)return eval;
            // Allocate the most constrained entrances first. A different
            // direction is useful only if its actual footprint is free.
            demands.Sort((a,b)=>
            {
                int c=(a.Direct?int.MaxValue:a.Options.Count).CompareTo(b.Direct?int.MaxValue:b.Options.Count);
                if(c!=0)return c;c=a.Job.Id.CompareTo(b.Job.Id);
                return c!=0?c:a.End.CompareTo(b.End);
            });
            var occupied=new List<RectInt>();
            float sum=0f,min=1f,assignedCost=0f;
            foreach(var demand in demands)
            {
                int free=0;SpaceOption selected=null;
                if(!demand.Direct)
                {
                    foreach(var option in demand.Options)
                    {
                        bool overlaps=false;
                        foreach(var b in occupied)if(b.Overlaps(option.Footprint)){overlaps=true;break;}
                        if(overlaps)continue;
                        free++;if(selected==null)selected=option;
                    }
                }
                float f=demand.Direct?1f:Mathf.Clamp01(free/5f);
                sum+=f;min=Mathf.Min(min,f);
                if(demand.Direct||selected!=null)eval.Assigned++;
                if(HasSplit||jointEntrances)eval.Choices.Add(new SpaceChoice{Demand=demand,Option=selected,Free=free});
                if(selected==null)continue;
                occupied.Add(selected.Footprint);
                assignedCost+=selected.Cost;
                if(!eval.Goals.TryGetValue(demand.Job.Route,out var hintsForRoute))
                    eval.Goals.Add(demand.Job.Route,hintsForRoute=new Vector2?[2]);
                hintsForRoute[demand.End]=selected.Position;
                if(demand.Both)hintsForRoute[1]=selected.Position;
            }
            float n=demands.Count;
            // Cover every required entrance before maximizing average
            // space. Small distance/movement costs preserve topology and
            // discourage unnecessary room growth.
            eval.Score=4f*eval.Assigned/n+.40f*min+.30f*sum/n
                -.12f*lengthCost/Mathf.Max(1,jobs.Count)-.08f*assignedCost/n
                -.035f*moveCost/Mathf.Max(1,anchors.Count*Mathf.Max(1,rise));
            return eval;
        }

        void OptimizeAnchorSpace(List<int> anchors)
        {
            var original=new Vector2Int[shapes.Length];
            var degree=new int[shapes.Length];
            foreach(int id in anchors)original[id]=shapes[id].position;
            foreach(var job in jobs)
            {
                degree[job.Route.NodeIds[0]]++;
                degree[job.Route.NodeIds[job.Route.NodeIds.Count-1]]++;
            }
            var ordered=new List<int>(anchors);
            ordered.Sort((a,b)=>{int c=degree[b].CompareTo(degree[a]);return c!=0?c:a.CompareTo(b);});
            // No committed platforms or arc indices exist yet.
            var best=EvaluateAnchorSpace(anchors,original);
            bool valid=AnchorLayoutFits(anchors);
            report.AnchorSpaceBeforeScore=best.Score;
            report.AnchorSpaceBeforeAssigned=best.Assigned;
            for(int pass=0;pass<anchorSpacePasses;pass++)
            {
                int step=Mathf.Max(2,Mathf.RoundToInt(rise*(pass==0?.60f:.30f)));
                bool moved=false;
                foreach(int id in ordered)
                {
                    if(HasSplit&&(id==WingId||id==DeckId))continue;
                    var p=shapes[id];Vector2Int start=p.position,chosen=start;
                    var current=best;bool chosenValid=valid;
                    for(int y=-1;y<=1;y++)
                    for(int x=-1;x<=1;x++)
                    {
                        if(x==0&&y==0)continue;
                        MoveSpaceAnchor(id,start+new Vector2Int(x*step,y*step));
                        if(!AnchorLayoutFits(anchors))continue;
                        var trial=EvaluateAnchorSpace(anchors,original);
                        if(chosenValid&&trial.Score<=current.Score+.0001f)continue;
                        current=trial;chosen=p.position;chosenValid=true;
                    }
                    MoveSpaceAnchor(id,chosen);best=current;valid=chosenValid;
                    if(chosen!=start)
                    {
                        moved=true;report.AnchorSpaceMoves++;
                        report.JobFailures.Add($"anchor space move node={id} degree={degree[id]} from={start} to={chosen} score={best.Score:F3} assigned={best.Assigned}/{best.Demands}");
                    }
                }
                if(!moved)break;
            }
            UpdateRingCenter();
            foreach(var kv in best.Goals)approachGoals.Add(kv.Key,kv.Value);
            report.AnchorSpaceAfterScore=best.Score;
            report.AnchorSpaceAfterAssigned=best.Assigned;
            report.AnchorSpaceDemands=best.Demands;
            report.JobFailures.Add($"anchor space stage={anchorSpaceStage} splitStage={splitStage} evaluations={report.AnchorSpaceEvaluations} probes={report.AnchorSpaceProbes} moves={report.AnchorSpaceMoves} score={report.AnchorSpaceBeforeScore:F3}->{best.Score:F3} assigned={report.AnchorSpaceBeforeAssigned}->{best.Assigned}/{best.Demands}");
            if(jointEntrances&&valid)PrepareJointEntrances(best,anchors);
            foreach(var p in spaceBridges.Values)surfaces.Remove(p);
            spaceBridges.Clear();
        }

        // Facing surface port: use the standing interval closest to the
        // intended approach, not the center of a potentially very wide hub.
        Vector2 Port(RoomMaker.Platform p,Vector2 center,Vector2 toward)
        {
            Vector2 best=center+Vector2.up;
            float score=float.PositiveInfinity;
            float half=body*.5f;
            foreach(var s in surfaces[p])
            {
                if(s.Width<=body)continue;
                float x=Mathf.Clamp(toward.x-center.x,s.MinX+half,s.MaxX-half);
                Vector2 v=center+new Vector2(x,s.TopY+1);
                float d=(v-toward).sqrMagnitude;
                if(d<score){score=d;best=v;}
            }
            return best;
        }

        void BuildReservations()
        {
            long start=Stopwatch.GetTimestamp();
            foreach(var job in jobs)
            {
                var path=Expanded(job.Route,job.Id,0);
                var goals=PathHints(path,job.Route,0);
                Vector2 a=Port(path[0],goals[0],goals[1]);
                Vector2 b=Port(path[path.Count-1],goals[path.Count-1],goals[path.Count-2]);
                jobPorts[job.Id]=new[]{a,b};
                ports.Add(a);ports.Add(b);
                if(!useReservations)continue;
                for(int i=1;i<path.Count;i++)
                {
                    Vector2 from=Port(path[i-1],goals[i-1],goals[i]);
                    Vector2 to=Port(path[i],goals[i],goals[i-1]);
                    // Approximate only the flight lane, not the entire
                    // route bounding box. Intersections of air lanes are OK.
                    float lift=Mathf.Max(2,Mathf.Min(rise*.55f,Vector2.Distance(from,to)*.30f));
                    int steps=Mathf.Clamp(Mathf.CeilToInt(Vector2.Distance(from,to)/2f),3,40);
                    for(int k=0;k<=steps;k++)
                    {
                        float t=k/(float)steps;
                        Vector2 v=Vector2.Lerp(from,to,t)+Vector2.up*(4*t*(1-t)*lift);
                        int x0=Mathf.FloorToInt(v.x-body*.5f-1),x1=Mathf.CeilToInt(v.x+body*.5f+1);
                        int y0=Mathf.FloorToInt(v.y),y1=Mathf.CeilToInt(v.y+head+1);
                        reservations.Add(new Reservation{JobId=job.Id,RouteId=job.RouteIndex,Kind=job.Route.Kind,
                            Bounds=new RectInt(x0,y0,Mathf.Max(1,x1-x0),Mathf.Max(1,y1-y0))});
                    }
                }
            }
            report.Regions=reservations.Count;report.Jobs=jobs.Count;
            // Tile union and inter-job overlap, independent of duplicate
            // samples belonging to the same job.
            var cells=new Dictionary<Vector2Int,int>();
            var overlaps=new HashSet<Vector2Int>();
            int lx=int.MaxValue,ly=int.MaxValue,hx=int.MinValue,hy=int.MinValue;
            foreach(var a in anchorBounds)
            {lx=Mathf.Min(lx,a.xMin);ly=Mathf.Min(ly,a.yMin);hx=Mathf.Max(hx,a.xMax);hy=Mathf.Max(hy,a.yMax);}
            foreach(var r in reservations)
            {
                var b=r.Bounds;
                lx=Mathf.Min(lx,b.xMin);ly=Mathf.Min(ly,b.yMin);hx=Mathf.Max(hx,b.xMax);hy=Mathf.Max(hy,b.yMax);
                for(int y=b.yMin;y<b.yMax;y++)for(int x=b.xMin;x<b.xMax;x++)
                {
                    var cell=new Vector2Int(x,y);
                    if(cells.TryGetValue(cell,out int owner)){if(owner!=r.JobId)overlaps.Add(cell);}
                    else cells.Add(cell,r.JobId);
                }
            }
            report.Area=cells.Count;report.Overlap=overlaps.Count;
            report.PlanArea=lx<=hx&&ly<=hy?(long)(hx-lx)*(hy-ly):0;
            report.ReservationTicks+=Stopwatch.GetTimestamp()-start;
        }

        int ReservationHits(RectInt b,int owner)
        {
            int count=0;
            foreach(var r in reservations)
                if(r.JobId!=owner&&!resolved.Contains(r.JobId)&&b.Overlaps(r.Bounds))count++;
            return count;
        }

        void RememberRejected(RectInt b)
        {
            if(capture&&rejected.Count<96)rejected.Add(b);
        }

        Snapshot Capture()
        {
            var s=new Snapshot{Seed=g.Seed,Attempt=attempt,FailedJob=activeJob,Failure=Failure};
            foreach(var p in placed)s.Platforms.Add(p.Bounds);
            s.Anchors.AddRange(anchorBounds);s.Regions.AddRange(reservations);
            s.Ports.AddRange(ports);s.ResolvedJobs.AddRange(resolved);s.Rejected.AddRange(rejected);
            if(captureJumps!=null)s.Jumps.AddRange(captureJumps());
            return s;
        }

        void RecordDepth()
        {
            if(!capture||placed.Count<=bestDepth)return;
            bestDepth=placed.Count;deepest=Capture();
        }

        public void Finish(bool success)
        {
            // Count the union of resolved lanes minus the still-active union.
            // Exact protected jumps are separate; this is released provisional area.
            var active=new HashSet<Vector2Int>();
            foreach(var r in reservations)
                if(!resolved.Contains(r.JobId))
                    for(int y=r.Bounds.yMin;y<r.Bounds.yMax;y++)
                        for(int x=r.Bounds.xMin;x<r.Bounds.xMax;x++)active.Add(new Vector2Int(x,y));
            report.ReleasedArea=report.Area-active.Count;
            if(capture)
            {
                var s=success?Capture():deepest??Capture();
                s.Failure=Failure;s.FailedJob=report.FailedJob;
                s.Rejected.Clear();s.Rejected.AddRange(rejected);
                report.DebugSnapshot=s;
            }
        }

        public bool Run()
        {
            routeDeadline=budget;
            long anchorStart=Stopwatch.GetTimestamp();
            bool anchored=PlaceAnchors();report.AnchorTicks+=Stopwatch.GetTimestamp()-anchorStart;
            if(!anchored)return false;
            BuildReservations();
            for(int j=0;j<g.Routes.Count;j++)Routes.Add(new List<RoomMaker.Platform>());
            var used=new int[g.Routes.Count];
            var checkpoints=new Checkpoint[jobs.Count];
            int i=0;
            while(i<jobs.Count)
            {
                var job=jobs[i];var route=job.Route;
                var full=Routes[job.RouteIndex];
                var cp=new Checkpoint{Placed=placed.Count,Arcs=arcMark(),
                    RouteCount=full.Count,Used=used[job.RouteIndex]};
                checkpoints[i]=cp;
                activeJob=job.Id;
                report.ActiveProtectedJob=job.Id;
                report.ProtectedOwnerVotes.Clear();
                bestDepth=-1;deepest=null;rejected.Clear();RecordDepth();
                int before=Checks;
                long samples=report.Samples,reachPrunes=report.ReachPositions,collision=report.CollisionPositions,
                    reserved=report.ReservationRejects,protectedRejects=report.ProtectedRejects,
                    jumps=report.JumpRejects,bounds=report.BoundsRejects,clearance=report.ClearanceRejects,
                    empty=report.EmptyCandidateLists,direct=report.DirectReachRejects,deadline=report.DeadlineStops;
                if(ConnectRoute(job,i,maxBridges-used[job.RouteIndex],out var path))
                {
                    resolved.Add(job.Id);
                    used[job.RouteIndex]+=path.Count-route.NodeIds.Count;
                    for(int k=full.Count==0?0:1;k<path.Count;k++)full.Add(path[k]);
                    i++;continue;
                }

                report.FailedJob=job.Id;
                Failure="route "+job.RouteIndex+" "+route.Kind+" segment "+job.Id+" connection exhausted";
                var a=shapes[route.NodeIds[0]];var b=shapes[route.NodeIds[route.NodeIds.Count-1]];
                report.JobFailures.Add($"pass={recoveryPass} order={i}/{jobs.Count} job={job.Id} route={job.RouteIndex} kind={route.Kind} nodes={string.Join(",",route.NodeIds)} endpoints={a.position}->{b.position} checks={Checks-before} total={Checks}/{budget} samples={report.Samples-samples} reachPruned={report.ReachPositions-reachPrunes} collisionPruned={report.CollisionPositions-collision} reservation={report.ReservationRejects-reserved} protected={report.ProtectedRejects-protectedRejects} jump={report.JumpRejects-jumps} bounds={report.BoundsRejects-bounds} clearance={report.ClearanceRejects-clearance} empty={report.EmptyCandidateLists-empty} directReach={report.DirectReachRejects-direct} deadlineStops={report.DeadlineStops-deadline} bridgesLeft={maxBridges-used[job.RouteIndex]}");
                // A blocker can be the current job, a fixed anchor, or
                // an already resolved segment. Only the latter can guide
                // a suffix rollback. Compare stable job IDs, not route IDs
                // or sorted search order (chords are prioritized).
                int blockerOrder=-1,blockerVotes=0;
                if(report.ProtectedOwnerVotes.Count>0)
                {
                    var owners=new List<string>();
                    if(report.ProtectedOwnerVotes.TryGetValue(-1,out int anchorVotes))
                        owners.Add("anchor:"+anchorVotes);
                    if(report.ProtectedOwnerVotes.TryGetValue(job.Id,out int selfVotes))
                        owners.Add("self:"+selfVotes);
                    for(int k=0;k<i;k++)
                    {
                        var prior=jobs[k];
                        if(!resolved.Contains(prior.Id)||!report.ProtectedOwnerVotes.TryGetValue(prior.Id,out int votes))continue;
                        owners.Add($"job{prior.Id}/route{prior.RouteIndex}/{prior.Route.Kind}/order{k}:{votes}");
                        // Earliest order wins ties, so the full conflicting
                        // suffix can be consistently restored.
                        if(votes>blockerVotes){blockerVotes=votes;blockerOrder=k;}
                    }
                    report.JobFailures.Add($"protected owners failedJob={job.Id} votes=[{string.Join(";",owners)}] strongestPriorOrder={blockerOrder} votes={blockerVotes}");
                }

                // Preserve every original v8 recovery pass. Only after
                // these fail do we spend extra budget on owner-directed
                // recovery, protecting the existing v8 success baseline.
                bool guided=recoveryPass>=recoveryPasses||recoveryChecks<=0;
                if(guided&&(ownerPass>=ownerPasses||ownerChecks<=0||blockerOrder<0))return false;
                recoveryPass++;
                if(guided){ownerPass++;report.OwnerGuidedRollbacks++;}
                int target=guided?blockerOrder:Mathf.Max(0,i-recoveryPass);
                // In a bounded split attempt spend the single recovery on
                // the actual prior blocker, if present, not just its neighbor.
                if(HasSplit&&!guided&&blockerOrder>=0)target=blockerOrder;
                for(int k=i;k>=target;k--)
                {
                    var oldJob=jobs[k];var old=checkpoints[k];
                    Rollback(old.Placed);
                    trimArcs(old.Arcs);
                    var list=Routes[oldJob.RouteIndex];
                    for(int n=list.Count-1;n>=old.RouteCount;n--)
                        if(list[n].graphNodeId<0&&list[n].connectiveGroup==0)surfaces.Remove(list[n]);
                    if(list.Count>old.RouteCount)list.RemoveRange(old.RouteCount,list.Count-old.RouteCount);
                    used[oldJob.RouteIndex]=old.Used;
                    resolved.Remove(oldJob.Id);
                    checkpoints[k]=null;
                }
                report.RouteRollbacks++;report.ReopenedJobs+=i-target+1;
                report.RecoveryPasses=recoveryPass;
                // The original pass retains its full existing budget.
                // Each recovery pass receives a fixed additional allowance;
                // unused original work is not charged twice.
                budget+=guided?ownerChecks:recoveryChecks;
                routeDeadline=budget;
                report.JobFailures.Add($"rollback pass={recoveryPass} fromOrder={i} toOrder={target} nextBudget={budget} mode={(guided?"protected-owner":"sequential")} blockerJob={(guided?jobs[target].Id:-1)} blockerVotes={(guided?blockerVotes:0)}");
                i=target;
            }
            report.Recovered=recoveryPass>0;
            report.OwnerRecovered=ownerPass>0;
            report.ActiveProtectedJob=-1;
            report.FailedJob=-1;Failure=null;
            return true;
        }

        bool Commit(RoomMaker.Platform p,List<RoomMaker.Platform> neighbours)
        {
            if(Checks>=budget||Checks>=routeDeadline)return false;
            Checks++;
            if(recoveryPass>0)RecoveryWork++;
            if(ownerPass>0)report.OwnerRecoveryChecks++;
            long start=Stopwatch.GetTimestamp();
            bool ok=accept(p.graphNodeId,p,neighbours);
            report.ValidationTicks+=Stopwatch.GetTimestamp()-start;
            if(!ok){report.CommitRejects++;RememberRejected(p.Bounds);return false;}
            placed.Add(p);placedSet.Add(p);if(activeJob>=0)RecordDepth();return true;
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
            if(RoomMaker.IsConnectiveSeam(a,b))return false;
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
                // Distribute permanent connectors along the logical segment.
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
                    bend=sign*Mathf.Max(3,rise*(g.Topology==RoomTopologyType.ChordedRing?1.05f:.7f));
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
            // The allocated entrance is a soft hint, not a restriction.
            // Reservations and search both see the same refined approach.
            if(path.Count>2&&approachGoals.TryGetValue(route,out var allocated))
            {
                int last=path.Count-2;
                if(last==1&&allocated[0].HasValue&&allocated[1].HasValue)
                    result[1]=Vector2.Lerp(result[1],(allocated[0].Value+allocated[1].Value)*.5f,.65f);
                else
                {
                    if(allocated[0].HasValue)result[1]=Vector2.Lerp(result[1],allocated[0].Value,.65f);
                    if(allocated[1].HasValue)result[last]=Vector2.Lerp(result[last],allocated[1].Value,.65f);
                }
            }
            return result;
        }

        int JobWeight(Job job)
        {
            int edges=job.Route.NodeIds.Count-1;
            int weight=Mathf.Max(1,edges)*(job.Route.Kind==TerrainRouteKind.Chord?3:
                job.Route.Kind==TerrainRouteKind.Ring?2:1);
            if(HasSplit&&splitPressure.TryGetValue(job.Id,out int pressure))weight+=Mathf.Clamp(pressure/20,0,4);
            return weight;
        }

        // Try the verified landing pair as a reversible prefix/suffix of
        // the actual route. All commits use the current solid and arc index.
        // A failed trial restores the same checkpoint before normal search.
        bool TrySeededRoute(Job job,int end,out List<RoomMaker.Platform> path)
        {
            path=null;
            if(!entranceSeeds.TryGetValue(job.Id,out var pair)||Checks>=end)return false;
            var candidate=Expanded(job.Route,job.Id,0);
            int l=1,r=candidate.Count-2;
            if(l>r)return false;
            int mark=placed.Count,arcs=arcMark(),before=Checks;
            report.EntranceRoutes++;
            routeDeadline=end;bool ok=false;
            report.ReuseEntranceWitnesses=true;
            try
            {
                if(pair[0].HasValue)
                {
                    var p=candidate[l];p.position=pair[0].Value;
                    var near=candidate[0];var neighbours=new List<RoomMaker.Platform>{near};
                    if(l==r)neighbours.Add(candidate[r+1]);
                    if(!Commit(p,neighbours))return false;
                    l++;
                }
                if(l<=r&&pair[1].HasValue)
                {
                    var p=candidate[r];p.position=pair[1].Value;
                    var neighbours=new List<RoomMaker.Platform>{candidate[r+1]};
                    if(l==r)neighbours.Add(candidate[l-1]);
                    if(!Commit(p,neighbours))return false;
                    r--;
                }
                // When the two entrances are adjacent, the second Commit
                // has already validated both neighbors, including their shared edge.
                if(l<=r)
                {
                    var goals=PathHints(candidate,job.Route,0);
                    goals[l-1]=candidate[l-1].position;goals[r+1]=candidate[r+1].position;
                    for(int i=l;i<=r;i++)goals[i]=Vector2.Lerp(goals[i],Vector2.Lerp(goals[l-1],goals[r+1],(i-l+1)/(float)(r-l+2)),.65f);
                    if(!Grow(candidate,goals,l,r,true,job.Id,2+recoveryPass*7))return false;
                }
                ok=true;path=candidate;report.EntranceSuccesses++;return true;
            }
            finally
            {
                report.ReuseEntranceWitnesses=false;
                report.EntranceChecks+=Checks-before;
                if(!ok){Rollback(mark);trimArcs(arcs);report.EntranceRollbacks++;}
                routeDeadline=budget;
            }
        }

        bool ConnectRoute(Job job,int order,int bridgeLimit,out List<RoomMaker.Platform> path)
        {
            path=null;
            var route=job.Route;
            int mark=placed.Count, available=budget-Checks, weight=0;
            for(int i=order;i<jobs.Count;i++)weight+=JobWeight(jobs[i]);
            int local=Mathf.Min(available,Mathf.Max(64,available*JobWeight(job)/Mathf.Max(1,weight)));
            if(flexibleStage>0&&!HasSplit)local=Mathf.Min(available,local+Mathf.Min(local/2,available-local));
            if(HasSplit&&order==jobs.Count-1)local=available;
            int end=Mathf.Min(budget,Checks+local);
            if(JointRoute(job)&&entranceSeeds.ContainsKey(job.Id))
            {
                // Use at most a quarter of the local allowance (96 checks)
                // and leave the rest for ordinary alternatives.
                int seedEnd=Mathf.Min(end,Checks+Mathf.Min(96,Mathf.Max(1,local/4)));
                if(TrySeededRoute(job,seedEnd,out path))return true;
            }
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
            int variants=Mathf.Min(flexibleStage>0?8:6,Mathf.Max(3,bridgeLimit-baseExtra+1));
            for(int v=0;v<variants&&Checks<end;v++)
            {
                int extra=Mathf.Min(bridgeLimit,baseExtra+v);
                var candidate=Expanded(route,job.Id,extra);
                // Preserve the original sequence on the initial pass.
                // Recovery changes bend and deterministic candidate samples.
                int variant=v+recoveryPass*7;
                var goals=PathHints(candidate,route,variant);
                if(recoveryPass>0&&candidate.Count>2)
                {
                    Vector2 d=(Vector2)(last.position-first.position);
                    Vector2 normal=new Vector2(-d.y,d.x).normalized;
                    float bend=(recoveryPass%2==0?-1f:1f)*Mathf.Max(3,rise*.65f)*recoveryPass;
                    for(int k=1;k<goals.Length-1;k++)
                        goals[k]+=normal*bend*Mathf.Sin(Mathf.PI*k/(goals.Length-1));
                }
                if(jobPorts.TryGetValue(job.Id,out var pp))
                    for(int k=1;k<goals.Length-1;k++)
                    {
                        float t=k/(float)(goals.Length-1);
                        goals[k]+=Vector2.Lerp(pp[0]-goals[0],pp[1]-goals[goals.Length-1],t)*.45f;
                    }
                if(useReservations&&v==2)report.RelaxedJobs++;
                routeDeadline=Mathf.Min(end,Checks+Mathf.Max(20,(end-Checks)/Mathf.Max(1,variants-v)));
                bool ok;
                if(candidate.Count==2)
                {
                    Checks++;
                    if(recoveryPass>0)RecoveryWork++;
                    if(ownerPass>0)report.OwnerRecoveryChecks++;
                    long start=Stopwatch.GetTimestamp();
                    bool reachable=CanReach(first,last);
                    if(!reachable)report.DirectReachRejects++;
                    ok=reachable&&connect(first,last);
                    report.ValidationTicks+=Stopwatch.GetTimestamp()-start;
                    if(!ok)report.CommitRejects++;
                }
                else ok=Grow(candidate,goals,1,candidate.Count-2,variant%2==0,job.Id,variant);
                if(ok){path=candidate;routeDeadline=budget;return true;}
                Rollback(mark);
                foreach(var p in candidate)if(p.graphNodeId<0&&p.connectiveGroup==0)surfaces.Remove(p);
            }
            // A local deadline can leave substantial global slack. Permit
            // one bounded extra variant while reserving a minimum allowance
            // for every not-yet-processed job. The global cap never changes.
            if(JointRoute(job)&&Checks>=end)
            {
                int spare=budget-Checks-64*(jobs.Count-order-1);
                if(spare>=32)
                {
                    int before=Checks,extra=Mathf.Min(bridgeLimit,baseExtra+1);
                    var candidate=Expanded(route,job.Id,extra);
                    int variant=variants+recoveryPass*7+2;
                    var goals=PathHints(candidate,route,variant);
                    routeDeadline=Checks+Mathf.Min(96,spare);
                    bool ok=candidate.Count>2&&Grow(candidate,goals,1,candidate.Count-2,true,job.Id,variant);
                    report.EntranceBorrowChecks+=Checks-before;
                    if(ok){path=candidate;routeDeadline=budget;return true;}
                    Rollback(mark);
                    foreach(var p in candidate)if(p.graphNodeId<0&&p.connectiveGroup==0)surfaces.Remove(p);
                }
            }
            routeDeadline=budget;
            return false;
        }

        bool Grow(List<RoomMaker.Platform> path,Vector2[] goals,int l,int r,bool left,int route,int variant)
        {
            if(l>r)return true;
            if(Checks>=routeDeadline){report.DeadlineStops++;return false;}
            int id=left?l:r;
            var p=path[id];var a=path[l-1];var b=path[r+1];
            var near=left?a:b;var far=left?b:a;
            var neighbours=new List<RoomMaker.Platform>{near};
            if(l==r)neighbours.Add(far);
            int mark=placed.Count;
            var candidates=Candidates(p,near,far,goals[id],r-l,path,left?l+1:l,left?r:r-1,route,variant,id);
            if(candidates.Count==0)report.EmptyCandidateLists++;
            foreach(var c in candidates)
            {
                if(Checks>=routeDeadline){report.DeadlineStops++;break;}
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

        static long CountPositions(List<Interval> intervals)
        {
            long n=0;foreach(var r in intervals)n+=(long)r.Max-r.Min+1;return n;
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
            long started=Stopwatch.GetTimestamp();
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
                long reachable=CountPositions(ranges);
                ranges=Intersect(ranges,new List<Interval>{new Interval(minX,maxX)});
                report.ReachPositions+=reachable-CountPositions(ranges);
                long beforeCollision=CountPositions(ranges);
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
                report.CollisionPositions+=beforeCollision-CountPositions(ranges);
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
                        report.Samples++;
                        int hits=useReservations?ReservationHits(p.Bounds,route):0;
                        // First variants protect other unresolved lanes.
                        // Later variants permit overlap at a score cost;
                        // all actual protected jumps remain hard constraints.
                        if(hits>0&&variant<2){report.ReservationRejects++;RememberRejected(p.Bounds);continue;}
                        if(hits>0)report.ReservationPenalties++;
                        float noise=RoomTerrainGeometry.ValueNoise(SeedUtility.Derive(seed,y),x*.21f);
                        float d=Vector2.Distance(p.position,goal);
                        float progress=Vector2.Distance(p.position,far.position)/(remaining+1);
                        float challenge=0f;
                        if(flexibleStage>0&&p.graphNodeId>=0)
                        {
                            var node=g.Nodes[p.graphNodeId];
                            float target=(node.Role==TerrainNodeRole.Door||node.Role==TerrainNodeRole.Hub||
                                node.Role==TerrainNodeRole.Start) ? .35f : Mathf.Lerp(.40f,.75f,Mathf.Clamp01((node.Difficulty-1)/3f));
                            float horizontal=Mathf.Max(0,Mathf.Abs(p.position.x-near.position.x)-(p.width+near.width)*.5f);
                            float usage=Mathf.Max(horizontal/Mathf.Max(1,reach[rise]),
                                Mathf.Abs(p.position.y-near.position.y)/(float)Mathf.Max(1,rise));
                            challenge=Mathf.Abs(usage-target)*2f;
                        }
                        float entranceCost=0f;
                        if(jointEntrances)
                            foreach(var reservedEntrance in entranceFootprints)
                                if(reservedEntrance.JobId!=route&&!resolved.Contains(reservedEntrance.JobId)&&p.Bounds.Overlaps(reservedEntrance.Bounds))entranceCost+=reservationPenalty*2f;
                        result.Add(new Candidate{Position=p.position,Score=d+progress*.25f+noise*2f+Mathf.Min(hits,12)*reservationPenalty+challenge+entranceCost});
                    }
                }
            }
            result.Sort((a,b)=>
            {
                int c=a.Score.CompareTo(b.Score);if(c!=0)return c;
                c=a.Position.x.CompareTo(b.Position.x);return c!=0?c:a.Position.y.CompareTo(b.Position.y);
            });
            if(result.Count>48)result.RemoveRange(48,result.Count-48);
            report.CandidateTicks+=Stopwatch.GetTimestamp()-started;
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

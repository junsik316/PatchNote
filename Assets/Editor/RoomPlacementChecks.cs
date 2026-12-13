using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;
using UnityEditor;
using UnityEngine;
using Debug = UnityEngine.Debug;

// Tests the actual saved room geometry, not just the logical graph.
// No scene transitions, tilemaps, spawned enemies or live room-cache writes.
public static class RoomPlacementChecks
{
    private sealed class Counts
    {
        public int Total, Normal, Fallback, Error;
        public void Add(int result)
        {
            Total++;
            if (result == 0) Normal++;
            else if (result == 1) Fallback++;
            else Error++;
        }
        public string Summary()
        {
            return $"normal={Normal}/{Total} ({Rate(Normal, Total):F2}%), " +
                $"fallback={Fallback}/{Total} ({Rate(Fallback, Total):F2}%), " +
                $"error={Error}/{Total}, failure={Rate(Fallback + Error, Total):F2}%";
        }
    }

    private sealed class Perf
    {
        readonly List<double> values=new List<double>();
        public void Add(long ticks)=>values.Add(ticks*1000.0/Stopwatch.Frequency);
        public string Summary()
        {
            if(values.Count==0)return "n/a";
            values.Sort();double sum=0;foreach(double v in values)sum+=v;
            return $"mean={sum/values.Count:F2}ms median={values[(values.Count-1)/2]:F2}ms P95={values[Math.Max(0,(int)Math.Ceiling(values.Count*.95)-1)]:F2}ms P99={values[Math.Max(0,(int)Math.Ceiling(values.Count*.99)-1)]:F2}ms max={values[values.Count-1]:F2}ms";
        }
    }

    private sealed class ReservationTotals
    {
        public int Attempts,Regions,Jobs,Relaxed;
        public long Area,Overlap,Plan,Released,Samples,Reach,Collision,Rejects,Penalties,Commit,Protected,Jump,Bounds,Clearance;
        public long CacheHits,CacheMisses,IndexedArcs;
        public long MotionHits,MotionMisses,LandingHits,LandingMisses,ReachHits,ReachMisses,
            DuplicateEndpoints,MotionArcs,MotionBuilt,MotionUsed;
        public long SliceQueries,SliceFull,SliceReturned;
        public long Rollbacks,Reopened,RecoveryPasses,RecoveryChecks,Recovered,Empty,Direct,Deadlines;
        public long OwnerTracked,OwnerVotes,OwnerRollbacks,OwnerChecks,OwnerRecovered;
        public long FlexAttempts,FlexSuccess,FlexConflicts,FlexSearches,FlexHits,FlexAccepts,FlexReplaces,FlexRestores,FlexLimits;
        public long SplitAttempts,SplitRooms,SplitLayouts,SplitForwardProbes,SplitLinkChecks,SplitFlat,SplitStaggered,SplitSegmented;
        public long SpaceAttempts,SpaceRooms,SpaceEvaluations,SpaceProbes,SpaceMoves,SpaceBeforeAssigned,SpaceAfterAssigned,SpaceDemands;
        public double SpaceBeforeScore,SpaceAfterScore;
        public void Add(RoomGraphPlatformPlacer.Report r)
        {
            Attempts++;Regions+=r.Regions;Jobs+=r.Jobs;Relaxed+=r.RelaxedJobs;
            Area+=r.Area;Overlap+=r.Overlap;Plan+=r.PlanArea;Released+=r.ReleasedArea;
            Samples+=r.Samples;Reach+=r.ReachPositions;Collision+=r.CollisionPositions;
            Rejects+=r.ReservationRejects;Penalties+=r.ReservationPenalties;Commit+=r.CommitRejects;
            Protected+=r.ProtectedRejects;Jump+=r.JumpRejects;Bounds+=r.BoundsRejects;Clearance+=r.ClearanceRejects;
            CacheHits+=r.JumpCacheHits;CacheMisses+=r.JumpCacheMisses;IndexedArcs+=r.IndexedArcs;
            MotionHits+=r.MotionHits;MotionMisses+=r.MotionMisses;
            LandingHits+=r.LandingCacheHits;LandingMisses+=r.LandingCacheMisses;
            ReachHits+=r.ReachCacheHits;ReachMisses+=r.ReachCacheMisses;
            DuplicateEndpoints+=r.DuplicateEndpoints;MotionArcs+=r.MotionArcTrials;
            MotionBuilt+=r.MotionSamplesBuilt;MotionUsed+=r.MotionSamplesUsed;
            SliceQueries+=r.SliceQueries;SliceFull+=r.SliceFullEntries;SliceReturned+=r.SliceReturnedEntries;
            Rollbacks+=r.RouteRollbacks;Reopened+=r.ReopenedJobs;RecoveryPasses+=r.RecoveryPasses;
            RecoveryChecks+=r.RecoveryChecks;Recovered+=r.Recovered?1:0;
            Empty+=r.EmptyCandidateLists;Direct+=r.DirectReachRejects;Deadlines+=r.DeadlineStops;
            SplitAttempts+=r.SplitStage>0?1:0;SplitRooms+=r.SplitRoomSuccess?1:0;SplitLayouts+=r.SplitLayouts;
            SplitForwardProbes+=r.SplitForwardProbes;SplitLinkChecks+=r.SplitLinkChecks;
            if(r.SplitShape=="flat")SplitFlat++;
            else if(r.SplitShape=="staggered")SplitStaggered++;
            else if(r.SplitShape=="segmented")SplitSegmented++;
            SpaceAttempts+=r.AnchorSpaceEvaluations>0?1:0;SpaceRooms+=r.AnchorSpaceRoomSuccess?1:0;
            SpaceEvaluations+=r.AnchorSpaceEvaluations;SpaceProbes+=r.AnchorSpaceProbes;SpaceMoves+=r.AnchorSpaceMoves;
            SpaceBeforeAssigned+=r.AnchorSpaceBeforeAssigned;SpaceAfterAssigned+=r.AnchorSpaceAfterAssigned;SpaceDemands+=r.AnchorSpaceDemands;
            SpaceBeforeScore+=r.AnchorSpaceBeforeScore;SpaceAfterScore+=r.AnchorSpaceAfterScore;
            FlexAttempts+=r.FlexibleStage>0?1:0;FlexSuccess+=r.FlexibleRoomSuccess?1:0;
            FlexConflicts+=r.FlexibleConflictCandidates;FlexSearches+=r.FlexibleArcSearches;
            FlexHits+=r.FlexibleAlternativeHits;FlexAccepts+=r.FlexibleAcceptedCandidates;
            FlexReplaces+=r.FlexibleArcReplacements;FlexRestores+=r.FlexibleArcRestores;FlexLimits+=r.FlexibleLimitRejects;
            OwnerTracked+=r.OwnerTrackedRejects;OwnerVotes+=r.OwnerVotes;
            OwnerRollbacks+=r.OwnerGuidedRollbacks;OwnerChecks+=r.OwnerRecoveryChecks;
            OwnerRecovered+=r.OwnerRecovered?1:0;
        }
        public string Summary()=> $"attempts={Attempts} mean regions={Regions/(double)Math.Max(1,Attempts):F1} mean union={Area/(double)Math.Max(1,Attempts):F1} tiles² area ratio={RateLong(Area,Plan):F2}% overlap={RateLong(Overlap,Area):F2}% released={RateLong(Released,Area):F2}% relaxed jobs={Relaxed}/{Jobs} samples={Samples} reservation rejects={Rejects} penalties={Penalties} reach-pruned positions={Reach} collision-pruned positions={Collision} commit rejects={Commit} (protected={Protected}, jump={Jump}, bounds={Bounds}, clearance={Clearance}) jump cache={CacheHits}/{CacheHits+CacheMisses} ({RateLong(CacheHits,CacheHits+CacheMisses):F2}%) indexed arcs={IndexedArcs} | motion cache={MotionHits}/{MotionHits+MotionMisses} ({RateLong(MotionHits,MotionHits+MotionMisses):F2}%) landing cache={LandingHits}/{LandingHits+LandingMisses} reach cache={ReachHits}/{ReachHits+ReachMisses} duplicate endpoints={DuplicateEndpoints} motion arcs={MotionArcs} samples built/used={MotionBuilt}/{MotionUsed} | slices queries={SliceQueries} returned/full={SliceReturned}/{SliceFull} ({RateLong(SliceReturned,SliceFull):F2}%) | recovery passes={RecoveryPasses} rollbacks={Rollbacks} reopened jobs={Reopened} recovered searches={Recovered} recovery checks={RecoveryChecks} empty candidate lists={Empty} direct reach rejects={Direct} deadline stops={Deadlines} | owner tracked rejects={OwnerTracked} owner votes={OwnerVotes} owner rollbacks={OwnerRollbacks} owner checks={OwnerChecks} owner recovered searches={OwnerRecovered} | flex attempts={FlexAttempts} flex rooms={FlexSuccess} flex conflicts={FlexConflicts} flex searches={FlexSearches} flex alternative hits={FlexHits} flex accepted={FlexAccepts} flex replacements={FlexReplaces} flex restores={FlexRestores} flex limit rejects={FlexLimits} | anchor space attempts={SpaceAttempts} rooms={SpaceRooms} evaluations={SpaceEvaluations} probes={SpaceProbes} moves={SpaceMoves} assigned before/after/total={SpaceBeforeAssigned}/{SpaceAfterAssigned}/{SpaceDemands} mean score before/after={SpaceBeforeScore/Math.Max(1,SpaceAttempts):F3}/{SpaceAfterScore/Math.Max(1,SpaceAttempts):F3} | split attempts={SplitAttempts} rooms={SplitRooms} layouts={SplitLayouts} forward probes={SplitForwardProbes} internal link checks={SplitLinkChecks} selected flat/staggered/segmented={SplitFlat}/{SplitStaggered}/{SplitSegmented}";
        private static double RateLong(long a,long b)=>b==0?0:100.0*a/b;
    }

    public sealed class DebugEntry
    {
        public string Label;
        public RoomGraphPlatformPlacer.Snapshot Snapshot;
    }
    public static readonly List<DebugEntry> DebugEntries=new List<DebugEntry>();
    private static double Rate(int n, int total) => total == 0 ? 0 : 100.0 * n / total;

    [MenuItem("PatchNote/Diagnostics/Run room placement checks (100)")]
    public static void Run100() => Run(100);

    [MenuItem("PatchNote/Diagnostics/Run room placement checks (1000)")]
    public static void Run1000() => Run(1000);

    [Serializable] private sealed class FailureCase
    {
        public int world,stage,room,seed;
        public string topology,reason,details;
    }
    [Serializable] private sealed class FailureFile
    {
        public List<FailureCase> cases=new List<FailureCase>();
    }
    private const string FailurePath="Library/PatchNote.RoomPlacementFailures.json";
    private const string BaselineFailurePath="Library/PatchNote.RoomPlacementBaselineFailures.json";
    private const string V8FailurePath="Library/PatchNote.RoomPlacementV8Failures.json";
    private const string V81FailurePath="Library/PatchNote.RoomPlacementV81Failures.json";
    private const string V82FailurePath="Library/PatchNote.RoomPlacementV82Failures.json";
    private const string V83FailurePath="Library/PatchNote.RoomPlacementV83Failures.json";
    [MenuItem("PatchNote/Diagnostics/Capture v8.3 failure baseline (1000)")]
    public static void CaptureV83Baseline()=>Run(1000,false,false,false,false,true);
    [MenuItem("PatchNote/Diagnostics/Replay v8.3 failure baseline")]
    public static void ReplayV83Baseline()=>ReplayFailures(V83FailurePath);
    [MenuItem("PatchNote/Diagnostics/Replay v8.3 with v8.5 early split")]
    public static void ReplayV85Early()=>ReplayFailures(V83FailurePath,true);
    [MenuItem("PatchNote/Diagnostics/Replay v8.3 with v8.5 late split")]
    public static void ReplayV85Late()=>ReplayFailures(V83FailurePath,false);

    [MenuItem("PatchNote/Diagnostics/Capture v8.2 failure baseline (1000)")]
    public static void CaptureV82Baseline()=>Run(1000,false,false,false,true);

    [MenuItem("PatchNote/Diagnostics/Replay v8.2 failure baseline")]
    public static void ReplayV82Baseline()=>ReplayFailures(V82FailurePath);

    [MenuItem("PatchNote/Diagnostics/Capture v8.1 failure baseline (1000)")]
    public static void CaptureV81Baseline()=>Run(1000,false,false,true);

    [MenuItem("PatchNote/Diagnostics/Replay v8.1 failure baseline")]
    public static void ReplayV81Baseline()=>ReplayFailures(V81FailurePath);

    [MenuItem("PatchNote/Diagnostics/Capture v8 failure baseline (1000)")]
    public static void CaptureV8Baseline()=>Run(1000,false,true);

    [MenuItem("PatchNote/Diagnostics/Replay v8 failure baseline")]
    public static void ReplayV8Baseline()=>ReplayFailures(V8FailurePath);

    [MenuItem("PatchNote/Diagnostics/Capture v7.2 failure baseline (1000)")]
    public static void CaptureBaseline()=>Run(1000,true);

    [MenuItem("PatchNote/Diagnostics/Replay v7.2 failure baseline")]
    public static void ReplayBaseline()=>ReplayFailures(BaselineFailurePath);

    [MenuItem("PatchNote/Diagnostics/Replay latest failed rooms")]
    public static void ReplayLatest()=>ReplayFailures(FailurePath);

    private static void ReplayFailures(string path,bool? earlySplit=null)
    {
        var source=FindSource();
        if(EditorApplication.isPlayingOrWillChangePlaymode||source==null||source.mapTree==null||source.mapManager==null||!source.UseGraphTerrainGeneration)
        {Debug.LogError("[FailureReplay] Open gameplay scene in Edit Mode and select RoomMaker.");return;}
        if(!System.IO.File.Exists(path)){Debug.LogWarning("[FailureReplay] No saved failure file: "+path);return;}
        var file=JsonUtility.FromJson<FailureFile>(System.IO.File.ReadAllText(path));
        if(file==null||file.cases==null){Debug.LogError("[FailureReplay] Invalid failure file.");return;}
        var go=new GameObject("Temporary failed room replay");go.hideFlags=HideFlags.HideAndDontSave;go.SetActive(false);
        int normal=0,fallback=0,error=0,skipped=0,processed=0;
        DebugEntries.Clear();
        try
        {
            var map=go.AddComponent<MapTree>();EditorUtility.CopySerialized(source.mapTree,map);
            var maker=go.AddComponent<RoomMaker>();EditorUtility.CopySerialized(source,maker);
            maker.mapTree=map;maker.mapManager=source.mapManager;maker.LogRoomGeneration=false;
            maker.GraphCaptureDebugSnapshot=true;
            if(earlySplit.HasValue){maker.GraphNodeSplitRecovery=true;maker.GraphSplitEarly=earlySplit.Value;}
            Debug.Log($"[FailureReplay] split={maker.GraphNodeSplitRecovery} early={maker.GraphSplitEarly} degree={maker.GraphNodeSplitMinDegree} attempts={maker.GraphNodeSplitAttempts} checks={maker.GraphSplitPlacementChecks} recovery passes={maker.GraphSplitRecoveryPasses} recovery checks={maker.GraphSplitRecoveryChecks}");
            maker.tilemap=null;maker.tileset=null;maker.doorPrefab=null;
            int world=int.MinValue,stage=int.MinValue;
            foreach(var c in file.cases)
            {
                if(EditorUtility.DisplayCancelableProgressBar("Replay failed rooms",$"{processed}/{file.cases.Count}",processed/(float)Math.Max(1,file.cases.Count)))break;
                processed++;
                if(world!=c.world||stage!=c.stage)
                {world=c.world;stage=c.stage;map.GenerateMap(map.CaptureGenerationContext(world,stage));}
                var node=map.GetRooms().Find(n=>n.roomId==c.room&&n.roomSeed==c.seed);
                if(node==null||node.type==MapTree.NodeType.boss)
                {skipped++;Debug.LogWarning($"[FailureReplay] seed mismatch world={world} stage={stage} room={c.room} seed={c.seed}");continue;}
                try
                {
                    long start=Stopwatch.GetTimestamp();
                    var data=maker.GenerateRoomForDiagnostics(node);
                    double elapsed=(Stopwatch.GetTimestamp()-start)*1000.0/Stopwatch.Frequency;
                    bool valid=data.isGenerated&&data.platforms.Count>0;
                    string result;
                    if(valid&&data.layoutType==RoomMaker.RoomLayoutType.GraphTerrain){normal++;result="normal";}
                    else if(valid&&data.layoutType==RoomMaker.RoomLayoutType.SafeFallback){fallback++;result="fallback";}
                    else{error++;result="error";}
                    var d=maker.LastGraphDiagnostic;
                    string header=$"[FailureReplay] world={world} stage={stage} room={c.room} seed={c.seed} topology={c.topology} result={result} generation={elapsed:F2}ms";
                    Debug.Log(header+" previous="+c.reason);
                    LogAttemptDetails(header,FailureDetails(d));
                    if(d!=null&&d.Snapshot!=null&&DebugEntries.Count<128)
                        DebugEntries.Add(new DebugEntry{Label=$"replay world={world} stage={stage} room={c.room} {result}",Snapshot=d.Snapshot});
                }
                catch(Exception e){error++;Debug.LogError($"[FailureReplay] seed={c.seed} {e}");}
            }
        }
        finally
        {
            EditorUtility.ClearProgressBar();UnityEngine.Object.DestroyImmediate(go);
            Debug.Log($"[FailureReplay] processed={processed}/{file.cases.Count} normal={normal} fallback={fallback} error={error} skipped={skipped}");
        }
    }

    // Keep each attempt in a separate console entry. The complete details
    // also remain in the captured failure JSON, independent of UI truncation.
    private static void LogAttemptDetails(string header,string details)
    {
        if(string.IsNullOrEmpty(details))return;
        var chunks=details.Split(new[]{"\nattempt="},StringSplitOptions.None);
        for(int i=0;i<chunks.Length;i++)
            Debug.Log(header+"\n"+(i==0?"":"attempt=")+chunks[i]);
    }

    private static string FailureDetails(RoomMaker.GraphDiagnostic d)
    {
        if(d==null)return "no graph diagnostic";
        var s=new StringBuilder();
        for(int i=0;i<d.Attempts.Count;i++)
        {
            var r=d.Attempts[i];
            s.Append($"attempt={i+1} recovered={r.Recovered} rollback={r.RouteRollbacks} reopened={r.ReopenedJobs} recoveryChecks={r.RecoveryChecks} ownerRollbacks={r.OwnerGuidedRollbacks} ownerChecks={r.OwnerRecoveryChecks} ownerRecovered={r.OwnerRecovered} ownerTracked={r.OwnerTrackedRejects} ownerVotes={r.OwnerVotes} flexStage={r.FlexibleStage} flexRoom={r.FlexibleRoomSuccess} flexConflicts={r.FlexibleConflictCandidates} flexSearches={r.FlexibleArcSearches} flexHits={r.FlexibleAlternativeHits} flexAccepted={r.FlexibleAcceptedCandidates} flexReplacements={r.FlexibleArcReplacements} flexRestores={r.FlexibleArcRestores} flexLimits={r.FlexibleLimitRejects} splitStage={r.SplitStage} splitRoom={r.SplitRoomSuccess} splitNode={r.SplitNode} splitDegree={r.SplitDegree} splitWingRoutes={r.SplitWingRoutes} splitLayouts={r.SplitLayouts} splitShape={r.SplitShape} splitForwardProbes={r.SplitForwardProbes} splitLinkChecks={r.SplitLinkChecks} checks={r.AttemptChecks}/{r.AttemptBudget} failure={r.AttemptFailure??"none"} spaceStage={r.AnchorSpaceStage} spaceRoom={r.AnchorSpaceRoomSuccess} spaceEvaluations={r.AnchorSpaceEvaluations} spaceProbes={r.AnchorSpaceProbes} spaceMoves={r.AnchorSpaceMoves} spaceAssigned={r.AnchorSpaceBeforeAssigned}->{r.AnchorSpaceAfterAssigned}/{r.AnchorSpaceDemands} spaceScore={r.AnchorSpaceBeforeScore:F3}->{r.AnchorSpaceAfterScore:F3} ").Append(r.Summary()).Append('\n');
            foreach(var entry in r.JobFailures)s.Append("  ").Append(entry).Append('\n');
        }
        return s.ToString();
    }

    [MenuItem("PatchNote/Diagnostics/Compare collision implementations (100)")]
    public static void CompareCollision100()=>CompareCollision(0);

    [MenuItem("PatchNote/Diagnostics/Compare v7 and motion optimization (100)")]
    public static void CompareMotion100()=>CompareCollision(1);

    [MenuItem("PatchNote/Diagnostics/Compare supplementary slicing (100)")]
    public static void CompareSlices100()=>CompareCollision(2);

    private static void CompareCollision(int mode)
    {
        bool motionOnly=mode==1,sliceOnly=mode==2;
        var source=FindSource();
        if(EditorApplication.isPlayingOrWillChangePlaymode||source==null||
            source.mapTree==null||source.mapManager==null||!source.UseGraphTerrainGeneration)
        {Debug.LogError("[CollisionParity] Open gameplay scene in Edit Mode and select RoomMaker.");return;}
        var go=new GameObject("Temporary collision parity diagnostics");
        go.hideFlags=HideFlags.HideAndDontSave;go.SetActive(false);
        int total=0,mismatch=0;long oldTicks=0,newTicks=0;
        try
        {
            var map=go.AddComponent<MapTree>();EditorUtility.CopySerialized(source.mapTree,map);
            var maker=go.AddComponent<RoomMaker>();EditorUtility.CopySerialized(source,maker);
            maker.mapTree=map;maker.mapManager=source.mapManager;maker.LogRoomGeneration=false;
            maker.GraphCaptureDebugSnapshot=false;
            maker.GraphRouteRecovery=false;
            maker.GraphProtectedOwnerRecovery=false;
            maker.GraphFlexibleRecovery=false;
            maker.GraphAnchorSpaceRecovery=false;
            maker.GraphNodeSplitRecovery=false;
            maker.tilemap=null;maker.tileset=null;maker.doorPrefab=null;
            for(int world=0;total<100;world++)
            {
                int stage=1+world%3;map.GenerateMap(map.CaptureGenerationContext(world,stage));
                foreach(var node in map.GetRooms())
                {
                    if(node.type==MapTree.NodeType.boss||total>=100)continue;
                    if(EditorUtility.DisplayCancelableProgressBar("Collision parity",total+"/100",total/100f))
                        return;
                    maker.GraphOptimizeCollision=motionOnly||sliceOnly;
                    maker.GraphOptimizeJumpMotion=sliceOnly;
                    maker.GraphCacheJumpResults=motionOnly;
                    maker.GraphSliceSupplementary=false;
                    long stamp=Stopwatch.GetTimestamp();
                    var reference=maker.GenerateRoomForDiagnostics(node);
                    oldTicks+=Stopwatch.GetTimestamp()-stamp;
                    maker.GraphOptimizeCollision=true;
                    maker.GraphOptimizeJumpMotion=true;
                    maker.GraphCacheJumpResults=false;
                    maker.GraphSliceSupplementary=sliceOnly;
                    stamp=Stopwatch.GetTimestamp();
                    var optimized=maker.GenerateRoomForDiagnostics(node);
                    newTicks+=Stopwatch.GetTimestamp()-stamp;
                    total++;
                    if(!SameRoom(reference,optimized))
                    {
                        mismatch++;
                        Debug.LogError($"[CollisionParity] mismatch world={world} stage={stage} room={node.roomId} seed={node.roomSeed}");
                    }
                }
            }
        }
        finally
        {
            EditorUtility.ClearProgressBar();UnityEngine.Object.DestroyImmediate(go);
            Debug.Log($"[CollisionParity] mode={(sliceOnly?"v7.1 vs v7.2 slicing":motionOnly?"v7 vs v7.1":"reference vs v7.1")} rooms={total} mismatches={mismatch} reference={oldTicks*1000.0/Stopwatch.Frequency/Math.Max(1,total):F2}ms optimized={newTicks*1000.0/Stopwatch.Frequency/Math.Max(1,total):F2}ms (mean, same seeds)");
        }
    }

    private static bool SameList<T>(IList<T> a,IList<T> b)
    {
        if(a==null||b==null)return a==null&&b==null;
        if(a.Count!=b.Count)return false;
        for(int i=0;i<a.Count;i++)if(!EqualityComparer<T>.Default.Equals(a[i],b[i]))return false;
        return true;
    }

    private static bool SameRoom(RoomData a,RoomData b)
    {
        if(a.layoutType!=b.layoutType||a.graphPlacementAttempt!=b.graphPlacementAttempt||
            a.graphPlacementFailure!=b.graphPlacementFailure||a.roomSize!=b.roomSize||
            a.floorTileY!=b.floorTileY||a.platforms.Count!=b.platforms.Count)return false;
        for(int i=0;i<a.platforms.Count;i++)
        {
            var p=a.platforms[i];var q=b.platforms[i];
            if(p.position!=q.position||p.width!=q.width||p.thickness!=q.thickness||
                p.type!=q.type||p.shape!=q.shape||p.noiseSeed!=q.noiseSeed||
                p.graphNodeId!=q.graphNodeId||p.connectiveGroup!=q.connectiveGroup||p.connectivePart!=q.connectivePart||p.generatedBlockKind!=q.generatedBlockKind||
                p.isFloorRecovery!=q.isFloorRecovery||p.targetNode!=q.targetNode||
                p.structureKind!=q.structureKind||p.structureGroup!=q.structureGroup||
                !p.structureFootprint.Equals(q.structureFootprint)||
                !SameList(p.surfaceOffsets,q.surfaceOffsets)||!SameList(p.bottomTrim,q.bottomTrim)||
                !SameList(p.enemyRuleSlots,q.enemyRuleSlots)||!SameList(p.elements,q.elements)||
                !SameList(p.mainRouteIds,q.mainRouteIds)||!SameList(p.mainRouteOrders,q.mainRouteOrders))return false;
        }
        return true;
    }

    private static RoomMaker FindSource()
    {
        if (Selection.activeGameObject != null)
        {
            var selected = Selection.activeGameObject.GetComponent<RoomMaker>();
            if (selected != null && selected.gameObject.scene.IsValid() &&
                selected.gameObject.scene.isLoaded) return selected;
        }
        RoomMaker found = null;
        foreach (var maker in UnityEngine.Object.FindObjectsByType<RoomMaker>(
            FindObjectsInactive.Include, FindObjectsSortMode.None))
        {
            if (!maker.gameObject.scene.IsValid() || !maker.gameObject.scene.isLoaded) continue;
            if (found != null) return null; // don't silently choose among multiple scenes
            found = maker;
        }
        return found;
    }

    private static void Tally(Dictionary<string, Counts> groups, string key, int result)
    {
        if (!groups.TryGetValue(key, out Counts counts))
            groups[key] = counts = new Counts();
        counts.Add(result);
    }

    private static void Run(int requested,bool baseline=false,bool v8Baseline=false,bool v81Baseline=false,bool v82Baseline=false,bool v83Baseline=false)
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode)
        { Debug.LogError("[RoomPlacementChecks] Run in Edit Mode."); return; }
        var source = FindSource();
        if (source == null || source.mapTree == null || source.mapManager == null ||
            !source.UseGraphTerrainGeneration)
        {
            Debug.LogError("[RoomPlacementChecks] Open the gameplay scene and select its configured RoomMaker (graph generation enabled).");
            return;
        }
        if (source.mapManager.playerPrefab == null || source.mapManager.enemySpawner == null)
        {
            Debug.LogWarning("[RoomPlacementChecks] Missing player prefab or enemy spawner: default movement or empty enemy slots will be used. Results may differ from gameplay.");
        }
        var all = new Counts();
        var groups = new Dictionary<string, Counts>();
        var attempts = new SortedDictionary<int, int>();
        var failures = new List<string>();
        var failureFile=new FailureFile();
        var reasons = new Dictionary<string, int>();
        long totalTicks = 0;
        var perf=new Dictionary<string,Perf>();
        var complexityPerf=new Dictionary<string,Perf>();
        var reservations=new Dictionary<string,ReservationTotals>();
        void Time(string key,long ticks)
        {if(!perf.TryGetValue(key,out Perf p))perf[key]=p=new Perf();p.Add(ticks);}
        void Reserve(string key,RoomGraphPlatformPlacer.Report r)
        {if(!reservations.TryGetValue(key,out ReservationTotals t))reservations[key]=t=new ReservationTotals();t.Add(r);}
        DebugEntries.Clear();
        int structures = 0, extras = 0, bridges = 0, recoveryLedges = 0;
        bool cancelled = false;
        var go = new GameObject("Temporary room placement diagnostics");
        go.hideFlags = HideFlags.HideAndDontSave;
        go.SetActive(false);
        try
        {
            var map = go.AddComponent<MapTree>();
            EditorUtility.CopySerialized(source.mapTree, map);
            var maker = go.AddComponent<RoomMaker>();
            EditorUtility.CopySerialized(source, maker);
            maker.mapTree = map;
            maker.mapManager = source.mapManager;
            maker.LogRoomGeneration = false;
            if(baseline)maker.GraphRouteRecovery=false;
            if(baseline||v8Baseline)maker.GraphProtectedOwnerRecovery=false;
            if(baseline||v8Baseline||v81Baseline)maker.GraphFlexibleRecovery=false;
            if(baseline||v8Baseline||v81Baseline||v82Baseline)maker.GraphAnchorSpaceRecovery=false;
            if(baseline||v8Baseline||v81Baseline||v82Baseline||v83Baseline)maker.GraphNodeSplitRecovery=false;
            if(v8Baseline||v81Baseline||v82Baseline){maker.GraphRouteRecovery=true;maker.GraphCacheJumpResults=false;}
            if(v81Baseline||v82Baseline)maker.GraphProtectedOwnerRecovery=true;
            if(v82Baseline)maker.GraphFlexibleRecovery=true;
            // No renderer references should be used by the shared data path.
            maker.tilemap = null; maker.tileset = null; maker.doorPrefab = null;
            Debug.Log($"[RoomPlacementChecks] requested={requested}, seed sequence=0.., carving={maker.CarvingStrength}, extras={maker.UseGraphSupplementaryTerrain}, attempts={maker.GraphPlacementAttempts}, checks={maker.GraphPlacementChecks}, version={RoomMaker.GraphPlacementVersion}, anchor iterations={maker.GraphAnchorRelaxIterations}, reservations={maker.GraphReserveJumpSpaces}, penalty={maker.GraphReservationPenalty}, snapshots={maker.GraphCaptureDebugSnapshot}, optimized collision={maker.GraphOptimizeCollision}, optimization revision={RoomMaker.GraphCollisionOptimizationRevision}, motion templates={maker.GraphOptimizeJumpMotion}, result cache={maker.GraphCacheJumpResults}, supplementary slicing={maker.GraphSliceSupplementary}, slice size={maker.GraphSliceCellSize}, route recovery={maker.GraphRouteRecovery}, recovery passes={maker.GraphRouteRecoveryPasses}, recovery checks/pass={maker.GraphRouteRecoveryChecks}, baseline={baseline}, v8 baseline={v8Baseline}, protected owner recovery={maker.GraphProtectedOwnerRecovery}, owner passes={maker.GraphProtectedOwnerPasses}, owner checks/pass={maker.GraphProtectedOwnerChecks}, v8.1 baseline={v81Baseline}, flex={maker.GraphFlexibleRecovery}, flex attempts={maker.GraphFlexibleAttempts}, flex search limit={maker.GraphFlexibleArcSearchLimit}, flex alternatives={maker.GraphFlexibleAlternatives}, prefer high={maker.GraphPreferHighArcs}, v8.2 baseline={v82Baseline}, anchor space recovery={maker.GraphAnchorSpaceRecovery}, anchor space attempts={maker.GraphAnchorSpaceAttempts}, anchor space passes={maker.GraphAnchorSpacePasses}, split recovery={maker.GraphNodeSplitRecovery}, split degree={maker.GraphNodeSplitMinDegree}, split attempts={maker.GraphNodeSplitAttempts}, deck width={maker.GraphConnectiveBridgeWidth}, split early={maker.GraphSplitEarly}, split checks={maker.GraphSplitPlacementChecks}, split recovery passes={maker.GraphSplitRecoveryPasses}, split recovery checks={maker.GraphSplitRecoveryChecks}");
            for (int world = 0; all.Total < requested && !cancelled; world++)
            {
                int stage = 1 + world % 3;
                map.GenerateMap(map.CaptureGenerationContext(world, stage));
                foreach (var node in map.GetRooms())
                {
                    if (node.type == MapTree.NodeType.boss) continue;
                    if (all.Total >= requested) break;
                    if (EditorUtility.DisplayCancelableProgressBar("Room placement diagnostics",
                        $"{all.Total}/{requested} | world {world} stage {stage} room {node.roomId}",
                        all.Total / (float)requested))
                    { cancelled = true; break; }

                    RoomData data = null;
                    int result = 2;
                    string reason = null;
                    long start = Stopwatch.GetTimestamp();
                    try
                    {
                        data = maker.GenerateRoomForDiagnostics(node);
                        if (!data.isGenerated || data.platforms.Count == 0)
                            reason = "empty/unsaved room";
                        else if (data.layoutType == RoomMaker.RoomLayoutType.GraphTerrain)
                        {
                            result = 0;
                            int attempt = data.graphPlacementAttempt + 1;
                            attempts.TryGetValue(attempt, out int count);
                            attempts[attempt] = count + 1;
                            foreach (var p in data.platforms)
                            {
                                if (!string.IsNullOrEmpty(p.structureKind)) structures++;
                                if (p.isFloorRecovery) recoveryLedges++;
                                if (p.graphNodeId < 0 && p.mainRouteIds.Count > 0) bridges++;
                                if (!p.isFloorRecovery && p.graphNodeId < 0 && p.mainRouteIds.Count == 0 && p.structureGroup == 0 &&
                                    p.generatedBlockKind == RoomMaker.GeneratedBlockKind.None) extras++;
                            }
                        }
                        else if (data.layoutType == RoomMaker.RoomLayoutType.SafeFallback)
                        {
                            result = 1;
                            reason = data.graphPlacementFailure ?? "unspecified fallback";
                        }
                        else reason = "unexpected layout " + data.layoutType;
                    }
                    catch (Exception e) { reason = e.GetType().Name + ": " + e.Message; }
                    long elapsed=Stopwatch.GetTimestamp()-start;
                    totalTicks+=elapsed;Time("total",elapsed);
                    string topology = data?.terrainGraph == null ? "unknown" : data.terrainGraph.Topology.ToString();
                    var diagnostic=data==null?null:maker.LastGraphDiagnostic;
                    if(diagnostic!=null)
                    {
                        long anchor=0,reserve=0,candidate=0,validation=0,protectedTicks=0,jumpTicks=0;
                        foreach(var r in diagnostic.Attempts)
                        {
                            Reserve("all",r);Reserve(topology,r);
                            Reserve(result==0?"normal":"fallback/error",r);
                            anchor+=r.AnchorTicks;reserve+=r.ReservationTicks;
                            candidate+=r.CandidateTicks;validation+=r.ValidationTicks;
                            protectedTicks+=r.ProtectedTicks;jumpTicks+=r.JumpTicks;
                        }
                        Time("shape",diagnostic.ShapeTicks);Time("anchors",anchor);
                        Time("reservations",reserve);Time("candidate search",candidate);
                        Time("commit validation",validation);
                        Time("  protected jump collision (subset)",protectedTicks);
                        Time("  jump feasibility (subset)",jumpTicks);
                        Time("floor",diagnostic.FloorTicks);
                        Time("final validation",diagnostic.FinalValidationTicks);Time("supplementary",diagnostic.SupplementaryTicks);
                        if(result!=0&&diagnostic.Attempts.Count>0)
                            reason=(reason??"unknown")+" | "+diagnostic.Attempts[diagnostic.Attempts.Count-1].Summary();
                        if(diagnostic.Snapshot!=null&&DebugEntries.Count<128&&
                            (result!=0||DebugEntries.Count==0))
                            DebugEntries.Add(new DebugEntry{Label=$"world={world} stage={stage} room={node.roomId} {topology} {(result==0?"normal":"failure")}",Snapshot=diagnostic.Snapshot});
                    }
                    all.Add(result);
                    string complexityKey="complexity/"+topology+"/doors/"+node.connections.Count;
                    Tally(groups,complexityKey,result);
                    if(!complexityPerf.TryGetValue(complexityKey,out Perf cp))complexityPerf[complexityKey]=cp=new Perf();
                    cp.Add(elapsed);
                    Time(result==0?"normal total":"fallback/error total",elapsed);
                    Tally(groups, "topology/" + topology, result);
                    Tally(groups, "doors/" + node.connections.Count, result);
                    Tally(groups, "room/" + node.type, result);
                    Tally(groups, "difficulty/" + node.targetDifficulty, result);
                    if (result != 0)
                    {
                        reason = reason ?? "unknown failure";
                        failureFile.cases.Add(new FailureCase{world=world,stage=stage,room=node.roomId,seed=node.roomSeed,
                            topology=topology,reason=reason,details=FailureDetails(diagnostic)});
                        failures.Add($"world={world} stage={stage} room={node.roomId} roomSeed={node.roomSeed} topology={topology} doors={node.connections.Count} result={(result == 1 ? "SafeFallback" : "ERROR")} reason={reason}");
                        // Aggregate exhausted-search messages independently of check count.
                        int sep = reason.IndexOf(", checks=", StringComparison.Ordinal);
                        if(sep<0)sep=reason.IndexOf(" | ",StringComparison.Ordinal);
                        string key = sep < 0 ? reason : reason.Substring(0, sep);
                        reasons.TryGetValue(key, out int n); reasons[key] = n + 1;
                    }
                }
            }
        }
        catch (Exception e)
        {
            Debug.LogError("[RoomPlacementChecks] Run interrupted: " + e);
        }
        finally
        {
            EditorUtility.ClearProgressBar();
            UnityEngine.Object.DestroyImmediate(go);
        }

        // Keep a completed baseline intact even when later replays or
        // cancelled runs occur. Files live under Library, not Assets.
        if(!cancelled&&all.Total==requested)
        {
            try
            {
                string path=baseline?BaselineFailurePath:v8Baseline?V8FailurePath:v81Baseline?V81FailurePath:v82Baseline?V82FailurePath:v83Baseline?V83FailurePath:FailurePath;
                System.IO.Directory.CreateDirectory("Library");
                System.IO.File.WriteAllText(path,JsonUtility.ToJson(failureFile,true));
                Debug.Log($"[RoomPlacementChecks] saved failure cases={failureFile.cases.Count} path={path}");
            }
            catch(Exception e){Debug.LogWarning("[RoomPlacementChecks] cannot save failures: "+e.Message);}
        }
        var report = new StringBuilder("[RoomPlacementChecks] ");
        report.Append(cancelled ? "Cancelled" : all.Total == requested ? "Completed" : "Incomplete");
        report.Append(" | ").Append(all.Summary());
        double avgMs = all.Total == 0 ? 0 : totalTicks * 1000.0 / Stopwatch.Frequency / all.Total;
        report.Append($" | mean generation={avgMs:F1}ms");
        if (all.Normal > 0)
            report.Append($" | mean structures={structures/(double)all.Normal:F2}, mean supplementary={extras/(double)all.Normal:F2}, mean route bridges={bridges/(double)all.Normal:F2}, floor recovery ledges={recoveryLedges}");
        foreach (var pair in attempts) report.Append($"\n  successful attempt {pair.Key}: {pair.Value}");
        var keys = new List<string>(groups.Keys); keys.Sort(StringComparer.Ordinal);
        foreach (var key in keys) report.Append("\n  ").Append(key).Append(": ").Append(groups[key].Summary());
        foreach (var pair in reasons) report.Append($"\n  failure reason ({pair.Value}): {pair.Key}");
        Debug.Log(report.ToString());
        var detail=new StringBuilder("[RoomPlacementChecks] Reservation diagnostics (all attempts; position-prunes and sampled rejects have different units)");
        foreach(var pair in reservations)detail.Append("\n  ").Append(pair.Key).Append(": ").Append(pair.Value.Summary());
        Debug.Log(detail.ToString());
        var timing=new StringBuilder("[RoomPlacementChecks] Phase timing (per room, all attempts)");
        foreach(var pair in perf)timing.Append("\n  ").Append(pair.Key).Append(": ").Append(pair.Value.Summary());
        Debug.Log(timing.ToString());
        var complexityTiming=new StringBuilder("[RoomPlacementChecks] Topology x doors timing");
        foreach(var pair in complexityPerf)
        {
            complexityTiming.Append("\n  ").Append(pair.Key).Append(": ").Append(pair.Value.Summary());
            if(complexityTiming.Length>8000){Debug.Log(complexityTiming.ToString());complexityTiming.Clear();}
        }
        if(complexityTiming.Length>0)Debug.Log(complexityTiming.ToString());
        // Chunk seed logs so a large run does not exceed one console entry.
        for (int i = 0; i < failures.Count; i += 20)
            Debug.Log("[RoomPlacementChecks] Failure seeds\n" +
                string.Join("\n", failures.GetRange(i, Math.Min(20, failures.Count - i))));
        foreach(var c in failureFile.cases)
            LogAttemptDetails($"[RoomPlacementChecks] Failure analysis world={c.world} stage={c.stage} room={c.room} seed={c.seed} topology={c.topology}",c.details);
    }
}

 
// Uses saved search-space coordinates, not the live fallback tilemap.
public sealed class RoomReservationDebugWindow : EditorWindow
{
    int selected;
    bool ring=true,chord=true,other=true,jumps=true,ports=true,rejected=true,platforms=true;
    bool registered;
    [MenuItem("PatchNote/Diagnostics/Inspect room reservation snapshots")]
    public static void Open()=>GetWindow<RoomReservationDebugWindow>("Room reservations");

    void OnEnable()
    {
        if(!registered){SceneView.duringSceneGui+=DrawScene;registered=true;}
    }
    void OnDisable()
    {
        if(registered){SceneView.duringSceneGui-=DrawScene;registered=false;}
    }
    RoomGraphPlatformPlacer.Snapshot Current()
    {
        var list=RoomPlacementChecks.DebugEntries;
        if(list.Count==0)return null;
        selected=Mathf.Clamp(selected,0,list.Count-1);
        return list[selected].Snapshot;
    }
    void OnGUI()
    {
        var list=RoomPlacementChecks.DebugEntries;
        if(list.Count==0)
        {
            EditorGUILayout.HelpBox("Enable Graph Capture Debug Snapshot on the source RoomMaker, then run room placement checks. Snapshots are kept in memory until the next run or domain reload.",MessageType.Info);
            return;
        }
        var labels=new string[list.Count];
        for(int i=0;i<labels.Length;i++)labels[i]=list[i].Label;
        selected=EditorGUILayout.Popup("Room",Mathf.Clamp(selected,0,labels.Length-1),labels);
        var s=Current();
        EditorGUILayout.LabelField("Seed / attempt",s.Seed+" / "+(s.Attempt+1));
        EditorGUILayout.LabelField("Failed segment",s.FailedJob.ToString());
        EditorGUILayout.HelpBox(s.Failure??"Placement search succeeded (before floor/extras).",MessageType.None);
        ring=EditorGUILayout.Toggle("Ring reservation",ring);
        chord=EditorGUILayout.Toggle("Chord reservation",chord);
        other=EditorGUILayout.Toggle("Other reservation",other);
        jumps=EditorGUILayout.Toggle("Verified jump paths",jumps);
        ports=EditorGUILayout.Toggle("Connection ports",ports);
        rejected=EditorGUILayout.Toggle("Rejected samples",rejected);
        platforms=EditorGUILayout.Toggle("Platform bounds",platforms);
        EditorGUILayout.HelpBox("The overlay is centered at the scene origin for inspection. It does not replace or modify the live room.",MessageType.Info);
        if(GUILayout.Button("Frame snapshot in Scene View"))
        {
            Bounds b=SnapshotBounds(s);
            var view=SceneView.lastActiveSceneView;
            if(view!=null){view.in2DMode=true;view.LookAt(Vector3.zero,Quaternion.identity,Mathf.Max(10,b.size.magnitude*.65f),true);}
        }
        if(GUI.changed)SceneView.RepaintAll();
    }
    static Bounds SnapshotBounds(RoomGraphPlatformPlacer.Snapshot s)
    {
        bool first=true;Bounds b=new Bounds(Vector3.zero,Vector3.one);
        void Include(RectInt r)
        {
            var v=new Bounds(new Vector3(r.x+r.width*.5f,r.y+r.height*.5f,0),new Vector3(r.width,r.height,0));
            if(first){b=v;first=false;}else b.Encapsulate(v);
        }
        foreach(var r in s.Platforms)Include(r);
        foreach(var r in s.Anchors)Include(r);
        foreach(var r in s.Regions)Include(r.Bounds);
        foreach(var r in s.Rejected)Include(r);
        return b;
    }
    static void DrawRect(RectInt r,Vector3 offset,Color color,bool fill)
    {
        var a=new Vector3(r.xMin,r.yMin,0)-offset;
        var b=new Vector3(r.xMax,r.yMin,0)-offset;
        var c=new Vector3(r.xMax,r.yMax,0)-offset;
        var d=new Vector3(r.xMin,r.yMax,0)-offset;
        var v=new[]{a,b,c,d};
        Handles.DrawSolidRectangleWithOutline(v,fill?new Color(color.r,color.g,color.b,.10f):Color.clear,color);
    }
    void DrawScene(SceneView view)
    {
        var s=Current();if(s==null)return;
        Vector3 offset=SnapshotBounds(s).center;
        Color old=Handles.color;
        foreach(var r in s.Regions)
        {
            bool isChord=r.Kind==TerrainRouteKind.Chord,isRing=r.Kind==TerrainRouteKind.Ring;
            if(isChord?!chord:isRing?!ring:!other)continue;
            Color c=isChord?new Color(.72f,.45f,1f):isRing?new Color(.25f,.65f,1f):new Color(.25f,.8f,.8f);
            if(s.ResolvedJobs.Contains(r.JobId))c.a=.25f;else c.a=.65f;
            DrawRect(r.Bounds,offset,c,true);
        }
        if(platforms)
        {
            foreach(var r in s.Platforms)DrawRect(r,offset,new Color(.8f,.8f,.8f,.9f),true);
            foreach(var r in s.Anchors)DrawRect(r,offset,Color.yellow,false);
        }
        if(jumps)
        {
            Handles.color=Color.green;
            foreach(var line in s.Jumps)
                for(int i=1;i<line.Length;i++)
                    Handles.DrawLine((Vector3)line[i-1]-offset,(Vector3)line[i]-offset);
        }
        if(ports)
        {
            Handles.color=Color.yellow;
            foreach(var p in s.Ports)Handles.DrawWireDisc((Vector3)p-offset,Vector3.forward,.35f);
        }
        if(rejected)
            foreach(var r in s.Rejected)DrawRect(r,offset,new Color(1,.25f,.25f,.5f),false);
        Handles.color=old;
    }
}

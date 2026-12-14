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
        public long SplitRelaxations,SplitPreviewLayouts,SplitPreviewLinks,SplitPreviewPassed,SplitPreviewTicks;
        public long EntrancePreviewLinks,EntrancePreviewPassed,EntranceSeeds,EntranceRoutes,EntranceSuccesses,EntranceRollbacks,EntranceChecks,EntranceBorrowChecks,EntrancePreviewTicks,EntranceArcHits,EntranceArcRejects;
        public long SharedHubAttempts,SharedHubRooms,SharedHubMembers,SharedHubDifficultySpent;
        public long RegionAttempts,RegionRooms,RegionLayouts,RegionSweeps,RegionMoves,RegionJunctions,RegionCoarsePassed,RegionScores;
        public long RouteSpaceAttempts,RouteSpaceRooms,RouteSpaceLayouts,RouteSpaceSweeps,RouteSpaceMoves,RouteSpacePreviews,RouteSpaceLinks,RouteSpacePassed,RouteSpaceRepairs,RouteSpaceScores,RouteSpacePreviewTicks;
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
            SplitRelaxations+=r.SplitRelaxations;SplitPreviewLayouts+=r.SplitPreviewLayouts;
            SplitPreviewLinks+=r.SplitPreviewLinks;SplitPreviewPassed+=r.SplitPreviewPassed;SplitPreviewTicks+=r.SplitPreviewTicks;
            if(r.SharedHubAttempt)SharedHubAttempts++;
            if(r.SharedHubSuccess){SharedHubRooms++;SharedHubMembers+=r.SharedHubMembers;SharedHubDifficultySpent+=r.SharedHubDifficultySpent;}
            if(r.RegionAttempt){RegionAttempts++;RegionLayouts+=r.RegionLayouts;RegionSweeps+=r.RegionSweeps;RegionMoves+=r.RegionMoves;RegionJunctions+=r.RegionJunctions;RegionCoarsePassed+=r.RegionCoarsePassed;RegionScores+=r.RegionScores;}
            if(r.RegionSuccess)RegionRooms++;
            if(r.RouteSpaceAttempt)RouteSpaceAttempts++;if(r.RouteSpaceSuccess)RouteSpaceRooms++;
            RouteSpaceLayouts+=r.RouteSpaceLayouts;RouteSpaceSweeps+=r.RouteSpaceSweeps;RouteSpaceMoves+=r.RouteSpaceMoves;
            RouteSpacePreviews+=r.RouteSpacePreviews;RouteSpaceLinks+=r.RouteSpaceLinks;RouteSpacePassed+=r.RouteSpacePassed;
            RouteSpaceRepairs+=r.RouteSpaceRepairs;RouteSpaceScores+=r.RouteSpaceScores;RouteSpacePreviewTicks+=r.RouteSpacePreviewTicks;
            EntrancePreviewLinks+=r.EntrancePreviewLinks;EntrancePreviewPassed+=r.EntrancePreviewPassed;EntranceSeeds+=r.EntranceSeeds;
            EntranceRoutes+=r.EntranceRoutes;EntranceSuccesses+=r.EntranceSuccesses;EntranceRollbacks+=r.EntranceRollbacks;EntranceChecks+=r.EntranceChecks;
            EntranceBorrowChecks+=r.EntranceBorrowChecks;EntrancePreviewTicks+=r.EntrancePreviewTicks;EntranceArcHits+=r.EntranceArcHits;EntranceArcRejects+=r.EntranceArcRejects;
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
        public string Summary()=> $"attempts={Attempts} mean regions={Regions/(double)Math.Max(1,Attempts):F1} mean union={Area/(double)Math.Max(1,Attempts):F1} tiles² area ratio={RateLong(Area,Plan):F2}% overlap={RateLong(Overlap,Area):F2}% released={RateLong(Released,Area):F2}% relaxed jobs={Relaxed}/{Jobs} samples={Samples} reservation rejects={Rejects} penalties={Penalties} reach-pruned positions={Reach} collision-pruned positions={Collision} commit rejects={Commit} (protected={Protected}, jump={Jump}, bounds={Bounds}, clearance={Clearance}) jump cache={CacheHits}/{CacheHits+CacheMisses} ({RateLong(CacheHits,CacheHits+CacheMisses):F2}%) indexed arcs={IndexedArcs} | motion cache={MotionHits}/{MotionHits+MotionMisses} ({RateLong(MotionHits,MotionHits+MotionMisses):F2}%) landing cache={LandingHits}/{LandingHits+LandingMisses} reach cache={ReachHits}/{ReachHits+ReachMisses} duplicate endpoints={DuplicateEndpoints} motion arcs={MotionArcs} samples built/used={MotionBuilt}/{MotionUsed} | slices queries={SliceQueries} returned/full={SliceReturned}/{SliceFull} ({RateLong(SliceReturned,SliceFull):F2}%) | recovery passes={RecoveryPasses} rollbacks={Rollbacks} reopened jobs={Reopened} recovered searches={Recovered} recovery checks={RecoveryChecks} empty candidate lists={Empty} direct reach rejects={Direct} deadline stops={Deadlines} | owner tracked rejects={OwnerTracked} owner votes={OwnerVotes} owner rollbacks={OwnerRollbacks} owner checks={OwnerChecks} owner recovered searches={OwnerRecovered} | flex attempts={FlexAttempts} flex rooms={FlexSuccess} flex conflicts={FlexConflicts} flex searches={FlexSearches} flex alternative hits={FlexHits} flex accepted={FlexAccepts} flex replacements={FlexReplaces} flex restores={FlexRestores} flex limit rejects={FlexLimits} | anchor space attempts={SpaceAttempts} rooms={SpaceRooms} evaluations={SpaceEvaluations} probes={SpaceProbes} moves={SpaceMoves} assigned before/after/total={SpaceBeforeAssigned}/{SpaceAfterAssigned}/{SpaceDemands} mean score before/after={SpaceBeforeScore/Math.Max(1,SpaceAttempts):F3}/{SpaceAfterScore/Math.Max(1,SpaceAttempts):F3} | split attempts={SplitAttempts} rooms={SplitRooms} layouts={SplitLayouts} forward probes={SplitForwardProbes} internal link checks={SplitLinkChecks} selected flat/staggered/segmented={SplitFlat}/{SplitStaggered}/{SplitSegmented} relaxations={SplitRelaxations} preview layouts={SplitPreviewLayouts} preview links passed/total={SplitPreviewPassed}/{SplitPreviewLinks} preview total ms={SplitPreviewTicks*1000.0/Stopwatch.Frequency:F2} | joint entrances preview passed/total={EntrancePreviewPassed}/{EntrancePreviewLinks} seeds={EntranceSeeds} routes={EntranceSuccesses}/{EntranceRoutes} rollbacks={EntranceRollbacks} checks={EntranceChecks} borrow checks={EntranceBorrowChecks} arc reuse hits/rejects={EntranceArcHits}/{EntranceArcRejects} preview total ms={EntrancePreviewTicks*1000.0/Stopwatch.Frequency:F2} | v9.1 shared hubs rooms/attempts={SharedHubRooms}/{SharedHubAttempts} members={SharedHubMembers} difficulty spent={SharedHubDifficultySpent} | v10 regions rooms/attempts={RegionRooms}/{RegionAttempts} layouts={RegionLayouts} coarsePassed={RegionCoarsePassed} junctions={RegionJunctions} sweeps={RegionSweeps} moves={RegionMoves} scores={RegionScores} | v9 route spaces attempts={RouteSpaceAttempts} rooms={RouteSpaceRooms} layouts={RouteSpaceLayouts} sweeps={RouteSpaceSweeps} moves={RouteSpaceMoves} scores={RouteSpaceScores} repairs={RouteSpaceRepairs} previews={RouteSpacePreviews} links passed/total={RouteSpacePassed}/{RouteSpaceLinks} preview ms={RouteSpacePreviewTicks*1000.0/Stopwatch.Frequency:F2}";
        private static double RateLong(long a,long b)=>b==0?0:100.0*a/b;
    }

    public sealed class DebugEntry
    {
        public string Label;
        public RoomGraphPlatformPlacer.Snapshot Snapshot;
    }
    public static readonly List<DebugEntry> DebugEntries=new List<DebugEntry>();
    private static double Rate(int n, int total) => total == 0 ? 0 : 100.0 * n / total;

    [MenuItem("PatchNote/Diagnostics/Legacy/Run room placement checks (100)")]
    public static void Run100() => Run(100);

    [MenuItem("PatchNote/Diagnostics/Legacy/Run room placement checks (1000)")]
    public static void Run1000() => Run(1000);

    [MenuItem("PatchNote/Diagnostics/Legacy/Run room placement checks (1000, no shared hub)")]
    public static void Run1000NoSharedHub() => Run(1000,false,true);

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
    private const string V83FailurePath="Library/PatchNote.RoomPlacementV83Failures.json";
    private const string PlacementReportPath="Library/PatchNote.RoomPlacementReport.txt";
    private const string BaselineReportPath="Library/PatchNote.RoomPlacementV83Report.txt";
    private const string ReplayReportPath="Library/PatchNote.RoomPlacementReplayReport.txt";

    [MenuItem("PatchNote/Diagnostics/Legacy/Open latest placement report")]
    public static void OpenPlacementReport()=>OpenReport(PlacementReportPath);

    [MenuItem("PatchNote/Diagnostics/Legacy/Open latest replay report")]
    public static void OpenReplayReport()=>OpenReport(ReplayReportPath);

    private static void OpenReport(string path)
    {
        if(!System.IO.File.Exists(path))
        {Debug.LogWarning("[RoomPlacementChecks] No report yet: "+path);return;}
        EditorUtility.RevealInFinder(System.IO.Path.GetFullPath(path));
    }

    private static void SaveReport(string path,StringBuilder report)
    {
        try
        {
            System.IO.Directory.CreateDirectory("Library");
            System.IO.File.WriteAllText(path,report.ToString(),new UTF8Encoding(false));
            Debug.Log("[RoomPlacementChecks] Complete shareable report: "+System.IO.Path.GetFullPath(path));
        }
        catch(Exception e){Debug.LogError("[RoomPlacementChecks] Cannot save text report: "+e);}
    }

    private static void AppendReport(StringBuilder report,string text)
    {
        report.AppendLine(text).AppendLine();
    }

    // One console entry per room, with the full untruncated record always
    // written to the text report. Unity may truncate long console entries.
    private static void LogRoom(string header,string details,string path)
    {
        string block=header+"\n"+details;
        if(block.Length<=12000)Debug.Log(block);
        else Debug.Log(header+"\n"+details.Substring(0,Math.Min(details.Length,3000))+
            "\n[Console preview only; all attempts are in "+path+"]");
    }

    [MenuItem("PatchNote/Diagnostics/Legacy/Capture v8.3 failure baseline (1000)")]
    public static void CaptureV83Baseline()=>Run(1000,true);

    [MenuItem("PatchNote/Diagnostics/Legacy/Replay v8.3 failures (early split)")]
    public static void ReplayV83Baseline()=>ReplayFailures(V83FailurePath,true);

    [MenuItem("PatchNote/Diagnostics/Legacy/Replay v8.3 failures (late split)")]
    public static void ReplayV83Late()=>ReplayFailures(V83FailurePath,false);

    [MenuItem("PatchNote/Diagnostics/Legacy/Replay v8.3 failures (no snapshots)")]
    public static void ReplayV83Timing()=>ReplayFailures(V83FailurePath,true,false);

    [MenuItem("PatchNote/Diagnostics/Legacy/Replay latest failed rooms")]
    public static void ReplayLatest()=>ReplayFailures(FailurePath);

    [MenuItem("PatchNote/Diagnostics/Legacy/Replay latest failed rooms (no snapshots)")]
    public static void ReplayLatestTiming()=>ReplayFailures(FailurePath,null,false);

    private static void ReplayFailures(string path,bool? earlySplit=null,bool captureSnapshots=true)
    {
        var source=FindSource();
        if(EditorApplication.isPlayingOrWillChangePlaymode||source==null||source.mapTree==null||source.mapManager==null||!source.UseGraphTerrainGeneration)
        {Debug.LogError("[FailureReplay] Open gameplay scene in Edit Mode and select RoomMaker.");return;}
        if(!System.IO.File.Exists(path)){Debug.LogWarning("[FailureReplay] No saved failure file: "+path);return;}
        var file=JsonUtility.FromJson<FailureFile>(System.IO.File.ReadAllText(path));
        if(file==null||file.cases==null){Debug.LogError("[FailureReplay] Invalid failure file.");return;}
        var go=new GameObject("Temporary failed room replay");go.hideFlags=HideFlags.HideAndDontSave;go.SetActive(false);
        int normal=0,fallback=0,error=0,skipped=0,processed=0;
        var textReport=new StringBuilder();
        AppendReport(textReport,$"[FailureReplay] source={path} cases={file.cases.Count}");
        DebugEntries.Clear();
        try
        {
            var map=go.AddComponent<MapTree>();EditorUtility.CopySerialized(source.mapTree,map);
            var maker=go.AddComponent<RoomMaker>();EditorUtility.CopySerialized(source,maker);
            maker.mapTree=map;maker.mapManager=source.mapManager;maker.LogRoomGeneration=false;
            maker.GraphCaptureDebugSnapshot=captureSnapshots;
            if(earlySplit.HasValue){maker.GraphNodeSplitRecovery=true;maker.GraphSplitEarly=earlySplit.Value;}
            string settings=$"[FailureReplay] version={RoomMaker.GraphPlacementVersion} v10={maker.GraphRegionPlanning} v9={maker.GraphRouteSpacePlanning} sharedHub={maker.GraphSharedHubPlanning} sharedMax={maker.GraphSharedHubMaxNeighbours} legacyJoint={maker.GraphRouteSpaceLegacyJointFallback} snapshots={maker.GraphCaptureDebugSnapshot} joint entrances={maker.GraphJointEntranceRecovery} initial attempts={maker.GraphJointEntrancesOnInitialAttempts} split={maker.GraphNodeSplitRecovery} early={maker.GraphSplitEarly} degree={maker.GraphNodeSplitMinDegree} attempts={maker.GraphNodeSplitAttempts} checks={maker.GraphSplitPlacementChecks} recovery passes={maker.GraphSplitRecoveryPasses} recovery checks={maker.GraphSplitRecoveryChecks}";
            AppendReport(textReport,settings);Debug.Log(settings);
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
                {skipped++;string msg=$"[FailureReplay] seed mismatch world={world} stage={stage} room={c.room} seed={c.seed}";AppendReport(textReport,msg);Debug.LogWarning(msg);continue;}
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
                    header+=" previous="+c.reason;
                    string details=FailureDetails(d);
                    AppendReport(textReport,header+"\n"+details);
                    LogRoom(header,details,ReplayReportPath);
                    if(d!=null&&d.Snapshot!=null&&DebugEntries.Count<128)
                        DebugEntries.Add(new DebugEntry{Label=$"replay world={world} stage={stage} room={c.room} {result}",Snapshot=d.Snapshot});
                }
                catch(Exception e){error++;string msg=$"[FailureReplay] world={world} stage={stage} room={c.room} seed={c.seed} result=error {e}";AppendReport(textReport,msg);Debug.LogError(msg);}
            }
        }
        catch(Exception e){string msg="[FailureReplay] Replay interrupted: "+e;AppendReport(textReport,msg);Debug.LogError(msg);}
        finally
        {
            EditorUtility.ClearProgressBar();UnityEngine.Object.DestroyImmediate(go);
            string summary=$"[FailureReplay] processed={processed}/{file.cases.Count} normal={normal} fallback={fallback} error={error} skipped={skipped}";
            AppendReport(textReport,summary);Debug.Log(summary);
            SaveReport(ReplayReportPath,textReport);
        }
    }

    private static string FailureDetails(RoomMaker.GraphDiagnostic d)
    {
        if(d==null)return "no graph diagnostic";
        var s=new StringBuilder();
        for(int i=0;i<d.Attempts.Count;i++)
        {
            var r=d.Attempts[i];
            s.Append($"attempt={i+1} v10={r.RegionAttempt} v10Room={r.RegionSuccess} regionLayouts={r.RegionLayouts} regionCoarse={r.RegionCoarsePassed} regionJunctions={r.RegionJunctions} regionSweeps={r.RegionSweeps} regionMoves={r.RegionMoves} regionScores={r.RegionScores} regionPhysical={r.RegionPhysicalPlatforms} regionConnectorProbes={r.RegionConnectorProbes} regionConnectionFailures={r.RegionConnectionFailures} v9={r.RouteSpaceAttempt} v9Room={r.RouteSpaceSuccess} sharedHub={r.SharedHubAttempt} sharedRoom={r.SharedHubSuccess} sharedMembers={r.SharedHubMembers} sharedDifficulty={r.SharedHubDifficultySpent} v9Layouts={r.RouteSpaceLayouts} v9Sweeps={r.RouteSpaceSweeps} v9Moves={r.RouteSpaceMoves} v9Scores={r.RouteSpaceScores} v9Repairs={r.RouteSpaceRepairs} v9Previews={r.RouteSpacePreviews} v9Links={r.RouteSpacePassed}/{r.RouteSpaceLinks} v9Cost={r.RouteSpaceInitialCost:F2}->{r.RouteSpaceBestCost:F2} v9PreviewMs={r.RouteSpacePreviewTicks*1000.0/Stopwatch.Frequency:F2} recovered={r.Recovered} rollback={r.RouteRollbacks} reopened={r.ReopenedJobs} recoveryChecks={r.RecoveryChecks} ownerRollbacks={r.OwnerGuidedRollbacks} ownerChecks={r.OwnerRecoveryChecks} ownerRecovered={r.OwnerRecovered} ownerTracked={r.OwnerTrackedRejects} ownerVotes={r.OwnerVotes} flexStage={r.FlexibleStage} flexRoom={r.FlexibleRoomSuccess} flexConflicts={r.FlexibleConflictCandidates} flexSearches={r.FlexibleArcSearches} flexHits={r.FlexibleAlternativeHits} flexAccepted={r.FlexibleAcceptedCandidates} flexReplacements={r.FlexibleArcReplacements} flexRestores={r.FlexibleArcRestores} flexLimits={r.FlexibleLimitRejects} splitStage={r.SplitStage} splitRoom={r.SplitRoomSuccess} splitNode={r.SplitNode} splitDegree={r.SplitDegree} splitWingRoutes={r.SplitWingRoutes} splitLayouts={r.SplitLayouts} splitShape={r.SplitShape} splitForwardProbes={r.SplitForwardProbes} splitLinkChecks={r.SplitLinkChecks} splitRelaxations={r.SplitRelaxations} splitPreviewLayouts={r.SplitPreviewLayouts} splitPreviewLinks={r.SplitPreviewPassed}/{r.SplitPreviewLinks} splitPreviewMs={r.SplitPreviewTicks*1000.0/Stopwatch.Frequency:F2} entrancePreview={r.EntrancePreviewPassed}/{r.EntrancePreviewLinks} entranceSeeds={r.EntranceSeeds} entranceRoutes={r.EntranceSuccesses}/{r.EntranceRoutes} entranceRollbacks={r.EntranceRollbacks} entranceChecks={r.EntranceChecks} entranceBorrow={r.EntranceBorrowChecks} entranceArcs={r.EntranceArcHits}/{r.EntranceArcRejects} entrancePreviewMs={r.EntrancePreviewTicks*1000.0/Stopwatch.Frequency:F2} anchorMs={r.AnchorTicks*1000.0/Stopwatch.Frequency:F2} commitMs={r.ValidationTicks*1000.0/Stopwatch.Frequency:F2} checks={r.AttemptChecks}/{r.AttemptBudget} failure={r.AttemptFailure??"none"} spaceStage={r.AnchorSpaceStage} spaceRoom={r.AnchorSpaceRoomSuccess} spaceEvaluations={r.AnchorSpaceEvaluations} spaceProbes={r.AnchorSpaceProbes} spaceMoves={r.AnchorSpaceMoves} spaceAssigned={r.AnchorSpaceBeforeAssigned}->{r.AnchorSpaceAfterAssigned}/{r.AnchorSpaceDemands} spaceScore={r.AnchorSpaceBeforeScore:F3}->{r.AnchorSpaceAfterScore:F3} ").Append(r.Summary()).Append('\n');
            foreach(var entry in r.JobFailures)s.Append("  ").Append(entry).Append('\n');
        }
        return s.ToString();
    }

    internal static RoomMaker FindSource()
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

    private static void Run(int requested,bool v83Baseline=false,bool noSharedHub=false)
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
        string reportPath=v83Baseline?BaselineReportPath:PlacementReportPath;
        var textReport=new StringBuilder();
        var roomRecords=new StringBuilder();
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
            if(v83Baseline){maker.GraphNodeSplitRecovery=false;maker.GraphJointEntranceRecovery=false;maker.GraphRouteSpacePlanning=false;}
            if(noSharedHub)maker.GraphSharedHubPlanning=false;
            // No renderer references should be used by the shared data path.
            maker.tilemap = null; maker.tileset = null; maker.doorPrefab = null;
            string settings=$"[RoomPlacementChecks] requested={requested}, seed sequence=0.., carving={maker.CarvingStrength}, extras={maker.UseGraphSupplementaryTerrain}, attempts={maker.GraphPlacementAttempts}, checks={maker.GraphPlacementChecks}, version={RoomMaker.GraphPlacementVersion} v10={maker.GraphRegionPlanning} v9={maker.GraphRouteSpacePlanning} sharedHub={maker.GraphSharedHubPlanning} sharedMax={maker.GraphSharedHubMaxNeighbours} legacyJoint={maker.GraphRouteSpaceLegacyJointFallback}, anchor iterations={maker.GraphAnchorRelaxIterations}, reservations={maker.GraphReserveJumpSpaces}, penalty={maker.GraphReservationPenalty}, snapshots={maker.GraphCaptureDebugSnapshot}, optimized collision={maker.GraphOptimizeCollision}, optimization revision={RoomMaker.GraphCollisionOptimizationRevision}, motion templates={maker.GraphOptimizeJumpMotion}, result cache={maker.GraphCacheJumpResults}, supplementary slicing={maker.GraphSliceSupplementary}, slice size={maker.GraphSliceCellSize}, route recovery={maker.GraphRouteRecovery}, recovery passes={maker.GraphRouteRecoveryPasses}, recovery checks/pass={maker.GraphRouteRecoveryChecks}, v8.3 baseline={v83Baseline}, protected owner recovery={maker.GraphProtectedOwnerRecovery}, owner passes={maker.GraphProtectedOwnerPasses}, owner checks/pass={maker.GraphProtectedOwnerChecks}, flex={maker.GraphFlexibleRecovery}, flex attempts={maker.GraphFlexibleAttempts}, flex search limit={maker.GraphFlexibleArcSearchLimit}, flex alternatives={maker.GraphFlexibleAlternatives}, prefer high={maker.GraphPreferHighArcs}, anchor space recovery={maker.GraphAnchorSpaceRecovery}, anchor space attempts={maker.GraphAnchorSpaceAttempts}, anchor space passes={maker.GraphAnchorSpacePasses}, split recovery={maker.GraphNodeSplitRecovery}, split degree={maker.GraphNodeSplitMinDegree}, split attempts={maker.GraphNodeSplitAttempts}, deck width={maker.GraphConnectiveBridgeWidth}, split early={maker.GraphSplitEarly}, split checks={maker.GraphSplitPlacementChecks}, split recovery passes={maker.GraphSplitRecoveryPasses}, split recovery checks={maker.GraphSplitRecoveryChecks}, joint entrance recovery={maker.GraphJointEntranceRecovery}, joint initial attempts={maker.GraphJointEntrancesOnInitialAttempts}";
            AppendReport(textReport,settings);Debug.Log(settings);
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
                    string roomDetails=FailureDetails(diagnostic);
                    string roomHeader=$"[RoomPlacementChecks] world={world} stage={stage} room={node.roomId} seed={node.roomSeed} topology={topology} doors={node.connections.Count} result={(result==0?"normal":result==1?"fallback":"error")} generation={elapsed*1000.0/Stopwatch.Frequency:F2}ms reason={reason??"none"}";
                    AppendReport(roomRecords,roomHeader+"\n"+roomDetails);
                    if (result != 0)
                    {
                        reason = reason ?? "unknown failure";
                        failureFile.cases.Add(new FailureCase{world=world,stage=stage,room=node.roomId,seed=node.roomSeed,
                            topology=topology,reason=reason,details=roomDetails});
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
            string msg="[RoomPlacementChecks] Run interrupted: "+e;
            AppendReport(textReport,msg);Debug.LogError(msg);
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
                string path=v83Baseline?V83FailurePath:FailurePath;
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
        AppendReport(textReport,report.ToString());Debug.Log(report.ToString());
        var detail=new StringBuilder("[RoomPlacementChecks] Reservation diagnostics (all attempts; position-prunes and sampled rejects have different units)");
        foreach(var pair in reservations)detail.Append("\n  ").Append(pair.Key).Append(": ").Append(pair.Value.Summary());
        AppendReport(textReport,detail.ToString());Debug.Log(detail.ToString());
        var timing=new StringBuilder("[RoomPlacementChecks] Phase timing (per room, all attempts)");
        foreach(var pair in perf)timing.Append("\n  ").Append(pair.Key).Append(": ").Append(pair.Value.Summary());
        AppendReport(textReport,timing.ToString());Debug.Log(timing.ToString());
        var complexityTiming=new StringBuilder("[RoomPlacementChecks] Topology x doors timing");
        foreach(var pair in complexityPerf)
        {
            complexityTiming.Append("\n  ").Append(pair.Key).Append(": ").Append(pair.Value.Summary());
            if(complexityTiming.Length>8000){AppendReport(textReport,complexityTiming.ToString());Debug.Log(complexityTiming.ToString());complexityTiming.Clear();complexityTiming.Append("[RoomPlacementChecks] Topology x doors timing (continued)");}
        }
        if(complexityTiming.Length>0){AppendReport(textReport,complexityTiming.ToString());Debug.Log(complexityTiming.ToString());}
        AppendReport(textReport,"[RoomPlacementChecks] Failure seeds\n"+string.Join("\n",failures));
        foreach(var c in failureFile.cases)
            LogRoom($"[RoomPlacementChecks] Failure analysis world={c.world} stage={c.stage} room={c.room} seed={c.seed} topology={c.topology} reason={c.reason}",c.details,reportPath);
        textReport.AppendLine("[RoomPlacementChecks] All room records (all attempts in chronological order)");
        textReport.Append(roomRecords);
        SaveReport(reportPath,textReport);
    }
}

 
// Uses saved search-space coordinates, not the live fallback tilemap.
public sealed class RoomReservationDebugWindow : EditorWindow
{
    int selected;
    bool ring=true,chord=true,other=true,jumps=true,ports=true,rejected=true,platforms=true;
    bool registered;
    [MenuItem("PatchNote/Diagnostics/Legacy/Inspect room reservation snapshots")]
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

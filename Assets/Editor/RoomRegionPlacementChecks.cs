using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEngine;
using Debug=UnityEngine.Debug;

public static class RoomRegionPlacementChecks
{
    const string Report="Library/PatchNote.V11PlacementReport.txt";
    const string ReplayReport="Library/PatchNote.V11ReplayReport.txt";
    const string Failures="Library/PatchNote.V11PlacementFailures.json";
    [Serializable] sealed class Case { public int world,stage,room,seed; }
    [Serializable] sealed class Cases { public List<Case> items=new List<Case>(); }
    [MenuItem("PatchNote/Diagnostics/Run room placement checks (100)")]
    public static void Run100()=>Run(100,null);
    [MenuItem("PatchNote/Diagnostics/Run room placement checks (1000)")]
    public static void Run1000()=>Run(1000,null);
    [MenuItem("PatchNote/Diagnostics/Open latest placement report")]
    public static void Open()=>OpenFile(Report);
    [MenuItem("PatchNote/Diagnostics/Open latest replay report")]
    public static void OpenReplay()=>OpenFile(ReplayReport);
    [MenuItem("PatchNote/Diagnostics/Replay latest failed rooms")]
    public static void Replay()
    {
        if(!File.Exists(Failures)){Debug.LogWarning("No completed v11 failure report.");return;}
        var cases=JsonUtility.FromJson<Cases>(File.ReadAllText(Failures));
        if(cases==null||cases.items.Count==0){Debug.Log("No v11 failures to replay.");return;}
        Run(cases.items.Count,cases.items);
    }
    static void OpenFile(string path)
    {
        if(File.Exists(path))EditorUtility.RevealInFinder(Path.GetFullPath(path));
        else Debug.LogWarning("No report: "+path);
    }
    static void Count(SortedDictionary<string,int> d,string key)
    {d.TryGetValue(key,out int n);d[key]=n+1;}
    static string Timing(List<double> times)
    {
        if(times.Count==0)return "n/a";
        times.Sort();double sum=0;foreach(double t in times)sum+=t;
        return $"mean={sum/times.Count:F2}ms median={times[(times.Count-1)/2]:F2}ms P95={times[(int)Math.Ceiling(times.Count*.95)-1]:F2}ms P99={times[(int)Math.Ceiling(times.Count*.99)-1]:F2}ms max={times[times.Count-1]:F2}ms";
    }
    static void Run(int requested,List<Case> replay)
    {
        if(EditorApplication.isPlayingOrWillChangePlaymode){Debug.LogError("Run in Edit Mode.");return;}
        var source=RoomPlacementChecks.FindSource();
        if(source==null||source.mapTree==null||source.mapManager==null)
        {Debug.LogError("Open the gameplay scene and select its configured RoomMaker.");return;}
        if(source.mapManager.playerPrefab==null||source.mapManager.enemySpawner==null)
            Debug.LogWarning("Missing player prefab or enemy spawner; benchmark may differ from gameplay.");
        var go=new GameObject("Temporary v11 placement diagnostics");
        go.hideFlags=HideFlags.HideAndDontSave;go.SetActive(false);
        var records=new StringBuilder();var failures=new Cases();
        var stages=new SortedDictionary<string,int>();var groups=new SortedDictionary<string,int>();
        var phaseTimes=new SortedDictionary<string,List<double>>();
        var times=new List<double>();var successTimes=new List<double>();
        int total=0,success=0,errors=0,skipped=0,terrainBuilt=0,networkBuilt=0,airspacePassed=0;
        long platforms=0,shared=0,transitions=0,internalExtra=0,area=0,overlap=0,links=0;
        double gaps=0,utilization=0,minGap=double.PositiveInfinity;
        long utilizationCount=0;bool cancelled=false,interrupted=false;
        var randomState=UnityEngine.Random.state;
        try
        {
            var map=go.AddComponent<MapTree>();EditorUtility.CopySerialized(source.mapTree,map);
            var maker=go.AddComponent<RoomMaker>();EditorUtility.CopySerialized(source,maker);
            maker.mapTree=map;maker.mapManager=source.mapManager;maker.LogRoomGeneration=false;
            maker.tilemap=null;maker.tileset=null;maker.doorPrefab=null;
            records.AppendLine("v11.11.3.1 route skeleton benchmark; no density, encounters, fallback, rendering or save/restore.");
            records.AppendLine("World sequence 0.., stage 1+world%3, non-boss rooms; same source settings as legacy.");
            void Check(MapTree.Node node,int world,int stage)
            {
                if(EditorUtility.DisplayCancelableProgressBar("v11 placement diagnostics",
                    $"{total}/{requested} | world {world} stage {stage} room {node.roomId}",total/(float)requested))
                {cancelled=true;return;}
                var watch=Stopwatch.StartNew();
                RoomMaker.RegionDiagnosticResult r=null;string error=null;
                try{r=maker.GenerateRegionRoomForDiagnostics(node);}
                catch(Exception e){error=e.ToString();errors++;}
                watch.Stop();double ms=watch.Elapsed.TotalMilliseconds;times.Add(ms);total++;
                bool ok=r!=null&&r.Success;
                string phase=error!=null?"exception":r==null?"unknown":r.Stage;
                string topology=r?.Graph==null?"unknown":r.Graph.Topology.ToString();
                Count(groups,topology+" / doors "+node.connections.Count+" / "+(ok?"success":"failure"));
                if(r!=null)
                {
                    foreach(var p in r.PhaseMs)
                    {
                        if(!phaseTimes.TryGetValue(p.Key,out var list))phaseTimes[p.Key]=list=new List<double>();
                        list.Add(p.Value);
                    }
                    if(r.Hierarchy!=null&&r.Hierarchy.PhysicalNodes.Count>0)terrainBuilt++;
                    if(r.PhaseMs.ContainsKey("11.10 airspace"))networkBuilt++;
                    if(r.PhaseMs.ContainsKey("invariants"))airspacePassed++;
                }
                if(ok)
                {
                    success++;successTimes.Add(ms);
                    var h=r.Hierarchy;var t=r.Terrain;
                    platforms+=t.Count;overlap+=h.UnrelatedOverlapArea;
                    int x0=int.MaxValue,y0=int.MaxValue,x1=int.MinValue,y1=int.MinValue;
                    foreach(var p in t)
                    {x0=Mathf.Min(x0,p.Bounds.xMin);y0=Mathf.Min(y0,p.Bounds.yMin);x1=Mathf.Max(x1,p.Bounds.xMax);y1=Mathf.Max(y1,p.Bounds.yMax);}
                    area+=(long)(x1-x0)*(y1-y0);
                    foreach(var n in h.PhysicalNodes)
                    {if(n.RegionIds.Count>1)shared++;if(n.TransitionConnectionId>=0)transitions++;}
                    internalExtra+=Math.Max(0,t.Count-h.Regions.Count);
                    foreach(var l in h.Links)
                    {
                        var a=t[l.A];var b=t[l.B];
                        double dx=Math.Max(0,Math.Max(a.Bounds.xMin-b.Bounds.xMax,b.Bounds.xMin-a.Bounds.xMax));
                        int dy=b.position.y-a.position.y;double gap=Math.Sqrt(dx*dx+(double)dy*dy);
                        gaps+=gap;minGap=Math.Min(minGap,gap);links++;
                        if(Math.Abs(dy)<=r.SafeRise)
                        {
                            float reach=Math.Min(r.SafeReach[dy+r.SafeRise],r.SafeReach[-dy+r.SafeRise]);
                            if(reach>0){utilization+=(dx+1)/reach;utilizationCount++;}
                        }
                    }
                }
                else
                {
                    Count(stages,phase??"unknown");
                    failures.items.Add(new Case{world=world,stage=stage,room=node.roomId,seed=node.roomSeed});
                }
                records.AppendLine($"world={world} stage={stage} room={node.roomId} seed={node.roomSeed} topology={topology} doors={node.connections.Count} result={(ok?"success":"failure")} phase={phase} ms={ms:F2} platforms={r?.Terrain.Count??0} reason={error??r?.Failure??"none"}");
            }
            if(replay==null)
            {
                for(int world=0;total<requested&&!cancelled;world++)
                {
                    int stage=1+world%3;map.GenerateMap(map.CaptureGenerationContext(world,stage));
                    foreach(var node in map.GetRooms())
                    {
                        if(total>=requested||cancelled)break;
                        if(node.type!=MapTree.NodeType.boss)Check(node,world,stage);
                    }
                }
            }
            else foreach(var c in replay)
            {
                if(cancelled)break;
                map.GenerateMap(map.CaptureGenerationContext(c.world,c.stage));
                var node=map.GetRooms().Find(n=>n.roomId==c.room&&n.roomSeed==c.seed);
                if(node==null||node.type==MapTree.NodeType.boss)
                {skipped++;records.AppendLine($"replay seed mismatch world={c.world} room={c.room} seed={c.seed}");continue;}
                Check(node,c.world,c.stage);
            }
        }
        catch(Exception e){interrupted=true;records.AppendLine(e.ToString());Debug.LogError(e);}
        finally
        {
            UnityEngine.Random.state=randomState;EditorUtility.ClearProgressBar();
            UnityEngine.Object.DestroyImmediate(go);
        }
        var summary=new StringBuilder("[V11PlacementChecks] ");
        summary.AppendLine($"{(cancelled?"Cancelled":interrupted||total+skipped!=requested?"Incomplete":"Completed")} tested={total}/{requested} success={success}/{total} ({100.0*success/Math.Max(1,total):F2}%) exceptions={errors} skipped={skipped}");
        summary.AppendLine($"stage completion: terrain={terrainBuilt} network={networkBuilt} airspace={airspacePassed}");
        summary.AppendLine("all timing: "+Timing(times));summary.AppendLine("success timing: "+Timing(successTimes));
        if(success>0)summary.AppendLine($"successful rooms: mean platforms={platforms/(double)success:F2} shared={shared/(double)success:F2} transition={transitions/(double)success:F2} excess platform count={internalExtra/(double)success:F2} solid bounds area={area/(double)success:F2} unrelated overlap={overlap/(double)success:F2}");
        if(links>0)summary.AppendLine($"successful links: mean surface distance={gaps/links:F2} min={minGap:F2} coarse reach utilization={100*utilization/Math.Max(1,utilizationCount):F2}%");
        foreach(var p in stages)summary.AppendLine($"failure phase {p.Key}: {p.Value}");
        foreach(var p in groups)summary.AppendLine($"{p.Key}: {p.Value}");
        foreach(var p in phaseTimes)summary.AppendLine($"phase {p.Key} n={p.Value.Count}: {Timing(p.Value)}");
        Directory.CreateDirectory("Library");
        File.WriteAllText(replay==null?Report:ReplayReport,summary.ToString()+"\n"+records);
        if(replay==null&&!cancelled&&!interrupted&&total==requested)
            File.WriteAllText(Failures,JsonUtility.ToJson(failures,true));
        Debug.Log(summary.ToString());
    }
}

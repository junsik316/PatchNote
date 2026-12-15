using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEngine;
using Debug=UnityEngine.Debug;

public static class RoomV12PhysicalChecks
{
    const string Report="Library/PatchNote.V12PhysicalReport.txt";
    const string Geometry="Library/PatchNote.V12PhysicalGeometry.json";
    [Serializable] sealed class Surface { public int id,owner,x,y,width,thickness; public int[] surfaceOffsets,bottomTrim; public bool field; }
    [Serializable] sealed class Edge { public int a,b; }
    [Serializable] sealed class Record
    {
        public int world,stage,room,seed,attempts,checks;
        public string topology,failure;
        public RoomV12Graph graph;
        public int[] budget,mainBudget,fieldBudget;
        public int roomBudget,unallocatedBudget;
        public List<Surface> surfaces=new List<Surface>();
        public List<Edge> links=new List<Edge>();
    }
    [Serializable] sealed class Records { public List<Record> items=new List<Record>(); }
    [MenuItem("PatchNote/Diagnostics/Run v12 physical checks (100)")]
    public static void Run100()=>Run(100,true);
    [MenuItem("PatchNote/Diagnostics/Run v12 physical checks (1000)")]
    public static void Run1000()=>Run(1000,true);
    [MenuItem("PatchNote/Diagnostics/Run v12 backbone checks (1000)")]
    public static void Backbone()=>Run(1000,false);
    [MenuItem("PatchNote/Diagnostics/Open v12 physical report")]
    public static void Open(){if(File.Exists(Report))EditorUtility.RevealInFinder(Path.GetFullPath(Report));}
    [MenuItem("PatchNote/Diagnostics/Run v13 region checks (100)")]
    public static void RunV13()=>Run(100,false,true);
    [MenuItem("PatchNote/Diagnostics/Run v13 region checks (1000)")]
    public static void RunV13Full()=>Run(1000,false,true);
    static void Run(int requested,bool fields,bool regionFirst=false)
    {
        if(EditorApplication.isPlayingOrWillChangePlaymode){Debug.LogError("Run in Edit Mode.");return;}
        var source=RoomPlacementChecks.FindSource();
        if(source==null||source.mapTree==null||source.mapManager==null)
        {Debug.LogError("Open gameplay scene with configured RoomMaker.");return;}
        var go=new GameObject("Temporary v12 diagnostics");
        go.hideFlags=HideFlags.HideAndDontSave;go.SetActive(false);
        var state=UnityEngine.Random.state;
        var lines=new StringBuilder();var records=new Records();
        var groups=new SortedDictionary<string,int>();var times=new List<double>();
        int total=0,success=0,errors=0,main=0,extra=0;bool cancel=false;
        try
        {
            var map=go.AddComponent<MapTree>();EditorUtility.CopySerialized(source.mapTree,map);
            var maker=go.AddComponent<RoomMaker>();EditorUtility.CopySerialized(source,maker);
            maker.mapTree=map;maker.mapManager=source.mapManager;maker.LogRoomGeneration=false;
            maker.tilemap=null;maker.tileset=null;maker.doorPrefab=null;
            for(int world=0;total<requested&&!cancel;world++)
            {
                int stage=1+world%3;map.GenerateMap(map.CaptureGenerationContext(world,stage));
                foreach(var node in map.GetRooms())
                {
                    if(total>=requested)break;
                    if(node.type==MapTree.NodeType.boss)continue;
                    if(EditorUtility.DisplayCancelableProgressBar("v12 physical preview",
                        total+"/"+requested,total/(float)requested)){cancel=true;break;}
                    var watch=Stopwatch.StartNew();RoomMaker.V12PhysicalResult r=null;string error=null;
                    try{r=maker.GenerateV12PhysicalForDiagnostics(node,fields,null,regionFirst);}
                    catch(Exception e){errors++;error=e.ToString();}
                    watch.Stop();times.Add(watch.Elapsed.TotalMilliseconds);total++;
                    bool ok=r!=null&&r.Success;
                    if(ok){success++;main+=r.MainCount;extra+=r.FieldCount;}
                    string topology=r?.Graph.Topology.ToString()??"unknown";
                    string key=topology+" / doors "+node.connections.Count+" / "+(ok?"success":"failure");
                    groups.TryGetValue(key,out int count);groups[key]=count+1;
                    var rec=new Record{world=world,stage=stage,room=node.roomId,seed=node.roomSeed,
                        topology=topology,failure=error??r?.Failure,attempts=r?.Attempts??0,checks=r?.Checks??0};
                    if(r!=null)
                    {
                        rec.graph=r.Graph;rec.budget=r.Budget;rec.mainBudget=r.MainBudget;rec.fieldBudget=r.FieldBudget;
                        rec.roomBudget=r.RoomBudget;rec.unallocatedBudget=r.UnallocatedBudget;
                        for(int i=0;i<r.Terrain.Count;i++)
                        {
                            var p=r.Terrain[i];rec.surfaces.Add(new Surface{id=i,owner=r.Owners[i],
                                x=p.position.x,y=p.position.y,width=p.width,thickness=p.thickness,
                                surfaceOffsets=p.surfaceOffsets,bottomTrim=p.bottomTrim,field=r.Field[i]});
                        }
                        foreach(var l in r.Hierarchy.Links)rec.links.Add(new Edge{a=l.A,b=l.B});
                    }
                    records.items.Add(rec);
                    lines.AppendLine($"world={world} stage={stage} room={node.roomId} seed={node.roomSeed} topology={topology} doors={node.connections.Count} success={ok} ms={watch.Elapsed.TotalMilliseconds:F2} attempts={rec.attempts} checks={rec.checks} main={r?.MainCount??0} field={r?.FieldCount??0} reason={rec.failure??"none"}");
                }
            }
        }
        finally
        {
            UnityEngine.Random.state=state;EditorUtility.ClearProgressBar();UnityEngine.Object.DestroyImmediate(go);
        }
        times.Sort();double sum=0;foreach(double t in times)sum+=t;
        var summary=new StringBuilder($"[{(regionFirst?"V13RegionChecks":"V12PhysicalChecks")}] tested={total}/{requested} success={success}/{total} ({100.0*success/Math.Max(1,total):F2}%) exceptions={errors} fields={fields} cancelled={cancel}\n");
        if(total>0)summary.AppendLine($"mean={sum/total:F2}ms P95={times[(int)Math.Ceiling(total*.95)-1]:F2}ms max={times[total-1]:F2}ms");
        if(success>0)summary.AppendLine($"successful mean main={main/(double)success:F2} field={extra/(double)success:F2}");
        foreach(var p in groups)summary.AppendLine(p.Key+": "+p.Value);
        Directory.CreateDirectory("Library");
        File.WriteAllText(regionFirst?"Library/PatchNote.V13RegionReport.txt":Report,summary.ToString()+"\n"+lines);
        File.WriteAllText(regionFirst?"Library/PatchNote.V13RegionGeometry.json":Geometry,JsonUtility.ToJson(records,true));
        Debug.Log(summary.ToString());
    }
}

using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

// Uses the same diagnostic policies as the V13.8 route batch.
public sealed class RoomV13TerrainPreview : EditorWindow
{
    [SerializeField] V13TerrainPolicy tuning=new V13TerrainPolicy();
    RoomMaker source;
    Vector2 scroll;
    RoomTopologyType topology;
    int roomIndex,routeIndex,seam;
    RoomV13TerrainRoute shown;
    string message="";
    bool showFlights;

    void OnEnable() => SceneView.duringSceneGui+=DrawFlights;
    void OnDisable() => SceneView.duringSceneGui-=DrawFlights;

    void DrawFlights(SceneView view)
    {
        if(!showFlights || shown==null || source==null || source.mapManager==null ||
           !source.mapManager.IsV12PreviewActive || source.mapManager.V12PreviewResult!=null) return;
        var old=Handles.color;
        void Draw(V13Flight flight,Vector3 origin,Color color)
        {
            if(flight==null) return;
            Handles.color=color;
            foreach(var b in flight.Sweep)
            {
                var center=origin+new Vector3((float)((b.Left+b.Right)/2),(float)((b.Bottom+b.Top)/2),0);
                Handles.DrawWireCube(center,new Vector3((float)(b.Right-b.Left),(float)(b.Top-b.Bottom),0));
            }
        }
        foreach(var a in shown.Areas)
        {
            var origin=source.V13PreviewOrigin+new Vector3(a.X,a.YQ*.25f,0);
            foreach(var link in a.Area.Links)
            {
                Draw(link.Forward,origin,Color.cyan);
                Draw(link.Reverse,origin,Color.yellow);
            }
        }
        foreach(var c in shown.Crossings)
        {
            Draw(c.Forward,source.V13PreviewOrigin,Color.cyan);
            Draw(c.Reverse,source.V13PreviewOrigin,Color.yellow);
        }
        Handles.color=old;
    }

    [MenuItem("PatchNote/Diagnostics/V13.9 terrain preview")]
    static void Open() => GetWindow<RoomV13TerrainPreview>("V13.9 Terrain");

    void OnGUI()
    {
        if(!EditorApplication.isPlaying)
        {
            EditorGUILayout.HelpBox("Enter Play Mode to test a room path. Saved rooms are unchanged.",MessageType.Info);
            if(GUILayout.Button("Start Play Mode")) EditorApplication.isPlaying=true;
            return;
        }
        if(source==null) source=RoomPlacementChecks.FindSource();
        source=(RoomMaker)EditorGUILayout.ObjectField("Room maker",source,typeof(RoomMaker),true);
        var manager=source!=null ? source.mapManager : null;
        if(manager==null || manager.mapTree==null) return;
        if(manager.IsV12PreviewActive && GUILayout.Button("Restore original room"))
        {
            manager.ExitV12Preview();
            shown=null; message="";
            return;
        }
        scroll=EditorGUILayout.BeginScrollView(scroll);
        try
        {
            var rooms=manager.mapTree.GetRooms().FindAll(n=>n.type!=MapTree.NodeType.boss);
            if(rooms.Count==0) return;
            roomIndex=EditorGUILayout.Popup("Source room",Mathf.Clamp(roomIndex,0,rooms.Count-1),
                rooms.ConvertAll(n=>$"{n.roomId}  {n.type}  {n.connections.Count} doors").ToArray());
            var node=rooms[roomIndex];
            topology=(RoomTopologyType)EditorGUILayout.EnumPopup("Topology",topology);
            if(!RoomV12GraphGenerator.Supports(topology,node.connections.Count))
            {
                EditorGUILayout.HelpBox("Unsupported door count for this topology.",MessageType.Info);
                return;
            }
            var plan=RoomV13TerrainChecks.Compose(topology,node.connections.Count,node.roomSeed,
                node.type,node==manager.mapTree.GetStartNode());
            if(plan.Plan.Status!=RoomV13PlanStatus.Success)
            {
                EditorGUILayout.LabelField("Planner",plan.Plan.Status.ToString());
                return;
            }
            var routes=plan.Graph.Routes;
            routeIndex=EditorGUILayout.Popup("Physical path",Mathf.Clamp(routeIndex,0,routes.Count-1),
                routes.ConvertAll(r=>$"{r.Id}  {r.Kind}   {r.NodeIds.Count} nodes").ToArray());
            var route=routes[routeIndex];
            if(route.Closed)
                seam=EditorGUILayout.IntSlider("Open cycle at",seam,0,route.NodeIds.Count-1);
            List<int> ids=RoomV13TerrainChecks.Path(route,route.Closed ? seam : 0);
            EditorGUILayout.HelpBox("One route per preview. A cycle is opened at the selected node. Green ports, orange bridges. No enemies or live doors.",MessageType.Info);
            showFlights=EditorGUILayout.Toggle("Scene flight envelopes",showFlights);
            if(GUI.changed) SceneView.RepaintAll();
            using var fields=new SerializedObject(this);
            fields.Update();
            EditorGUILayout.PropertyField(fields.FindProperty("tuning"),true);
            fields.ApplyModifiedProperties();
            if(GUILayout.Button("Generate and play path"))
            {
                try
                {
                    var path=RoomV13TerrainRoute.Build(plan,ids,source.V13BaseMotion(),tuning);
                    if(manager.ShowV13Preview(node,path,out string failure))
                    {
                        shown=path;
                        message=$"Seed {node.roomSeed}   {topology}   {route.Kind} {route.Id}";
                    }
                    else message=failure;
                }
                catch(Exception error){message=error.Message;Debug.LogException(error);}
            }
            EditorGUILayout.LabelField(message);
            if(shown==null || !manager.IsV12PreviewActive || manager.V12PreviewResult!=null) return;
            foreach(var placed in shown.Areas)
            {
                var a=placed.Area;
                EditorGUILayout.LabelField($"Node {a.NodeId} · {a.Role} · {a.Ports.Count} ports",EditorStyles.boldLabel);
                EditorGUILayout.LabelField($"M {a.Spent:F2} / {a.Movement:F2}   C {a.Combat:F2}   Remaining {a.Remaining:F2}"+
                    (a.GrowthLimited ? " (limited)" : ""));
                foreach(var link in a.Links)
                    if(link.Cost>0) EditorGUILayout.LabelField($"  {link.From} → {link.To}   {link.Cost:F2}   takeoff {link.Forward.TakeoffAfter:F2}s   second {link.Forward.SecondAt:F2}s");
            }
            foreach(var c in shown.Crossings)
                EditorGUILayout.LabelField($"{c.FromNode} → {c.ToNode}",c.Bridge==null ? $"Jump M {c.Cost:F2}" : "Walk");
        }
        finally{EditorGUILayout.EndScrollView();}
    }
}

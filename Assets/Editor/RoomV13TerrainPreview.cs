using System;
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
    bool showFlights, singlePath;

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

    // Draw the generated solids, including quarter-step ramps, rather than a
    // schematic of the intended graph. Fit each axis to the inspector space.
    void Overview()
    {
        var bounds=new Bounds(source.V13PreviewOrigin,Vector3.zero);
        foreach(var box in shown.Solids)
        {
            bounds.Encapsulate(source.V13PreviewOrigin+new Vector3((float)box.Left,(float)box.Bottom,0));
            bounds.Encapsulate(source.V13PreviewOrigin+new Vector3((float)box.Right,(float)box.Top,0));
        }
        EditorGUILayout.LabelField($"Placed {shown.Areas.Count} nodes · {shown.Crossings.Count} edges · entry in green");
        Rect canvas=GUILayoutUtility.GetRect(1,150,GUILayout.ExpandWidth(true));
        if(Event.current.type==EventType.Repaint)
        {
            EditorGUI.DrawRect(canvas,new Color(.09f,.11f,.15f));
            var min=bounds.min-source.V13PreviewOrigin;
            float sx=(canvas.width-8)/bounds.size.x,sy=(canvas.height-12)/bounds.size.y;
            float X(double x)=>canvas.x+4+((float)x-min.x)*sx;
            float Y(double y)=>canvas.yMax-6-((float)y-min.y)*sy;
            foreach(var box in shown.Solids)
                EditorGUI.DrawRect(new Rect(X(box.Left),Y(box.Top),
                    Mathf.Max(1,(float)(box.Right-box.Left)*sx),Mathf.Max(1,(float)(box.Top-box.Bottom)*sy)),Color.cyan);
            for(int i=0;i<shown.Areas.Count;i++)
            {
                var a=shown.Areas[i];
                var pad=a.World(a.Area.Platforms[0].Pad(0));
                EditorGUI.DrawRect(new Rect(X((pad.Left+pad.Right)/2)-2,Y(pad.Top)-5,5,5),
                    i==shown.EntryIndex ? Color.green : Color.yellow);
            }
        }
        if(GUILayout.Button("Frame terrain in Scene View") && SceneView.lastActiveSceneView!=null)
            SceneView.lastActiveSceneView.Frame(bounds,true);
    }

    void OnGUI()
    {
        if(!EditorApplication.isPlaying)
        {
            EditorGUILayout.HelpBox("Enter Play Mode to test a room. Saved rooms are unchanged.",MessageType.Info);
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
            singlePath=EditorGUILayout.Toggle("Inspect single path",singlePath);
            var routes=plan.Graph.Routes;
            RoomV12Route route=null;
            if(singlePath)
            {
                routeIndex=EditorGUILayout.Popup("Physical path",Mathf.Clamp(routeIndex,0,routes.Count-1),
                    routes.ConvertAll(r=>$"{r.Id}  {r.Kind}   {r.NodeIds.Count} nodes").ToArray());
                route=routes[routeIndex];
                if(route.Closed)
                    seam=EditorGUILayout.IntSlider("Open cycle at",seam,0,route.NodeIds.Count-1);
            }
            EditorGUILayout.HelpBox((singlePath ? "Isolated path. " :
                $"Whole room · {routes.Count} routes · {plan.Graph.Nodes.Count} nodes · {plan.Graph.Edges.Count} edges. ")+
                "Green ports, orange bridges. No enemies or live doors.",MessageType.Info);
            showFlights=EditorGUILayout.Toggle("Scene flight envelopes",showFlights);
            if(GUI.changed) SceneView.RepaintAll();
            using var fields=new SerializedObject(this);
            fields.Update();
            EditorGUILayout.PropertyField(fields.FindProperty("tuning"),true);
            fields.ApplyModifiedProperties();
            if(GUILayout.Button(singlePath ? "Generate and play path" : "Generate and play room"))
            {
                try
                {
                    var body=source.V13BaseMotion();
                    var path=singlePath
                        ? RoomV13TerrainRoute.Build(plan,RoomV13TerrainChecks.Path(route,route.Closed ? seam : 0),body,tuning)
                        : RoomV13TerrainRoom.Build(plan,body,tuning);
                    if(manager.ShowV13Preview(node,path,out string failure))
                    {
                        shown=path;
                        string selection=singlePath ? $"{route.Kind} {route.Id}" : "Whole room";
                        message=$"Seed {node.roomSeed}   {topology}   {selection}";
                        SceneView.RepaintAll();
                    }
                    else message=failure;
                }
                catch(Exception error){message=error.Message;Debug.LogException(error);}
            }
            EditorGUILayout.LabelField(message);
            if(shown==null || !manager.IsV12PreviewActive || manager.V12PreviewResult!=null) return;
            Overview();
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

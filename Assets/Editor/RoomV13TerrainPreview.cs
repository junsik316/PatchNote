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
    double singleApex;
    bool showGrid=true,showFlights, singlePath,showAreas=true;

    Bounds AreaBounds(V13PlacedArea area)
    {
        var b=area.Footprint();
        return new Bounds(source.V13PreviewOrigin+new Vector3((float)((b.Left+b.Right)*.5),
            (float)((b.Bottom+b.Top)*.5),0),new Vector3((float)(b.Right-b.Left),(float)(b.Top-b.Bottom),0));
    }

    void OnEnable() => SceneView.duringSceneGui+=DrawFlights;
    void OnDisable() => SceneView.duringSceneGui-=DrawFlights;

    void DrawFlights(SceneView view)
    {
        if(shown==null || source==null || source.mapManager==null ||
           !source.mapManager.IsV12PreviewActive || source.mapManager.V12PreviewResult!=null) return;
        var old=Handles.color;
        if(showGrid && shown.Grid!=null)
        {
            var grid=shown.Grid;
            for(int row=0;row<grid.Rows;row++)
            for(int col=0;col<grid.Columns;col++)
            {
                var pos=source.V13PreviewOrigin+new Vector3((float)(grid.Left+(col+.5)*grid.Pitch),
                    (float)(grid.Bottom+(row+.5)*grid.RowHeight),0);
                int count=grid.Count(col,row);
                Handles.color=count==0 ? new Color(.6f,.7f,.8f,.3f) : new Color(.25f,.85f,1,.7f);
                Handles.DrawWireCube(pos,new Vector3(grid.Pitch,(float)grid.RowHeight,0));
                if(count>0) Handles.Label(pos,count.ToString(),EditorStyles.helpBox);
            }
            Handles.color=old;
        }
        if(showAreas)
        {
            foreach(var area in shown.Areas)
            {
                var bounds=AreaBounds(area);
                Handles.color=RoomMaker.V13AreaColor(area);
                if(!area.Terminal) Handles.DrawWireCube(bounds.center,bounds.size);
                Handles.color=Color.green;
                foreach(var port in area.Area.Ports)
                {
                    var b=area.World(port.Surface);
                    var center=source.V13PreviewOrigin+new Vector3((float)((b.Left+b.Right)*.5),(float)b.Top,0);
                    Handles.DrawWireCube(center,new Vector3((float)(b.Right-b.Left),.12f,0));
                }
                Handles.Label(new Vector3(bounds.min.x,bounds.max.y+.5f,bounds.center.z),area.Label,
                    EditorStyles.helpBox);
            }
            Handles.color=old;
        }
        if(!showFlights) return;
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
        foreach(var shelf in shown.Field)
        {
            Draw(shelf.Forward,source.V13PreviewOrigin,Color.magenta);
            Draw(shelf.Reverse,source.V13PreviewOrigin,Color.yellow);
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
        var bounds=AreaBounds(shown.Areas[0]);
        foreach(var box in shown.Solids)
        {
            bounds.Encapsulate(source.V13PreviewOrigin+new Vector3((float)box.Left,(float)box.Bottom,0));
            bounds.Encapsulate(source.V13PreviewOrigin+new Vector3((float)box.Right,(float)box.Top,0));
        }
        EditorGUILayout.LabelField($"Placed {shown.Areas.Count} nodes · {shown.Crossings.Count} edges · {shown.Field.Count} extra platforms (purple)");
        Rect canvas=GUILayoutUtility.GetRect(1,150,GUILayout.ExpandWidth(true));
        if(Event.current.type==EventType.Repaint)
        {
            EditorGUI.DrawRect(canvas,new Color(.09f,.11f,.15f));
            var min=bounds.min-source.V13PreviewOrigin;
            float sx=(canvas.width-8)/bounds.size.x,sy=(canvas.height-12)/bounds.size.y;
            float X(double x)=>canvas.x+4+((float)x-min.x)*sx;
            float Y(double y)=>canvas.yMax-6-((float)y-min.y)*sy;
            void Block(V13Box box,Color color) =>
                EditorGUI.DrawRect(new Rect(X(box.Left),Y(box.Top),
                    Mathf.Max(1,(float)(box.Right-box.Left)*sx),Mathf.Max(1,(float)(box.Top-box.Bottom)*sy)),color);
            foreach(var shelf in shown.Field) Block(shelf.Platform.Pad(0),new Color(.75f,.54f,.94f));
            foreach(var c in shown.Crossings)
                if(c.Bridge!=null) Block(c.Bridge.Pad(0),new Color(.82f,.57f,.26f));
            foreach(var a in shown.Areas)
                foreach(var box in a.Area.Solids) Block(a.World(box),RoomMaker.V13AreaColor(a));
            var labels=new System.Collections.Generic.List<Rect>();
            for(int i=0;i<shown.Areas.Count;i++)
            {
                var a=shown.Areas[i];
                var pad=a.World(a.Area.Platforms[0].Pad(0));
                float x=X((pad.Left+pad.Right)/2),y=Y(pad.Top);
                if(i==shown.EntryIndex) EditorGUI.DrawRect(new Rect(x-3,y-6,6,6),Color.green);
                if(a.Terminal || !showAreas) continue;
                var label=new Rect(Mathf.Clamp(x-15,canvas.x,canvas.xMax-30),
                    Mathf.Clamp(y-20,canvas.y,canvas.yMax-17),30,17);
                if(labels.Exists(other=>other.Overlaps(label))) label.y=y+2;
                if(label.yMax>canvas.yMax || labels.Exists(other=>other.Overlaps(label))) continue;
                labels.Add(label);
                GUI.Label(label,"A"+a.Area.NodeId,EditorStyles.whiteMiniLabel);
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
                "Area colors by ID, gray terminals, green port outlines in Scene, orange bridges. No enemies or live doors.",MessageType.Info);
            showAreas=EditorGUILayout.Toggle("Area bounds and IDs",showAreas);
            showGrid=EditorGUILayout.Toggle("Reserved room cells",showGrid);
            showFlights=EditorGUILayout.Toggle("Scene flight envelopes",showFlights);
            if(GUI.changed) SceneView.RepaintAll();
            using var fields=new SerializedObject(this);
            fields.Update();
            var settings=fields.FindProperty("tuning");
            foreach(string key in new[]{"RouteOccupancy","FieldDensity","RoomAspect","SpaceUnits","JumpFraction",
                "DifficultyReference","MicroChance","Roughness","VerticalBias","HorizontalPower"})
                EditorGUILayout.PropertyField(settings.FindPropertyRelative(key));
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
                        shown=path;singleApex=body.PhysicalSingleRise;
                        string selection=singlePath ? $"{route.Kind} {route.Id}" : "Whole room";
                        message=$"Seed {node.roomSeed}   {topology}   {selection}";
                        SceneView.RepaintAll();
                    }
                    else message=failure;
                }
                catch(Exception error){message=error.Message;Debug.LogException(error);}
            }
            if(!string.IsNullOrEmpty(message)) EditorGUILayout.HelpBox(message,MessageType.Info);
            if(shown==null || !manager.IsV12PreviewActive || manager.V12PreviewResult!=null) return;
            if(!string.IsNullOrEmpty(source.V13ColliderNote))
                EditorGUILayout.HelpBox(source.V13ColliderNote,MessageType.Warning);
            Overview();
            if(shown.Grid!=null)
            {
                var grid=shown.Grid;
                EditorGUILayout.LabelField($"Grid {grid.Columns} × {grid.Rows} · pitch {grid.Pitch} · occupied {grid.Occupied} · outside {grid.Outside}");
            }
            foreach(var placed in shown.Areas)
            {
                var a=placed.Area;
                using(new EditorGUILayout.HorizontalScope())
                {
                    EditorGUI.DrawRect(GUILayoutUtility.GetRect(13,13,GUILayout.Width(13)),RoomMaker.V13AreaColor(placed));
                    EditorGUILayout.LabelField($"{placed.Label} · {a.Ports.Count} ports",EditorStyles.boldLabel);
                    if(GUILayout.Button("Frame",GUILayout.Width(56)) && SceneView.lastActiveSceneView!=null)
                        SceneView.lastActiveSceneView.Frame(AreaBounds(placed),true);
                }
                EditorGUILayout.LabelField($"M {a.Spent:F2} / {a.Movement:F2}   C {a.Combat:F2}   Remaining {a.Remaining:F2}"+
                    (a.GrowthLimited ? " (limited)" : ""));
                if(!placed.Terminal)
                {
                    var core=a.CoreBounds();
                    EditorGUILayout.LabelField($"Difficulty {a.Difficulty:P0} · core platforms {a.Filled}");
                    EditorGUILayout.LabelField($"Core {core.Right-core.Left:F1} × {core.Top-core.Bottom:F2} · target {a.Side} × {a.Side}");

                }
                double heightGap=a.PortHeightGap();
                if(heightGap>singleApex)
                    EditorGUILayout.LabelField($"Uphill requires 2 jumps · gap {heightGap:F2} · single apex {singleApex:F2}");
                foreach(var link in a.Links)
                {
                    if(link.Cost<=0) continue;
                    var f=link.Forward;
                    string cost=link.SafeCost>0 ? $"window {f.Window:F2}s · effort {f.Precision:F2}" : "free port";
                    EditorGUILayout.LabelField($"  {link.From} → {link.To}   {cost}   M {link.Debit:F3}");
                    EditorGUILayout.LabelField($"  Takeoff {f.TakeoffAfter:F2}s   horizontal delay {f.HorizontalDelay:F2}s   second {f.SecondAt:F2}s");
                }
            }
            EditorGUILayout.LabelField(shown.Packed ? "Packed fallback" : "Reserved route",EditorStyles.boldLabel);
            foreach(var c in shown.Crossings)
            {
                string kind=c.Bridge!=null ? "Bridge" : c.GoalX==0 ? "Vertical" : $"Diagonal {c.Score:P0}";
                EditorGUILayout.LabelField($"{c.FromNode} → {c.ToNode}  {kind}   effort {c.Cost:F2}   M {c.Debit:F3}");
            }
        }
        finally{EditorGUILayout.EndScrollView();}
    }
}

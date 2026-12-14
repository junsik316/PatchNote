using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

public sealed class RoomV12PreviewWindow : EditorWindow
{
    RoomMaker source;
    bool fields=false,labels=true,links=true,areas=true,generatedFields=false,goals=true;
    Vector2 scroll;
    string status="Enter Play Mode, then select a room.";
    int selected=-1;
    int mode,roomIndex;
    static readonly RoomTopologyType[] PreviewTopologies={RoomTopologyType.Separate,RoomTopologyType.Convergence,RoomTopologyType.Branching,RoomTopologyType.Ring,RoomTopologyType.ChordedRing};
    [MenuItem("PatchNote/Diagnostics/V12 In-game room preview")]
    static void Open()=>GetWindow<RoomV12PreviewWindow>("V12 Room Preview");

    void OnEnable()
    {
        EditorApplication.playModeStateChanged+=OnPlayMode;
        SceneView.duringSceneGui+=DrawScene;
    }
    void OnDisable()
    {
        EditorApplication.playModeStateChanged-=OnPlayMode;
        SceneView.duringSceneGui-=DrawScene;
    }
    void OnPlayMode(PlayModeStateChange state)
    {source=null;selected=-1;Repaint();SceneView.RepaintAll();}

    MapManager Manager=>source!=null?source.mapManager:null;
    void OnGUI()
    {
        EditorGUILayout.HelpBox("Geometry-only preview. Select an individual non-boss room. Original room snapshots are not overwritten. Doors and enemies are disabled.",MessageType.Info);
        source=(RoomMaker)EditorGUILayout.ObjectField("Room maker",source,typeof(RoomMaker),true);
        if(GUILayout.Button("Use configured scene RoomMaker"))source=RoomPlacementChecks.FindSource();
        if(!EditorApplication.isPlaying)
        {
            EditorGUILayout.LabelField("Start Play Mode to use this menu.");
            if(GUILayout.Button("Start Play Mode"))EditorApplication.isPlaying=true;
            return;
        }
        if(source==null)source=RoomPlacementChecks.FindSource();
        var manager=Manager;
        if(manager==null||manager.mapTree==null){EditorGUILayout.LabelField("No configured map manager.");return;}
        fields=EditorGUILayout.Toggle("Include field platforms",fields);
        labels=EditorGUILayout.Toggle("Platform / node labels",labels);
        links=EditorGUILayout.Toggle("Verified links",links);
        areas=EditorGUILayout.Toggle("Area clearance cells",areas);
        goals=EditorGUILayout.Toggle("Soft layout goals",goals);
        if(GUI.changed)SceneView.RepaintAll();
        EditorGUILayout.LabelField("World / stage",manager.ActiveWorldSeed+" / "+manager.stageNumber);
        EditorGUILayout.HelpBox(status,MessageType.None);
        if(manager.IsV12PreviewActive&&GUILayout.Button("Exit preview / restore original room"))
        {manager.ExitV12Preview();selected=-1;status="Restored original room.";SceneView.RepaintAll();}
        scroll=EditorGUILayout.BeginScrollView(scroll);
        mode=GUILayout.Toolbar(mode,new[]{"By room","By topology"});
        if(mode==1)
        {
            var rooms=manager.mapTree.GetRooms().FindAll(n=>n.type!=MapTree.NodeType.boss);
            if(rooms.Count>0)
            {
                roomIndex=Mathf.Clamp(roomIndex,0,rooms.Count-1);
                var names=rooms.ConvertAll(n=>"Room "+n.roomId+" | doors "+n.connections.Count+" | seed "+n.roomSeed);
                roomIndex=EditorGUILayout.Popup("Source room",roomIndex,names.ToArray());
                if(GUILayout.Button("Select room supporting all topologies (3+ doors)"))
                {
                    int index=rooms.FindIndex(n=>n.connections.Count>=3);
                    if(index>=0)roomIndex=index;else status="No non-boss room with 3+ doors in this stage.";
                }
                var room=rooms[roomIndex];
                EditorGUILayout.LabelField("Selected room / actual door count",room.roomId+" / "+room.connections.Count);
                EditorGUILayout.HelpBox("Same room seed, door count and input budget. Unsupported topologies are disabled. Area count may differ by topology.",MessageType.Info);
                foreach(RoomTopologyType t in PreviewTopologies)
                {
                    bool supported=RoomV12GraphGenerator.Supports(t,room.connections.Count);
                    using(new EditorGUI.DisabledScope(!supported))
                    if(GUILayout.Button(t.ToString()+" ["+room.connections.Count+" doors]"+(supported?"":" (requires "+(t==RoomTopologyType.ChordedRing?3:t==RoomTopologyType.Ring?2:1)+"+)")))
                    {
                        if(manager.ShowV12Preview(room,fields,out string failure,t))
                        {selected=-1;generatedFields=fields;status="Preview room "+room.roomId+" / "+t;SceneView.RepaintAll();}
                        else status=t+" generation failed for room "+room.roomId+": "+failure;
                    }
                }
            }
            else EditorGUILayout.LabelField("No non-boss rooms.");
        }
        else foreach(var node in manager.mapTree.GetRooms())
        {
            if(node.type==MapTree.NodeType.boss)continue;
            if(GUILayout.Button("Room "+node.roomId+" | "+node.type+" | doors "+node.connections.Count+" | seed "+node.roomSeed))
            {
                if(manager.ShowV12Preview(node,fields,out string failure))
                {selected=-1;generatedFields=fields;status="Preview room "+node.roomId;SceneView.RepaintAll();}
                else status=failure;
            }
        }
        if(manager.IsV12PreviewActive&&manager.V12PreviewResult!=null)
        {
            var r=manager.V12PreviewResult;
            EditorGUILayout.Space();
            EditorGUILayout.LabelField(r.Graph.Topology+" | seed "+r.Graph.Seed,EditorStyles.boldLabel);
            EditorGUILayout.LabelField("Movement units X / Y",r.MovementUnitX.ToString("F1")+" / "+r.MovementUnitY.ToString("F1"));
            EditorGUILayout.LabelField("Growth root / player entry",r.GrowthRoot+" / "+r.Graph.EntryId);
            EditorGUILayout.LabelField("Logical nodes / areas",r.Graph.Nodes.Count+" / "+r.Graph.AreaCount);
            EditorGUILayout.LabelField("Main / field platforms",r.MainCount+" / "+r.FieldCount);
            EditorGUILayout.LabelField("Dedicated terminal ports",r.Ports.Count.ToString());
            EditorGUILayout.LabelField("Budget / unallocated",r.RoomBudget+" / "+r.UnallocatedBudget);
            EditorGUILayout.LabelField("Attempts / physics checks",r.Attempts+" / "+r.Checks);
            int ownedArea=0;float gapSum=0,centerSum=0;int linkCount=0;
            for(int i=0;i<r.Terrain.Count;i++)
                if(r.Graph.Nodes[r.Owners[i]].Type==RoomV12NodeType.Area)ownedArea++;
            foreach(var l in r.Hierarchy.Links)
            {
                var a=r.Terrain[l.A];var b=r.Terrain[l.B];
                gapSum+=Mathf.Max(0,Mathf.Max(a.Bounds.xMin-b.Bounds.xMax,b.Bounds.xMin-a.Bounds.xMax));
                centerSum+=Vector2.Distance(a.position,b.position);linkCount++;
            }
            EditorGUILayout.LabelField("Owned platforms / area",r.Graph.AreaCount>0?((float)ownedArea/r.Graph.AreaCount).ToString("F2"):"n/a");
            EditorGUILayout.LabelField("Mean link horizontal gap (tiles)",linkCount>0?(gapSum/linkCount).ToString("F2"):"n/a");
            EditorGUILayout.LabelField("Mean link center distance (tiles)",linkCount>0?(centerSum/linkCount).ToString("F2"):"n/a");
            int target=0;
            foreach(var n in r.Graph.Nodes)if(n.Type==RoomV12NodeType.Area)target+=Mathf.Min(4,r.FieldBudget[n.Id]/3);
            EditorGUILayout.LabelField("Field target / actual",(generatedFields?target:0)+" / "+r.FieldCount);
            EditorGUILayout.HelpBox("Area = one logical combat node. Counts below are physical platforms, not additional logical nodes. Budget values are allocations, not spent costs.",MessageType.None);
            foreach(var n in r.Graph.Nodes)
            {
                int main=0,field=0,shared=0,width=0;
                for(int i=0;i<r.Terrain.Count;i++)
                {
                    if(r.Owners[i]==n.Id){if(r.Field[i])field++;else main++;width+=r.Terrain[i].width;}
                    else if(r.Terrain[i].terrainRegionIds.Contains(n.Id))shared++;
                }
                if(GUILayout.Button((selected==n.Id?"[Selected] ":"")+"Node "+n.Id+" "+n.Type+" | degree "+n.Degree))
                {selected=selected==n.Id?-1:n.Id;SceneView.RepaintAll();}
                EditorGUILayout.LabelField("Budget total / main / field",r.Budget[n.Id]+" / "+r.MainBudget[n.Id]+" / "+r.FieldBudget[n.Id]);
                EditorGUILayout.LabelField("Owned main / field / shared",main+" / "+field+" / "+shared);
                EditorGUILayout.LabelField("Start platform",r.AreaStarts[n.Id].ToString());
                foreach(var port in r.Ports)if(port.Owner==n.Id)
                    EditorGUILayout.LabelField("Port to N"+port.Neighbor,"P"+port.PhysicalId);
                if(n.Type==RoomV12NodeType.Area)
                {
                    EditorGUILayout.LabelField("Main target / actual",r.MovementTarget[n.Id]+" / "+main);
                    var size=r.AreaSize[n.Id];var actual=r.ActualAreaBounds[n.Id];
                    EditorGUILayout.LabelField("Target width / rise",size.x.ToString("F1")+" / "+size.y.ToString("F1"));
                    EditorGUILayout.LabelField("Actual width / rise",actual.width.ToString("F1")+" / "+actual.height.ToString("F1"));
                }
                EditorGUILayout.LabelField("Owned surface width / preference",width+" / "+r.Preference[n.Id]);
                if(n.Type==RoomV12NodeType.Area)EditorGUILayout.LabelField("Field target",(generatedFields?Mathf.Min(4,r.FieldBudget[n.Id]/3):0).ToString());
            }
        }
        EditorGUILayout.EndScrollView();
    }
    void DrawScene(SceneView view)
    {
        var manager=Manager;
        if(manager==null||!manager.IsV12PreviewActive||source.tilemap==null)return;
        var r=manager.V12PreviewResult;if(r==null)return;
        Vector3 World(float x,float y)
        {
            var o=manager.V12PreviewOffset;
            return source.tilemap.CellToWorld(new Vector3Int(o.x,o.y,0))+
                (source.tilemap.CellToWorld(new Vector3Int(1,0,0))-source.tilemap.CellToWorld(Vector3Int.zero))*x+
                (source.tilemap.CellToWorld(new Vector3Int(0,1,0))-source.tilemap.CellToWorld(Vector3Int.zero))*y;
        }
        Color NodeColor(int id)=>Color.HSVToRGB((id*.618034f)%1f,.65f,1f);
        if(goals&&r.Goals!=null)
        foreach(var node in r.Graph.Nodes)
        {
            if(selected>=0&&selected!=node.Id)continue;
            var g=r.Goals[node.Id];var point=World(g.x,g.y);
            Handles.color=NodeColor(node.Id);
            Handles.DrawWireDisc(point,Vector3.forward,1f);
            Handles.Label(point,"Goal N"+node.Id+" "+node.Type);
            if(node.Type==RoomV12NodeType.Area)
            {
                var size=r.AreaSize[node.Id];var b=r.ActualAreaBounds[node.Id];
                Vector3[] target={World(g.x-size.x*.5f,g.y-size.y*.5f),World(g.x+size.x*.5f,g.y-size.y*.5f),World(g.x+size.x*.5f,g.y+size.y*.5f),World(g.x-size.x*.5f,g.y+size.y*.5f),World(g.x-size.x*.5f,g.y-size.y*.5f)};
                for(int j=1;j<target.Length;j++)Handles.DrawDottedLine(target[j-1],target[j],5);
                Handles.DrawPolyLine(World(b.xMin,b.yMin),World(b.xMax,b.yMin),World(b.xMax,b.yMax),World(b.xMin,b.yMax),World(b.xMin,b.yMin));
            }
        }
        if(areas)
        foreach(var region in r.Hierarchy.Regions)
        {
            if(selected>=0&&selected!=region.Id)continue;
            var c=NodeColor(region.Id);
            foreach(var cell in region.Cells)
            {
                var vertices=new[]{World(cell.xMin,cell.yMin),World(cell.xMax,cell.yMin),World(cell.xMax,cell.yMax),World(cell.xMin,cell.yMax)};
                Handles.DrawSolidRectangleWithOutline(vertices,new Color(c.r,c.g,c.b,.08f),c);
            }
        }
        if(labels)
        foreach(var port in r.Ports)
        {
            if(selected>=0&&selected!=port.Owner)continue;
            var p=r.Terrain[port.PhysicalId].position;
            Handles.color=Color.cyan;
            Handles.DrawWireDisc(World(p.x,p.y+1),Vector3.forward,1.25f);
            Handles.Label(World(p.x,p.y+3),"Port "+port.Owner+" -> "+port.Neighbor);
        }
        if(links)
        foreach(var l in r.Hierarchy.Links)
        {
            if(selected>=0&&r.Owners[l.A]!=selected&&r.Owners[l.B]!=selected)continue;
            var a=r.Terrain[l.A].position;var b=r.Terrain[l.B].position;
            Handles.color=Color.green;Handles.DrawDottedLine(World(a.x+.5f,a.y+1),World(b.x+.5f,b.y+1),4);
        }
        for(int i=0;i<r.Terrain.Count;i++)
        {
            int owner=r.Owners[i];if(selected>=0&&selected!=owner&&!r.Terrain[i].terrainRegionIds.Contains(selected))continue;
            var p=r.Terrain[i];var b=p.Bounds;
            Handles.color=NodeColor(owner);
            Handles.DrawLine(World(b.xMin,b.yMax),World(b.xMax,b.yMax));
            if(labels)Handles.Label(World(p.position.x+.5f,p.position.y+1.5f),
                "P"+i+" N"+owner+(r.Field[i]?" Field":" Main")+" B:"+r.Budget[owner]);
        }
        Handles.color=Color.white;
    }
}

#if UNITY_EDITOR
using System;
using UnityEngine;

public partial class RoomMaker
{
    // Preview on an isolated maker first. Only a verified result replaces
    // the live tiles. No room snapshots or encounter allocations are written.
    public bool TryShowV12Preview(MapTree.Node node,bool fields,out V12PhysicalResult result,
        out Vector3 spawn,out Vector2Int offset,out string failure,RoomTopologyType? topologyOverride=null)
    {
        result=null;spawn=Vector3.zero;offset=Vector2Int.zero;failure=null;
        if(node==null||node.type==MapTree.NodeType.boss||tilemap==null||tileset==null)
        {failure="Requires a non-boss room and configured tilemap.";return false;}
        var temp=new GameObject("Temporary v12 preview generator");
        temp.hideFlags=HideFlags.HideAndDontSave;temp.SetActive(false);
        var randomState=UnityEngine.Random.state;
        try
        {
            var maker=temp.AddComponent<RoomMaker>();
            UnityEditor.EditorUtility.CopySerialized(this,maker);
            maker.mapTree=mapTree;maker.mapManager=mapManager;
            maker.tilemap=null;maker.tileset=null;maker.doorPrefab=null;
            result=maker.GenerateV12PhysicalForDiagnostics(node,fields,topologyOverride);
        }
        catch(Exception e){failure=e.ToString();return false;}
        finally{UnityEngine.Random.state=randomState;Destroy(temp);}
        if(result==null||!result.Success||result.Terrain.Count==0)
        {failure=result?.Failure??"No preview terrain";return false;}
        // Translate the exact preview geometry and reserve enough margin for
        // its verified flight envelopes, including negative coordinates.
        int x0=int.MaxValue,y0=int.MaxValue,x1=int.MinValue,y1=int.MinValue;
        foreach(var p in result.Terrain)
        {
            var b=p.Bounds;x0=Mathf.Min(x0,b.xMin);y0=Mathf.Min(y0,b.yMin);
            x1=Mathf.Max(x1,b.xMax);y1=Mathf.Max(y1,b.yMax);
        }
        foreach(var link in result.Hierarchy.Links)foreach(var c in link.ReservedAirCells)
        {x0=Mathf.Min(x0,c.x);y0=Mathf.Min(y0,c.y);x1=Mathf.Max(x1,c.x+1);y1=Mathf.Max(y1,c.y+1);}
        int margin=Mathf.Max(8,PlatformMargin+4);
        offset=new Vector2Int(margin-x0,margin-y0);
        ClearPreviousRoom();ResetGraphPlacement();
        graphMotion=null;graphCollision=null;graphEntranceWitnesses=null;currentGraphReport=null;
        currentNode=node;Mapsize=new Vector2Int(x1-x0+2*margin,y1-y0+2*margin);
        foreach(var p in result.Terrain)
        {
            // Keep diagnostic coordinates unchanged for overlay and reporting.
            var copy=new Platform(p.position+offset,p.width,p.type,p.thickness,p.shape,p.noiseSeed);
            copy.surfaceOffsets=p.surfaceOffsets==null?null:(int[])p.surfaceOffsets.Clone();
            copy.bottomTrim=p.bottomTrim==null?null:(int[])p.bottomTrim.Clone();
            copy.terrainRegionIds.AddRange(p.terrainRegionIds);
            platforms.Add(copy);platformPositions.Add(copy.position);
        }
        DrawRoomBoundary();DrawPlatforms();
        // No live doors or enemies: this is a geometry-only sandbox.
        var entry=platforms[result.Hierarchy.EntryPhysicalId];
        var surface=RoomTerrainGeometry.EncounterSurface(entry);
        int spawnX=surface.MinX+(surface.Width-1)/2;
        spawn=tilemap.GetCellCenterWorld(new Vector3Int(spawnX,surface.TopY+1,0))+Vector3.up*1.5f;
        return true;
    }
}
#endif

using System;
using System.Collections.Generic;
using UnityEngine;

// Immutable room-local realization of V15.5. X is in tiles and Y in quarters.
// Keep content/geometry together in the cached snapshot; no runtime RNG draws.
[Serializable]
public sealed class V15RoomLayout
{
    [Serializable]
    public sealed class IslandPlacement
    {
        public V14Island.Island island;
        public V14Island.Slot slot;
        public Vector2Int offsetQ;
    }

    public List<IslandPlacement> islands=new List<IslandPlacement>();
    public List<Vector3Int> cells=new List<Vector3Int>();
    public List<Vector2Int> pads=new List<Vector2Int>();
    public List<int> doorPads=new List<int>();
    public Vector2Int roomSize;
    public int entryPad;
    public int routeCount, fallbackCount;
    public float jumpHeight;

    public static V15RoomLayout Generate(MapTree.Node node,V14Island.Settings settings,float growthShare)
    {
        var route=new V152Room(node,settings,V15Room.Shape.Seeded,growthShare,node.connections.Count);
        var result=new V15RoomLayout
        {
            routeCount=route.links.Count,
            fallbackCount=route.fallbackCount,
            jumpHeight=V14Island.DoubleJumpHeight(settings),
            entryPad=route.entryStep,
            doorPads=new List<int>(route.doorSteps)
        };
        var occupied=new HashSet<Vector3Int>();
        foreach(var piece in route.pieces)
        {
            var offset=new Vector2Int(Mathf.RoundToInt(piece.offset.x),Mathf.RoundToInt(piece.offset.y*4));
            result.islands.Add(new IslandPlacement{island=piece.island,slot=piece.slot,offsetQ=offset});
            foreach(var g in piece.island.groups)
            for(int j=0;j<g.width;j++)
            {
                int col=g.x+j,top=g.surface[j],bottom=g.upper?top-2:piece.island.bottom[col];
                for(int q=bottom;q<top;q++) occupied.Add(new Vector3Int(offset.x+col,offset.y+q,0));
            }
        }
        for(int i=0;i<route.steps.Count;i++)
        {
            Rect pad=route.steps[i];
            int x=Mathf.RoundToInt(pad.xMin),q=Mathf.RoundToInt(pad.yMax*4);
            result.pads.Add(new Vector2Int(Mathf.RoundToInt(pad.center.x),q));
            foreach(var c in route.Cells(i)) occupied.Add(new Vector3Int(x+c.x,q+c.y,0));
        }
        if(occupied.Count==0 || result.pads.Count==0)
            throw new InvalidOperationException("Empty V15 room");

        int minX=int.MaxValue,minY=int.MaxValue,maxX=int.MinValue,maxY=int.MinValue;
        foreach(var c in occupied)
        {
            minX=Math.Min(minX,c.x);minY=Math.Min(minY,c.y);
            maxX=Math.Max(maxX,c.x);maxY=Math.Max(maxY,c.y);
        }
        // Leave room for the full protected jump above the highest platform,
        // and a recovery plane BELOW the deepest generated underside.
        int margin=8, shiftX=margin-minX, shiftY=24-minY;
        result.roomSize=new Vector2Int(maxX+shiftX+margin+1,
            Mathf.CeilToInt((maxY+shiftY+1)*.25f+result.jumpHeight+6));
        var shift=new Vector2Int(shiftX,shiftY);
        foreach(var piece in result.islands) piece.offsetQ+=shift;
        for(int i=0;i<result.pads.Count;i++) result.pads[i]+=shift;
        foreach(var c in occupied) result.cells.Add(c+new Vector3Int(shiftX,shiftY,0));
        // Side walls and ceiling only. A fall below the geometry is handled
        // by the room's recovery plane, not an inaccessible solid floor.
        int topQ=result.roomSize.y*4-1;
        for(int q=0;q<=topQ;q++)
        {
            result.cells.Add(new Vector3Int(0,q,0));
            result.cells.Add(new Vector3Int(result.roomSize.x-1,q,0));
        }
        for(int x=1;x<result.roomSize.x-1;x++)
            result.cells.Add(new Vector3Int(x,topQ,0));
        result.cells.Sort((a,b)=>a.x!=b.x?a.x.CompareTo(b.x):a.y.CompareTo(b.y));
        foreach(var p in result.pads)
            if(!occupied.Contains(new Vector3Int(p.x-shiftX,p.y-shiftY-1,0)))
                throw new InvalidOperationException("V15 pad has no landing surface");
        return result;
    }
}

using System.Collections.Generic;
using UnityEngine;

public partial class RoomMaker
{
    // Planning coordinates are translated temporarily into a room with
    // generous margins. The caller's room and physics state are restored.
    // All required links must pass both directions before any are committed.
    public bool TryReserveRegionAirspace(RoomSpatialHierarchy h,List<Platform> terrain,out string failure,bool validateProfiles=false,IList<int> exclusiveOwners=null)
    {
        failure=null;
        if(h==null||terrain==null||terrain.Count==0||h.PhysicalNodes.Count!=terrain.Count||
            platforms.Count!=0||protectedJumps.Count!=0||graphCollision!=null||graphMotion!=null||
            ReferenceEquals(platforms,terrain)||(exclusiveOwners!=null&&exclusiveOwners.Count!=terrain.Count))
        {failure="invalid airspace preview state";return false;}
        var unique=new HashSet<Platform>();
        for(int i=0;i<terrain.Count;i++)
        {
            if(terrain[i]==null||!unique.Add(terrain[i])||
                h.PhysicalNodes[i].Id!=i||h.PhysicalNodes[i].SavedPlatformIndex!=i)
            {failure="invalid airspace platform mapping";return false;}
        }
        var seen=new HashSet<(int,int)>();
        foreach(var link in h.Links)
        {
            if(link.A<0||link.B<0||link.A>=terrain.Count||link.B>=terrain.Count||
                link.A==link.B||!seen.Add((Mathf.Min(link.A,link.B),Mathf.Max(link.A,link.B))))
            {failure="invalid airspace link";return false;}
        }
        var oldSize=Mapsize;int oldFloor=floorTileY;
        var oldMovement=movement;float oldWidth=PlayerWidth,oldHeight=PlayerHeight;
        var positions=new List<Vector2Int>();
        var reservations=new List<List<Vector2Int>>();
        int added=0;
        try
        {
            CacheBaseMovementProfile();
            int margin=Mathf.Max(8,MaximumSafeRise()*3+Mathf.CeilToInt(PlayerHeight+PlayerWidth)+4);
            int minX=int.MaxValue,minY=int.MaxValue,maxX=int.MinValue,maxY=int.MinValue;
            foreach(var p in terrain)
            {
                positions.Add(p.position);
                minX=Mathf.Min(minX,p.Bounds.xMin);minY=Mathf.Min(minY,p.Bounds.yMin);
                maxX=Mathf.Max(maxX,p.Bounds.xMax);maxY=Mathf.Max(maxY,p.Bounds.yMax);
            }
            var shift=new Vector2Int(margin-minX,margin-minY);
            Mapsize=new Vector2Int(maxX-minX+2*margin,maxY-minY+2*margin);
            floorTileY=0;
            foreach(var p in terrain){p.position+=shift;platforms.Add(p);added++;}
            if(validateProfiles)
            {
                foreach(var p in terrain)
                {
                    var internalArcs=new List<JumpArc>();
                    if(!CollectInternalArcs(p,internalArcs))
                    {failure="blocked internal terrain surface "+terrain.IndexOf(p);return false;}
                }
            }
            // Optional strict region contract: any cross-owner jump detected
            // by the same physical solver must be an explicitly listed link.
            if(exclusiveOwners!=null)
                for(int i=0;i<terrain.Count;i++)
                    for(int j=0;j<i;j++)
                    {
                        if(exclusiveOwners[i]==exclusiveOwners[j]||seen.Contains((j,i)))continue;
                        if(TryFindJump(terrain[i],terrain[j],out _)||TryFindJump(terrain[j],terrain[i],out _))
                        {failure="unlisted cross-region jump "+j+"-"+i;return false;}
                    }
            foreach(var link in h.Links)
            {
                var a=terrain[link.A];var b=terrain[link.B];
                if(!TryFindJump(a,b,out var forward)||!TryFindJump(b,a,out var reverse))
                {failure="blocked airspace "+link.A+"-"+link.B;return false;}
                var cells=new HashSet<Vector2Int>();
                CollectRegionAirCells(forward,shift,cells);
                CollectRegionAirCells(reverse,shift,cells);
                var ordered=new List<Vector2Int>(cells);
                ordered.Sort((x,y)=>x.y!=y.y?x.y.CompareTo(y.y):x.x.CompareTo(y.x));
                reservations.Add(ordered);
            }
        }
        finally
        {
            for(int i=0;i<added;i++)terrain[i].position=positions[i];
            if(added>0)platforms.RemoveRange(platforms.Count-added,added);
            Mapsize=oldSize;floorTileY=oldFloor;movement=oldMovement;
            PlayerWidth=oldWidth;PlayerHeight=oldHeight;
        }
        for(int i=0;i<h.Links.Count;i++)
        {
            h.Links[i].ReservedAirCells=reservations[i];
            h.Links[i].BidirectionalVerified=true;
        }
        return true;
    }

    // Use the existing exact preview without committing any hierarchy data.
    public bool CheckRegionLinks(List<Platform> terrain,List<RoomSpatialHierarchy.PhysicalLink> links)
    {
        var preview=new RoomSpatialHierarchy();
        for(int i=0;i<terrain.Count;i++)
            preview.PhysicalNodes.Add(new RoomSpatialHierarchy.PhysicalNode{Id=i,SavedPlatformIndex=i});
        foreach(var l in links)
            preview.Links.Add(new RoomSpatialHierarchy.PhysicalLink{A=l.A,B=l.B});
        return TryReserveRegionAirspace(preview,terrain,out _);
    }

    private void CollectRegionAirCells(JumpArc arc,Vector2Int shift,HashSet<Vector2Int> cells)
    {
        int steps=Mathf.Max(60,Mathf.CeilToInt(arc.duration/.025f));
        for(int i=0;i<=steps;i++)
        {
            Rect body=PlayerRectAt(arc,arc.duration*i/steps);
            for(int y=Mathf.FloorToInt(body.yMin);y<Mathf.CeilToInt(body.yMax);y++)
            for(int x=Mathf.FloorToInt(body.xMin);x<Mathf.CeilToInt(body.xMax);x++)
                cells.Add(new Vector2Int(x,y)-shift);
        }
    }

    // Later repair and supplementary terrain must call this before
    // committing a new solid. Use actual profile tiles, not bounding boxes.
    public bool BlocksRegionAirspace(RoomSpatialHierarchy h,Platform candidate)
    {
        if(h==null||candidate==null)return false;
        foreach(var link in h.Links)
        foreach(var cell in link.ReservedAirCells)
            if(PlatformHasTile(candidate,cell.x,cell.y))return true;
        return false;
    }
}

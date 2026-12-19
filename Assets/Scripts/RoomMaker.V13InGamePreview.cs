#if UNITY_EDITOR
using System;
using UnityEngine;
using UnityEngine.Tilemaps;

public partial class RoomMaker
{
    public Vector3 V13PreviewOrigin { get; private set; }
    GameObject v13Grid;
    Tile[] v13Tiles;
    Sprite v13Sprite;
    Texture2D v13Texture;

    public V13Motion V13BaseMotion()
    {
        CacheBaseMovementProfile();
        var prefab=mapManager!=null ? mapManager.playerPrefab : null;
        var controller=prefab!=null ? prefab.GetComponent<Playercontroller>() : null;
        var damage=prefab!=null ? prefab.GetComponent<FallDamage2D>() : null;
        return new V13Motion{
            Speed=movement.RunSpeed,Jump=movement.jumpVelocity,Gravity=movement.gravity,
            Jumps=movement.maxJumpCount,Safety=JumpSafetyFactor,MaxDistance=MaxJumpDistance,
            MaxSingleRise=MaxJumpHeight,MaxDoubleRise=MaxDoubleJumpRise,
            BodyWidth=PlayerWidth,BodyHeight=PlayerHeight,Margin=CollisionMargin,
            MaxStep=controller!=null ? controller.MaxStepHeight : 0,
            SafeLandingSpeed=damage!=null ? damage.SafeLandingSpeed : 15};
    }

    void ClearV13Preview()
    {
        if(v13Grid!=null){v13Grid.SetActive(false);Destroy(v13Grid);}
        if(v13Tiles!=null) foreach(var tile in v13Tiles) if(tile!=null) Destroy(tile);
        if(v13Sprite!=null) Destroy(v13Sprite);
        if(v13Texture!=null) Destroy(v13Texture);
        v13Tiles=null; v13Grid=null; v13Sprite=null; v13Texture=null;
    }

    // A separate 1 x 0.25 grid avoids rounding or changing the saved integer tile schema.
    // Build and bake before replacing the current playable room.
    public bool TryShowV13Preview(MapTree.Node node,RoomV13TerrainRoute route,out Vector3 spawn,out string failure)
    {
        spawn=Vector3.zero; failure=null;
        if(tilemap==null || tileset==null || route==null || route.Areas.Count==0 || !route.Clear())
        {failure="Missing tilemap or invalid V13 path.";return false;}
        if(tilemap.CellToWorld(Vector3Int.right)-tilemap.CellToWorld(Vector3Int.zero)!=Vector3.right ||
           tilemap.CellToWorld(Vector3Int.up)-tilemap.CellToWorld(Vector3Int.zero)!=Vector3.up)
        {failure="V13 preview requires a unit XY grid.";return false;}

        int x0=int.MaxValue,y0=int.MaxValue,x1=int.MinValue,y1=int.MinValue;
        foreach(var box in route.Solids)
        {
            x0=Math.Min(x0,(int)box.Left);x1=Math.Max(x1,(int)box.Right);
            y0=Math.Min(y0,(int)Math.Floor(box.Bottom));y1=Math.Max(y1,(int)Math.Ceiling(box.Top));
        }
        var motion=V13BaseMotion();
        int margin=Math.Max(8,(int)Math.Ceiling(motion.Jump*motion.Jump*motion.Jumps/(2*motion.Gravity)+motion.BodyHeight+4));
        int dx=margin-x0,dy=margin-y0;
        var grid=new GameObject("V13.9 terrain preview",typeof(Grid));
        Texture2D texture=null;
        Sprite sprite=null;
        Tile[] tiles=new Tile[3];
        try
        {
            grid.transform.position=tilemap.CellToWorld(Vector3Int.zero);
            grid.GetComponent<Grid>().cellSize=new Vector3(1,.25f,1);
            var go=new GameObject("V13 ground",typeof(Tilemap),typeof(TilemapRenderer));
            go.transform.SetParent(grid.transform,false);
            go.layer=tilemap.gameObject.layer;go.tag="Ground";
            var map=go.GetComponent<Tilemap>();
            var renderer=go.GetComponent<TilemapRenderer>();
            var original=tilemap.GetComponent<TilemapRenderer>();
            if(original!=null){renderer.sortingLayerID=original.sortingLayerID;renderer.sortingOrder=original.sortingOrder;}
            texture=new Texture2D(16,4,TextureFormat.RGBA32,false){filterMode=FilterMode.Point};
            for(int y=0;y<4;y++)for(int x=0;x<16;x++)texture.SetPixel(x,y,Color.white);
            texture.Apply();
            sprite=Sprite.Create(texture,new Rect(0,0,16,4),new Vector2(.5f,.5f),16);
            var colors=new[]{new Color(.34f,.55f,.72f),new Color(.34f,.74f,.61f),new Color(.82f,.57f,.26f)};
            for(int i=0;i<tiles.Length;i++)
            {
                var tile=ScriptableObject.CreateInstance<Tile>();
                tiles[i]=tile; tile.sprite=sprite; tile.color=colors[i]; tile.colliderType=Tile.ColliderType.Grid;
            }
            void Paint(V13Platform p,int x,int yQ)
            {
                int index=p.Kind==V13PlatformKind.Bridge ? 2 : p.Kind==V13PlatformKind.Port ? 1 : 0;
                for(int col=0;col<p.Width;col++)
                    for(int q=p.FloorQ(col);q<p.TopQ[col];q++)
                        map.SetTile(new Vector3Int(x+dx+p.X+col,yQ+4*dy+p.YQ+q,0),tiles[index]);
            }
            foreach(var placed in route.Areas)
                foreach(var p in placed.Area.Platforms) Paint(p,placed.X,placed.YQ);
            foreach(var cross in route.Crossings) if(cross.Bridge!=null) Paint(cross.Bridge,0,0);
            go.AddComponent<Rigidbody2D>().bodyType=RigidbodyType2D.Static;
            var composite=go.AddComponent<CompositeCollider2D>();
            composite.generationType=CompositeCollider2D.GenerationType.Manual;
            composite.geometryType=CompositeCollider2D.GeometryType.Polygons;
            var collider=go.AddComponent<TilemapCollider2D>();
            collider.compositeOperation=Collider2D.CompositeOperation.Merge;
            collider.ProcessTilemapChanges();
            composite.GenerateGeometry();
            if(composite.pathCount==0) throw new InvalidOperationException("No V13 ground colliders.");
            // Verify the top edge of every baked column, including quarter steps.
            // Query just this collider so the original room cannot mask a bad bake.
            Physics2D.SyncTransforms();
            foreach(var box in route.Solids)
                for(int x=(int)box.Left;x<(int)box.Right;x++)
                {
                    var top=(Vector2)grid.transform.position+new Vector2(dx+x+.5f,dy+(float)box.Top);
                    if(!composite.OverlapPoint(top-Vector2.up*.125f) ||
                        composite.OverlapPoint(top+Vector2.up*.125f))
                        throw new InvalidOperationException("V13 collider height mismatch at "+top);
                }
            var entry=route.Areas[Math.Max(0,route.EntryIndex)];
            var pad=entry.World(entry.Area.Platforms[0].Pad(0));
            spawn=grid.transform.position+new Vector3(dx+(float)((pad.Left+pad.Right)*.5),
                dy+(float)(pad.Top+motion.BodyHeight*.5+.1),0);
        }
        catch(Exception ex)
        {
            grid.SetActive(false); Destroy(grid);
            foreach(var tile in tiles) if(tile!=null) Destroy(tile);
            if(texture!=null) Destroy(texture);
            if(sprite!=null) Destroy(sprite);
            failure=ex.Message;return false;
        }
        ClearPreviousRoom();ResetGraphPlacement();
        v13Grid=grid;v13Tiles=tiles;v13Texture=texture;v13Sprite=sprite;
        V13PreviewOrigin=grid.transform.position+new Vector3(dx,dy,0);
        currentNode=node;
        Mapsize=new Vector2Int(x1-x0+2*margin,y1-y0+2*margin);
        DrawRoomBoundary();
        return true;
    }
}
#endif

using System;
using UnityEngine;
using UnityEngine.Tilemaps;

public partial class RoomMaker
{
    public bool UseV13Rooms = true;
    public RoomV13PlayPlan ActiveV13Plan { get; private set; }

    public Vector3 V13Entry { get; private set; }

    bool TryPlayV13(RoomData data, out Vector3 spawn)
    {
        spawn=Vector3.zero;
        var node=currentNode;
        var input=data.graphContext;
        if(input==null || doorPrefab==null || doorPrefab.GetComponent<Door>()==null) return false;
        try
        {
            int count=node.connections.Count;
            var topology=input.AutoChooseTopology
                ? RoomTerrainGraphGenerator.ChooseTopology(count,
                    SeedUtility.Derive(input.ResolveRoomSeed(),SeedDomain.Topology),input.TopologyWeights)
                : input.Topology;
            var room=RoomV13PlayPlan.Compose(topology,count,node.roomSeed,node.type,node==mapTree.GetStartNode());
            if(room.Plan.Status!=RoomV13PlanStatus.Success)
                throw new InvalidOperationException(room.Plan.Status.ToString());
            var route=RoomV13TerrainRoom.Build(room,V13BaseMotion(),new V13TerrainPolicy());
            var plan=new RoomV13PlayPlan(room.Graph,route);
            if(!TryShowV13Preview(node,route,out spawn,out string error))
                throw new InvalidOperationException(error);
            ActiveV13Plan=plan;
            V13Entry=spawn;
            v13Grid.name="V13 room";
            for(int i=0;i<count;i++)
                CreateDoor(node.connections[i],V13SurfaceCenter(plan.Doors[i])+Vector3.up*.8f,data.isCleared);
            return true;
        }
        catch(Exception e)
        {
            Debug.LogWarning($"V13 room {node.roomSeed} failed, using standard room. {e}",this);
            ClearPreviousRoom();
            return false;
        }
    }

    Vector3 V13SurfaceCenter(V13Box pad) =>
        V13PreviewOrigin+new Vector3((float)((pad.Left+pad.Right)*.5),(float)pad.Top,0);

    public Vector3 V13PreviewOrigin { get; private set; }
    GameObject v13Grid;
    Tile[] v13Tiles;
    Sprite v13Sprite;
    Texture2D v13Texture;
    Transform v13Player;
    RoomV13TerrainRoute v13Route;
    public string V13ColliderNote { get; private set; }

    public static Color V13AreaColor(V13PlacedArea a) => a.Terminal
        ? new Color(.73f,.76f,.8f) : Color.HSVToRGB(Mathf.Repeat(.58f+a.Area.NodeId*.618034f,1),.56f,.94f);

    void OnGUI()
    {
        if(v13Grid==null || v13Player==null || v13Route==null || Event.current.type!=EventType.Repaint) return;
        Vector3 local=v13Player.position-V13PreviewOrigin;
        var a=v13Route.NearestArea(local.x,local.y);
        if(a==null) return;
        GUI.Box(new Rect(12,Screen.height-42,210,28),"Nearest   "+a.Label);
        var old=GUI.color;
        GUI.color=V13AreaColor(a);
        GUI.DrawTexture(new Rect(18,Screen.height-35,12,12),Texture2D.whiteTexture);
        GUI.color=old;
    }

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
        ActiveV13Plan=null;
        v13Player=null;v13Route=null;V13ColliderNote=null;
        v13Tiles=null; v13Grid=null; v13Sprite=null; v13Texture=null;
    }

    public static string VerifyV13Surface(Collider2D[] ground,RoomV13TerrainRoute route,Vector2 origin)
    {
        Physics2D.SyncTransforms();
        // Query each independent shape directly. Do not rely on a multi-shape
        // collider returning the same result as every constituent rectangle.
        if(ground.Length!=1 && ground.Length!=route.Solids.Count)
            throw new ArgumentException("Expected a merged collider or one collider per solid.");
        for(int i=0;i<route.Solids.Count;i++)
        {
            var b=route.Solids[i];
            var shape=ground[ground.Length==1 ? 0 : i];
            for(int x=(int)b.Left;x<(int)b.Right;x++)
            {
                Vector2 top=origin+new Vector2(x+.5f,(float)b.Top);
                bool below=shape.OverlapPoint(top-Vector2.up*.125f);
                bool above=shape.OverlapPoint(top+Vector2.up*.125f);
                if(below && !above) continue;
                string owner="unassigned";
                foreach(var a in route.Areas)
                    if(a.Area.Solids.Exists(local=>a.World(local).Equals(b))) {owner=a.Label;break;}
                if(route.Field.Exists(p=>p.Platform.Pad(0).Equals(b))) owner="field";
                foreach(var c in route.Crossings)
                    if(c.Bridge!=null && c.Bridge.X<=x && x<c.Bridge.End && c.Bridge.Top(x-c.Bridge.X)==b.Top)
                        owner=$"bridge {c.FromNode} to {c.ToNode}";
                return $"V13 collider height mismatch ({shape.GetType().Name}) {owner}, world {top}, "+
                    $"local ({x+.5}, {b.Top}), below={below}, above={above} (expected True, False), bounds={shape.bounds}, shapes={shape.shapeCount}";
            }
        }
        return null;
    }

    public static BoxCollider2D[] BuildV13Rectangles(GameObject go,RoomV13TerrainRoute route,int dx,int dy)
    {
        var ground=new BoxCollider2D[route.Solids.Count];
        for(int i=0;i<ground.Length;i++)
        {
            var b=route.Solids[i];
            var shape=go.AddComponent<BoxCollider2D>();
            shape.size=new Vector2((float)(b.Right-b.Left),(float)(b.Top-b.Bottom));
            shape.offset=new Vector2(dx+(float)((b.Left+b.Right)*.5),dy+(float)((b.Bottom+b.Top)*.5));
            ground[i]=shape;
        }
        return ground;
    }

    // A separate 1 x 0.25 grid avoids rounding or changing the saved integer tile schema.
    // Build and bake before replacing the current playable room.
    public bool TryShowV13Preview(MapTree.Node node,RoomV13TerrainRoute route,out Vector3 spawn,out string failure,Transform player=null)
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
        string note=null;
        Tile[] tiles=new Tile[route.Areas.Count+3];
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
            const int bridge=0,port=1;
            int fieldIndex=tiles.Length-1;
            for(int i=0;i<tiles.Length;i++)
            {
                var tile=ScriptableObject.CreateInstance<Tile>();
                tiles[i]=tile; tile.sprite=sprite; tile.color=i==bridge ? new Color(.82f,.57f,.26f) :
                    i==port ? new Color(.34f,.74f,.61f) : i==fieldIndex ? new Color(.75f,.54f,.94f) : V13AreaColor(route.Areas[i-2]); tile.colliderType=Tile.ColliderType.Grid;
            }
            void Paint(V13Platform p,int x,int yQ,int index)
            {
                if(p.Kind==V13PlatformKind.Port) index=port;
                for(int col=0;col<p.Width;col++)
                    for(int q=p.FloorQ(col);q<p.TopQ[col];q++)
                        map.SetTile(new Vector3Int(x+dx+p.X+col,yQ+4*dy+p.YQ+q,0),tiles[index]);
            }
            for(int i=0;i<route.Areas.Count;i++)
            {
                var placed=route.Areas[i];
                foreach(var p in placed.Area.Platforms) Paint(p,placed.X,placed.YQ,i+2);
            }
            foreach(var shelf in route.Field) Paint(shelf.Platform,0,0,fieldIndex);
            foreach(var cross in route.Crossings) if(cross.Bridge!=null) Paint(cross.Bridge,0,0,bridge);
            go.AddComponent<Rigidbody2D>().bodyType=RigidbodyType2D.Static;
            var composite=go.AddComponent<CompositeCollider2D>();
            composite.generationType=CompositeCollider2D.GenerationType.Manual;
            composite.geometryType=CompositeCollider2D.GeometryType.Polygons;
            var collider=go.AddComponent<TilemapCollider2D>();
            collider.compositeOperation=Collider2D.CompositeOperation.Merge;
            collider.ProcessTilemapChanges();
            composite.GenerateGeometry();
            Vector2 origin=(Vector2)grid.transform.position+new Vector2(dx,dy);
            note=VerifyV13Surface(new Collider2D[]{composite},route,origin);
            if(note!=null)
            {
                // Keep the rendered tiles. Replace only the failed merged collider
                // with the same coalesced rectangles used in jump verification.
                collider.enabled=false;
                composite.enabled=false;
                var exact=BuildV13Rectangles(go,route,dx,dy);
                var error=VerifyV13Surface(exact,route,origin);
                if(error!=null) throw new InvalidOperationException($"Seed {node.roomSeed}  {note} / {error}");
                note=$"Seed {node.roomSeed}  {note}. Using verified rectangle colliders.";
                Debug.LogWarning(note,this);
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
        v13Route=route;v13Player=player;V13ColliderNote=note;
        v13Grid=grid;v13Tiles=tiles;v13Texture=texture;v13Sprite=sprite;
        V13PreviewOrigin=grid.transform.position+new Vector3(dx,dy,0);
        currentNode=node;
        Mapsize=new Vector2Int(x1-x0+2*margin,y1-y0+2*margin);
        DrawRoomBoundary();
        return true;
    }
}

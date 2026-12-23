using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Tilemaps;

public partial class RoomMaker:MonoBehaviour
{
    [Header("V15.5 main room generation")]
    public bool UseV15Generator=true;
    public bool UseThemedTerrain=true;
    GameObject legacyArtRoot;
    bool legacyRendererWasEnabled;
    [Range(.5f,1f)] public float V15GrowthShare=.7f;
    public V14Island.Settings V15Settings=new V14Island.Settings{enhancedRelief=true};
    V15RoomLayout activeV15;
    GameObject v15Root;
    Vector3 v15Origin,v15Recovery;
    readonly List<V141Storage> v15Storage=new List<V141Storage>();
    V15RuntimeAssets v15Assets;
    public V15RoomLayout ActiveV15=>activeV15;
    public V15RuntimeAssets V15Assets=>v15Assets;
    public Vector3 V15Origin=>v15Origin;

    bool ShouldUseV15(MapTree.Node node) => UseV15Generator && node!=null &&
        !node.isStart && node.type!=MapTree.NodeType.boss &&
        node.plannedLargePlatformCount>0;

    bool V15ResourcesReady()
    {
        if(!v15Assets) v15Assets=Resources.Load<V15RuntimeAssets>("V15RuntimeAssets");
        return v15Assets && v15Assets.Ready;
    }

    bool TryGenerateV15(RoomData data)
    {
        if(!V15ResourcesReady() || movement.maxJumpCount<2 || PlayerWidth>1.001f || PlayerHeight>2.001f)
        {
            Debug.LogWarning("[V15 Main] Assets or movement profile unsupported; using legacy room.",this);
            return false;
        }
        // Read only the stable player capabilities and pending transition
        // gravity. No card movement buffs are required to traverse the room.
        var settings=JsonUtility.FromJson<V14Island.Settings>(JsonUtility.ToJson(V15Settings ?? new V14Island.Settings{enhancedRelief=true}));
        settings.runSpeed=movement.RunSpeed;
        settings.jumpSpeed=movement.jumpVelocity;
        settings.gravity=movement.gravity;
        settings.fixedStep=Time.fixedDeltaTime;
        try
        {
            activeV15=V15RoomLayout.Generate(data.node,settings,V15GrowthShare);
        }
        catch(InvalidOperationException ex)
        {
            Debug.LogWarning("[V15 Main] Layout rejected; legacy fallback: "+ex.Message,this);
            return false;
        }
        catch(ArgumentException ex)
        {
            Debug.LogWarning("[V15 Main] Physics profile rejected; legacy fallback: "+ex.Message,this);
            return false;
        }
        Mapsize=activeV15.roomSize;
        var pads=activeV15.pads;
        var doorIds=activeV15.doorPads;
        void AddPad(int index)
        {
            var p=new Platform(pads[index],4,Platform.PlatformType.Normal);
            int door=doorIds.IndexOf(index);
            if(door>=0)
            {
                p.type=Platform.PlatformType.Door;
                p.targetNode=data.node.connections[door];
            }
            platforms.Add(p);
            platformPositions.Add(p.position);
        }
        AddPad(activeV15.entryPad);
        for(int i=0;i<pads.Count;i++) if(i!=activeV15.entryPad) AddPad(i);
        data.v15Layout=activeV15;
        data.generatedGravity=movement.gravity;
        data.roomSize=Mapsize;
        data.layoutType=RoomLayoutType.SingleRoute; // legacy diagnostic field only
        SaveRoomData(data);
        return true;
    }

    Vector3 V15Surface(Platform p)=>v15Origin+new Vector3(p.position.x,p.position.y*.25f,0);
    Vector3 V15Spawn(Platform p)=>V15Surface(p)+Vector3.up*(PlayerHeight*.5f+.15f);

    void BuildV15Terrain(RoomData data)
    {
        v15Assets=Resources.Load<V15RuntimeAssets>("V15RuntimeAssets");
        v15Origin=tilemap.CellToWorld(Vector3Int.zero);
        // The old grid is never resized: legacy rooms retain their exact
        // existing tile assets, coordinates, and collider configuration.
        v15Root=new GameObject("V15 Runtime Room");
        v15Root.transform.position=v15Origin;
        var grid=new GameObject("Terrain Grid").AddComponent<Grid>();
        grid.transform.SetParent(v15Root.transform,false);
        grid.cellSize=new Vector3(1,.25f,1);
        grid.cellGap=Vector3.zero;

        var ground=new GameObject("Ground Tilemap");
        ground.transform.SetParent(grid.transform,false);
        ground.tag="Ground";
        ground.layer=tilemap.gameObject.layer;
        var map=ground.AddComponent<Tilemap>();
        var body=ground.AddComponent<Rigidbody2D>();
        body.bodyType=RigidbodyType2D.Static;
        var composite=ground.AddComponent<CompositeCollider2D>();
        composite.geometryType=CompositeCollider2D.GeometryType.Polygons;
        composite.vertexDistance=.005f;
        composite.generationType=CompositeCollider2D.GenerationType.Manual;
        var collider=ground.AddComponent<TilemapCollider2D>();
        collider.compositeOperation=Collider2D.CompositeOperation.Merge;
        collider.extrusionFactor=.001f;
        var cells=activeV15.cells.ToArray();
        SetV15Tiles(map,cells,v15Assets.solid);
        collider.ProcessTilemapChanges();
        composite.GenerateGeometry();
        composite.generationType=CompositeCollider2D.GenerationType.Synchronous;

        var art=new GameObject("Terrain Visual Tilemap");
        art.transform.SetParent(grid.transform,false);
        art.transform.localPosition=Vector3.forward;
        var visual=art.AddComponent<Tilemap>();
        var renderer=art.AddComponent<TilemapRenderer>();
        var oldRenderer=tilemap.GetComponent<TilemapRenderer>();
        if(oldRenderer) renderer.sortingLayerID=oldRenderer.sortingLayerID;
        renderer.sortingOrder=-10;
        if(!UseThemedTerrain || !PatchnoteArt.ApplyTerrain(visual,cells,activeV15.roomSize,data.node,true))
            SetV15Tiles(visual,cells,v15Assets.visual);
        if(composite.pathCount==0) Debug.LogError("[V15 Main] Empty composite collider",this);

        // Same V14 templates as the editor preview, with stable room-scoped
        // reward IDs. The room renderer owns all props, even after clearing.
        foreach(var piece in activeV15.islands)
        {
            Vector3 origin=V15IslandOrigin(piece);
            foreach(var g in piece.island.groups)
            {
                if(g.module!="Storage" && !(g.module=="Camp" && g.enemies[1]=="Armored")) continue;
                string asset=g.module=="Camp"?"CampMain":"CampSupply";
                var prefab=Resources.Load<GameObject>("Structures/Camp/"+asset);
                Vector3 center=origin+new Vector3(g.x+g.width*.5f,g.yQ*.25f,0);
                if(ShowCampStructures && prefab)
                {
                    var propRoot=Instantiate(prefab,center,Quaternion.identity,v15Root.transform);
                    if(g.module=="Camp") PatchVfx.Play("Camp",center,propRoot.transform,0f,true);
                }
                if(g.module!="Storage") continue;
                for(int j=-1;j<=1;j++)
                {
                    int rewardId=100000+piece.slot.id*10000+g.index*10+j+1;
                    if(data.collectedRewardIds.Contains(rewardId)) continue;
                    var box=new GameObject(j==0?"Chest":"Breakable");
                    box.transform.SetParent(v15Root.transform,false);
                    box.transform.position=center+new Vector3(j*2,.55f,-.3f);
                    if(j==0) PatchVfx.Play("Chest",box.transform.position,box.transform,0f,true);
                    var prop=box.AddComponent<V141Storage>();
                    prop.roomData=data;prop.rewardId=rewardId;prop.chest=j==0;
                    var sprite=box.AddComponent<SpriteRenderer>();
                    sprite.sprite=Resources.Load<Sprite>("Structures/Camp/Art/Crate");
                    if(sprite.sprite) box.transform.localScale=Vector3.one/Mathf.Max(.01f,sprite.sprite.bounds.size.x);
                    sprite.color=j==0?Color.yellow:Color.white;
                    sprite.sortingOrder=-1;
                    if(j!=0)
                    {
                        box.AddComponent<BoxCollider2D>().isTrigger=true;
                        box.AddComponent<EnemyLife>();
                    }
                    v15Storage.Add(prop);
                }
            }
        }
        Physics2D.SyncTransforms();
    }

    static void SetV15Tiles(Tilemap map,Vector3Int[] cells,Tile tile)
    {
        var values=new TileBase[cells.Length];
        for(int i=0;i<values.Length;i++) values[i]=tile;
        map.SetTiles(cells,values);
    }

    public Vector3 V15IslandOrigin(V15RoomLayout.IslandPlacement piece)=>
        v15Origin+new Vector3(piece.offsetQ.x,piece.offsetQ.y*.25f,0);

    public void BindV15Player(Playercontroller hero)
    {
        if(activeV15==null || !hero) return;
        v15Recovery=hero.transform.position;
        foreach(var prop in v15Storage) if(prop) prop.hero=hero.transform;
    }

    public void RecoverV15Player(Playercontroller hero)
    {
        if(activeV15==null || !hero || hero.transform.position.y>=v15Origin.y-1f) return;
        var body=hero.GetComponent<Rigidbody2D>();
        float speed=body?Mathf.Max(0,-body.linearVelocity.y):0;
        var impact=hero.GetComponent<FallDamage2D>();
        if(impact) impact.ApplyFallImpact(speed);
        var health=hero.GetComponentInChildren<IDamagable>();
        if(health && health.IsDead) return;
        hero.TeleportForRoomTransition(v15Recovery);
    }

    // Start/boss/legacy fallback continue using the original one-unit
    // collision grid. This separate render-only grid subdivides each tile
    // into four quarter-height colored strips. It never changes physics.
    public void ApplyLegacyTerrainArt(MapTree.Node node)
    {
        if(activeV15!=null || !UseThemedTerrain || legacyArtRoot || !tilemap ||
            !PatchnoteArt.TerrainReady) return;
        var oldRenderer=tilemap.GetComponent<TilemapRenderer>();
        if(!oldRenderer) return;
        var cells=new List<Vector3Int>();
        tilemap.CompressBounds();
        var bounds=tilemap.cellBounds;
        foreach(var pos in bounds.allPositionsWithin)
        {
            if(!tilemap.HasTile(pos)) continue;
            for(int q=0;q<4;q++) cells.Add(new Vector3Int(pos.x,pos.y*4+q,0));
        }
        if(cells.Count==0) return;
        legacyArtRoot=new GameObject("Legacy Terrain Art");
        legacyArtRoot.transform.position=tilemap.CellToWorld(Vector3Int.zero);
        var grid=legacyArtRoot.AddComponent<Grid>();
        grid.cellSize=new Vector3(1,.25f,1);
        var art=new GameObject("Quarter Tile Visuals");
        art.transform.SetParent(grid.transform,false);
        var visual=art.AddComponent<Tilemap>();
        var renderer=art.AddComponent<TilemapRenderer>();
        renderer.sortingLayerID=oldRenderer.sortingLayerID;
        renderer.sortingOrder=oldRenderer.sortingOrder;
        if(!PatchnoteArt.ApplyTerrain(visual,cells.ToArray(),Mapsize,node,true))
        {
            Destroy(legacyArtRoot);legacyArtRoot=null;
            return;
        }
        legacyRendererWasEnabled=oldRenderer.enabled;
        oldRenderer.enabled=false;
    }

    void ClearV15Terrain()
    {
        if(legacyArtRoot)
        {
            legacyArtRoot.SetActive(false);
            Destroy(legacyArtRoot);
            legacyArtRoot=null;
            if(tilemap)
            {
                var renderer=tilemap.GetComponent<TilemapRenderer>();
                if(renderer) renderer.enabled=legacyRendererWasEnabled;
            }
        }
        activeV15=null;
        v15Storage.Clear();
        if(!v15Root) return;
        v15Root.SetActive(false);
        Destroy(v15Root);
        v15Root=null;
    }
}

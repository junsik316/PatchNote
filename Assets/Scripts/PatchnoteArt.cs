using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Tilemaps;

// Art-only resources. Never used for collisions or gameplay RNG.
public static class PatchnoteArt
{
    const string Root="PatchNoteArt/";
    static Material material;
    public static Material Unlit
    {
        get
        {
            if(!material)
            {
                var shader=Shader.Find("Universal Render Pipeline/2D/Sprite-Unlit-Default");
                if(!shader) shader=Shader.Find("Sprites/Default");
                if(shader) material=new Material(shader){name="PatchNote Art Unlit"};
            }
            return material;
        }
    }
    public static Texture2D Texture(string name)=>Resources.Load<Texture2D>(Root+name);
    public static TextAsset Text(string name)=>Resources.Load<TextAsset>(Root+name);
    public static Sprite FullSprite(Texture2D texture)
    {
        if(!texture) return null;
        return Sprite.Create(texture,new Rect(0,0,texture.width,texture.height),
            new Vector2(.5f,.5f),32,0,SpriteMeshType.FullRect);
    }

    // The original Magic Cliffs atlas is 928x320. Every sample is an
    // opaque 32x8 pixel slice: 32 PPU => exactly 1 x .25 world units.
    // Atlas coordinates below are measured from its image's top-left.
    static readonly Vector2Int[] cliffRects={
        new Vector2Int(192,192),new Vector2Int(304,192), // grass top
        new Vector2Int(48,192),new Vector2Int(512,192), // grass edges
        new Vector2Int(192,200),new Vector2Int(304,200), // roots
        new Vector2Int(48,224),new Vector2Int(48,232),   // exposed left
        new Vector2Int(512,224),new Vector2Int(512,232), // exposed right
        new Vector2Int(688,48),new Vector2Int(688,64),  // exposed underside
        new Vector2Int(192,240),new Vector2Int(240,240),
        new Vector2Int(256,248),new Vector2Int(96,240),  // interior
        new Vector2Int(704,72),new Vector2Int(704,80)    // bare rock tops
    };
    static Tile[] terrainTiles;
    public static bool TerrainReady
    {
        get
        {
            if(terrainTiles!=null && terrainTiles[0]) return true;
            var texture=Texture("Terrain/Cliffs");
            if(!texture || texture.width!=928 || texture.height!=320) return false;
            terrainTiles=new Tile[cliffRects.Length];
            for(int i=0;i<cliffRects.Length;i++)
            {
                Vector2Int p=cliffRects[i];
                var sprite=Sprite.Create(texture,new Rect(p.x,texture.height-p.y-8,32,8),
                    new Vector2(.5f,.5f),32,0,SpriteMeshType.FullRect);
                var tile=ScriptableObject.CreateInstance<Tile>();
                tile.name="Cliff quarter "+i;
                tile.sprite=sprite;
                tile.colliderType=Tile.ColliderType.None;
                terrainTiles[i]=tile;
            }
            return true;
        }
    }

    public static int TerrainIndex(Vector3Int c,HashSet<Vector3Int> occupied,
        bool rockOnly,bool boundary,int seed)
    {
        bool above=occupied.Contains(c+Vector3Int.up);
        bool below=occupied.Contains(c+Vector3Int.down);
        bool left=occupied.Contains(c+Vector3Int.left);
        bool right=occupied.Contains(c+Vector3Int.right);
        // Stable visual variation; no UnityEngine.Random consumption.
        uint h=unchecked((uint)(seed^(c.x*73856093)^(c.y*19349663)));
        h^=h>>16;h*=0x7feb352d;h^=h>>15;
        int v=(int)(h&1);
        if(!above)
        {
            if(rockOnly || boundary) return 16+v;
            return !left?2:!right?3:v;
        }
        if(!below) return 10+v;
        if(!rockOnly && !boundary && !occupied.Contains(c+Vector3Int.up*2)) return 4+v;
        if(!left) return 6+v;
        if(!right) return 8+v;
        return 12+(h%11==0?1:h%17==0?2:h%23==0?3:0);
    }

    // The caller supplies the very same cells as its collision map.
    // Only the visual Tilemap is changed.
    public static bool ApplyTerrain(Tilemap map,Vector3Int[] cells,Vector2Int size,
        MapTree.Node node,bool boundaryWalls)
    {
        if(!map || !TerrainReady) return false;
        var occupied=new HashSet<Vector3Int>(cells);
        var tiles=new TileBase[cells.Length];
        bool rockOnly=node!=null && (node.type==MapTree.NodeType.elite || node.type==MapTree.NodeType.boss);
        int seed=node!=null?node.roomSeed:0;
        for(int i=0;i<cells.Length;i++)
        {
            var c=cells[i];
            bool boundary=boundaryWalls && (c.x<=0 || c.x>=size.x-1 || c.y>=size.y*4-1);
            tiles[i]=terrainTiles[TerrainIndex(c,occupied,rockOnly,boundary,seed)];
        }
        map.SetTiles(cells,tiles);
        var renderer=map.GetComponent<TilemapRenderer>();
        if(renderer && Unlit) renderer.sharedMaterial=Unlit;
        return true;
    }
}

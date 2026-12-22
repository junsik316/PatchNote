using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using UnityEngine.Tilemaps;

public static class PatchnoteArtChecks
{
    [MenuItem("PatchNote/Art Integration Checks")]
    public static void Run()
    {
        Require(PatchnoteArt.TerrainReady,"Cliff atlas missing or resized");
        Require(PatchnoteEnemyVisual.AssetsReady(),"Enemy clips missing or resized");
        foreach(string key in new[]{"sky","clouds","sea","far-grounds"})
            Require(PatchnoteArt.Texture("Sky/"+key)!=null,"Missing sky layer "+key);
        var root=new GameObject("Temporary Art Check");
        try
        {
            var grid=root.AddComponent<Grid>();
            grid.cellSize=new Vector3(1,.25f,1);
            var child=new GameObject("Visual Only");
            child.transform.SetParent(root.transform,false);
            var map=child.AddComponent<Tilemap>();
            child.AddComponent<TilemapRenderer>();
            var cells=new[]{new Vector3Int(0,0,0),new Vector3Int(0,1,0),
                new Vector3Int(1,0,0),new Vector3Int(1,1,0),new Vector3Int(1,2,0)};
            Require(PatchnoteArt.ApplyTerrain(map,cells,new Vector2Int(10,10),null,false),"Terrain import");
            var occupied=new HashSet<Vector3Int>(cells);
            foreach(var pos in cells)
            {
                var tile=map.GetTile<Tile>(pos);
                Require(tile && tile.sprite && tile.colliderType==Tile.ColliderType.None,"Visual tile collider");
                Require(Mathf.Abs(tile.sprite.bounds.size.x-1)<.0001f &&
                    Mathf.Abs(tile.sprite.bounds.size.y-.25f)<.0001f,"Wrong sprite world size");
                int a=PatchnoteArt.TerrainIndex(pos,occupied,false,false,7);
                int b=PatchnoteArt.TerrainIndex(pos,occupied,false,false,7);
                Require(a==b,"Unstable art selection");
            }
            Require(!map.HasTile(new Vector3Int(0,2,0)),"Art filled empty quarter cell");
            Require(child.GetComponent<Collider2D>()==null,"Visual-only grid has a collider");
        }
        finally {UnityEngine.Object.DestroyImmediate(root);}
        Debug.Log("[PatchNote Art] PASS texture imports, 11 enemy roles, sky layers and 0.25 visual grid.");
    }
    static void Require(bool condition,string message)
    {
        if(!condition) throw new InvalidOperationException("[PatchNote Art] "+message);
    }
}

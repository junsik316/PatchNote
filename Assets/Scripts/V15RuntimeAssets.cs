using UnityEngine;
using UnityEngine.Tilemaps;

// Serialized references make the preview assets available in player builds
// without AssetDatabase, moving prefabs, or duplicating gameplay profiles.
public sealed class V15RuntimeAssets : ScriptableObject
{
    public Tile solid;
    public Tile visual;
    public GameObject[] roster;
    public V144Rock pressurePrefab;
    public bool Ready
    {
        get
        {
            if(!solid || solid.colliderType!=Tile.ColliderType.Grid ||
                !visual || !visual.sprite || visual.colliderType!=Tile.ColliderType.None ||
                roster==null || roster.Length!=V141Battle.Types.Length) return false;
            foreach(var prefab in roster) if(!prefab) return false;
            return true;
        }
    }
}

using UnityEngine;
using UnityEngine.Tilemaps;

// Visual modules for the existing two-platform Camp structure.
// The terrain generator owns solid tiles, reachability and encounter slots.
// All positions below are in tile-local units, not player-physics units.
public static class CampStructureTemplate
{
    public const string Kind = "Camp";
    public const string MainResource = "Structures/Camp/CampMain";
    public const string SupplyResource = "Structures/Camp/CampSupply";
    public const int MainMinWidth = 10;
    public const int SupplyMinWidth = 6;

    // parent must have an identity local transform under the tilemap.
    // Nothing consumes the global random stream: the saved structure group
    // identifies the two pads even after gravity-dependent terrain is rebuilt.
    public static bool TrySpawn(Tilemap tilemap, Transform parent,
        RoomMaker.Platform anchor, RoomMaker.Platform supply)
    {
        if (tilemap == null || parent == null || anchor == null || supply == null ||
            anchor.structureKind != Kind || anchor.structureGroup <= 0 ||
            anchor.structureGroup != supply.structureGroup || anchor == supply ||
            anchor.width < MainMinWidth || supply.width < SupplyMinWidth)
            return false;

        GameObject main = Resources.Load<GameObject>(MainResource);
        GameObject secondary = Resources.Load<GameObject>(SupplyResource);
        if (main == null || secondary == null)
        {
            Debug.LogWarning("CampStructureTemplate: missing CampMain or CampSupply prefab.", tilemap);
            return false;
        }

        // The standard RoomMaker grid is rectangular. Read its cell dimensions
        // rather than assuming one tile equals one world unit.
        Vector3 origin = tilemap.CellToLocal(Vector3Int.zero);
        float cellWidth = Mathf.Abs(tilemap.CellToLocal(Vector3Int.right).x - origin.x);
        float cellHeight = Mathf.Abs(tilemap.CellToLocal(Vector3Int.up).y - origin.y);
        if (cellWidth <= 0f || cellHeight <= 0f) return false;

        GameObject group = new GameObject("Camp_" + anchor.structureGroup);
        group.transform.SetParent(parent, false);
        float direction = supply.position.x < anchor.position.x ? -1f : 1f;
        Vector3 scale = new Vector3(direction * cellWidth, cellHeight, 1f);
        SpawnModule(main, group.transform, tilemap, anchor.Bounds, scale);
        SpawnModule(secondary, group.transform, tilemap, supply.Bounds, scale);
        return true;
    }

    private static void SpawnModule(GameObject prefab, Transform parent,
        Tilemap tilemap, RectInt bounds, Vector3 scale)
    {
        GameObject instance = Object.Instantiate(prefab, parent, false);
        instance.name = prefab.name;
        // Bounds.yMax is the first cell above the solid top. Using the
        // actual bounds midpoint also handles even-width platforms correctly.
        instance.transform.localPosition = tilemap.CellToLocalInterpolated(
            new Vector3((bounds.xMin + bounds.xMax) * 0.5f, bounds.yMax, 0f));
        instance.transform.localScale = scale;
        // Prefabs themselves use the default sorting layer, order -2,
        // behind the player's and enemies' order 0 renderers.
    }
}

using System;
using UnityEditor;
using UnityEngine;
using UnityEngine.Tilemaps;

public static class CampTemplateChecks
{
    [MenuItem("PatchNote/Diagnostics/Check camp template")]
    public static void Check()
    {
        if (Application.isPlaying)
            throw new InvalidOperationException("Run outside Play Mode.");

        GameObject root = new GameObject("Camp check (temporary)", typeof(Grid));
        try
        {
            root.GetComponent<Grid>().cellSize = new Vector3(0.75f, 1.25f, 1f);
            var mapObject = new GameObject("Tilemap", typeof(Tilemap));
            mapObject.transform.SetParent(root.transform, false);
            Tilemap map = mapObject.GetComponent<Tilemap>();
            var anchor = MakePlatform(12, 8, CampStructureTemplate.MainMinWidth);
            anchor.structureKind = CampStructureTemplate.Kind;

            // A minimum-size camp in both orientations, including a
            // different support height and non-unit tile size.
            foreach (int direction in new[] { 1, -1 })
            {
                var supply = MakePlatform(12 + direction * 12, 10,
                    CampStructureTemplate.SupplyMinWidth);
                var container = new GameObject("Camp visuals");
                container.transform.SetParent(map.transform, false);
                UnityEngine.Random.State before = UnityEngine.Random.state;
                Require(CampStructureTemplate.TrySpawn(map, container.transform, anchor, supply),
                    "Could not instantiate the two camp modules.");
                Require(UnityEngine.Random.state.Equals(before), "Camp modified ambient RNG.");
                Require(container.transform.childCount == 1, "Expected one group.");
                Transform group = container.transform.GetChild(0);
                Require(group.childCount == 2, "Expected main and supply modules.");
                CheckModule(map, group.GetChild(0), anchor, direction, 5);
                CheckModule(map, group.GetChild(1), supply, direction, 3);
                Require(container.GetComponentsInChildren<Collider2D>(true).Length == 0 &&
                    container.GetComponentsInChildren<Rigidbody2D>(true).Length == 0,
                    "Visual modules unexpectedly add physics.");
                UnityEngine.Object.DestroyImmediate(container);
            }

            Debug.Log("[CampTemplateChecks] PASS: prefab references, minimum pad sizes, "
                + "both orientations, sorting, grid alignment and RNG isolation.");
        }
        finally { UnityEngine.Object.DestroyImmediate(root); }
    }

    private static RoomMaker.Platform MakePlatform(int x, int y, int width)
    {
        return new RoomMaker.Platform(new Vector2Int(x, y), width,
            RoomMaker.Platform.PlatformType.Normal, 3) { structureGroup = 1 };
    }

    private static void CheckModule(Tilemap map, Transform module,
        RoomMaker.Platform p, int direction, int expectedSprites)
    {
        RectInt rect = p.Bounds;
        Vector3 left = map.CellToWorld(new Vector3Int(rect.xMin, rect.yMax, 0));
        Vector3 right = map.CellToWorld(new Vector3Int(rect.xMax, rect.yMax, 0));
        float tolerance = 0.01f;
        Require(Mathf.Abs(module.position.x - (left.x + right.x) * 0.5f) < tolerance &&
            Mathf.Abs(module.position.y - left.y) < tolerance,
            "Module origin does not match the pad's top.");
        Require(Mathf.Sign(module.localScale.x) == direction, "Incorrect camp orientation.");
        SpriteRenderer[] renderers = module.GetComponentsInChildren<SpriteRenderer>(true);
        Require(renderers.Length == expectedSprites, "Missing camp props.");
        foreach (SpriteRenderer renderer in renderers)
        {
            Require(renderer.sprite != null, "Unresolved sprite on " + renderer.name);
            Require(renderer.sortingLayerID == 0 && renderer.sortingOrder < 0,
                "Prop is not behind default-layer actors.");
            Require(renderer.bounds.min.x >= left.x - tolerance &&
                renderer.bounds.max.x <= right.x + tolerance &&
                Mathf.Abs(renderer.bounds.min.y - left.y) < tolerance &&
                renderer.bounds.max.y <= left.y + 3f * 1.25f + tolerance,
                "Prop leaves its minimum pad clearance: " + renderer.name);
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException("[CampTemplateChecks] " + message);
    }
}

using System.Collections.Generic;

// A route is guidance, not permission to move or teleport. Store actual
// ordered edges (not just a set of selected rooms) on the current stage.
public sealed class MapRoutePlanner
{
    private readonly List<MapTree.Node> nodes = new List<MapTree.Node>();
    public IReadOnlyList<MapTree.Node> Nodes => nodes;
    public MapTree.Node Next => nodes.Count > 1 ? nodes[1] : null;

    public void Reset(MapTree.Node current)
    {
        nodes.Clear();
        if (current != null) nodes.Add(current);
    }

    public bool Select(MapTree.Node current, MapTree.Node selected)
    {
        if (current == null || selected == null) return false;
        if (nodes.Count == 0 || nodes[0] != current) Reset(current);
        int existing = nodes.IndexOf(selected);
        if (existing >= 0)
        {
            int remove = nodes.Count - existing - 1;
            if (remove == 0) return false;
            nodes.RemoveRange(existing + 1, remove);
            return true;
        }
        MapTree.Node tail = nodes[nodes.Count - 1];
        if (tail.type == MapTree.NodeType.boss || !tail.connections.Contains(selected))
            return false;
        nodes.Add(selected);
        return true;
    }

    public static bool IsConsecutiveEdge(IReadOnlyList<MapTree.Node> route, MapTree.Node a, MapTree.Node b)
    {
        if (route == null) return false;
        for (int i = 1; i < route.Count; i++)
            if ((route[i - 1] == a && route[i] == b) ||
                (route[i - 1] == b && route[i] == a)) return true;
        return false;
    }

    public void Arrive(MapTree.Node current)
    {
        int index = nodes.IndexOf(current);
        // Arrival at a later reserved room consumes the traversed prefix.
        // An unplanned detour ends the old route; never prevent door travel.
        if (index < 0) Reset(current);
        else if (index > 0) nodes.RemoveRange(0, index);
    }
}

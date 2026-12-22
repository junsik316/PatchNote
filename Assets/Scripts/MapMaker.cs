using System.Collections.Generic;
using UnityEngine;

// 노드의 지도 좌표 계산 및 지도 UI 생성 담당
public class MapMaker : MonoBehaviour
{
    [Header("UI 설정")]
    public GameObject nodePrefab;
    public RectTransform nodeContainer;

    [Header("원형 맵 설정")]
    public float circleRadius = 450f;
    public float loopSpacing = 900f;

    [Header("가지 설정")]
    public float branchSpacing = 150f;
    public float branchSpreadAngle = 30f;

    [Header("지도 설정")]
    public float mapPadding = 100f;

    [Header("간선 설정")]
    public GameObject linePrefab;
    public float lineThickness = 5f;

    [Header("노드 간격 설정")]
    [Min(1f)] public float minNodeDistance = 120f;
    [Min(1)] public int spacingIterations = 40;

    private RectTransform lineContainer;

    [Header("연결 하이라이트")]
    public Color hoveredNodeColor = new Color(1f, 0.85f, 0.35f);
    public Color connectedNodeColor = new Color(0.45f, 0.88f, 1f);
    public Color hoveredLineColor = new Color(1f, 0.85f, 0.35f);
    [Range(0.05f, 1f)] public float unrelatedOpacity = 0.3f;
    [Min(1f)] public float highlightedLineWidthMultiplier = 1.8f;

    [Header("문 목적지 하이라이트")]
    public Color doorPreviewNodeColor =
    new Color(0.35f, 1f, 0.65f);

    public Color doorPreviewLineColor =
        new Color(0.35f, 1f, 0.65f);

    private MapTree.Node doorPreviewNode;
    private bool fullMapMode;

    public void SetFullMapMode(bool open)
    {
        fullMapMode = open;
        RefreshHighlight();
    }

    [Header("Reserved route")]
    public Color reservedRouteColor = new Color(0.30f, 0.90f, 1f);
    [Min(1f)] public float reservedLineWidthMultiplier = 2.4f;
    private readonly List<MapTree.Node> reservedRoute = new List<MapTree.Node>();
    private readonly Dictionary<MapTree.Node, int> reservedOrder = new Dictionary<MapTree.Node, int>();

    public void SetReservedRoute(IReadOnlyList<MapTree.Node> route)
    {
        reservedRoute.Clear();
        reservedOrder.Clear();
        if (route != null)
        {
            for (int i = 0; i < route.Count; i++)
            {
                reservedRoute.Add(route[i]);
                if (i > 0) reservedOrder[route[i]] = i;
            }
        }
        RefreshHighlight();
    }

    private bool IsReservedEdge(MapTree.Node a, MapTree.Node b)
    {
        return MapRoutePlanner.IsConsecutiveEdge(reservedRoute, a, b);
    }


    private readonly Dictionary<MapTree.Node, NodeUI> nodeViews =
        new Dictionary<MapTree.Node, NodeUI>();

    private readonly List<MapConnection> lineViews =
        new List<MapConnection>();

    private MapTree.Node hoveredNode;

    private struct MapConnection
    {
        public MapTree.Node a;
        public MapTree.Node b;
        public MapLine line;

        public MapConnection(MapTree.Node a, MapTree.Node b, MapLine line)
        {
            this.a = a;
            this.b = b;
            this.line = line;
        }
    }

    private Dictionary<MapTree.Node, RectTransform> nodeUIDictionary
        = new Dictionary<MapTree.Node, RectTransform>();

    private Dictionary<MapTree.Node, Vector2> positions
        = new Dictionary<MapTree.Node, Vector2>();

    // DFS의 역방향 간선 하나마다 하나의 기본 루프를 저장한다.
    private List<List<MapTree.Node>> loops = new List<List<MapTree.Node>>();

    private Dictionary<MapTree.Node, MapTree.Node> parents
        = new Dictionary<MapTree.Node, MapTree.Node>();

    private Dictionary<MapTree.Node, int> depths
        = new Dictionary<MapTree.Node, int>();

    private HashSet<MapTree.Node> visited
        = new HashSet<MapTree.Node>();

    private HashSet<MapTree.Node> loopNodes
        = new HashSet<MapTree.Node>();

    private int loopCount;
    private MapTree.Node excludedStartNode;

    // 실제 UI는 RenderTexture 안에 그려지므로 마우스 이벤트 대신
    // 지도 카메라의 뷰포트 광선으로 노드의 RectTransform을 검사한다.
    public MapTree.Node GetNodeAtViewportPoint(
        Camera mapCamera, Vector2 viewportPoint)
    {
        if (mapCamera == null ||
            viewportPoint.x < 0f || viewportPoint.x > 1f ||
            viewportPoint.y < 0f || viewportPoint.y > 1f)
            return null;

        Ray ray = mapCamera.ViewportPointToRay(
            new Vector3(viewportPoint.x, viewportPoint.y, 0f));

        MapTree.Node closestNode = null;
        float closestDistance = float.MaxValue;

        foreach (KeyValuePair<MapTree.Node, RectTransform> entry
            in nodeUIDictionary)
        {
            RectTransform rect = entry.Value;
            if (rect == null || !rect.gameObject.activeInHierarchy)
                continue;

            Plane plane = new Plane(rect.forward, rect.position);
            if (!plane.Raycast(ray, out float distance) || distance < 0f)
                continue;

            Vector3 hitPoint = ray.GetPoint(distance);
            Vector3 localPoint = rect.InverseTransformPoint(hitPoint);
            if (!rect.rect.Contains(new Vector2(localPoint.x, localPoint.y)))
                continue;

            float centerDistance = (hitPoint - rect.position).sqrMagnitude;
            if (centerDistance < closestDistance)
            {
                closestDistance = centerDistance;
                closestNode = entry.Key;
            }
        }

        return closestNode;
    }

    // 선택한 방, 직접 연결된 방과 간선만 강조한다.
    public void SetHoveredNode(MapTree.Node node)
    {
        if (node != null && !nodeViews.ContainsKey(node))
            node = null;

        if (hoveredNode == node)
            return;

        hoveredNode = node;
        RefreshHighlight();
    }

    public void SetDoorPreviewNode(MapTree.Node node)
    {
        if (node != null && !nodeViews.ContainsKey(node))
            node = null;

        if (doorPreviewNode == node)
            return;

        doorPreviewNode = node;
        RefreshHighlight();
    }

    private void RefreshHighlight()
    {
        // Physical door preview remains in the small map; while the full map
        // is open, mouse hover must not be masked by the nearby door.
        bool showDoorPreview = !fullMapMode && doorPreviewNode != null;
        MapTree.Node selected = showDoorPreview ? doorPreviewNode : hoveredNode;
        bool active = selected != null;
        Color nodeColor = showDoorPreview ? doorPreviewNodeColor : hoveredNodeColor;
        Color lineColor = showDoorPreview ? doorPreviewLineColor : hoveredLineColor;

        foreach (KeyValuePair<MapTree.Node, NodeUI> entry in nodeViews)
        {
            if (entry.Value == null)
                continue;

            bool isSelected = active && entry.Key == selected;
            bool isConnected = active &&
                selected.connections.Contains(entry.Key);

            reservedOrder.TryGetValue(entry.Key, out int routeOrder);
            entry.Value.SetRouteState(routeOrder, reservedRouteColor);
            entry.Value.SetHoverState(
                isSelected,
                isConnected,
                active,
                nodeColor,
                connectedNodeColor,
                unrelatedOpacity);
        }

        foreach (MapConnection edge in lineViews)
        {
            if (edge.line == null)
                continue;

            bool isConnected = active &&
                (edge.a == selected || edge.b == selected);

            // Persistent reserved edges remain visible during transient hover.
            if (IsReservedEdge(edge.a, edge.b))
            {
                edge.line.SetHoverState(true, true, reservedRouteColor, 1f,
                    reservedLineWidthMultiplier);
                continue;
            }
            edge.line.SetHoverState(
                active,
                isConnected,
                lineColor,
                unrelatedOpacity,
                highlightedLineWidthMultiplier);
        }
    }

    // =========================================================
    // 전체 맵 UI 생성
    // =========================================================

    public void GenerateMapUI(List<MapTree.Node> nodes, MapTree.Node startNode)
    {
        // Use ink colors even for scenes serialized with the old light tints.
        hoveredNodeColor = hoveredLineColor = new Color32(157, 58, 11, 255);
        connectedNodeColor = new Color32(81, 62, 124, 255);
        doorPreviewNodeColor = doorPreviewLineColor = new Color32(30, 103, 62, 255);
        reservedRouteColor = new Color32(13, 85, 107, 255);
        if (nodes == null || startNode == null)
        {
            Debug.LogError("맵 노드 또는 시작 노드가 없습니다.");
            return;
        }

        if (nodePrefab == null || nodeContainer == null)
        {
            Debug.LogError("노드 프리팹 또는 노드 컨테이너가 없습니다.");
            return;
        }

        if (!nodes.Contains(startNode))
        {
            Debug.LogError("시작 노드가 노드 목록에 포함되어 있지 않습니다.");
            return;
        }

        for (int i = nodeContainer.childCount - 1; i >= 0; i--)
        {
            GameObject old = nodeContainer.GetChild(i).gameObject;
            old.SetActive(false);
            Destroy(old);
        }
        nodeContainer.localScale = Vector3.one;

        nodeUIDictionary.Clear();
        nodeViews.Clear();
        lineViews.Clear();
        reservedRoute.Clear();
        reservedOrder.Clear();

        hoveredNode = null;
        doorPreviewNode = null; // 새 스테이지에서 이전 강조 제거

        lineContainer = null;

        CalculateMapPositions(nodes, startNode);
        SetMapSize(nodes);

        foreach (MapTree.Node node in nodes)
        {
            GameObject obj = Instantiate(nodePrefab, nodeContainer);
            SetLayerRecursively(obj.transform, nodeContainer.gameObject.layer);

            RectTransform rect = obj.GetComponent<RectTransform>();
            if (rect == null)
            {
                Debug.LogError("노드 프리팹에 RectTransform이 없습니다.");
                Destroy(obj);
                continue;
            }

            rect.anchoredPosition = node.mapPosition;

            NodeUI nodeUI = obj.GetComponent<NodeUI>();
            if (nodeUI != null)
            {
                nodeUI.SetNode(node);
                nodeUIDictionary[node] = rect;
                nodeViews[node] = nodeUI;
            }
            else
            {
                Debug.LogError("노드 프리팹에 NodeUI 컴포넌트가 없습니다.");
            }
        }

        GenerateLines(nodes);
        RefreshHighlight();
    }

    // =========================================================
    // 전체 좌표 계산
    // =========================================================

    private void CalculateMapPositions(
        List<MapTree.Node> nodes,
        MapTree.Node startNode)
    {
        positions.Clear();
        loops.Clear();
        parents.Clear();
        depths.Clear();
        visited.Clear();
        loopNodes.Clear();

        // 시작 노드는 루프 바깥에 고정한다.
        excludedStartNode = startNode;
        positions[startNode] = Vector2.zero;
        parents[startNode] = null;
        depths[startNode] = 0;

        // 시작 노드 자체를 루프에 포함하지 않고 탐색한다.
        visited.Add(startNode);

        foreach (MapTree.Node next in startNode.connections)
        {
            if (next == null || visited.Contains(next))
                continue;

            parents[next] = startNode;
            depths[next] = 1;
            FindLoops(next, startNode);
        }

        // 시작 노드와 연결되지 않은 그래프가 있다면 별도로 탐색한다.
        foreach (MapTree.Node node in nodes)
        {
            if (visited.Contains(node))
                continue;

            parents[node] = null;
            depths[node] = 0;
            FindLoops(node, null);
        }

        // 일반 노드들의 위치 계산
        PlaceAllLoops(startNode);
        PlaceBranches(nodes, startNode);

        // 일반 노드 간 겹침 해결
        ResolveNodeOverlaps(nodes, startNode);

        // 마지막으로 보스 노드를 지도 끝에 배치
        PlaceBossAtEnd(nodes);

        

        // Recenter the actual node extents. The fixed-size parent RectTransform
        // is not a valid bound for a generated (possibly asymmetric) graph.
        Vector2 min = new Vector2(float.PositiveInfinity, float.PositiveInfinity);
        Vector2 max = new Vector2(float.NegativeInfinity, float.NegativeInfinity);
        foreach (MapTree.Node node in nodes)
        {
            min = Vector2.Min(min, positions[node]);
            max = Vector2.Max(max, positions[node]);
        }
        Vector2 center = (min + max) * 0.5f;
        foreach (MapTree.Node node in nodes)
        {
            positions[node] -= center;
            node.mapPosition = positions[node];
        }
    }

    // 모든 일반 노드의 배치 이후 보스는 오른쪽 끝에 놓는다.
    // 간선 UI는 GenerateLines에서 최종 좌표로 그리므로 연결은 유지된다.
    private void PlaceBossAtEnd(List<MapTree.Node> nodes)
    {
        MapTree.Node boss = null;
        float maxX = float.NegativeInfinity;

        foreach (MapTree.Node node in nodes)
        {
            if (node.type == MapTree.NodeType.boss)
            {
                boss = node;
                continue;
            }

            if (positions.TryGetValue(node, out Vector2 position))
                maxX = Mathf.Max(maxX, position.x);
        }

        if (boss == null || float.IsNegativeInfinity(maxX))
            return;

        float y = 0f;
        if (boss.connections.Count > 0 &&
            positions.TryGetValue(boss.connections[0], out Vector2 lastPos))
            y = lastPos.y;

        positions[boss] = new Vector2(
            maxX + Mathf.Max(branchSpacing, minNodeDistance),
            y);
    }

    // =========================================================
    // 루프 탐색
    // DFS 기반 기본 루프 추출
    // =========================================================

    private void FindLoops(MapTree.Node node, MapTree.Node parent)
    {
        visited.Add(node);

        foreach (MapTree.Node next in node.connections)
        {
            if (next == null || next == parent || next == excludedStartNode)
                continue;

            if (!visited.Contains(next))
            {
                parents[next] = node;
                depths[next] = depths[node] + 1;
                FindLoops(next, node);
            }
            else if (depths.ContainsKey(next) &&
                     depths[next] < depths[node])
            {
                // 현재 노드에서 조상 노드까지의 경로가 하나의 루프가 된다.
                List<MapTree.Node> loop = BuildLoop(node, next);

                if (loop.Count >= 3)
                {
                    loops.Add(loop);

                    foreach (MapTree.Node loopNode in loop)
                        loopNodes.Add(loopNode);
                }
            }
        }
    }

    private List<MapTree.Node> BuildLoop(
        MapTree.Node node,
        MapTree.Node ancestor)
    {
        List<MapTree.Node> loop = new List<MapTree.Node>();

        MapTree.Node current = node;
        loop.Add(current);

        while (current != null && current != ancestor)
        {
            if (!parents.TryGetValue(current, out current))
                break;

            if (current != null)
                loop.Add(current);
        }

        return loop;
    }

    // =========================================================
    // 루프별 원형 배치
    // =========================================================

    private void PlaceAllLoops(MapTree.Node startNode)
    {
        loopCount = 0;

        foreach (List<MapTree.Node> loop in loops)
        {
            if (loop.Count < 3)
                continue;

            // 이미 배치된 노드가 있다면 그 노드를 루프의 접점으로 사용한다.
            MapTree.Node anchor = null;

            foreach (MapTree.Node node in loop)
            {
                if (positions.ContainsKey(node))
                {
                    anchor = node;
                    break;
                }
            }

            if (anchor == null)
            {
                // 시작 노드와 떨어진 그래프의 루프는 별도 영역에 배치한다.
                anchor = loop[0];

                Vector2 offset = new Vector2(
                    loopSpacing * (loopCount + 1),
                    0f
                );

                positions[anchor] = offset;
            }

            Vector2 center;
            Vector2 direction;

            if (anchor == startNode)
            {
                // 시작 노드는 원 바깥에 두고 루프는 오른쪽에 배치한다.
                direction = Vector2.right;
            }
            else
            {
                // 루프가 공유하는 접점이 있으면 그 지점에서 바깥 방향으로 확장한다.
                direction = GetOutwardDirection(anchor, loop);
            }

            float radius = Mathf.Max(
                circleRadius,
                loop.Count * branchSpacing / (2f * Mathf.PI)
            );

            center = positions[anchor] + direction * radius;

            float anchorAngle = Mathf.Atan2(
                -direction.y,
                -direction.x
            );

            // 실제 접점(anchor)을 첫 번째로 옮겨 원의 시작점에 맞춘다.
            List<MapTree.Node> orderedLoop = new List<MapTree.Node>();
            orderedLoop.Add(anchor);

            foreach (MapTree.Node node in loop)
            {
                if (node != anchor)
                    orderedLoop.Add(node);
            }

            // 이 루프에 속한 노드만 원 둘레에 배치한다.
            for (int i = 1; i < orderedLoop.Count; i++)
            {
                MapTree.Node node = orderedLoop[i];

                // 다른 루프와 공유하는 노드는 한 번만 배치한다.
                if (positions.ContainsKey(node))
                    continue;

                float angle = anchorAngle +
                    2f * Mathf.PI * i / orderedLoop.Count;

                positions[node] = center + new Vector2(
                    Mathf.Cos(angle) * radius,
                    Mathf.Sin(angle) * radius
                );
            }

            loopCount++;
        }
    }

    private Vector2 GetOutwardDirection(
        MapTree.Node anchor,
        List<MapTree.Node> loop)
    {
        Vector2 average = Vector2.zero;
        int count = 0;

        foreach (MapTree.Node node in loop)
        {
            if (node == anchor || !positions.ContainsKey(node))
                continue;

            average += positions[node] - positions[anchor];
            count++;
        }

        if (count > 0 && average.sqrMagnitude > 0.001f)
            return (-average).normalized;

        return Vector2.right;
    }

    // =========================================================
    // 루프 바깥의 일반 노드 배치
    // =========================================================

    private void PlaceBranches(
        List<MapTree.Node> nodes,
        MapTree.Node startNode)
    {
        Queue<MapTree.Node> queue = new Queue<MapTree.Node>();
        HashSet<MapTree.Node> branchVisited = new HashSet<MapTree.Node>();

        queue.Enqueue(startNode);
        branchVisited.Add(startNode);

        // 이미 원에 배치된 루프 노드도 가지 탐색의 출발점으로 사용한다.
        foreach (MapTree.Node node in nodes)
        {
            if (loopNodes.Contains(node) && positions.ContainsKey(node))
            {
                queue.Enqueue(node);
                branchVisited.Add(node);
            }
        }

        while (queue.Count > 0)
        {
            MapTree.Node parent = queue.Dequeue();

            foreach (MapTree.Node next in parent.connections)
            {
                if (next == null || branchVisited.Contains(next))
                    continue;

                branchVisited.Add(next);

                // 루프 노드는 원형 배치 좌표를 유지한다.
                if (loopNodes.Contains(next))
                {
                    queue.Enqueue(next);
                    continue;
                }

                Vector2 direction = GetBranchDirection(parent, next);
                positions[next] = positions[parent] +
                    direction * branchSpacing;

                queue.Enqueue(next);
            }
        }

        // 그래프와 연결되지 않은 노드도 빠뜨리지 않는다.
        int isolatedIndex = 0;

        foreach (MapTree.Node node in nodes)
        {
            if (positions.ContainsKey(node))
                continue;

            positions[node] = new Vector2(
                loopSpacing * (loopCount + 1),
                isolatedIndex * branchSpacing
            );

            isolatedIndex++;
        }
    }

    private Vector2 GetBranchDirection(
        MapTree.Node parent,
        MapTree.Node child)
    {
        Vector2 direction = Vector2.right;

        if (loopNodes.Contains(parent))
        {
            // 루프에서 바깥쪽으로 가지가 뻗도록 한다.
            Vector2 center = Vector2.zero;
            int count = 0;

            foreach (MapTree.Node node in parent.connections)
            {
                if (positions.ContainsKey(node))
                {
                    center += positions[node];
                    count++;
                }
            }

            if (count > 0)
            {
                center /= count;
                direction = (positions[parent] - center).normalized;
            }
        }
        else if (parents.ContainsKey(parent) &&
                 parents[parent] != null &&
                 positions.ContainsKey(parents[parent]))
        {
            direction = (
                positions[parent] - positions[parents[parent]]
            ).normalized;
        }

        if (direction.sqrMagnitude < 0.001f)
            direction = Vector2.right;

        return RotateVector(direction, branchSpreadAngle);
    }

    // =========================================================
    // 벡터 회전
    // =========================================================

    private Vector2 RotateVector(Vector2 vector, float angle)
    {
        float radian = angle * Mathf.Deg2Rad;

        float x =
            vector.x * Mathf.Cos(radian) -
            vector.y * Mathf.Sin(radian);

        float y =
            vector.x * Mathf.Sin(radian) +
            vector.y * Mathf.Cos(radian);

        return new Vector2(x, y).normalized;
    }

    // =========================================================
    // 맵 크기 계산
    // =========================================================

    private void SetMapSize(List<MapTree.Node> nodes)
    {
        if (nodes.Count == 0)
            return;

        float minX = float.MaxValue;
        float maxX = float.MinValue;
        float minY = float.MaxValue;
        float maxY = float.MinValue;

        foreach (MapTree.Node node in nodes)
        {
            minX = Mathf.Min(minX, node.mapPosition.x);
            maxX = Mathf.Max(maxX, node.mapPosition.x);
            minY = Mathf.Min(minY, node.mapPosition.y);
            maxY = Mathf.Max(maxY, node.mapPosition.y);
        }

        nodeContainer.sizeDelta = new Vector2(
            maxX - minX + mapPadding * 2f,
            maxY - minY + mapPadding * 2f
        );
    }

    // =========================================================
    // 노드 UI 반환
    // =========================================================

    public RectTransform GetNodeUI(MapTree.Node node)
    {
        if (nodeUIDictionary.TryGetValue(node, out RectTransform rect))
            return rect;

        return null;
    }

    // =========================================================
    // 간선 생성
    // =========================================================

    private void GenerateLines(List<MapTree.Node> nodes)
    {
        if (linePrefab == null)
        {
            Debug.LogError("간선 프리팹이 지정되지 않았습니다.");
            return;
        }

        if (lineContainer != null)
            Destroy(lineContainer.gameObject);

        GameObject container = new GameObject(
            "LineContainer",
            typeof(RectTransform)
        );

        container.layer = nodeContainer.gameObject.layer;
        lineContainer = container.GetComponent<RectTransform>();
        lineContainer.SetParent(nodeContainer, false);
        lineContainer.anchorMin = Vector2.zero;
        lineContainer.anchorMax = Vector2.one;
        lineContainer.pivot = new Vector2(0.5f, 0.5f);
        lineContainer.offsetMin = Vector2.zero;
        lineContainer.offsetMax = Vector2.zero;

        for (int i = 0; i < nodes.Count; i++)
        {
            MapTree.Node node = nodes[i];

            foreach (MapTree.Node connected in node.connections)
            {
                int connectedIndex = nodes.IndexOf(connected);

                if (connectedIndex < 0 || i >= connectedIndex)
                    continue;

                RectTransform startUI = GetNodeUI(node);
                RectTransform endUI = GetNodeUI(connected);

                if (startUI == null || endUI == null)
                    continue;

                GameObject obj = Instantiate(linePrefab, lineContainer);
                SetLayerRecursively(obj.transform, nodeContainer.gameObject.layer);

                RectTransform lineRect = obj.GetComponent<RectTransform>();
                if (lineRect != null)
                {
                    lineRect.anchorMin = new Vector2(0.5f, 0.5f);
                    lineRect.anchorMax = new Vector2(0.5f, 0.5f);
                    lineRect.pivot = new Vector2(0.5f, 0.5f);
                }

                MapLine line = obj.GetComponent<MapLine>();
                if (line == null)
                {
                    Debug.LogError("간선 프리팹에 MapLine 컴포넌트가 없습니다.");
                    Destroy(obj);
                    continue;
                }

                Vector2 startPosition =
                    lineContainer.InverseTransformPoint(startUI.position);

                Vector2 endPosition =
                    lineContainer.InverseTransformPoint(endUI.position);

                line.SetLine(startPosition, endPosition, lineThickness);
                lineViews.Add(new MapConnection(node, connected, line));
            }
        }

        lineContainer.SetAsFirstSibling();
    }

    private static void SetLayerRecursively(Transform root, int layer)
    {
        root.gameObject.layer = layer;
        foreach (Transform child in root) SetLayerRecursively(child, layer);
    }

    // Actual generated node rectangle bounds in map-camera local coordinates.
    public bool TryGetMapBounds(Camera camera, out Vector2 min, out Vector2 max)
    {
        min = new Vector2(float.PositiveInfinity, float.PositiveInfinity);
        max = new Vector2(float.NegativeInfinity, float.NegativeInfinity);
        if (camera == null) return false;
        var corners = new Vector3[4];
        bool any = false;
        foreach (RectTransform rect in nodeUIDictionary.Values)
        {
            if (rect == null || !rect.gameObject.activeInHierarchy) continue;
            rect.GetWorldCorners(corners);
            foreach (Vector3 corner in corners)
            {
                Vector3 local = camera.transform.InverseTransformPoint(corner);
                min = Vector2.Min(min, new Vector2(local.x, local.y));
                max = Vector2.Max(max, new Vector2(local.x, local.y));
            }
            any = true;
        }
        return any;
    }

    private void ResolveNodeOverlaps(
    List<MapTree.Node> nodes,
    MapTree.Node fixedNode)
    {
        float minDistance = Mathf.Max(1f, minNodeDistance);

        for (int iteration = 0; iteration < spacingIterations; iteration++)
        {
            bool moved = false;

            for (int i = 0; i < nodes.Count; i++)
            {
                MapTree.Node a = nodes[i];

                for (int j = i + 1; j < nodes.Count; j++)
                {
                    MapTree.Node b = nodes[j];

                    Vector2 difference = positions[b] - positions[a];
                    float distance = difference.magnitude;

                    if (distance >= minDistance)
                        continue;

                    Vector2 direction;

                    if (distance < 0.001f)
                        direction = Vector2.right;
                    else
                        direction = difference / distance;

                    float push = (minDistance - distance) * 0.5f;

                    if (a == fixedNode)
                        positions[b] += direction * push * 2f;
                    else if (b == fixedNode)
                        positions[a] -= direction * push * 2f;
                    else
                    {
                        positions[a] -= direction * push;
                        positions[b] += direction * push;
                    }

                    moved = true;
                }
            }

            if (!moved)
                break;
        }
    }

    //보스방 배치
    

}

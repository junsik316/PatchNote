using UnityEngine;
using UnityEngine.UI;

public class NodeUI : MonoBehaviour
{
    // Old prefab reference retained for migration. Room identity is text-only.
    public Image icon;
    [SerializeField] private Font labelFont;
    [SerializeField] private bool showBudgetOnHover = true;
    private MapTree.Node currentNode;
    private Text roomLabel, gradeLabel, orderLabel, budgetLabel;
    private Color roomColor, gradeColor;
    private Color routeColor;
    private int routeOrder;
    private bool isHovered, isConnected, hasHover;
    private Color hoveredColor, connectedColor;
    private float unrelatedOpacity;

    public void SetNode(MapTree.Node node)
    {
        currentNode = node;
        if (icon != null) icon.enabled = false;
        if (labelFont == null)
            labelFont = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        if (roomLabel == null)
        {
            roomLabel = CreateLabel("RoomType", 14f, 38f, 20);
            gradeLabel = CreateLabel("CombatGrade", -17f, 35f, 27);
            orderLabel = CreateLabel("RouteOrder", 40f, 18f, 15);
            budgetLabel = CreateLabel("Budget", -40f, 18f, 14);
        }
        roomLabel.text = node.isStart ? "START" : node.type.ToString().ToUpperInvariant();
        gradeLabel.text = RomanGrade(node.combatGrade);
        roomColor = node.type == MapTree.NodeType.boss ? new Color32(137, 43, 34, 255)
            : new Color32(66, 43, 28, 255);
        gradeColor = GradeColor(node.combatGrade);
        budgetLabel.text = node.isStart ? "0" :
            node.type == MapTree.NodeType.boss ? "BOSS" :
            node.combatBudget.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture);
        Refresh();
    }

    public static string RomanGrade(int grade)
    {
        switch (grade)
        {
            case 1: return "I";
            case 2: return "II";
            case 3: return "III";
            case 4: return "IV";
            case 5: return "V";
            default: return "-";
        }
    }

    private static Color GradeColor(int grade)
    {
        switch (grade)
        {
            case 1: return new Color32(82, 69, 59, 255);
            case 2: return new Color32(37, 95, 58, 255);
            case 3: return new Color32(32, 77, 115, 255);
            case 4: return new Color32(146, 69, 10, 255);
            case 5: return new Color32(142, 34, 41, 255);
            default: return new Color32(75, 54, 40, 255);
        }
    }

    private Text CreateLabel(string objectName, float y, float height, int size)
    {
        var go = new GameObject(objectName, typeof(RectTransform), typeof(CanvasRenderer), typeof(Text));
        go.layer = gameObject.layer;
        go.transform.SetParent(transform, false);
        var rect = (RectTransform)go.transform;
        rect.anchorMin = new Vector2(0f, 0.5f);
        rect.anchorMax = new Vector2(1f, 0.5f);
        rect.pivot = new Vector2(0.5f, 0.5f);
        rect.sizeDelta = new Vector2(0f, height);
        rect.anchoredPosition = new Vector2(0f, y);
        Text label = go.GetComponent<Text>();
        label.font = labelFont;
        label.fontSize = size;
        label.fontStyle = FontStyle.Bold;
        label.alignment = TextAnchor.MiddleCenter;
        label.resizeTextForBestFit = true;
        label.resizeTextMinSize = 11;
        label.resizeTextMaxSize = size;
        label.raycastTarget = false;
        var outline = go.AddComponent<Outline>();
        outline.effectColor = new Color32(251, 235, 201, 248);
        outline.effectDistance = new Vector2(1f, -1f);
        return label;
    }

    public void SetRouteState(int order, Color color)
    {
        routeOrder = order;
        routeColor = color;
        Refresh();
    }

    public void SetHoverState(bool hovered, bool connected, bool active,
        Color hoveredTint, Color connectedTint, float fadedOpacity)
    {
        isHovered = hovered;
        isConnected = connected;
        hasHover = active;
        hoveredColor = hoveredTint;
        connectedColor = connectedTint;
        unrelatedOpacity = fadedOpacity;
        Refresh();
    }

    private void Refresh()
    {
        if (roomLabel == null) return;
        bool reserved = routeOrder > 0;
        float opacity = hasHover && !isHovered && !isConnected && !reserved
            ? Mathf.Clamp01(unrelatedOpacity) : 1f;
        Color tint = isHovered ? hoveredColor : reserved ? routeColor :
            isConnected ? connectedColor : roomColor;
        roomLabel.color = WithOpacity(tint, opacity);
        gradeLabel.color = WithOpacity(gradeColor, opacity);
        orderLabel.enabled = reserved;
        if (reserved)
        {
            orderLabel.text = routeOrder.ToString();
            orderLabel.color = routeColor;
        }
        budgetLabel.enabled = showBudgetOnHover && isHovered &&
            currentNode != null && !currentNode.isStart && currentNode.type != MapTree.NodeType.boss;
        budgetLabel.color = roomColor;
    }

    private static Color WithOpacity(Color color, float opacity)
    {
        color.a *= opacity;
        return color;
    }

    public MapTree.Node GetNode() => currentNode;
}

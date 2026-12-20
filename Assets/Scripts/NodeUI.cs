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
        roomColor = Color.white;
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
            case 1: return new Color(0.82f, 0.87f, 0.92f);
            case 2: return new Color(0.55f, 0.91f, 0.66f);
            case 3: return new Color(0.50f, 0.79f, 1f);
            case 4: return new Color(1f, 0.74f, 0.36f);
            case 5: return new Color(1f, 0.46f, 0.45f);
            default: return Color.white;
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
        outline.effectColor = new Color(0.03f, 0.05f, 0.08f, 0.95f);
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
        budgetLabel.color = Color.white;
    }

    private static Color WithOpacity(Color color, float opacity)
    {
        color.a *= opacity;
        return color;
    }

    public MapTree.Node GetNode() => currentNode;
}

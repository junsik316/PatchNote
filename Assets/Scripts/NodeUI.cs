using UnityEngine;
using UnityEngine.UI;

public class NodeUI : MonoBehaviour
{
    public Image icon;

    public Sprite commonSprite;
    public Sprite hardSprite;
    public Sprite eliteSprite;
    public Sprite rewardSprite;
    public Sprite bossSprite;
    private MapTree.Node currentNode;
    private Color originalColor = Color.white;

    public void SetNode(MapTree.Node node)
    {
        currentNode = node;
        switch (node.type)
        {
            case MapTree.NodeType.common:
                icon.sprite = commonSprite;
                break;

            case MapTree.NodeType.hard:
                icon.sprite = hardSprite;
                break;

            case MapTree.NodeType.elite:
                icon.sprite = eliteSprite;
                break;

            case MapTree.NodeType.reward:
                icon.sprite = rewardSprite;
                break;

            case MapTree.NodeType.boss:
                icon.sprite = bossSprite;
                break;
        }

        if (icon != null)
            originalColor = icon.color;
    }

    public void SetHoverState(
        bool isHovered,
        bool isConnected,
        bool hasHover,
        Color hoveredColor,
        Color connectedColor,
        float unrelatedOpacity)
    {
        if (icon == null)
            return;

        if (!hasHover)
        {
            icon.color = originalColor;
            return;
        }

        if (isHovered)
        {
            icon.color = new Color(hoveredColor.r, hoveredColor.g,
                hoveredColor.b, originalColor.a);
        }
        else if (isConnected)
        {
            icon.color = new Color(connectedColor.r, connectedColor.g,
                connectedColor.b, originalColor.a);
        }
        else
        {
            Color faded = originalColor;
            faded.a *= Mathf.Clamp01(unrelatedOpacity);
            icon.color = faded;
        }
    }

    public MapTree.Node GetNode()
    {
        return currentNode;
    }
}
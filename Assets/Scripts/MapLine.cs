
using UnityEngine;
using UnityEngine.UI;

public class MapLine : MonoBehaviour
{
    private RectTransform rect;
    private Image image;
    private Color originalColor = Color.white;
    private float originalThickness;

    private void Awake()
    {
        rect = GetComponent<RectTransform>();
        image = GetComponent<Image>();
        if (image != null)
            originalColor = image.color = new Color32(119, 88, 59, 255);
    }

    public void SetLine(
        Vector2 start,
        Vector2 end,
        float thickness)
    {
        Vector2 direction = end - start;

        float distance = direction.magnitude;
        float angle = Mathf.Atan2(
            direction.y,
            direction.x
        ) * Mathf.Rad2Deg;

        rect.anchoredPosition = (start + end) / 2f;

        originalThickness = thickness;
        rect.sizeDelta = new Vector2(
            distance,
            thickness
        );

        rect.localRotation =
            Quaternion.Euler(0f, 0f, angle);
    }

    public void SetHoverState(
        bool hasHover,
        bool isConnected,
        Color highlightedColor,
        float unrelatedOpacity,
        float thicknessMultiplier)
    {
        if (image == null || rect == null)
            return;

        if (!hasHover)
        {
            image.color = originalColor;
            rect.SetSizeWithCurrentAnchors(
                RectTransform.Axis.Vertical, originalThickness);
            return;
        }

        if (isConnected)
        {
            image.color = new Color(highlightedColor.r,
                highlightedColor.g, highlightedColor.b, originalColor.a);
            rect.SetSizeWithCurrentAnchors(
                RectTransform.Axis.Vertical,
                originalThickness * Mathf.Max(1f, thicknessMultiplier));
        }
        else
        {
            Color faded = originalColor;
            faded.a *= Mathf.Clamp01(unrelatedOpacity);
            image.color = faded;
            rect.SetSizeWithCurrentAnchors(
                RectTransform.Axis.Vertical, originalThickness);
        }
    }
}

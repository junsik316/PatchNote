using TMPro;
using UnityEngine;
using UnityEngine.UI;

// One visible card segment. The parent/child chain lives only in CardInstance.
// Icon, CardName, and UnlinkButton are direct children in CombinedBlock.prefab.
public class CombinedBlockUI : MonoBehaviour
{
    [Header("블록 UI")]
    public Image cardIcon;
    public Text cardName;
    public Button unlinkButton;

    

    public void SetBlock(CardInstance instance, InventoryUI owner,
        bool hasParent, bool hasChild)
    {
        if (instance == null)
            return;

        ScratchBlockGraphic graphic = GetComponent<ScratchBlockGraphic>();
        if (graphic == null)
            graphic = gameObject.AddComponent<ScratchBlockGraphic>();

        graphic.color = CardDisplayFormat.ColorFor(instance);
        graphic.SetConnectors(hasParent, hasChild);
        graphic.raycastTarget = false;

        if (cardIcon != null)
        {
            Sprite sprite = instance.cardData != null
                ? instance.cardData.cardImage : null;
            cardIcon.gameObject.SetActive(sprite != null);
            if (sprite != null)
                cardIcon.sprite = sprite;
            cardIcon.raycastTarget = false;
            cardIcon.preserveAspect = true;

            RectTransform rect = cardIcon.rectTransform;
            rect.anchorMin = new Vector2(0f, 0.5f);
            rect.anchorMax = new Vector2(0f, 0.5f);
            rect.pivot = new Vector2(0.5f, 0.5f);
            rect.anchoredPosition = new Vector2(27f, 0f);
            rect.sizeDelta = new Vector2(34f, 34f);
        }

        if (cardName != null)
        {
            cardName.text = CardDisplayFormat.Title(instance);
            cardName.alignment = TextAnchor.MiddleLeft;
            cardName.color = Color.white;
            cardName.fontSize = 17;
            cardName.resizeTextForBestFit = true;
            cardName.resizeTextMinSize = 11;
            cardName.resizeTextMaxSize = 17;
            cardName.raycastTarget = false;

            RectTransform rect = cardName.rectTransform;
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = new Vector2(54f, 11f);
            rect.offsetMax = new Vector2(-41f, -11f);
        }

        if (unlinkButton != null)
        {
            unlinkButton.onClick.RemoveAllListeners();
            unlinkButton.gameObject.SetActive(hasParent);
            if (hasParent && owner != null)
                unlinkButton.onClick.AddListener(() => owner.DisconnectCard(instance));

            RectTransform rect = unlinkButton.transform as RectTransform;
            if (rect != null)
            {
                rect.anchorMin = new Vector2(1f, 0.5f);
                rect.anchorMax = new Vector2(1f, 0.5f);
                rect.pivot = new Vector2(0.5f, 0.5f);
                rect.anchoredPosition = new Vector2(-20f, 0f);
                rect.sizeDelta = new Vector2(29f, 29f);
            }

            Image image = unlinkButton.GetComponent<Image>();
            if (image != null)
            {
                image.color = new Color(0.08f, 0.10f, 0.16f, 0.8f);
                image.raycastTarget = true;
            }

            TMP_Text label = unlinkButton.GetComponentInChildren<TMP_Text>(true);
            if (label != null)
            {
                label.text = "×";
                label.fontSize = 22;
                label.alignment = TextAlignmentOptions.Center;
                label.raycastTarget = false;
            }
        }
    }

    
}

// Display values come from individual CardInstance objects, never templates.

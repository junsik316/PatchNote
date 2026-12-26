using System.Collections.Generic;
using UnityEngine;

public class UIManager : MonoBehaviour
{
    [Header("UI 컴포넌트")]
    public InventoryUI inventoryUI;
    public CardSelectionUI cardSelectionUI;

    // The persistent CardManager owns the cards.
    private CardManager subscribedManager;

    private void OnEnable() { BindCardManager(); }
    private void Start()
    {
        if (GameManager.Instance != null)
            GameManager.Instance.uiManager = this;
        BindCardManager();
        if (GetComponent<PlayerRunHUD>() == null) gameObject.AddComponent<PlayerRunHUD>();
    }
    private void OnDisable()
    {
        if (subscribedManager != null)
            subscribedManager.InventoryChanged -= OnInventoryChanged;
        subscribedManager = null;
    }
    private void BindCardManager()
    {
        CardManager manager = CardManager.Instance;
        if (subscribedManager == manager) return;
        if (subscribedManager != null)
            subscribedManager.InventoryChanged -= OnInventoryChanged;
        subscribedManager = manager;
        if (subscribedManager != null)
            subscribedManager.InventoryChanged += OnInventoryChanged;
    }
    private void OnInventoryChanged()
    {
        if (subscribedManager != null && inventoryUI != null && inventoryUI.IsOpen)
            inventoryUI.OpenInventory(subscribedManager.Inventory);
    }

    // 인벤토리에 카드 추가
    public void AddCard(CardInstance instance)
    {
        BindCardManager();
        if (subscribedManager != null)
            subscribedManager.AddCard(instance);
    }

    private bool GameOver => GameManager.Instance != null && GameManager.Instance.IsGameOver;

    public void CloseForGameOver()
    {
        if (inventoryUI != null) inventoryUI.CloseInventory();
        if (cardSelectionUI != null) cardSelectionUI.Close();
    }

    public void ToggleInventory()
    {
        if (GameOver || cardSelectionUI == null || inventoryUI == null || cardSelectionUI.IsOpen)
            return;

        if (inventoryUI.IsOpen)
        {
            CloseInventory();
        }
        else
        {
            OpenInventory();
        }
    }

    private void PauseGameplay()
    {
        var player = GameManager.Instance != null ? GameManager.Instance.Player : null;
        if (player) player.CancelActionsForMenu();
        Time.timeScale = 0f;
    }

    private void OpenInventory()
    {
        BindCardManager();
        if (subscribedManager == null) return;
        PauseGameplay();
        inventoryUI.OpenInventory(subscribedManager.Inventory);
    }

    private void CloseInventory()
    {
        inventoryUI.CloseInventory();
        if (!GameOver) Time.timeScale = 1f;
    }

    public void ShowCardSelection(List<CardInstance> cards)
    {
        if (GameOver || cardSelectionUI == null) return;
        PauseGameplay();

        cardSelectionUI.ShowCards(cards);
    }

    public void CloseCardSelection()
    {
        cardSelectionUI.Close();
        if (!GameOver) Time.timeScale = 1f;
    }

    public void RecalculatePhysicsCoefficients()
    {
        BindCardManager();
        if (subscribedManager != null)
            subscribedManager.RefreshEffects(EffectTarget.Player);
    }

}
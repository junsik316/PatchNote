
using UnityEngine;

public class GameManager : MonoBehaviour
{
    public static GameManager Instance { get; private set; }

    [Header("게임 매니저")]
    public MapManager mapManager;
    public CardManager cardManager;
    public UIManager uiManager;

    // 플레이어의 유일한 참조
    public Playercontroller Player { get; private set; }
    public bool IsGameOver { get; private set; }
    private bool restarting;

    // 플레이어의 물리 효과 컴포넌트
    public PlayerPhysicsEffects PlayerPhysics
    {
        get
        {
            if (Player == null)
                return null;

            return Player.GetComponent<PlayerPhysicsEffects>();
        }
    }

    private void Awake()
    {
        if (Instance != null && Instance != this)
        {
            Destroy(gameObject);
            return;
        }

        Instance = this;
        DontDestroyOnLoad(gameObject);
        if (CardManager.Instance != null)
            cardManager = CardManager.Instance;
    }

    public void HandlePlayerDeath(Playercontroller player)
    {
        if (IsGameOver || player == null || player != Player) return;
        IsGameOver = true;
        Time.timeScale = 0f;
        if (uiManager != null) uiManager.CloseForGameOver();
        Debug.Log("[Run] GAME OVER", this);
    }

    public void RestartRun()
    {
        if (!IsGameOver || restarting || mapManager == null || !mapManager.CanRestartRun) return;
        restarting = true;
        try
        {
            if (uiManager != null) uiManager.CloseForGameOver();
            if (cardManager != null) cardManager.ResetForNewRun();
            if (!mapManager.RestartRun()) return;
            IsGameOver = false;
            Time.timeScale = 1f;
        }
        finally { restarting = false; }
    }

    private void OnDestroy()
    {
        if (Instance == this)
        {
            Instance = null;
            if (IsGameOver) Time.timeScale = 1f;
        }
    }

    public void RegisterPlayer(Playercontroller player)
    {
        if (player == null)
        {
            Debug.LogError("플레이어 등록 실패");
            return;
        }

        Player = player;
    }
}

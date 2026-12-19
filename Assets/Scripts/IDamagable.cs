using UnityEngine;

// Player damage gate. A rejected hit cannot apply knockback or extend immunity.
public class IDamagable : MonoBehaviour
{
    [SerializeField] private float health = 100f;
    [SerializeField, Min(0f)] private float invulnerabilityDuration = 0.8f;
    [SerializeField, Min(0f)] private float recoveryDelay = 5f;
    [SerializeField, Min(0.01f)] private float recoveryInterval = 1f;
    [SerializeField, Range(0f, 1f)] private float recoveryFraction = 0.05f;
    private float nextRecoveryAt = float.PositiveInfinity;
    private float invulnerableUntil = float.NegativeInfinity;
    private Playercontroller playerController;
    private float maxHealth;
    private bool dead;
    public float MaxHealth => Mathf.Max(1f, maxHealth);
    public bool IsDead => dead;
    public float CurrentHealth => health;
    public bool IsInvulnerable => Time.time < invulnerableUntil;

    private void Awake()
    {
        playerController = GetComponentInParent<Playercontroller>();
        maxHealth = Mathf.Max(1f, health);
        health = maxHealth;
    }

    private void Update()
    {
        if (dead || health >= MaxHealth || Time.time < nextRecoveryAt) return;
        Heal(MaxHealth * recoveryFraction);
        nextRecoveryAt = Time.time + Mathf.Max(0.01f, recoveryInterval);
    }

    // Existing callers (e.g. landing damage) remain source-compatible.
    public void TakeDamage(float damage) => TryTakeDamage(damage);

    public bool TryTakeDamage(float damage, Vector2? sourcePosition = null,
        float horizontalMultiplier = 1f, float liftMultiplier = 1f,
        float controlMultiplier = 1f)
    {
        if (dead || health <= 0f || IsInvulnerable || float.IsNaN(damage) ||
            damage <= 0f) return false;
        float applied = Mathf.Min(health, damage);
        health = Mathf.Max(0f, health - applied);
        nextRecoveryAt = Time.time + recoveryDelay;
        invulnerableUntil = Time.time + Mathf.Max(0f, invulnerabilityDuration);
        if (playerController != null && sourcePosition.HasValue)
            playerController.ReceiveDamageKnockback(sourcePosition.Value,
                horizontalMultiplier, liftMultiplier, controlMultiplier);
        Debug.Log($"{gameObject.name} took {applied} damage. Remaining health: {health}");
        if (health <= 0f) Die();
        return true;
    }

    public void Heal(float amount)
    {
        if (dead || float.IsNaN(amount) || amount <= 0f) return;
        health = Mathf.Min(MaxHealth, health + amount);
        Debug.Log($"{gameObject.name} healed {amount}. Current health: {health}");
    }

    public void ResetForNewRun()
    {
        dead = false;
        nextRecoveryAt = float.PositiveInfinity;
        health = MaxHealth;
        invulnerableUntil = float.NegativeInfinity;
    }

    public void Die()
    {
        if (dead) return;
        dead = true;
        health = 0f;
        Debug.Log($"{gameObject.name} has died.");
        if (playerController != null && GameManager.Instance != null)
            GameManager.Instance.HandlePlayerDeath(playerController);
    }
}

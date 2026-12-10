using UnityEngine;

// Player damage gate. A rejected hit cannot apply knockback or extend immunity.
public class IDamagable : MonoBehaviour
{
    [SerializeField] private float health = 100f;
    [SerializeField, Min(0f)] private float invulnerabilityDuration = 0.2f;
    private float invulnerableUntil = float.NegativeInfinity;
    private Playercontroller playerController;
    public float CurrentHealth => health;
    public bool IsInvulnerable => Time.time < invulnerableUntil;

    private void Awake()
    {
        playerController = GetComponentInParent<Playercontroller>();
    }

    // Existing callers (e.g. landing damage) remain source-compatible.
    public void TakeDamage(float damage) => TryTakeDamage(damage);

    public bool TryTakeDamage(float damage, Vector2? sourcePosition = null)
    {
        if (health <= 0f || IsInvulnerable || float.IsNaN(damage) ||
            damage <= 0f) return false;
        float applied = Mathf.Min(health, damage);
        health = Mathf.Max(0f, health - applied);
        invulnerableUntil = Time.time + Mathf.Max(0f, invulnerabilityDuration);
        if (playerController != null && sourcePosition.HasValue)
            playerController.ReceiveDamageKnockback(sourcePosition.Value);
        Debug.Log($"{gameObject.name} took {applied} damage. Remaining health: {health}");
        if (health <= 0f) Die();
        return true;
    }

    public void Heal(float amount)
    {
        health += amount;
        Debug.Log($"{gameObject.name} healed {amount}. Current health: {health}");
    }

    public void Die()
    {
        Debug.Log($"{gameObject.name} has died.");
        // Existing death handling remains a placeholder.
    }
}

using UnityEngine;

// One enemy health pool. RoomEnemySpawner still owns death/clear tracking.
public class EnemyLife : MonoBehaviour
{
    [Header("Health")]
    [SerializeField, Min(1f)] private float maxHealth = 30f;

    private RoomEnemySpawner spawner;
    private EnemyController enemy;
    private float currentHealth;
    private float effectiveMaxHealth;
    private bool isDead;
    private int bleedStacks;
    private float nextBleed, bleedUntil;

    public void ApplyBleed()
    {
        if (isDead) return;
        if (Time.time > bleedUntil) bleedStacks = 0;
        if (bleedStacks == 0) nextBleed = Time.time + 1f;
        bleedStacks = Mathf.Min(2, bleedStacks + 1);
        bleedUntil = Time.time + 4f;
    }

    private void Update()
    {
        if (isDead || bleedStacks == 0) return;
        while (!isDead && nextBleed <= bleedUntil && nextBleed <= Time.time)
        {
            nextBleed += 1f;
            TakeDamage(2f * bleedStacks);
        }
        if (Time.time >= bleedUntil) bleedStacks = 0;
    }
    private EnemyStatusBars statusBars;

    public float CurrentHealth => currentHealth;
    public float MaxHealth => effectiveMaxHealth > 0f
        ? effectiveMaxHealth : Mathf.Max(1f, maxHealth);
    public bool IsDead => isDead;

    private void Awake()
    {
        effectiveMaxHealth = Mathf.Max(1f, maxHealth);
        currentHealth = effectiveMaxHealth;
    }

    private void Start()
    {
        statusBars = GetComponent<EnemyStatusBars>();
        if (statusBars == null) statusBars = gameObject.AddComponent<EnemyStatusBars>();
        statusBars.Refresh();
    }

    public void Initialize(
        RoomEnemySpawner owner,
        EnemyController controller,
        float healthMultiplier = 1f)
    {
        spawner = owner;
        enemy = controller;
        isDead = false;
        bleedStacks = 0;
        effectiveMaxHealth = Mathf.Max(1f,
            Mathf.Max(1f, maxHealth) * Mathf.Max(0.1f, healthMultiplier));
        currentHealth = effectiveMaxHealth;
    }

    // Called by player weapons. Each weapon swing is responsible for
    // de-duplicating targets with multiple colliders.
    public void HealFraction(float fraction)
    {
        if (isDead) return;
        currentHealth = Mathf.Min(MaxHealth,currentHealth + MaxHealth * Mathf.Clamp01(fraction));
        if (statusBars) statusBars.Refresh();
    }

    public void TakeDamage(float amount)
    {
        if (isDead || float.IsNaN(amount) || amount <= 0f)
            return;

        float safeDamage = float.IsInfinity(amount)
            ? currentHealth : Mathf.Max(0f, amount);
        if (enemy && enemy.v141 != null && !float.IsInfinity(amount))
            safeDamage = enemy.v141.AbsorbShield(enemy.v141.ReduceEliteDamage(safeDamage));
        if (enemy && safeDamage > 0 && currentHealth > safeDamage)
            PatchVfx.Play("Hit", enemy.FormationBody.center, null, 0f, false, .18f, target: enemy.transform);
        currentHealth = Mathf.Max(0f, currentHealth - safeDamage);
        if (statusBars != null) statusBars.Refresh();

        if (currentHealth <= 0f)
            Die();
    }

    public void Die()
    {
        if (isDead)
            return;

        isDead = true;
        if (enemy) PatchVfx.Play("Death", enemy.FormationBody.center, target: enemy.transform);
        currentHealth = 0f;
        if (statusBars != null) statusBars.Refresh();

        var art = GetComponent<PatchnoteEnemyVisual>();
        if (art) art.PlayDeath();

        // Notify exactly once so MapManager can clear the room and
        // offer its card reward after the last enemy is defeated.
        if (spawner != null)
            spawner.NotifyEnemyDied(enemy);

        Destroy(gameObject);
    }

    private void OnValidate()
    {
        maxHealth = Mathf.Max(1f, maxHealth);
    }
}

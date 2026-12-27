using UnityEngine;

// One enemy health pool. RoomEnemySpawner still owns death/clear tracking.
public class EnemyLife : MonoBehaviour
{
    [Header("Health")]
    [SerializeField, Min(1f)] private float maxHealth = 30f;

    private const float StunnedDamageMultiplier = 1.3f;

    private RoomEnemySpawner spawner;
    private EnemyController enemy;
    private float currentHealth;
    private float effectiveMaxHealth;
    private bool isDead;
    private int bleedStacks;
    private float nextBleed, bleedUntil;
    private PatchVfx bleedFx;

    private void StopBleedFx()
    {
        if (bleedFx) bleedFx.Stop();
        bleedFx = null;
    }

    private void OnDisable() => StopBleedFx();

    private void ShowBleed()
    {
        if (bleedFx || !enemy || !isActiveAndEnabled) return;
        var bounds = enemy.FormationBody;
        var feet = new Vector3(bounds.center.x, bounds.min.y, bounds.center.z);
        // The 40x56 sheet has its foot pivot 49 pixels below the top.
        float scale = bounds.size.y / Mathf.Max(.01f, bounds.size.x, bounds.size.y) * (40f / 49f);
        bleedFx = PatchVfx.Play("Bleeding", feet, enemy.transform, loop:true,
            order:16, scale:scale, target:enemy.transform);
    }

    private void OnEnable()
    {
        if (!isDead && bleedStacks > 0 && Time.time < bleedUntil) ShowBleed();
    }

    public void ApplyBleed()
    {
        if (isDead) return;
        if (Time.time > bleedUntil) bleedStacks = 0;
        if (bleedStacks == 0) nextBleed = Time.time + 1f;
        bleedStacks = Mathf.Min(2, bleedStacks + 1);
        bleedUntil = Time.time + 4f;
        ShowBleed();
    }

    private float launchEnd;
    internal bool LaunchPending => launchEnd > 0f;

    internal void FinishAfterLaunch()
    {
        if (!isDead && !LaunchPending) launchEnd = Time.time + .16f;
    }

    private void Update()
    {
        if (LaunchPending)
        {
            if (Time.time >= launchEnd) TakeDamage(float.PositiveInfinity);
            return;
        }
        if (isDead || bleedStacks == 0) return;
        while (!isDead && nextBleed <= bleedUntil && nextBleed <= Time.time)
        {
            nextBleed += 1f;
            TakeDamage(2f * bleedStacks);
        }
        if (Time.time >= bleedUntil)
        {
            bleedStacks = 0;
            StopBleedFx();
        }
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
        launchEnd = 0f;
        bleedStacks = 0;
        StopBleedFx();
        // Stage 1 is baseline. Derive both stats anew, including for summoned units.
        int stage = owner ? Mathf.Clamp(owner.StageNumber, 1, 4) : 1;
        if (enemy) enemy.StagePoiseMultiplier = Mathf.Lerp(1f, 1.5f, (stage - 1) / 3f);
        effectiveMaxHealth = Mathf.Max(1f,
            Mathf.Max(1f, maxHealth) * Mathf.Max(0.1f, healthMultiplier) * stage);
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

    public void TakeDamage(float amount) => ApplyDamage(amount, false);
    internal void TakeFlurryHit(float amount) => ApplyDamage(amount, true);

    private void ApplyDamage(float amount, bool flurry)
    {
        if (isDead || float.IsNaN(amount) || amount <= 0f)
            return;

        // Snapshot at impact. Instant kills bypass ordinary damage modifiers.
        bool instantKill = float.IsInfinity(amount);
        bool stunned = !instantKill && enemy && enemy.IsPoiseStunned;
        float safeDamage = instantKill ? currentHealth : amount;
        if (stunned) safeDamage *= StunnedDamageMultiplier;
        if (!instantKill && enemy && enemy.v141 != null)
            safeDamage = enemy.v141.AbsorbShield(enemy.v141.ReduceEliteDamage(safeDamage));

        if (!flurry && enemy && safeDamage > 0f)
        {
            if (stunned)
                PatchVfx.Play("CritHit", enemy.FormationBody.center, order: 16, scale: 1.6f, target: enemy.transform);
            else if (currentHealth > safeDamage)
                PatchVfx.Play("Hit", enemy.FormationBody.center, seconds: .18f, target: enemy.transform);
        }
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
        StopBleedFx();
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

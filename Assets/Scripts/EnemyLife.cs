using System.Collections.Generic;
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

    private Rigidbody2D launchBody;
    private Vector2 previousCenter;
    private float collisionDamage, collisionPoise;
    private int collisionLimit;
    private HashSet<EnemyLife> struck;
    private List<Collider2D> contacts;
    private readonly ContactFilter2D solid = new ContactFilter2D { useTriggers = false };

    internal void FinishAfterLaunch(float sign, float damage, float poise, int limit)
    {
        if (isDead || LaunchPending) return;
        launchBody = GetComponent<Rigidbody2D>();
        previousCenter = enemy.FormationBody.center;
        collisionDamage = damage;
        collisionPoise = poise;
        collisionLimit = limit;
        struck = new HashSet<EnemyLife>();
        contacts = new List<Collider2D>();
        launchEnd = Time.time + .48f;
        if (launchBody && launchBody.bodyType == RigidbodyType2D.Dynamic)
            launchBody.linearVelocity = new Vector2(sign * 17f, 2f);
    }

    private bool CanRicochetTo(Collider2D hit, Vector2 center, out EnemyLife other)
    {
        other = hit.GetComponentInParent<EnemyLife>();
        if (!other || other == this || other.IsDead || other.LaunchPending ||
            struck.Contains(other) || !other.enemy || !other.enemy.isActiveAndEnabled ||
            (other.enemy.v141 != null && other.enemy.v141.Protected)) return false;
        Vector2 next = other.enemy.FormationBody.center;
        foreach (var obstacle in Physics2D.LinecastAll(center, next))
            if (!obstacle.collider.isTrigger && obstacle.collider.CompareTag("Ground")) return false;
        return true;
    }

    private void FixedUpdate()
    {
        if (!LaunchPending || isDead || !launchBody || struck.Count >= collisionLimit) return;
        Bounds bounds = enemy.FormationBody;
        Vector2 center = bounds.center;
        Vector2 step = center - previousCenter;
        float radius = Mathf.Max(.12f, Mathf.Min(bounds.extents.x, bounds.extents.y));
        // Sweep the travelled segment even when enemy/enemy physics contacts are disabled.
        contacts.Clear();
        Physics2D.OverlapCapsule((center + previousCenter) * .5f,
            new Vector2(step.magnitude + radius * 2f, radius * 2f), CapsuleDirection2D.Horizontal,
            Mathf.Atan2(step.y, step.x) * Mathf.Rad2Deg, solid, contacts);
        previousCenter = center;
        EnemyLife victim = null;
        float nearest = float.PositiveInfinity;
        foreach (var hit in contacts)
        {
            if (!CanRicochetTo(hit, center, out var candidate)) continue;
            float d = ((Vector2)candidate.enemy.FormationBody.center - (center - step)).sqrMagnitude;
            if (d < nearest) { victim = candidate; nearest = d; }
        }
        if (!victim) return;
        struck.Add(victim);
        Vector2 impact = victim.enemy.FormationBody.center;
        float sign = Mathf.Sign(launchBody.linearVelocity.x);
        PatchVfx.Play("Hit", impact, order: 18, scale: 1.65f);
        victim.enemy.ReceiveKnockback(sign, 5f, 2f, .15f, collisionPoise);
        victim.TakeDamage(collisionDamage);
        Vector2 rebound = new Vector2(-sign, .3f).normalized;
        nearest = 4.5f * 4.5f;
        if (struck.Count < collisionLimit)
        {
            contacts.Clear();
            Physics2D.OverlapCircle(center, 4.5f, solid, contacts);
            foreach (var hit in contacts)
            {
                if (!CanRicochetTo(hit, center, out var candidate)) continue;
                Vector2 delta = (Vector2)candidate.enemy.FormationBody.center - center;
                if (delta.sqrMagnitude < .001f || delta.sqrMagnitude >= nearest) continue;
                nearest = delta.sqrMagnitude;
                rebound = delta.normalized;
            }
        }
        launchBody.linearVelocity = rebound * (17f * Mathf.Pow(.85f, struck.Count));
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

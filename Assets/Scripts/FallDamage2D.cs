using UnityEngine;

// Landing damage for both the player and enemies. The actual downward
// velocity matters, not the platform height or the duration of the fall.
[RequireComponent(typeof(Rigidbody2D), typeof(Collider2D))]
public sealed class FallDamage2D : MonoBehaviour
{
    [Header("Landing impact")]
    [SerializeField, Min(0f)] private float safeLandingSpeed = 15f;
    [SerializeField, Min(0f)] private float damagePerExcessSpeed = 4f;
    [SerializeField, Range(0.5f, 0.95f)] private float minLandingNormalY = 0.65f;
    [SerializeField, Min(0f)] private float repeatedLandingCooldown = 0.2f;

    public float SafeLandingSpeed => safeLandingSpeed;

    private Rigidbody2D rb;
    private EnemyLife enemyLife;
    private IDamagable playerHealth;
    private float lastDownwardSpeed;
    private float nextImpactTime;

    private void Awake()
    {
        rb = GetComponent<Rigidbody2D>();
        enemyLife = GetComponent<EnemyLife>();
        playerHealth = GetComponent<IDamagable>();
    }

    private void FixedUpdate()
    {
        // FixedUpdate runs before collision solving. At collision time the
        // body's downward speed may already have been reduced to zero.
        if (rb != null)
            lastDownwardSpeed = Mathf.Max(0f, -rb.linearVelocity.y);
    }

    private void OnCollisionEnter2D(Collision2D collision)
    {
        if (collision == null || collision.collider == null ||
            !collision.collider.CompareTag("Ground") ||
            Time.time < nextImpactTime ||
            lastDownwardSpeed <= safeLandingSpeed)
            return;

        // Hitting walls or a platform underside is not a landing.
        bool landedOnTop = false;
        for (int i = 0; i < collision.contactCount; i++)
        {
            if (collision.GetContact(i).normal.y >= minLandingNormalY)
            {
                landedOnTop = true;
                break;
            }
        }

        if (!landedOnTop)
            return;

        ApplyFallImpact(lastDownwardSpeed);
    }

    // Also used by V15 recovery when there is no physical floor to land on.
    public void ApplyFallImpact(float downwardSpeed)
    {
        // Keep the old safe drop height for normal jumps. Slam uses its own velocity.
        if (playerHealth != null && enemyLife == null && TryGetComponent<Playercontroller>(out var hero))
        {
            var attack = GetComponent<SwordAttack>();
            if (hero.enabled && (!attack || !attack.SlamProtected))
                downwardSpeed *= JumpGravity.FallTimeScale;
        }
        if (Time.time < nextImpactTime || downwardSpeed <= safeLandingSpeed) return;
        float damage = (downwardSpeed - safeLandingSpeed) *
            damagePerExcessSpeed;
        if (damage <= 0f)
            return;

        nextImpactTime = Time.time + repeatedLandingCooldown;
        if (enemyLife != null)
            enemyLife.TakeDamage(damage);
        else if (playerHealth != null)
        {
            var weapon = GetComponent<SwordAttack>();
            playerHealth.TakeDamage(weapon != null && weapon.SlamProtected ? damage * .35f : damage);
        }
    }
}

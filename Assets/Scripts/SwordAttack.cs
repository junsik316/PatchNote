using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;

// Starting weapon. Click to swing toward the last horizontal movement input.
// Selection and reward attacks live in SwordAttack.Rewards.cs.
[RequireComponent(typeof(PlayerInput), typeof(Collider2D))]
public sealed partial class SwordAttack : MonoBehaviour
{
    [Header("Sword damage")]
    [SerializeField, Min(0f)] private float baseAttackPower = 10f;
    [SerializeField, Min(0.05f)] private float attackCooldown = 0.35f;

    [Header("Enemy hit reaction")]
    [SerializeField, Min(0f)] private float knockbackSpeed = 4f;
    [SerializeField, Min(0f)] private float knockbackLift = 1.5f;
    [SerializeField, Min(0f)] private float staggerDuration = 0.16f;
    [SerializeField, Min(0f)] private float poiseImpact = 1f;
    [SerializeField, Min(1f)] private float parryPoiseMultiplier = 3f;

    // Calculate exactly one poise impact per successful basic hit.
    // One melee swing can parry one enemy; normal HP damage is retained.
    private float BasicHitPoise(EnemyController enemy,float basePoise,ref bool used)
    {
        if(used || !enemy || !enemy.TryParryHit(motor)) return basePoise;
        used=true;
        Debug.Log("[V14.2.3] Parry success",this);
        return basePoise*Mathf.Max(1f,parryPoiseMultiplier);
    }

    [Header("Forward hit area")]
    [SerializeField, Min(0.1f)] private float reach = 1.5f;
    [SerializeField, Min(0.1f)] private float hitboxHeight = 1.35f;
    [SerializeField, Min(1f)] private float swordVerticalReachMultiplier = 1.666667f;
    [SerializeField, Range(0f, 0.3f)] private float bodyOverlap = 0.12f;

    [Header("Temporary slash visual")]
    [SerializeField, Min(0.05f)] private float swingVisualDuration = 0.16f;
    [SerializeField, Min(0.1f)] private float slashRadius = 1.05f;
    [SerializeField, Min(0.01f)] private float slashWidth = 0.09f;

    private PlayerInput playerInput;
    private Collider2D bodyCollider;
    private InputAction attackAction;
    private InputAction moveAction;
    private float facing = 1f;
    private float nextAttackTime;
    private LineRenderer slashLine;
    private Material slashMaterial;
    private Coroutine slashRoutine;
    private readonly HashSet<EnemyLife> hitThisSwing =
        new HashSet<EnemyLife>();

    private void Awake()
    {
        playerInput = GetComponent<PlayerInput>();
        bodyCollider = GetComponent<Collider2D>();
        motor = GetComponent<Playercontroller>();
        CreateSlashVisual();
    }

    private void OnEnable()
    {
        SubscribeInput();
    }

    private void Start()
    {
        // Also handle projects in which PlayerInput initializes its actions
        // after this component's OnEnable.
        SubscribeInput();
    }

    private void SubscribeInput()
    {
        if (playerInput == null || playerInput.actions == null ||
            attackAction != null)
            return;

        attackAction = playerInput.actions.FindAction("Attack", false);
        moveAction = playerInput.actions.FindAction("Move", false);

        if (attackAction == null)
        {
            Debug.LogWarning(
                "SwordAttack: PlayerAction needs an Attack action.", this);
            return;
        }

        attackAction.performed += HandleAttack;
        if (moveAction != null)
            moveAction.performed += HandleMove;
    }

    private void OnDisable()
    {
        StopSwordWave();
        ClearBowProjectiles();
        CancelWeaponMotion();
        UnsubscribeInput();

        if (slashRoutine != null)
        {
            StopCoroutine(slashRoutine);
            slashRoutine = null;
        }

        if (slashLine != null)
            slashLine.enabled = false;
    }

    private void UnsubscribeInput()
    {
        if (attackAction != null)
            attackAction.performed -= HandleAttack;
        if (moveAction != null)
            moveAction.performed -= HandleMove;

        attackAction = null;
        moveAction = null;
    }

    private void HandleMove(InputAction.CallbackContext context)
    {
        float horizontal = context.ReadValue<Vector2>().x;
        if (Mathf.Abs(horizontal) > 0.05f)
            facing = Mathf.Sign(horizontal);
    }

    private void HandleAttack(InputAction.CallbackContext context)
    {
        if (!context.performed || !isActiveAndEnabled ||
            Time.timeScale <= 0f || Time.time < nextAttackTime)
            return;

        if (motion != Motion.None || motor == null || motor.HitLocked) return;
        if (selected == Weapon.Bow) return; // Bow owns press/release input in UpdateBow.
        if (selected != Weapon.Sword)
        {
            BeginRewardAttack(false);
            return;
        }
        nextAttackTime = Time.time + attackCooldown;
        Swing();
    }

    private Rect GetHitBox()
    {
        Bounds bounds = bodyCollider.bounds;
        float width = reach + bodyOverlap;
        float height = hitboxHeight * swordVerticalReachMultiplier;
        float centerX = bounds.center.x +
            facing * (bounds.extents.x - bodyOverlap + width * 0.5f);
        return new Rect(
            centerX - width * 0.5f,
            bounds.center.y - height * 0.5f,
            width, height);
    }

    private void Swing()
    {
        hitThisSwing.Clear();
        bool parryUsed=false;
        Rect box = GetHitBox();
        Vector2 center = box.center;
        Vector2 size = box.size;

        float attackPower = CardManager.Instance != null
            ? CardManager.Instance.GetModifiedStatValue(
                EffectTarget.Player, StatType.AttackPower, baseAttackPower)
            : baseAttackPower;
        attackPower = Mathf.Max(0f, attackPower);

        // Only actual enemies are valid: other colliders and the player
        // cannot be damaged by the starting sword.
        Collider2D[] overlaps = Physics2D.OverlapBoxAll(center, size, 0f);
        Vector2 origin=bodyCollider.bounds.center;
        V144Rock.BreakBox(origin,center,size);
        System.Array.Sort(overlaps,(a,b)=>HitDistance(a,origin).CompareTo(HitDistance(b,origin)));
        foreach (Collider2D target in overlaps)
        {
            if (target == null || (target.isTrigger && !target.GetComponent<V141Storage>()))
                continue;

            EnemyLife enemy = target.GetComponentInParent<EnemyLife>();
            if (enemy == null || !hitThisSwing.Add(enemy))
                continue;

            if (IsBlockedByTerrain(
                bodyCollider.bounds.center, target.bounds.center))
                continue;

            if (enemy.IsDead) continue;
            var controller = enemy.GetComponent<EnemyController>();
            float impact=attackPower>0f ? BasicHitPoise(controller,poiseImpact,ref parryUsed) : poiseImpact;
            enemy.TakeDamage(attackPower);

            if (!enemy.IsDead && attackPower > 0f)
            {
                if (controller != null)
                    controller.ReceiveKnockback(facing,
                        knockbackSpeed, knockbackLift, staggerDuration, impact);
            }
        }

        if (slashLine != null)
        {
            if (slashRoutine != null)
                StopCoroutine(slashRoutine);
            slashRoutine = StartCoroutine(AnimateSlash());
        }
    }

    private static float HitDistance(Collider2D c,Vector2 origin) => c ? ((Vector2)c.bounds.center-origin).sqrMagnitude : float.PositiveInfinity;

    private static bool IsBlockedByTerrain(Vector2 start, Vector2 end)
    {
        RaycastHit2D[] hits = Physics2D.LinecastAll(start, end);
        foreach (RaycastHit2D hit in hits)
        {
            Collider2D collider = hit.collider;
            if (collider != null && !collider.isTrigger &&
                collider.CompareTag("Ground"))
                return true;
        }
        return false;
    }

    private void CreateSlashVisual()
    {
        Shader shader = Shader.Find("Sprites/Default");
        if (shader == null)
            shader = Shader.Find("Universal Render Pipeline/2D/Sprite-Unlit-Default");

        if (shader == null)
        {
            Debug.LogWarning(
                "SwordAttack: No compatible sprite shader; hit detection works without slash VFX.",
                this);
            return;
        }

        GameObject visual = new GameObject("SwordSlashVisual");
        visual.transform.SetParent(transform, false);
        slashLine = visual.AddComponent<LineRenderer>();
        slashMaterial = new Material(shader);
        slashLine.material = slashMaterial;
        slashLine.useWorldSpace = true;
        slashLine.loop = false;
        slashLine.positionCount = 8;
        slashLine.widthMultiplier = slashWidth;
        slashLine.numCapVertices = 4;
        slashLine.enabled = false;

        SpriteRenderer sprite = GetComponent<SpriteRenderer>();
        if (sprite != null)
        {
            slashLine.sortingLayerID = sprite.sortingLayerID;
            slashLine.sortingOrder = sprite.sortingOrder + 2;
        }
    }

    private IEnumerator AnimateSlash()
    {
        slashLine.enabled = true;
        float elapsed = 0f;
        float duration = Mathf.Max(0.05f, swingVisualDuration);

        while (elapsed < duration)
        {
            float progress = Mathf.Clamp01(elapsed / duration);
            RenderSlash(progress);
            elapsed += Time.deltaTime;
            yield return null;
        }

        slashLine.enabled = false;
        slashRoutine = null;
    }

    private void RenderSlash(float progress)
    {
        Vector2 origin = bodyCollider.bounds.center +
            new Vector3(facing * 0.15f, 0f);
        float leadingAngle = Mathf.Lerp(-75f, 75f, progress);
        float trailingAngle = leadingAngle - 40f;
        const int points = 8;

        for (int i = 0; i < points; i++)
        {
            float angle = Mathf.Lerp(
                trailingAngle, leadingAngle, i / (float)(points - 1));
            float radians = angle * Mathf.Deg2Rad;
            Vector2 point = origin + new Vector2(slashRadius * facing * Mathf.Cos(radians),
                    Mathf.Max(slashRadius, hitboxHeight * swordVerticalReachMultiplier * 0.5f) * Mathf.Sin(radians));
            slashLine.SetPosition(i, point);
        }

        float alpha = 1f - progress * 0.65f;
        Color color = new Color(0.9f, 0.98f, 1f, alpha);
        slashLine.startColor = color;
        slashLine.endColor = color;
    }

    public void ResetForNewRun()
    {
        StopSwordWave();
        swordWaveReadyAt = 0f;
        ClearBowProjectiles();
        CancelWeaponMotion();
        selected = unlocked = Weapon.Sword;
        nextAttackTime = 0f;
        facing = 1f;
        hitThisSwing.Clear();
        if (slashRoutine != null) { StopCoroutine(slashRoutine); slashRoutine = null; }
        if (slashLine != null) slashLine.enabled = false;
    }

    private void OnDestroy()
    {
        if (slashMaterial != null)
            Destroy(slashMaterial);
    }

    private void OnDrawGizmosSelected()
    {
        Collider2D body = GetComponent<Collider2D>();
        if (body == null)
            return;

        // Gizmos can run in Edit Mode before Awake caches the collider.
        if (bodyCollider == null)
            bodyCollider = body;

        Rect rectangle = GetHitBox();
        Gizmos.color = new Color(0.4f, 0.9f, 1f, 0.9f);
        Gizmos.DrawWireCube(rectangle.center, rectangle.size);
    }
}

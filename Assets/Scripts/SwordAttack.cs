using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;

// Starting weapon. Click to swing toward the cursor.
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
    private float BasicHitPoise(EnemyController enemy,float basePoise,ref bool used, out bool deflected, bool parryOnly = false)
    {
        deflected = !used && enemy && enemy.TryParryHit(motor, basePoise * Mathf.Max(1f, parryPoiseMultiplier));
        used |= deflected;
        return deflected || parryOnly ? 0f : basePoise;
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
    private SpriteRenderer bladeView;
    private Sprite bladeSprite;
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
        CancelCombatFeedback();
        if (swingFx) swingFx.Stop();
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
        if (bladeView) bladeView.enabled = false;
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
        UnlockParryFollowup();
        if (parryFeedback && ParryAge < ReboundEnd) return;
        if (traceSlam && context.performed && selected == Weapon.Hammer)
            TraceSlam($"Attack input motion={motion} hitLocked={motor && motor.HitLocked} attackDelay={Mathf.Max(0f, nextAttackTime - Time.time):F2}");
        if (pendingVictim || cutPending || flurryLife) return;
        if (wheelPending || wheelOpen || WheelPressed() || !context.performed || !isActiveAndEnabled ||
            Time.timeScale <= 0f || Time.time < nextAttackTime)
            return;

        if (motion != Motion.None || motor == null || motor.HitLocked) return;
        if (selected == Weapon.Bow) return; // Bow owns press/release input in UpdateBow.
        if (selected != Weapon.Sword)
        {
            BeginRewardAttack(false);
            return;
        }
        CommitFollowup();
        nextAttackTime = Time.time + attackCooldown;
        Swing();
    }

    private Vector2 SwordAim()
    {
        if (!Application.isPlaying || Mouse.current == null) return Vector2.right * facing;
        Camera cam = GetComponentInChildren<Camera>();
        return GetBowAim(Mouse.current, cam && cam.isActiveAndEnabled ? cam : Camera.main);
    }

    private static float SwordAngle(Vector2 axis) => Mathf.Atan2(axis.y, axis.x) * Mathf.Rad2Deg;

    private Rect GetHitBox(Vector2 axis)
    {
        Bounds bounds = bodyCollider.bounds;
        float width = reach + bodyOverlap;
        float height = hitboxHeight * swordVerticalReachMultiplier;
        Vector2 center = (Vector2)bounds.center + axis * (bounds.extents.x - bodyOverlap + width * .5f);
        Vector2 size = new Vector2(width, height);
        return new Rect(center - size * .5f, size);
    }

    private void Swing()
    {
        hitThisSwing.Clear();
        bool parryUsed=false;
        Vector2 axis = SwordAim();
        float angle = SwordAngle(axis);
        Rect box = GetHitBox(axis);
        Vector2 center = box.center;
        Vector2 size = box.size;

        float attackPower = CardManager.Instance != null
            ? CardManager.Instance.GetModifiedStatValue(
                EffectTarget.Player, StatType.AttackPower, baseAttackPower)
            : baseAttackPower;
        attackPower = Mathf.Max(0f, attackPower);

        // Only actual enemies are valid: other colliders and the player
        // cannot be damaged by the starting sword.
        Collider2D[] overlaps = Physics2D.OverlapBoxAll(center, size, angle);
        Vector2 origin=bodyCollider.bounds.center;
        V144Rock.BreakBox(origin,center,size,angle);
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
            bool deflected = false;
            float impact=attackPower>0f ? BasicHitPoise(controller,poiseImpact,ref parryUsed,out deflected,true) : 0f;
            enemy.TakeDamage(attackPower);

            if (!deflected && !enemy.IsDead && attackPower > 0f)
            {
                if (controller != null)
                    controller.ReceiveKnockback(Mathf.Abs(axis.x) < .001f ? Mathf.Sign(target.bounds.center.x - origin.x) : Mathf.Sign(axis.x),
                        knockbackSpeed, knockbackLift, staggerDuration, impact);
            }
        }

        PresentAttack(() => PlaySwordSwing(axis));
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
        if (bladeView) bladeView.enabled = false;

        SpriteRenderer sprite = GetComponent<SpriteRenderer>();
        if (sprite != null)
        {
            slashLine.sortingLayerID = sprite.sortingLayerID;
            slashLine.sortingOrder = sprite.sortingOrder + 2;
        }
    }

    // Both inputs play this effect. Only Swing() evaluates melee hits.
    private PatchVfx swingFx;
    private void PlaySwordSwing(Vector2 axis)
    {
        if (swingFx) swingFx.Stop();
        swingFx = PatchVfx.Play("Slash", bodyCollider.bounds.center + (Vector3)axis * .65f,
            transform, SwordAngle(axis), false, swingVisualDuration, 4, target: transform);
        if (!slashLine) return;
        if (slashRoutine != null) StopCoroutine(slashRoutine);
        if (!bladeView)
        {
            var texture = Resources.Load<Texture2D>("PatchNoteArt/Player/Blade");
            if (texture)
            {
                bladeSprite = Sprite.Create(texture, new Rect(0, 0, texture.width, texture.height),
                    new Vector2(.15f, .5f), 32f, 0, SpriteMeshType.FullRect);
                var blade = new GameObject("Sword blade");
                blade.layer = gameObject.layer;
                blade.transform.SetParent(transform, false);
                bladeView = blade.AddComponent<SpriteRenderer>();
                bladeView.sprite = bladeSprite;
                bladeView.sortingLayerID = slashLine.sortingLayerID;
                bladeView.sortingOrder = slashLine.sortingOrder - 1;
            }
        }
        slashRoutine = StartCoroutine(AnimateSlash(axis));
    }

    private IEnumerator AnimateSlash(Vector2 axis)
    {
        slashLine.enabled = !swingFx;
        float elapsed = 0f;
        float duration = Mathf.Max(0.05f, swingVisualDuration);

        while (elapsed < duration)
        {
            float progress = Mathf.Clamp01(elapsed / duration);
            RenderSlash(progress, axis);
            elapsed += Time.deltaTime;
            yield return null;
        }

        slashLine.enabled = false;
        if (bladeView) bladeView.enabled = false;
        slashRoutine = null;
    }

    private void RenderSlash(float progress, Vector2 axis)
    {
        Vector2 origin = (Vector2)bodyCollider.bounds.center + axis * .15f;
        Vector2 across = Vector2.Perpendicular(axis) * (axis.x < 0f ? -1f : 1f);
        float leadingAngle = Mathf.Lerp(-75f, 75f, progress);
        float trailingAngle = leadingAngle - 40f;
        const int points = 8;

        for (int i = 0; i < points; i++)
        {
            float angle = Mathf.Lerp(
                trailingAngle, leadingAngle, i / (float)(points - 1));
            float radians = angle * Mathf.Deg2Rad;
            Vector2 point = origin + axis * (slashRadius * Mathf.Cos(radians)) + across * (
                    Mathf.Max(slashRadius, hitboxHeight * swordVerticalReachMultiplier * 0.5f) * Mathf.Sin(radians));
            slashLine.SetPosition(i, point);
        }

        if (bladeView)
        {
            Vector2 tip = slashLine.GetPosition(points - 1);
            Vector2 direction = tip - origin;
            bladeView.transform.position = new Vector3(origin.x, origin.y, transform.position.z);
            bladeView.transform.rotation = Quaternion.Euler(0f, 0f, SwordAngle(direction));
            bladeView.transform.localScale = Vector3.one * (direction.magnitude / .85f);
            bladeView.enabled = true;
        }

        float alpha = 1f - progress * 0.65f;
        Color color = new Color(0.9f, 0.98f, 1f, alpha);
        slashLine.startColor = color;
        slashLine.endColor = color;
    }

    public void ResetForNewRun()
    {
        StopSwordWave();
        CancelCombatFeedback();
        spearReady = brakeReady = slamReadyAt = 0f;
        swordWaveReadyAt = 0f;
        ClearBowProjectiles();
        CancelWeaponMotion();
        selected = unlocked = Weapon.Sword;
        previousWeapon = Weapon.Spear;
        nextAttackTime = 0f;
        facing = 1f;
        hitThisSwing.Clear();
        if (slashRoutine != null) { StopCoroutine(slashRoutine); slashRoutine = null; }
        if (slashLine != null) slashLine.enabled = false;
        if (bladeView) bladeView.enabled = false;
    }

    private void OnDestroy()
    {
        if (brakeMaterial) Destroy(brakeMaterial);
        DisposeParryView();
        if (bladeSprite) Destroy(bladeSprite);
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

        Vector2 axis = SwordAim();
        Rect rectangle = GetHitBox(axis);
        Matrix4x4 previous = Gizmos.matrix;
        Gizmos.matrix = Matrix4x4.TRS(rectangle.center, Quaternion.Euler(0, 0, SwordAngle(axis)), Vector3.one);
        Gizmos.color = new Color(0.4f, 0.9f, 1f, 0.9f);
        Gizmos.DrawWireCube(Vector3.zero, rectangle.size);
        Gizmos.matrix = previous;
    }
}

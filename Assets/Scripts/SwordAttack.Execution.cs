using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;

public sealed partial class SwordAttack
{
    [Header("Execution")]
    [SerializeField] private Key executionKey = Key.F;
    [SerializeField, Min(.1f)] private float executionRange = 2.4f;
    [SerializeField, Min(.1f)] private float swordExecutionRange = 4.5f;
    [SerializeField, Min(.05f)] private float executionRecovery = .24f;
    [SerializeField, Min(0f)] private float executionRecoil = 9f;
    [Header("Spear execution")]
    [SerializeField, Min(1f)] private float spearExecutionRange = 7f;
    [SerializeField, Min(0f)] private float pinballDamageScale = 1f;
    [SerializeField, Min(0f)] private float pinballPoise = 2f;
    [SerializeField, Range(1, 6)] private int pinballHits = 3;
    private float CurrentExecutionRange => selected == Weapon.Spear ? spearExecutionRange :
        selected == Weapon.Sword ? swordExecutionRange : executionRange;
    private readonly List<Collider2D> executionHits = new();
    private readonly List<RaycastHit2D> executionPath = new();
    private readonly HashSet<EnemyController> executionSplash = new();
    private readonly ContactFilter2D executionFilter = new ContactFilter2D { useTriggers = false };
    private EnemyController executionTarget;
    private readonly List<EnemyController> executionCandidates = new();
    private float nextExecutionTime;
    private float recoilUntil;
    private Rigidbody2D recoilBody;
    private Vector2 recoilVelocity;

    private bool ExecutionBlocked(Vector2 from, Vector2 to)
    {
        Physics2D.Linecast(from, to, executionFilter, executionPath);
        foreach (var hit in executionPath)
            if (hit.collider.CompareTag("Ground")) return true;
        return false;
    }

    private EnemyController FindExecutionTarget(Vector2 origin)
    {
        float range = CurrentExecutionRange;
        Physics2D.OverlapCircle(origin, range, executionFilter, executionHits);
        EnemyController best = null;
        float nearest = range * range;
        foreach (var hit in executionHits)
        {
            var enemy = hit.GetComponentInParent<EnemyController>();
            if (!enemy || !enemy.isActiveAndEnabled || !enemy.IsPoiseStunned ||
                enemy.Archetype == EnemyArchetype.Boss ||
                (enemy.v141 != null && (enemy.v141.Protected || enemy.v141.elite))) continue;
            var life = enemy.GetComponent<EnemyLife>();
            if (!life || life.IsDead || life.LaunchPending) continue;
            Vector2 center = enemy.FormationBody.center;
            float distance = (center - origin).sqrMagnitude;
            if (distance > range * range || executionCandidates.Contains(enemy) ||
                ExecutionBlocked(origin, center)) continue;
            executionCandidates.Add(enemy);
            if (distance > nearest || (best && distance == nearest &&
                enemy.GetInstanceID() >= best.GetInstanceID())) continue;
            nearest = distance;
            best = enemy;
        }
        foreach (var candidate in executionCandidates)
            if (candidate.TryGetComponent<EnemyStatusBars>(out var bars))
                bars.MarkExecutable(candidate == best);
        return best;
    }

    private bool UpdateExecution()
    {
        if (executionKey == Key.None || Keyboard.current == null || !bodyCollider ||
            Time.time < nextExecutionTime || (selected == Weapon.Spear && Time.time < spearReady) ||
            (selected == Weapon.Bow && Mouse.current == null)) return false;
        Vector2 origin = bodyCollider.bounds.center;
        executionTarget = FindExecutionTarget(origin);
        if (!executionTarget || !Keyboard.current[executionKey].wasPressedThisFrame) return false;

        CommitFollowup();
        var target = executionTarget;
        executionTarget = null;
        Vector2 center = target.FormationBody.center;
        Vector2 aim = selected == Weapon.Bow ? GetBowAim(Mouse.current) : (center - origin).normalized;
        direction = facing = Mathf.Abs(center.x - origin.x) < .01f ? facing : Mathf.Sign(center.x - origin.x);
        if (aim.sqrMagnitude < .01f) aim = Vector2.right * facing;
        CancelBowCharge();
        nextExecutionTime = Time.time + executionRecovery;
        nextAttackTime = Mathf.Max(nextAttackTime, nextExecutionTime);
        pendingVictim = target;
        pendingAim = aim;
        executionDue = Time.unscaledTime + .08f;
        if (selected == Weapon.Spear)
        {
            executionDue += Mathf.Clamp((Vector2.Distance(origin, center) - 1.5f) / 32f, 0f, .18f);
            PatchVfx.Play("Dash", origin, angle: SwordAngle(aim));
        }
        target.HoldForFlurry(.4f);
        BeginExecutionZoom(origin, center);
        return true;
    }

    private EnemyController pendingVictim;
    private Vector2 pendingAim, cutStart, cutEnd;
    private float executionDue;
    private bool cutPending;

    private void TickExecutionIntro()
    {
        var target = pendingVictim;
        if (!target || !target.isActiveAndEnabled || !bodyCollider || !motor || motor.HitLocked ||
            !playerInput || !playerInput.inputIsActive || Time.timeScale <= 0f ||
            !target.TryGetComponent<EnemyLife>(out var life) || life.IsDead ||
            (target.v141 != null && target.v141.Protected))
        {
            CancelExecutionIntro();
            return;
        }
        if (Time.unscaledTime < executionDue) return;
        Vector2 origin = bodyCollider.bounds.center;
        Vector2 center = target.FormationBody.center;
        Vector2 aim = pendingAim;
        if (!cutPending && (Vector2.Distance(origin, center) > CurrentExecutionRange + .6f || ExecutionBlocked(origin, center)))
        {
            CancelExecutionIntro();
            return;
        }
        if (selected == Weapon.Sword && !cutPending)
        {
            cutStart = origin;
            cutEnd = SwordLanding(origin, target.FormationBody);
            var body = bodyCollider.attachedRigidbody;
            if (body && (cutEnd - origin).sqrMagnitude > .001f)
            {
                body.linearVelocity = Vector2.zero;
                body.position += cutEnd - origin;
                facing = -direction;
            }
            else cutEnd = center;
            cutPending = true;
            executionDue = Time.unscaledTime + .08f;
            return;
        }
        pendingVictim = null;
        cutPending = false;
        switch (selected)
        {
            case Weapon.Sword:
                origin = cutStart;
                aim = (cutEnd - cutStart).normalized;
                PatchVfx.Play("CritHit", center, order: 19, scale: 2.1f);
                break;
            case Weapon.Spear:
                StartFlurry(target, life, aim);
                return;
            case Weapon.Hammer:
                ShowWeapon(.25f, false);
                PatchVfx.Play("Break", center, scale: 2.72f);
                HammerImpact(target, center);
                break;
            case Weapon.Bow:
                float attackReady = nextAttackTime;
                FireBow(aim, 1f, finisher:true);
                nextAttackTime = Mathf.Max(nextAttackTime, attackReady);
                recoilBody = bodyCollider.attachedRigidbody;
                recoilVelocity = -aim * executionRecoil;
                recoilUntil = Time.time + .14f;
                PatchVfx.Play("Arrow", center, angle: SwordAngle(aim), scale: 3.6f);
                break;
        }
        PlayExecutionBurst(selected, origin, center, aim);
        // Death can synchronously open rewards and cancel the player's actions.
        life.TakeDamage(float.PositiveInfinity);
    }

    private void CancelExecutionIntro()
    {
        pendingVictim = null;
        cutPending = false;
        zoomUntil = 0f;
    }

    // Expand only the connected group in the attack direction, never the damage set.
    private Vector2 SwordLanding(Vector2 origin, Bounds victim)
    {
        Vector2 half = bodyCollider.bounds.extents;
        float limit = swordExecutionRange + 3f;
        float edge = (victim.center.x - origin.x) * direction + victim.extents.x;
        Physics2D.OverlapCircle(origin, limit + 2f, executionFilter, executionHits);
        bool grew;
        do
        {
            grew = false;
            foreach (var hit in executionHits)
            {
                var other = hit.GetComponentInParent<EnemyController>();
                if (!other || !other.isActiveAndEnabled) continue;
                Bounds b = other.FormationBody;
                if (Mathf.Abs(b.min.y - victim.min.y) > 1f) continue;
                float mid = (b.center.x - origin.x) * direction;
                if (mid - b.extents.x > edge + 2f * half.x + .12f || mid + b.extents.x <= edge) continue;
                edge = mid + b.extents.x;
                if (edge > limit) return origin;
                grew = true;
            }
        } while (grew);

        float travel = edge + half.x + .12f;
        if (travel > limit) return origin;
        Vector2 axis = Vector2.right * direction;
        Vector2 end = origin + axis * travel;
        float foot = origin.y - half.y;
        Physics2D.Raycast(new Vector2(end.x, foot + 1.04f), Vector2.down, executionFilter, executionPath, 2.08f);
        bool supported = false;
        foreach (var hit in executionPath)
        {
            if (!hit.collider.CompareTag("Ground")) continue;
            if (hit.fraction <= 0 || hit.normal.y < .55f || Mathf.Abs(hit.point.y - foot) > 1.001f) return origin;
            end.y = hit.point.y + half.y + .015f;
            supported = true;
            break;
        }
        if (!supported) return origin;
        Vector2 size = half * 1.98f;
        Physics2D.OverlapBox(end, size, 0f, executionFilter, executionHits);
        foreach (var hit in executionHits)
            if (hit.CompareTag("Ground") || hit.GetComponentInParent<EnemyController>()) return origin;

        // Sweep the raised corridor and both ends, allowing a one-tile step.
        float rise = Mathf.Max(0f, end.y - origin.y);
        Vector2 high = origin + Vector2.up * rise;
        Physics2D.BoxCast(high, size, 0f, axis, executionFilter, executionPath, travel);
        foreach (var hit in executionPath)
            if (hit.collider.CompareTag("Ground")) return origin;
        float span = Mathf.Abs(end.y - origin.y);
        Vector2 column = rise > 0f ? origin : end;
        Physics2D.OverlapBox(column + Vector2.up * (span * .5f), size + Vector2.up * span,
            0f, executionFilter, executionHits);
        foreach (var hit in executionHits)
            if (hit.CompareTag("Ground")) return origin;
        return end;
    }

    // Move the actual body in physics steps. Terrain and intervening enemies stop the approach.
    private void ApproachSpearTarget(Rigidbody2D body)
    {
        Vector2 origin = bodyCollider.bounds.center;
        Vector2 delta = (Vector2)pendingVictim.FormationBody.center - origin;
        float distance = Mathf.Min(delta.magnitude - 1.45f, 32f * Time.fixedDeltaTime);
        if (distance <= 0f) return;
        Vector2 axis = delta.normalized;
        bodyCollider.Cast(axis, executionFilter, executionPath, distance);
        foreach (var hit in executionPath)
            if (Vector2.Dot(hit.normal, axis) < -.05f &&
                (hit.collider.CompareTag("Ground") || hit.collider.GetComponentInParent<EnemyController>()))
                distance = Mathf.Min(distance, Mathf.Max(0f, hit.distance - .04f));
        if (distance > 0f) body.MovePosition(body.position + axis * distance);
    }

    private static readonly float[] FlurryTimes = { 0f, .09f, .166f, .23f, .282f, .324f, .358f };
    private const float FlurryDuration = .438f;
    private const int FlurryHits = 7;
    private EnemyController flurryTarget;
    private EnemyLife flurryLife;
    private PatchVfx flurryEffect;
    private float flurryStarted, flurryDamage;
    private int flurryCount;

    private void StartFlurry(EnemyController target, EnemyLife life, Vector2 aim)
    {
        flurryTarget = target;
        flurryLife = life;
        flurryCount = 0;
        flurryStarted = Time.time;
        flurryDamage = life.CurrentHealth * .06f;
        float duration = FlurryDuration;
        zoomPivot = Vector2.Lerp(bodyCollider.bounds.center, target.FormationBody.center, .62f);
        aim = ((Vector2)target.FormationBody.center - (Vector2)bodyCollider.bounds.center).normalized;
        nextAttackTime = Mathf.Max(nextAttackTime, Time.time + duration + executionRecovery);
        target.HoldForFlurry(duration + .1f);
        flurryEffect = PatchVfx.Play("Flurry", target.FormationBody.center, target.transform,
            SwordAngle(aim), seconds: duration, order: 15, scale: 2f);
        TickFlurry();
    }

    private void CancelFlurry()
    {
        if (float.IsPositiveInfinity(zoomUntil)) zoomUntil = Time.unscaledTime + .18f;
        if (flurryEffect) flurryEffect.Stop();
        flurryTarget = null;
        flurryLife = null;
        flurryEffect = null;
    }

    private void TickFlurry()
    {
        if (!flurryTarget || !flurryLife || flurryLife.IsDead || !flurryTarget.isActiveAndEnabled ||
            !bodyCollider || !motor || motor.HitLocked || !playerInput || !playerInput.inputIsActive ||
            Time.timeScale <= 0f || (flurryTarget.v141 != null && flurryTarget.v141.Protected))
        {
            CancelFlurry();
            return;
        }
        Vector2 center = flurryTarget.FormationBody.center;
        Vector2 origin = bodyCollider.bounds.center;
        if (Vector2.Distance(origin, center) > spearExecutionRange + .6f || ExecutionBlocked(origin, center))
        {
            CancelFlurry();
            return;
        }
        float age = Time.time - flurryStarted;
        while (flurryCount < FlurryHits && age >= FlurryTimes[flurryCount])
        {
            flurryCount++;
            PulseFlurry(center, direction);
            ShowWeapon(.065f, false, center - origin);
            if (flurryCount == FlurryHits)
                PatchVfx.Play("Charge", center, seconds: .08f, order: 18, scale: 1.5f);
            // Stunned damage multiplies by 1.3. Reserve the kill for the launch.
            flurryLife.TakeFlurryHit(Mathf.Min(flurryDamage, flurryLife.CurrentHealth * .4f));
            if (!flurryLife || flurryLife.IsDead) { CancelFlurry(); return; }
        }
        if (age < FlurryDuration) return;
        var target = flurryTarget;
        var life = flurryLife;
        CancelFlurry();
        // Preserve the final contact angle after CancelFlurry releases the victim.
        Vector2 finalAxis = (center - origin).normalized;
        if (finalAxis.sqrMagnitude < .001f) finalAxis = Vector2.right * direction;
        ShowWeapon(.18f, false, finalAxis);
        PlayExecutionBurst(Weapon.Spear, origin, center, finalAxis);
        PatchVfx.Play("CritHit", center, order: 17, scale: 4f);
        float power = CardManager.Instance != null
            ? CardManager.Instance.GetModifiedStatValue(EffectTarget.Player, StatType.AttackPower, baseAttackPower)
            : baseAttackPower;
        target.ReceiveKnockback(direction, 16f, 2f, .52f, 0f);
        life.FinishAfterLaunch(direction, Mathf.Max(0f, power) * pinballDamageScale, pinballPoise, pinballHits);
    }

    private void HammerImpact(EnemyController victim, Vector2 center)
    {
        executionSplash.Clear();
        Physics2D.OverlapCircle(center, 3f, executionFilter, executionHits);
        foreach (var hit in executionHits)
        {
            var enemy = hit.GetComponentInParent<EnemyController>();
            if (!enemy || enemy == victim || !executionSplash.Add(enemy)) continue;
            Vector2 delta = (Vector2)enemy.FormationBody.center - center;
            if (delta.sqrMagnitude > 9f || ExecutionBlocked(center, center + delta)) continue;
            enemy.ReceiveKnockback(Mathf.Sign(delta.x), 10f, 4f, .2f, 0f);
        }
    }

    // World-space trails survive target destruction. Reuse the same renderers across kills.
    private readonly List<LineRenderer> executionLines = new();
    private Coroutine executionBurst;

    private void HideExecutionBurst()
    {
        if (executionBurst != null) StopCoroutine(executionBurst);
        executionBurst = null;
        foreach (var line in executionLines) if (line) line.enabled = false;
    }

    private void PlayExecutionBurst(Weapon weapon, Vector2 origin, Vector2 center, Vector2 aim)
    {
        BeginExecutionFocus(weapon, center, aim);
        if (!slashLine || !slashMaterial) return;
        HideExecutionBurst();
        executionBurst = StartCoroutine(AnimateExecution(weapon, origin, center, aim));
    }

    private System.Collections.IEnumerator AnimateExecution(Weapon weapon, Vector2 origin, Vector2 center, Vector2 aim)
    {
        Color accent = weapon switch
        {
            Weapon.Sword => new Color32(79, 230, 255, 255),
            Weapon.Spear => new Color32(255, 83, 42, 255),
            Weapon.Hammer => new Color32(255, 185, 53, 255),
            _ => new Color32(176, 129, 255, 255)
        };
        if (aim.sqrMagnitude < .01f) aim = Vector2.right * facing;
        Vector2 side = Vector2.Perpendicular(aim);
        float scale = weapon == Weapon.Hammer ? 1.6f : weapon == Weapon.Spear ? 2f : 1.8f;
        int count = weapon == Weapon.Hammer ? 14 : 9;
        while (executionLines.Count < count)
        {
            var line = MakeLine("Execution trail");
            line.sortingOrder += 18;
            executionLines.Add(line);
        }
        float start = Time.time;
        while (Time.time - start < .24f)
        {
            float t = (Time.time - start) / .24f;
            float spread = 1f - (1f - t) * (1f - t);
            for (int i = 0; i < count; i++)
            {
                var line = executionLines[i];
                line.enabled = true;
                Color color = Color.Lerp(Color.white, accent, Mathf.Clamp01(t * 5f));
                color.a = 1f - t * t;
                line.startColor = color;
                line.endColor = new Color(accent.r, accent.g, accent.b, color.a * .65f);
                line.startWidth = (i < 2 ? .21f : .09f) * scale * (1f - t);
                line.endWidth = .008f;
                bool ring = (weapon == Weapon.Hammer || weapon == Weapon.Bow) && i < 2;
                line.positionCount = ring ? 33 : 2;
                if (ring)
                {
                    float radius = (.12f + spread) * (i == 0 ? 1f : .68f);
                    for (int j = 0; j <= 32; j++)
                    {
                        float a = j * Mathf.PI / 16f;
                        Vector2 point = weapon == Weapon.Hammer
                            ? center + new Vector2(Mathf.Cos(a) * 2.8f, Mathf.Sin(a) * .78f) * radius
                            : origin + aim * (.5f + spread) + (side * Mathf.Cos(a) + aim * Mathf.Sin(a) * .32f) * radius;
                        Vector2 anchor = weapon == Weapon.Hammer ? center : origin;
                        line.SetPosition(j, anchor + (point - anchor) * scale);
                    }
                    continue;
                }
                float angle = i * 2.4f;
                Vector2 ray = new Vector2(Mathf.Cos(angle), Mathf.Sin(angle));
                Vector2 from = center + ray * spread * .95f;
                Vector2 to = center + ray * (1f + spread * (i % 2 == 0 ? .95f : .45f));
                if (weapon == Weapon.Sword && i < 2)
                {
                    Vector2 axis = (cutEnd - origin).sqrMagnitude > .001f ? (cutEnd - origin).normalized : aim;
                    from = origin - axis * .55f;
                    to = cutEnd + axis * .75f;
                    line.startWidth = line.endWidth = (i == 0 ? .32f : .092f) * (1f - t);
                    line.startColor = line.endColor = i == 0
                        ? new Color(.12f, .86f, 1f, .62f * (1f - t))
                        : new Color(1f, 1f, 1f, 1f - t);
                    line.SetPosition(0, from);
                    line.SetPosition(1, to);
                    continue;
                }
                else if (weapon == Weapon.Spear && i < 3)
                {
                    from = origin + side * ((i - 1) * .28f);
                    to = center + aim * (1f + spread * (i == 1 ? 2.6f : 1.5f));
                }
                else if (weapon == Weapon.Bow && i < 5)
                {
                    from = origin + side * ((i - 3) * .18f);
                    to = origin + aim * (1f + spread * 2f);
                }
                line.SetPosition(0, from);
                line.SetPosition(1, from + (to - from) * scale);
            }
            yield return null;
        }
        foreach (var line in executionLines) if (line) line.enabled = false;
        executionBurst = null;
    }
}

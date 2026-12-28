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
        float range = selected == Weapon.Sword ? swordExecutionRange : executionRange;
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

        var target = executionTarget;
        executionTarget = null;
        var life = target.GetComponent<EnemyLife>();
        Vector2 center = target.FormationBody.center;
        Vector2 aim = selected == Weapon.Bow ? GetBowAim(Mouse.current) : (center - origin).normalized;
        direction = facing = Mathf.Abs(center.x - origin.x) < .01f ? facing : Mathf.Sign(center.x - origin.x);
        if (aim.sqrMagnitude < .01f) aim = Vector2.right * facing;
        CancelBowCharge();
        nextExecutionTime = Time.time + executionRecovery;
        nextAttackTime = Mathf.Max(nextAttackTime, nextExecutionTime);
        switch (selected)
        {
            case Weapon.Sword:
                ExecuteSword(origin, target.FormationBody);
                break;
            case Weapon.Spear:
                StartFlurry(target, life, aim);
                return true;
            case Weapon.Hammer:
                ShowWeapon(.25f, false);
                PatchVfx.Play("Break", center, scale: 1.7f);
                HammerImpact(target, center);
                break;
            case Weapon.Bow:
                float attackReady = nextAttackTime;
                FireBow(aim, 1f);
                nextAttackTime = Mathf.Max(nextAttackTime, attackReady);
                recoilBody = bodyCollider.attachedRigidbody;
                recoilVelocity = -aim * executionRecoil;
                recoilUntil = Time.time + .14f;
                PatchVfx.Play("Arrow", center, angle: SwordAngle(aim), scale: 2f);
                break;
        }
        PlayExecutionBurst(selected, origin, center, aim);
        // Death can synchronously open rewards and cancel the player's actions.
        life.TakeDamage(float.PositiveInfinity);
        return true;
    }

    private void ExecuteSword(Vector2 origin, Bounds victim)
    {
        float side = victim.extents.x + bodyCollider.bounds.extents.x + .12f;
        float travel = Mathf.Abs(victim.center.x - origin.x) + side;
        Vector2 axis = Vector2.right * facing;
        var body = bodyCollider.attachedRigidbody;
        if (body && Mathf.Abs(victim.center.y - origin.y) < 1.25f)
        {
            bodyCollider.Cast(axis, executionFilter, executionPath, travel);
            foreach (var hit in executionPath)
                if (hit.collider.CompareTag("Ground") && Vector2.Dot(hit.normal, axis) < -.01f)
                    travel = Mathf.Min(travel, Mathf.Max(0f, hit.distance - .04f));
            Vector2 end = origin + axis * travel;
            // Only cross if the entire body fits behind the victim on solid footing.
            var support = Physics2D.RaycastAll(end, Vector2.down, bodyCollider.bounds.extents.y + .5f);
            bool safe = false;
            foreach (var hit in support)
                if (!hit.collider.isTrigger && hit.collider.CompareTag("Ground") && hit.normal.y > .5f)
                    safe = true;
            var landing = Physics2D.OverlapBoxAll(end, (Vector2)bodyCollider.bounds.size * .96f, 0f);
            foreach (var hit in landing)
                if (!hit.isTrigger && (hit.CompareTag("Ground") || hit.GetComponentInParent<EnemyController>()))
                    safe = false;
            if (safe && travel >= Mathf.Abs(victim.center.x - origin.x) + side - .08f)
            {
                PatchVfx.Play("Dash", origin, angle: SwordAngle(axis));
                body.position += axis * travel;
                facing = -facing;
                axis = -axis;
            }
        }
        PatchVfx.Play("Break", victim.center, angle: SwordAngle(axis), scale: 1.25f);
    }

    private const float FlurryInterval = .06f;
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
        float duration = FlurryHits * FlurryInterval;
        nextAttackTime = Mathf.Max(nextAttackTime, Time.time + duration + executionRecovery);
        target.HoldForFlurry(duration + .1f);
        flurryEffect = PatchVfx.Play("Flurry", target.FormationBody.center, target.transform,
            SwordAngle(aim), seconds: duration, order: 15, scale: 1f);
        TickFlurry();
    }

    private void CancelFlurry()
    {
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
        if (Vector2.Distance(origin, center) > executionRange + .6f || ExecutionBlocked(origin, center))
        {
            CancelFlurry();
            return;
        }
        float age = Time.time - flurryStarted;
        while (flurryCount < FlurryHits && age >= flurryCount * FlurryInterval)
        {
            flurryCount++;
            ShowWeapon(FlurryInterval, false);
            // Stunned damage multiplies by 1.3. Reserve the kill for the launch.
            flurryLife.TakeFlurryHit(Mathf.Min(flurryDamage, flurryLife.CurrentHealth * .4f));
            if (!flurryLife || flurryLife.IsDead) { CancelFlurry(); return; }
        }
        if (age < FlurryHits * FlurryInterval) return;
        var target = flurryTarget;
        var life = flurryLife;
        CancelFlurry();
        ShowWeapon(.18f, false);
        PlayExecutionBurst(Weapon.Spear, origin, center, (center - origin).normalized);
        PatchVfx.Play("CritHit", center, order: 17, scale: 2f);
        target.ReceiveKnockback(direction, 16f, 5f, .35f, 0f);
        life.FinishAfterLaunch();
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

    private static void MarkerRect(Vector2 center, float width, float height, Color color)
    {
        GUI.color = color;
        GUI.DrawTexture(new Rect(center.x - width * .5f, center.y - height * .5f,
            width, height), Texture2D.whiteTexture);
    }

    private void DrawExecutionPrompt()
    {
        if (!executionTarget || executionCandidates.Count == 0) return;
        var cam = Camera.main;
        if (!cam) return;
        var matrix = GUI.matrix;
        var tint = GUI.color;
        var ink = new Color32(23, 14, 31, 245);
        float unit = Mathf.Clamp(Screen.height / 900f, .8f, 1.8f);
        // Draw the selected blade last so neighbouring diamonds cannot cover it.
        for (int i = 0; i <= executionCandidates.Count; i++)
        {
            bool active = i == executionCandidates.Count;
            var enemy = active ? executionTarget : executionCandidates[i];
            if (!enemy || !enemy.IsPoiseStunned || (!active && enemy == executionTarget)) continue;
            var bounds = enemy.FormationBody;
            var p = cam.WorldToScreenPoint(new Vector3(bounds.center.x, bounds.max.y + 1f, bounds.center.z));
            if (p.z <= 0f) continue;
            var c = new Vector2(Mathf.Round(p.x), Mathf.Round(Screen.height - p.y - 20f * unit));
            float size = unit * (active ? 24f + Mathf.Sin(Time.time * 8f) : 16f);
            GUIUtility.RotateAroundPivot(45f, c);
            MarkerRect(c, size + 4 * unit, size + 4 * unit, ink);
            MarkerRect(c, size, size, active ? new Color32(255, 215, 107, 255) : new Color32(255, 119, 93, 255));
            MarkerRect(c, size - 4 * unit, size - 4 * unit, active ? new Color32(142, 29, 41, 255) : ink);
            GUI.matrix = matrix;
            if (!active) continue;
            GUIUtility.RotateAroundPivot(32f, c);
            MarkerRect(c + Vector2.up * 6 * unit, 3 * unit, 8 * unit, Color.black);
            MarkerRect(c + Vector2.down * 3 * unit, 4 * unit, 12 * unit, Color.white);
            MarkerRect(c + Vector2.down * 10 * unit, 2 * unit, 2 * unit, Color.white);
            MarkerRect(c + Vector2.up * 3 * unit, 12 * unit, 2 * unit, Color.yellow);
            MarkerRect(c + Vector2.up * 9 * unit, 4 * unit, 3 * unit, Color.yellow);
            GUI.matrix = matrix;
        }
        GUI.color = tint;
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
                line.startWidth = (i < 2 ? .21f : .09f) * (1f - t);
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
                        line.SetPosition(j, point);
                    }
                    continue;
                }
                float angle = i * 2.4f;
                Vector2 ray = new Vector2(Mathf.Cos(angle), Mathf.Sin(angle));
                Vector2 from = center + ray * spread * .95f;
                Vector2 to = center + ray * (1f + spread * (i % 2 == 0 ? .95f : .45f));
                if (weapon == Weapon.Sword && i < 2)
                {
                    Vector2 cut = new Vector2(1f, i == 0 ? .65f : -.65f);
                    from = center - cut * (1.5f - t);
                    to = center + cut * (.8f + spread * 1.6f);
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
                line.SetPosition(1, to);
            }
            yield return null;
        }
        foreach (var line in executionLines) if (line) line.enabled = false;
        executionBurst = null;
    }
}

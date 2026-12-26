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
            if (!life || life.IsDead) continue;
            Vector2 center = enemy.FormationBody.center;
            float distance = (center - origin).sqrMagnitude;
            if (distance > nearest || (best && distance == nearest &&
                enemy.GetInstanceID() >= best.GetInstanceID()) || ExecutionBlocked(origin, center)) continue;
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
                ShowWeapon(.2f, false);
                PatchVfx.Play("Thrust", center, angle: SwordAngle(aim), scale: 2f);
                ExecutionImpact(target, center, aim, false);
                break;
            case Weapon.Hammer:
                ShowWeapon(.25f, false);
                PatchVfx.Play("Slam", center, scale: 1.7f);
                ExecutionImpact(target, center, aim, true);
                break;
            case Weapon.Bow:
                float attackReady = nextAttackTime;
                FireBow(aim, 1f);
                nextAttackTime = Mathf.Max(nextAttackTime, attackReady);
                recoilBody = bodyCollider.attachedRigidbody;
                recoilVelocity = -aim * executionRecoil;
                recoilUntil = Time.time + .14f;
                PatchVfx.Play("Charge", origin, angle: SwordAngle(aim), scale: 2f);
                break;
        }
        PatchVfx.Play("CritHit", center, order: 16, scale: 2f);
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
        PlaySwordSwing(axis);
    }

    private void ExecutionImpact(EnemyController victim, Vector2 center, Vector2 aim, bool hammer)
    {
        executionSplash.Clear();
        Physics2D.OverlapCircle(center, 3f, executionFilter, executionHits);
        foreach (var hit in executionHits)
        {
            var enemy = hit.GetComponentInParent<EnemyController>();
            if (!enemy || enemy == victim || !executionSplash.Add(enemy)) continue;
            Vector2 delta = (Vector2)enemy.FormationBody.center - center;
            if (delta.sqrMagnitude > 9f || ExecutionBlocked(center, center + delta)) continue;
            if (hammer)
                enemy.ReceiveKnockback(Mathf.Sign(delta.x), 10f, 4f, .2f, 0f);
            else if (Vector2.Dot(delta, aim) > 0f && Mathf.Abs(delta.x * aim.y - delta.y * aim.x) < .65f)
                enemy.ReceiveSpearImpulse(aim * 7f);
        }
    }

    private void DrawExecutionPrompt()
    {
        if (!executionTarget || !executionTarget.IsPoiseStunned || !Camera.main) return;
        Bounds b = executionTarget.FormationBody;
        Vector3 point = Camera.main.WorldToScreenPoint(new Vector3(b.center.x, b.max.y, b.center.z));
        if (point.z <= 0f) return;
        GUI.Box(new Rect(point.x - 24f, Screen.height - point.y - 54f, 48f, 25f), executionKey.ToString());
    }
}

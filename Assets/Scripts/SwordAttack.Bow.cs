using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;

public sealed partial class SwordAttack
{
    [Header("Bow (unlimited ammo)")]
    [SerializeField, Min(.05f)] private float bowChargeDuration = 1.2f;
    [SerializeField, Min(.1f)] private float bowMinSpeed = 6f;
    [SerializeField, Min(.1f)] private float bowMaxSpeed = 20f;
    [SerializeField, Min(0f)] private float bowDamageMultiplier = 1f;
    [SerializeField, Min(.05f)] private float bowCooldown = .35f;
    [SerializeField, Min(.1f)] private float bowProjectileLifetime = 4f;
    [SerializeField, Min(0f)] private float bowGravityMultiplier = 1f;

    private bool bowCharging;
    private float bowChargeStartedAt;
    private LineRenderer bowArc, bowString;
    private int bowRoomGeneration;
    private readonly List<BowShot> bowShots = new();

    private sealed class BowShot
    {
        public Vector2 position, velocity, gravity;
        public float damage, remaining;
        public LineRenderer visual;
    }

    private float BowCharge => bowCharging
        ? Mathf.Clamp01((Time.time - bowChargeStartedAt) / Mathf.Max(.05f, bowChargeDuration))
        : 0f;

    private string BowHint => bowCharging ? $"Charging {BowCharge:P0} / Release LMB"
        : Time.time < nextAttackTime ? $"Bow cooldown {nextAttackTime - Time.time:F1}s"
        : "Hold LMB / Release to fire (unlimited)";

    private void UpdateBow()
    {
        Mouse mouse = Mouse.current;
        if (mouse == null)
        {
            CancelBowCharge();
            return;
        }

        if (mouse.leftButton.wasPressedThisFrame && Time.time >= nextAttackTime)
        {
            bowChargeStartedAt = Time.time;
            bowCharging = true;
        }
        if (!bowCharging) return;

        Vector2 aim = GetBowAim(mouse);
        if (mouse.leftButton.wasReleasedThisFrame)
        {
            float charge = BowCharge;
            CancelBowCharge();
            FireBow(aim, charge);
            return;
        }
        // Lost focus/input must never turn a cancelled charge into a shot.
        if (!mouse.leftButton.isPressed)
        {
            CancelBowCharge();
            return;
        }
        RenderBow(aim, BowCharge);
    }

    private Vector2 GetBowAim(Mouse mouse)
    {
        Vector2 origin = bodyCollider.bounds.center;
        Camera cam = Camera.main;
        if (cam != null)
        {
            Ray ray = cam.ScreenPointToRay(mouse.position.ReadValue());
            Plane plane = new Plane(Vector3.forward, bodyCollider.bounds.center);
            if (plane.Raycast(ray, out float distance))
            {
                Vector2 delta = (Vector2)ray.GetPoint(distance) - origin;
                if (delta.sqrMagnitude > .0001f) return delta.normalized;
            }
        }
        return Vector2.right * facing;
    }

    private void RenderBow(Vector2 aim, float charge)
    {
        if (slashLine == null || slashMaterial == null) return;
        if (bowArc == null)
        {
            bowArc = MakeLine("Bow charge arc");
            bowArc.positionCount = 7;
            bowArc.widthMultiplier = .085f;
            bowString = MakeLine("Bow string");
            bowString.positionCount = 3;
            bowString.widthMultiplier = .035f;
        }
        Vector2 origin = bodyCollider.bounds.center;
        Vector2 side = new Vector2(-aim.y, aim.x);
        Vector2 grip = origin + aim * .65f;
        bowArc.enabled = bowString.enabled = true;
        Color tint = Color.Lerp(new Color(.65f, .42f, .22f), new Color(1f, .85f, .4f), charge);
        bowArc.startColor = bowArc.endColor = tint;
        bowString.startColor = bowString.endColor = Color.white;
        for (int i = 0; i < 7; i++)
        {
            float t = i / 3f - 1f;
            bowArc.SetPosition(i, grip + side * t * .65f - aim * t * t * .32f);
        }
        bowString.SetPosition(0, bowArc.GetPosition(0));
        bowString.SetPosition(1, grip - aim * Mathf.Lerp(.34f, .8f, charge));
        bowString.SetPosition(2, bowArc.GetPosition(6));
    }

    private void CancelBowCharge()
    {
        bowCharging = false;
        if (bowArc != null) bowArc.enabled = false;
        if (bowString != null) bowString.enabled = false;
    }

    private void FireBow(Vector2 aim, float charge)
    {
        nextAttackTime = Time.time + Mathf.Max(.05f, bowCooldown);
        float speed = Mathf.Lerp(Mathf.Max(.1f, bowMinSpeed),
            Mathf.Max(.1f, Mathf.Max(bowMinSpeed, bowMaxSpeed)), Mathf.Clamp01(charge));
        float power = CardManager.Instance != null
            ? CardManager.Instance.GetModifiedStatValue(
                EffectTarget.Player, StatType.AttackPower, baseAttackPower)
            : baseAttackPower;
        Rigidbody2D body = GetComponent<Rigidbody2D>();
        var shot = new BowShot
        {
            position = bodyCollider.bounds.center,
            velocity = aim * speed,
            // Use the applied room gravity, never the pending card value.
            gravity = Physics2D.gravity * (body != null ? body.gravityScale : 1f)
                * Mathf.Max(0f, bowGravityMultiplier),
            damage = Mathf.Max(0f, power) * Mathf.Max(0f, bowDamageMultiplier),
            remaining = Mathf.Max(.1f, bowProjectileLifetime)
        };
        if (slashLine != null && slashMaterial != null)
        {
            shot.visual = MakeLine("Bow projectile");
            shot.visual.positionCount = 2;
            shot.visual.widthMultiplier = .08f;
            shot.visual.startColor = new Color(.85f, .62f, .32f);
            shot.visual.endColor = Color.white;
            shot.visual.enabled = true;
        }
        bowShots.Add(shot);
        RenderBowShot(shot);
    }

    private void FixedUpdate()
    {
        // Projectiles outlive weapon switching but not a room transition.
        int generation = bowRoomGeneration;
        for (int i = bowShots.Count - 1; i >= 0; i--)
        {
            BowShot shot = bowShots[i];
            float dt = Mathf.Min(Time.fixedDeltaTime, shot.remaining);
            Vector2 end = shot.position + (shot.velocity + shot.gravity * (.5f * dt)) * dt;
            float nearest = float.PositiveInfinity;
            EnemyLife target = null;
            bool collision = false;
            foreach (var hit in Physics2D.LinecastAll(shot.position, end))
            {
                Collider2D collider = hit.collider;
                if (collider == null || collider.isTrigger || hit.distance > nearest) continue;
                if (collider.CompareTag("Ground"))
                {
                    nearest = hit.distance;
                    target = null;
                    collision = true;
                    continue;
                }
                var enemy = collider.GetComponentInParent<EnemyLife>();
                if (enemy == null || enemy.IsDead || (collision && hit.distance >= nearest)) continue;
                nearest = hit.distance;
                target = enemy;
                collision = true;
            }

            shot.remaining -= dt;
            if (collision || shot.remaining <= 0f)
            {
                RemoveBowShot(i);
                if (target != null) target.TakeDamage(shot.damage);
                // A final hit may synchronously advance the stage.
                if (generation != bowRoomGeneration) return;
                continue;
            }
            shot.position = end;
            shot.velocity += shot.gravity * dt;
            RenderBowShot(shot);
        }
    }

    private static void RenderBowShot(BowShot shot)
    {
        if (shot.visual == null) return;
        Vector2 axis = shot.velocity.normalized;
        shot.visual.SetPosition(0, shot.position - axis * .55f);
        shot.visual.SetPosition(1, shot.position);
    }

    private void RemoveBowShot(int index)
    {
        var shot = bowShots[index];
        bowShots.RemoveAt(index);
        if (shot.visual == null) return;
        shot.visual.enabled = false;
        Destroy(shot.visual.gameObject);
    }

    public void ClearBowProjectiles()
    {
        bowRoomGeneration++;
        CancelBowCharge();
        for (int i = bowShots.Count - 1; i >= 0; i--) RemoveBowShot(i);
    }
}

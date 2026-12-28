using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;

public sealed partial class SwordAttack
{
    [Header("Bow (unlimited ammo)")]
    [SerializeField, Min(.05f)] private float bowChargeDuration = 1.2f;
    [SerializeField, Min(.1f)] private float bowMinSpeed = 14f;
    [SerializeField, Min(.1f)] private float bowMaxSpeed = 20f;
    [SerializeField, Min(0f)] private float bowDamageMultiplier = 1f;
    [SerializeField, Min(.05f)] private float bowCooldown = .35f;
    [SerializeField, Min(.1f)] private float bowProjectileLifetime = 4f;
    [SerializeField, Min(0f)] private float bowGravityMultiplier = 1f;

    [Header("Bow camera")]
    [SerializeField, Range(1f, 2f)] private float bowViewScale = 1.45f;
    [SerializeField, Min(.05f)] private float bowViewReturnTime = .3f;
    private Camera bowCamera;
    private float bowHomeSize, bowViewBlend;

    private void DrawBowView(Camera view)
    {
        if (!view || !view.orthographic || brakeCam) return;
        if (bowCamera != view)
        {
            ResetBowView();
            bowCamera = view;
            bowHomeSize = view.orthographicSize;
        }
        // Ease back toward the new charge if another draw starts during recovery.
        bowViewBlend = Mathf.MoveTowards(bowViewBlend, BowCharge, Time.unscaledDeltaTime / bowViewReturnTime);
        bowCamera.orthographicSize = bowHomeSize * Mathf.SmoothStep(1f, bowViewScale, bowViewBlend);
    }

    private void ReturnBowView()
    {
        if (!bowCamera) return;
        bowViewBlend = Mathf.MoveTowards(bowViewBlend, 0f, Time.unscaledDeltaTime / bowViewReturnTime);
        if (bowViewBlend <= 0f) ResetBowView();
        else bowCamera.orthographicSize = bowHomeSize * Mathf.SmoothStep(1f, bowViewScale, bowViewBlend);
    }

    private void ResetBowView()
    {
        if (bowCamera) bowCamera.orthographicSize = bowHomeSize;
        bowCamera = null;
        bowViewBlend = 0f;
    }

    [Header("Bow trajectory preview")]
    [SerializeField, Min(.1f)] private float bowPreviewSpacing = .45f;
    [SerializeField, Min(.01f)] private float bowPreviewWidth = .065f;
    [SerializeField, Range(8, 128)] private int bowPreviewMaxDashes = 80;
    [SerializeField] private Color bowPreviewColor = new Color(1f, 1f, 1f, .65f);
    private readonly List<LineRenderer> bowPreviewDashes = new();
    private readonly List<Vector2> bowPreviewPoints = new();
    private readonly List<float> bowPreviewDistances = new();
    private readonly List<RaycastHit2D> bowCastHits = new();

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
            CommitFollowup();
            bowChargeStartedAt = Time.time;
            bowCharging = true;
        }
        // The equipped bow follows the cursor even before drawing the string.
        // The player prefab's camera is untagged. Match the sword's aim camera.
        Camera view = GetComponentInChildren<Camera>();
        if (!view || !view.isActiveAndEnabled) view = Camera.main;
        // Aim through the same projection used to display the preview.
        if (bowCharging && mouse.leftButton.isPressed) DrawBowView(view);
        Vector2 aim = GetBowAim(mouse, view);
        if (!bowCharging)
        {
            RenderBow(aim, 0f);
            return;
        }

        float charge = BowCharge;
        // Bow orientation, preview and release all use the same direct aim.
        if (mouse.leftButton.wasReleasedThisFrame)
        {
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
        RenderBow(aim, charge);
        RenderBowPreview(aim, charge);
    }

    private Vector2 GetBowAim(Mouse mouse, Camera cam = null)
    {
        Vector2 origin = bodyCollider.bounds.center;
        if (!cam) cam = Camera.main;
        if (cam != null)
        {
            Ray ray = cam.ScreenPointToRay(ParryAimPixel(cam, mouse.position.ReadValue()));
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
        bowArc.startColor = bowArc.endColor = new Color(.65f, .42f, .22f);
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
        HideBowPreview();
    }

    private void HideBowPreview()
    {
        foreach (var dash in bowPreviewDashes)
            if (dash != null) dash.enabled = false;
    }

    private float BowLaunchSpeed(float charge)
        => Mathf.Lerp(Mathf.Max(.1f, bowMinSpeed),
            Mathf.Max(.1f, Mathf.Max(bowMinSpeed, bowMaxSpeed)), Mathf.Clamp01(charge));

    private Vector2 BowLaunchVelocity(Vector2 aim, float charge)
        => aim * BowLaunchSpeed(charge);

    private Vector2 BowRoomGravity()
    {
        Rigidbody2D body = GetComponent<Rigidbody2D>();
        // Use the applied room gravity, never the pending card value.
        return Physics2D.gravity * (body != null ? body.gravityScale : 1f)
            * Mathf.Max(0f, bowGravityMultiplier);
    }

    private static Vector2 BowStep(Vector2 position, Vector2 velocity, Vector2 gravity, float dt)
        => position + (velocity + gravity * (.5f * dt)) * dt;

    private bool TryGetBowCollision(Vector2 start, Vector2 end,
        out Vector2 point, out EnemyLife target)
    {
        float nearest = float.PositiveInfinity;
        target = null;
        point = end;
        bool collision = false;
        var filter = new ContactFilter2D { useTriggers = false };
        bowCastHits.Clear();
        Physics2D.Linecast(start, end, filter, bowCastHits);
        foreach (var hit in bowCastHits)
        {
            Collider2D collider = hit.collider;
            if (collider == null || collider.isTrigger || hit.distance > nearest) continue;
            if (collider.CompareTag("Ground"))
            {
                nearest = hit.distance;
                point = hit.point;
                target = null;
                collision = true;
                continue;
            }
            var enemy = collider.GetComponentInParent<EnemyLife>();
            if (enemy == null || enemy.IsDead || (collision && hit.distance >= nearest)) continue;
            nearest = hit.distance;
            point = hit.point;
            target = enemy;
            collision = true;
        }
        return collision;
    }

    private void RenderBowPreview(Vector2 aim, float charge)
    {
        if (slashLine == null || slashMaterial == null) return;
        Vector2 position = bodyCollider.bounds.center;
        Vector2 velocity = BowLaunchVelocity(aim, charge);
        Vector2 gravity = BowRoomGravity();
        float remaining = Mathf.Max(.1f, bowProjectileLifetime);
        float total = 0f;
        bowPreviewPoints.Clear();
        bowPreviewDistances.Clear();
        bowPreviewPoints.Add(position);
        bowPreviewDistances.Add(total);

        // Match the game's projectile simulation; stop at the first currently
        // occupied hit surface. Moving enemies may change position after release.
        for (int step = 0; step < 512 && remaining > 0f; step++)
        {
            float dt = Mathf.Min(Time.fixedDeltaTime, remaining);
            if (dt <= 0f) break;
            Vector2 end = BowStep(position, velocity, gravity, dt);
            bool hit = TryGetBowCollision(position, end, out Vector2 point, out _);
            var rock=V144Rock.FirstOnSegment(position,end,out Vector2 rockPoint);
            if(rock && (!hit || (rockPoint-position).sqrMagnitude<(point-position).sqrMagnitude))
            {point=rockPoint;hit=true;}
            total += Vector2.Distance(position, point);
            bowPreviewPoints.Add(point);
            bowPreviewDistances.Add(total);
            if (hit) break;
            position = end;
            velocity += gravity * dt;
            remaining -= dt;
        }

        // Reuse a bounded pool of small line segments. Resample by distance
        // so the marks do not bunch up on slow parts of the game path.
        int maxDashes = Mathf.Clamp(bowPreviewMaxDashes, 8, 128);
        float spacing = Mathf.Max(.1f, bowPreviewSpacing, total / maxDashes);
        int used = 0, segment = 1;
        for (float distance = spacing * .5f; distance < total && used < maxDashes; distance += spacing)
        {
            Vector2 a = PreviewPointAt(distance, ref segment);
            Vector2 b = PreviewPointAt(Mathf.Min(total, distance + spacing * .4f), ref segment);
            if (used == bowPreviewDashes.Count)
            {
                LineRenderer line = MakeLine("Bow path dash");
                line.positionCount = 2;
                line.numCapVertices = 2;
                bowPreviewDashes.Add(line);
            }
            LineRenderer dash = bowPreviewDashes[used++];
            dash.widthMultiplier = bowPreviewWidth;
            dash.startColor = dash.endColor = bowPreviewColor;
            dash.SetPosition(0, a);
            dash.SetPosition(1, b);
            dash.enabled = true;
        }
        for (int i = used; i < bowPreviewDashes.Count; i++)
            bowPreviewDashes[i].enabled = false;
    }

    private Vector2 PreviewPointAt(float distance, ref int segment)
    {
        while (segment < bowPreviewDistances.Count - 1 &&
            bowPreviewDistances[segment] < distance) segment++;
        float start = bowPreviewDistances[segment - 1];
        float length = bowPreviewDistances[segment] - start;
        return Vector2.Lerp(bowPreviewPoints[segment - 1], bowPreviewPoints[segment],
            length > .00001f ? (distance - start) / length : 0f);
    }

    private void FireBow(Vector2 aim, float charge)
    {
        nextAttackTime = Time.time + Mathf.Max(.05f, bowCooldown);
        float power = CardManager.Instance != null
            ? CardManager.Instance.GetModifiedStatValue(
                EffectTarget.Player, StatType.AttackPower, baseAttackPower)
            : baseAttackPower;
        var shot = new BowShot
        {
            position = bodyCollider.bounds.center,
            velocity = BowLaunchVelocity(aim, charge),
            gravity = BowRoomGravity(),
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
        TickSpear();
        // Projectiles outlive weapon switching but not a room transition.
        int generation = bowRoomGeneration;
        for (int i = bowShots.Count - 1; i >= 0; i--)
        {
            BowShot shot = bowShots[i];
            float dt = Mathf.Min(Time.fixedDeltaTime, shot.remaining);
            Vector2 end = BowStep(shot.position, shot.velocity, shot.gravity, dt);
            bool collision = TryGetBowCollision(shot.position, end, out Vector2 impactPoint, out EnemyLife target);
            var rock=V144Rock.FirstOnSegment(shot.position,end,out Vector2 rockPoint,dt);
            if(rock && (!collision || (rockPoint-shot.position).sqrMagnitude<(impactPoint-shot.position).sqrMagnitude))
            { rock.Remove(); impactPoint=rockPoint; collision=true; target=null; }

            shot.remaining -= dt;
            if (collision || shot.remaining <= 0f)
            {
                if (collision) PatchVfx.Play("Arrow", impactPoint, null, SwordAngle(shot.velocity), target: target != null ? target.transform : transform);
                RemoveBowShot(i);
                if (target != null)
                {
                    bool parryUsed=false;
                    var controller=target.GetComponent<EnemyController>();
                    bool deflected = false;
                    float impact=shot.damage>0f ? BasicHitPoise(controller,1f,ref parryUsed,out deflected) : 1f;
                    target.TakeDamage(shot.damage);
                    if (!deflected && target != null && !target.IsDead && shot.damage > 0f)
                        controller?.ReceivePoiseDamage(impact);
                }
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
        wheelPending = false;
        ResetBowView();
        ResetSpearView();
        StopSpear();
        bowRoomGeneration++;
        CancelBowCharge();
        for (int i = bowShots.Count - 1; i >= 0; i--) RemoveBowShot(i);
    }
}

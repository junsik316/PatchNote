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

    [Header("Rapid shot")]
    [SerializeField, Min(.04f)] float rapidInterval = .2f;
    [SerializeField, Min(.1f)] float rapidRange = 10f;
    [SerializeField, Min(.1f)] float rapidSpeed = 32f;
    [SerializeField, Min(0f)] float rapidDamage = .35f;
    [SerializeField, Min(0f)] float rapidPoise = .25f;
    [Header("Power shot")]
    [SerializeField, Min(1f)] float fullDrawDamage = 3f;
    [SerializeField, Min(1f)] float fullDrawPoise = 2f;
    [SerializeField, Range(0, 5)] int fullDrawPierces = 1;
    [Header("Air aim")]
    [SerializeField, Range(.05f,1f)] float airAimScale = .2f;
    [SerializeField, Min(0f)] float airAimDuration = 2f;
    [SerializeField, Range(0f,.1f)] float airAimBlur = .025f;
    bool airAim, airAimSpent;
    float airAimEnd, rapidPullUntil;

    void UpdateAirAim()
    {
        if (motor.isOnGround || Time.unscaledTime >= airAimEnd) EndAirAim();
        if (motor.isOnGround || airAimSpent || airAimDuration <= 0f) return;
        airAimSpent = airAim = true;
        airAimEnd = Time.unscaledTime + airAimDuration;
        EnsureCombatView();
        SyncCombatClock();
    }

    void EndAirAim()
    {
        if (!airAim) return;
        airAim = false;
        SyncCombatClock();
    }

    [Header("Bow camera")]
    [SerializeField, Range(1f, 2f)] private float bowViewScale = 1.45f;
    [SerializeField, Min(.05f)] private float bowViewReturnTime = .3f;
    private Camera bowCamera;
    private float bowHomeSize, bowViewBlend;

    private void DrawBowView(Camera view)
    {
        if (!view || brakeCam) return;
        if (bowCamera != view)
        {
            ResetBowView();
            bowCamera = view;
            bowHomeSize = view.orthographic ? view.orthographicSize : view.fieldOfView;
        }
        // Ease back toward the new charge if another draw starts during recovery.
        bowViewBlend = Mathf.MoveTowards(bowViewBlend, BowCharge, Time.unscaledDeltaTime / bowViewReturnTime);
        ApplyBowZoom();
    }

    private void ReturnBowView()
    {
        if (!bowCamera) return;
        bowViewBlend = Mathf.MoveTowards(bowViewBlend, 0f, Time.unscaledDeltaTime / bowViewReturnTime);
        if (bowViewBlend <= 0f) ResetBowView();
        else ApplyBowZoom();
    }

    private void ApplyBowZoom()
    {
        float scale = Mathf.SmoothStep(1f, bowViewScale, bowViewBlend);
        if (bowCamera.orthographic) bowCamera.orthographicSize = bowHomeSize * scale;
        else bowCamera.fieldOfView = 2f * Mathf.Rad2Deg *
            Mathf.Atan(Mathf.Tan(bowHomeSize * .5f * Mathf.Deg2Rad) * scale);
    }

    private void ResetBowView()
    {
        if (bowCamera)
        {
            if (bowCamera.orthographic) bowCamera.orthographicSize = bowHomeSize;
            else bowCamera.fieldOfView = bowHomeSize;
        }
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
        public float damage, remaining, poise;
        public int pierces;
        public bool parryUsed;
        public HashSet<EnemyLife> pierced;
        public LineRenderer visual;
    }

    private float BowCharge => bowCharging
        ? Mathf.Clamp01((Time.unscaledTime - bowChargeStartedAt) / Mathf.Max(.05f, bowChargeDuration))
        : 0f;

    private string BowHint => bowCharging
        ? $"Power {BowCharge:P0} / Release RMB" + (airAim ? $"  ·  Focus {Mathf.Max(0f,airAimEnd-Time.unscaledTime):F1}s" : "")
        : "LMB Rapid / Hold RMB Power";

    private void UpdateBow()
    {
        Mouse mouse = Mouse.current;
        if (mouse == null || !Application.isFocused)
        {
            CancelBowCharge();
            return;
        }
        var draw = mouse.rightButton;
        if (draw.wasPressedThisFrame) drawQueued = true;
        if (!bowCharging && drawQueued && Time.time >= nextAttackTime &&
            (draw.isPressed || draw.wasPressedThisFrame))
        {
            CommitFollowup();
            bowChargeStartedAt = Time.unscaledTime;
            drawQueued = false;
            bowCharging = true;
        }
        if (!draw.isPressed) drawQueued = false;
        Camera view = GetComponentInChildren<Camera>();
        if (!view || !view.isActiveAndEnabled) view = Camera.main;
        if (bowCharging && draw.isPressed)
        {
            UpdateAirAim();
            DrawBowView(view);
        }
        Vector2 aim = GetBowAim(mouse, view);
        if (!bowCharging)
        {
            if (!draw.isPressed && (mouse.leftButton.isPressed || mouse.leftButton.wasPressedThisFrame) && Time.time >= nextAttackTime)
            {
                CommitFollowup();
                FireBow(aim, 0f, true);
                rapidPullUntil = Time.time + rapidInterval;
            }
            RenderBow(aim, Mathf.Clamp01((rapidPullUntil-Time.time)/rapidInterval)*.55f);
            return;
        }
        float charge = BowCharge;
        if (!draw.isPressed)
        {
            CancelBowCharge();
            if (draw.wasReleasedThisFrame) FireBow(aim, charge);
            return;
        }
        RenderBow(aim, charge);
        RenderBowPreview(aim, charge);
    }

    private bool drawQueued;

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
        bowString.startColor = bowString.endColor = charge >= 1f ? Color.yellow : Color.white;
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
        drawQueued = false;
        bowCharging = false;
        EndAirAim();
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
        out Vector2 point, out EnemyLife target, HashSet<EnemyLife> ignored = null)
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
            if (enemy == null || enemy.IsDead || (ignored != null && ignored.Contains(enemy)) || (collision && hit.distance >= nearest)) continue;
            nearest = hit.distance;
            point = hit.point;
            target = enemy;
            collision = true;
        }
        return collision;
    }

    readonly HashSet<EnemyLife> previewPierced = new();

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

        previewPierced.Clear();
        int pierces = charge >= 1f ? fullDrawPierces : 0;
        // Match the game's projectile simulation; stop at the first currently
        // occupied hit surface. Moving enemies may change position after release.
        for (int step = 0; step < 512 && remaining > 0f; step++)
        {
            float dt = Mathf.Min(Time.fixedDeltaTime, remaining);
            if (dt <= 0f) break;
            Vector2 end = BowStep(position, velocity, gravity, dt);
            bool hit = TryGetBowCollision(position, end, out Vector2 point, out EnemyLife victim, previewPierced);
            while (hit && victim && previewPierced.Count < pierces)
            {
                previewPierced.Add(victim);
                hit = TryGetBowCollision(position, end, out point, out victim, previewPierced);
            }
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
            dash.startColor = dash.endColor = charge >= 1f ? new Color(1f,.82f,.3f,bowPreviewColor.a) : bowPreviewColor;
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

    private void FireBow(Vector2 aim, float charge, bool rapid = false, bool finisher = false)
    {
        nextAttackTime = Time.time + (rapid ? rapidInterval : Mathf.Max(.05f, bowCooldown));
        int pierces = !rapid && !finisher && charge >= 1f ? fullDrawPierces : 0;
        float power = CardManager.Instance != null
            ? CardManager.Instance.GetModifiedStatValue(
                EffectTarget.Player, StatType.AttackPower, baseAttackPower)
            : baseAttackPower;
        var shot = new BowShot
        {
            position = bodyCollider.bounds.center,
            velocity = rapid ? aim * rapidSpeed : BowLaunchVelocity(aim, charge),
            gravity = rapid ? Vector2.zero : BowRoomGravity(),
            damage = Mathf.Max(0f,power) * bowDamageMultiplier *
                (finisher ? 1f : rapid ? rapidDamage : Mathf.Lerp(.7f,fullDrawDamage,charge)),
            poise = finisher ? 1f : rapid ? rapidPoise : Mathf.Lerp(.6f,fullDrawPoise,charge),
            pierces = pierces,
            pierced = pierces > 0 ? new HashSet<EnemyLife>() : null,
            remaining = rapid ? rapidRange / rapidSpeed : Mathf.Max(.1f,bowProjectileLifetime)
        };
        if (slashLine != null && slashMaterial != null)
        {
            shot.visual = MakeLine("Bow projectile");
            shot.visual.positionCount = 2;
            shot.visual.widthMultiplier = rapid ? .055f : Mathf.Lerp(.08f,.15f,charge);
            shot.visual.startColor = rapid ? Color.cyan : new Color(1f,.7f,.2f);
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
            var rock = V144Rock.FirstOnSegment(shot.position,end,out Vector2 rockPoint,dt);
            bool stopped = false;
            // Recast the same segment after a pierce so a nearby wall or second
            // enemy is still hit in this physics step. Ignore all colliders of a victim.
            while (true)
            {
                bool collision = TryGetBowCollision(shot.position,end,out Vector2 point,out EnemyLife target,shot.pierced);
                if (rock && (!collision || (rockPoint-shot.position).sqrMagnitude <= (point-shot.position).sqrMagnitude))
                {
                    rock.Remove();
                    if (generation != bowRoomGeneration) return;
                    point = rockPoint;
                    target = null;
                    collision = true;
                }
                if (!collision) break;
                PatchVfx.Play("Arrow",point,null,SwordAngle(shot.velocity),target:target ? target.transform : transform);
                if (!target) { stopped = true; break; }
                bool through = shot.pierces > 0;
                if (through) { shot.pierces--; shot.pierced.Add(target); }
                var controller = target.GetComponent<EnemyController>();
                bool deflected = false;
                float impact = shot.damage > 0f ? BasicHitPoise(controller,shot.poise,ref shot.parryUsed,out deflected) : 0f;
                target.TakeDamage(shot.damage);
                if (generation != bowRoomGeneration) return;
                if (!deflected && target && !target.IsDead && controller && impact > 0f)
                    controller.ReceivePoiseDamage(impact);
                if (!through) { stopped = true; break; }
            }
            shot.remaining -= dt;
            if (stopped || shot.remaining <= 0f)
            {
                RemoveBowShot(i);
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
        airAimSpent = false;
        ResetBowView();
        ResetSpearView();
        StopSpear();
        bowRoomGeneration++;
        CancelBowCharge();
        for (int i = bowShots.Count - 1; i >= 0; i--) RemoveBowShot(i);
    }
}

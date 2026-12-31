using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

public sealed partial class SwordAttack
{
    internal float SpearTopSpeed => motor ? motor.RunSpeed * spearDashSpeedMultiplier : dashSpeed;
    internal bool SpearDashing => motion == Motion.Dash;
    [SerializeField, Min(0f)] float wallImpactScale = 2.2f;
    public bool Braking => motion == Motion.Brake;
    float dashStarted, brakeReady, spearReady, brakeEnd, radius, flareUntil;
    bool leaped, wallBrake, brakeHeld, sliding;
    public float BrakeFacing { get; private set; }
    [SerializeField, Range(.15f, .8f)] float groundSlideDuration = .45f;
    [SerializeField, Range(.04f, .2f)] float brakeBlur = .105f;
    [SerializeField, Range(0, 30)] int leapAssistDegrees = 15;
    const float BrakeDuration = 2f;
    [SerializeField, Range(0f, .5f)] float leapInputDelay = .25f;
    [SerializeField, Range(1.25f, 2.5f)] float throwViewScale = 1.65f;
    [SerializeField, Range(0f, .5f)] float throwBufferRatio = .20f;
    bool aimingThrow;

    // Keep a full-distance leap selectable outside the ring. Use a smaller
    // return margin so small cursor movements do not toggle the camera.
    float ThrowThreshold => radius * (1f + throwBufferRatio * (aimingThrow ? .5f : 1f));
    float throwZoom;
    float brakeStarted, brakeProgress;
    PatchVfx slideFx;
    Vector2 brakeAim, wallPoint;
    Rigidbody2D brakeBody;
    RigidbodyConstraints2D savedLocks;
    readonly List<Collider2D> probes = new();
    readonly List<RaycastHit2D> spearHits = new();
    // Snapshot the aim and charge before paying for the leap. Re-aiming a
    // throw during the remaining brake window must not rotate this launch.
    Vector2 leapAxis, surfaceNormal, dashOrigin;
    float launchCharge, launchRemaining, carryRatio;
    bool launching, carrying;
    Vector2 DashAxis => launching ? leapAxis : Vector2.right * direction;

    void ResetLaunch()
    {
        launching = carrying = false;
        launchRemaining = 0;
    }

    void StartLaunch()
    {
        launching = true;
        launchRemaining = Mathf.Lerp(.15f, .30f, launchCharge) * (wallBrake ? 1.5f : 1f);
        carryRatio = Mathf.Lerp(.40f, .85f, launchCharge);
        brakeBody.linearVelocity = leapAxis * dashSpeed;
    }

    float AdvanceLaunch(float verticalSpeed)
    {
        if (launching && launchRemaining > .00001f)
        {
            launchRemaining -= Time.fixedDeltaTime;
            return 0f;
        }
        if (launching)
        {
            launching = false;
            verticalSpeed = leapAxis.y * dashSpeed * carryRatio;
            carrying = Mathf.Abs(verticalSpeed) > .01f;
        }
        else if (carrying && (motor.isOnGround || verticalSpeed * leapAxis.y <= 0))
            carrying = false;
        return verticalSpeed;
    }

    [Header("Spear breakthrough")]
    [SerializeField, Range(.5f, 1f)] float firstTierGain = .84f;
    [SerializeField] bool stopForExecution = true;
    [SerializeField, Min(0f)] float wallRewardCooldown = 3f;
    [SerializeField, Range(.05f,.5f)] float correctionWindow = .24f;
    [SerializeField, Range(.05f,.3f)] float brakeBuffer = .12f;
    [SerializeField, Range(15f,75f)] float wallKickAngle = 45f;
    bool openingDash;
    float wallRewardReady, correctionUntil, bufferedBrakeUntil;
    float lastKick = float.NegativeInfinity;
    Vector2 incomingBrake;

    void HandleSpearSurface(ContactPoint2D hit)
    {
        if (Mouse.current == null || !Mouse.current.rightButton.isPressed)
        {
            CancelWeaponMotion();
            return;
        }
        float now = Time.unscaledTime;
        Vector2 n = hit.normal;
        if (Time.fixedTime == lastKick) return;
        lastKick = Time.fixedTime;
        Vector2 incoming = DashAxis;
        // A downward launch landing on a floor resumes horizontal motion.
        if (n.y > .12f)
        {
            ResetLaunch();
            Vector2 tangent = new Vector2(n.y, -n.x) * direction;
            if (tangent.y > 0f)
            {
                leapAxis = tangent;
                launchRemaining = .10f;
                launching = true;
                carryRatio = .45f;
            }
            bodyCollider.attachedRigidbody.linearVelocity = tangent * dashSpeed;
            return;
        }
        if (n.y < -.7f)
        {
            ResetLaunch();
            bodyCollider.attachedRigidbody.linearVelocity = Vector2.right * direction * dashSpeed;
            return;
        }
        if (!openingDash && DashCharge >= 1f / DashSegments && now >= wallRewardReady &&
            BeginBrake(true, hit.point, n))
        {
            wallRewardReady = now + wallRewardCooldown;
            return;
        }
        ResetLaunch();
        Vector2 move = moveAction != null ? moveAction.ReadValue<Vector2>() : Vector2.zero;
        direction = facing = Mathf.Sign(n.x);
        float angle = wallKickAngle * Mathf.Deg2Rad;
        Vector2 kick = new Vector2(direction * Mathf.Cos(angle), Mathf.Sin(angle));
        if (move.sqrMagnitude > .1f && Vector2.Dot(move.normalized,n) > .15f)
            kick = move.normalized;
        leapAxis = kick;
        launching = true;
        launchRemaining = .18f;
        carryRatio = .65f;
        motor.OnSpearLeap();
        bodyCollider.attachedRigidbody.linearVelocity = kick * dashSpeed;
        correctionUntil = now + correctionWindow;
        Trail(hit.point, incoming);
        Dirt(hit.point,n);
        PatchVfx.Play("WallKick",hit.point,angle:SwordAngle(n),seconds:.28f,
            scale:wallImpactScale,target:transform,unscaledTime:true);
        PatchVfx.Play("CritHit",hit.point,angle:SwordAngle(n),seconds:.16f,
            scale:wallImpactScale*.7f,target:transform,unscaledTime:true);
        leapEdgeStart = now;
        edgeScale = .3f;
    }

    const float ThrowRange = 15f;

    bool BeginBrake(bool wall, Vector2 point, Vector2 normal = default)
    {
        if ((!wall && Time.time < brakeReady) || Time.timeScale <= 0 || !isActiveAndEnabled ||
            Mouse.current == null || !Mouse.current.rightButton.isPressed) return false;
        brakeBody = bodyCollider.attachedRigidbody;
        if (!brakeBody) return false;
        Vector2 incoming = DashAxis;
        incomingBrake = incoming;
        bufferedBrakeUntil = correctionUntil = float.NegativeInfinity;
        surfaceNormal = normal;
        BrakeFacing = Mathf.Abs(incoming.x) > .01f ? -Mathf.Sign(incoming.x) : -direction;
        ResetLaunch();
        brakeStarted = Time.unscaledTime;
        brakeHeld = Mouse.current.leftButton.isPressed;
        sliding = !wall && motor.isOnGround;
        savedLocks = brakeBody.constraints;
        brakeBody.linearVelocity = Vector2.zero;
        brakeBody.constraints |= sliding ? RigidbodyConstraints2D.FreezePositionY : RigidbodyConstraints2D.FreezePosition;
        var stats = GetComponent<PlayerPhysicsEffects>();
        float ratio = stats ? stats.MoveSpeed / Mathf.Max(.01f, stats.baseMoveSpeed) : 1;
        radius = (2 + 3 * DashCharge) * Mathf.Sqrt(Mathf.Max(.01f,ratio)) * (wall ? 1.5f : 1);
        brakeAim = incoming;
        wallPoint = point;
        wallBrake = wall;
        leaped = false;
        brakeEnd = brakeStarted + BrakeDuration;
        brakeProgress = 0f;
        aimingThrow = false;
        motion = Motion.Brake;
        SyncCombatClock();
        StartBrakeView();
        MakeGhosts(bodyCollider.bounds.center, incoming * 1.35f);
        flareUntil = brakeStarted + .16f;
        Bounds b = bodyCollider.bounds;
        if (wall) Dirt(point, surfaceNormal);
        else if (sliding)
        {
            // This sheet extends left of its pivot. Push dirt ahead of the leading foot.
            Vector2 frontFoot = new Vector2(b.center.x + direction * b.extents.x, b.min.y);
            slideFx = PatchVfx.Play("GroundSlide", frontFoot, transform,
                seconds:groundSlideDuration,target:transform,unscaledTime:true);
            if (slideFx) slideFx.GetComponent<SpriteRenderer>().flipX = direction > 0;
        }
        else PatchVfx.Play("AirBrake",b.center,seconds:.3f,target:transform,unscaledTime:true);
        return true;
    }

    void Dirt(Vector2 point, Vector2 normal)
    {
        PatchVfx.Play("DirtImpact",point,angle: SwordAngle(normal)-90, target:transform);
    }

    void TickBrakeSlide()
    {
        if (!sliding) return;
        float t = Mathf.Clamp01((Time.unscaledTime - brakeStarted) / groundSlideDuration);
        if (t >= 1 || !motor.isOnGround)
        {
            StopBrakeSlide();
            return;
        }
        // Keep horizontal collision resolution active while slowing down.
        brakeBody.linearVelocity = Vector2.right * (direction * Mathf.Min(dashSpeed, 24f) * (1f-t));
    }

    void StopBrakeSlide()
    {
        if (!sliding) return;
        sliding = false;
        if (slideFx) slideFx.Stop();
        slideFx = null;
        if (!brakeBody) return;
        brakeBody.linearVelocity = Vector2.zero;
        brakeBody.constraints = savedLocks | RigidbodyConstraints2D.FreezePosition;
    }

    void LeaveBrake()
    {
        StopBrakeSlide();
        brakeRelease = Time.unscaledTime;
        motion = Motion.None;
        if (brakeBody) brakeBody.constraints = savedLocks;
        if (!wallBrake) brakeReady = Time.time + 2;
        HideGuides(0);
        SyncCombatClock();
    }

    bool UpdateBrake()
    {
        var mouse = Mouse.current;
        if (motion == Motion.Dash && Time.timeScale > 0f && mouse != null && playerInput && playerInput.inputIsActive)
        {
            float now = Time.unscaledTime;
            if (mouse.leftButton.wasPressedThisFrame) bufferedBrakeUntil = now + brakeBuffer;
            bool correction = now <= correctionUntil;
            if ((correction && (mouse.leftButton.isPressed || now <= bufferedBrakeUntil)) ||
                (!launching && mouse.leftButton.isPressed && Time.time - dashStarted >= 1f))
                BeginBrake(false, default);
        }
        if (!Braking) return false;
        if (!ownsClock || !motor || motor.HitLocked || !playerInput || !playerInput.inputIsActive ||
            mouse == null || !mouse.rightButton.isPressed || !brakeCam)
        {
            CancelWeaponMotion();
            return true;
        }
        // A wall stop waits for a deliberate release or the full real-time deadline.
        // Retain the last intensity during camera recovery, even on early release.
        brakeProgress = Mathf.Clamp01((Time.unscaledTime - brakeStarted) / BrakeDuration);
        bool expired = Time.unscaledTime >= brakeEnd;
        brakeHeld |= mouse.leftButton.isPressed;
        Vector2 start = bodyCollider.bounds.center;
        Ray ray = brakeCam.ScreenPointToRay(ParryAimPixel(brakeCam,mouse.position.ReadValue()));
        if (!new Plane(Vector3.forward,bodyCollider.bounds.center).Raycast(ray,out float depth)) return true;
        Vector2 delta = (Vector2)ray.GetPoint(depth) - start;
        if (delta.sqrMagnitude > .0001f) brakeAim = delta.normalized;
        bool throwing = delta.magnitude > ThrowThreshold;
        aimingThrow = throwing;
        Vector2 step = Vector2.ClampMagnitude(delta,radius);
        float thickness = 0;
        // Surface contact does not restrict aim. CheckLeap tests material depth and landing space.
        bool clear = !leaped && step.magnitude > .05f
            && ResolveLeap(start, ref step, out thickness);
        if (clear && !throwing) brakeAim = step.normalized;
        DrawGuides(start,step,clear,thickness,throwing);
        Vector2 move = moveAction != null ? moveAction.ReadValue<Vector2>() : Vector2.zero;
        float x = move.x;
        // Discard presses during entry. Holding jump must not queue a leap.
        if (!expired && clear && Time.unscaledTime - brakeStarted >= leapInputDelay &&
            Keyboard.current != null && Keyboard.current.spaceKey.wasPressedThisFrame)
        {
            // Once vertical momentum takes over, continue toward the aimed side.
            float next = Mathf.Abs(step.normalized.x) > .05f ? Mathf.Sign(step.x) :
                wallBrake && Mathf.Abs(surfaceNormal.x) > .5f ? Mathf.Sign(surfaceNormal.x) : direction;
            Leap(start,step,thickness,next);
            if (mouse.leftButton.isPressed) return true;
            throwing = false;
        }
        if (!expired && (mouse.leftButton.isPressed || (!brakeHeld && !leaped))) return true;
        LeaveBrake();
        if (throwing) ThrowSpear(start);
        else
        {
            if (!leaped && wallBrake && Mathf.Abs(surfaceNormal.x) > .5f)
                direction = Mathf.Sign(surfaceNormal.x);
            else if (!leaped && expired && Mathf.Abs(delta.x) > .05f) direction = Mathf.Sign(delta.x);
            else if (!expired && !leaped && Mathf.Abs(x) > .05f) direction = Mathf.Sign(x);
            facing = direction;
            dashRampStart = dashChargeTime;
            if (!leaped && !wallBrake && DashCharge < 1) dashSpeed = motor.RunSpeed;
            dashStartSpeedRatio = dashSpeed / Mathf.Max(.01f,motor.RunSpeed);
            dashOrigin = bodyCollider.bounds.center;
            hitThisSwing.Clear();
            motion = Motion.Dash;
            if (leaped) StartLaunch();
            else brakeBody.linearVelocity = Vector2.right * direction * dashSpeed;
        }
        return true;
    }

    // Keep the cursor vector for throwing. Only rotate the leap, never shorten it.
    bool ResolveLeap(Vector2 start, ref Vector2 step, out float thickness)
    {
        if (CheckLeap(start, step, out thickness)) return true;

        Vector2 original = step;
        Vector2 tangent = Vector2.Perpendicular(original);
        if (tangent.y < 0f) tangent = -tangent;

        Vector2 Rotate(float degrees)
        {
            float radians = degrees * Mathf.Deg2Rad;
            return original * Mathf.Cos(radians) + tangent * Mathf.Sin(radians);
        }

        // Probe both sides of the cursor in the same degree band. Refine
        // each valid boundary, retaining the thickness of the winning ray.
        for (int degree = 1; degree <= leapAssistDegrees; degree++)
        {
            float best = float.PositiveInfinity;
            for (int sign = 1; sign >= -1; sign -= 2)
            {
                float low = degree - 1, high = degree;
                Vector2 candidate = Rotate(sign * high);
                if (!CheckLeap(start, candidate, out float cost)) continue;
                for (int i = 0; i < 4; i++)
                {
                    float mid = (low + high) * .5f;
                    Vector2 trial = Rotate(sign * mid);
                    if (CheckLeap(start, trial, out float trialCost))
                    {
                        high = mid;
                        candidate = trial;
                        cost = trialCost;
                    }
                    else low = mid;
                }
                if (high >= best) continue;
                best = high;
                step = candidate;
                thickness = cost;
            }
            if (best <= degree) return true;
        }
        return false;
    }

    // Use the centre line for penetration and the full footprint only for landing.
    bool CheckLeap(Vector2 from, Vector2 step, out float thickness)
    {
        thickness = 0;
        float length = step.magnitude;
        float allowance = .25f * (1 + Mathf.FloorToInt(dashChargeTime * 2));
        int count = Mathf.CeilToInt(length / .025f);
        float stride = length / count;
        var filter = new ContactFilter2D { useTriggers = true };
        Physics2D.OverlapBox(from+step,(Vector2)bodyCollider.bounds.size-Vector2.one*.02f,0,filter,probes);
        foreach (var col in probes)
            if (Solid(col) || Locked(col)) return false;
        int inside = 0;
        for (int i=0; i<count; i++)
        {
            Vector2 sample = from + step*((i+.5f)/count);
            Physics2D.OverlapPoint(sample,filter,probes);
            bool blocked = false;
            foreach (var col in probes)
            {
                if (Locked(col)) return false;
                if (!Solid(col)) continue;
                if (col is UnityEngine.Tilemaps.TilemapCollider2D || col is CompositeCollider2D)
                {
                    Bounds bounds = col.bounds;
                    if (bounds.size.x > 30 && bounds.size.y > 20 &&
                        (sample.x < bounds.min.x+1 || sample.x > bounds.max.x-1 ||
                         sample.y < bounds.min.y+1 || sample.y > bounds.max.y-1)) return false;
                }
                blocked = true;
            }
            if (blocked && ++inside * stride > allowance + .0001f) return false;
        }
        thickness = inside * stride;
        return true;
    }

    static bool Solid(Collider2D col) => !col.isTrigger && col.CompareTag("Ground");
    static bool Locked(Collider2D col) => col.GetComponentInParent<Door>() is Door door && !door.isOpen;

    void Leap(Vector2 start,Vector2 step,float thickness,float next)
    {
        StopBrakeSlide();
        leapAxis = step.normalized;
        launchCharge = DashCharge;
        if (wallBrake) PatchVfx.Play("WallKick",wallPoint,angle:SwordAngle(surfaceNormal),target:transform,unscaledTime:true);
        PatchVfx.Play("Dash",start,angle:SwordAngle(step),seconds:.25f,target:transform,unscaledTime:true);
        MakeGhosts(start,step);
        Vector3 oldCamera = brakeCam.transform.position;
        brakeBody.position += step;
        motor.OnSpearLeap();
        Physics2D.SyncTransforms();
        brakeCam.transform.position = oldCamera;
        followOffset = brakeCam.transform.localPosition - home - pan*Mathf.SmoothStep(0,1,zoom);
        edgeScale = wallBrake ? 1.5f : 1f;
        leapEdgeStart = Time.unscaledTime;
        flareUntil = leapEdgeStart + .16f;
        if (!wallBrake)
            dashChargeTime = Mathf.Max(0, dashChargeTime - .5f - Mathf.Ceil(thickness*4-.0001f)*.25f);
        if (DashCharge < 1) dashFullChargeAt = float.NegativeInfinity;
        direction = facing = next;
        leaped = true;
        HideGuides(0);
    }

    LineRenderer missile;
    Vector2 shotStart, shotAxis;
    float travelled, shotPower;
    int hitsLeft;
    readonly HashSet<EnemyLife> pierced = new();

    void ThrowSpear(Vector2 start)
    {
        CancelWeaponMotion();
        shotStart = start;
        shotAxis = brakeAim;
        travelled = 0;
        pierced.Clear();
        hitsLeft = 1 + Mathf.FloorToInt(DashCharge*DashSegments+.00001f);
        float power = CardManager.Instance != null ?
            CardManager.Instance.GetModifiedStatValue(EffectTarget.Player,StatType.AttackPower,baseAttackPower) : baseAttackPower;
        shotPower = Mathf.Max(0,power)*1.2f*DashChargeDamageMultiplier();
        dashChargeTime = 0;
        selected = Weapon.Sword;
        spearReady = Time.time + 4;
        if (!missile && slashLine) missile = MakeLine("Thrown spear");
        if (!missile) return;
        missile.startColor = new Color(1,.4f,.04f,.1f);
        missile.endColor = Color.white;
        missile.startWidth = .04f;
        missile.endWidth = .17f;
    }

    void StopSpear()
    {
        hitsLeft = 0;
        if (missile) missile.enabled = false;
        pierced.Clear();
    }

    void TickSpear()
    {
        if (hitsLeft <= 0) return;
        Vector2 from = shotStart + shotAxis*travelled;
        travelled = Mathf.Min(ThrowRange,travelled+30*Time.fixedDeltaTime);
        Vector2 end = shotStart + shotAxis*travelled;
        Physics2D.Linecast(from,end,new ContactFilter2D {useTriggers=true},spearHits);
        foreach (var hit in spearHits)
        {
            if (Solid(hit.collider) || Locked(hit.collider))
            {
                Dirt(hit.point,hit.normal);
                end = hit.point;
                hitsLeft = 0;
                break;
            }
            if (hit.collider.isTrigger) continue;
            var enemy = hit.collider.GetComponentInParent<EnemyLife>();
            if (!enemy || enemy.IsDead || !pierced.Add(enemy)) continue;
            enemy.TakeDamage(shotPower*DashDamageFactor(enemy.MaxHealth,Vector2.Distance(shotStart,hit.point)));
            if (hitsLeft <= 0) return;
            if (enemy && !enemy.IsDead) enemy.ApplyBleed();
            if (--hitsLeft == 0) { end = hit.point; break; }
        }
        if (hitsLeft == 0 || travelled >= ThrowRange)
        {
            StopSpear();
            Trail(end,shotAxis);
            return;
        }
        if (!missile) return;
        missile.enabled = true;
        missile.SetPosition(0,end-shotAxis*Mathf.Min(2,travelled));
        missile.SetPosition(1,end);
    }

    readonly List<LineRenderer> guides = new();
    int usedGuides;
    void Segment(Vector2 a,Vector2 b,Color color)
    {
        if (usedGuides == guides.Count) guides.Add(MakeLine("Leap preview"));
        var line = guides[usedGuides++];
        line.enabled = true;
        line.startWidth = line.endWidth = .055f;
        line.startColor = line.endColor = color;
        line.SetPosition(0,a);
        line.SetPosition(1,b);
    }

    void HideGuides(int keep)
    {
        for (int i=keep;i<guides.Count;i++) guides[i].enabled = false;
    }

    void DrawGuides(Vector2 start,Vector2 step,bool legal,float thickness,bool throwing)
    {
        if (!slashLine) return;
        usedGuides = 0;
        if (!leaped)
        {
            Vector2 Point(float a) => start + radius*new Vector2(Mathf.Cos(a),Mathf.Sin(a));
            for (int i=0;i<48;i++)
            {
                float a = i*Mathf.PI/24;
                Segment(Point(a),Point(a+.068f),new Color(.65f,.92f,1,.75f));
            }
            Color color = !legal ? Color.red : thickness > 0 ? Color.yellow : Color.cyan;
            Segment(start,start+step,color);
            Vector2 tick = Vector2.Perpendicular(step.normalized)*.18f;
            Segment(start+step-tick,start+step+tick,color);
        }
        if (!throwing && throwBufferRatio > 0f && (leaped || step.magnitude >= radius * .85f))
        {
            // A short amber tick marks the throw boundary along the aim ray.
            Vector2 edge = start + brakeAim * ThrowThreshold;
            Vector2 halfTick = Vector2.Perpendicular(brakeAim) * .12f;
            Segment(edge-halfTick, edge+halfTick, new Color(1f,.65f,.15f,.85f));
        }
        if (leaped && !throwing)
            Segment(start+brakeAim*(radius-.15f),start+brakeAim*radius,Color.cyan);
        if (throwing)
        {
            Vector2 end = start + brakeAim*ThrowRange;
            Physics2D.Linecast(start,end,new ContactFilter2D {useTriggers=true},spearHits);
            foreach (var hit in spearHits)
                if (Solid(hit.collider) || Locked(hit.collider)) { end = hit.point; break; }
            float length = Vector2.Distance(start,end);
            for (float d=0;d<length;d+=.5f)
                Segment(start+brakeAim*d,start+brakeAim*Mathf.Min(length,d+.24f),new Color(1,.5f,.04f));
        }
        HideGuides(usedGuides);
    }

    Camera brakeCam;
    Material brakeMaterial;
    ParryPass brakePass;
    Vector3 home, pan, followOffset;
    float zoom, homeSize;
    [SerializeField, Range(0f, 1f)] float leapEdgeIntensity = .65f;
    [SerializeField, Range(.08f, .32f)] float leapEdgeDuration = .18f;
    float leapEdgeStart = float.NegativeInfinity;

    [Header("Spear screen effects")]
    [SerializeField, Range(0f, 1f)] float windStrength = .85f;
    [SerializeField, Range(0f, .15f)] float dashBlur = .065f;
    [SerializeField, Range(0f, 3f)] float brakeEmphasis = 1.8f;
    [SerializeField, Range(0f, .3f)] float dashZoomOut = .1f;
    float edgeScale = 1f;
    [SerializeField, Range(0f, .12f)] float brakePunch = .06f;
    float windBlend;
    float brakeRelease = float.NegativeInfinity;

    float LeapPulse()
    {
        float t = Mathf.Clamp01((Time.unscaledTime - leapEdgeStart) / leapEdgeDuration);
        // Short attack, longer release, independent of brake slow motion.
        return edgeScale * leapEdgeIntensity * (t < .16f ? Mathf.SmoothStep(.3f, 1f, t / .16f)
            : Mathf.SmoothStep(1f, 0f, (t - .16f) / .84f));
    }
    LineRenderer trailLine;
    float trailEnd;
    readonly List<SpriteRenderer> ghosts = new();

    void Trail(Vector2 point,Vector2 axis)
    {
        if (!slashLine) return;
        if (!trailLine) trailLine = MakeLine("Spear impact");
        trailLine.enabled = true;
        trailLine.startWidth = .02f;
        trailLine.endWidth = .14f;
        trailLine.SetPosition(0,point-axis*2);
        trailLine.SetPosition(1,point);
        trailEnd = Time.unscaledTime+.12f;
    }

    void MakeGhosts(Vector2 start, Vector2 step)
    {
        SpriteRenderer source = null;
        foreach (var sr in GetComponentsInChildren<SpriteRenderer>())
            if (sr.enabled && sr.sprite && !sr.GetComponentInParent<PatchVfx>() &&
                (!source || source.bounds.size.y < sr.bounds.size.y)) source = sr;
        if (!source) return;
        for (int i=1;i<=3;i++)
        {
            Vector2 offset = step.normalized*Mathf.Min(1,step.magnitude*.2f)*i/3;
            Physics2D.OverlapPoint(start+step-offset,new ContactFilter2D(),probes);
            if (probes.Exists(Solid)) continue;
            var ghost = new GameObject("Leap echo").AddComponent<SpriteRenderer>();
            ghost.transform.SetPositionAndRotation(source.transform.position+(Vector3)(step-offset),source.transform.rotation);
            ghost.transform.localScale = source.transform.lossyScale;
            ghost.sprite = source.sprite;
            ghost.flipX = source.flipX;
            ghost.flipY = source.flipY;
            ghost.sortingLayerID = source.sortingLayerID;
            ghost.sortingOrder = source.sortingOrder-1;
            ghosts.Add(ghost);
        }
    }

    void StartBrakeView()
    {
        if (wallBrake) Trail(wallPoint,brakeAim);
        EnsureSpearView();
    }

    void EnsureSpearView()
    {
        ResetBowView();
        if (brakeCam) return;
        brakeCam = GetComponentInChildren<Camera>();
        if (!brakeCam) brakeCam = Camera.main;
        if (!brakeCam) return;
        home = brakeCam.transform.localPosition;
        homeSize = brakeCam.orthographicSize;
        if (!brakeMaterial)
        {
            var shader = Resources.Load<Shader>("PatchNoteArt/VFX/ParryFocus");
            if (!shader) return;
            brakeMaterial = new Material(shader);
            brakePass = new ParryPass(brakeMaterial);
        }
        RenderPipelineManager.beginCameraRendering += RenderBrake;
    }

    void RenderBrake(ScriptableRenderContext context, Camera cam)
    {
        if (cam != brakeCam || !brakeMaterial || Time.timeScale <= 0) return;
        brakeMaterial.SetFloat("_LeapPulse", LeapPulse());
        brakeMaterial.SetVector("_ViewMap",new Vector4(1,0,0,cam.aspect));
        float impulse = Braking ? Mathf.Clamp01(1f - (Time.unscaledTime - brakeStarted) / .22f) : 0f;
        float rebound = Braking ? 0f : Mathf.Clamp01(1f - (Time.unscaledTime-brakeRelease)/.14f);
        float stop = Mathf.Max(zoom, impulse) * brakeEmphasis * (wallBrake ? 1.5f : 1f);
        float blur = brakeBlur * stop * Mathf.Lerp(.8f, 1.25f, brakeProgress * brakeProgress);
        // Brake and release push the outer image in opposite directions.
        Vector2 flow = Braking || rebound > 0f ? incomingBrake : DashAxis;
        brakeMaterial.SetVector("_SpearFlow", new Vector4(flow.x, flow.y,
            windBlend * windStrength, Time.unscaledTime % 64f));
        brakeMaterial.SetVector("_SpearStop", new Vector4(blur + dashBlur * windBlend,
            Mathf.Clamp01(stop * .35f), impulse - .6f * rebound, brakePunch * impulse));
        brakeMaterial.SetVector("_Focus",new Vector4(.5f,.5f,blur * .45f,0));
        cam.GetUniversalAdditionalCameraData().scriptableRenderer?.EnqueuePass(brakePass);
    }

    void UpdateBrakeView()
    {
        if (trailLine && trailLine.enabled)
        {
            float alpha = Mathf.Clamp01((trailEnd-Time.unscaledTime)/.12f);
            trailLine.startColor = new Color(1,.5f,.1f,0);
            trailLine.endColor = new Color(1,.9f,.55f,alpha);
            trailLine.enabled = alpha > 0;
        }
        FadeEchoes(Mathf.Clamp01((flareUntil-Time.unscaledTime-.04f)/.12f));
        if (!brakeCam) return;
        float dt = Time.unscaledDeltaTime;
        zoom = Mathf.MoveTowards(zoom,Braking?1:0,dt/(Braking ? .25f : .35f));
        float rush = motion == Motion.Dash ? Mathf.SmoothStep(0f,1f,DashCharge) : 0f;
        windBlend = Mathf.MoveTowards(windBlend,rush,dt * 6f);
        if (motion != Motion.Dash && zoom <= 0 && !Braking && LeapPulse() <= 0f && windBlend <= 0f) { RestoreView(); return; }
        float blend = Mathf.SmoothStep(0,1,zoom);
        // Blend the targeting view independently so blur and the brake timer never restart.
        throwZoom = Mathf.MoveTowards(throwZoom, Braking && aimingThrow ? 1f : 0f, dt / .22f);
        float viewScale = Mathf.SmoothStep(1.25f, throwViewScale, throwZoom);
        brakeCam.orthographicSize = homeSize * Mathf.Lerp(1f + dashZoomOut * windBlend, viewScale, blend);
        Vector2 aim = Mouse.current == null ? Vector2.zero :
            (Vector2)brakeCam.ScreenToViewportPoint(Mouse.current.position.ReadValue())*2-Vector2.one;
        pan = Vector3.Lerp(pan,Vector2.ClampMagnitude(aim,1)*(.12f*homeSize),1-Mathf.Exp(-14*dt));
        followOffset *= Mathf.Exp(-25*dt);
        brakeCam.transform.localPosition = home + pan*blend + followOffset;
    }

    void FadeEchoes(float alpha)
    {
        for (int i=0;i<ghosts.Count;i++)
            if (ghosts[i])
            {
                if (alpha<=0) Destroy(ghosts[i].gameObject);
                else ghosts[i].color = new Color(.6f,.9f,1,alpha*(.4f-.12f*i));
            }
        if (alpha<=0) ghosts.Clear();
    }

    void RestoreView()
    {
        RenderPipelineManager.beginCameraRendering -= RenderBrake;
        if (brakeCam)
        {
            brakeCam.orthographicSize = homeSize;
            brakeCam.transform.localPosition = home;
        }
        brakeRelease = leapEdgeStart = float.NegativeInfinity;
        brakeCam = null;
        zoom = throwZoom = windBlend = 0f;
        aimingThrow = false;
        pan = followOffset = Vector3.zero;
    }

    void ResetSpearView()
    {
        RestoreView();
        FadeEchoes(0);
        if (trailLine) trailLine.enabled = false;
    }
}

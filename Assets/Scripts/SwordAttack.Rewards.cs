using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;

public sealed partial class SwordAttack
{
    private enum Weapon { Sword, Spear, Hammer, Bow }
    private enum Motion { None, Dash, Slam, Brake }
    private Playercontroller motor;
    private Weapon equipped, unlocked, previousWeapon = Weapon.Spear;
    private Weapon selected
    {
        get => equipped;
        set
        {
            if (value == equipped) return;
            previousWeapon = equipped;
            equipped = value;
        }
    }
    public int UnlockedCount => (int)unlocked + 1;
    private Motion motion;
    [Header("Charged sword wave")]
    [SerializeField, Min(.1f)] private float swordWaveChargeTime = 5f;
    [SerializeField, Min(0f)] private float swordWaveDamage = 15f;
    [SerializeField, Min(.1f)] private float swordWaveRange = 10f;
    [SerializeField, Min(.1f)] private float swordWaveSpeed = 14f;
    private float swordWaveReadyAt;
    private Coroutine swordWaveRoutine;
    private LineRenderer swordWaveVisual;
    private PatchVfx waveFx;
    private float direction, dashSpeed, dashStartSpeedRatio, dashRampStart, landedAt = -1f;
    [SerializeField, Min(1f)] private float spearDashSpeedMultiplier = 1.5f;
    [SerializeField, Min(.01f)] private float spearDashAccelerationTime = 3f;
    [SerializeField, Range(1f, 8f)] private float dashEasePower = 5f;
    [SerializeField, Range(0f, 1f)] private float dashPierceSpeedLoss = .15f;
    private const int DashSegments = 3;
    private float DashDuration => Mathf.Max(.01f, spearDashAccelerationTime);
    private float DashCharge => Mathf.Clamp01(dashChargeTime / DashDuration);
    private float dashPiercedAt = float.NegativeInfinity;
    [SerializeField, Min(0)] private int spearDashKillContinues;
    private int dashContinuesRemaining;
    private float dashChargeTime;
    [Header("Hammer slam impact")]
    [SerializeField, Min(.1f)] private float slamReferenceSpeed = 16f;
    [SerializeField, Min(1f)] private float slamMaxImpactMultiplier = 4f;
    [SerializeField, Min(0f)] private float slamCooldown = 2.5f;
    private float slamReadyAt;
    private float slamDownwardSpeed;
    private readonly List<(Collider2D player, Collider2D enemy)> ignoredWeaponPairs = new();
    public bool AllowsMotionJump => motion == Motion.Dash && !launching;
    private float visualStart, visualDuration;
    private bool shock;
    private Weapon visualWeapon;
    private LineRenderer shaft, head, dashAura, dashHeatBody, dashWindUpper, dashWindLower;
    private Gradient dashFlameGradient;
    private GradientColorKey[] dashFlameColors;
    private GradientAlphaKey[] dashFlameAlphas;
    private float dashFullChargeAt = float.NegativeInfinity;

    [SerializeField] private bool traceSlam;
    private void TraceSlam(string reason)
    {
        if (traceSlam) Debug.Log($"[Slam] frame={Time.frameCount} {reason}", this);
    }

    internal bool AbsorbSlamReaction()
    {
        if (!SlamProtected) return false;
        TraceSlam("Damage taken, knockback and stagger ignored");
        return true;
    }

    public bool SlamProtected => motion == Motion.Slam || landedAt == Time.fixedTime;

    public void GrantRoomWeapon()
    {
        if (unlocked != Weapon.Bow) unlocked++;
    }

    [Header("Weapon wheel")]
    [SerializeField] private Key wheelKey = Key.Q;
    [SerializeField, Range(.05f, 1f)] private float wheelTimeScale = .2f;
    [SerializeField, Min(1f)] private float wheelDeadZone = 24f;
    [SerializeField, Range(.08f, .4f)] private float wheelHoldDelay = .18f;
    private bool wheelPending, wheelOpen;
    private float wheelPressedAt;
    private float previousTimeScale, appliedTimeScale;
    private bool ownsClock, parryFeedback;
    private float parryStart;
    internal const float ContactLead = .12f, ClashEnd = ContactLead + .08f, ReboundEnd = ClashEnd + .12f, DecisionEnd = .70f, ParryEnd = 1f;
    internal uint ParrySequence { get; private set; }
    private System.Action pendingCounter;
    private int leadFrame;
    private float leadAge;
    internal float ParryAge => !parryFeedback ? ParryEnd :
        clashPending ? leadAge : Mathf.Max(ContactLead, Time.unscaledTime - parryStart);

    private void PresentAttack(System.Action play)
    {
        if (parryFeedback && clashPending) pendingCounter = play;
        else play();
    }
    private bool parryRecoveryCleared;

    private void UnlockParryFollowup()
    {
        if (!parryFeedback || parryRecoveryCleared || ParryAge < ReboundEnd) return;
        parryRecoveryCleared = true;
        nextAttackTime = Time.time;
    }

    private void CommitFollowup()
    {
        if (!parryFeedback || ParryAge < ReboundEnd) return;
        parryFeedback = false;
        if (!ZoomActive && Time.unscaledTime >= impactUntil) EndParryView();
        SyncCombatClock();
    }

    private void SyncCombatClock()
    {
        if (ownsClock && !Mathf.Approximately(Time.timeScale, appliedTimeScale))
        {
            // An external pause or scene transition owns the new value.
            EndParryView();
            zoomUntil = impactUntil = stopUntil = 0f;
            ownsClock = wheelOpen = parryFeedback = airAim = false;
            CancelBowCharge();
            return;
        }
        float age = Time.unscaledTime - parryStart;
        if (parryFeedback && clashPending)
        {
            // At most one sprite step per rendered frame, even after a hitch.
            if (leadFrame != Time.frameCount)
            {
                leadFrame = Time.frameCount;
                leadAge = Mathf.Min(age, leadAge + ContactLead / 3f);
                if (leadAge >= ContactLead - .000001f) leadAge = ContactLead;
            }
            age = leadAge;
            parryStart = Time.unscaledTime - age;
        }
        if (parryFeedback && clashPending && age >= ContactLead)
        {
            clashPending = false;
            PatchVfx.Play("Parry", contactWorld, null, 0f, false, .32f, 20,
                scale:3f, target: clashTarget, unscaledTime:true);
            clashTarget = null;
            var play = pendingCounter;
            pendingCounter = null;
            play?.Invoke();
        }
        UnlockParryFollowup();
        if (parryFeedback && age >= ParryEnd)
        {
            if (!ZoomActive && Time.unscaledTime >= impactUntil) EndParryView();
            parryFeedback = false;
        }
        if (!wheelOpen && !parryFeedback && !airAim && !Braking && Time.unscaledTime >= stopUntil)
        {
            if (ownsClock) Time.timeScale = previousTimeScale;
            ownsClock = false;
            return;
        }
        if (!ownsClock) previousTimeScale = Time.timeScale;
        ownsClock = true;
        float factor = wheelOpen ? Mathf.Clamp(wheelTimeScale, .05f, 1f) : 1f;
        if (airAim) factor = Mathf.Min(factor, airAimScale);
        if (Braking) factor = Mathf.Min(.2f, factor);
        if (parryFeedback)
            factor = Mathf.Min(factor, age < ClashEnd ? .03f :
                age < ReboundEnd ? .15f : Mathf.SmoothStep(.25f, 1f, (age - DecisionEnd) / (ParryEnd - DecisionEnd)));
        // Keep Update running and leave zero exclusively to pause menus.
        if (Time.unscaledTime < stopUntil) factor = Mathf.Min(factor, .01f);
        appliedTimeScale = previousTimeScale * factor;
        Time.timeScale = appliedTimeScale;
    }

    internal void CancelActionsForMenu()
    {
        CancelCombatFeedback();
        CancelWeaponMotion();
        if (swingFx) swingFx.Stop();
        if (slashRoutine != null) StopCoroutine(slashRoutine);
        slashRoutine = null;
        if (slashLine) slashLine.enabled = false;
        if (bladeView) bladeView.enabled = false;
    }

    private void CancelCombatFeedback()
    {
        EndParryView();
        zoomUntil = impactUntil = stopUntil = 0f;
        wheelPending = wheelOpen = parryFeedback = false;
        CancelBowCharge();
        if (Braking) CancelWeaponMotion();
        SyncCombatClock();
    }

    private static readonly Vector2[] wheelSlots =
        { Vector2.up, Vector2.right, Vector2.down, Vector2.left };

    private bool WheelPressed() => UnlockedCount > 1 && Mouse.current != null &&
        Keyboard.current != null && wheelKey != Key.None && Keyboard.current[wheelKey].wasPressedThisFrame;
    private Vector2 wheelDrag;
    private int wheelChoice = -1;
    private void CloseWheel(bool commit)
    {
        wheelPending = false;
        if (!wheelOpen) return;
        wheelOpen = false;
        if (commit && wheelChoice >= 0 && wheelChoice < UnlockedCount)
            selected = (Weapon)wheelChoice;
        SyncCombatClock();
    }

    private void OnApplicationFocus(bool focused)
    {
        if (!focused) CancelCombatFeedback();
    }

    private void OnApplicationPause(bool paused)
    {
        if (paused) CancelCombatFeedback();
    }

    private bool UpdateWheel()
    {
        var keys = Keyboard.current;
        var mouse = Mouse.current;
        if (!wheelOpen)
        {
            if (!wheelPending)
            {
                if (!WheelPressed()) return false;
                wheelPending = true;
                wheelPressedAt = Time.unscaledTime;
                CancelBowCharge();
                wheelDrag = Vector2.zero;
                wheelChoice = -1;
            }
            if (keys == null || mouse == null || wheelKey == Key.None || keys.escapeKey.wasPressedThisFrame)
            {
                wheelPending = false;
                return true;
            }
            if (!keys[wheelKey].isPressed)
            {
                wheelPending = false;
                if (keys[wheelKey].wasReleasedThisFrame && Time.unscaledTime - wheelPressedAt < wheelHoldDelay &&
                    (int)previousWeapon < UnlockedCount)
                    selected = previousWeapon;
                return true;
            }
            if (Time.unscaledTime - wheelPressedAt < wheelHoldDelay)
            {
                wheelDrag = Vector2.ClampMagnitude(wheelDrag + mouse.delta.ReadValue(), wheelDeadZone * 4f);
                return true;
            }
            wheelPending = false;
            wheelOpen = true;
            SyncCombatClock();
        }
        if (keys == null || mouse == null || keys.escapeKey.wasPressedThisFrame ||
            wheelKey == Key.None || !Mathf.Approximately(Time.timeScale, appliedTimeScale))
        {
            CloseWheel(false);
            return true;
        }
        // Relative input works even when the pointer starts near a screen edge.
        wheelDrag = Vector2.ClampMagnitude(wheelDrag + mouse.delta.ReadValue(), wheelDeadZone * 4f);
        wheelChoice = -1;
        if (wheelDrag.magnitude >= wheelDeadZone)
        {
            int slot = Mathf.RoundToInt(Mathf.Atan2(wheelDrag.x, wheelDrag.y) * 2f / Mathf.PI);
            slot = (slot + 4) % 4;
            if (slot < UnlockedCount) wheelChoice = slot;
        }
        if (!keys[wheelKey].isPressed) CloseWheel(true);
        return true;
    }

    private void DrawWheel(float scale, Color dark, Color gold)
    {
        Vector2 center = new Vector2(Screen.width, Screen.height) * .5f;
        HudRect(new Rect(0, 0, Screen.width, Screen.height), new Color(0,0,0,.35f));
        for (int i = 0; i < UnlockedCount; i++)
        {
            Vector2 d = wheelSlots[i];
            Vector2 pos = center + new Vector2(d.x, -d.y) * (93f * scale);
            Rect Box(float size) => new Rect(pos.x - size * scale / 2, pos.y - size * scale / 2,
                size * scale, size * scale);
            bool hover = i == wheelChoice;
            float side = hover ? 82 : 66;
            HudRect(Box(side), hover ? gold : i == (int)selected ? Color.white : Color.gray);
            HudRect(Box(side - 6), dark);
            GUI.color = Color.white;
            GUI.DrawTexture(Box(side - 14), slotIcons[i]);
        }
        Rect title = new Rect(center.x - 58 * scale, center.y - 13 * scale, 116 * scale, 26 * scale);
        HudRect(title, dark);
        GUI.color = Color.white;
        GUI.Label(title, wheelChoice < 0 ? "Keep " + selected : ((Weapon)wheelChoice).ToString(), slotText);
    }

    private void Update()
    {
        executionCandidates.Clear();
        executionTarget = null;
        if (motor && motor.isOnGround)
        {
            airAimSpent = false;
            EndAirAim();
        }
        if (airAim && Time.unscaledTime >= airAimEnd) EndAirAim();
        if (ownsClock) SyncCombatClock();
        if (listening && !airAim && !parryFeedback && !ZoomActive && Time.unscaledTime >= impactUntil) EndParryView();
        if (!ReferenceEquals(pendingVictim, null))
        {
            TickExecutionIntro();
            return;
        }
        if (!ReferenceEquals(flurryLife, null)) { TickFlurry(); return; }
        if (UpdateBrake()) return;
        if (Time.timeScale <= 0 || motor == null || motor.HitLocked || motion != Motion.None ||
            playerInput == null || !playerInput.inputIsActive)
        {
            CloseWheel(false);
            CancelBowCharge();
            return;
        }
        if (UpdateWheel()) return;
        Weapon previous = selected;
        var keys = Keyboard.current;
        if (keys != null)
        {
            if (keys.digit1Key.wasPressedThisFrame) selected = Weapon.Sword;
            if (keys.digit2Key.wasPressedThisFrame && unlocked != Weapon.Sword) selected = Weapon.Spear;
            if (keys.digit3Key.wasPressedThisFrame && (int)unlocked >= (int)Weapon.Hammer) selected = Weapon.Hammer;
            if (keys.digit4Key.wasPressedThisFrame && unlocked == Weapon.Bow) selected = Weapon.Bow;
        }
        if (Mouse.current != null)
        {
            float scroll = Mouse.current.scroll.ReadValue().y * -1f;
            if (Mathf.Abs(scroll) > .01f)
            {
                int count = UnlockedCount;
                int step = scroll > 0f ? 1 : -1;
                selected = (Weapon)(((int)selected + step + count) % count);
            }
        }
        if (selected != previous) CancelBowCharge();
        if (parryFeedback && ParryAge < ReboundEnd) { CancelBowCharge(); return; }
        if (UpdateExecution()) return;
        if (selected == Weapon.Bow)
        {
            UpdateBow();
            return;
        }
        if (selected == Weapon.Sword && Mouse.current != null &&
            Mouse.current.rightButton.wasPressedThisFrame && Time.time >= swordWaveReadyAt &&
            swordWaveRoutine == null)
        {
            CommitFollowup();
            swordWaveReadyAt = Time.time + swordWaveChargeTime;
            swordWaveRoutine = StartCoroutine(FlySwordWave());
        }
        if (selected == Weapon.Spear && Mouse.current != null &&
            Mouse.current.rightButton.wasPressedThisFrame && Time.time >= nextAttackTime)
            BeginRewardAttack(true);
    }

    private System.Collections.IEnumerator FlySwordWave()
    {
        Vector2 pos = bodyCollider.bounds.center;
        Vector2 axis = SwordAim();
        PlaySwordSwing(axis);
        float angle = SwordAngle(axis);
        waveFx = PatchVfx.Play("Wave", pos, null, angle, true, 0f, slashLine.sortingOrder + 1,scale:1.5f, target: transform);
        float remaining = swordWaveRange;
        var waveHits = new HashSet<EnemyLife>();
        if (slashMaterial != null && swordWaveVisual == null)
        {
            swordWaveVisual = MakeLine("ChargedSwordWave");
            swordWaveVisual.positionCount = 3;
            swordWaveVisual.widthMultiplier = .13f;
            swordWaveVisual.startColor = swordWaveVisual.endColor = new Color(.4f, .9f, 1f);
        }
        RenderSwordWave(pos, axis);
        while (remaining > 0f)
        {
            yield return new WaitForFixedUpdate();
            float step = Mathf.Min(remaining, swordWaveSpeed * Time.fixedDeltaTime);
            float terrainDistance = float.PositiveInfinity;
            foreach (var wall in Physics2D.RaycastAll(pos, axis, step))
            {
                if (wall.collider == null || wall.collider.isTrigger ||
                    !wall.collider.CompareTag("Ground")) continue;
                terrainDistance = Mathf.Min(terrainDistance, wall.distance);
            }
            var hits = Physics2D.BoxCastAll(pos, new Vector2(.3f, 1.25f), angle, axis,
                Mathf.Min(step, terrainDistance));
            System.Array.Sort(hits, (a,b) => a.distance.CompareTo(b.distance));
            bool stopped = terrainDistance <= step;
            foreach (var hit in hits)
            {
                if (hit.collider == null || hit.collider.isTrigger) continue;
                if (hit.distance >= terrainDistance) break;
                if (hit.collider.CompareTag("Ground")) continue;
                var enemy = hit.collider.GetComponentInParent<EnemyLife>();
                if (enemy == null || enemy.IsDead || waveHits.Contains(enemy) ||
                    IsBlockedByTerrain(pos, hit.collider.bounds.center)) continue;
                waveHits.Add(enemy);
                enemy.TakeDamage(swordWaveDamage);
                if (enemy != null && !enemy.IsDead && swordWaveDamage > 0f)
                    enemy.GetComponent<EnemyController>()?.InterruptPressureOnHit();
            }
            if (stopped) break;
            pos += axis * step;
            remaining -= step;
            RenderSwordWave(pos, axis);
        }
        if (swordWaveVisual != null) swordWaveVisual.enabled = false;
        if (waveFx) waveFx.Stop();
        waveFx = null;
        swordWaveRoutine = null;
    }

    private void RenderSwordWave(Vector2 pos, Vector2 axis)
    {
        if (waveFx) { waveFx.transform.position = pos; return; }
        if (swordWaveVisual == null) return;
        swordWaveVisual.enabled = true;
        swordWaveVisual.SetPosition(0, pos + Vector2.Perpendicular(axis) * .65f - axis * .25f);
        swordWaveVisual.SetPosition(1, pos + axis * .15f);
        swordWaveVisual.SetPosition(2, pos - Vector2.Perpendicular(axis) * .65f - axis * .25f);
    }

    private void StopSwordWave()
    {
        if (waveFx) waveFx.Stop();
        waveFx = null;
        if (swordWaveRoutine != null) StopCoroutine(swordWaveRoutine);
        swordWaveRoutine = null;
        if (swordWaveVisual != null) swordWaveVisual.enabled = false;
    }

    private void BeginRewardAttack(bool dash)
    {
        if (selected == Weapon.Spear && Time.time < spearReady) return;
        CommitFollowup();
        direction = facing;
        hitThisSwing.Clear();
        bool hammer = selected == Weapon.Hammer;
        if (hammer && traceSlam) TraceSlam($"Input grounded={motor.isOnGround} cooldown={Mathf.Max(0f, slamReadyAt - Time.time):F2}");
        nextAttackTime = Time.time + (dash ? .95f : hammer ? .72f : .4f);
        if (dash)
        {
            motion = Motion.Dash;
            dashStarted = Time.time;
            float forward = direction * GetComponent<Rigidbody2D>().linearVelocity.x;
            dashStartSpeedRatio = Mathf.Clamp(forward / Mathf.Max(.01f, motor.RunSpeed), 1f, spearDashSpeedMultiplier);
            dashSpeed = motor.RunSpeed * dashStartSpeedRatio;
            dashRampStart = 0f;
            dashPiercedAt = float.NegativeInfinity;
            dashContinuesRemaining = spearDashKillContinues;
            dashChargeTime = 0f;
            openingDash = true;
            correctionUntil = bufferedBrakeUntil = float.NegativeInfinity;
            EnsureSpearView();
            dashFullChargeAt = float.NegativeInfinity;
            ResetLaunch();
            dashOrigin = bodyCollider.bounds.center;
        }
        else if (hammer && !motor.isOnGround && Time.time >= slamReadyAt)
        {
            TraceSlam("Started");
            motion = Motion.Slam;
            slamDownwardSpeed = Mathf.Max(0f, -GetComponent<Rigidbody2D>().linearVelocity.y);
            IgnoreSlamEnemyCollisions();
        }
        else
            Strike(false);
        PresentAttack(() =>
        {
            if (!hammer) PatchVfx.Play(dash ? "Dash" : "Thrust", bodyCollider.bounds.center,
                transform, direction < 0 ? 180f : 0f, target: transform);
            ShowWeapon(dash ? .32f : hammer ? .29f : .2f, false);
        });
    }

    // Called instead of ordinary horizontal movement during a committed attack.
    public bool TickWeaponMotion(Rigidbody2D body)
    {
        if (pendingVictim || cutPending)
        {
            body.linearVelocity = Vector2.zero;
            if (pendingVictim && selected == Weapon.Spear) ApproachSpearTarget(body);
            return true;
        }
        if (flurryLife)
        {
            body.linearVelocity = new Vector2(0f, body.linearVelocity.y);
            return true;
        }
        if (recoilBody && Time.time < recoilUntil)
        {
            body.linearVelocity = recoilVelocity;
            return true;
        }
        if (motion == Motion.None) return false;
        if (Braking)
        {
            TickBrakeSlide();
            return true;
        }
        var v = body.linearVelocity;
        if (motion == Motion.Slam)
        {
            IgnoreSlamEnemyCollisions();
            // Sample before the physics solver removes the landing velocity.
            float downwardVelocity = Mathf.Min(-16f, v.y);
            slamDownwardSpeed = -downwardVelocity;
            body.linearVelocity = new Vector2(v.x * .8f, downwardVelocity);
            return true;
        }
        if (Mouse.current == null || !Mouse.current.rightButton.isPressed ||
            playerInput == null || !playerInput.inputIsActive)
        {
            CancelWeaponMotion();
            return false;
        }
        float previousCharge = dashChargeTime;
        float duration = DashDuration;
        dashChargeTime = Mathf.Min(duration, previousCharge + Time.fixedDeltaTime);
        // Snap physics-step rounding at tier boundaries, including 150 x 0.02s.
        float boundary = Mathf.Round(DashCharge * DashSegments) / DashSegments * duration;
        if (Mathf.Abs(dashChargeTime - boundary) < .00001f) dashChargeTime = boundary;

        // Rebuild speed from the post-impact value, never from the pre-hit curve.
        float first = duration / DashSegments;
        float ease;
        if (dashRampStart < first && openingDash)
        {
            float t = Mathf.InverseLerp(dashRampStart, first, dashChargeTime);
            // Normalized exponential keeps some acceleration at the tier boundary.
            ease = firstTierGain * (1f - Mathf.Exp(-dashEasePower * .5f * t)) /
                (1f - Mathf.Exp(-dashEasePower * .5f));
        }
        else ease = Mathf.InverseLerp(dashRampStart, duration, dashChargeTime);
        dashSpeed = motor.RunSpeed * Mathf.Lerp(dashStartSpeedRatio, spearDashSpeedMultiplier, ease);
        if (openingDash && dashChargeTime >= first)
        {
            openingDash = false;
            dashRampStart = first;
            dashStartSpeedRatio = dashSpeed / Mathf.Max(.01f, motor.RunSpeed);
        }
        if (previousCharge < duration && dashChargeTime >= duration)
        {
            dashFullChargeAt = Time.time;
            PatchVfx.Play("Charge", bodyCollider.bounds.center + (Vector3)DashAxis, transform, target: transform);
        }
        float verticalSpeed = AdvanceLaunch(v.y);
        Strike(false);
        if (motion != Motion.Dash) return true;
        // Apply post-pierce speed and cancel only this step's gravity during launch.
        if (launching)
            body.linearVelocity = leapAxis * dashSpeed - Physics2D.gravity * (body.gravityScale * Time.fixedDeltaTime);
        else body.linearVelocity = new Vector2(direction * dashSpeed, verticalSpeed);
        return true;
    }

    private void OnCollisionEnter2D(Collision2D collision) => HandleWeaponCollision(collision);
    private void OnCollisionStay2D(Collision2D collision) => HandleWeaponCollision(collision);

    private void HandleWeaponCollision(Collision2D collision)
    {
        if (motion == Motion.Dash && collision.collider.CompareTag("Ground"))
            for (int i = 0; i < collision.contactCount; i++)
                if (Vector2.Dot(collision.GetContact(i).normal, DashAxis) < (launching ? -.015f : -.6f))
                {
                    HandleSpearSurface(collision.GetContact(i));
                    return;
                }
        if (traceSlam && motion == Motion.Slam) TraceSlam($"Contact {collision.collider.name} ({collision.collider.tag})");
        TrySlam(collision);
    }

    private void TrySlam(Collision2D collision)
    {
        if (!isActiveAndEnabled || motion != Motion.Slam || !collision.collider.CompareTag("Ground")) return;
        for (int i = 0; i < collision.contactCount; i++)
        {
            if (collision.GetContact(i).normal.y < .65f) continue;
            TraceSlam("Landed");
            landedAt = Time.fixedTime;
            slamReadyAt = Time.time + slamCooldown;
            motion = Motion.None;
            nextAttackTime = Mathf.Max(nextAttackTime, Time.time + .35f);
            // Ground is static; relative velocity also captures the final physics step.
            float impactSpeed = Mathf.Max(slamDownwardSpeed, Mathf.Abs(collision.relativeVelocity.y));
            float impactMultiplier = Mathf.Clamp(impactSpeed / Mathf.Max(.1f, slamReferenceSpeed),
                1f, Mathf.Max(1f, slamMaxImpactMultiplier));
            slamDownwardSpeed = 0f;
            Strike(true, impactMultiplier);
            RestoreWeaponCollisions();
            PatchVfx.Play("Slam", new Vector3(bodyCollider.bounds.center.x, bodyCollider.bounds.min.y, transform.position.z), target: transform);
            ShowWeapon(.3f, true);
            return;
        }
    }

    private void IgnoreSlamEnemyCollisions()
    {
        foreach (EnemyLife enemy in FindObjectsByType<EnemyLife>(FindObjectsSortMode.None))
        {
            if (enemy == null || enemy.IsDead) continue;
            foreach (Collider2D own in GetComponentsInChildren<Collider2D>())
            foreach (Collider2D other in enemy.GetComponentsInChildren<Collider2D>())
            {
                if (own.isTrigger || other.isTrigger || Physics2D.GetIgnoreCollision(own, other)) continue;
                Physics2D.IgnoreCollision(own, other, true);
                ignoredWeaponPairs.Add((own, other));
            }
        }
    }

    private void PassSpearBody(EnemyLife enemy)
    {
        foreach (var other in enemy.GetComponentsInChildren<Collider2D>())
        {
            if (other.isTrigger || Physics2D.GetIgnoreCollision(bodyCollider, other)) continue;
            Physics2D.IgnoreCollision(bodyCollider, other, true);
            ignoredWeaponPairs.Add((bodyCollider, other));
        }
    }

    private void RestoreWeaponCollisions()
    {
        foreach (var pair in ignoredWeaponPairs)
            if (pair.player != null && pair.enemy != null)
                Physics2D.IgnoreCollision(pair.player, pair.enemy, false);
        ignoredWeaponPairs.Clear();
    }

    public void CancelWeaponMotion()
    {
        if (motion == Motion.Slam) TraceSlam("Cancelled by weapon reset");
        CancelExecutionIntro();
        CancelFlurry();
        HideExecutionBurst();
        executionCandidates.Clear();
        executionTarget = null;
        if (recoilBody && Time.time < recoilUntil && motor && !motor.HitLocked) recoilBody.linearVelocity = Vector2.zero;
        recoilBody = null;
        if (Braking) LeaveBrake();
        openingDash = false;
        ResetLaunch();
        CancelBowCharge();
        RestoreWeaponCollisions();
        motion = Motion.None;
        landedAt = -1f;
        slamDownwardSpeed = 0f;
        visualDuration = 0;
        if (shaft != null) shaft.enabled = head.enabled = false;
        HideDashWind();
    }

    public static float DashDamageFactor(float maxHealth, float distance)
    {
        float bonus = Mathf.Clamp(30f / Mathf.Max(1f, maxHealth), 0f, 1.5f);
        return (1f + bonus) * Mathf.Lerp(1f, 1.4f, Mathf.Clamp01(distance / 4f));
    }

    private bool SpendDashPierce()
    {
        float cost = DashDuration / DashSegments;
        if (dashChargeTime + .00001f < cost) return false;
        dashChargeTime = Mathf.Max(0f, dashChargeTime - cost);
        dashSpeed *= 1f - Mathf.Clamp01(dashPierceSpeedLoss);
        dashRampStart = dashChargeTime;
        dashStartSpeedRatio = dashSpeed / Mathf.Max(.01f, motor.RunSpeed);
        dashPiercedAt = Time.time;
        dashFullChargeAt = float.NegativeInfinity;
        return true;
    }

    private float DashChargeDamageMultiplier()
    {
        float charge = DashCharge;
        var effects = GetComponent<PlayerPhysicsEffects>();
        float speedRatio = effects != null
            ? effects.MoveSpeed / Mathf.Max(.01f, effects.baseMoveSpeed) : 1f;
        return (Mathf.Lerp(.3f, 1.2f, charge) + (charge >= 1f ? .3f : 0f))
            * Mathf.Max(0f, speedRatio);
    }

    private void HideDashWind()
    {
        if (dashAura != null) dashAura.enabled = false;
        if (dashHeatBody != null) dashHeatBody.enabled = false;
        if (dashWindUpper != null) dashWindUpper.enabled = false;
        if (dashWindLower != null) dashWindLower.enabled = false;
    }

    private void Strike(bool slam, float slamImpactMultiplier = 1f)
    {
        bool hammer = selected == Weapon.Hammer;
        bool dash = motion == Motion.Dash;
        Bounds b = bodyCollider.bounds;
        Vector2 origin = b.center;
        float reachX = hammer ? 1.7f : 3f;
        Vector2 attackAxis = dash ? DashAxis : Vector2.right * direction;
        float extent = Mathf.Abs(attackAxis.x)*b.extents.x + Mathf.Abs(attackAxis.y)*b.extents.y;
        Vector2 center = origin + attackAxis * (extent + reachX * .5f - .12f);
        var hits = slam ? Physics2D.OverlapCircleAll(origin, 3f) :
            Physics2D.OverlapBoxAll(center, new Vector2(reachX + .24f, hammer ? 1.65f : .85f), dash ? SwordAngle(attackAxis) : 0f);
        float power = CardManager.Instance != null ?
            CardManager.Instance.GetModifiedStatValue(EffectTarget.Player, StatType.AttackPower, baseAttackPower)
            : baseAttackPower;
        bool parryUsed=false;
        if (!dash && !slam) V144Rock.BreakBox(origin,center,new Vector2(reachX+.24f,hammer?1.65f:.85f));
        if (!slam && hits.Length > 1) System.Array.Sort(hits,(a,b)=>HitDistance(a,origin).CompareTo(HitDistance(b,origin)));
        foreach (var target in hits)
        {
            if (target == null || target.isTrigger) continue;
            var enemy = target.GetComponentInParent<EnemyLife>();
            if (enemy == null || enemy.IsDead || hitThisSwing.Contains(enemy) ||
                IsBlockedByTerrain(origin, target.bounds.center)) continue;
            var controller = enemy.GetComponent<EnemyController>();
            if (dash && stopForExecution && executionKey != Key.None && Time.time >= nextExecutionTime &&
                controller && controller.isActiveAndEnabled && controller.IsPoiseStunned &&
                controller.Archetype != EnemyArchetype.Boss && !enemy.LaunchPending &&
                (controller.v141 == null || (!controller.v141.Protected && !controller.v141.elite)) &&
                Vector2.Distance(origin, controller.FormationBody.center) <= CurrentExecutionRange &&
                !ExecutionBlocked(origin, controller.FormationBody.center))
            {
                CancelWeaponMotion();
                var body = bodyCollider.attachedRigidbody;
                if (body) body.linearVelocity = new Vector2(0f, Mathf.Min(0f, body.linearVelocity.y));
                return;
            }
            hitThisSwing.Add(enemy);
            float factor = slam ? 1.25f * slamImpactMultiplier : hammer ? .65f : dash ?
                (DashDamageFactor(enemy.MaxHealth, launching || carrying ? Vector2.Distance(origin,dashOrigin) : Mathf.Abs(origin.x - dashOrigin.x)) * DashChargeDamageMultiplier()) : .8f;
            float push = slam ? Mathf.Sign(target.bounds.center.x - origin.x) : direction;
            bool deflected = false;
            float impact=slam ? 3f*slamImpactMultiplier : hammer ? 3f : 0f;
            if (!dash && !slam && power>0f)
                impact=BasicHitPoise(controller,hammer ? impact : .65f,ref parryUsed,out deflected,!hammer);
            enemy.TakeDamage(Mathf.Max(0, power) * factor);
            if (dash)
            {
                if (enemy != null && !enemy.IsDead && power > 0f)
                {
                    controller?.InterruptPressureOnHit();
                    if (launching && controller) controller.ReceiveSpearImpulse(attackAxis * 1.2f);
                }
                if (motion != Motion.Dash) return;
                if (!openingDash)
                {
                    if ((!enemy || enemy.IsDead) && dashContinuesRemaining > 0)
                        dashContinuesRemaining--;
                    else if (!SpendDashPierce())
                    {
                        CancelWeaponMotion();
                        return;
                    }
                }
                // Only ignore bodies we actually pierced. Attack triggers stay live.
                if (enemy && !enemy.IsDead) PassSpearBody(enemy);
                continue;
            }
            if (enemy.IsDead || power <= 0) continue;
            if (!hammer && !dash) enemy.ApplyBleed();
            if (!deflected && controller != null)
                controller.ReceiveKnockback(push, hammer ? 11f : 1.2f, slam ? 7f : hammer ? 4f : .4f,
                    hammer ? .28f : .08f, impact);
        }
    }

    private LineRenderer MakeLine(string label)
    {
        var go = new GameObject(label);
        go.transform.SetParent(transform, false);
        var line = go.AddComponent<LineRenderer>();
        line.sharedMaterial = slashMaterial;
        line.sortingLayerID = slashLine.sortingLayerID;
        line.sortingOrder = slashLine.sortingOrder + 1;
        line.useWorldSpace = true;
        line.enabled = false;
        return line;
    }

    private Vector2 thrustVisualAxis;

    private void ShowWeapon(float duration, bool landing, Vector2 thrustAxis = default)
    {
        thrustVisualAxis = thrustAxis.normalized;
        if (slashLine == null) return;
        if (shaft == null)
        {
            shaft = MakeLine("Weapon grip");
            head = MakeLine("Weapon edge");
        }
        visualWeapon = selected;
        visualStart = Time.time;
        visualDuration = duration;
        shock = landing;
    }

    private void LateUpdate()
    {
        UpdateBrakeView();
        if (!bowCharging) ReturnBowView();
        if (motion != Motion.Dash && !Braking) HideDashWind();
        if (shaft == null) return;
        float t = visualDuration > 0 ? Mathf.Clamp01((Time.time - visualStart) / visualDuration) : 1f;
        shaft.enabled = !shock && (t < 1 || motion != Motion.None);
        head.enabled = t < 1 || motion != Motion.None;
        if (!head.enabled)
        {
            HideDashWind();
            return;
        }
        Vector3 pivot = bodyCollider.bounds.center;
        bool hammer = visualWeapon == Weapon.Hammer;
        Color tint = hammer ? new Color(1f,.64f,.18f) : new Color(.28f,.92f,1f);
        head.loop = shock;
        if (shock)
        {
            head.positionCount = 40;
            tint.a = 1f - t;
            head.startColor = head.endColor = tint;
            head.startWidth = head.endWidth = .18f * (1f - t);
            for (int i = 0; i < 40; i++)
            {
                float a = i * Mathf.PI / 20f;
                head.SetPosition(i, pivot + new Vector3(Mathf.Cos(a), Mathf.Sin(a)) * (3f * Mathf.Sqrt(t)));
            }
            return;
        }
        float angle = !hammer ? 0 : motion == Motion.Slam ? -1.15f : Mathf.Lerp(1.3f, -.7f, Mathf.Sqrt(t));
        Vector3 axis = new Vector3(direction * Mathf.Cos(angle), Mathf.Sin(angle));
        if (visualWeapon == Weapon.Spear && flurryTarget)
        {
            Vector2 delta = flurryTarget.FormationBody.center - pivot;
            if (delta.sqrMagnitude > .0001f) thrustVisualAxis = delta.normalized;
            if (flurryEffect && thrustVisualAxis.sqrMagnitude > 0f)
                flurryEffect.transform.rotation = Quaternion.Euler(0f, 0f, SwordAngle(thrustVisualAxis));
        }
        if (!hammer && thrustVisualAxis.sqrMagnitude > 0f) axis = thrustVisualAxis;
        if (motion == Motion.Dash) axis = DashAxis;
        if (Braking) axis = brakeAim;
        Vector3 side = new Vector3(-axis.y, axis.x);
        Vector3 end = pivot + axis * (hammer ? 1.7f : (motion == Motion.Dash || Braking) ? 2.85f : 1.3f + 1.55f * Mathf.Sin(t * Mathf.PI));
        if (Braking && wallBrake && !leaped)
        {
            HideDashWind();
            shaft.enabled = head.enabled = false;
            return;
        }
        if (motion == Motion.Dash || Braking)
        {
            if (dashAura == null)
            {
                dashAura = MakeLine("SpearChargeAura");
                dashHeatBody = MakeLine("SpearHeatBody");
                dashWindUpper = MakeLine("SpearWindUpper");
                dashWindLower = MakeLine("SpearWindLower");

                // Fill behind the shaft; the two narrower streams overlap its edges.
                dashHeatBody.positionCount = 9;
                dashHeatBody.widthCurve = new AnimationCurve(
                    new Keyframe(0f, .015f), new Keyframe(.05f, .48f),
                    new Keyframe(.18f, .78f), new Keyframe(.45f, .8f),
                    new Keyframe(.65f, .88f), new Keyframe(.85f, .9f),
                    new Keyframe(1f, 0f));
                var windCurve = new AnimationCurve(
                    new Keyframe(0f, .25f), new Keyframe(.22f, 1f),
                    new Keyframe(.65f, .7f), new Keyframe(1f, 0f));
                dashWindUpper.widthCurve = windCurve;
                dashWindLower.widthCurve = windCurve;
                dashFlameGradient = new Gradient();
                dashFlameColors = new GradientColorKey[3];
                dashFlameAlphas = new[] {
                    new GradientAlphaKey(1f, 0f),
                    new GradientAlphaKey(.9f, .35f),
                    new GradientAlphaKey(0f, 1f)
                };
            }
            float charge = DashCharge;
            // Hold the peak for 0.10 seconds, then fade through the remaining 0.20.
            float flash = Mathf.Clamp01((.30f - (Time.time - dashFullChargeAt)) / .20f);
            float recoil = Mathf.SmoothStep(.68f, 1f, (Time.time - dashPiercedAt) / .15f);
            float expansion = Mathf.Lerp(1f, 1.4f, flash) * recoil * (1f + .4f * Mathf.Clamp01((flareUntil - Time.unscaledTime) / .16f));
            Color glow = Color.Lerp(new Color(1f,.55f,.05f,.85f), new Color(1f,.08f,.025f,.95f), charge);
            glow = Color.Lerp(glow, new Color(1f,.55f,.025f,1f), flash);
            Color core = Color.Lerp(new Color(1f,.91f,.56f,1f), new Color(1f,.99f,.83f,1f), flash);
            float width = (.24f + .24f * charge) * expansion;
            float speedStretch = Mathf.Clamp(dashSpeed / Mathf.Max(.01f, motor.RunSpeed), 0f, 1.5f);
            Vector3 tip = end + axis * (.65f + .11f * expansion);
            Vector3 tail = pivot - axis * ((.2f + 1.1f * charge + .35f * speedStretch) * expansion);

            dashFlameColors[0] = new GradientColorKey(core, 0f);
            dashFlameColors[1] = new GradientColorKey(glow, .25f);
            dashFlameColors[2] = new GradientColorKey(glow, 1f);
            dashFlameGradient.SetKeys(dashFlameColors, dashFlameAlphas);

            dashHeatBody.enabled = true;
            dashHeatBody.sortingOrder = shaft.sortingOrder - 2;
            dashHeatBody.widthMultiplier = width * 3.2f;
            dashHeatBody.colorGradient = dashFlameGradient;
            dashHeatBody.SetPosition(0, tip);
            dashHeatBody.SetPosition(1, tip - axis * .22f);
            dashHeatBody.SetPosition(2, end - axis * .12f);
            dashHeatBody.SetPosition(3, Vector3.Lerp(end, pivot, .25f));
            dashHeatBody.SetPosition(4, Vector3.Lerp(end, pivot, .5f));
            dashHeatBody.SetPosition(5, Vector3.Lerp(end, pivot, .75f));
            dashHeatBody.SetPosition(6, pivot);
            dashHeatBody.SetPosition(7, Vector3.Lerp(pivot, tail, .55f));
            dashHeatBody.SetPosition(8, tail);
            dashAura.enabled = true;
            dashAura.loop = false;
            dashAura.positionCount = 5;
            dashAura.startColor = new Color(core.r, core.g, core.b, .9f);
            dashAura.endColor = core;
            dashAura.widthMultiplier = (.07f + .05f * charge) * expansion;
            dashAura.sortingOrder = shaft.sortingOrder + 1;
            dashAura.SetPosition(0, tip - axis * .20f + side * width * .48f);
            dashAura.SetPosition(1, tip - axis * .06f + side * width * .24f);
            dashAura.SetPosition(2, tip);
            dashAura.SetPosition(3, tip - axis * .06f - side * width * .24f);
            dashAura.SetPosition(4, tip - axis * .20f - side * width * .48f);
            for (int i = 0; i < 2; i++)
            {
                var wind = i == 0 ? dashWindUpper : dashWindLower;
                float sign = i == 0 ? 1f : -1f;
                float flicker = Mathf.Sin(Time.unscaledTime * 31f + i * 2.4f);
                wind.enabled = true;
                wind.loop = false;
                wind.positionCount = 9;
                wind.sortingOrder = shaft.sortingOrder - 1;
                wind.colorGradient = dashFlameGradient;
                wind.widthMultiplier = (.16f + .20f * charge) * expansion;
                wind.SetPosition(0, tip);
                wind.SetPosition(1, tip - axis * .22f + side * sign * width * .65f);
                wind.SetPosition(2, end - axis * .12f + side * sign * width);
                wind.SetPosition(3, Vector3.Lerp(end, pivot, .25f) + side * sign * width * (1.15f + .12f * flicker));
                wind.SetPosition(4, Vector3.Lerp(end, pivot, .5f) + side * sign * width * .75f);
                wind.SetPosition(5, Vector3.Lerp(end, pivot, .75f) + side * sign * width * (1.35f - .15f * flicker));
                wind.SetPosition(6, pivot + side * sign * width * .9f);
                wind.SetPosition(7, Vector3.Lerp(pivot, tail, .55f) + side * sign * width * (1.45f + .25f * flicker));
                wind.SetPosition(8, tail - axis * (.12f * flicker) + side * sign * width * .45f);
            }
        }
        shaft.positionCount = head.positionCount = 2;
        shaft.startColor = new Color(.32f,.2f,.14f);
        shaft.endColor = tint;
        shaft.startWidth = shaft.endWidth = hammer ? .14f : .085f;
        shaft.SetPosition(0, pivot - axis * .3f);
        shaft.SetPosition(1, end);
        head.startColor = tint;
        head.endColor = Color.white;
        head.startWidth = hammer ? .55f : .32f;
        head.endWidth = hammer ? .55f : .01f;
        head.SetPosition(0, hammer ? end - side * .45f : end);
        head.SetPosition(1, hammer ? end + side * .45f : end + axis * .65f);
    }

    private static Texture2D[] slotIcons;
    private static readonly string[] slotKeys = { "1", "2", "3", "4" };
    private GUIStyle slotText;
    private GUIStyle hintText;

    // Original 24px pixel icons, in Weapon enum order. Coordinates start at the grip.
    private static Texture2D MakeSlotIcon(int id)
    {
        const int size = 24;
        Color32[] pixels = new Color32[size * size];
        Color32 edge = new Color32(30, 22, 24, 255), wood = new Color32(208, 122, 63, 255);
        Color32 steel = new Color32(158, 192, 213, 255), light = new Color32(246, 250, 233, 255);
        Color32 gold = new Color32(255, 203, 97, 255);
        for (int y = 1; y <= 22; y++)
        for (int x = 1; x <= 22; x++)
        {
            int u = x + y, v = x - y, d = Mathf.Abs(v);
            Color32 c = default;
            if (id == (int)Weapon.Bow)
            {
                int radius = (x - 3) * (x - 3) + (y - 3) * (y - 3);
                if (u == 24 && d <= 18) c = light;
                if (radius >= 258 && radius <= 351 && Mathf.Min(x, y) >= 3)
                    c = d <= 3 || d >= 15 ? gold : wood;
                if (v == 0 && u >= 10 && u <= 40) c = gold;
                if (u >= 36 && u <= 42 && d <= 42 - u && d <= 3) c = light;
            }
            else
            {
                if (u >= 5 && u <= 34 && d <= 1) c = wood;
                if (u >= 4 && u <= 7 && d <= 2) c = gold;
                if (id == (int)Weapon.Sword)
                {
                    if (u >= 15 && u <= 42 && d <= Mathf.Min(3, 42 - u)) c = v <= 0 ? light : steel;
                    if (u >= 12 && u <= 15 && d <= 7) c = gold;
                }
                else if (id == (int)Weapon.Spear)
                {
                    if (u >= 26 && u <= 30 && v >= 1 && v <= 7) c = new Color32(231, 78, 44, 255);
                    if (u >= 29 && u <= 31 && d <= 3) c = gold;
                    if (u >= 31 && d <= Mathf.Min(4, (44 - u) / 2)) c = v <= 0 ? light : steel;
                }
                else if (u >= 24 && u <= 34 && d <= 10)
                    c = d <= 2 ? gold : d >= 8 || u >= 33 ? light : steel;
            }
            pixels[y * size + x] = c;
        }
        var outlined = (Color32[])pixels.Clone();
        for (int i = 0; i < pixels.Length; i++)
            if (pixels[i].a != 0)
                foreach (int offset in new[] { -1, 1, -size, size })
                    if (pixels[i + offset].a == 0) outlined[i + offset] = edge;
        var icon = new Texture2D(size, size, TextureFormat.RGBA32, false)
            { filterMode = FilterMode.Point, hideFlags = HideFlags.HideAndDontSave };
        icon.SetPixels32(outlined);
        icon.Apply(false, true);
        return icon;
    }

    private static void HudRect(Rect rect, Color color)
    {
        GUI.color = color;
        GUI.DrawTexture(rect, Texture2D.whiteTexture);
    }

    private void OnGUI()
    {
        if (Time.timeScale <= 0 || Event.current.type != EventType.Repaint) return;

        if (slotIcons == null) slotIcons = new Texture2D[4];
        if (slotText == null)
        {
            slotText = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter,
                fontStyle = FontStyle.Bold, padding = new RectOffset() };
            slotText.normal.textColor = new Color32(255, 235, 195, 255);
            hintText = new GUIStyle(slotText) { fontStyle = FontStyle.Normal };
        }
        Color previousColor = GUI.color;
        float scale = Mathf.Min(Screen.width / 360f, Mathf.Clamp(Screen.height / 800f, .75f, 1.65f));
        float mid = Screen.width * .5f;
        float top = Screen.height - 78 * scale;
        float left = mid - UnlockedCount * 32 * scale;
        slotText.fontSize = Mathf.RoundToInt(13 * scale);
        hintText.fontSize = Mathf.RoundToInt(14 * scale);
        Color32 dark = new Color32(46, 31, 27, 248);
        Color32 gold = new Color32(255, 215, 129, 255);
        for (int i = 0; i < UnlockedCount; i++)
        {
            bool active = i == (int)selected;
            float x = left + (i * 64 + 2) * scale;
            float y = top - (active ? 6 : 0) * scale;
            Rect Slot(float a, float b, float w, float h) =>
                new Rect(x + a * scale, y + b * scale, w * scale, h * scale);
            HudRect(Slot(-2, -2, 64, 64), dark);
            HudRect(Slot(0, 0, 60, 60), active ? gold : new Color32(176, 139, 98, 255));
            float inset = active ? 4 : 2;
            HudRect(Slot(inset, inset, 60 - 2 * inset, 60 - 2 * inset),
                active ? new Color32(97, 71, 50, 255) : new Color32(61, 46, 41, 255));
            if (!slotIcons[i]) slotIcons[i] = MakeSlotIcon(i);
            GUI.color = Color.white;
            GUI.DrawTexture(Slot(9, 5, 46, 46), slotIcons[i]);
            GUI.Label(Slot(4, 4, 14, 16), slotKeys[i], slotText);
            float fill = -1;
            bool spearSlot = i == (int)Weapon.Spear;
            if (spearSlot && Time.time >= spearReady && Time.time < spearReady + .3f && spearReady > 0)
                HudRect(Slot(4,4,52,46), new Color(1,.8f,.2f,.4f));
            if ((i == (int)Weapon.Hammer && Time.time < slamReadyAt) || (spearSlot && Time.time < spearReady))
            {
                float remaining = (spearSlot ? spearReady : slamReadyAt) - Time.time;
                fill = 1f - remaining / (spearSlot ? 4f : Mathf.Max(.01f, slamCooldown));
                HudRect(Slot(4, 4, 52, 46 * (1f - Mathf.Clamp01(fill))), new Color(0,0,0,.65f));
                GUI.color = Color.white;
                GUI.Label(Slot(4, 19, 52, 22), $"{remaining:F1}s", slotText);
            }
            if (i == (int)Weapon.Sword)
                fill = 1 - (swordWaveReadyAt - Time.time) / Mathf.Max(.01f, swordWaveChargeTime);
            if (spearSlot && (motion == Motion.Dash || Braking))
                fill = DashCharge;
            if (i == (int)Weapon.Bow && bowCharging)
            {
                fill = BowCharge;
                if (airAim)
                {
                    float focusLeft = Mathf.Clamp01((airAimEnd-Time.unscaledTime)/Mathf.Max(.01f,airAimDuration));
                    HudRect(Slot(7,46,46,3), dark);
                    HudRect(Slot(7,46,46*focusLeft,3), new Color(.44f,.9f,1f));
                }
            }
            if (fill >= 0)
            {
                HudRect(Slot(7, 51, 46, 3), dark);
                HudRect(Slot(7, 51, 46 * Mathf.Clamp01(fill), 3),
                    fill >= 1 ? new Color32(134, 230, 181, 255) : gold);
                if (i == (int)Weapon.Spear)
                    for (int tier = 1; tier < DashSegments; tier++)
                        HudRect(Slot(7 + 46f * tier / DashSegments, 50, 1, 5), dark);
            }
        }
        string hint = Braking ? "Space: Leap    Release LMB: Dash / Throw outside" : selected == Weapon.Bow ? BowHint : selected == Weapon.Spear ? "LMB Thrust    Hold RMB Dash" :
            selected == Weapon.Hammer ? (Time.time < slamReadyAt ? "LMB Swing / Slam cooling" : "LMB Swing / Air slam") : (Time.time >= swordWaveReadyAt ? "LMB Slash / RMB Wave READY" : $"LMB Slash / Wave {swordWaveReadyAt - Time.time:F1}s");
        if (UnlockedCount > 1 && wheelKey != Key.None) hint += $"   {wheelKey}: Previous / Hold: Wheel";
        var label = new GUIContent(selected + "   ·   " + hint);
        float width = Mathf.Min(Screen.width - 8, hintText.CalcSize(label).x + 22 * scale);
        var caption = new Rect(mid - width / 2, top - 38 * scale, width, 24 * scale);
        HudRect(caption, dark);
        GUI.color = Color.white;
        GUI.Label(caption, label, hintText);
        if (wheelOpen) DrawWheel(scale, dark, gold);
        GUI.color = previousColor;
    }
}

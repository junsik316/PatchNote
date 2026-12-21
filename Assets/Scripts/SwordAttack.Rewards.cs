using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;

public sealed partial class SwordAttack
{
    private enum Weapon { Sword, Spear, Hammer, Bow }
    private enum Motion { None, Dash, Slam }
    private Playercontroller motor;
    private Weapon selected, unlocked;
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
    private float direction, dashStartX, dashSpeed, dashAcceleration, landedAt = -1f;
    [SerializeField, Min(1f)] private float spearDashSpeedMultiplier = 1.2f;
    [SerializeField, Min(.01f)] private float spearDashAccelerationTime = 5f;
    [SerializeField, Min(0)] private int spearDashKillContinues;
    private int dashContinuesRemaining;
    private float dashChargeTime;
    [Header("Hammer slam impact")]
    [SerializeField, Min(.1f)] private float slamReferenceSpeed = 16f;
    [SerializeField, Min(1f)] private float slamMaxImpactMultiplier = 4f;
    private float slamDownwardSpeed;
    private readonly List<(Collider2D player, Collider2D enemy)> slamIgnored = new();
    public bool AllowsMotionJump => motion == Motion.Dash;
    private float visualStart, visualDuration;
    private bool shock;
    private Weapon visualWeapon;
    private LineRenderer shaft, head, dashAura, dashHeatBody, dashWindUpper, dashWindLower;
    private Gradient dashFlameGradient;
    private GradientColorKey[] dashFlameColors;
    private GradientAlphaKey[] dashFlameAlphas;
    private float dashFullChargeAt = float.NegativeInfinity;

    public bool SlamProtected => motion == Motion.Slam || landedAt == Time.fixedTime;

    public void GrantRoomWeapon()
    {
        if (unlocked != Weapon.Bow) unlocked++;
    }

    private void Update()
    {
        if (Time.timeScale <= 0 || motor == null || motor.HitLocked || motion != Motion.None ||
            playerInput == null || !playerInput.inputIsActive)
        {
            CancelBowCharge();
            return;
        }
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
            float scroll = Mouse.current.scroll.ReadValue().y;
            if (Mathf.Abs(scroll) > .01f)
            {
                int count = UnlockedCount;
                int step = scroll > 0f ? 1 : -1;
                selected = (Weapon)(((int)selected + step + count) % count);
            }
        }
        if (selected != previous) CancelBowCharge();
        if (selected == Weapon.Bow)
        {
            UpdateBow();
            return;
        }
        if (selected == Weapon.Sword && Mouse.current != null &&
            Mouse.current.rightButton.wasPressedThisFrame && Time.time >= swordWaveReadyAt &&
            swordWaveRoutine == null)
        {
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
        Vector2 axis = Vector2.right * facing;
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
            var hits = Physics2D.BoxCastAll(pos, new Vector2(.3f, 1.25f), 0f, axis,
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
                    enemy.GetComponent<EnemyController>()?.ReceivePoiseDamage(poiseImpact);
            }
            if (stopped) break;
            pos += axis * step;
            remaining -= step;
            RenderSwordWave(pos, axis);
        }
        if (swordWaveVisual != null) swordWaveVisual.enabled = false;
        swordWaveRoutine = null;
    }

    private void RenderSwordWave(Vector2 pos, Vector2 axis)
    {
        if (swordWaveVisual == null) return;
        swordWaveVisual.enabled = true;
        swordWaveVisual.SetPosition(0, pos + Vector2.up * .65f - axis * .25f);
        swordWaveVisual.SetPosition(1, pos + axis * .15f);
        swordWaveVisual.SetPosition(2, pos - Vector2.up * .65f - axis * .25f);
    }

    private void StopSwordWave()
    {
        if (swordWaveRoutine != null) StopCoroutine(swordWaveRoutine);
        swordWaveRoutine = null;
        if (swordWaveVisual != null) swordWaveVisual.enabled = false;
    }

    private void BeginRewardAttack(bool dash)
    {
        direction = facing;
        hitThisSwing.Clear();
        bool hammer = selected == Weapon.Hammer;
        nextAttackTime = Time.time + (dash ? .95f : hammer ? .72f : .4f);
        if (dash)
        {
            motion = Motion.Dash;
            float maxSpeed = motor.RunSpeed * spearDashSpeedMultiplier;
            dashSpeed = Mathf.Clamp(direction * GetComponent<Rigidbody2D>().linearVelocity.x, 0f, maxSpeed);
            dashAcceleration = (maxSpeed - dashSpeed) / Mathf.Max(.01f, spearDashAccelerationTime);
            dashContinuesRemaining = spearDashKillContinues;
            dashChargeTime = 0f;
            dashFullChargeAt = float.NegativeInfinity;
            dashStartX = bodyCollider.bounds.center.x;
        }
        else if (hammer && !motor.isOnGround)
        {
            motion = Motion.Slam;
            slamDownwardSpeed = Mathf.Max(0f, -GetComponent<Rigidbody2D>().linearVelocity.y);
            IgnoreSlamEnemyCollisions();
        }
        else
            Strike(false);
        ShowWeapon(dash ? .32f : hammer ? .29f : .2f, false);
    }

    // Called instead of ordinary horizontal movement during a committed attack.
    public bool TickWeaponMotion(Rigidbody2D body)
    {
        if (motion == Motion.None) return false;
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
        dashChargeTime += Time.fixedDeltaTime;
        if (previousCharge < spearDashAccelerationTime && dashChargeTime >= spearDashAccelerationTime)
            dashFullChargeAt = Time.time;
        Strike(false);
        if (motion != Motion.Dash) return true;
        dashSpeed = Mathf.MoveTowards(dashSpeed, motor.RunSpeed * spearDashSpeedMultiplier,
            dashAcceleration * Time.fixedDeltaTime);
        body.linearVelocity = new Vector2(direction * dashSpeed, v.y);
        return true;
    }

    private void OnCollisionEnter2D(Collision2D collision) => HandleWeaponCollision(collision);
    private void OnCollisionStay2D(Collision2D collision) => HandleWeaponCollision(collision);

    private void HandleWeaponCollision(Collision2D collision)
    {
        if (motion == Motion.Dash && collision.collider.CompareTag("Ground"))
            for (int i = 0; i < collision.contactCount; i++)
                if (collision.GetContact(i).normal.x * direction < -.6f)
                {
                    CancelWeaponMotion();
                    return;
                }
        TrySlam(collision);
    }

    private void TrySlam(Collision2D collision)
    {
        if (!isActiveAndEnabled || motion != Motion.Slam || !collision.collider.CompareTag("Ground")) return;
        for (int i = 0; i < collision.contactCount; i++)
        {
            if (collision.GetContact(i).normal.y < .65f) continue;
            landedAt = Time.fixedTime;
            motion = Motion.None;
            nextAttackTime = Mathf.Max(nextAttackTime, Time.time + .35f);
            // Ground is static; relative velocity also captures the final physics step.
            float impactSpeed = Mathf.Max(slamDownwardSpeed, Mathf.Abs(collision.relativeVelocity.y));
            float impactMultiplier = Mathf.Clamp(impactSpeed / Mathf.Max(.1f, slamReferenceSpeed),
                1f, Mathf.Max(1f, slamMaxImpactMultiplier));
            slamDownwardSpeed = 0f;
            Strike(true, impactMultiplier);
            RestoreSlamEnemyCollisions();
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
                slamIgnored.Add((own, other));
            }
        }
    }

    private void RestoreSlamEnemyCollisions()
    {
        foreach (var pair in slamIgnored)
            if (pair.player != null && pair.enemy != null)
                Physics2D.IgnoreCollision(pair.player, pair.enemy, false);
        slamIgnored.Clear();
    }

    public void CancelWeaponMotion()
    {
        CancelBowCharge();
        RestoreSlamEnemyCollisions();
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

    private float DashChargeDamageMultiplier()
    {
        float charge = Mathf.Clamp01(dashChargeTime / Mathf.Max(.01f, spearDashAccelerationTime));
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
        Vector2 center = origin + Vector2.right * direction * (b.extents.x + reachX * .5f - .12f);
        var hits = slam ? Physics2D.OverlapCircleAll(origin, 3f) :
            Physics2D.OverlapBoxAll(center, new Vector2(reachX + .24f, hammer ? 1.65f : .85f), 0f);
        float power = CardManager.Instance != null ?
            CardManager.Instance.GetModifiedStatValue(EffectTarget.Player, StatType.AttackPower, baseAttackPower)
            : baseAttackPower;
        bool parryUsed=false;
        if (!dash && !slam) V144Rock.BreakBox(origin,center,new Vector2(reachX+.24f,hammer?1.65f:.85f));
        if (!dash && !slam) System.Array.Sort(hits,(a,b)=>HitDistance(a,origin).CompareTo(HitDistance(b,origin)));
        foreach (var target in hits)
        {
            if (target == null || target.isTrigger) continue;
            var enemy = target.GetComponentInParent<EnemyLife>();
            if (enemy == null || enemy.IsDead || hitThisSwing.Contains(enemy) ||
                IsBlockedByTerrain(origin, target.bounds.center)) continue;
            hitThisSwing.Add(enemy);
            float factor = slam ? 1.25f * slamImpactMultiplier : hammer ? .65f : dash ?
                (DashDamageFactor(enemy.MaxHealth, Mathf.Abs(origin.x - dashStartX)) * DashChargeDamageMultiplier()) : .8f;
            float push = slam ? Mathf.Sign(target.bounds.center.x - origin.x) : direction;
            var controller = enemy.GetComponent<EnemyController>();
            float impact=slam ? 3f*slamImpactMultiplier : hammer ? 3f : .65f;
            if (!dash && !slam && power>0f)
                impact=BasicHitPoise(controller,impact,ref parryUsed);
            enemy.TakeDamage(Mathf.Max(0, power) * factor);
            if (dash)
            {
                if (enemy != null && !enemy.IsDead && power > 0f)
                    enemy.GetComponent<EnemyController>()?.ReceivePoiseDamage(.65f);
                if (motion != Motion.Dash) return;
                if (enemy.IsDead && dashContinuesRemaining > 0)
                {
                    dashContinuesRemaining--;
                    continue;
                }
                CancelWeaponMotion();
                return;
            }
            if (enemy.IsDead || power <= 0) continue;
            if (!hammer && !dash) enemy.ApplyBleed();
            if (controller != null)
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

    private void ShowWeapon(float duration, bool landing)
    {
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
        if (motion != Motion.Dash) HideDashWind();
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
        Vector3 side = new Vector3(-axis.y, axis.x);
        Vector3 end = pivot + axis * (hammer ? 1.7f : motion == Motion.Dash ? 2.85f : 1.3f + 1.55f * Mathf.Sin(t * Mathf.PI));
        if (motion == Motion.Dash)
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
            float charge = Mathf.Clamp01(dashChargeTime / Mathf.Max(.01f, spearDashAccelerationTime));
            // Hold the peak for 0.10 seconds, then fade through the remaining 0.20.
            float flash = Mathf.Clamp01((.30f - (Time.time - dashFullChargeAt)) / .20f);
            float expansion = Mathf.Lerp(1f, 1.4f, flash);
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
                float flicker = Mathf.Sin(Time.time * 31f + i * 2.4f);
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

    private void OnGUI()
    {
        if (Time.timeScale <= 0) return;
        string hint = selected == Weapon.Bow ? BowHint : selected == Weapon.Spear ? "LMB Thrust    Hold RMB Dash" :
            selected == Weapon.Hammer ? "LMB Swing / Air slam" : (Time.time >= swordWaveReadyAt ? "LMB Slash / RMB Wave READY" : $"LMB Slash / Wave {swordWaveReadyAt - Time.time:F1}s");
        string slots = selected == Weapon.Sword ? "[1 Sword]" : "1 Sword";
        if (unlocked != Weapon.Sword) slots += selected == Weapon.Spear ? "   [2 Spear]" : "   2 Spear";
        if ((int)unlocked >= (int)Weapon.Hammer) slots += selected == Weapon.Hammer ? "   [3 Hammer]" : "   3 Hammer";
        if (unlocked == Weapon.Bow) slots += selected == Weapon.Bow ? "   [4 Bow]" : "   4 Bow";
        float boxWidth = unlocked == Weapon.Bow ? 430f : 310f;
        GUI.Box(new Rect(Screen.width * .5f - boxWidth * .5f, Screen.height - 57, boxWidth, 48), slots + "   (Wheel)\n" + hint);
    }
}

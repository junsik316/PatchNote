# V14.4.2 – Formation approach and one-shot opportunity

- Alerted melee enemies reserve a left/right rank independently of arrival.
  The reserve dwell gate remains only in temporary exchanges, not normal vacancy filling.
  Existing assignments receive continuity priority; attack/hop/approach reservations are not reassigned to the physical side while locked.
- A participant moves toward a reachable slot or toward a reachable intermediate column.
  An unavailable or blocked slot without further progress can be reassigned; surplus enemies keep pressure roles.
  Normal melee tokens are granted only once the participant reaches the assigned slot and actual start envelope, apart from the existing temporary-promotion exception.
- Melee formation min/goal fractions are 15%/60% (body clearance and the actual start envelope take precedence).
- A building melee participant can independently earn one opportunity when the player enters its full attack geometry, without spending a normal or temporary token.
  It follows a reachable intercept position for up to 1 second, then uses the normal attack only if the real start geometry is valid and it reached the intercept.
  Once triggered, another opportunity requires leaving the full geometry for 0.15 seconds. Cooldown, attack warning, parry and damage remain unchanged.
- Predict only falling: use current X and the player's current vertical rigidbody velocity and gravity scale, sweep its body downward to the first Ground collider within a 1-second horizon. Standing/rising/no landing within the horizon uses the current point.
  No predictive aiming during the attack warning is added.
- Debug label: L/R plus rank for formation participants, O for opportunity. Normal and temporary capacity formulas, ranged/disruptor pools, elite attacks and rock projectile mechanics are unchanged.

## Unity verification
- PatchNote > Diagnostics > Check V14.4.2 formation & opportunity (formula/transition guards).
- PatchNote > Diagnostics > V14.4 Formation & Pressure Test (reusable scene).
- Verify initial cramped-side spawn spreads into L/R slots; vacant slots are filled without reserve dwell; only actual arrived participants get T; a passing player's full-range entrance can trigger Intercept/O even before arrival; a continuous overlap does not repeatedly trigger O.
- Repeat on stepped, signed and upper-deck terrain, with modified player gravity, and check telegraphs/parry remain as before.

Unity was not available in the editing environment, so the editor diagnostics and play-mode cases must be run in Unity.

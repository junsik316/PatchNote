using UnityEngine;

// A directional shove that denies space without increased health damage.
public sealed class GuardianController : AreaWindupEnemyController
{
    public override EnemyArchetype Archetype => EnemyArchetype.Guardian;
    public override bool UsesPrefabProfile => true;

    protected override Rect BuildAttackArea(Bounds body, float direction)
    {
        float reach = Mathf.Max(0.1f, attackRange);
        float edge = body.center.x + direction * body.extents.x;
        const float overlap = 0.12f;
        return new Rect(direction > 0f ? edge - overlap : edge - reach,
            body.center.y - attackHeight * 0.5f, reach + overlap, attackHeight);
    }
}

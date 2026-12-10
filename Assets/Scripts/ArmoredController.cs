using UnityEngine;

// Slow, committed attack covering both sides of the body.
public sealed class ArmoredController : AreaWindupEnemyController
{
    public override EnemyArchetype Archetype => EnemyArchetype.Armored;
    public override bool UsesPrefabProfile => true;

    protected override Rect BuildAttackArea(Bounds body, float direction)
    {
        float reach = Mathf.Max(0.1f, attackRange);
        return new Rect(body.min.x - reach, body.center.y - attackHeight * 0.5f,
            body.size.x + reach * 2f, attackHeight);
    }
}

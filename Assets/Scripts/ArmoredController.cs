using UnityEngine;

public sealed class ArmoredController : TelegraphedMeleeController
{
    public override EnemyArchetype Archetype => EnemyArchetype.Armored;
    public override bool UsesPrefabProfile => true;

    // Two world units on each side of the body center, including the body.
    protected override Rect BuildAttackArea(Bounds body, float direction)
    {
        float reach = Mathf.Max(0.1f, attackRange);
        return new Rect(body.center.x - reach, body.center.y - attackHeight * 0.5f,
            reach * 2f, attackHeight);
    }
}

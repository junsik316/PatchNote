// Dedicated behavior extension point; keeps existing attack timing in this pass.
public sealed class ArmoredController : EnemyController
{
    public override EnemyArchetype Archetype => EnemyArchetype.Armored;
    public override bool UsesPrefabProfile => true;
}

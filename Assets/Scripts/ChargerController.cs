// Dedicated profile; unique behavior is a later gameplay pass.
public sealed class ChargerController : EnemyController
{
    public override EnemyArchetype Archetype => EnemyArchetype.Charger;
    public override bool UsesPrefabProfile => true;
}

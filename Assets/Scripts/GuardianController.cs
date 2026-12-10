// Dedicated profile; unique behavior is a later gameplay pass.
public sealed class GuardianController : EnemyController
{
    public override EnemyArchetype Archetype => EnemyArchetype.Guardian;
    public override bool UsesPrefabProfile => true;
}

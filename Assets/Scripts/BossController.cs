// Dedicated profile; unique behavior is a later gameplay pass.
public sealed class BossController : EnemyController
{
    public override EnemyArchetype Archetype => EnemyArchetype.Boss;
    public override bool UsesPrefabProfile => true;
}

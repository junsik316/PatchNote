// Dedicated behavior extension point; keeps existing attack timing in this pass.
public sealed class SkirmisherController : EnemyController
{
    public override EnemyArchetype Archetype => EnemyArchetype.Skirmisher;
    public override bool UsesPrefabProfile => true;
}

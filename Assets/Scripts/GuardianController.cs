public sealed class GuardianController : TelegraphedMeleeController
{
    public override EnemyArchetype Archetype => EnemyArchetype.Guardian;
    public override bool UsesPrefabProfile => true;
}

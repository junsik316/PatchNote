public sealed class ChaserController : TelegraphedMeleeController
{
    public override EnemyArchetype Archetype => EnemyArchetype.Chaser;
    public override bool UsesPrefabProfile => true;
}

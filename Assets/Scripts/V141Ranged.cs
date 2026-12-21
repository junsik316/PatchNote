using UnityEngine;

public sealed class V141Ranged : EnemyController
{
    float fire;
    Vector2 aim;
    LineRenderer warning;
    public override bool IsAttackWindup => fire>0;
    protected override void TryAttack()
    {
        if(!warning)
        {
            warning=gameObject.AddComponent<LineRenderer>();
            warning.material=new Material(Shader.Find("Sprites/Default"));
            warning.startWidth=warning.endWidth=.06f;
            warning.startColor=warning.endColor=Color.red;
            warning.positionCount=2;
        }
        aim=player.position;
        warning.enabled=true;
        warning.SetPosition(0,transform.position);
        warning.SetPosition(1,aim);
        fire=Time.time+.75f;
        BeginWindupPoise();
    }
    protected override bool TickPendingAttack()
    {
        if(fire<=0) return false;
        StopMoving();
        if(Time.time<fire) return true;
        bool blocked=false;
        foreach(var hit in Physics2D.LinecastAll(transform.position,aim))
            if(IsGround(hit.collider)) blocked=true;
        if(!blocked && Vector2.Distance(player.position,aim)<.75f)
            player.GetComponentInChildren<IDamagable>()?.TryTakeDamage(EffectiveDamage,transform.position);
        CancelAttack();
        return true;
    }
    protected override void CancelAttack()
    {
        if(fire>0) nextAttackTime=Time.time+attackInterval;
        fire=0;
        if(warning) warning.enabled=false;
        ResetWindupPoise();
    }
}

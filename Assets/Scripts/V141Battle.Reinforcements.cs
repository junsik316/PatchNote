using UnityEngine;
using System.Collections.Generic;

public partial class V141Battle
{
    public static readonly string[] Types={"Chaser","Guardian","Armored","Skirmisher","Charger","Ranged",
        "Hybrid","Healer","Barrier","Summoner","Commander"};
    public GameObject[] roster;
    public int seed;
    int serial;

    public IEnumerable<Agent> ModuleMembers(int module,bool byPosition=false)
    {
        foreach(var a in agents)
            if(a.unit && a.hp && !a.hp.IsDead && (byPosition?a.CurrentModule:a.HomeModule)==module)
                yield return a;
    }

    public static EnemyController Attach(GameObject obj,string role)
    {
        var unit=obj.GetComponent<EnemyController>();
        if(unit) return unit;
        var body=obj.GetComponent<Rigidbody2D>();
        if(!body) body=obj.AddComponent<Rigidbody2D>();
        body.freezeRotation=true;
        if(role=="Ranged") unit=obj.AddComponent<V141Ranged>();
        else unit=obj.AddComponent<V142Elite>();
        unit.attackRange=role=="Commander"?2.4f:10;
        unit.detectionRange=12;
        unit.loseRange=16;
        if(!obj.GetComponent<EnemyLife>()) obj.AddComponent<EnemyLife>();
        return unit;
    }

    public int DirectCount(V142Elite caster)
    {
        int count=0;
        foreach(var a in agents)
            if(a.summoner==caster && a.unit && a.hp && !a.hp.IsDead) count++;
        return count;
    }

    public bool Reinforce(V142Elite caster,int type,System.Random random)
    {
        if(roster==null || type<0 || type>=roster.Length || !roster[type] || DirectCount(caster)>=15)
            return false;
        var parent=caster.v141;
        int first=random.Next(island.groups.Count);
        for(int i=0;i<island.groups.Count;i++)
        {
            int home=(first+i)%island.groups.Count;
            var g=island.groups[home];
            if(g.index!=parent.HomeModule || g.upper) continue;
            int start=random.Next(g.width);
            for(int k=0;k<g.width;k++)
            {
                int j=(start+k)%g.width;
                var feet=(Vector2)transform.position+new Vector2(g.x+j+.5f,g.surface[j]*.25f);
                if(Vector2.Distance(feet,player.position)<1.5f) continue;
                var prefab=roster[type];
                var box=prefab.GetComponent<BoxCollider2D>();
                Vector2 size=box?(Vector2)Vector3.Scale(box.size,prefab.transform.localScale):Vector2.one;
                size=new Vector2(Mathf.Abs(size.x),Mathf.Abs(size.y));
                var center=feet+Vector2.up*(size.y*.5f+.025f);
                bool blocked=false;
                foreach(var hit in Physics2D.OverlapBoxAll(center,size,0))
                    if(!hit.isTrigger && hit.CompareTag("Ground")) {blocked=true;break;}
                if(blocked) continue;
                var obj=Instantiate(prefab,feet,Quaternion.identity,transform);
                var unit=Attach(obj,Types[type]);
                var bounds=obj.GetComponent<Collider2D>().bounds;
                unit.rb.position+=(Vector2)(feet-new Vector2(bounds.center.x,bounds.min.y))+Vector2.up*.025f;
                Physics2D.SyncTransforms();
                RegisterEnemy(new Agent{unit=unit,home=home,role=Types[type]},caster);
                PatchVfx.Play(
    "Summon",
    feet,
    scale: 2.0f,
    target: unit.transform
);
                return true;
            }
        }
        return false;
    }
}

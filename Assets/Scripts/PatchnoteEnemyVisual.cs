using System;
using System.Collections.Generic;
using UnityEngine;

// Sprite animation is a presentation of already-authoritative AI states.
// No Animator event, rigidbody change, hitbox, or new attack timer.
[DisallowMultipleComponent]
public sealed class PatchnoteEnemyVisual : MonoBehaviour
{
    const int FrameSize=64;
    const float PixelsPerUnit=32f;
    const int Idle=0,Move=1,Attack=2,Hurt=3,Death=4,Skill=5;
    [Serializable] sealed class Definition
    {
        public int[] counts;
        public int idleWidth,idleHeight,footY,contact;
        public float pivotX;
        public bool facesLeft;
    }
    sealed class Skin
    {
        public Definition definition;
        public Sprite[][] clips;
    }
    static readonly Dictionary<string,Skin> skins=new Dictionary<string,Skin>();
    static readonly Dictionary<string,string[]> replacements = new Dictionary<string,string[]>
    {
        { "Chaser", new[]{ "Soldier", "Orc" } },
        { "Skirmisher", new[]{ "BloodMonsterA", "DemonA" } },
        { "Armored", new[]{ "ArmoredAxeman", "Minotaur", "Orc" } },
        { "Guardian", new[]{ "KnightTemplar", "BlackKnightA", "SoldierGuard", "Soldier" } },
        { "Charger", new[]{ "Lancer", "Hellhound", "DemonA" } }
    };

    static Skin LocalSkin(string role)
    {
        if(!replacements.TryGetValue(role,out var options)) return null;
        string key="ZerieLocal/"+role;
        if(skins.TryGetValue(key,out var cached)) return cached;
        foreach(string name in options)
        {
            string path="ZerieLocal/"+name;
            var json=Resources.Load<TextAsset>(path+"Clips");
            if(!json) continue;
            var tex=Resources.Load<Texture2D>(path);
            var d=JsonUtility.FromJson<Definition>(json.text);
            if(!tex || tex.height!=500 || d?.counts==null || d.counts.Length!=5 ||
               d.idleWidth<=0 || d.idleHeight<=0 ||
               Array.Exists(d.counts,n=>n<1 || n>tex.width/100)) continue;
            var skin=new Skin{definition=d,clips=new Sprite[6][]};
            var pivot=new Vector2(d.pivotX/100f,1f-d.footY/100f);
            for(int row=0;row<5;row++)
            {
                skin.clips[row]=new Sprite[d.counts[row]];
                for(int i=0;i<d.counts[row];i++)
                    skin.clips[row][i]=Sprite.Create(tex,new Rect(i*100,(4-row)*100,100,100),
                        pivot,PixelsPerUnit,0,SpriteMeshType.FullRect);
            }
            skin.clips[Skill]=skin.clips[Attack];
            return skins[key]=skin;
        }
        return skins[key]=null;
    }

    static Skin Load(string name)
    {
        if(skins.TryGetValue(name,out var cached)) return cached;
        var data=PatchnoteArt.Text("Enemies/"+name+"Clips");
        var tex=PatchnoteArt.Texture("Enemies/"+name);
        if(!data || !tex || tex.width!=1024 || tex.height!=384) return null;
        var d=JsonUtility.FromJson<Definition>(data.text);
        if(d==null || d.counts==null || d.counts.Length!=6 || d.idleWidth<=0 || d.idleHeight<=0) return null;
        var s=new Skin{definition=d,clips=new Sprite[6][]};
        Vector2 pivot=new Vector2(d.pivotX/FrameSize,1-d.footY/(float)FrameSize);
        for(int row=0;row<6;row++)
        {
            if(d.counts[row]<1 || d.counts[row]>16) return null;
            s.clips[row]=new Sprite[d.counts[row]];
            for(int i=0;i<d.counts[row];i++)
                s.clips[row][i]=Sprite.Create(tex,new Rect(i*FrameSize,
                    tex.height-(row+1)*FrameSize,FrameSize,FrameSize),pivot,PixelsPerUnit,0,SpriteMeshType.FullRect);
        }
        skins.Add(name,s);
        return s;
    }

    public static string SkinFor(string role)
    {
        switch(role)
        {
            case "Chaser":case "Guardian":case "Armored":case "Skirmisher":case "Charger":return role;
            case "Ranged":case "Hybrid":return "Caster";
            case "Barrier":case "Commander":return "Armored";
            case "Healer":case "Summoner":return role;
            default:return null; // preserve the separate boss art
        }
    }
    static Color RoleColor(string role)
    {
        switch(role)
        {
            case "Hybrid":return new Color(.78f,.78f,1);
            case "Healer":return new Color(.8f,1,.82f);
            case "Barrier":return new Color(.68f,.9f,1);
            case "Summoner":return new Color(.92f,.75f,1);
            case "Commander":return new Color(1,.89f,.6f);
            default:return Color.white;
        }
    }
    public static bool AssetsReady()
    {
        foreach(string role in V141Battle.Types) if(Load(SkinFor(role))==null) return false;
        return true;
    }
    public static void TryAttach(EnemyController enemy)
    {
        if(!enemy || enemy.GetComponent<PatchnoteEnemyVisual>()) return;
        string role=enemy.v141!=null?enemy.v141.role:enemy.Archetype.ToString();
        string name=SkinFor(role);
        if(name==null) return;
        var skin=LocalSkin(role) ?? Load(name);
        var original=enemy.GetComponent<SpriteRenderer>();
        if(skin==null || !original) return;
        var visual=enemy.gameObject.AddComponent<PatchnoteEnemyVisual>();
        visual.Initialize(enemy,original,skin,role);
    }

    EnemyController unit;
    EnemyLife life;
    SpriteRenderer art;
    Skin skin;
    string role;
    Color tint;
    float previousHealth,hitUntil,strikeUntil,strikeStart,poseStart,lastEnd;
    int currentClip=-1,lastWarning=-1;
    bool lastWindup,lastParried,dead;
    float flashUntil;
    uint seenInterruption;
    int attackClip=Attack;

    void Initialize(EnemyController enemy,SpriteRenderer original,Skin definition,string roleName)
    {
        unit=enemy;life=GetComponent<EnemyLife>();skin=definition;role=roleName;
        seenInterruption=unit.ArtInterruption;
        tint=role=="Guardian" && definition.definition.contact>0 ? new Color(.68f,.9f,1f) : RoleColor(role);
        previousHealth=life?life.CurrentHealth:0;
        var go=new GameObject("Animated Enemy Art");
        go.transform.SetParent(transform,false);
        art=go.AddComponent<SpriteRenderer>();
        art.sortingLayerID=original.sortingLayerID;
        art.sortingOrder=original.sortingOrder;
        art.sharedMaterial=PatchnoteArt.Unlit?PatchnoteArt.Unlit:original.sharedMaterial;
        art.flipX=skin.definition.facesLeft; // controllers face +X via their root scale
        art.sprite=skin.clips[Idle][0];
        original.enabled=false;
        UpdatePlacement();
    }

    void UpdatePlacement()
    {
        var bounds=unit.FormationBody;
        // Fit the idle silhouette to the existing body; use a fixed scale
        // for every frame so attacks and recoil don't change collider size.
        var d=skin.definition;
        float size=Mathf.Min(bounds.size.x*1.18f*PixelsPerUnit/d.idleWidth,
            bounds.size.y*.95f*PixelsPerUnit/d.idleHeight);
        Vector3 scale=transform.lossyScale;
        art.transform.localScale=new Vector3(size/Mathf.Max(.001f,Mathf.Abs(scale.x)),
            size/Mathf.Max(.001f,Mathf.Abs(scale.y)),1);
        // Pose only the child sprite around its foot pivot.
        art.transform.localRotation = Quaternion.Euler(0f, 0f, unit.ArtParried ? unit.ParryLean : unit.HitLean);
        float squash = unit.HitSquash * .15f;
        art.transform.localScale = Vector3.Scale(art.transform.localScale,
            new Vector3(1f + squash, 1f - squash, 1f));
        art.transform.position=new Vector3(bounds.center.x,bounds.min.y,transform.position.z);
    }
    void Pose(int clip,int frame)
    {
        var frames=skin.clips[clip];
        art.sprite=frames[Mathf.Clamp(frame,0,frames.Length-1)];
    }
    void Loop(int clip,float fps)
    {
        if(currentClip!=clip){currentClip=clip;poseStart=Time.time;}
        Pose(clip,Mathf.FloorToInt((Time.time-poseStart)*fps)%skin.clips[clip].Length);
    }
    void OneShot(int clip,float t)
    {
        currentClip=clip;
        Pose(clip,Mathf.FloorToInt(Mathf.Clamp01(t)*skin.clips[clip].Length));
    }
    int StrikeFrame(int clip)
    {
        int last=skin.clips[clip].Length-1;
        return skin.definition.contact>0 ? Mathf.Min(last,skin.definition.contact) : Mathf.RoundToInt(last*.35f);
    }
    bool Support=>role=="Ranged" || role=="Healer" || role=="Barrier" || role=="Summoner";
    void PoseParry()
    {
        float age=unit.ParryPoseAge;
        if(age<SwordAttack.DecisionEnd)
        {
            // Continue the normal windup through contact and the next trail sprite.
            int contact=StrikeFrame(Attack);
            int arcEnd=Mathf.Min(contact+1,skin.clips[Attack].Length-1);
            currentClip=Attack;
            if(age<SwordAttack.ContactLead)
            {
                int step=Mathf.FloorToInt(age/(SwordAttack.ContactLead/3f) + .00001f);
                Pose(Attack,Mathf.Min(arcEnd,contact-1+step));
                return;
            }
            float reverse=Mathf.InverseLerp(SwordAttack.ClashEnd,SwordAttack.ReboundEnd,age);
            Pose(Attack,Mathf.RoundToInt(Mathf.Lerp(arcEnd,0,reverse)));
            return;
        }
        OneShot(Hurt,Mathf.InverseLerp(SwordAttack.DecisionEnd,SwordAttack.ParryEnd,age));
    }

    void LateUpdate()
    {
        if(dead || !unit || !art) return;
        UpdatePlacement();
        float now=Time.time;
        if(!life) life=GetComponent<EnemyLife>();
        bool damaged=life && life.CurrentHealth+.001f<previousHealth;
        if(life) previousHealth=life.CurrentHealth;
        int warning=unit.ArtWarningPhase;
        bool parried=unit.ArtParried;
        bool windup=unit.V141Engaged || unit.IsAttackWindup;
        bool stunned=unit.IsPoiseStunned || unit.CurrentState==EnemyController.EnemyState.Stunned ||
            unit.CurrentState==EnemyController.EnemyState.Stagger;
        // A hit on an armoured windup should not visually cancel a live attack.
        bool interrupted=seenInterruption!=unit.ArtInterruption;
        seenInterruption=unit.ArtInterruption;
        bool attacking=windup || warning>=0 || now<strikeUntil || lastWindup || lastWarning>=0;
        if(damaged) flashUntil=now+.085f;
        if(interrupted || (parried && !lastParried) || (damaged && !attacking))
        {
            hitUntil=now+.27f;
            strikeUntil=0;
        }
        else if(windup || warning>=0) hitUntil=0f;
        if(warning>=0) lastEnd=now+unit.ArtWarningRemaining;
        if((lastWarning>=0 && lastWarning<3 && (warning==3 || warning<0 && now>=lastEnd-.035f)) ||
           (lastWarning<0 && lastWindup && !windup))
        {
            if(!stunned && !interrupted && !lastParried && !parried && now>=hitUntil)
            {
                strikeStart=now;strikeUntil=now+.30f;
            }
        }
        lastWarning=warning;lastWindup=windup;lastParried=parried;
        art.color=now<flashUntil ? Color.Lerp(tint,new Color(1,.5f,.4f),.55f) : tint;
        if(stunned || parried || now<hitUntil)
        {
            if(parried) PoseParry();
            else if(stunned && now>=hitUntil) Pose(Hurt,skin.clips[Hurt].Length-1);
            else OneShot(Hurt,1-(hitUntil-now)/.27f);
            art.color=parried?(unit.ParryPoseAge<SwordAttack.ContactLead ? Color.white : new Color(.60f,1,1)):Color.Lerp(tint,new Color(1,.62f,.62f),.45f);
            strikeUntil=0;
        }
        else if(now<strikeUntil)
        {
            int start=StrikeFrame(attackClip);
            Pose(attackClip,Mathf.RoundToInt(Mathf.Lerp(start,skin.clips[attackClip].Length-1,
                Mathf.Clamp01((now-strikeStart)/.30f))));
        }
        else if(warning>=0 && warning<=2)
        {
            attackClip=Attack;
            // Hold the actual anticipation pose during the authoritative
            // yellow/green warning. The green window is not extended.
            int frame=skin.definition.contact>0
                ? Mathf.Max(0,StrikeFrame(Attack)-(3-warning))
                : Mathf.RoundToInt((skin.clips[Attack].Length-1)*(warning==2?.35f:.15f));
            Pose(Attack,frame);
            currentClip=Attack;
            if(warning==1) art.color=Color.Lerp(tint,new Color(1,.83f,.40f),.45f);
            if(warning==2) art.color=new Color(.56f,1,.62f);
        }
        else if(windup)
        {
            attackClip=Support?Skill:Attack;
            // Lasers and other non-parryable attacks never get green.
            if(currentClip!=attackClip){currentClip=attackClip;poseStart=now;}
            Pose(attackClip,Mathf.Min(skin.definition.contact>0 ? StrikeFrame(attackClip)-1 : Mathf.RoundToInt((skin.clips[attackClip].Length-1)*.45f),
                Mathf.FloorToInt((now-poseStart)*10)));
        }
        else if(unit.v141!=null && (unit.v141.state=="Special" || unit.v141.state=="Support"))
        {
            Loop(Skill,7);
        }
        else if(unit.rb && (Mathf.Abs(unit.rb.linearVelocity.x)>.15f ||
            unit.CurrentState==EnemyController.EnemyState.Airborne))
        {
            Loop(Move,9);
        }
        else
        {
            bool resting=unit.v141!=null && unit.v141.state=="Rest";
            Loop(Idle,resting?2:5);
        }
    }

    public void PlayDeath()
    {
        if(dead || !art || skin==null) return;
        dead=true;
        // A renderer-only effect is a sibling under the room encounter
        // root, so room transitions clean it up without delaying death.
        var obj=new GameObject("Enemy Death Art");
        obj.transform.SetParent(transform.parent,true);
        obj.transform.position=art.transform.position;
        Vector3 worldScale=art.transform.lossyScale;
        worldScale=new Vector3(Mathf.Abs(worldScale.x),Mathf.Abs(worldScale.y),1);
        bool mirrored=art.transform.localToWorldMatrix.MultiplyVector(Vector3.right).x<0;
        obj.transform.localScale=worldScale;
        if(obj.transform.parent)
        {
            var p=obj.transform.parent.lossyScale;
            var s=worldScale;
            obj.transform.localScale=new Vector3(s.x/Mathf.Max(.001f,Mathf.Abs(p.x)),
                s.y/Mathf.Max(.001f,Mathf.Abs(p.y)),1);
        }
        var r=obj.AddComponent<SpriteRenderer>();
        r.sortingLayerID=art.sortingLayerID;r.sortingOrder=art.sortingOrder;
        r.sharedMaterial=art.sharedMaterial;r.color=tint;r.flipX=art.flipX ^ mirrored;
        r.sprite=skin.clips[Death][0];
        var effect=obj.AddComponent<PatchnoteDeathArt>();
        effect.Initialize(r,skin.clips[Death]);
        art.enabled=false;
    }
}

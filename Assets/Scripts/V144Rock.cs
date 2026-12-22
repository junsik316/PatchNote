using System.Collections.Generic;
using UnityEngine;

// Room-owned straight projectile. No solid collider or enemy-body interactions.
[DefaultExecutionOrder(50)]
public sealed class V144Rock : MonoBehaviour
{
    static readonly List<V144Rock> live=new List<V144Rock>();
    static Sprite rockSprite;
    static Material visualMaterial;
    public static Material VisualMaterial
    {
        get
        {
            if(!visualMaterial)
            {
                var shader=Shader.Find("Sprites/Default");
                if(!shader) shader=Shader.Find("Universal Render Pipeline/2D/Sprite-Unlit-Default");
                if(shader) visualMaterial=new Material(shader);
            }
            return visualMaterial;
        }
    }
    V141Battle owner;
    Transform target;
    Vector2 axis;
    float radius,speed,remaining,damage;
    bool removed;
    public static void Spawn(V141Battle battle,Vector2 origin,Vector2 dir,float damage,Transform target)
    {
        V144Rock rock;
        if(battle.pressurePrefab)
            rock=Instantiate(battle.pressurePrefab,origin,Quaternion.identity,battle.transform);
        else
        {
            var instance=new GameObject("V14.4 Pressure rock");
            instance.transform.SetParent(battle.transform,true);
            instance.transform.position=origin;
            rock=instance.AddComponent<V144Rock>();
        }
        var obj=rock.gameObject;
        rock.owner=battle;rock.target=target;rock.axis=dir.normalized;
        rock.radius=Mathf.Max(.025f,battle.pressureDiameter*.5f);
        rock.speed=Mathf.Max(.1f,battle.pressureSpeed);
        rock.remaining=battle.PressureRange;
        rock.damage=damage;
        var renderer=obj.GetComponent<SpriteRenderer>();
        if(!renderer) renderer=obj.AddComponent<SpriteRenderer>();
        if(!renderer.sprite) renderer.sprite=RockSprite();
        if(VisualMaterial) renderer.sharedMaterial=VisualMaterial;
        renderer.sortingOrder=21;
        obj.transform.localScale=Vector3.one*(rock.radius*2f);
    }
    static Sprite RockSprite()
    {
        if(rockSprite) return rockSprite;
        var tex=new Texture2D(8,8,TextureFormat.RGBA32,false);
        tex.filterMode=FilterMode.Point;
        string[] rows={"..####..",".######.","########","########","########",".######.","..####..","...##..."};
        for(int y=0;y<8;y++) for(int x=0;x<8;x++)
            tex.SetPixel(x,y,rows[y][x]=='.'?Color.clear:
                (x<3 && y>3?new Color(.82f,.77f,.65f):new Color(.48f,.43f,.37f)));
        tex.Apply();
        rockSprite=Sprite.Create(tex,new Rect(0,0,8,8),new Vector2(.5f,.5f),8);
        return rockSprite;
    }
    void OnEnable()=>live.Add(this);
    void OnDisable()=>live.Remove(this);
    public static bool ClearPath(Vector2 start,Vector2 end)
    {
        foreach(var hit in Physics2D.LinecastAll(start,end))
            if(hit.collider && !hit.collider.isTrigger && hit.collider.CompareTag("Ground")) return false;
        return true;
    }
    void FixedUpdate()
    {
        if(removed) return;
        if(!owner || !target){Remove();return;}
        Vector2 start=transform.position;
        float step=Mathf.Min(remaining,speed*Time.fixedDeltaTime);
        float nearest=float.PositiveInfinity;
        IDamagable victim=null;
        foreach(var hit in Physics2D.CircleCastAll(start,radius,axis,step))
        {
            var c=hit.collider;
            if(!c || c.isTrigger || hit.distance>nearest) continue;
            bool ground=c.CompareTag("Ground");
            bool player=c.transform==target || c.transform.IsChildOf(target);
            if(!ground && !player) continue;
            if(hit.distance==nearest && !ground) continue;
            nearest=hit.distance;
            victim=ground?null:target.GetComponentInParent<IDamagable>();
        }
        if(nearest<float.PositiveInfinity)
        {
            Remove();
            if(victim) victim.TryTakeDamage(damage,start);
            return;
        }
        transform.position=start+axis*step;
        remaining-=step;
        if(remaining<=.0001f) Remove();
    }
    public void Remove()
    {
        if(removed) return;
        removed=true;
        live.Remove(this);
        gameObject.SetActive(false);
        Destroy(gameObject);
    }
    public static bool CircleBox(Vector2 p,float radius,Vector2 center,Vector2 size)
    {
        Vector2 d=p-center;
        Vector2 outside=new Vector2(Mathf.Max(0,Mathf.Abs(d.x)-size.x*.5f),Mathf.Max(0,Mathf.Abs(d.y)-size.y*.5f));
        return outside.sqrMagnitude<=radius*radius;
    }
    // Same box and terrain visibility as the normal melee strike. No early exit.
    public static int BreakBox(Vector2 origin,Vector2 center,Vector2 size,float angle=0f)
    {
        Quaternion inverse = Quaternion.Euler(0f,0f,-angle);
        int count=0;
        for(int i=live.Count-1;i>=0;i--)
        {
            var rock=live[i];
            if(!rock || rock.removed || !CircleBox(inverse * (rock.transform.position - (Vector3)center),rock.radius,Vector2.zero,size) ||
                !ClearPath(origin,rock.transform.position)) continue;
            rock.Remove();count++;
        }
        return count;
    }
    public static bool SegmentCircle(Vector2 start,Vector2 end,Vector2 center,float radius,out float distance)
    {
        Vector2 d=end-start,m=start-center;
        float len=d.magnitude; distance=0;
        if(m.sqrMagnitude<=radius*radius) return true;
        if(len<.00001f) return false;
        Vector2 axis=d/len;
        float b=Vector2.Dot(m,axis),c=m.sqrMagnitude-radius*radius,disc=b*b-c;
        if(disc<0) return false;
        distance=-b-Mathf.Sqrt(disc);
        return distance>=0 && distance<=len;
    }
    public static V144Rock FirstOnSegment(Vector2 start,Vector2 end,out Vector2 point,float dt=0f)
    {
        V144Rock best=null;float nearest=float.PositiveInfinity;point=end;
        foreach(var rock in live)
        {
            if(!rock || rock.removed) continue;
            Vector2 relativeEnd=end-rock.axis*Mathf.Min(rock.remaining,rock.speed*Mathf.Max(0f,dt));
            if(!SegmentCircle(start,relativeEnd,rock.transform.position,rock.radius,out float distance)) continue;
            float fraction=distance/Mathf.Max(.00001f,Vector2.Distance(start,relativeEnd));
            float actual=fraction*Vector2.Distance(start,end);
            if(actual<nearest){best=rock;nearest=actual;}
        }
        if(best) point=start+(end-start).normalized*nearest;
        return best;
    }
}

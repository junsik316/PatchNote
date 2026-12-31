using System.Collections.Generic;
using UnityEngine;

// A camera-relative 2D skybox. Supports the existing perspective player
// camera as well as orthographic editor play tests. No colliders or lights.
[DisallowMultipleComponent,RequireComponent(typeof(Camera))]
[DefaultExecutionOrder(1000)]
public sealed class PatchnoteSky : MonoBehaviour
{
    [Range(0,1)] public float cloudParallax=.12f;
    [Range(0,1)] public float islandParallax=.25f;
    Camera cam;
    SpriteRenderer sky,sea;
    Sprite cloudSprite,islandSprite;
    readonly List<SpriteRenderer> clouds=new List<SpriteRenderer>(), islands=new List<SpriteRenderer>();
    Vector3 origin;
    bool ready;
    CameraClearFlags oldFlags;
    Color oldColor;
    const float Depth=80f;

    public static void TryAttach(Camera camera)
    {
        if(camera && !camera.GetComponent<PatchnoteSky>() && camera.targetTexture==null)
            camera.gameObject.AddComponent<PatchnoteSky>();
    }

    void Awake()
    {
        cam=GetComponent<Camera>();
        origin=transform.position;
        var skySprite=PatchnoteArt.FullSprite(PatchnoteArt.Texture("Sky/sky"));
        cloudSprite=PatchnoteArt.FullSprite(PatchnoteArt.Texture("Sky/clouds"));
        islandSprite=PatchnoteArt.FullSprite(PatchnoteArt.Texture("Sky/far-grounds"));
        var seaSprite=PatchnoteArt.FullSprite(PatchnoteArt.Texture("Sky/sea"));
        if(!skySprite || !cloudSprite || !islandSprite || !seaSprite) return;
        // Layer zero is visible to the gameplay camera and not the existing
        // minimap (which renders only MapUI). Never modify culling masks.
        sky=Create("Sky",skySprite,-1000);
        sea=Create("Distant horizon",seaSprite,-998);
        BindPlayer();
        previousX=transform.position.x;
        ready=true;
        oldFlags=cam.clearFlags;oldColor=cam.backgroundColor;
        cam.clearFlags=CameraClearFlags.SolidColor;
        cam.backgroundColor=new Color(.63f,.95f,.93f,1f);
    }

    SpriteRenderer Create(string label,Sprite sprite,int order)
    {
        var obj=new GameObject("PatchNote "+label);
        obj.transform.SetParent(transform,false);
        var r=obj.AddComponent<SpriteRenderer>();
        r.sprite=sprite;r.sortingOrder=order;
        if(PatchnoteArt.Unlit) r.sharedMaterial=PatchnoteArt.Unlit;
        return r;
    }
    static void Size(SpriteRenderer r,float width,float height,float x,float y,float depth)
    {
        var b=r.sprite.bounds.size;
        r.transform.localScale=new Vector3(width/b.x,height/b.y,1);
        r.transform.localPosition=new Vector3(x,y,depth);
    }

    void RepeatLayer(List<SpriteRenderer> list,Sprite sprite,string label,int order,
        float viewWidth,float height,float y,float depth,float offset,bool mirror)
    {
        float width=height*sprite.rect.width/sprite.rect.height;
        float step=Mathf.Max(.01f,width);
        int need=Mathf.CeilToInt(viewWidth/step)+4;
        while(list.Count<need) list.Add(Create(label,sprite,order));
        int tile=Mathf.FloorToInt(offset/step);
        float remainder=offset-tile*step;
        for(int i=0;i<list.Count;i++)
        {
            var r=list[i];
            r.enabled=i<need;
            if(!r.enabled) continue;
            r.flipX=mirror && ((tile+i)&1)!=0;
            Size(r,width,height,-viewWidth*.5f-step+(i+.5f)*step-remainder,y,depth);
        }
    }

    [Header("Dash cloud motion")]
    [Range(.1f,6f)] public float cloudExponent=3f;
    [Range(0f,.6f)] public float maxCloudRatio=.34f;
    [Min(1f)] public float minRoomCrossSeconds=36f;
    [Min(1f)] public float minScreenCrossSeconds=10f;
    [Min(.01f)] public float cloudResponse=.18f;
    SwordAttack weapons;
    Rigidbody2D playerBody;
    MapTree.Node cloudRoom;
    float previousX, cloudTravel, flow;

    void BindPlayer()
    {
        weapons=GetComponentInParent<SwordAttack>();
        playerBody=weapons ? weapons.GetComponent<Rigidbody2D>() : null;
    }

    void AdvanceClouds(float skyHeight, float depth)
    {
        float dx=transform.position.x-previousX;
        previousX=transform.position.x;
        var map=GameManager.Instance != null ? GameManager.Instance.mapManager : null;
        var node=map ? map.currentNode : null;
        if(node!=cloudRoom)
        {
            cloudRoom=node;
            flow=0f;
            return;
        }
        if(!weapons) BindPlayer();
        float dt=Time.deltaTime;
        if(dt<=0f) return;

        // The sky uses a 24-unit reference height. Convert world speeds to that
        // space so perspective depth and camera zoom cannot amplify the limit.
        float plane=weapons ? Mathf.Abs(transform.InverseTransformPoint(weapons.transform.position).z) : depth;
        float visibleHeight=cam.orthographic ? skyHeight : skyHeight*Mathf.Max(.01f,plane)/depth;
        float units=24f/Mathf.Max(.01f,visibleHeight);
        bool dash=weapons && weapons.isActiveAndEnabled && weapons.SpearDashing && playerBody;
        if(!dash)
        {
            flow=playerBody ? playerBody.linearVelocity.x*cloudParallax : 0f;
            cloudTravel+=dx*cloudParallax;
            return;
        }

        float vx=playerBody.linearVelocity.x;
        float top=Mathf.Max(.01f,weapons.SpearTopSpeed);
        float t=Mathf.Clamp01(Mathf.Abs(vx)/top);
        float k=Mathf.Max(.1f,cloudExponent);
        float curve=(Mathf.Exp(k*t)-1f)/(Mathf.Exp(k)-1f);
        float limit=24f*cam.aspect/Mathf.Max(1f,minScreenCrossSeconds);
        int tiles=map ? map.CurrentRoomWidth : 0;
        if(tiles>0) limit=Mathf.Min(limit,tiles*units/Mathf.Max(1f,minRoomCrossSeconds));
        float peak=Mathf.Min(top*units*maxCloudRatio,limit);
        float baseRate=Mathf.Min(top*cloudParallax,peak*.45f);
        float target=Mathf.Sign(vx)*baseRate*t+(peak-baseRate)*curve;
        if(flow*vx<0f) flow=0f;
        flow=Mathf.Lerp(flow,target,1f-Mathf.Exp(-dt/Mathf.Max(.01f,cloudResponse)));
        cloudTravel+=Mathf.Clamp(flow,-limit,limit)*dt;
    }

    void OnDestroy()
    {
        if(ready && cam){cam.clearFlags=oldFlags;cam.backgroundColor=oldColor;}
        if(sky) Destroy(sky.gameObject);
        if(sea) Destroy(sea.gameObject);
        foreach(var r in clouds) if(r) Destroy(r.gameObject);
        foreach(var r in islands) if(r) Destroy(r.gameObject);
        if(sky && sky.sprite) Destroy(sky.sprite);
        if(sea && sea.sprite) Destroy(sea.sprite);
        if(cloudSprite) Destroy(cloudSprite);
        if(islandSprite) Destroy(islandSprite);
    }

    void LateUpdate()
    {
        if(!ready) return;
        float depth=Mathf.Clamp(Depth,cam.nearClipPlane+1,cam.farClipPlane-1);
        float height=cam.orthographic?cam.orthographicSize*2:
            2*depth*Mathf.Tan(cam.fieldOfView*Mathf.Deg2Rad*.5f);
        if(height<=0 || cam.aspect<=0) return;
        float width=height*cam.aspect;
        AdvanceClouds(height,depth);
        Vector3 travel=transform.position-origin;
        // Small, bounded vertical drift prevents high rooms losing the sky.
        float drift=Mathf.Clamp(travel.y*.003f,-.10f,.10f)*height;
        float perspectiveScale=height/24f;
        Size(sky,width*1.02f,height*1.02f,0,0,depth);
        RepeatLayer(clouds,cloudSprite,"Cloud bank",-999,width,height*.76f,
            -height*.12f-drift,depth,cloudTravel*perspectiveScale,false);
        Size(sea,width*1.02f,height*.31f,0,-height*.355f,depth);
        RepeatLayer(islands,islandSprite,"Distant islands",-997,width,height*.28f,
            -height*.36f-drift*.25f,depth,
            travel.x*perspectiveScale*islandParallax,true);
    }
}

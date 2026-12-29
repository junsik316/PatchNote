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
        PrepareWisps();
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

    [Header("Near cloud motion")]
    [Range(0f,4f)] public float nearCloudSpeed = 2f;
    [Range(0f,1f)] public float nearCloudOpacity = .36f;
    [Range(0f,.4f)] public float cloudInertia = .085f;
    [Min(1f)] public float cloudRushSpeed = 9f;
    const int WispCount = 16;
    readonly SpriteRenderer[] wisps = new SpriteRenderer[WispCount];
    readonly Vector2[] positions = new Vector2[WispCount];
    Playercontroller actor;
    Sprite wispSprite;
    Texture2D wispTexture;
    Vector3 previousActor;
    Vector2 driftVelocity;
    float rushBlend;

    // A separate pixel silhouette keeps the distant skyline intact.
    void PrepareWisps()
    {
        actor = GetComponentInParent<Playercontroller>();
        previousActor = actor ? actor.transform.position : transform.position;
        const int w = 64, h = 12;
        wispTexture = new Texture2D(w,h,TextureFormat.RGBA32,false)
            {filterMode=FilterMode.Point,wrapMode=TextureWrapMode.Clamp};
        var pixels = new Color32[w*h];
        for(int x=0;x<w;x++)
        {
            float a=(x-24)/11f, b=(x-36)/9f, c=(x-46)/7f;
            int top=Mathf.RoundToInt(Mathf.Max(2f,Mathf.Max(10-9*a*a,Mathf.Max(8-7*b*b,5-4*c*c))));
            int bottom=x<9 || x>56 ? 2 : (x<17 || x>49 ? 1 : 0);
            for(int y=bottom;y<=top;y++)
                pixels[x+w*y]=y<=1 ? new Color32(183,226,248,132) :
                    new Color32(250,255,255,(byte)(top<=2 ? 118 : 235));
        }
        wispTexture.SetPixels32(pixels);
        wispTexture.Apply(false,true);
        wispSprite=Sprite.Create(wispTexture,new Rect(0,0,w,h),new Vector2(.5f,.5f),32,0,SpriteMeshType.FullRect);
        for(int i=0;i<WispCount;i++)
        {
            wisps[i]=Create("Near cloud",wispSprite,-996);
            wisps[i].flipX=(i&1)==1;
            positions[i]=new Vector2(Mathf.Repeat(.17f+i*.618034f,1f),Mathf.Repeat(.31f+i*.381f+i*i*.037f,1f));
        }
    }

    void MoveWisps(float width,float height,float depth)
    {
        Vector3 current=actor ? actor.transform.position : transform.position;
        Vector2 delta=current-previousActor;
        previousActor=current;
        float dt=Time.deltaTime;
        // Project movement at the player's plane, even with a perspective camera.
        float distance=actor ? Mathf.Abs(cam.transform.InverseTransformPoint(current).z) :
            Mathf.Abs(transform.position.z);
        float view=cam.orthographic ? height : height*Mathf.Max(1f,distance)/depth;
        if(dt>0f)
        {
            if(delta.sqrMagnitude>view*view*.25f) { delta=Vector2.zero; driftVelocity=Vector2.zero; }
            float blend=cloudInertia<=0f ? 1f : 1f-Mathf.Exp(-dt/cloudInertia);
            driftVelocity=Vector2.Lerp(driftVelocity,delta/dt,blend);
            rushBlend=Mathf.Lerp(rushBlend,Mathf.Clamp01(driftVelocity.magnitude/cloudRushSpeed),blend);
        }
        float air=actor && !actor.isOnGround ? 1f : .55f;
        float rangeX=width+height*.44f, rangeY=height*1.16f;
        Vector2 shift=-driftVelocity*(nearCloudSpeed*dt*height/Mathf.Max(.01f,view));
        for(int i=0;i<WispCount;i++)
        {
            var r=wisps[i];
            Vector2 p=positions[i];
            p.x=Mathf.Repeat(p.x+shift.x/rangeX,1f);
            p.y=Mathf.Repeat(p.y+shift.y/rangeY,1f);
            positions[i]=p;
            float x=(p.x-.5f)*rangeX, y=(p.y-.5f)*rangeY;
            float amount=i<4 ? .52f+.48f*rushBlend :
                Mathf.SmoothStep(0f,1f,(rushBlend*air-(i-4)*.062f)/.3f);
            float clear=Mathf.SmoothStep(.12f,1f,(new Vector2(x,y).magnitude/height-.12f)*4f);
            float opacity=nearCloudOpacity*amount*clear;
            r.enabled=opacity>.005f;
            if(!r.enabled) continue;
            r.color=new Color(1,1,1,opacity);
            float size=height*(.14f+.035f*((i*7)%5));
            Size(r,size*(1+.48f*rushBlend),size*.19f,x,y,depth);
        }
    }

    void OnDestroy()
    {
        if(ready && cam){cam.clearFlags=oldFlags;cam.backgroundColor=oldColor;}
        foreach(var r in wisps) if(r) Destroy(r.gameObject);
        if(wispSprite) Destroy(wispSprite);
        if(wispTexture) Destroy(wispTexture);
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
        MoveWisps(width,height,depth);
        Vector3 travel=transform.position-origin;
        // Small, bounded vertical drift prevents high rooms losing the sky.
        float drift=Mathf.Clamp(travel.y*.003f,-.10f,.10f)*height;
        float perspectiveScale=height/24f;
        Size(sky,width*1.02f,height*1.02f,0,0,depth);
        RepeatLayer(clouds,cloudSprite,"Cloud bank",-999,width,height*.76f,
            -height*.12f-drift,depth,travel.x*perspectiveScale*cloudParallax,false);
        Size(sea,width*1.02f,height*.31f,0,-height*.355f,depth);
        RepeatLayer(islands,islandSprite,"Distant islands",-997,width,height*.28f,
            -height*.36f-drift*.25f,depth,
            travel.x*perspectiveScale*islandParallax,true);
    }
}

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
        weapons=GetComponentInParent<SwordAttack>();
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

    [Range(0f,4f)] public float dashCloudParallax=2f;
    SwordAttack weapons;
    float previousX, cloudTravel;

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
        // Integrate deltas so changing speed never moves the entire accumulated offset.
        float dx=transform.position.x-previousX;
        previousX=transform.position.x;
        if(!weapons) weapons=GetComponentInParent<SwordAttack>();
        bool rushing=weapons && weapons.isActiveAndEnabled && weapons.SpearDashing;
        cloudTravel+=dx*(rushing ? dashCloudParallax : cloudParallax);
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

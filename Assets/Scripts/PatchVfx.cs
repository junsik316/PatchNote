using System;
using System.Collections.Generic;
using UnityEngine;

// Presentation only. Coordinates in Clips.json use the source sheet's top-left origin.
public sealed class PatchVfx : MonoBehaviour
{
    [Serializable] class Catalog { public Clip[] clips; public Binding[] bindings; }
    [Serializable] class Binding { public string effect,clip; }
    [Serializable] class Frame { public int x,y,ms; }
    [Serializable] class Clip
    {
        public string key,sheet,source,tier;
        public int w,h,px,py;
        public float width;
        public Frame[] frames;
        [NonSerialized] public Sprite[] sprites;
        [NonSerialized] public int duration;
    }
    const string Root="PatchNoteArt/VFX/";
    static Dictionary<string,Clip> clips;
    Clip clip;
    SpriteRenderer view;
    Transform follow;
    Vector3 offset;
    float elapsed,period,lastTick;
    bool unscaled;
    public float PlaybackRate { get; set; } = 1f;
    bool looping,attached;

    static Clip Get(string id)
    {
        if(clips==null)
        {
            clips=new Dictionary<string,Clip>();
            var json=Resources.Load<TextAsset>(Root+"Clips");
            if(json)
            {
                var catalog=JsonUtility.FromJson<Catalog>(json.text);
                var byName=new Dictionary<string,Clip>();
                foreach(var item in catalog.clips) byName[item.key]=item;
                foreach(var binding in catalog.bindings)
                    if(byName.TryGetValue(binding.clip,out var value)) clips[binding.effect]=value;
            }
        }
        if(!clips.TryGetValue(id,out var c) || c.width<=0 || c.frames==null || c.frames.Length==0) return null;
        if(c.sprites!=null && c.sprites[0]) return c;
        var tex=Resources.Load<Texture2D>(Root+c.sheet);
        if(!tex) return null;
        c.duration=0;
        c.sprites=new Sprite[c.frames.Length];
        for(int i=0;i<c.frames.Length;i++)
        {
            var f=c.frames[i];
            c.duration+=Mathf.Max(1,f.ms);
            var rect=new Rect(f.x,tex.height-f.y-c.h,c.w,c.h);
            c.sprites[i]=Sprite.Create(tex,rect,new Vector2((float)c.px/c.w,1f-(float)c.py/c.h),
                c.w/c.width,0,SpriteMeshType.FullRect);
        }
        return c;
    }

    public static PatchVfx Play(string key,Vector3 position,Transform anchor=null,float angle=0f,
        bool loop=false,float seconds=0f,int order=12, float scale = 1.3f, Transform target = null, bool unscaledTime = false)
    {
        var c=Get(key);
        if(c==null) return null;
        var go=new GameObject("FX "+key);
        var fx=go.AddComponent<PatchVfx>();
        fx.clip=c;
        fx.view=go.AddComponent<SpriteRenderer>();
        fx.view.sortingOrder=order;
        fx.view.sprite=c.sprites[0];
        fx.unscaled=unscaledTime;
        fx.lastTick = unscaledTime ? Time.unscaledTime : Time.time;
        fx.period=seconds>0?seconds:c.duration*.001f;
        fx.looping=loop;
        fx.follow=anchor;
        fx.attached=anchor!=null;
        if(anchor) fx.offset=position-anchor.position;
        go.transform.SetPositionAndRotation(position,Quaternion.Euler(0,0,angle));
        // 기본 크기 배율
        float finalScale = scale;

        // 대상 오브젝트에 맞춰 크기 자동 조절
        if (target != null)
        {
            float targetSize = 0f;

            // 콜라이더 크기 우선 사용
            if (target.TryGetComponent<Collider2D>(out var col))
            {
                targetSize = Mathf.Max(
                    col.bounds.size.x,
                    col.bounds.size.y
                );
            }

            // 콜라이더가 없으면 스프라이트 크기 사용
            if (targetSize <= 0f &&
                target.TryGetComponent<SpriteRenderer>(out var sr))
            {
                targetSize = Mathf.Max(
                    sr.bounds.size.x,
                    sr.bounds.size.y
                );
            }

            // 기존 이펙트 크기를 대상 크기에 맞춰 보정
            if (targetSize > 0f && c.width > 0f)
            {
                finalScale *= targetSize / c.width;
            }
        }

        // 원본 비율을 유지하며 크기 적용
        go.transform.localScale = new Vector3(
            finalScale,
            finalScale,
            1f
        );
        return fx;
    }

    public void Stop()
    {
        gameObject.SetActive(false);
        Destroy(gameObject);
    }

    void LateUpdate()
    {
        if(attached)
        {
            if(!follow || !follow.gameObject.activeInHierarchy){Stop();return;}
            transform.position=follow.position+offset;
        }
        float now = unscaled ? Time.unscaledTime : Time.time;
        if(Time.timeScale > 0f) elapsed += Mathf.Max(0f, now - lastTick) * PlaybackRate;
        lastTick = now;
        if(!looping && elapsed>=period){Stop();return;}
        float ms=Mathf.Repeat(elapsed,period)/period*clip.duration;
        for(int i=0;i<clip.frames.Length;i++)
        {
            ms-=Mathf.Max(1,clip.frames[i].ms);
            if(ms<0){view.sprite=clip.sprites[i];break;}
        }
    }
}

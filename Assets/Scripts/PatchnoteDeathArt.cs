using UnityEngine;
using System.Collections.Generic;

// Short, presentation-only death clip. No collider, health or enemy count.
public sealed class PatchnoteDeathArt : MonoBehaviour
{
    static readonly HashSet<PatchnoteDeathArt> active=new HashSet<PatchnoteDeathArt>();
    public static void ClearAll()
    {
        foreach(var effect in new List<PatchnoteDeathArt>(active))
            if(effect){effect.gameObject.SetActive(false);Destroy(effect.gameObject);}
        active.Clear();
    }
    void OnEnable()=>active.Add(this);
    void OnDisable()=>active.Remove(this);
    SpriteRenderer art;
    Sprite[] frames;
    float at;
    public void Initialize(SpriteRenderer renderer,Sprite[] clip)
    {
        art=renderer;frames=clip;at=Time.time;
    }
    void Update()
    {
        if(!art || frames==null){Destroy(gameObject);return;}
        int frame=Mathf.FloorToInt((Time.time-at)*13f);
        if(frame>=frames.Length){Destroy(gameObject);return;}
        art.sprite=frames[Mathf.Max(0,frame)];
    }
}

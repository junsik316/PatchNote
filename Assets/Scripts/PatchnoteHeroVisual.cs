using UnityEngine;

// Weapon-free, right-facing 24x32 frames. No animation events drive gameplay.
[DisallowMultipleComponent]
public sealed class PatchnoteHeroVisual : MonoBehaviour
{
    private readonly Sprite[] frames = new Sprite[8];
    private SpriteRenderer view;
    private Sprite original;
    private Playercontroller motor;
    private Rigidbody2D body;
    private SwordAttack weapons;
    private bool wasBraking, flipBeforeBrake;
    private float stride;
    private bool originalFlip;

    private void Awake()
    {
        motor = GetComponent<Playercontroller>();
        weapons = GetComponent<SwordAttack>();
        body = GetComponent<Rigidbody2D>();
        var sheet = Resources.Load<Texture2D>("PatchNoteArt/Player/Hero");
        if (!motor || !body || !sheet || sheet.width != 192 || sheet.height != 32) return;
        view = GetComponent<SpriteRenderer>();
        if (!view) return;
        original = view.sprite;
        originalFlip = view.flipX;
        for (int i = 0; i < frames.Length; ++i)
            frames[i] = Sprite.Create(sheet, new Rect(i * 24, 0, 24, 32),
                Vector2.one * .5f, 32f, 0, SpriteMeshType.FullRect);
        view.sprite = frames[0];
    }

    private void LateUpdate()
    {
        if (!view || !body || !motor || Time.timeScale <= 0f) return;
        Vector2 velocity = body.linearVelocity;
        float speed = Mathf.Abs(velocity.x);
        if (weapons && weapons.Braking)
        {
            if (!wasBraking) flipBeforeBrake = view.flipX;
            wasBraking = true;
            view.flipX = weapons.BrakeFacing < 0f;
        }
        else
        {
            if (wasBraking) view.flipX = flipBeforeBrake;
            wasBraking = false;
            if (speed > .08f && !motor.HitLocked) view.flipX = velocity.x < 0f;
        }
        int index;
        if (!motor.isOnGround)
            index = velocity.y > 0f ? 6 : 7;
        else if (speed > .08f && !motor.HitLocked)
        {
            stride = Mathf.Repeat(stride + Time.deltaTime * Mathf.Clamp(speed * 1.7f, 6f, 16f), 4f);
            index = 2 + (int)stride;
        }
        else
        {
            stride = 0f;
            index = Mathf.Repeat(Time.time, 3.4f) > 3.27f ? 1 : 0;
        }
        view.sprite = frames[index];
    }

    private void OnDisable()
    {
        if (view) { view.sprite = original; view.flipX = originalFlip; }
    }

    private void OnDestroy()
    {
        foreach (var frame in frames) if (frame) Destroy(frame);
    }
}

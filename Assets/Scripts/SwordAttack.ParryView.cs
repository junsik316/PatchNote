using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.RenderGraphModule.Util;

public sealed partial class SwordAttack
{
    [Header("Parry presentation")]
    [SerializeField, Range(1f, 1.15f)] float parryZoom = 1.08f;
    [SerializeField, Range(0f, .008f)] float parryShake = .004f;
    [SerializeField, Range(0f, .06f)] float parryBlur = .025f;
    [SerializeField, Range(0f, .5f)] float parryLines = .28f;

    Camera parryCamera;
    Material parryMaterial;
    ParryPass parryPass;
    Vector3 contactWorld, pivotWorld;
    Vector2 kickDirection;
    float startZoom, startFocus;
    bool listening;

    float Envelope(float age, float start, float rise) =>
        Mathf.SmoothStep(start, 1f, age / rise) *
        (1f - Mathf.SmoothStep(0f, 1f, (age - DecisionEnd) / (ParryEnd - DecisionEnd)));

    private bool clashPending;
    private Transform clashTarget;

    public void PlayParryFeedback(Vector3 origin, Vector3 contact, Transform target = null)
    {
        if (!isActiveAndEnabled || Time.timeScale <= 0f) return;
        float age = Time.unscaledTime - parryStart;
        startZoom = parryFeedback ? Envelope(age, startZoom, .15f) : 0f;
        startFocus = parryFeedback ? Envelope(age, startFocus, .05f) : 0f;
        clashTarget = target;
        pendingCounter = null;
        leadFrame = Time.frameCount;
        leadAge = 0f;
        clashPending = true;
        contactWorld = contact;
        pivotWorld = Vector3.Lerp(origin, contact, .5f);
        kickDirection = ((Vector2)(contact - origin)).normalized;
        parryStart = Time.unscaledTime;
        ParrySequence++;
        parryRecoveryCleared = false;
        parryFeedback = true;
        SyncCombatClock();
        if (!parryFeedback) return;

        EnsureCombatView();
    }

    [Header("Execution impact")]
    [SerializeField, Range(0f, .09f)] float executionStop = .05f;
    [SerializeField, Range(0f, .025f)] float executionShake = .011f;
    private float impactAt, impactUntil, stopUntil, impactStrength;
    private Vector2 impactPoint, impactAxis;

    [SerializeField, Range(1f, 1.25f)] private float executionZoom = 1.12f;
    private float zoomStart, zoomUntil;
    private float spearRelease;
    private float FlurryFocus => flurryLife
        ? Mathf.SmoothStep(.14f, 1f, (Time.time - flurryStarted) / FlurryTimes[FlurryHits - 1])
        : Mathf.Clamp01((spearRelease - Time.unscaledTime) / .18f);
    private Vector2 zoomPivot;
    private bool ZoomActive => Time.unscaledTime < zoomUntil;

    private void BeginExecutionZoom(Vector2 origin, Vector2 center)
    {
        spearRelease = 0f;
        zoomStart = Time.unscaledTime;
        zoomUntil = float.PositiveInfinity;
        zoomPivot = Vector2.Lerp(origin, center, .62f);
        EnsureCombatView();
    }

    private void BeginExecutionFocus(Weapon weapon, Vector2 center, Vector2 aim)
    {
        if (weapon == Weapon.Spear) spearRelease = Time.unscaledTime + .18f;
        zoomUntil = Time.unscaledTime + (weapon == Weapon.Spear ? .18f : .24f);
        impactPoint = center;
        impactAt = Time.unscaledTime;
        impactUntil = impactAt + .16f;
        stopUntil = impactAt + executionStop;
        impactStrength = weapon == Weapon.Hammer ? 1.35f : 1f;
        impactAxis = weapon == Weapon.Hammer ? Vector2.up :
            weapon == Weapon.Bow ? -aim : weapon == Weapon.Spear ? Vector2.right * direction :
            new Vector2(facing, .6f).normalized;
        SyncCombatClock();
        EnsureCombatView();
    }

    private void PulseFlurry(Vector2 center, float sign)
    {
        impactPoint = center;
        impactAt = Time.unscaledTime;
        impactUntil = impactAt + .055f;
        impactStrength = .09f + .42f * FlurryFocus;
        impactAxis = Vector2.right * sign;
        EnsureCombatView();
    }

    private void EnsureCombatView()
    {
        parryCamera = GetComponentInChildren<Camera>();
        if (!parryCamera || !parryCamera.isActiveAndEnabled) parryCamera = Camera.main;
        if (!parryMaterial)
        {
            var shader = Resources.Load<Shader>("PatchNoteArt/VFX/ParryFocus");
            if (!shader || !shader.isSupported) return;
            parryMaterial = CoreUtils.CreateEngineMaterial(shader);
            parryPass = new ParryPass(parryMaterial);
        }
        if (!listening)
        {
            RenderPipelineManager.beginCameraRendering += RenderParry;
            listening = true;
        }
    }

    void EndParryView()
    {
        if (listening) RenderPipelineManager.beginCameraRendering -= RenderParry;
        listening = false;
    }

    void DisposeParryView()
    {
        EndParryView();
        CoreUtils.Destroy(parryMaterial);
    }

    // Output viewport UV -> original world-camera UV. The same mapping drives cursor aim.
    Vector4 ViewMap(Camera cam, float age)
    {
        float inv = !parryFeedback ? 1f : 1f / Mathf.Lerp(1f, parryZoom, Envelope(age, startZoom, .15f));
        Vector2 pivot = cam.WorldToViewportPoint(pivotWorld);
        pivot.x = Mathf.Clamp(pivot.x, .2f, .8f);
        pivot.y = Mathf.Clamp(pivot.y, .2f, .8f);
        float shakeAge = Mathf.Max(0f, age - ContactLead);
        float fade = 1f - Mathf.SmoothStep(0f, 1f, shakeAge / .12f);
        Vector2 wave = kickDirection * Mathf.Sin(shakeAge * 155f) +
            Vector2.Perpendicular(kickDirection) * (.32f * Mathf.Sin(shakeAge * 214f));
        Vector2 offset = pivot * (1f - inv) + Vector2.Scale(Vector2.ClampMagnitude(wave, 1f),
            new Vector2(1f / cam.aspect, 1f)) * (parryShake * fade);
        if (!parryFeedback) offset = Vector2.zero;
        if (ZoomActive)
        {
            float blend = Mathf.SmoothStep(0f, 1f, (Time.unscaledTime - zoomStart) / .08f)
                * Mathf.SmoothStep(0f, 1f, (zoomUntil - Time.unscaledTime) / .18f);
            Vector2 point = cam.WorldToViewportPoint(zoomPivot);
            point.x = Mathf.Clamp(point.x, .15f, .85f);
            point.y = Mathf.Clamp(point.y, .15f, .85f);
            float next = Mathf.Min(inv, 1f / Mathf.Lerp(1f, Mathf.Lerp(executionZoom, 1.25f, FlurryFocus), blend));
            offset += point * (inv - next);
            inv = next;
        }
        if (Time.unscaledTime < impactUntil)
        {
            float elapsed = Time.unscaledTime - impactAt;
            float decay = 1f - Mathf.Clamp01(elapsed / (impactUntil - impactAt));
            offset += Vector2.Scale(impactAxis, new Vector2(1f / cam.aspect, 1f)) *
                (executionShake * impactStrength * Mathf.Cos(elapsed * 135f) * decay * decay);
        }
        return new Vector4(inv, offset.x, offset.y, cam.aspect);
    }

    Vector2 ParryAimPixel(Camera cam, Vector2 pixel)
    {
        if (!listening || cam != parryCamera || !parryPass.rendered) return pixel;
        Vector4 map = ViewMap(cam, Time.unscaledTime - parryStart);
        Rect rect = cam.pixelRect;
        return rect.position + (pixel - rect.position) * map.x +
            Vector2.Scale(rect.size, new Vector2(map.y, map.z));
    }

    void RenderParry(ScriptableRenderContext context, Camera cam)
    {
        if (cam != parryCamera || (!airAim && !parryFeedback && !ZoomActive && Time.unscaledTime >= impactUntil) || !parryMaterial || Time.timeScale <= 0f) return;
        var renderer = cam.GetUniversalAdditionalCameraData().scriptableRenderer;
        if (renderer == null) return;
        float age = Time.unscaledTime - parryStart;
        float focus = parryFeedback ? Envelope(age, startFocus, .05f) * Mathf.Clamp01((age - ContactLead) / .03f) : 0f;
        float pulse = Time.unscaledTime < impactUntil && impactStrength >= 1f
            ? 1f - Mathf.SmoothStep(0f, 1f, (Time.unscaledTime - impactAt) / .16f) : 0f;
        parryMaterial.SetFloat("_ExecutionPulse", pulse);
        parryMaterial.SetFloat("_FlurryFocus", flurryLife ? FlurryFocus : 0f);
        var map = ViewMap(cam, age);
        Vector2 hit = cam.WorldToViewportPoint(pulse > 0f || flurryLife ? (Vector3)impactPoint : contactWorld);
        hit = (hit - new Vector2(map.y, map.z)) / map.x;
        parryMaterial.SetVector("_ViewMap", map);
        parryMaterial.SetVector("_Focus", new Vector4(hit.x, hit.y, parryBlur * focus, parryLines * focus));
        parryMaterial.SetVector("_SpearStop", airAim ? new Vector4(0f,.36f,0f,0f) : Vector4.zero);
        if (airAim) parryMaterial.SetVector("_Focus",new Vector4(.5f,.5f,airAimBlur,0f));
        renderer.EnqueuePass(parryPass);
    }

    sealed class ParryPass : ScriptableRenderPass
    {
        readonly Material material;
        public bool rendered;
        public ParryPass(Material mat)
        {
            material = mat;
            renderPassEvent = RenderPassEvent.BeforeRenderingPostProcessing;
            requiresIntermediateTexture = true;
            ConfigureInput(ScriptableRenderPassInput.Color);
        }

        public override void RecordRenderGraph(RenderGraph graph, ContextContainer frameData)
        {
            var resources = frameData.Get<UniversalResourceData>();
            rendered = false;
            if (resources.isActiveTargetBackBuffer || !material) return;
            var src = resources.activeColorTexture;
            var desc = graph.GetTextureDesc(src);
            desc.name = "Parry focus";
            desc.clearBuffer = false;
            desc.msaaSamples = MSAASamples.None;
            desc.bindTextureMS = false;
            var dst = graph.CreateTexture(desc);
            graph.AddBlitPass(new RenderGraphUtils.BlitMaterialParameters(src, dst, material, 0), "Parry focus");
            resources.cameraColor = dst;
            rendered = true;
        }
    }
}

Shader "Hidden/PatchNote/ParryFocus"
{
    Properties
    {
        [HideInInspector] _FlurryFocus ("Spear buildup", Float) = 0
        [HideInInspector] _ExecutionPulse ("Execution emphasis", Float) = 0
        [HideInInspector] _LeapPulse ("Leap edge pulse", Float) = 0
    }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" }
        Pass
        {
            ZTest Always ZWrite Off Cull Off
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma target 3.5
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.core/Runtime/Utilities/Blit.hlsl"

            float _LeapPulse, _ExecutionPulse, _FlurryFocus;
            float4 _ViewMap; // inverse zoom, source offset xy, aspect
            float4 _Focus;   // projected contact xy, blur, streak opacity

            half4 Frag(Varyings input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                float2 uv = input.texcoord;
                float2 source = uv * _ViewMap.x + _ViewMap.yz;
                float2 radial = uv - _Focus.xy;
                float2 edgeXY = abs(uv * 2.0 - 1.0);
                float edge = max(edgeXY.x, edgeXY.y);
                float2 direction = radial * float2(_ViewMap.w, 1.0);
                float outside = smoothstep(.2, .5, length(direction));
                float amount = smoothstep(_Focus.w == 0 ? .60 : .4, 1.0, edge) * outside;
                // Restrict the extra radial smear to the left and right margins.
                float rush = _LeapPulse * smoothstep(.55, 1.0, edgeXY.x);
                float2 delta = radial * ((_Focus.z * amount + rush * .14) * .25);
                half4 color = SAMPLE_TEXTURE2D_X(_BlitTexture, sampler_LinearClamp, source);
                [unroll] for (int i = 1; i <= 4; i++)
                    color += SAMPLE_TEXTURE2D_X(_BlitTexture, sampler_LinearClamp, source - i * delta);
                color *= .2;
                // Lift dark scenery toward cool white without clipping HDR highlights.
                half3 glow = max(half3(.74, .92, 1.0) - color.rgb, 0.0);
                color.rgb += glow * (.54 * rush);

                // One tapered streak per sector. No animated noise or full-screen flash.
                float angle = atan2(direction.y, direction.x + 1e-6);
                float sector = (angle / 6.2831853 + .5) * 28.0;
                float seed = frac(sin(floor(sector) * 43.71 + .31) * 1547.42);
                float start = lerp(.56, .89, seed);
                float taper = smoothstep(start, 1.04, edge);
                float dist = abs(frac(sector) - lerp(.2, .8, frac(seed * 7.1)));
                float width = lerp(.015, .075, frac(seed * 17.3)) * taper;
                float streak = (1.0 - smoothstep(width, width + .009, dist)) * taper;
                color.rgb = lerp(color.rgb, half3(.96,.97,1), streak * _Focus.w * outside);
                float radius = length(direction);
                float halo = 1.0 - smoothstep(.015, .19, radius);
                color.rgb *= 1.0 - .25 * _ExecutionPulse * smoothstep(.065, .29, radius);
                color.rgb += half3(1.0, .76, .42) * (.48 * halo * _ExecutionPulse);
                color.rgb *= 1.0 - .45 * _FlurryFocus * smoothstep(.08, .35, radius);
                color.rgb += half3(.38, .19, .06) * halo * _FlurryFocus;
                return color;
            }
            ENDHLSL
        }
    }
}

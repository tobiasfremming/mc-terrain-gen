// Woven cloth in the sun, seen from both sides: light that falls on the other side shines through. Drawn by ClothWorld.cs, which gives each its dye in a property block.
// Threads, slubs, stripes, seams and fading are worked out from where a spot is on the cloth, so nothing repeats. Near by the sun falls on the two ways of the threads as on thin cylinders (ClothThreads.hlsl): linen, wool and silk each have their own shine. Far off, where a cloth is no longer simulated (_ClothStill), it flutters a little in the scene's wind
Shader "MarchingCubes/Cloth"
{
    Properties
    {
        _Dye ("Dye, linear; a: how faded", Vector) = (0.56, 0.49, 0.37, 0.4)
        _Stripe ("Stripes, linear; a: its own number 0..1", Vector) = (0.31, 0.095, 0.05, 0.3)
        _Bands ("0 plain, 1 bands along the hem, 2 broad stripes, 3 thin ones; m from one to the next; how wide; 0 linen, 1 wool, 2 silk", Vector) = (2, 0.4, 0.3, 0)
        _Through ("Light that comes through, 1: as the kind of cloth has it", Range(0, 2)) = 1
        _ThreadsFar ("m to where the threads have their own shine, fading out over the last third", Float) = 60
        _Weave ("How deep the threads look", Range(0, 2)) = 1
        _ClothStill ("1: not simulated", Range(0, 1)) = 1
    }
    SubShader
    {
        Tags { "RenderType" = "Opaque" "Queue" = "Geometry" "RenderPipeline" = "UniversalPipeline" }
        Cull Off
        HLSLINCLUDE
        #pragma target 4.5
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
        #include "../DepthNormalsOut.hlsl"
        #include "../Sky/SkyWet.hlsl"
        #include "../Compute/WindCommon.hlsl"
        CBUFFER_START(UnityPerMaterial)
            float4 _Dye, _Stripe, _Bands; float _Through, _ThreadsFar, _Weave, _ClothStill;
        CBUFFER_END
        struct Attributes { float4 positionOS : POSITION; float3 normalOS : NORMAL; float4 cloth : TEXCOORD0; };      // cloth: x, y m on the cloth laid flat, z m to its edge, w 0 held .. 1 flaps
        struct Varyings { float4 positionCS : SV_POSITION; float3 positionWS : TEXCOORD0; float3 normalWS : TEXCOORD1; float4 cloth : TEXCOORD2; };
        // The same in every pass, to the bit. The clock wraps after 256 s, so its waves go a whole number of times in that
        float3 Place(Attributes v)
        {
            precise float3 p = TransformObjectToWorld(v.positionOS.xyz); precise float3 n = TransformObjectToWorldNormal(v.normalOS); precise float4 wind = WindSample(p);
            precise float speed = min(length(wind.xz), 14.0), own = 6.2832 * _Stripe.a, clock = 6.2831853 * _WindSwayTime.x;
            precise float wave = sin(clock * 1.25 - 3.4 * v.cloth.x - 2.1 * v.cloth.y + own) + 0.5 * sin(clock * 2.6875 + 5.3 * v.cloth.x - 6.1 * v.cloth.y + 2.0 * own);
            precise float push = _ClothStill * v.cloth.w * (0.005 * speed * wave + 0.012 * dot(wind.xyz, n)); p += n * push; return p;
        }
        Varyings Vert(Attributes v)
        {
            Varyings o; precise float3 p = Place(v); precise float4 cs = TransformWorldToHClip(p); o.positionWS = p; o.positionCS = cs; o.normalWS = TransformObjectToWorldNormal(v.normalOS); o.cloth = v.cloth; return o;
        }
        ENDHLSL

        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode" = "UniversalForward" }
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile_fragment _ _SHADOWS_SOFT
            #pragma multi_compile_fragment _ _SCREEN_SPACE_OCCLUSION
            #include "../Sky/SkyShadow.hlsl"
            #include "ClothCommon.hlsl"
            #include "ClothThreads.hlsl"

            // a stripe from a to b, its edges as soft as a pixel
            float Stripe(float x, float a, float b, float soft) { return smoothstep(a - soft, a + soft, x) * smoothstep(b + soft, b - soft, x); }

            half4 Frag(Varyings i, bool front : SV_IsFrontFace) : SV_Target
            {
                float3 p = i.positionWS, N = normalize(i.normalWS); if (!front) N = -N; float2 q = i.cloth.xy; float hem = i.cloth.z, own = _Stripe.a * 100.0; float3 eye = _WorldSpaceCameraPos - p; float away = length(eye); eye /= away;
                int kind = 6 * (int)clamp(_Bands.w + 0.5, 0.0, 2.0); float4 has = kClothFibres[kind + 2], spun = kClothFibres[kind + 4];
                float2 dx = ddx(q), dy = ddy(q); float3 px = ddx(p), py = ddy(p); float pixel = max(length(dx), length(dy)) + 1e-6;      // m of cloth
                // hand-spun threads, some 250 to the metre for wool, 400 for linen, each a little thicker or thinner along its way; over and under by turns
                float threads = spun.x; float2 t = q * threads, cell = floor(t), f = t - cell - 0.5; float near = saturate(1.4 - 3.0 * pixel * threads), over = frac(0.5 * (cell.x + cell.y)) > 0.25 ? 1.0 : 0.0, high = 0.0, gap = 0.0, slub = 0.5;
                [branch] if (near > 0.0) { float2 round = 1.0 - 4.0 * f * f; high = lerp(round.y * (0.6 + 0.4 * cos(3.14159 * f.x)), round.x * (0.6 + 0.4 * cos(3.14159 * f.y)), over); gap = saturate(1.0 - 3.0 * max(round.x, round.y)); }
                float fine = saturate(1.5 - 0.6 * pixel * threads); [branch] if (fine > 0.0) slub = lerp(0.5, lerp(ClothNoise2(float2(cell.x, q.y * 9.0) + own), ClothNoise2(float2(q.x * 9.0, cell.y) + own + 7.0), over), fine);
                // threads from another spindle, another bath: bands a finger or a hand wide, across and along
                float across = 0.6 * ClothNoise2(float2(q.y * 46.0, q.x * 0.7) + own + 3.0) + 0.4 * ClothNoise2(float2(q.y * 13.0, q.x * 0.4) + own + 5.0), along = ClothNoise2(float2(q.x * 38.0, q.y * 0.6) + own + 11.0); across = lerp(across, 0.5, saturate(pixel * 30.0 - 0.4)); along = lerp(along, 0.5, saturate(pixel * 24.0 - 0.4));
                // the loom was no wider than two arms reach: lengths sewn together, no two alike
                float wide = 0.78 + 0.1 * frac(own * 0.37), strip = q.x / wide + frac(own * 0.71), piece = floor(strip), seam = (min(strip - piece, 1.0 - strip + piece)) * wide; float bath = ClothHash2(float2(piece, floor(own)));

                float worn = ClothNoise2(q * 0.9 + own + 17.0) * 0.6 + ClothNoise2(q * 2.9 + own + 23.0) * 0.3 + ClothNoise2(q * 9.0 + own + 29.0) * 0.1, askew = 0.012 * (ClothNoise2(q * 3.1 + own + 31.0) - 0.5), soft = 0.7 * pixel + 0.0012, s = 0.0;
                if (_Bands.x > 2.5) { float x = frac(q.x / _Bands.y + _Stripe.a + askew / _Bands.y); soft /= _Bands.y; s = max(Stripe(x, 0.06, 0.15, soft), max(Stripe(x, 0.24, 0.33, soft), Stripe(x, 0.42, 0.45, soft))); }
                else if (_Bands.x > 1.5) { float x = frac(q.x / _Bands.y + _Stripe.a + askew / _Bands.y); soft /= _Bands.y; s = Stripe(x, 0.06, 0.06 + _Bands.z, soft); }
                else if (_Bands.x > 0.5) s = Stripe(hem + askew, 0.16 - 0.5 * _Bands.z, 0.16 + 0.5 * _Bands.z, soft);
                half3 dye = lerp(_Dye.rgb, _Stripe.rgb, s * (0.86 + 0.14 * across));
                // the sun has taken most of it at the hem and in patches; what is left of any dye goes towards the raw thread
                float bleached = saturate(_Dye.a * (0.35 + 1.1 * worn) + 0.5 * smoothstep(0.16, 0.0, hem + 0.09 * (worn - 0.5))); half3 raw = half3(0.50, 0.455, 0.37); half3 albedo = lerp(dye, lerp(raw, dye / max(0.05, Luminance(dye)) * 0.42, 0.35), 0.72 * bleached);
                albedo *= (1.0 + (0.2 * across - 0.1) * spun.z) * (1.0 + 0.14 * (along - 0.5) * spun.z) * (0.92 + 0.16 * bath) * (1.0 + (0.44 * slub - 0.22) * spun.z); albedo *= 1.0 - 0.22 * smoothstep(0.62, 0.85, ClothNoise2(q * 1.7 + own + 41.0));      // smoke and hands
                float stitch = smoothstep(0.006 + pixel, 0.002, seam), turned = smoothstep(0.018 + pixel, 0.014, hem) * saturate(2.0 - 60.0 * pixel); albedo *= 1.0 - 0.25 * stitch; albedo *= lerp(1.0, 0.62 + 0.5 * high, near);

                float deep = _Weave * (0.0011 * high * near + 0.0006 * slub * fine + 0.0012 * turned + 0.0014 * smoothstep(0.012, 0.0, seam)); [branch] if (near + fine + turned > 0.0) N = ClothBump(p, N, deep);
                float open = 1.0; SkyWet rain = SkyWetness(p, N, SkyWetOpen(p)); albedo = min(albedo, 0.75); SkyWetAlbedo(rain, 0.75, albedo); Light sun = ClothSun(p);
                #if defined(_SCREEN_SPACE_OCCLUSION)
                open = SampleAmbientOcclusion(GetNormalizedScreenSpaceUV(i.positionCS));
                #endif
                // what goes through takes the colour of the threads twice; none through a doubled hem or snow. Between the threads it comes straight through
                float whole = (1.0 - 0.45 * max(stitch, turned)) * (1.0 - 0.9 * rain.snow), holes = lerp(has.w, min(75.0 * has.w * gap, 0.35), near) * whole * _Through;
                half3 through = min(albedo * lerp(albedo, half3(1.0, 1.0, 1.0), 0.32) * (half)(_Through * has.z * whole * (0.88 + 0.24 * worn) * 1.6), (half3)ClothRoom(albedo, holes));
                float nl = dot(N, sun.direction), fuzz = pow(saturate(1.0 - abs(dot(N, eye))), 4.0) * spun.y * abs(nl), here = saturate(3.0 - 3.0 * away / _ThreadsFar) * (1.0 - rain.snow);
                float2 lit = float2(saturate(nl), saturate(-nl)); float white = holes * lit.y * (1.0 - here); half3 rgb = albedo * SampleSH(N) * open + through * SampleSH(-N) * open;
                [branch] if (here * sun.color.g > 0.0001)
                {
                    // along the threads on the bent cloth: how the place on the flat cloth goes over the screen
                    float turn = dx.x * dy.y - dx.y * dy.x < 0.0 ? -1.0 : 1.0; float3 U = (px * dy.y - py * dx.y) * turn; U -= N * dot(N, U); U *= rsqrt(max(dot(U, U), 1e-20)); float3 V = cross(N, U); V *= dot(V, py * dx.x - px * dy.x) * turn < 0.0 ? -1.0 : 1.0;
                    // near by one way lies on top, and climbs or goes down
                    float2 cover = lerp(has.xy, over > 0.5 ? float2(0.05, 0.9) : float2(0.9, 0.05), near), lean = lerp(0.5, saturate(0.5 - 1.5 * f), near);
                    float2 sent = ClothThreads(float3(dot(U, sun.direction), dot(V, sun.direction), nl), float3(dot(U, eye), dot(V, eye), dot(N, eye)), kClothFibres[kind], kClothFibres[kind + 1], cover, lean, kClothFibres[kind + 3], kClothFibres[kind + 5].xyz);
                    lit = lerp(lit, nl < 0.0 ? float2(0.0, sent.x) : float2(sent.x, 0.0), here); white += here * (sent.y + holes * saturate(-nl) * ClothGlow(-dot(eye, sun.direction)));
                }
                rgb += sun.color * (albedo * (half)(lit.x + fuzz) + through * (half)lit.y + (half)white);
                SkyWetFilm(rain, rgb, p, N, N, sun.direction, sun.color, open, 0.02); return half4(rgb, 1.0);
            }
            ENDHLSL
        }

        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode" = "ShadowCaster" }
            ColorMask 0
            HLSLPROGRAM
            #pragma vertex VertShadow
            #pragma fragment Frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Shadows.hlsl"
            float3 _LightDirection;
            float4 VertShadow(Attributes v) : SV_POSITION
            {
                // either side can look to the sun
                float3 n = TransformObjectToWorldNormal(v.normalOS); n = dot(n, _LightDirection) < 0.0 ? -n : n; return ApplyShadowClamping(TransformWorldToHClip(ApplyShadowBias(Place(v), n, _LightDirection)));
            }
            half4 Frag() : SV_Target { return 0; }
            ENDHLSL
        }

        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode" = "DepthOnly" }
            ColorMask R
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            half Frag(Varyings i) : SV_Target { return i.positionCS.z; }
            ENDHLSL
        }

        Pass
        {
            Name "DepthNormals"
            Tags { "LightMode" = "DepthNormals" }
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_fragment _ _GBUFFER_NORMALS_OCT
            half4 Frag(Varyings i, bool front : SV_IsFrontFace) : SV_Target { return MC_DepthNormalsOut(front ? i.normalWS : -i.normalWS); }
            ENDHLSL
        }
    }
}

// The colour passes of Bottle.shader.
#ifndef BOTTLE_PASS_INCLUDED
#define BOTTLE_PASS_INCLUDED
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareOpaqueTexture.hlsl"
float3 BottleSky(float3 own) { return GlossyEnvironmentReflection(TransformObjectToWorldDir(own), 0.05, 1.0); }
#include "BottleLook.hlsl"

struct V { float4 pos : SV_POSITION; float3 os : TEXCOORD0; float fog : TEXCOORD1; };
V Vert(A i) { V o; o.pos = TransformObjectToHClip(i.p); o.os = i.p; o.fog = ComputeFogFactor(o.pos.z); return o; }

// m along the ray (view: its share along the view axis) to what is solid at this place of the screen
float BottleScene(float2 uv, float view) { return _Has.y > 0.5 ? LinearEyeDepth(SampleSceneDepth(uv), _ZBufferParams) / max(view, 0.05) : 1e6; }

bool BottlePlace(float3 own, out float2 q)
{
    float4 c = TransformWorldToHClip(TransformObjectToWorld(own)); q = c.xy / max(c.w, 1e-4) * 0.5 + 0.5;
#if UNITY_UV_STARTS_AT_TOP
    q.y = _ProjectionParams.x < 0.0 ? 1.0 - q.y : q.y;
#endif
    q = clamp(q, 0.002, 0.998); return c.w > 0.0;
}
#define PLACE(own, q) BottlePlace(own, q)
#define SCENE(q) BottleScene(q, view)

half4 Frag(V i) : SV_Target
{
    float3 eye = TransformWorldToObject(GetCameraPositionWS()), d = normalize(i.os - eye), dw = TransformObjectToWorldDir(d); float2 uv = GetNormalizedScreenSpaceUV(i.pos); float view = dot(dw, -UNITY_MATRIX_V[2].xyz), grain = frac(sin(dot(floor(i.os * 900.0), float3(12.9898, 78.233, 37.719))) * 43758.5453);
    float scene = BottleScene(uv, view); BottleRay r = BottleTrace(eye, d, scene, grain); if (!r.hit) discard; float2 there = uv; bool bent = false;
    [branch] if (_Has.x * _Show.y > 0.001)
    {
        float seen = scene, bend = _Show.y; BOTTLE_BEND(eye, d, r, bend, scene, there, bent, seen) if (bent && abs(seen - scene) > 0.002) r = BottleTrace(eye, d, seen, grain);
    }
    float show = r.edge * _Show.x, fog = MixFogColor(float3(1, 1, 1), float3(0, 0, 0), i.fog).x; float3 through = r.through, rest = 0.0;
    if (bent)
    {
        // The picture under this pixel times m gives the bent picture; what m cannot give is added. So transparent things behind, which are not in that texture, stay.
        float3 here = SampleSceneColor(uv), far = SampleSceneColor(there), m = min(through * (far + 0.01) / (here + 0.01), 5.0); rest = max(0.0, through * far - here * m); through = m;
    }
    if (_Shine < 0.5) return half4(lerp(1.0, through, show), 1.0);
    float3 ws = TransformObjectToWorld(eye + d * r.near), mid = r.wet > 0.0 ? TransformObjectToWorld(r.middle) : ws; float3 c = BottleShine(r, d, SampleSH(float3(0, 1, 0)));
    Light sun = GetMainLight(TransformWorldToShadowCoord(ws)); c += BottleLamp(r, d, TransformWorldToObjectDir(sun.direction), sun.color * sun.shadowAttenuation);
#if defined(_CLUSTER_LIGHT_LOOP)
    InputData inputData = (InputData)0; inputData.positionWS = ws; inputData.normalizedScreenSpaceUV = uv; uint pixelLightCount = GetAdditionalLightsCount();
    LIGHT_LOOP_BEGIN(pixelLightCount) { Light l = GetAdditionalLight(lightIndex, mid, half4(1, 1, 1, 1)); c += BottleLamp(r, d, TransformWorldToObjectDir(l.direction), l.color * (l.distanceAttenuation * l.shadowAttenuation)); } LIGHT_LOOP_END
#endif
    return half4((c * fog + rest) * show, 0.0);
}
#endif

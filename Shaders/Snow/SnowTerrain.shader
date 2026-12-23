// The snow on the generated terrain, laid over its chunks: SandTerrain knows nothing of snow, because its fragment program compiles for ten minutes as it is, and this
// one for three seconds. Drawn right after the chunks, with their vertices (TerrainDrawList.Over, Scripts/Snow/SnowOver.cs) and only while snow lies. Out come the light
// of the snow, times how much of it there is, and what is left of the ground: Blend One OneMinusSrcAlpha. Look: Sky/SkyWet.hlsl. SNOW.md.
Shader "MarchingCubes/Snow On Terrain"
{
    SubShader
    {
        // no DepthNormals pass: the chunks have written their depth, and this lies exactly on it (ZTest Equal with depth priming)
        Tags { "RenderType" = "Opaque" "RenderPipeline" = "UniversalPipeline" "Queue" = "Geometry+480" "IgnoreProjector" = "True" }

        Pass
        {
            Name "Forward"
            Tags { "LightMode" = "UniversalForward" }
            Cull Off
            ZWrite Off
            ZTest LEqual
            Blend One OneMinusSrcAlpha, Zero One

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_local_vertex _ MC_TERRAIN_PULLED
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile_fragment _ _SHADOWS_SOFT
            #pragma multi_compile _ _CLUSTER_LIGHT_LOOP
            #pragma dynamic_branch _ FOG_LINEAR FOG_EXP FOG_EXP2

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "../Sky/SkyWet.hlsl"
            #include "SnowField.hlsl"
            #include "SnowThin.hlsl"
            #include "SandUnderSnow.hlsl"
            #include "SandCover.hlsl"
            #include "../TerrainVertexFetch.hlsl"      // after it: they share the snow's globals
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "../CaveLight.hlsl"
            #include "../Biomes/BiomeSelectGlobals.hlsl"
            #include "../Water/WaterCaustics.hlsl"
            #include "../Sky/SkyShadow.hlsl"
            float4 _SnowGrows[MC_MAX_BIOMES];       // TerrainGrass.cs, of every biome: x how much grass, 0..1, y up to what height, z over how many m it ends
            float4 _SnowGrowsAt;                    // cos of the slope: x none, y all of it

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                float3 normalWS   : TEXCOORD1;
                half3  fogCaveAO  : TEXCOORD2;      // fog factor, how much sky the place sees, baked occlusion
            };

            Varyings Vert(MC_TerrainInput i)
            {
                Varyings o;
                MC_TerrainVertex t = MC_FetchTerrainVertex(i);
                precise float3 positionWS = MC_TerrainPositionWS(t);
                precise float4 pcs = TransformWorldToHClip(positionWS);      // to the bit as in SandTerrain
                o.positionWS = positionWS; o.positionCS = pcs; o.normalWS = MC_TerrainNormalWS(t);
                o.fogCaveAO = half3(ComputeFogFactor(pcs.z), MC_CaveSkyV((half)t.color.g), (half)t.color.a);
                return o;
            }

            half4 Frag(Varyings i, bool isFront : SV_IsFrontFace) : SV_Target
            {
                float3 p = i.positionWS, n = normalize(i.normalWS); if (!isFront) n = -n;
                half skyV = i.fogCaveAO.y, occ = i.fogCaveAO.z; float open = saturate(4.0 * skyV - 3.0);
                SkyWet w = (SkyWet)0; half3 color = 0.0h; float left = 1.0;       // left: of the ground's light
                [branch] if (_SnowHere.w > 0.0 && open > 0.0 && n.y > 0.1)
                {
                    float wet = SkyWetOnly(p, n, open).soak, darker = 1.0 - saturate(0.54 * _SkyWet.y * wet);
                    // as SkySnowSolid has it, or as deep as it has drifted under the soft surface, which is there only where this is white (SnowKeep)
                    float cm = SkySnowDepth(p) * open, near = open * SnowFieldNear(p.xz); float3 sand = SandUnderSnow(p.xz, 1.0), ns = n; float shape = SandThrough(0.01 * cm);
                    [branch] if (sand.x != 0.0) { cm = max(cm - 100.0 * (1.0 - shape) * sand.x, 0.0); ns = normalize(float3(n.x / n.y - shape * sand.y, 1.0, n.z / n.y - shape * sand.z)); }     // lower in a print, thinner on its wall
                    [branch] if (near > 0.0)
                    {
                        float2 at = p.xz * _SnowField.z; float thick = _SnowThick.SampleLevel(sampler_LinearRepeat, at, 0), top = _SnowTop.SampleLevel(sampler_LinearRepeat, at, 0);
                        near *= smoothstep(0.5, 0.25, abs(top - thick - p.y));      // the ground it lies on is this one
                        cm = max(cm, 100.0 * near * (thick - min(_SnowPress.SampleLevel(sampler_LinearRepeat, at, 0), 0.0)));
                    }
                    SnowOnGround(w, p, n, cm);
                    // where it melts the ground is wet, beyond what the rain has done to it
                    left = min(1.0, (1.0 - saturate(0.54 * _SkyWet.y * w.soak)) / max(darker, 0.05));
                    // beyond the last blades the ground is as white as snowy grass, where grass would grow: as GrassScatter.compute has it
                    [branch] if (_SnowMeadowAt.w > 0.0 && distance(_WorldSpaceCameraPos, p) > _SnowMeadowAt.x)
                    {
                        float weights[MC_MAX_BIOMES]; int count; MC_BiomeShadeWeights(p, weights, count); float grows = 0.0;
                        [loop] for (int m = 0; m < count; m++) { float4 g = _SnowGrows[m]; grows += weights[m] * g.x * (1.0 - smoothstep(g.y, g.y + max(g.z, 0.01), p.y)); }
                        SkySnowMeadow(w, p, n, grows * open * smoothstep(_SnowGrowsAt.x, _SnowGrowsAt.y, n.y));
                    }
                    [branch] if (w.snow > 0.0)
                    {
                        ns = SandRipples(ns, p, distance(_WorldSpaceCameraPos, p), w.sand * w.lit * smoothstep(1.0, 3.0, cm));
                        w.snow *= 1.0 - WaterWetness(p);      // none under water
                        float4 shadowCoord = TransformWorldToShadowCoord(p);
                    #if defined(_MAIN_LIGHT_SHADOWS_SCREEN)
                        Light sun = GetMainLight(shadowCoord);
                    #else
                        Light sun = GetMainLight();
                        [branch] if (!(BEYOND_SHADOW_FAR(shadowCoord))) sun.shadowAttenuation = MainLightRealtimeShadow(shadowCoord);
                    #endif
                        sun.color *= MC_CaveSun(skyV) * SkySunShadow(p);
                        half3 light = sun.color * sun.shadowAttenuation, lamps = (half3)SkyCover(w.sand) * MC_CaveLamps(p, (half3)n, i.positionCS);
                        half cover = (half)w.snow, k = (half)(w.snow * w.lit);
                        // white in the albedo, in the ground's own light, for what stands for a meadow; over it the snow in its own
                        color = cover * ((half3)SkyCover(w.sand) * (light * saturate(dot((half3)ns, sun.direction)) + SampleSH((half3)ns) * (MC_CaveAmbient(skyV) * occ)));
                        SkySnowLight(w, color, p, ns, ns, sun.direction, light, occ); color += (cover * (1.0h - k) + k) * lamps;
                        left *= (1.0 - cover) * (1.0 - k);
                        color = MixFogColor(color, unity_FogColor.rgb * (skyV * (1.0h - (half)left)), i.fogCaveAO.x);     // the ground has its haze already: only what is laid over it gets some
                    }
                }
                clip(0.998 - left);
                return half4(color, 1.0 - left);
            }
            ENDHLSL
        }
    }
    FallBack Off
}

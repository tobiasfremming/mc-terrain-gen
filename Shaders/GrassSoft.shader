// Softens the grass a little (Scripts/Grass/GrassSoftFeature.cs, GRASS.md "Softness"): the wind's own motion blur with a
// fixed shutter time, plus a sub-pixel softening of blade edges that grows with distance.
//   0, 1  Pack     per plant pixel (stencil bits the MotionVectors passes of Grass 64 / Shrub 32 leave in the motion depth buffer):
//                  rg  this pixel's own movement over the shutter, px: the motion vector minus the camera's part (from depth)
//                  b   its softening radius (grass only)      a  0 = no plant, else its distance (log, 3 % steps)
//   2     Tiles    1/8 size: the prevailing movement within 9 px, so pixels beside a blade know what may sweep over them
//   3     Resolve  4 taps along the movement; a tap counts only if a plant in front reaches this pixel, or if this pixel is
//                  itself a moving plant and the tap lies behind it. Anything in front of the grass is neither blurred nor smeared.
Shader "Hidden/Marching Cubes/Grass Soft"
{
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" }
        Cull Off ZWrite Off ZTest Always

        HLSLINCLUDE
        #pragma target 4.5
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Random.hlsl"

        Texture2D _SoftScene;
        Texture2D<float> _SoftDepth;
        Texture2D<float2> _SoftMotion;
        Texture2D<float4> _SoftPack, _SoftTiles;
        float4 _SoftSize;   // xy the picture, px; zw the tiles
        float4 _SoftSet;    // x shutter / frame time, y longest movement (px), z softening radius far away (px), w noise frame

        float4 Vert(uint id : SV_VertexID) : SV_POSITION { return GetFullScreenTriangleVertexPosition(id); }

        float2 Move(float4 p) { return (round(p.xy * 255.0) - 127.0) / 127.0 * _SoftSet.y; }
        float2 PackMove(float2 v) { return (v / _SoftSet.y * 127.0 + 127.0) / 255.0; }

        float PackZ(float z) { return (1.0 + 254.0 * saturate(log2(z * 10.0) / 11.0)) / 255.0; }      // 0.1 .. 200 m
        float PlantZ(float a) { return 0.1 * exp2((a * 255.0 - 1.0) / 254.0 * 11.0); }

        float4 PackPixel(float4 pos, float soft)
        {
            int3 p = int3(pos.xy, 0);
            float depth = _SoftDepth.Load(p);
            float3 ws = ComputeWorldSpacePosition(pos.xy / _SoftSize.xy, depth, UNITY_MATRIX_I_VP);
            float4 cur = mul(_NonJitteredViewProjMatrix, float4(ws, 1.0)), prev = mul(_PrevViewProjMatrix, float4(ws, 1.0));
            float2 cam = (cur.xy / cur.w - prev.xy / prev.w) * float2(0.5, -0.5) * _SoftSize.xy;     // as URP's camera motion vectors
            float2 v = _SoftMotion.Load(p) * _SoftSize.xy - cam;
            // a half float holds a fast turn to about a thousandth of itself: that much is noise, not wind
            float len = length(v), still = 0.03 + 0.0015 * length(cam);
            float want = min(max(len - still, 0.0) * _SoftSet.x, _SoftSet.y);
            v *= want / max(len, 1e-5);
            float z = LinearEyeDepth(depth, _ZBufferParams);
            return float4(PackMove(v), soft * lerp(0.4, 1.0, smoothstep(2.0, 25.0, z)), PackZ(z));
        }
        ENDHLSL

        Pass
        {
            Name "PackGrass"
            Stencil { Ref 64 ReadMask 96 Comp Equal }
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            float4 Frag(float4 pos : SV_POSITION) : SV_Target { return PackPixel(pos, 1.0); }
            ENDHLSL
        }

        Pass
        {
            Name "PackShrub"
            Stencil { Ref 32 ReadMask 96 Comp Equal }
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            float4 Frag(float4 pos : SV_POSITION) : SV_Target { return PackPixel(pos, 0.0); }
            ENDHLSL
        }

        Pass
        {
            Name "Tiles"
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            float4 Frag(float4 pos : SV_POSITION) : SV_Target
            {
                float2 centre = pos.xy * 8.0;
                float2 sum = 0.0; float weight = 1e-4, most = 0.0, soft = 0.0, any = 0.0;
                for (int y = 0; y < 4; y++)
                    for (int x = 0; x < 4; x++)
                    {
                        float4 s = _SoftPack.Load(int3(clamp(centre + (float2(x, y) - 1.5) * 6.0, 0.0, _SoftSize.xy - 1.0), 0));
                        if (s.a == 0.0) continue;
                        float2 v = Move(s);
                        float l = length(v);
                        sum += v * l; weight += l;
                        most = max(most, l); soft = max(soft, s.b); any = 1.0;
                    }
                float2 v = sum / weight;
                v *= min(most / max(length(v), 1e-4), 2.0);     // blades that cross each other leave less of a common movement
                v *= min(1.0, _SoftSet.y / max(length(v), 1e-4));
                return float4(PackMove(v), soft, any);
            }
            ENDHLSL
        }

        Pass
        {
            Name "Resolve"
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #define TAPS 4

            float4 Frag(float4 pos : SV_POSITION) : SV_Target
            {
                int3 p = int3(pos.xy, 0);
                float4 c = _SoftScene.Load(p);
                float4 me = _SoftPack.Load(p);
                float noise = InterleavedGradientNoise(pos.xy, (int)_SoftSet.w);
                float noise2 = InterleavedGradientNoise(pos.yx + 37.0, (int)_SoftSet.w);
                // the tile's corner is shaken, or its 8 px would show
                float4 tile = _SoftTiles.Load(int3(clamp((pos.xy + (float2(noise, noise2) - 0.5) * 8.0) / 8.0, 0.0, _SoftSize.zw - 1.0), 0));
                bool plant = me.a > 0.0;
                UNITY_BRANCH if (!plant && tile.a < 0.5) return c;

                float2 common = tile.a > 0.5 ? Move(tile) : 0.0;
                float2 mine = plant ? Move(me) : common;
                if (plant && tile.a < 0.5) common = mine;
                float myReach = 0.5 * length(mine), mySoft = me.b * _SoftSet.z;
                float radius = (plant ? me.b : tile.b) * _SoftSet.z;
                UNITY_BRANCH if (max(dot(mine, mine), dot(common, common)) < 0.01 && radius < 0.05) return c;

                float z = plant ? PlantZ(me.a) : LinearEyeDepth(_SoftDepth.Load(p), _ZBufferParams), near = 0.05 + 0.03 * z;
                float3 add = 0.0;
                float turn = noise2 * TWO_PI;
                UNITY_LOOP for (int i = 0; i < TAPS; i++)
                {
                    float t = (i + noise) / TAPS;
                    float2 disc; sincos(turn + i * 2.39996, disc.y, disc.x);
                    float2 off = ((i & 1) ? common : mine) * (t - 0.5) + disc * sqrt(frac(t + 0.5)) * radius;
                    float2 at = clamp(pos.xy + off, 0.5, _SoftSize.xy - 0.5);
                    int3 q = int3(at, 0);
                    float4 s = _SoftPack.Load(q);
                    float d = length(off);
                    bool other = s.a > 0.0;
                    float zs = PlantZ(s.a);
                    UNITY_BRANCH if (!other) zs = plant ? LinearEyeDepth(_SoftDepth.Load(q), _ZBufferParams) : 0.0;
                    // it sweeps over me, or I sweep away from it
                    float over = other && zs < z + near ? saturate(0.5 * length(Move(s)) + s.b * _SoftSet.z + 0.5 - d) : 0.0;
                    float under = plant && (other || zs > z - near) ? saturate(myReach + mySoft + 0.5 - d) : 0.0;
                    float w = max(over, under);
                    UNITY_BRANCH if (w > 0.0) add += w * (_SoftScene.SampleLevel(sampler_LinearClamp, at / _SoftSize.xy, 0).rgb - c.rgb);
                }
                return float4(max(c.rgb + add / TAPS, 0.0), c.a);
            }
            ENDHLSL
        }
    }
}

#ifndef MC_BIOME_DESERT_MOUNTAIN_INCLUDED
#define MC_BIOME_DESERT_MOUNTAIN_INCLUDED

#include "BiomeCommon.hlsl"
#include "BiomeSand.hlsl"   // sand albedo / normal samplers
#include "TerrainLayers.hlsl"
#include "TerrainClimate.hlsl"
#include "TerrainLighting.hlsl"

// Desert Mountain biome: eroded sandstone ranges rising out of sand basins
// (ErodedHeightField with the DesertMountain erosion settings + sand fill).
//
//  - Sand: on gentle ground and everywhere below the sand line (the field's
//    sand plain), the same triplanar grain as open desert tinted by
//    colorFlat, so basins match the neighbouring dune biome.
//  - Rock: the canyon sandstone texture tinted by colorSteep, with strata by
//    localHeight (undulating), and desert varnish -- a dark patina that
//    darkens the upper, steeper, long-exposed faces.
//  - The sand/rock line wanders with noise so pediments feather into rock.

// Pick: the rock mask (sand holds on gentle ground and in the basin), and
// the rock layer only where rock shows. data0 = (rockMask, upness, -, -).
MC_LayerPick PickDesertMountain(MC_TriFrame f, float3 positionWS, float3 n, float3 up, float localHeight,
                                half sandSlope, half sandSlopeWidth, float sandLine, float sandBlend, float4 layerSet)
{
    MC_LayerPick p = MC_PickNone();
    half upness = (half)saturate(dot(n, up));
    // distance shading T6: noise band-limited by the pixel footprint where it would fade within ~2 m per pixel
    // (the 2-octave jitter and the strata undulation start at 3 m+: left as FbmN)
    float fxz = MC_NoiseFootprintXZ(f);
    half jitter = (half)(FbmN(positionWS.xz * 0.04 + 7.3, 2) - 0.5) * 0.16h
                + (half)(VNoiseBL(positionWS.xz * 0.5 + 2.9, fxz, 0.5) - 0.5) * 0.06h;
    // sand holds on gentle ground, rock shows where it is steeper
    half rockMask = 1.0h - (half)smoothstep(sandSlope - sandSlopeWidth, sandSlope + sandSlopeWidth, upness + jitter);
    // and the basin floor is sand whatever its slope
    half basin = 1.0h - (half)smoothstep(sandLine, sandLine + max(sandBlend, 1.0), localHeight + jitter * 20.0h);
    rockMask *= 1.0h - basin;
    p.layer1 = (int)layerSet.x;
    p.count = rockMask > 0.002h ? 1 : 0;
    p.data0 = float4(rockMask, upness, 0, 0);
    return p;
}

void ShadeDesertMountain(MC_TriFrame f, MC_LayerPick pick, MC_LayerSample s1, float3 positionWS, float localHeight,
                         half3 sandNX, half3 sandNY, half3 sandNZ, half3 texAlb,
                         half3 sandColor, half3 rockColor, half3 bandColor, half3 varnishColor,
                         float bandSpacing, half bandContrast, half varnish, float sandLine,
                         half normalStrength, half sandNrmFade, MC_Climate clim, half ridge,
                         half weight, inout half3 albedo, inout half3 tnX, inout half3 tnY, inout half3 tnZ,
                         inout MC_SurfaceProps surf)
{
    half rockMask = (half)pick.data0.x, upness = (half)pick.data0.y;
    half3 rockTex = (pick.count > 0 ? s1.albedo : half3(0.55h, 0.55h, 0.55h)) * 1.7h // mean ~0.55 -> ~1
                  * MC_LayerMacro(positionWS, pick.layer1);

    float fxz = MC_NoiseFootprintXZ(f);   // distance shading T6 (the strata undulation fades only past 12 m per pixel: FbmN)

    // --- strata ---
    float2 slow = positionWS.xz * 0.005;
    float undulate = (FbmN(slow + float2(41.0, 23.0), 3) * 2.0 - 1.0) * bandSpacing * 0.8;
    float bandPhase = frac((localHeight + undulate) / max(bandSpacing, 0.1));
    half tone = (half)smoothstep(0.15, 0.45, bandPhase) * (half)(1.0 - smoothstep(0.55, 0.9, bandPhase));
    half parting = 1.0h - (half)smoothstep(0.0, 0.05, min(bandPhase, 1.0 - bandPhase));
    half3 rock = lerp(rockColor, bandColor, tone * bandContrast);
    rock *= 1.0h - 0.2h * parting * bandContrast;
    rock *= rockTex;

    // --- desert varnish: steeper and higher faces darken, patchily ---
    half exposure = (1.0h - upness) * (half)smoothstep(sandLine, sandLine + 60.0, localHeight);
    half patch = (half)FbmNBL(positionWS.xz * 0.08 + 17.0, 3, fxz, 0.08);
    half v = saturate(exposure * 1.6h) * (half)smoothstep(0.35, 0.7, patch) * varnish;
    rock = lerp(rock, rock * varnishColor * 1.6h, v);

    // --- sand: open-desert grain tinted by the channel's flat colour, a
    // little darker where it pools against rock ---
    half3 sand = sandColor * texAlb * lerp(0.9h, 1.05h, (half)VNoiseBL(positionWS.xz * 0.2, fxz, 0.2));

    half3 col = lerp(sand, rock, rockMask);
    // dust in the erosion creases (Task 9); the varnish above is the existing exposure patina
    col = lerp(col, MC_DUST_COLOR * (half3)_TerrainLayerTint[MC_LAYER_SOIL].rgb, 0.6h * MC_DustCover(clim, ridge));
    albedo += col * weight;

    // rock normal on rock (the layer's strength x _RockNormalStrength), sand
    // grain on sand (_NormalStrength)
    half sStr = normalStrength * (1.0h - rockMask);
    half3 rX = pick.count > 0 ? half3(s1.tnX.xy * rockMask, s1.tnX.z) : half3(0, 0, 1);
    half3 rY = pick.count > 0 ? half3(s1.tnY.xy * rockMask, s1.tnY.z) : half3(0, 0, 1);
    half3 rZ = pick.count > 0 ? half3(s1.tnZ.xy * rockMask, s1.tnZ.z) : half3(0, 0, 1);
    // the sand normals (sampled once per pixel at strength 1, BiomeSand.hlsl MC_SandNormals) and their far fade
    // (distance shading T8, MC_SandNormalFade): 1 up close, exactly as before
    half s = sStr * sandNrmFade;
    half3 sX = MC_SandNormalAt(sandNX, s), sY = MC_SandNormalAt(sandNY, s), sZ = MC_SandNormalAt(sandNZ, s);
    tnX += (rX + sX - half3(0, 0, 1)) * weight;
    tnY += (rY + sY - half3(0, 0, 1)) * weight;
    tnZ += (rZ + sZ - half3(0, 0, 1)) * weight;

    int l = pick.layer1;
    MC_SurfaceAdd(surf, weight, (half)lerp(0.9, _TerrainLayerA[l].y, rockMask), (half)lerp(0.05, _TerrainLayerA[l].z, rockMask),
                  (half)lerp(1.0, _TerrainLayerB[l].y, rockMask), 0.0h);
}

#endif

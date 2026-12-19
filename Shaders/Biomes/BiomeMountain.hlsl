#ifndef MC_BIOME_MOUNTAIN_INCLUDED
#define MC_BIOME_MOUNTAIN_INCLUDED

#include "BiomeCommon.hlsl"
#include "TerrainLayers.hlsl"
#include "TerrainClimate.hlsl"
#include "TerrainLighting.hlsl"

// Mountain biome: eroded alpine ranges (ErodedHeightField with the Mountain
// erosion settings). On the terrain layer arrays (material stack Task 5): the
// biome's layer set (_BiomeShadeLayers[slot]: rock, scree, ground) textures
// the three zones; the two strongest at a pixel are sampled and height-blended,
// the third contributes its tint only. Biome palette colours tint the layers
// (chroma only), strata darken the rock, snow comes from the climate.
//
//  - Rock: anything steeper than the rock slope, broken up by noise so the
//    grass/rock line wanders. Grey, with faint strata by localHeight that
//    undulate like bedding planes, so the gully walls read as cut rock.
//  - Scree: the band between grass and rock, and everything flat above the
//    grass line -- pebbly grey-brown.
//  - Grass: colorFlat on gentle ground below the grass line, tonally noisy.
//  - Snow: above the snow line on ground that is not too steep, with a
//    noisy edge; steep rock sheds it, which is what draws the ridges.
//
// n/up are the geometric normal and the local up (radial on a planet):
// slope tests use dot(n, up) directly rather than the shared `steep`,
// whose 21-33 degree band was tuned for dune slip faces.

// Snow over a pick: where snow > 0.01 the Snow layer displaces the weaker of
// the two sampled zones (that zone falls back to its tint), so snow costs no
// extra fetches. data0.z = snow cover, data0.w = 1 when the snow layer is
// layer2. Shared by Mountain and Dolomite.
void MC_PickSnow(inout MC_LayerPick p, half snow)
{
    p.data0.z = snow;
    p.data0.w = 0;
    if (snow > 0.01h)
    {
        p.layer2 = (int)_TerrainLayerMacro.w;
        p.count = 2;
        p.data0.w = 1;
    }
}

// Zones + snow composition shared by Mountain and Dolomite: zone colours c1
// (sampled), c2 (sampled, or its tint when snow took the slot), c3 (tint);
// then the snow layer height-blended in. Normals likewise.
void MC_ComposeZonesSnow(MC_LayerPick p, MC_LayerSample s1, MC_LayerSample s2, half3 c1, half3 c2, half3 c2tint, half3 c3,
                         half3 snowCol, out half3 col, out half3 nX, out half3 nY, out half3 nZ, out half snowB, out half b1)
{
    half snow = (half)p.data0.z;
    bool snowSlot = p.data0.w > 0.5;
    half w12 = max(p.w1 + p.w2, 1e-4h);
    half depth = (half)(0.5 * (_TerrainLayerB[p.layer1].x + _TerrainLayerB[p.layer2].x));
    // one shape for both cases (no early return: FXC's flow analysis then
    // reports every out parameter as "potentially uninitialized"):
    //   no snow slot: zones 1 and 2 height-blend, b1 = zone 1's share
    //   snow slot:    zones blend by weight (zone 2 by its tint), then the
    //                 snow layer fills in by height against the base layer
    half bZones = p.count > 1 ? MC_HeightBlend2(s1.height, p.w1 / w12, s2.height, p.w2 / w12, depth) : 1.0h;
    half bSnow = 1.0h - MC_HeightBlend2(s1.height, 1.0h - snow, s2.height, snow, depth);
    b1 = snowSlot ? 1.0h : bZones;
    snowB = snowSlot ? bSnow : 0.0h;
    half3 zones = snowSlot ? c1 * p.w1 + c2tint * p.w2 + c3 * p.w3 : lerp(c2, c1, b1) * w12 + c3 * p.w3;
    col = lerp(zones, snowCol, snowB);
    // normals: zone blend (s2 weight 1 - b1) or snow blend (s2 weight snowB)
    half t2 = snowSlot ? snowB : 1.0h - b1;
    nX = half3(lerp(s1.tnX.xy, s2.tnX.xy, t2), lerp(s1.tnX.z, s2.tnX.z, t2));
    nY = half3(lerp(s1.tnY.xy, s2.tnY.xy, t2), lerp(s1.tnY.z, s2.tnY.z, t2));
    nZ = half3(lerp(s1.tnZ.xy, s2.tnZ.xy, t2), lerp(s1.tnZ.z, s2.tnZ.z, t2));
}

// Pick: the zone masks (as before Task 5), the two strongest zones' layers,
// and the snow cover from the climate (Task 9). data0 = (tone, upness, snow, snowSlot).
MC_LayerPick PickMountain(MC_TriFrame f, float3 positionWS, float3 n, float3 up, float localHeight,
                          half rockSlope, half rockSlopeWidth, float bandSpacing,
                          float grassLine, float grassBlend, float snowBlend, float4 layerSet,
                          MC_Climate clim, half ridge)
{
    MC_LayerPick p = MC_PickNone();
    half upness = (half)saturate(dot(n, up));
    // distance shading T6: noise band-limited by the pixel footprint where it would fade within ~2 m per pixel
    // (the slow octaves -- the 2-octave jitter here, the strata undulation -- start at 2.5 m+: left as FbmN)
    float fxz = MC_NoiseFootprintXZ(f);
    // wander the grass/rock boundary with two scales of noise
    half jitter = (half)(FbmN(positionWS.xz * 0.05 + 3.7, 2) - 0.5) * 0.18h
                + (half)(VNoiseBL(positionWS.xz * 0.6 + 9.1, fxz, 0.6) - 0.5) * 0.08h;
    half slopeU = upness + jitter;
    // steep -> rock; the band just gentler than rock -> scree; gentler still -> ground
    half rockMask = 1.0h - (half)smoothstep(rockSlope - rockSlopeWidth, rockSlope + rockSlopeWidth, slopeU);
    half flatMask = (half)smoothstep(rockSlope + rockSlopeWidth, rockSlope + rockSlopeWidth * 3.0h, slopeU);
    half screeMask = (1.0h - rockMask) * (1.0h - flatMask);

    // strata phase on the rock: bedding planes by localHeight, undulating
    float2 slow = positionWS.xz * 0.006;
    float undulate = (FbmN(slow + float2(21.0, 13.0), 3) * 2.0 - 1.0) * bandSpacing * 0.6;
    float bandPhase = frac((localHeight + undulate) / max(bandSpacing, 0.1));
    half tone = (half)smoothstep(0.2, 0.5, bandPhase) * (half)(1.0 - smoothstep(0.6, 0.95, bandPhase));

    // zone weights (sum 1): the old lerp chain ground -> scree -> rock; above
    // the grass line the ground is scree and slabs (65/35), as before
    half above = (half)smoothstep(grassLine, grassLine + max(grassBlend, 1.0), localHeight + undulate * 0.5);
    half wRock = rockMask;
    half wScree = (1.0h - rockMask) * screeMask;
    half wGround = (1.0h - rockMask) * (1.0h - screeMask);
    wScree += wGround * above * 0.65h;
    wRock += wGround * above * 0.35h;
    wGround *= 1.0h - above;
    MC_PickTop2(p, wRock, wScree, wGround, layerSet);

    // snow: the climate's cover, with the old noisy edge (metres) as degrees
    half snowEdge = (half)(FbmNBL(positionWS.xz * 0.04 + 5.5, 3, fxz, 0.04) - 0.5) * (half)max(snowBlend, 1.0) * 1.2h;
    MC_Climate c = clim;
    c.temperature -= _TerrainClimate.y * snowEdge;
    half snow = MC_SnowCover(c, upness, ridge, _TerrainClimate.w);
    MC_PickSnow(p, snow);
    p.data0.xy = float2(tone, upness);
    return p;
}

// Shade with the pick's sampled layers s1 (zone z1) and s2 (zone z2, or snow).
void ShadeMountain(MC_TriFrame f, MC_LayerPick p, MC_LayerSample s1, MC_LayerSample s2,
                   float3 positionWS, float3 n, float3 up, half3 grassColor, half3 rockColor, half3 rockColor2, half3 screeColor, half3 snowColor,
                   half bandContrast, float4 layerSet, MC_Climate clim, half ridge, half ao,
                   half weight, inout half3 albedo, inout half3 tnX, inout half3 tnY, inout half3 tnZ,
                   inout MC_SurfaceProps surf)
{
    half tone = (half)p.data0.x, upness = (half)p.data0.y;
    bool snowSlot = p.data0.w > 0.5;
    half3 rockBand = lerp(half3(1, 1, 1), rockColor2 / max(rockColor, 1e-3h), tone * bandContrast);
    half fine = MC_DetailFade(f, 1.0);    // the ~1 m mottles fade out below a pixel
    float fxz = MC_NoiseFootprintXZ(f);   // distance shading T6
    // the scree zone's ~1 m mottle, once for both sampled zones. Distance shading T5: lerp(1, ., fine) is exactly
    // 1 once faded, so it is not computed then (nor where neither sampled zone is scree)
    half screeMott = 1.0h;
    [branch] if (fine > 0.0h && (p.z1 == 1 || p.z2 == 1))
        screeMott = lerp(1.0h, lerp(0.88h, 1.12h, (half)VNoise(positionWS.xz * 1.1)), fine);
    int zl2 = MC_ZoneLayer(p.z2, layerSet), l3 = MC_ZoneLayer(p.z3, layerSet);

    // per-zone colour: layer albedo x macro x palette chroma (35 %) x zone variation
    half3 c1 = 0, c2 = 0;
    [unroll] for (int k = 0; k < 2; k++)
    {
        int z = k == 0 ? p.z1 : p.z2;
        int layer = k == 0 ? p.layer1 : zl2;
        half3 c = (k == 0 ? s1.albedo : s2.albedo) * MC_LayerMacro(positionWS, layer);
        if (z == 0) c *= rockBand * lerp(half3(1, 1, 1), MC_HueTint(rockColor), 0.35h);
        else if (z == 1) c *= screeMott * lerp(half3(1, 1, 1), MC_HueTint(screeColor), 0.35h);
        else c *= lerp(0.85h, 1.15h, (half)FbmNBL(positionWS.xz * 0.12, 2, fxz, 0.12)) * lerp(half3(1, 1, 1), MC_HueTint(grassColor), 0.35h);
        if (k == 0) c1 = c; else c2 = c;
    }
    half3 c2tint = (half3)_TerrainLayerTint[zl2].rgb * (p.z2 == 0 ? rockColor : (p.z2 == 1 ? screeColor : grassColor));
    half3 c3 = (half3)_TerrainLayerTint[l3].rgb * (p.z3 == 0 ? rockColor : (p.z3 == 1 ? screeColor : grassColor));
    half3 snowCol = s2.albedo * MC_LayerMacro(positionWS, p.layer2) * lerp(half3(1, 1, 1), MC_HueTint(snowColor), 0.35h);

    half3 col, nX, nY, nZ;
    half snowB, b1;
    MC_ComposeZonesSnow(p, s1, s2, c1, c2, c2tint, c3, snowCol, col, nX, nY, nZ, snowB, b1);
    col = MC_ApplyMossDust(col, clim, upness, ridge, ao, n, up, MC_LAYER_SOIL, true, true);

    albedo += col * weight;
    tnX += nX * weight;
    tnY += nY * weight;
    tnZ += nZ * weight;

    int lb = p.layer1, l2 = snowSlot ? p.layer1 : p.layer2;
    half rough = (half)lerp(_TerrainLayerA[l2].y, _TerrainLayerA[lb].y, b1);
    half spec = (half)lerp(_TerrainLayerA[l2].z, _TerrainLayerA[lb].z, b1);
    half warm = (half)lerp(_TerrainLayerB[l2].y, _TerrainLayerB[lb].y, b1);
    int ls = (int)_TerrainLayerMacro.w;
    MC_SurfaceAdd(surf, weight, lerp(rough, (half)_TerrainLayerA[ls].y, snowB), lerp(spec, (half)_TerrainLayerA[ls].z, snowB),
                  warm * (1.0h - snowB), snowB);
    MC_SurfaceGlint(surf, weight * snowB);
}

#endif

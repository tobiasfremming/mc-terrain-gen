#ifndef MC_BIOME_SULFUR_INCLUDED
#define MC_BIOME_SULFUR_INCLUDED

// Sulfur biome surface (SulfurField): sulfur-yellow ground with a pale crust,
// and the rock sub-biome shaded as XT95's shader shades it, from the SAME
// field the mesh was built from (Compute/SulfurCommon.hlsl), per pixel:
//   normal   = the field's gradient, all 7 octaves down to the pixel footprint
//              (the mesh stops at its voxel; this is the finer rock)
//   material = n.y^4 + noised(p * (.1, 1, 1)).w * .3
//   albedo   = mix(rockColor, topColor, material)      (XT95: (1,.6,.34), (.7,.7,.7))
//   ao       = XT95's two occlusion radii (1 and 5.1 units), one sample each
// The plain's rock clusters (XT95's original) are part of the same field and
// shade the same way. Two rock colourings by area (_SulP4.y): A = XT95's, B = black/grey with a
// rainbow sheen. Beyond _SulShade.w metres: mesh normal, no field evaluation.

#include "../Compute/SulfurCommon.hlsl"

float4 _SulP0, _SulP1, _SulP2, _SulP3, _SulP4, _SulP5, _SulP6, _SulP7, _SulP8, _SulP9, _SulP10, _SulP11;
float4 _SulShade;   // (normal strength, crevice, rainbow, shading distance m)
float4 _SulGround, _SulCrust, _SulRockA, _SulTopA, _SulRockB, _SulTopB;

SulfurParams MC_SulGlobals()
{
    SulfurParams p;
    p.seed = (uint)_SulP0.x; p.baseHeight = _SulP0.y; p.hillAmp = _SulP0.z; p.invHillScale = _SulP0.w;
    p.bumpAmp = _SulP1.x; p.invBumpScale = _SulP1.y; p.plateauHeight = _SulP1.z; p.invPlateauScale = _SulP1.w;
    p.plateauThreshold = _SulP2.x; p.plateauEdge = max(_SulP2.y, 1e-3); p.invRegionScale = _SulP2.z; p.invRegionDetailScale = _SulP2.w;
    p.regionThreshold = _SulP3.x; p.regionBand = max(_SulP3.y, 1e-3); p.rockLift = _SulP3.z; p.noiseFreq = max(_SulP3.w, 1e-4);
    p.dispAmp = _SulP4.x; p.minFwU = 0.0;
    p.clusterCell = max(_SulP4.z, 4.0); p.invClusterCell = 1.0 / p.clusterCell; p.clusterChance = _SulP4.w;
    p.clusterRMin = _SulP5.x; p.clusterRMax = _SulP5.y; p.clusterLift = _SulP5.z; p.smallFreq = max(_SulP5.w, 1e-4);
    p.smallAmp = _SulP6.x; p.minFwS = 0.0; p.octaveGain = _SulP6.y > 0.0 ? _SulP6.y : 0.4;
    p.springCell = max(_SulP7.x, 20.0); p.invSpringCell = 1.0 / p.springCell; p.springChance = _SulP7.y; p.geyserChance = _SulP7.z;
    p.poolRMin = max(_SulP7.w, 1.0); p.poolRMax = max(_SulP8.x, p.poolRMin); p.poolDepth = max(_SulP8.y, 0.1); p.poolRim = max(_SulP8.z, 0.05);
    p.craterHeight = max(_SulP8.w, 0.5); p.craterRMin = max(_SulP9.x, 1.0); p.craterRMax = max(_SulP9.y, p.craterRMin);
    p.terraceChance = _SulP9.z; p.organic = _SulP9.w;
    p.terraceRMin = max(_SulP10.x, 5.0); p.terraceRMax = max(_SulP10.y, p.terraceRMin); p.terraceHeight = _SulP10.z;
    p.fumaroleCell = max(_SulP10.w, 10.0); p.invFumaroleCell = 1.0 / p.fumaroleCell; p.fumaroleChance = _SulP11.x;
    return p;
}

void ShadeSulfur(float3 positionWS, float3 n, half weight,
                 inout half3 albedo, inout half3 tnX, inout half3 tnY, inout half3 tnZ)
{
    SulfurParams p = MC_SulGlobals();
    float r = MC_SulRegion(positionWS.x, positionWS.z, p);
    MC_SulSpring sp; float spNear, shore;
    float G = MC_SulGroundFull(positionWS.x, positionWS.z, r, p, spNear, shore, sp);
    float mC = MC_SulCluster(positionWS.x, positionWS.z, r, p) * (1.0 - spNear);
    // nearest fumarole of this cell, in units of its stain radius
    float fum = 1e9;
    {
        int fx = (int)floor(positionWS.x * p.invFumaroleCell), fz = (int)floor(positionWS.z * p.invFumaroleCell);
        [loop] for (int k = 0; k < MC_SUL_MAXVENTS; k++)
        {
            float2 vxz; float vs;
            if (!MC_SulFumarole(fx, fz, k, p, vxz, vs)) break;
            fum = min(fum, length(positionWS.xz - vxz) / (1.0 + 2.5 * vs));
        }
    }
    // rock here: the sub-biome, or a cluster rock standing above the plain
    float rock = max(smoothstep(0.05, 0.4, r), mC > 0.0 ? smoothstep(0.05, 0.3, positionWS.y - p.baseHeight - G) : 0.0);
    // XT95 units of whichever rock this is (the AO radii and strata scale with it)
    float S = (0.1 / (r > 0.05 || mC <= 0.0 ? p.noiseFreq : p.smallFreq));
    float3 V = _WorldSpaceCameraPos - positionWS;
    float dist = length(V);
    V /= max(dist, 1e-4);
    float near = rock > 0.003 ? saturate((_SulShade.w - dist) / (0.25 * _SulShade.w)) : 0.0;

    float3 nR = n;      // the rock's normal
    float ao = 1.0;
    if (near > 0.0)
    {
        // the field at this pixel's footprint: 4 samples for the gradient, then
        // XT95's two occlusion radii (1 and 5.1 units) along the new normal.
        // One loop, so the field is inlined once (compile time).
        float pix = dist * 2.0 / max(_ScreenParams.y * abs(UNITY_MATRIX_P._m11), 1.0);
        float e = max(0.01, pix);
        float l1 = 0.5 * S, l2 = 2.55 * S;
        float d[6];
        [loop] for (int k = 0; k < 6; k++)
        {
            if (k == 4)
            {
                float3 grad = float3(d[1], d[2], d[3]) - d[0];
                float3 nE = -grad / max(length(grad), 1e-6);
                if (dot(nE, n) < 0.0) nE = n;                   // stay on the mesh's side
                nR = normalize(lerp(n, nE, saturate(_SulShade.x) * near));
            }
            float3 off = k == 1 ? float3(e, 0, 0) : k == 2 ? float3(0, e, 0) : k == 3 ? float3(0, 0, e)
                       : k == 4 ? nR * l1 : k == 5 ? nR * l2 : float3(0, 0, 0);
            float fwk = k == 4 ? max(pix, 0.5 * S) : k == 5 ? max(pix, 2.0 * S) : pix;
            d[k] = MC_SulDensityAt(positionWS + off, p, fwk, false);
        }
        // XT95: ao = 1 - (l - max(map, 0)) / maxDist * falloff; map distance in metres = -0.2 x density
        ao = saturate(1.0 - (l1 - max(-0.2 * d[4], 0.0)) / S * 1.5)
           * saturate(1.0 - (l2 - max(-0.2 * d[5], 0.0)) / (5.1 * S) * 2.0);
        ao = lerp(1.0, ao, saturate(_SulShade.y) * near);
    }

    // ground: sulfur with a pale crust in patches
    float mott = MC_SulNoised(positionWS * 0.13, p.seed + 21u).w * 0.6 + MC_SulNoised(positionWS * 0.5, p.seed + 22u).w * 0.4;
    float3 ground = lerp(_SulGround.rgb, _SulCrust.rgb, smoothstep(-0.1, 0.4, mott));
    // discoloured ground around every body of water and every fumarole: mostly
    // sulfur yellow (lemon to mustard) with patches and bands of orange, rust,
    // green (near the water), white crust, brown and black
    float zoneW = shore < 1e8 ? 1.0 - smoothstep(0.0, 7.0 + 0.15 * sp.Rk, shore) : 0.0;
    float zoneF = 1.0 - smoothstep(0.45, 1.4, fum);
    float3 pal = 0;
    if (max(zoneW, zoneF) > 0.0)
    {
        float n1 = MC_SulNoised(positionWS * 0.35, p.seed + 41u).w;
        float n2 = MC_SulNoised(positionWS * 1.1, p.seed + 42u).w;
        float n3 = MC_SulNoised(positionWS * 0.15, p.seed + 43u).w;
        float dist = shore < 1e8 ? shore : fum * 3.0;
        float band = sin(dist * 2.2 + n1 * 3.0);
        pal = lerp(float3(0.95, 0.85, 0.12), float3(0.80, 0.62, 0.10), saturate(0.5 + 0.5 * n2));
        pal = lerp(pal, float3(0.90, 0.45, 0.08), 0.75 * smoothstep(0.35, 0.6, n1 + 0.3 * band));
        pal = lerp(pal, float3(0.55, 0.16, 0.07), 0.7 * smoothstep(0.5, 0.75, n3 - 0.2 * band));
        pal = lerp(pal, float3(0.35, 0.45, 0.12), 0.7 * smoothstep(0.55, 0.8, -n1) * (1.0 - smoothstep(1.0, 4.0, dist)));
        pal = lerp(pal, float3(0.92, 0.90, 0.82), 0.8 * smoothstep(0.6, 0.85, n2 * 0.7 + band * 0.4));
        pal = lerp(pal, float3(0.42, 0.28, 0.12), 0.6 * smoothstep(0.5, 0.8, n3 * 0.6 - n2 * 0.4));
        pal = lerp(pal, float3(0.12, 0.11, 0.10), 0.7 * smoothstep(0.72, 0.9, -n3));
        if (sp.kind == MC_SUL_GEYSER && shore < 1e8)   // geyser cones: grey-white geyserite over the stain
            pal = lerp(pal, lerp(float3(0.74, 0.73, 0.70), float3(0.86, 0.83, 0.72), saturate(0.5 + n2)), 0.55 * (1.0 - smoothstep(sp.Rk, sp.Rk * 2.4, length(positionWS.xz - float2(sp.x, sp.z)))));
        if (shore < 0.0) pal = lerp(float3(0.86, 0.83, 0.72), pal, 0.45);            // the bed under the water
        else pal *= lerp(0.78, 1.0, smoothstep(0.0, 0.35, shore));                 // wet at the waterline
    }
    ground = lerp(ground, pal, zoneW);

    // rock: XT95's material mix
    float3 u = positionWS / S;
    // not clamped, as XT95's mix(): it runs past both colours (-0.3 .. 1.3) for his contrast
    float material = pow(saturate(nR.y), 4.0) + MC_SulNoised(u * float3(0.1, 1.0, 1.0), p.seed + 23u).w * 0.3;
    float3 colA = max(lerp(_SulRockA.rgb, _SulTopA.rgb, material), 0.0);
    float3 colB = max(lerp(_SulRockB.rgb, _SulTopB.rgb, material), 0.0);
    float th = dot(nR, V) * 1.6 + MC_SulNoised(positionWS * 0.08, p.seed + 24u).w * 1.5;
    float3 rb = 0.5 + 0.5 * cos(6.2831853 * (th + float3(0.0, 0.33, 0.67)));
    float streak = smoothstep(0.05, 0.55, MC_SulNoised(positionWS * float3(0.05, 0.4, 0.05), p.seed + 25u).w);
    colB = lerp(colB, rb * rb * 0.55, saturate(streak * _SulShade.z * 0.7));
    float typeB = smoothstep(0.45, 0.55, MC_SulVN2(positionWS.x * _SulP4.y, positionWS.z * _SulP4.y, p.seed + 9u));
    float3 rockCol = lerp(colA, colB, typeB);

    float3 col = lerp(ground, rockCol * ao, rock);
    col = lerp(col, pal * lerp(1.0, ao, rock), zoneF * 0.85);   // fumarole stains cover the rock too
    albedo += (half3)col * weight;

    // the rock normal as a world-space offset in each triplanar plane (whiteout:
    // plane X tangent = (z, y), Y = (x, z), Z = (x, y))
    float3 g = nR / max(dot(nR, n), 0.25) - n;
    half3 hw = (half3)weight;
    tnX += half3((half)g.z, (half)g.y, 1.0h) * hw;
    tnY += half3((half)g.x, (half)g.z, 1.0h) * hw;
    tnZ += half3((half)g.x, (half)g.y, 1.0h) * hw;
}

#endif

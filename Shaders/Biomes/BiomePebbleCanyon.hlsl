#ifndef MC_BIOME_PEBBLE_CANYON_INCLUDED
#define MC_BIOME_PEBBLE_CANYON_INCLUDED

// Pebble Canyon (PebbleCanyonField: Shane's "Desert Canyon", Shadertoy Xs33Df,
// CC BY-NC-SA 4.0) surface, after the shader's own shading:
//   col = clamp(mix((.8,.5,.3), (.5,.25,.125), (y + 1) * .15), (.5,.25,.125), 1)
//   col = smoothstep(-.5, 1, tex3D(organic, p / 6)) * (col + .25);  col = pow(col, 1.5)
//   sn  = doBumpMap(organic, p / 6, sn, .007)          (grey-gradient bump)
//   col *= (curv, .95 curv, .85 curv)                   (curve(): dark crevices)
// and the final pow(.75), read as sRGB. Shane's normal and curvature come from
// map() at full texture resolution; the mesh is ~0.5 m voxels, so the detail the
// mesh cannot hold is put back here from the same pebble texture: its gradient
// minus the gradient of a blurred mip bends the normal (map ~ -0.7 tx, so
// grad(map) gains -0.7 grad(tx)), and tx minus its blur stands in for the
// Laplacian curve() measures. Texture taps only, no field evaluation.
//
// Globals (MCChunkManager.PublishBiomeShadingGlobals): _PCanTex organic albedo,
// _PCanPebble pebbles, _PCanPebbleD / _PCanOrgD their baked derivatives,
// _PCanParams = (metres per shader unit, base height, 1 / organic tile m, 0),
// _PCanShade = (pebble normal, organic bump, crevice, 0).

TEXTURE2D(_PCanTex);     SAMPLER(sampler_PCanTex);
TEXTURE2D(_PCanPebble);  SAMPLER(sampler_PCanPebble);
TEXTURE2D(_PCanPebbleD); SAMPLER(sampler_PCanPebbleD);
TEXTURE2D(_PCanOrgD);    SAMPLER(sampler_PCanOrgD);
float4 _PCanParams;
float4 _PCanShade;

void ShadePebbleCanyon(float3 positionWS, float3 n, float localHeight, half weight,
                       inout half3 albedo, inout half3 tnX, inout half3 tnY, inout half3 tnZ)
{
    float s = max(_PCanParams.x, 0.01);
    float3 U = positionWS / s;                                  // shader units

    // Shane's tri-planar weights: n^2, normalised
    float3 w2 = max(n * n, 0.001);
    w2 /= (w2.x + w2.y + w2.z);

    // --- organic texture: albedo and bump (doBumpMap) ---
    float3 p = positionWS * _PCanParams.z;                      // = U / 6
    half3 t = SAMPLE_TEXTURE2D(_PCanTex, sampler_PCanTex, p.zy).rgb * (half)w2.x
            + SAMPLE_TEXTURE2D(_PCanTex, sampler_PCanTex, p.xz).rgb * (half)w2.y
            + SAMPLE_TEXTURE2D(_PCanTex, sampler_PCanTex, p.xy).rgb * (half)w2.z;
    t = pow(max(t, 0.0h), 1.0h / 2.2h);                         // the raw (sRGB) values Shane reads
    // baked d(grey)/duv per texel (+0.5); x1024 per uv unit, x .007 bumpfactor
    float ob = 1024.0 * 0.007 * _PCanShade.y;
    float2 gX = (SAMPLE_TEXTURE2D(_PCanOrgD, sampler_PCanOrgD, p.zy).rg - 0.5) * ob;
    float2 gY = (SAMPLE_TEXTURE2D(_PCanOrgD, sampler_PCanOrgD, p.xz).rg - 0.5) * ob;
    float2 gZ = (SAMPLE_TEXTURE2D(_PCanOrgD, sampler_PCanOrgD, p.xy).rg - 0.5) * ob;
    // world gradient of the tri-planar grey (each plane's uv axes are world axes)
    float3 gOrg = float3(gY.x * w2.y + gZ.x * w2.z, gX.y * w2.x + gZ.y * w2.z, gX.x * w2.x + gY.y * w2.y);

    // --- pebbles at full resolution (map's tx = pebbles(x/16 + x/80, z/16 + y/80)) ---
    float2 uvP = float2(U.x * 0.075, U.z * 0.0625 + U.y * 0.0125);
    half tx  = SAMPLE_TEXTURE2D(_PCanPebble, sampler_PCanPebble, uvP).r;
    half txB = SAMPLE_TEXTURE2D_BIAS(_PCanPebble, sampler_PCanPebble, uvP, 2.0).r;
    float2 dP  = SAMPLE_TEXTURE2D(_PCanPebbleD, sampler_PCanPebbleD, uvP).rg;
    float2 dPB = SAMPLE_TEXTURE2D_BIAS(_PCanPebbleD, sampler_PCanPebbleD, uvP, 2.0).rg;
    float2 dHi = (dP - dPB) * (512.0 / 8.0);                    // d tx / duv, detail the mesh lacks
    float3 gTx = float3(dHi.x * 0.075, dHi.y * 0.0125, dHi.y * 0.0625);   // d tx / dU

    // normal offset (world): grad(map) = ... - 0.7 grad(tx); Shane adds the bump gradient
    float3 g = -_PCanShade.x * gTx + gOrg;
    g -= n * dot(n, g);
    half3 hw = (half3)weight;
    tnX += half3((half)g.z, (half)g.y, 1.0h) * hw;
    tnY += half3((half)g.x, (half)g.z, 1.0h) * hw;
    tnZ += half3((half)g.x, (half)g.y, 1.0h) * hw;

    // --- colour ---
    float yU = (localHeight - _PCanParams.y) / s;
    half3 c = clamp(lerp(half3(0.8h, 0.5h, 0.3h), half3(0.5h, 0.25h, 0.125h), (half)((yU + 1.0) * 0.15)),
                    half3(0.5h, 0.25h, 0.125h), half3(1.0h, 1.0h, 1.0h));
    half3 col = smoothstep(-0.5h, 1.0h, t) * (c + 0.25h);
    col = pow(saturate(col), 1.5h);
    // curve(): tx above its blur = convex pebble top, below = crevice
    half curv = saturate(0.5h + (half)(6.0 * _PCanShade.z) * (tx - txB));
    curv = smoothstep(0.0h, 0.7h, curv * 0.9h + 0.1h);
    col *= half3(curv, curv * 0.95h, curv * 0.85h);
    col = pow(saturate(col), 0.75h);                            // Shane's final gamma
    albedo += pow(col, 2.2h) * weight;                          // sRGB -> linear albedo
}

#endif

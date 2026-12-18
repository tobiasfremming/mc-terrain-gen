// The fragment output of a URP "DepthNormals" pass (include after URP Core.hlsl).
//
// Why every opaque shader here needs that pass: the project's renderer runs SSAO from depth + normals
// (PC_Renderer, ScreenSpaceAmbientOcclusion Source = DepthNormals), and URP then builds _CameraDepthTexture
// from its DepthNormals prepass instead of copying the depth buffer. A shader without a DepthNormals pass is
// missing from _CameraDepthTexture entirely: water then sees no ground under it (opaque from above, the
// underwater fog runs to the far plane) and SSAO ignores it. Pair it with `#pragma multi_compile_fragment _
// _GBUFFER_NORMALS_OCT`. Same encoding as URP's own DepthNormalsPass / Creature.shader.
#ifndef MC_DEPTH_NORMALS_OUT_INCLUDED
#define MC_DEPTH_NORMALS_OUT_INCLUDED

half4 MC_DepthNormalsOut(float3 normalWS)
{
#if defined(_GBUFFER_NORMALS_OCT)
    float3 n = normalize(normalWS);
    float2 oct = PackNormalOctQuadEncode(n);
    return half4(PackFloat2To888(saturate(oct * 0.5 + 0.5)), 0.0);
#else
    return half4(NormalizeNormalPerPixel(normalWS), 0.0);
#endif
}

#endif

// The terrain's vertex input, shared by every SandTerrain pass (include after URP Core.hlsl).
//
// MC_TERRAIN_PULLED (#pragma multi_compile_local_vertex _ MC_TERRAIN_PULLED, set on MCChunkManager's pulled
// material): the vertex is loaded from the shared arena (Scripts/MarchingCubes/TerrainArena.cs) by SV_VertexID, an
// absolute arena vertex index, and the chunk's origin by the indirect command's index. Inputs: TerrainDrawList.cs.
// Without it: a Mesh, as before (edit mode, CaveDripstones, the shade tests, pulling off).
//
// MC_TerrainPositionWS is the ONE position function. Depth priming draws the Forward pass with ZTest Equal against
// the DepthNormals prepass, so all passes must give bit-identical positions: go through it, and keep the world and
// clip positions `precise` in the vertex shader. Tools~/ShaderParity/shader_parity.py SandTerrain checks both variants.
#ifndef MC_TERRAIN_VERTEX_FETCH_INCLUDED
#define MC_TERRAIN_VERTEX_FETCH_INCLUDED

#include "Sky/SnowDepth.hlsl"

struct MC_TerrainInput
{
#if defined(MC_TERRAIN_PULLED)
    uint vid : SV_VertexID;
#else
    float4 positionOS : POSITION;
    float3 normalOS   : NORMAL;
    float4 color      : COLOR;
#endif
};

struct MC_TerrainVertex
{
    float3 positionOS;   // chunk-local
    float3 normalOS;
    float4 color;        // A = baked AO. RGB still carry the old biome weights for the grass scatter (transitional, see BIOME_SHADING.md).
};

#if defined(MC_TERRAIN_PULLED)
#include "UnityIndirect.cginc"

#define MC_TERRAIN_VERTEX_STRIDE 40   // position 12, normal 12, colour 16 (MarchingChunk.kVertexLayout)

// Outside any material CBUFFER, and only in this variant: the mesh variant stays SRP-batcher compatible.
ByteAddressBuffer _TerrainVerts;
StructuredBuffer<float4> _TerrainChunkOrigin;   // per command: xyz origin, w level
uint _TerrainCommandBase;
#endif

MC_TerrainVertex MC_FetchTerrainVertex(MC_TerrainInput i)
{
    MC_TerrainVertex v;
#if defined(MC_TERRAIN_PULLED)
    uint at = i.vid * MC_TERRAIN_VERTEX_STRIDE;
    v.positionOS = asfloat(_TerrainVerts.Load3(at));
    v.normalOS   = asfloat(_TerrainVerts.Load3(at + 12));
    v.color      = asfloat(_TerrainVerts.Load4(at + 24));
#else
    v.positionOS = i.positionOS.xyz;
    v.normalOS   = i.normalOS;
    v.color      = i.color;
#endif
    return v;
}

// The chunk's world origin.
float3 MC_TerrainOrigin()
{
#if defined(MC_TERRAIN_PULLED)
    return _TerrainChunkOrigin[GetCommandID(0) + _TerrainCommandBase].xyz;
#else
    return UNITY_MATRIX_M._m03_m13_m23;
#endif
}

// The vertex relative to MC_TerrainOrigin, in world axes.
float3 MC_TerrainOffsetWS(MC_TerrainVertex v)
{
#if defined(MC_TERRAIN_PULLED)
    return v.positionOS;   // chunks are translation-only
#else
    return mul((float3x3)UNITY_MATRIX_M, v.positionOS);   // the shade tests draw rotated quads
#endif
}

float3 MC_TerrainPositionWS(MC_TerrainVertex v)
{
#if defined(MC_TERRAIN_PULLED)
    precise float3 positionWS = MC_TerrainOrigin() + v.positionOS;
#else
    precise float3 positionWS = TransformObjectToWorld(v.positionOS);
#endif
    // deep snow is a layer (SNOW.md); under rock (color g: how dark, CaveLight.hlsl) there is none
    [branch] if (_SnowHere.w > 0.0) positionWS.y += SnowRaise(positionWS, _WorldSpaceCameraPos.xz) * saturate(1.0 - 4.0 * v.color.g);
    return positionWS;
}

float3 MC_TerrainNormalWS(MC_TerrainVertex v)
{
#if defined(MC_TERRAIN_PULLED)
    return v.normalOS;   // chunks are translation-only; unit length from the mesher
#else
    return TransformObjectToWorldNormal(v.normalOS);
#endif
}

#endif

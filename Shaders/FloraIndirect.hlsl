#ifndef MC_FLORA_INDIRECT_INCLUDED
#define MC_FLORA_INDIRECT_INCLUDED

// GPU-driven flora (Plant, Rock, Plant Impostor): the procedural-instancing path.
//
// Each pass declares
//     #pragma multi_compile_instancing
//     #pragma instancing_options procedural:FloraSetup
// which gives three variants: none, INSTANCING_ON (Graphics.RenderMeshInstanced,
// the CPU fallback, unchanged) and PROCEDURAL_INSTANCING_ON (Graphics.RenderMeshIndirect
// from PlantScatter's GPU path). In the procedural variant UNITY_SETUP_INSTANCE_ID
// calls FloraSetup(), which loads this instance's matrix from the flora pool and
// writes it into unity_ObjectToWorld / unity_WorldToObject (what UNITY_MATRIX_M and
// UNITY_MATRIX_I_M are when only procedural instancing is on), so the passes'
// own TransformObjectTo* code runs untouched.
//
// Per draw (PlantScatter.GpuDraw, a MaterialPropertyBlock per bucket):
//   _FloraInstances      FloraGpuPool.Instances (stride 56)
//   _FloraVisible        FloraGpuCuller.Visible: pool indices grouped by bucket
//   _FloraBucketOffsets  FloraGpuCuller.BucketOffsets: where each bucket's range starts
//   _FloraBucket         this draw's bucket (species, variant, LOD)
// The args' startInstance is always 0, so instance i of the draw is
// _FloraVisible[_FloraBucketOffsets[_FloraBucket] + i].
//
// Include after Core.hlsl (needs unity_InstanceID and the UnityPerDraw matrices).

#if defined(UNITY_PROCEDURAL_INSTANCING_ENABLED)

// Must match FloraGpuPool.FloraInstance and FloraCull.compute (three float4 rows,
// NOT a float3x4 member: its packing depends on compiler flags).
struct FloraInstance
{
    float4 row0;
    float4 row1;
    float4 row2;
    uint speciesVariant;
    float radius;
};

StructuredBuffer<FloraInstance> _FloraInstances;
StructuredBuffer<uint> _FloraVisible;
StructuredBuffer<uint> _FloraBucketOffsets;
uint _FloraBucket;

void FloraSetup()
{
    // unity_InstanceID = SV_InstanceID + unity_BaseInstanceID. Subtracting the base
    // leaves the raw draw-local index whatever Unity binds there for an indirect
    // draw; with startInstance 0 that is the instance's index in the bucket on
    // every API (D3D11 excludes the start instance from SV_InstanceID, Vulkan
    // includes it -- the reason the args never use one).
    uint local = unity_InstanceID - (uint)unity_BaseInstanceID;
    FloraInstance f = _FloraInstances[_FloraVisible[_FloraBucketOffsets[_FloraBucket] + local]];

    float3 a = f.row0.xyz, b = f.row1.xyz, c = f.row2.xyz;
    float3 t = float3(f.row0.w, f.row1.w, f.row2.w);
    unity_ObjectToWorld = float4x4(f.row0, f.row1, f.row2, float4(0.0, 0.0, 0.0, 1.0));

    // Affine inverse, no loops: for a 3x3 with rows a, b, c the inverse's columns
    // are cross(b, c), cross(c, a), cross(a, b) over the determinant. Handles the
    // scatter's non-uniform scale exactly (normals go through UNITY_MATRIX_I_M).
    float3 c0 = cross(b, c), c1 = cross(c, a), c2 = cross(a, b);
    float invDet = 1.0 / dot(a, c0);
    float3x3 inv = transpose(float3x3(c0, c1, c2)) * invDet;
    float3 it = -mul(inv, t);
    unity_WorldToObject = float4x4(float4(inv[0], it.x), float4(inv[1], it.y), float4(inv[2], it.z), float4(0.0, 0.0, 0.0, 1.0));
}

// The fragment stages here read nothing per instance, so the procedural variant
// skips the per-pixel FloraSetup (three buffer loads per pixel); the classic
// instanced variant keeps its UNITY_SETUP_INSTANCE_ID exactly as before.
#define FLORA_SETUP_FRAGMENT_INSTANCE_ID(input)
#else
#define FLORA_SETUP_FRAGMENT_INSTANCE_ID(input) UNITY_SETUP_INSTANCE_ID(input)
#endif

#endif // MC_FLORA_INDIRECT_INCLUDED

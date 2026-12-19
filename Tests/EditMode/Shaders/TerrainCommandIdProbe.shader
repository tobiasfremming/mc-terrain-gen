// Vertex pulling, Task 4 probe (TerrainDrawProbeTests): what GetCommandID(0)
// returns inside Graphics.RenderPrimitivesIndexedIndirect(..., commandCount,
// startCommand) on this platform. Each command draws one quad over one pixel
// column of a 4x1 RFloat target; the column comes from the quad's own vertices
// (_ProbeVerts, clip space, pulled by SV_VertexID), never from the id. The
// pixel stores GetCommandID(0) + _TerrainCommandBase, exactly what the
// terrain's MC_TERRAIN_PULLED vertex fetch indexes _TerrainChunkOrigin with.
//
// Transparent queue, ZTest Always: depth priming (ZTest Equal against a
// prepass this shader has no pass for) only touches opaque draws.
Shader "Hidden/MarchingCubes/Tests/CommandIdProbe"
{
    SubShader
    {
        Tags { "RenderType" = "Transparent" "Queue" = "Transparent" "RenderPipeline" = "UniversalPipeline" }
        Pass
        {
            Tags { "LightMode" = "UniversalForward" }
            Cull Off ZWrite Off ZTest Always Blend Off
            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment Frag
            #include "UnityIndirect.cginc"

            StructuredBuffer<float4> _ProbeVerts;
            uint _TerrainCommandBase;

            struct V
            {
                float4 pos : SV_POSITION;
                nointerpolation uint id : TEXCOORD0;
            };

            V Vert(uint vid : SV_VertexID)
            {
                V o;
                o.pos = _ProbeVerts[vid];
                o.id = GetCommandID(0) + _TerrainCommandBase;
                return o;
            }

            float Frag(V i) : SV_Target
            {
                return (float)i.id;
            }
            ENDHLSL
        }
    }
}

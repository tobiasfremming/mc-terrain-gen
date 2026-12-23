// Editor-only: renders one plant mesh into an impostor atlas frame.
//
// Drawn through a CommandBuffer by PlantPrototypeBaker, never by a camera, so
// it deliberately uses the classic CG path: no per-camera URP constants are
// set up in that context, and UnityObjectToClipPos only needs the matrices
// the command buffer itself provides.
//
// Flat colour per submesh (the same _BaseColor the runtime bark/leaf material
// uses, so the card matches the mesh it replaces) with a mild form term from a
// fixed light in the plant's own space. abs() on the dot because leaf cards
// are single quads facing random ways; a canopy half in black is wrong.
Shader "Hidden/MarchingCubes/Plant Impostor Bake"
{
    Properties
    {
        _Color ("Color", Color) = (1, 1, 1, 1)
        _LightDir ("Light direction (object space)", Vector) = (0.4, 1, 0.3, 0)
        _Ambient ("Ambient", Range(0, 1)) = 0.55
    }
    SubShader
    {
        Tags { "RenderType" = "Opaque" }
        Cull Off
        ZWrite On
        ZTest LEqual

        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"
            #include "PlantColor.hlsl"

            fixed4 _Color;
            float4 _LightDir;
            float _Ambient;

            struct appdata
            {
                float4 vertex : POSITION;
                float3 normal : NORMAL;
                fixed4 color : COLOR;
            };

            struct v2f
            {
                float4 pos : SV_POSITION;
                float3 n : TEXCOORD0;
                fixed4 col : COLOR;
            };

            v2f vert(appdata v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.n = v.normal;
                o.col = v.color;
                return o;
            }

            fixed4 frag(v2f i) : SV_Target
            {
                float nl = abs(dot(normalize(i.n), normalize(_LightDir.xyz)));
                float s = _Ambient + (1.0 - _Ambient) * nl;
                // vertex alpha is the non-emission mask (see MarchingCubes/Plant):
                // emissive parts bake at full brightness instead of being shaded.
                float lit = lerp(1.0, s, i.col.a);
                // vertex rgb is sRGB as authored: decode once, exactly as the mesh
                // shader does, so the card matches the mesh it replaces
                return fixed4(_Color.rgb * PlantVertexAlbedo(i.col.rgb) * lit, 1.0);
            }
            ENDCG
        }

        // How much of it carries snow: the leaf's share in SkySnowThin (Sky/SkyWet.hlsl) for the side the picture shows. What glows carries none.
        Pass
        {
            Name "Snow"
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"
            float4 _ViewDir;    // from the plant to the picture's eye
            struct v2f { float4 pos : SV_POSITION; float3 n : TEXCOORD0; fixed4 col : COLOR; };
            v2f vert(float4 vertex : POSITION, float3 normal : NORMAL, fixed4 color : COLOR)
            {
                v2f o; o.pos = UnityObjectToClipPos(vertex); o.n = normal; o.col = color; return o;
            }
            float4 frag(v2f i) : SV_Target
            {
                float3 n = normalize(i.n);
                float up = dot(n, _ViewDir.xyz) < 0.0 ? -n.y : n.y;
                return float4((smoothstep(0.05, 0.60, up) * saturate(10.0 * i.col.a)).xxx, 1.0);
            }
            ENDCG
        }
    }
}

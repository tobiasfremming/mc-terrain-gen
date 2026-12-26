// Procedural hazel shrub (procedural shrub plan, Task 3). Two variants of one shader:
//   bark (no keyword, Materials/ShrubBark.mat)   the ShrubBuild bark mesh, drawn with Graphics.RenderMesh; every vertex
//              moves with its segment's composed wind frame (UV1 = segment id, t): pivot + nlerp(q0, q1, t) (x - pivot),
//              so a fork's sunk start ring (t = 0) moves exactly with its parent and no gap opens in any wind
//   _SHRUB_LEAF (Materials/ShrubLeaf.mat)        procedural leaves, Graphics.RenderPrimitivesIndexedIndirect, no mesh:
//              each instance is one 32-byte ShrubLeaf record; 18 vertices near (petiole + 5 rows of 3 across the
//              midrib + tip), 10 far (3 rows + tip), the toothed ovate outline, holes and bites cut per pixel (clip)
//
// Wind (ShrubWind.compute, ShrubCommon.hlsl): _SegFrames holds every segment's composed frame this and last frame.
// A leaf's petiole base is its twig's line point at its t, moved with the twig's frame (it never leaves the twig);
// only the body turns about that base: stream downwind / press upwind (more toward the volume's outside), flutter and
// twist about the petiole (growing outward, faster in gusts), and with distance the billboard blend.
//
// Shading (hand-lit like Grass.shader: wrap diffuse, SH ambient, main-light shadows, GGX on low-gloss surfaces):
//   bark     the Bark_Hazel set in metres (UV0 / _BarkTile; the girth seam blended with tex(x - girth)), tinted toward
//            hazel grey-brown (_BarkTint, the pale grey-green scan desaturated first), twigs toward _YoungBarkTint;
//            mask R roughness, G AO; matte (roughness >= 0.6, F0 0.035)
//   leaves   per-pixel normal across the midrib fold, cup, arch and sunken veins; paler, greyer underside; edge
//            yellowing and damage by hash; translucency (back-lit, veins darker); low top gloss, none beneath; inner
//            leaves of a volume darker; the shading normal blends toward the volume's ellipsoid normal (more far away)
// Passes: Forward, ShadowCaster (punctual variant), DepthOnly, DepthNormals (SSAO), MotionVectors (last frame's frames,
// volume wind and sway clock, last frame's object matrix).
//
// _SHRUB_INSTANCED (shrub GPU system plan, Task 5; Materials/ShrubBarkInstanced.mat, ShrubLeafInstanced.mat with
// _SHRUB_LEAF): the ShrubSystem path. Every draw is one indirect list of uint2 entries in _ShrubPartList (from
// _ShrubListOffset + SV_InstanceID): bark (Graphics.RenderMeshIndirect per variant and LOD) = (instance, packed LOD fade),
// leaves = (instance, local leaf). Segment / volume / leaf ids are the variant's local ones (+ its first* in the shared
// buffers), frames and volume state come from the instance's wind slot (slot x stride + id), or the rest pose without
// one; the instance's transform (position, rotation, scale; prev = now) replaces the object matrices. All of it sits
// inside #if defined(_SHRUB_INSTANCED): the '' and _SHRUB_LEAF variants compile to the same DXBC as before.
//
// _SHRUB_TUBE (shrub GPU system plan, Task 6; Materials/ShrubTube.mat; implies the _SHRUB_INSTANCED data path): the bark
// as instanced procedural tubes, Graphics.RenderPrimitivesIndexedIndirect per LOD bin with a fixed ring template (template
// index buffer per bin, ShrubTubeCpu.TemplateIndices). An entry is (instance, local tube) of a ShrubTube strand (<= 4
// segments of one axis); SV_VertexID -> (template ring, side) per _ShrubTubeBin; the ring is rebuilt from the segment
// table as SweepAxis builds it (Hermite centre, recorded seam side, RingRadius with the same lumps), every ring vertex moved
// by its own segment's frame at its t, the joint ring from the segment that ends there (bit-equal across strands). CPU
// mirror ShrubTubeCpu. The bark fragment shading is the mesh bark's (the same !_SHRUB_LEAF code).
//
// _SHRUB_PART (bramble plan 2026-12-22 Task 3; Materials/ShrubPart.mat, ShrubPartInstanced.mat with _SHRUB_INSTANCED):
// berries and flowers, one ShrubPart record per instance, 13 vertices (body octagon + stalk ribbon), listed by the leaf
// cull kernels run on the part records. A berry is a card ray-cast per pixel against a 1.2 x ellipsoid with its own
// SV_Depth (the same expression in Forward, DepthOnly, DepthNormals and MotionVectors: shader_parity compares it), lit
// with the drupelet set (Textures/Shrub/Berry_Drupelet_*: oct map, object-space normal, gloss / AO / height / sepal
// mask); a flower is a five-petal cup cut per pixel. All of it sits inside #if defined(_SHRUB_PART): the other
// variants compile to the same DXBC as before.
//
// _SHRUB_CORE (shrub shell-core plan 2026-12-22; Materials/ShrubCore.mat, ShrubCoreInstanced.mat with _SHRUB_INSTANCED):
// the volume core inside a leaf shell, one ShrubLeaf-layout core record per instance (ShrubData.Cores, ShrubCore),
// listed by the leaf cull kernels run on the core records. A lumpy lat-long ellipsoid from SV_VertexID (42 vertices
// near, 26 far); every vertex rides on its volume twig point (_ShrubCoreBind: segment, t) and moves by that segment's
// frames at t exactly as a leaf base or a bark vertex there, so the core deforms with the leaves in any wind. Shaded as
// shadowed interior foliage (the leaf colours darkened, AO toward its underside, leaf-noise breakup, no translucency or
// gloss), its outline cut into leafy cells (the same clip in every camera pass; the ShadowCaster cuts its own, seen from
// the light). Past the takeover band (_ShrubCoreFade) it grows toward the whole volume and lightens: it then stands for
// the volume alone. All of it sits inside #if defined(_SHRUB_CORE): the other variants compile to the same DXBC.
//
// _SHRUB_DRYWOOD (GPU trees plan 2026-12-23 Task 6; Materials/TreeBark.mat, TreeBarkInstanced.mat with _SHRUB_INSTANCED):
// tree bark. The mesh bark's UV1.w is the damage d (ShrubDamage: >= 0.5 dry wood, 0.15..0.5 the callus lip): Forward
// blends the bark into bare dry wood where d + 0.3 (bark height - 0.5) >= 0.5 (the edge follows the bark plates), the dry
// wood's colour a per-tree tint between silver-grey, orange-gold and reddish (_DryTint*, the hue from the ShrubSystem
// instance hash or the renderer's _ShrubDryHue), its grain the Wood_Dry scan's luminance with more contrast, in the same
// UV0 as the bark (it follows the twist); the callus lip a lighter, smoother rolled-bark crown with a dark crease at the
// dry edge. DepthNormals blends the normals the same way. The bark seam blend reads the seam coordinate U - the ring's
// low-end U (UV0.w; a broken end's cap -1 - lowU), so bark that follows the twist (gnarlTwistBark) stays seamless; uv.w
// carries it, the young tint reads the level from dbg.y. Positions untouched. The tube variant (_SHRUB_TUBE) shades a
// dead strand segment (ShrubTube.pad: unorm8 dry share per segment) with the same tints, untextured (far wood).
// All of it sits inside #if defined(_SHRUB_DRYWOOD) / SHRUB_DRY: the '' and _SHRUB_LEAF variants compile to the same DXBC.
// Every dry blend is x _ShrubDryLook.w (1 only when ShrubLook.SetTree sets a dry set): a species without one draws none.
//
// _SHRUB_TREELEAF (GPU trees plan 2026-12-23 Task 7; Materials/TreeLeaf.mat, TreeLeafInstanced.mat with _SHRUB_INSTANCED;
// defines _SHRUB_LEAF, so it is the leaf path with two shapes picked by _ShrubTreeLeaf.x, a uniform set per renderer /
// system by ShrubLook.SetTree): 0 lobed (oak) = the hazel strip and envelope with rounded lobes cut inward (w(y) x
// (1 - depth x sinus(y, lobes)), so the strip and the cull sphere still hold it), veins out to the lobes; 1 needle card
// (pine) = the same vertex ids (near 0..17, far 32..41, ShrubRenderer's index counts) as a flat card from the twig
// (ShrubCardVertexXY: 5 / 3 rows, x = +-aspect / 2, the petiole pair and the tip collapsed), cut by the alpha of
// _NeedleCard (its own sampler, read in every pass: the same clip in ShrubLeafSurface), tinted by the leaf colours,
// lit mostly by the volume's normal. Card code maps only ids < 64 (a near-only real-needle strip range >= 64 can come
// later). The uniforms sit outside UnityPerMaterial inside #if defined(_SHRUB_TREELEAF): the other variants compile
// to the same DXBC. Shape 2 (Task 7b) = a clump card (ShrubData.Cards, its own list): a square on the same ids, centred
// on its record's rest centre carried by its twig point (the ShrubPart rule), in the pad's tangent plane turned toward
// the eye by distance (_ShrubClump.xy), bent back onto the hull, cut by one of _ClusterCard's 4 x 2 cells (hash, mirror
// bit; its own sampler, read in every pass), lit by the pad normal mixed with the crown's (_ShrubClump.w), with AO from
// its depth in the pad and the crown and the underside (_ShrubClump.z).
Shader "MarchingCubes/Shrub"
{
    Properties
    {
        [Enum(UnityEngine.Rendering.CullMode)] _Cull ("Cull (bark Back, leaves Off)", Float) = 2
        _BarkAlbedo ("Bark albedo (sRGB)", 2D) = "white" {}
        [Normal] _BarkNormal ("Bark normal (GL)", 2D) = "bump" {}
        _BarkMask ("Bark mask (R rough, G AO, B height; linear)", 2D) = "white" {}
        _BarkNormalScale ("Bark normal strength", Range(0, 2)) = 1
        _BarkTile ("Bark tile (m)", Float) = 0.22
        _BarkTint ("Bark tint", Color) = (0.78, 0.70, 0.62, 1)
        _YoungBarkTint ("Young twig tint", Color) = (0.55, 0.48, 0.30, 1)
        _BarkDesaturate ("Bark scan desaturation before the tint", Range(0, 1)) = 0.55
        _BarkSpecular ("Bark specular", Range(0, 1)) = 0.35
        _LeafTop ("Leaf top", Color) = (0.20, 0.33, 0.09, 1)
        _LeafUnder ("Leaf underside", Color) = (0.38, 0.47, 0.24, 1)
        _LeafAutumn ("Leaf yellowing", Color) = (0.62, 0.52, 0.16, 1)
        _Translucency ("Translucency", Range(0, 1)) = 0.55
        _YellowFrac ("Yellowing leaves (fraction)", Range(0, 1)) = 0.18
        _DamageFrac ("Damaged leaves (fraction)", Range(0, 1)) = 0.12
        _WidthRatio ("Blade width / length", Range(0.3, 1.2)) = 0.82
        _Teeth ("Teeth per edge", Range(0, 30)) = 14
        _LeafGloss ("Leaf top smoothness", Range(0, 1)) = 0.5
        _LeafSpecular ("Leaf specular", Range(0, 2)) = 0.6
        _Wrap ("Wrap lighting", Range(0, 1)) = 0.3
        _AmbientFloor ("Ambient floor", Range(0, 1)) = 0.06
        _VolumeNormalNear ("Volume normal blend near", Range(0, 1)) = 0.25
        _VolumeNormalFar ("Volume normal blend far", Range(0, 1)) = 0.8
        _BillboardMax ("Billboard blend far", Range(0, 1)) = 0.75
        _InnerShade ("Inner leaf darkening", Range(0, 1)) = 0.5
        // _SHRUB_PART (berries and flowers; outside UnityPerMaterial, so the other variants' constant buffers are unchanged)
        _BerryAlbedo ("Berry albedo (oct map, sRGB, clamp)", 2D) = "grey" {}
        _BerryNormal ("Berry normal (OBJECT space in the berry frame, linear, Default type)", 2D) = "grey" {}
        _BerryMask ("Berry mask (R gloss, G AO, B height, A sepal; linear)", 2D) = "white" {}
        // _SHRUB_DRYWOOD (tree dry wood; outside UnityPerMaterial; tints and knobs come from ShrubLook.SetTree)
        _DryAlbedo ("Dry wood albedo (sRGB; luminance = grain)", 2D) = "grey" {}
        [Normal] _DryNormal ("Dry wood normal (GL)", 2D) = "bump" {}
        _DryMask ("Dry wood mask (R rough, G AO, B height; linear)", 2D) = "white" {}
        // _SHRUB_TREELEAF (tree leaves; outside UnityPerMaterial; the shape uniforms come from ShrubLook.SetTree)
        _NeedleCard ("Needle card (RGBA: grey detail, a coverage; v 0 at the twig; clamp)", 2D) = "white" {}
        _ClusterCard ("Clump card atlas (4 x 2 cells; RGBA: grey detail + leaf shade, a coverage; clamp)", 2D) = "white" {}
    }

    SubShader
    {
        // AlwaysRenderMotionVectors: the shrub moves in the wind while its draw matrix stays put
        Tags { "RenderType" = "Opaque" "Queue" = "Geometry" "RenderPipeline" = "UniversalPipeline" "AlwaysRenderMotionVectors" = "true" }
        Cull [_Cull]

        HLSLINCLUDE
        #if defined(_SHRUB_TUBE) && !defined(_SHRUB_INSTANCED)
        #define _SHRUB_INSTANCED   // the tubes read the ShrubSystem buffers like the instanced mesh bark
        #endif
        #if defined(_SHRUB_DRYWOOD) || defined(_SHRUB_TUBE)
        #define SHRUB_DRY 1        // dry wood: textured on the tree mesh bark, the tint alone on tube strands
        #endif
        #if defined(_SHRUB_TREELEAF) && !defined(_SHRUB_LEAF)
        #define _SHRUB_LEAF        // tree leaves (lobed, needle card) are the leaf path with a second shape
        #endif
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        #include "Compute/WindCommon.hlsl"
        #include "Compute/ShrubCommon.hlsl"
        #include "Compute/ShrubSnowDroop.hlsl"   // Task 7k fix round 1: the far trees' drooped rest poses (pure functions)
        #include "AntiAliasing.hlsl"

        CBUFFER_START(UnityPerMaterial)
        float _Cull;
        float4 _BarkAlbedo_ST;
        float4 _BarkNormal_ST;
        float4 _BarkMask_ST;
        half _BarkNormalScale;
        float _BarkTile;
        half4 _BarkTint;
        half4 _YoungBarkTint;
        half _BarkDesaturate;
        half _BarkSpecular;
        half4 _LeafTop;
        half4 _LeafUnder;
        half4 _LeafAutumn;
        half _Translucency;
        half _YellowFrac;
        half _DamageFrac;
        float _WidthRatio;
        float _Teeth;
        half _LeafGloss;
        half _LeafSpecular;
        half _Wrap;
        half _AmbientFloor;
        half _VolumeNormalNear;
        half _VolumeNormalFar;
        half _BillboardMax;
        half _InnerShade;
        CBUFFER_END

        // Per shrub (ShrubRenderer's property block).
        StructuredBuffer<ShrubSegment> _Segments;
        StructuredBuffer<ShrubSegFrame> _SegFrames;
        StructuredBuffer<ShrubLeafVolume> _Volumes;
        StructuredBuffer<ShrubVolState> _VolState;
        StructuredBuffer<ShrubLeaf> _Leaves;
        StructuredBuffer<uint> _VisibleLeaves;   // near list, far list, shadow-caster list (ShrubWind.compute CSLeafCull)
        uint _ShrubLeafCount;
        uint _ShrubLeafRegion;   // this draw's list: 0 near, N far, 2N shadow casters (ShrubRenderer, per draw)
        float4 _ShrubLodFade;    // bark LOD cross-fade, per draw: x f, y 0 off / 1 keep where dither < f / 2 keep where dither >= f
        float4x4 _ShrubO2W;
        float4x4 _ShrubO2WPrev;
        float4 _ShrubEye;     // xyz the eye the leaf cull used (world): thinning, LOD and billboard agree in every pass
        float4 _ShrubEyeObj;  // xyz the same eye in object space
        float4 _ShrubThin;    // ShrubKeepFraction: x start, y end, z LOD distance, w keep fraction at the end
        float4 _ShrubShade;   // x far-shading start (m), y end (m), z billboard start (m), w billboard end (m)
        float _ShrubDebug;    // 0 off, 1 branch level colours, 2 wind response (heat)

    #if defined(SHRUB_DRY)
        // Tree dry wood (GPU trees plan Task 6; ShrubLook.SetTree per renderer / system, outside UnityPerMaterial).
        half4 _DryTint;         // silver-grey weathered deadwood (the mean dry-wood colour)
        half4 _DryTintGold;     // orange-gold (younger exposure)
        half4 _DryTintRed;      // reddish (freshly stripped)
        float4 _ShrubDryWood;   // x tile (m), y callus crease darken, z dry normal scale, w dark-hole darkening (ShrubSpecies.holeDarken; 0 off)
        float4 _ShrubDryLook;   // x per-tree tint jitter, y grain contrast, z per-tree value jitter, w 1 dry wood on (unset 0: off)
        float _ShrubDryHue;     // ShrubRenderer: this tree's hue 0..1 (ShrubSystem: the instance hash)

        // The deadwood colour: s = 0 silver (dryTint) .. 0.6 orange-gold .. 1 reddish; the tree's hue x jitter + a local shift.
        half3 ShrubDryColour(float hue, float shift)
        {
            float s = saturate(hue * _ShrubDryLook.x + shift);
            half3 c = lerp(lerp(_DryTint.rgb, _DryTintGold.rgb, (half)saturate(s * (1.0 / 0.6))), _DryTintRed.rgb, (half)saturate((s - 0.6) * (1.0 / 0.4)));
            return c * (half)(1.0 + _ShrubDryLook.z * (frac(hue * 7.31 + 0.37) * 2.0 - 1.0));
        }
    #endif
    #if defined(_SHRUB_DRYWOOD)
        // Task 7i (ShrubLook.SetWood; outside UnityPerMaterial, 0 when the species sets none = off / the Task 3e blend):
        float4 _ShrubBarkDisp;   // x amplitude (m), y fade start (m), z 1 / fade length, w the finest height mip
        float4 _ShrubBarkDisp2;  // x min radius (m)
        float4 _ShrubJointBark;  // x joint bark height contrast (0 = 0.6), y edge softness (0 = 0.2)
        float4 _ShrubBarkPom;    // x furrow depth (m; 0 = off), y fade start (m), z 1 / fade length, w steps (Forward only)
        float4 _ShrubBarkPom2;   // x furrow self-shadow strength, y the height's gradient scale (2^furrow width mips)
        // the bark mask (B = height) is read in every pass's vertex function by the displacement (an inline sampler: no
        // pass is left with a sampler whose texture was stripped)
        TEXTURE2D(_BarkMask);
    #endif

    #if defined(_SHRUB_TREELEAF)
        // Tree leaves (GPU trees plan Task 7; ShrubLook.SetTree per renderer / system, outside UnityPerMaterial).
        float4 _ShrubTreeLeaf;   // x kind 0 lobed / 1 needle card, y lobes per side, z lobe depth, w card aspect (width / length)
        TEXTURE2D(_NeedleCard); SAMPLER(sampler_NeedleCard);   // read in every pass (the alpha clip), so the sampler always has its texture
        #define SHRUB_CARD_LUMA 0.225   // the card's mean rgb (linear) under its alpha: / this brings it to the leaf tint
        // Clump cards (shape 2, Task 7b; ShrubLook.SetClump on the card draws' blocks)
        TEXTURE2D(_ClusterCard); SAMPLER(sampler_ClusterCard);   // read in every pass (the alpha clip)
        float4 _ShrubClump;          // x facing near, y facing far (toward the eye, over the billboard distances), z underside AO, w crown blend
        float4 _ShrubCrownCentre;    // ShrubRenderer: the crown box (object space); ShrubSystem reads the card variant's rest box
        float4 _ShrubCrownExtents;
        // Task 7c: x 1 = the loose leaves ride a rest offset from their twig (the merged crown's leaves: ShrubData.LeafOffsets),
        // y 1 = the cards are the merged crown's (their rest normal IS the blurred crown normal, the crown AO baked in hash
        // bits 4-9), z the frond fold (in frond widths), w unused. ShrubLook.SetTree / SetClump (0 = the old paths).
        float4 _ShrubCrown;
        #define SHRUB_CLUMP_VB 0.85      // a clump card is lit mostly by the mass normal (pad + crown)
        #define SHRUB_FROND_ASPECT 0.5   // = ShrubLeafShapes.FrondAspect (frond width / length)
        #define SHRUB_FROND_REACH 1.0307764   // = ShrubLeafShapes.FrondReach
        #define SHRUB_CLUMP_TEXELS 512.0 // atlas texels across a card (one cell)
        // Task 7h (ShrubLook.SetTree; 0 = the old shading and foliage motion): x crown normal blend, y puffiness, z local
        // (toward the pad's attach point), w foliage wind calm; the crown-normal centre per volume (ShrubData.VolumeLobes)
        float4 _ShrubCrownNormal;
        StructuredBuffer<float4> _ShrubLobes;
        // Task 7j cloud clumps (ShrubLook.SetTree; 0 = off): x 1 = a frond / twig card's AO is its baked clump AO (hash bits
        // 10-15: depth into its clump x the foliage above it), y how much that AO dims the sun, z the sun-side rim
        float4 _ShrubCloud;
        // Large leaves (ShrubSpecies.leafOutline; ShrubLook.SetTree; 0 = off): x outline 1 heart / 2 split (monstera) / 3 paddle
        // (banana) / 4 fan, y how far the blade curls over from base to tip (radians, any lobed or narrow leaf), z how much of it
        // is cut or torn 0..1, w how pale its veins are over the common leaf's
        float4 _ShrubBig;
    #endif

    #if defined(_SHRUB_INSTANCED)
        // ShrubSystem (one property block per draw): the shared variant buffers above (_Segments, _Volumes, _Leaves
        // concatenated; _SegFrames / _VolState = the wind slot pools) plus these.
        StructuredBuffer<ShrubVariant> _ShrubVariants;
        StructuredBuffer<ShrubInstance> _ShrubInstances;
        StructuredBuffer<uint2> _ShrubPartList;   // ShrubSystem.compute's lists (bark: instance, fade; leaf: instance, leaf)
        uint _ShrubListOffset;                    // this draw's list in it
        uint _ShrubSegStride;                     // wind slot strides (ShrubSystemCpu.Packed)
        uint _ShrubVolStride;

        // The instance this vertex belongs to (ShrubBindInstance, first thing in ShrubBuildVertex).
        static ShrubInstance s_ShrubInst;
        static ShrubVariant s_ShrubVar;

        // Far trees under snow (GPU trees plan Task 7k fix round 1; = ShrubSystem.compute's ShrubFarBind / ShrubFarFrame):
        // a slotless instance draws its variant's drooped rest pose: level 4 of _ShrubSnowPose (built at the global) for a
        // tree on the global, else the two stored levels around its own load, eased (fix round 2: ShrubSnowBook).
        // _ShrubSnowFar.x 0 (no tree has snow, or a material without it) = off: nothing below is read.
        StructuredBuffer<float4> _ShrubSnow;   // fix round 2: z the eased far load (< 0 = on the global), w its rate
        StructuredBuffer<float4> _ShrubSnowPose;
        float4 _ShrubSnowFar;   // x holds (0 = off), y the global the 4th level was built at, z total segments, w (the cull's pad)
        static uint s_ShrubFarLower, s_ShrubFarUpper;
        static float s_ShrubFarT;
        static bool s_ShrubFarOn;

        void ShrubBindInstance(uint instance)
        {
            s_ShrubInst = _ShrubInstances[instance];
            s_ShrubVar = _ShrubVariants[s_ShrubInst.variant];
            s_ShrubFarOn = false; s_ShrubFarLower = 0u; s_ShrubFarUpper = 0u; s_ShrubFarT = 0.0;
            [branch] if (_ShrubSnowFar.x > 0.0 && s_ShrubInst.windSlot == SHRUB_REST_POSE)
            {
                s_ShrubFarOn = ShrubSnowFarBindRec(_ShrubSnow[instance], _ShrubSnowFar.y, _ShrubSnowFar.x, s_ShrubFarLower, s_ShrubFarUpper, s_ShrubFarT);
            }
        }

        void ShrubFarRead(uint level, uint gseg, inout float4 q0, inout float4 q1, inout float3 pivot)
        {
            uint k = ((level - 1u) * (uint)_ShrubSnowFar.z + gseg) * 3u;
            q0 = _ShrubSnowPose[k]; q1 = _ShrubSnowPose[k + 1u]; pivot = _ShrubSnowPose[k + 2u].xyz;
        }

        // A volume's state from the slot, or at rest (no deformation, no wind) for an instance without one.
        ShrubVolState ShrubSlotVolState(uint localVolume)
        {
            ShrubVolState vs = (ShrubVolState)0;
            if (s_ShrubInst.windSlot != SHRUB_REST_POSE) vs = _VolState[s_ShrubInst.windSlot * _ShrubVolStride + localVolume];
            return vs;
        }
    #endif
    #if defined(_SHRUB_DRYWOOD) && defined(_SHRUB_INSTANCED) && defined(_SHRUB_CUT)
        // Cuts (GPU trees plan Task 7f; ShrubSystem.ReserveCut / SetSegRange): ShrubDrivenBook.CutPool records x
        // _ShrubSegStride packed ranges (ShrubCommon.hlsl ShrubCutDecode); the instance's record in flags bits 8-15.
        // Only the _SHRUB_CUT bark variant reads them (fix round 2): ShrubSystem draws the instances that hold a cut record
        // in their own bark lists with it; every other tree keeps the plain bark variant (no discard: early-Z).
        #define SHRUB_CUT_ON 1
        StructuredBuffer<uint> _ShrubCuts;
        StructuredBuffer<uint> _ShrubSegNext;   // per packed segment: the next local segment on its axis (0xFFFFFFFF none)
        // fix round 3 (the crack joint): per packed segment x 3 bark LODs (ShrubCut.RingSpans): x the smallest ring t > 0,
        // y the largest t < 0.9999 (-1 none); this draw's LOD (ShrubSystem.DrawBark, per list)
        StructuredBuffer<float2> _ShrubSegRings;
        uint _ShrubBarkLodIndex;
        // = ShrubCut.CrackJoint: segment k and the next on its axis both kept on different runs: 1 the joint ring (k's t 1)
        // goes to j's range start and the ring before it slides to k's range end, 2 it stays and j's first ring slides back
        // to j's range start, 3 / 4 move / keep without a slide (neither is possible), 0 not a crack joint
        uint ShrubCrackJoint(uint cb, uint fsc, uint k)
        {
            uint j = _ShrubSegNext[fsc + k];
            if (j == 0xFFFFFFFFu) return 0u;
            uint wk = _ShrubCuts[cb + k], wj = _ShrubCuts[cb + j];
            float2 rk = ShrubCutDecode(wk), rj = ShrubCutDecode(wj);
            if (!(rk.x < rk.y) || !(rj.x < rj.y) || ShrubCutRun(wk) == ShrubCutRun(wj)) return 0u;
            precise float tp = _ShrubSegRings[(fsc + k) * 3u + _ShrubBarkLodIndex].y;
            precise float tf = _ShrubSegRings[(fsc + j) * 3u + _ShrubBarkLodIndex].x;
            precise float lk = _Segments[fsc + k].pivotLength.w;
            precise float lj = _Segments[fsc + j].pivotLength.w;
            // = ShrubCut.MoveOk (fix round 4): P must be able to slide to k's range end; with k's end ring only, P is the
            // previous segment's end ring - only while that segment is kept whole to its end on k's run
            bool mOk = true;
            [branch] if (!(tp > 0.0))
            {
                if ((uint)_Segments[fsc + k].axisStart == k) mOk = false;
                else if (tp < 0.0)
                {
                    int pk = _Segments[fsc + k].parent;
                    if (pk < 0) mOk = false;
                    else
                    {
                        uint wp = _ShrubCuts[cb + (uint)pk];
                        float2 rp = ShrubCutDecode(wp);
                        mOk = rp.x < rp.y && rp.y >= 1.0 && ShrubCutRun(wp) == ShrubCutRun(wk);
                    }
                }
            }
            bool sOk = tf < 0.9999;
            precise float slideM = max(0.0, rk.y - max(tp, 0.0)) * lk;
            precise float slideS = max(0.0, tf - rj.x) * lj;
            if (sOk && (!mOk || slideS < slideM)) return 2u;
            if (mOk) return 1u;
            precise float lossM = max(0.0, rk.y - max(tp, rk.x)) * lk;
            precise float lossS = max(0.0, min(tf, rj.y) - rj.x) * lj;
            return lossM < lossS ? 3u : 4u;
        }
        // A triangle that spans a gap (fix round 2): its vertices end on two runs of one axis (a cracked limb hanging on
        // its fibres, or pieces 1 and 3 in one instance). The run and the axis come twice, interpolated and flat (the
        // provoking vertex): where the run varies while the axis does not, the pixel is clipped. A triangle that joins two
        // axes on purpose (a joint) varies in the axis too and is kept. = ShrubCut.BridgeClipped (the harness mirror).
        #define SHRUB_CUT_RUN_EPS 2.5e-4    // runs are 0..255: interpolation noise < 1e-4
        #define SHRUB_CUT_AXIS_EPS 4e-3     // axis ids are local segment ids (< 4096): noise < 1e-3, a joint differs by >= 1
        void ShrubCutClip(float2 r, float2 f)
        {
            float dr = abs(r.x - f.x), da = abs(r.y - f.y);
            clip(dr > SHRUB_CUT_RUN_EPS && da < SHRUB_CUT_AXIS_EPS ? -1.0 : 1.0);
        }
    #endif
    #if defined(_SHRUB_TREELEAF) && defined(_SHRUB_INSTANCED)
        // Task 7d: ShrubSystem's tree leaves come as drawn-leaf records (ShrubLeafPrep.hlsl; ShrubSystem.compute
        // CSLeafCullTree did the per-leaf work once): the list entry is (record, leaf), every pass only places corners
        // (ShrubDrawnVertex). _ShrubLeafPrep 0 = the old per-vertex path (A/B: GpuFloraLab F5; the list then holds
        // (instance, leaf) from CSLeafCull). SHRUB_PREP_FORCE drops the old path (instruction counts only).
        #include "Compute/ShrubLeafPrep.hlsl"
        StructuredBuffer<ShrubDrawnLeaf> _ShrubDrawn;
        float _ShrubLeafPrep;
    #endif
    #if defined(_SHRUB_TUBE)
        StructuredBuffer<ShrubTube> _ShrubTubes;   // ShrubSystemCpu.Packed.tubes (variant-local ids, + the variant's firstTube)
        uint _ShrubTubeBin;                        // this draw's template: 0 (8 sides, 4 rings a segment), 1 (5, 2), 2 (3, 1)
        float4 _ShrubTubeBark0;                    // the species' build: lumpAmplitude, lumpLength, ovality, collar
        float4 _ShrubTubeBark1;                    // collarLength, rootFlare, minRadius, 0
        static const uint kTubeSides[3] = { 8u, 5u, 3u };   // = ShrubTubeCpu.BinSides
        static const uint kTubeRings[3] = { 4u, 2u, 1u };   // = ShrubTubeCpu.BinRingsPerSegment
    #endif

        #define SHRUB_LEAF_STREAM 0.55   // rad at full lean: downwind leaves turn their tips with the wind
        #define SHRUB_LEAF_PRESS 0.45    // rad at full lean: upwind leaves turn to face it (pressed flat)

        static const float kLeafRowY[5] = { -0.05, 0.18, 0.42, 0.66, 0.86 };
        static const float kLeafRowW[5] = { 0.2168, 0.4158, 0.5201, 0.5075, 0.2168 };   // x width ratio (fitted)
        static const float kLeafFarRowY[3] = { -0.05, 0.36, 0.72 };
        static const float kLeafFarRowW[3] = { 0.2604, 0.5731, 0.4686 };

        struct ShrubVIn
        {
        #if defined(_SHRUB_LEAF) || defined(_SHRUB_PART) || defined(_SHRUB_CORE)
            uint vid : SV_VertexID;
            uint iid : SV_InstanceID;
        #elif defined(_SHRUB_TUBE)
            uint vid : SV_VertexID;
            uint iid : SV_InstanceID;
        #else
            float3 positionOS : POSITION;
            float3 normalOS : NORMAL;
            float4 tangentOS : TANGENT;
            float4 uv0 : TEXCOORD0;
            float4 uv1 : TEXCOORD1;
        #if defined(_SHRUB_DRYWOOD)
            float4 uv2 : TEXCOORD2;   // joint fillets (GPU trees Task 3e, ShrubJoint): other segment id, t on it, wind weight, 0
            float4 uv3 : TEXCOORD3;   // joint fillets: the parent's U, V (m) here, bark weight, +-its girth (- = its U mirrored)
        #endif
        #if defined(_SHRUB_INSTANCED)
            uint iid : SV_InstanceID;
        #endif
        #endif
        };

        struct ShrubV
        {
            float3 posWS;
            float3 normalWS;     // bark: vertex normal; leaf: the blade's top normal (geometric, before the fold)
            float4 tangentWS;    // bark: around the girth, w sign; leaf: xyz the blade's tip direction
            float4 uv;           // bark: UV0 metres around, along, girth, level; leaf: x across, y along (blade lengths), z petiole / blade, w far 0..1
            float3 volN;         // leaf: the volume's ellipsoid normal (world)
            float ao;            // leaf: inner darkening; bark: stool darkening
            uint hash;           // leaf hash (16 bits)
            float debug;         // wind response, radians (debug view)
            float level;
        #if defined(_SHRUB_INSTANCED)
            float2 lodFade;      // bark LOD cross-fade of this entry: x f, y mode (as _ShrubLodFade.xy); leaves 0
        #endif
        #if defined(SHRUB_DRY)
            float2 dry;          // x damage d (mesh: UV1.w; tube: the segment's dry share), y the tree's deadwood hue 0..1
        #endif
        #if defined(_SHRUB_DRYWOOD)
            float4 fillet;       // joint fillets: the parent's bark U, V (m), weight, +-girth (UV3); 0 elsewhere
            float4 filletAxis;   // joint fillets: xyz the parent segment's moved axis (world): its bark's tangent frame; w its level
        #endif
        #if defined(SHRUB_CUT_ON)
            float2 cutRun;       // cut bark: x the run of the segment the vertex ends on, y that segment's axis (local id)
        #endif
        };

    #if defined(_SHRUB_INSTANCED)
        // instances never move: prev = now (the wind's prev frames still give the motion)
        float3 ShrubToWorld(float3 p, bool prev) { precise float3 w = ShrubInstancePoint(s_ShrubInst, p); return w; }
        float3 ShrubToWorldDir(float3 d) { return normalize(ShrubInstanceDir(s_ShrubInst, d)); }
    #else
        float3 ShrubToWorld(float3 p, bool prev) { precise float3 w = mul(prev ? _ShrubO2WPrev : _ShrubO2W, float4(p, 1.0)).xyz; return w; }
        float3 ShrubToWorldDir(float3 d) { return normalize(mul((float3x3)_ShrubO2W, d)); }
    #endif
        float ShrubQAngleOf(float4 q) { return 2.0 * acos(saturate(abs(q.w))); }

    #if defined(_SHRUB_INSTANCED)
        // seg is variant-local: the slot's frames, or the rest pose (identity, the rest pivot) without a slot
        void ShrubFrame(uint seg, bool prev, out float4 q0, out float4 q1, out float3 pivot)
        {
            ShrubSegFrame f;
            f.q0 = float4(0.0, 0.0, 0.0, 1.0); f.q1 = f.q0; f.q0Prev = f.q0; f.q1Prev = f.q0;
            f.pivot = float4(_Segments[(uint)s_ShrubVar.firstSegment + seg].pivotLength.xyz, 0.0); f.pivotPrev = f.pivot;
            if (s_ShrubInst.windSlot != SHRUB_REST_POSE) f = _SegFrames[s_ShrubInst.windSlot * _ShrubSegStride + seg];
            else
            {
                [branch] if (s_ShrubFarOn)
                {
                    uint g = (uint)s_ShrubVar.firstSegment + seg;
                    float4 l0 = f.q0, l1 = f.q1, u0, u1;
                    float3 lp = f.pivot.xyz, up;
                    if (s_ShrubFarLower > 0u) ShrubFarRead(s_ShrubFarLower, g, l0, l1, lp);
                    u0 = l0; u1 = l1; up = lp;
                    if (s_ShrubFarT > 0.0) ShrubFarRead(s_ShrubFarUpper, g, u0, u1, up);
                    f.q0 = ShrubSnowQBlend(l0, u0, s_ShrubFarT); f.q1 = ShrubSnowQBlend(l1, u1, s_ShrubFarT);
                    f.pivot = float4(lerp(lp, up, s_ShrubFarT), 0.0);
                    f.q0Prev = f.q0; f.q1Prev = f.q1; f.pivotPrev = f.pivot;
                }
            }
            precise float4 a0 = prev ? f.q0Prev : f.q0;
            precise float4 a1 = prev ? f.q1Prev : f.q1;
            precise float3 ap = prev ? f.pivotPrev.xyz : f.pivot.xyz;
            q0 = a0; q1 = a1; pivot = ap;
        }
    #else
        void ShrubFrame(uint seg, bool prev, out float4 q0, out float4 q1, out float3 pivot)
        {
            ShrubSegFrame f = _SegFrames[seg];
            precise float4 a0 = prev ? f.q0Prev : f.q0;
            precise float4 a1 = prev ? f.q1Prev : f.q1;
            precise float3 ap = prev ? f.pivotPrev.xyz : f.pivot.xyz;
            q0 = a0; q1 = a1; pivot = ap;
        }
    #endif

    #if defined(_SHRUB_TUBE)
        // One vertex of a tube strand (= ShrubTubeCpu.RingPoint; template ring j = forward ring count x R - j, the cap
        // after the last template ring). Unused template rings (a strand of fewer than 4 segments) and the cap of a strand
        // that does not end its axis are NaN: the rasteriser drops every triangle that touches one.
        ShrubV ShrubBuildVertex(ShrubVIn v, bool prev)
        {
            uint2 entry = _ShrubPartList[_ShrubListOffset + v.iid];
            ShrubBindInstance(entry.x);
            ShrubTube tb = _ShrubTubes[(uint)s_ShrubVar.firstTube + entry.y];
            uint bin = min(_ShrubTubeBin, 2u);
            uint S = kTubeSides[bin], R = kTubeRings[bin], W = S + 1u;
            uint count = (tb.flags >> 6) & 7u;
            uint last = count * R;
            bool cap = v.vid >= (1u + 4u * R) * W;
            uint j = cap ? 0u : v.vid / W;
            uint side = cap ? 0u : v.vid - j * W;
            ShrubV o;
            o.normalWS = float3(0.0, 1.0, 0.0);
            o.tangentWS = float4(1.0, 0.0, 0.0, 1.0);
            o.uv = 0.0;
            o.volN = 0.0;
            o.ao = 1.0;
            o.hash = 0u;
            o.debug = 0.0;
            o.level = 0.0;
            o.lodFade = 0.0;
            o.dry = float2(0.0, ShrubHash01(s_ShrubInst.hash * 0x9E3779B1u + 0x5D1u));
            o.posWS = asfloat(0x7FC00000u).xxx;   // NaN: culled (unused template ring, or a cap inside the axis)
            [branch] if (j <= last && (!cap || (tb.flags & SHRUB_TUBE_ENDS) != 0u))
            {

                // which segment and t (ShrubTubeCpu.RingSpec)
                uint fs = (uint)s_ShrubVar.firstSegment;
                uint i = last - j;
                bool sunk = false;
                uint seg;
                float t;
                uint prevId = tb.nextPrev >> 16, nextId = tb.nextPrev & 0xFFFFu;
                uint pi = SHRUB_TUBE_NONE, ni = SHRUB_TUBE_NONE;
                if (i == 0u)
                {
                    sunk = (tb.flags & SHRUB_TUBE_FIRST) != 0u;
                    seg = sunk ? ShrubTubeSegment(tb, 0u) : prevId;
                    t = sunk ? 0.0 : 1.0;
                    if (!sunk) ni = ShrubTubeSegment(tb, 0u);   // the previous segment's end: t = 1 reads only its next
                }
                else
                {
                    uint k = (i - 1u) / R, q = i - 1u - k * R + 1u;
                    seg = ShrubTubeSegment(tb, k);
                    t = q == R ? 1.0 : (float)q / (float)R;   // exactly 1 at a segment end on every GPU (the joint's t >= 1 path)
                    if (k == 0u && (tb.flags & SHRUB_TUBE_COLLAR) != 0u) t = t * t;
                    pi = k > 0u ? ShrubTubeSegment(tb, k - 1u) : prevId;
                    ni = k + 1u < count ? ShrubTubeSegment(tb, k + 1u) : nextId;
                }
                ShrubSegment g = _Segments[fs + seg];
                float3 ax = g.axisRadius0.xyz;
                float3 axPrev = pi != SHRUB_TUBE_NONE ? _Segments[fs + pi].axisRadius0.xyz : ax;
                float3 axNext = ni != SHRUB_TUBE_NONE ? _Segments[fs + ni].axisRadius0.xyz : ax;

                // the axis constants (ShrubTubeCpu.AxisOf)
                ShrubSegment a0 = _Segments[fs + tb.axisStart];
                bool root = (tb.flags & SHRUB_TUBE_ROOT) != 0u;
                bool straight = (tb.flags & SHRUB_TUBE_STRAIGHT) != 0u;
                float flare = root ? _ShrubTubeBark1.y : _ShrubTubeBark0.w;
                float ownR = max(_ShrubTubeBark1.z, a0.sideRadius1.w);
                float sink = f16tof32(tb.sinkParentR & 0xFFFFu), parentR = f16tof32(tb.sinkParentR >> 16);
                float axisHash = g.wind.z;
                float len = g.pivotLength.w;

                // the rest ring (ShrubTubeCpu.RestRing)
                precise float3 c;
                precise float3 T;
                precise float r;
                float slope = 0.0;
                float alongM;
                if (sunk)
                {
                    T = ShrubTubeNorm(ax + ax, ax);
                    c = g.pivotLength.xyz - T * sink;
                    alongM = a0.wind.y - sink;
                    float dummy;
                    r = ShrubTubeRadius(g.axisRadius0.w, 0.0, -sink, flare, ownR, parentR, root, alongM, axisHash, _ShrubTubeBark0, _ShrubTubeBark1, dummy);
                }
                else
                {
                    ShrubTubeCentre(g, axPrev, axNext, straight, t, c, T);
                    alongM = g.wind.y + t * len;
                    precise float baseR = g.axisRadius0.w + (g.sideRadius1.w - g.axisRadius0.w) * t;
                    float dBase = len > 1e-5 ? (g.sideRadius1.w - g.axisRadius0.w) / len : 0.0;
                    r = ShrubTubeRadius(baseR, dBase, alongM - a0.wind.y, flare, ownR, parentR, root, alongM, axisHash, _ShrubTubeBark0, _ShrubTubeBark1, slope);
                    if (!(len > 1e-5)) slope = 0.0;
                }
                precise float3 u = ShrubTubeSeam(g.sideRadius1.xyz, T);
                precise float3 vv = cross(T, u);
                uint kk = side >= S ? 0u : side;
                precise float ang = (float)kk * (6.2831853 / (float)S);
                precise float ca = cos(ang), sa = sin(ang);
                precise float3 dir = u * ca + vv * sa;
                float phase = alongM * 5.3 + axisHash * 6.2831853;
                precise float ov = 1.0 + _ShrubTubeBark0.z * cos(2.0 * ang + phase);
                float tipR = max(_ShrubTubeBark1.z, g.sideRadius1.w);
                precise float3 pRest = cap ? c + T * (tipR * 1.3) : c + dir * (r * ov);
                float sk = slope * ov - r * _ShrubTubeBark0.z * sin(2.0 * ang + phase) * 5.3;
                float3 nRest = cap ? T : normalize(dir - T * sk);
                float3 tRest = cap ? u : cross(T, dir);
                float girth = cap ? 0.0 : 6.2831853 * r;

                // moved by the segment's own frame at t
                float4 q0, q1; float3 pivot;
                ShrubFrame(seg, prev, q0, q1, pivot);
                precise float4 q = ShrubFrameAt(q0, q1, t);
                precise float3 p = pivot + ShrubQRotate(q, pRest - g.pivotLength.xyz);
                precise float3 pw = ShrubToWorld(p, prev);
                o.posWS = pw;
                o.normalWS = ShrubToWorldDir(ShrubQRotate(q, nRest));
                o.tangentWS = float4(ShrubToWorldDir(ShrubQRotate(q, tRest)), 1.0);
                float level = (float)(tb.flags & 7u);
                o.uv = float4(cap ? 0.0 : (float)side / (float)S * girth, cap ? g.wind.y + len + tipR * 1.3 : alongM, girth, level);
                o.volN = 0.0;
                o.ao = lerp(0.55, 1.0, smoothstep(-0.02, 0.7, p.y));
                o.hash = 0u;
                o.debug = ShrubQAngleOf(ShrubQMul(float4(-q0.xyz, q0.w), q1));
                o.level = level;
                // the dry share of this ring's strand segment (ShrubTube.pad, unorm8 per segment k; the joint / sunk ring
                // and the cap take segment 0 / the last one): 0 on living wood, 1 on a jin or a dead apex
                uint kd = i == 0u ? 0u : min((i - 1u) / R, 3u);
                o.dry.x = (float)((tb.pad >> (8u * kd)) & 0xFFu) * (1.0 / 255.0);
            }
            return o;
        }
    #elif defined(_SHRUB_PART)
        // (berries and flowers: ShrubPartVertex below)
    #elif defined(_SHRUB_CORE)
        // (the volume core: ShrubCoreVertex below)
    #elif !defined(_SHRUB_LEAF)
    #if defined(_SHRUB_DRYWOOD)
        // the bark height around its mean at a bark UV (metres), the girth seam blended exactly as Forward's bark
        // (uv.w = the seam coordinate), at an explicit mip
        float ShrubBarkHeight(float4 uv0, float mip)
        {
            float lowU = uv0.w < -0.5 ? -1.0 - uv0.w : uv0.w;
            float girth = uv0.z;
            float tile = max(_BarkTile, 1e-3);
            float2 uvA = uv0.xy / tile;
            float2 uvB = uvA - float2(girth / tile, 0.0);
            float band = min(0.25 * girth, 0.03);
            float ws = girth > 1e-4 ? smoothstep(girth - band, girth, uv0.x - lowU) : 0.0;
            float hA = SAMPLE_TEXTURE2D_LOD(_BarkMask, sampler_LinearRepeat, uvA, mip).b;
            float hB = SAMPLE_TEXTURE2D_LOD(_BarkMask, sampler_LinearRepeat, uvB, mip).b;
            return lerp(hA, hB, ws);
        }

        // Close-up bark displacement (Task 7i item 2; SpeedTree displacement from the bark texture): a ring vertex moves
        // along its rest normal by amplitude x (height - mean), faded by its REST distance to the camera (the same in
        // every pass and in the motion vectors' previous position) and on thin bark; the mip from that distance over the
        // ring spacing's floor (never derivatives). A fillet child vertex takes the parent's height where the parent's
        // bark shows (UV3 weight), so the crease moves with the parent's surface.
        // k: the cut variant's per-vertex scale (fix round 1, review I1): 0 on every vertex a cut moved (slid, clamped,
        // rebuilt on a kept segment, crack-joint rings) and faded to 0 within 0.15 m of a cut range end, so each piece's
        // boundary rings are the undisplaced ShrubCut.BarkVertex positions on both pieces (the CPU mirror stays exact).
        float3 ShrubBarkDisplace(float3 posOS, ShrubVIn v, float k)
        {
            precise float3 p = posOS;
            [branch] if (_ShrubBarkDisp.x > 0.0 && k > 0.0 && v.uv0.z > 0.0 && v.uv0.w > -0.5)
            {
                float3 wr = ShrubToWorld(posOS, false);
                float dist = length(_WorldSpaceCameraPos - wr);
                float fade = 1.0 - saturate((dist - _ShrubBarkDisp.y) * _ShrubBarkDisp.z);
                float r = v.uv0.z * (1.0 / 6.2831853);
                float rf = smoothstep(0.5 * _ShrubBarkDisp2.x, _ShrubBarkDisp2.x, r);
                [branch] if (fade * rf > 0.0)
                {
                    float mip = _ShrubBarkDisp.w + log2(max(1.0, dist / max(_ShrubBarkDisp.y, 0.25)));
                    float h = ShrubBarkHeight(v.uv0, mip);
                    [branch] if (v.uv3.z > 0.0)
                    {
                        float hp = SAMPLE_TEXTURE2D_LOD(_BarkMask, sampler_LinearRepeat, v.uv3.xy / max(_BarkTile, 1e-3), mip).b;
                        h = lerp(h, hp, saturate(v.uv3.z));
                    }
                    float mean = SAMPLE_TEXTURE2D_LOD(_BarkMask, sampler_LinearRepeat, float2(0.5, 0.5), 12.0).b;
                    precise float d = _ShrubBarkDisp.x * (h - mean) * fade * rf * k;
                    p = posOS + v.normalOS * d;
                }
            }
            return p;
        }
    #endif
        ShrubV ShrubBuildVertex(ShrubVIn v, bool prev)
        {
        #if defined(_SHRUB_INSTANCED)
            uint2 entry = _ShrubPartList[_ShrubListOffset + v.iid];
            ShrubBindInstance(entry.x);
        #endif
            uint seg = (uint)(v.uv1.x + 0.5);
            float t = v.uv1.y;
        #if defined(_SHRUB_INSTANCED)
            ShrubSegment s = _Segments[(uint)s_ShrubVar.firstSegment + seg];
        #else
            ShrubSegment s = _Segments[seg];
        #endif
        #if defined(SHRUB_CUT_ON)
            // a cut (Task 7f), here so every pass (depth priming: DepthOnly / DepthNormals / Forward / ShadowCaster /
            // MotionVectors) builds the same position (= ShrubCut.BarkVertex, the harness's mirror):
            // - t is clamped into the segment's range; a clamped vertex is laid on the cut plane at tc with its radial
            //   offset capped at the ring radius there (fix round 1: the folded rings - taper, collar, gnarl, fillet
            //   skirts - stay inside the limb's cross-section; the consumer draws the end cap);
            // - a vertex of a hidden segment is rebuilt on the nearest kept segment of its axis (fix round 1, review A: a
            //   joint has one ring, owned by the segment before it, and the LODs skip rings): up to 4 steps forward (at
            //   its range start) else 4 back (at its range end); none: NaN (the rasteriser drops its triangles);
            // - a tip / broken-end cap (UV0.z 0, UV0.w <= -1) is hidden on a stub (range end < 1);
            // - a fillet vertex rides its other segment only while its t on it is kept (else its own frame).
            precise float3 posOS = v.positionOS;
            bool cutHidden = false;
            float filletW = v.uv2.z;
            float2 cutRun = float2(0.0, (float)s.axisStart);
            float cutDV = 0.0;   // fix round 4: the bark V shift of a moved vertex (= ShrubCut.BarkAlongShift)
            float cutDispK = 1.0;   // Task 7i fix round 1 (I1): the bark displacement's scale on a cut instance (ShrubBarkDisplace)
            uint cutRec = ShrubInstanceCut(s_ShrubInst);
            [branch] if (cutRec != 0u)
            {
                uint cb = (cutRec - 1u) * _ShrubSegStride;
                uint fsc = (uint)s_ShrubVar.firstSegment;
                float2 cr = ShrubCutDecode(_ShrubCuts[cb + seg]);
                uint sn = seg;
                float tn = t;
                [branch] if (!(cr.x < cr.y))
                {
                    cutHidden = true;
                    uint j = seg;
                    [unroll] for (uint kf = 0u; kf < 4u; kf++)
                    {
                        uint nx = _ShrubSegNext[fsc + j];
                        if (nx == 0xFFFFFFFFu) break;
                        j = nx;
                        float2 rj = ShrubCutDecode(_ShrubCuts[cb + j]);
                        if (rj.x < rj.y) { cutHidden = false; sn = j; tn = 0.0; cr = rj; break; }
                    }
                    if (cutHidden)
                    {
                        j = seg;
                        [unroll] for (uint kb = 0u; kb < 4u; kb++)
                        {
                            int pj = _Segments[fsc + j].parent;
                            if (pj < 0 || _Segments[fsc + (uint)pj].axisStart != s.axisStart) break;
                            j = (uint)pj;
                            float2 rj = ShrubCutDecode(_ShrubCuts[cb + j]);
                            if (rj.x < rj.y) { cutHidden = false; sn = j; tn = 1.0; cr = rj; break; }
                        }
                    }
                }
                else
                {
                    // the crack joint (fix round 3; = ShrubCut.BarkVertex with rings): a kept segment next to a kept
                    // segment of another run - the joint ring (V), the ring before it (P) or the ring after it (N)
                    bool cjDone = false;
                    float2 rg = _ShrubSegRings[(fsc + seg) * 3u + _ShrubBarkLodIndex];
                    [branch] if (t >= 0.9999)
                    {
                        uint dj = ShrubCrackJoint(cb, fsc, seg);
                        uint nx = _ShrubSegNext[fsc + seg];
                        if (dj == 1u || dj == 3u) { sn = nx; tn = 0.0; cr = ShrubCutDecode(_ShrubCuts[cb + nx]); }
                        if (dj != 0u) { cjDone = true; cutDispK = 0.0; }
                        else if (cr.y >= 1.0 && nx != 0xFFFFFFFFu && _ShrubSegRings[(fsc + nx) * 3u + _ShrubBarkLodIndex].y < 0.0
                                 && ShrubCrackJoint(cb, fsc, nx) == 1u)
                        {   // P = this end ring (the next segment has no ring before its own end ring): onto it, at its range end
                            sn = nx; cr = ShrubCutDecode(_ShrubCuts[cb + nx]); tn = cr.y; cjDone = true;
                        }
                    }
                    [branch] if (!cjDone && t == rg.x && t < 0.9999)
                    {
                        int pk = s.parent;
                        if (pk >= 0 && _Segments[fsc + (uint)pk].axisStart == s.axisStart && ShrubCrackJoint(cb, fsc, (uint)pk) == 2u)
                        { tn = cr.x; cjDone = true; }   // N: back to this segment's range start
                    }
                    [branch] if (!cjDone && t == rg.y && ShrubCrackJoint(cb, fsc, seg) == 1u) tn = cr.y;   // P: to the range end
                }
                precise float tc = clamp(tn, cr.x, cr.y);
                {   // Task 7i (I1): no bark displacement on moved vertices, faded out toward this segment's cut range ends
                    float Lm = s.pivotLength.w;
                    float e0 = cr.x > 0.0 ? (t - cr.x) * Lm : 1e9, e1 = cr.y < 1.0 ? (cr.y - t) * Lm : 1e9;
                    float kEnd = saturate(min(e0, e1) * (1.0 / 0.15));
                    cutDispK = (cutHidden || sn != seg || tc != t) ? 0.0 : min(cutDispK, kEnd);
                }
                [branch] if (!cutHidden && (sn != seg || tc != t))
                {
                    ShrubSegment sd = _Segments[fsc + sn];
                    precise float3 axd = sd.axisRadius0.xyz;
                    precise float3 d = v.positionOS - (s.pivotLength.xyz + s.axisRadius0.xyz * (s.pivotLength.w * t));
                    precise float3 radial = d - axd * dot(d, axd);
                    precise float rr = length(radial);
                    precise float ring = sd.axisRadius0.w + (sd.sideRadius1.w - sd.axisRadius0.w) * tc;
                    precise float k = rr > ring ? ring / rr : 1.0;
                    posOS = sd.pivotLength.xyz + axd * (sd.pivotLength.w * tc) + radial * k;
                    cutDV = (sd.wind.y + tc * sd.pivotLength.w) - (s.wind.y + t * s.pivotLength.w);
                    s = sd;
                }
                seg = sn;
                t = tc;
                cutRun = float2((float)ShrubCutRun(_ShrubCuts[cb + sn]), (float)s.axisStart);
                if (cr.y < 1.0 && (v.uv0.z == 0.0 || v.uv0.w < -0.5)) cutHidden = true;
                if (filletW > 0.0 && !ShrubCutKeeps(ShrubCutDecode(_ShrubCuts[cb + (uint)(v.uv2.x + 0.5)]), v.uv2.y)) filletW = 0.0;
            }
            #define SHRUB_BARK_POS_OS posOS
            #define SHRUB_FILLET_W filletW
        #elif defined(_SHRUB_DRYWOOD)
            #define SHRUB_BARK_POS_OS v.positionOS
            #define SHRUB_FILLET_W v.uv2.z
        #else
            #define SHRUB_BARK_POS_OS v.positionOS
        #endif
        #if defined(_SHRUB_DRYWOOD)
            // Task 7i: the close-up bark displacement, before the wind frames (every pass the same [precise] chain)
        #if defined(SHRUB_CUT_ON)
            precise float3 posBark = ShrubBarkDisplace(SHRUB_BARK_POS_OS, v, cutDispK);
        #else
            precise float3 posBark = ShrubBarkDisplace(SHRUB_BARK_POS_OS, v, 1.0);
        #endif
            #undef SHRUB_BARK_POS_OS
            #define SHRUB_BARK_POS_OS posBark
        #endif
            float4 q0, q1; float3 pivot;
            ShrubFrame(seg, prev, q0, q1, pivot);
            precise float4 q = ShrubFrameAt(q0, q1, t);
            precise float3 p = pivot + ShrubQRotate(q, SHRUB_BARK_POS_OS - s.pivotLength.xyz);
        #if defined(_SHRUB_DRYWOOD)
            // joint fillets (Task 3e, ShrubJoint.MoveVertex on the CPU): a vertex near a fork also rides the other segment
            // of the joint (UV2: id, t, weight; 0 elsewhere): its point lerps between the two frames' points (the crotch
            // stretches instead of the child sliding inside the parent), the normal turns with the nlerp of the frames.
            // Every pass builds its position here: the same [precise] chain in each.
            float4 qN = q;
            float3 axF = float3(0.0, 1.0, 0.0);
            [branch] if (SHRUB_FILLET_W > 0.0)
            {
                uint segB = (uint)(v.uv2.x + 0.5);
            #if defined(_SHRUB_INSTANCED)
                ShrubSegment sB = _Segments[(uint)s_ShrubVar.firstSegment + segB];
            #else
                ShrubSegment sB = _Segments[segB];
            #endif
                float4 b0, b1; float3 pivB;
                ShrubFrame(segB, prev, b0, b1, pivB);
                precise float4 qB = ShrubFrameAt(b0, b1, v.uv2.y);
                precise float3 pB = pivB + ShrubQRotate(qB, SHRUB_BARK_POS_OS - sB.pivotLength.xyz);
                precise float wB = SHRUB_FILLET_W;
                p = p + (pB - p) * wB;
                qN = ShrubQNlerp(q, qB, saturate(wB));
                axF = ShrubQRotate(qB, sB.axisRadius0.xyz);
            }
        #endif
            ShrubV o;
            precise float3 pw = ShrubToWorld(p, prev);
            o.posWS = pw;
        #if defined(SHRUB_CUT_ON)
            if (cutHidden) o.posWS = asfloat(0x7FC00000u).xxx;   // a hidden segment (Task 7f cut): NaN, culled
            o.cutRun = cutRun;
        #endif
        #undef SHRUB_BARK_POS_OS
        #undef SHRUB_FILLET_W
        #if defined(_SHRUB_DRYWOOD)
            o.normalWS = ShrubToWorldDir(ShrubQRotate(qN, v.normalOS));
            o.tangentWS = float4(ShrubToWorldDir(ShrubQRotate(qN, v.tangentOS.xyz)), v.tangentOS.w);
            o.fillet = v.uv3;
            o.filletAxis = float4(ShrubToWorldDir(axF), v.uv2.w);
        #else
            o.normalWS = ShrubToWorldDir(ShrubQRotate(q, v.normalOS));
            o.tangentWS = float4(ShrubToWorldDir(ShrubQRotate(q, v.tangentOS.xyz)), v.tangentOS.w);
        #endif
        #if defined(_SHRUB_DRYWOOD)
            // uv.w = the seam coordinate U - the ring's low-end U (UV0.w; a broken end's cap stores -1 - lowU) in
            // [0, girth] on every ring, also with bark that follows the twist; the level goes by o.level (dbg.y)
            float lowU = v.uv0.w < -0.5 ? -1.0 - v.uv0.w : v.uv0.w;
            o.uv = float4(v.uv0.xyz, v.uv0.x - lowU);
        #if defined(SHRUB_CUT_ON)
            o.uv.y += cutDV;   // a ring slid / clamped to a cut keeps the bark texture at its true scale (colour only)
        #endif
        #else
            o.uv = float4(v.uv0.xyz, v.uv1.z);
        #endif
            o.volN = 0.0;
            o.ao = lerp(0.55, 1.0, smoothstep(-0.02, 0.7, p.y));   // the stool and the bare interior read darker
            o.hash = 0u;
            o.debug = ShrubQAngleOf(ShrubQMul(float4(-q0.xyz, q0.w), q1));
            o.level = v.uv1.z;
        #if defined(_SHRUB_INSTANCED)
            o.lodFade = float2((float)(entry.y & 0xFFFFu) * (1.0 / 65535.0), (float)(entry.y >> 16));
        #endif
        #if defined(_SHRUB_DRYWOOD)
        #if defined(_SHRUB_INSTANCED)
            o.dry = float2(v.uv1.w, ShrubHash01(s_ShrubInst.hash * 0x9E3779B1u + 0x5D1u));
        #else
            o.dry = float2(v.uv1.w, _ShrubDryHue);
        #endif
        #endif
            return o;
        }
    #else
    #if defined(_SHRUB_TREELEAF)
        // A large leaf on the same ids: even rows as wide as the leaf (its curl needs them), the lowest behind the stalk's end,
        // where the lobes of a heart hang.
        float2 ShrubBigVertexXY(uint vid, float petiole, float R)
        {
            float y0 = -min(0.24, petiole), hw = 0.52 * R + 0.003;
            float2 xy = float2(0.0, 1.0);
            if (vid < 2u) xy = float2(vid == 0u ? -0.02 : 0.02, -petiole);
            else if (vid < 17u)
            {
                uint k = vid - 2u, r = k / 3u, c = k - 3u * r;
                xy = float2(((float)c - 1.0) * hw, r == 0u ? y0 : 0.2 + 0.235 * ((float)r - 1.0));
            }
            else if (vid >= 32u && vid < 41u)
            {
                uint k = vid - 32u, r = k / 3u, c = k - 3u * r;
                xy = float2(((float)c - 1.0) * hw, r == 0u ? -petiole : 0.45 * (float)r);
            }
            return xy;
        }
        // The curl: a leaf bent along an arc of k radians. x along the stalk's line, y down from it (blade lengths); no point
        // comes farther from the base than on the flat leaf. A series, so that k = 0 is the flat leaf itself.
        float2 ShrubCurl(float y, float k)
        {
            precise float a = k * max(y, 0.0), a2 = a * a;
            precise float along = y * (1.0 - a2 * (1.0 / 6.0 - a2 * (1.0 / 120.0 - a2 * (1.0 / 5040.0))));
            precise float down = y * a * (0.5 - a2 * (1.0 / 24.0 - a2 * (1.0 / 720.0)));
            return float2(along, down);
        }
    #endif
        // Near (vid 0..17): 0, 1 the petiole base; 2 + 3 row + column (5 rows: left edge, midrib, right edge); 17 the tip.
        // Far (vid 32..41): 32 + 3 row + column (3 rows), 41 the tip. Row 0 sits behind the blade base (the lobes).
        float2 ShrubLeafVertexXY(uint vid, float petiole, float R)
        {
            float y0 = -min(0.05, 0.5 * petiole);
            float2 xy = float2(0.0, 1.0);
            if (vid < 32u)
            {
                if (vid < 2u) xy = float2(vid == 0u ? -0.02 : 0.02, -petiole);
                else if (vid < 17u)
                {
                    uint k = vid - 2u, r = k / 3u, c = k - 3u * r;
                    xy = float2(((float)c - 1.0) * (kLeafRowW[r] * R + 0.003), r == 0u ? y0 : kLeafRowY[r]);
                }
            }
            else if (vid < 41u)
            {
                // the far strip has no petiole pair: its row 0 goes down to the twig (y = -petiole), its width taken
                // off the fitted row 0 -> row 1 edge extended down (the edge above y0 unchanged, so the envelope holds),
                // never narrower than the stalk the clip keeps
                uint kf = vid - 32u, rf = kf / 3u, cf = kf - 3u * rf;
                float w = kLeafFarRowW[rf] * R + 0.003;
                float y = kLeafFarRowY[rf];
                if (rf == 0u)
                {
                    float w1 = kLeafFarRowW[1] * R + 0.003, y1 = kLeafFarRowY[1];
                    y = -petiole;
                    w = max(w1 + (w - w1) * (y1 - y) / max(y1 - y0, 1e-3), 0.017);
                }
                xy = float2(((float)cf - 1.0) * w, y);
            }
        #if defined(_SHRUB_TREELEAF)
            xy = _ShrubBig.x > 0.5 ? ShrubBigVertexXY(vid, petiole, R) : xy;   // no early return: the passes must stay alike
        #endif
            return xy;
        }

    #if defined(_SHRUB_TREELEAF)
        // A needle card on the leaf strip's ids: near rows at y 0, .25, .5, .75, 1 (vid 2 + 3 row + column), far rows at
        // 0, .5, 1 (32 + 3 row + column), columns x = (c - 1) aspect / 2; the petiole pair (0, 1) collapses onto row 0's
        // middle (the card starts on the twig) and the tips (17, 41) onto the top row's middle: the extra triangles of the
        // leaf index buffer are degenerate. Farthest corner sqrt(1 + aspect^2 / 4) blade lengths (ShrubLeafShapes.CardReach).
        float2 ShrubCardVertexXY(uint vid, float aspect)
        {
            float2 xy = float2(0.0, 1.0);
            if (vid < 32u)
            {
                if (vid < 2u) xy = float2(0.0, 0.0);
                else if (vid < 17u)
                {
                    uint k = vid - 2u, r = k / 3u, c = k - 3u * r;
                    xy = float2(((float)c - 1.0) * (0.5 * aspect), (float)r * 0.25);
                }
            }
            else if (vid < 41u)
            {
                uint kf = vid - 32u, rf = kf / 3u, cf = kf - 3u * rf;
                xy = float2(((float)cf - 1.0) * (0.5 * aspect), (float)rf * 0.5);
            }
            return xy;
        }
    #endif

    #if defined(_SHRUB_TREELEAF)
        // Task 7h: the crown-normal centre of a leaf's / card's volume (ShrubSystem: the packed table, + the variant's first)
        float4 ShrubLobeOf(ShrubLeaf l)
        {
        #if defined(_SHRUB_INSTANCED)
            return _ShrubLobes[(uint)s_ShrubVar.firstVolume + (l.volumeRank & 0xFFFFu)];
        #else
            return _ShrubLobes[l.volumeRank & 0xFFFFu];
        #endif
        }

        // A clump card (shape 2): the centre = the moved twig point + the rest offset turned by the segment's frame at t;
        // half-size h = (reach - |offset|) / sqrt 2, x the grow about the centre; bent back along its normal by
        // bend x 2 (x^2 + y^2) (the corner's sag at the corners); so every point stays within (reach + bend) x grow of the
        // twig point (CSLeafCull's sphere). No flutter: the card rides its twig rigidly.
        ShrubV ShrubClumpVertex(uint vid, ShrubLeaf l, ShrubLeafVolume vol, ShrubVolState vs, float3 restBase, float3 base,
                                float4 qt, float3 up0, float3 n0, uint hash, bool prev)
        {
            precise float reach = f16tof32(l.sizePetiole & 0xFFFFu);
            precise float bend = f16tof32(l.sizePetiole >> 16);
            precise float3 restC = vol.attachPoint.xyz + l.localPos;
            precise float3 off = restC - restBase;
            precise float h = max(reach - length(off), 0.0) * 0.70710678;
            precise float3 centre = base + ShrubQRotate(qt, off);

            float3 cW = ShrubToWorld(vol.centreRadius.xyz, false);
            float dist = distance(cW, _ShrubEye.xyz);
            float keep = ShrubKeepFraction(dist, _ShrubThin);
            float grow = min(rsqrt(max(keep, 0.05)), 1.7);

            precise float3 Y = ShrubQRotate(qt, up0);
            precise float3 N = ShrubQRotate(qt, n0);
            // toward the eye by distance (continuous: an edge-on card turns by its sign)
            float bb = lerp(_ShrubClump.x, _ShrubClump.y, smoothstep(_ShrubShade.z, _ShrubShade.w, dist));
        #if defined(_SHRUB_INSTANCED)
            precise float3 Vo = normalize(ShrubInstanceToObject(s_ShrubInst, _ShrubEye.xyz) - centre);
        #else
            precise float3 Vo = normalize(_ShrubEyeObj.xyz - centre);
        #endif
            precise float nv = dot(N, Vo);
            N = normalize(N + Vo * (2.0 * bb * clamp(nv * 4.0, -1.0, 1.0)));
            Y = normalize(Y - N * dot(Y, N));
            precise float3 X = cross(N, Y);

            float2 xy = ShrubCardVertexXY(vid, 1.0) - float2(0.0, 0.5);
            precise float sz = 2.0 * h * grow;
            precise float3 p = centre + X * (xy.x * sz) + Y * (xy.y * sz) - N * (bend * grow * 2.0 * dot(xy, xy));

            // the pad's wind rotation now (its attach frame x the volume's own sway)
            float4 a0, a1; float3 ap;
            ShrubFrame((uint)vol.attachSegment, prev, a0, a1, ap);
            float4 qa = ShrubFrameAt(a0, a1, vol.radii.w);
            float4 dq = ShrubQFromRotVec(0.5 * vs.rot.xyz);
            // pad and crown normals both in the rest frame (the rest centre), then turned by the pad's wind rotation
            // (qv = dq qa vol.rotation; at rest qv = vol.rotation): one frame for both
            float4 qr = vol.rotation;
            float3 loc = ShrubQRotate(float4(-qr.xyz, qr.w), restC - vol.centreRadius.xyz) / max(vol.radii.xyz, 1e-3);
            float3 volN = ShrubQRotate(qr, normalize(loc / max(vol.radii.xyz, 1e-3) + 1e-6));
            // the crown's ellipsoid normal at the rest centre, mixed in: the mass reads as one crown
        #if defined(_SHRUB_INSTANCED)
            float3 cc = s_ShrubVar.restCentre, ce = max(s_ShrubVar.restExtents, 0.05);
        #else
            float3 cc = _ShrubCrownCentre.xyz, ce = max(_ShrubCrownExtents.xyz, 0.05);
        #endif
            float3 cl = (restC - cc) / ce;
            float3 crownN = normalize(cl / ce + 1e-6);
            // Task 7c merged crown: the card's own rest normal is the field's blurred normal, its AO baked (hash bits 4-9)
            bool merged = _ShrubCrown.y > 0.5;
            float3 nRest = merged ? n0 : normalize(lerp(volN, crownN, _ShrubClump.w) + 1e-6);
            float3 nMass = ShrubQRotate(ShrubQMul(dq, qa), nRest);
            nMass = ShrubCrownBlendN(nMass, restC, ShrubLobeOf(l), vol.attachPoint.xyz, ShrubQMul(dq, qa), _ShrubCrownNormal);   // Task 7h
            // AO: depth in the pad x depth in the crown x the underside (merged: the baked crown AO x the underside)
            float aoMass = merged ? (float)((hash >> 4) & 63u) * (1.0 / 63.0)
                                  : lerp(1.0 - _InnerShade, 1.0, smoothstep(0.15, 1.0, length(loc))) * lerp(0.6, 1.0, smoothstep(0.35, 1.0, length(cl)));
            float ao = aoMass * lerp(_ShrubClump.z, 1.0, saturate(0.5 + 0.5 * nMass.y));

            ShrubV o = (ShrubV)0;
            precise float3 pw = ShrubToWorld(p, prev);
            o.posWS = pw;
            o.normalWS = ShrubToWorldDir(N);
            o.tangentWS = float4(ShrubToWorldDir(Y), 1.0);
            o.uv = float4(xy, 0.0, smoothstep(_ShrubShade.x, _ShrubShade.y, dist));
            o.volN = ShrubToWorldDir(ShrubPuffN(nMass, X * (2.0 * xy.x) + Y * (2.0 * xy.y), _ShrubCrownNormal.y));
            o.ao = ao;
            o.hash = hash;
            o.debug = length(vs.rot.xyz);
            o.level = 5.0;
        #if defined(_SHRUB_INSTANCED)
            o.lodFade = 0.0;
        #endif
            return o;
        }
    #endif

    #if defined(_SHRUB_TREELEAF)
        // A frond card (shape 3, Task 7c pines): from its base = the moved twig point + the rest offset turned by the
        // segment's frame at t, along its spine A (tipOct) for L = (reach - |offset|) / FrondReach, FrondAspect x L wide,
        // x the grow about the base; folded back along -N by fold x W x |x| / (W / 2) (a V across the spine) and sagging
        // by droop x L x y^2 (object down; droop from hash bits 4-9, + hangs, - turns up): every point stays within
        // (reach + extra) x grow of the twig point (CSLeafCull's sphere, extra in the petiole slot). Turned toward the eye
        // about its spine only (the spray keeps its direction). Lit by the pad's mass normal, as a clump card.
        ShrubV ShrubFrondVertex(uint vid, ShrubLeaf l, ShrubLeafVolume vol, ShrubVolState vs, float3 restBase, float3 base,
                                float4 qt, float3 a0r, float3 n0, uint hash, bool prev)
        {
            precise float reach = f16tof32(l.sizePetiole & 0xFFFFu);
            precise float3 restB = vol.attachPoint.xyz + l.localPos;
            precise float3 off = restB - restBase;
            precise float L = max(reach - length(off), 0.0) * (1.0 / SHRUB_FROND_REACH);
            precise float3 b = base + ShrubQRotate(qt, off);
            float droop = (float)((hash >> 4) & 63u) * (0.6 / 63.0) - 0.3;

            float3 cW = ShrubToWorld(vol.centreRadius.xyz, false);
            float dist = distance(cW, _ShrubEye.xyz);
            float keep = ShrubKeepFraction(dist, _ShrubThin);
            float grow = min(rsqrt(max(keep, 0.05)), 1.7);
            L *= grow;

            precise float3 A = ShrubQRotate(qt, a0r);
            precise float3 N = ShrubQRotate(qt, n0);
            float bb = lerp(_ShrubClump.x, _ShrubClump.y, smoothstep(_ShrubShade.z, _ShrubShade.w, dist));
        #if defined(_SHRUB_INSTANCED)
            precise float3 Vo = normalize(ShrubInstanceToObject(s_ShrubInst, _ShrubEye.xyz) - b);
        #else
            precise float3 Vo = normalize(_ShrubEyeObj.xyz - b);
        #endif
            precise float nv = dot(N, Vo);
            N = N + Vo * (2.0 * bb * clamp(nv * 4.0, -1.0, 1.0));
            N = N - A * dot(N, A);
            N = dot(N, N) > 1e-10 ? normalize(N) : ShrubQRotate(qt, n0);
            precise float3 X = cross(N, A);

            float2 xy = ShrubCardVertexXY(vid, SHRUB_FROND_ASPECT);   // x in +-aspect / 2, y in 0..1 (base .. tip)
            // Task 7h leafy-twig card: the near rows narrowed to the spray's outline (the far strip stays the full card)
            if (_ShrubCrown.w > 0.5 && vid < 32u) xy.x *= ShrubTwigOutline(xy.y);
            float W = SHRUB_FROND_ASPECT * L;
            precise float3 p = b + A * (xy.y * L) + X * (xy.x * L) - N * (_ShrubCrown.z * W * abs(xy.x) * (2.0 / SHRUB_FROND_ASPECT))
                             - float3(0.0, 1.0, 0.0) * (droop * L * xy.y * xy.y);

            // the pad's mass normal and AO, as a clump card's (rest frame, turned by the pad's wind rotation)
            float4 a0, a1; float3 ap;
            ShrubFrame((uint)vol.attachSegment, prev, a0, a1, ap);
            float4 qa = ShrubFrameAt(a0, a1, vol.radii.w);
            float4 dq = ShrubQFromRotVec(0.5 * vs.rot.xyz);
            float4 qr = vol.rotation;
            float3 restM = restB + a0r * (0.5 * L / grow);
            float3 loc = ShrubQRotate(float4(-qr.xyz, qr.w), restM - vol.centreRadius.xyz) / max(vol.radii.xyz, 1e-3);
            float3 volN = ShrubQRotate(qr, normalize(loc / max(vol.radii.xyz, 1e-3) + 1e-6));
        #if defined(_SHRUB_INSTANCED)
            float3 cc = s_ShrubVar.restCentre, ce = max(s_ShrubVar.restExtents, 0.05);
        #else
            float3 cc = _ShrubCrownCentre.xyz, ce = max(_ShrubCrownExtents.xyz, 0.05);
        #endif
            float3 cl = (restM - cc) / ce;
            float3 crownN = normalize(cl / ce + 1e-6);
            float3 nMass = ShrubQRotate(ShrubQMul(dq, qa), normalize(lerp(volN, crownN, _ShrubClump.w) + 1e-6));
            nMass = ShrubCrownBlendN(nMass, restM, ShrubLobeOf(l), vol.attachPoint.xyz, ShrubQMul(dq, qa), _ShrubCrownNormal);   // Task 7h
            float ao = lerp(1.0 - _InnerShade, 1.0, smoothstep(0.15, 1.0, length(loc)))
                     * lerp(0.6, 1.0, smoothstep(0.35, 1.0, length(cl)))
                     * lerp(_ShrubClump.z, 1.0, saturate(0.5 + 0.5 * nMass.y));
            if (_ShrubCloud.x > 0.5) ao = (float)((hash >> 10) & 63u) * (1.0 / 63.0);   // Task 7j: the baked clump AO

            ShrubV o = (ShrubV)0;
            precise float3 pw = ShrubToWorld(p, prev);
            o.posWS = pw;
            o.normalWS = ShrubToWorldDir(N);
            o.tangentWS = float4(ShrubToWorldDir(A), 1.0);
            // the atlas cell's p in [-0.5, 0.5]^2 (ShrubLeafSurface's clump branch): x over the width, y base .. tip
            o.uv = float4(xy.x * (1.0 / SHRUB_FROND_ASPECT), xy.y - 0.5, 0.0, smoothstep(_ShrubShade.x, _ShrubShade.y, dist));
            o.volN = ShrubToWorldDir(ShrubPuffN(nMass, X * (xy.x * (2.0 / SHRUB_FROND_ASPECT)) + A * (2.0 * xy.y - 1.0), _ShrubCrownNormal.y));
            o.ao = ao;
            o.hash = hash;
            o.debug = length(vs.rot.xyz);
            o.level = 5.0;
        #if defined(_SHRUB_INSTANCED)
            o.lodFade = 0.0;
        #endif
            return o;
        }
    #endif


    #if defined(_SHRUB_TREELEAF) && defined(_SHRUB_INSTANCED)
        // The leaf LODs' corners (Task 7d), in the near shape's parametric xy (so ShrubLeafSurface cuts the same outline
        // at every LOD): mid (vid 48..53) 2 rows x 3 columns (left edge, midrib, right edge: the fold), far / shadow
        // quad (vid 56..59) 2 x 2. Rows at the shape's ends: leaf -petFrac .. 1 (the widest fitted row + the stalk
        // margin), cards 0 .. 1 x +-aspect / 2 (clump cards then shift by -0.5 like ShrubClumpVertex).
        float2 ShrubLodVertexXY(uint vid, bool card, float petFrac, float R, float aspect)
        {
            uint q = vid >= 56u ? vid - 56u : vid - 48u;
            uint cols = vid >= 56u ? 2u : 3u;
            uint r = q / cols, c = q - cols * r;
            float hw = card ? 0.5 * aspect : 0.5201 * R + 0.003;
            float x = cols == 2u ? (c == 0u ? -hw : hw) : ((float)c - 1.0) * hw;
            return float2(x, r == 0u ? (card ? 0.0 : -petFrac) : 1.0);
        }

        // One corner of a drawn-leaf record (= the old ShrubBuildVertex / ShrubClumpVertex / ShrubFrondVertex placement,
        // their per-leaf part read from the record; world space).
        ShrubV ShrubDrawnVertex(ShrubVIn v, bool prev)
        {
            uint2 entry = _ShrubPartList[_ShrubListOffset + v.iid];
            ShrubDrawnLeaf r = _ShrubDrawn[entry.x];
            precise float3 base = asfloat(r.a.xyz);
            precise float L = asfloat(r.a.w);
            precise float s0 = f16tof32(r.c.x & 0xFFFFu);
            uint hash = r.b.w & 0xFFFFu;
            precise float3 T = normalize(ShrubOctDecode(r.b.x));
            precise float3 N = normalize(ShrubOctDecode(r.b.y));
            if (prev)
            {
                base += float3(f16tof32(r.d.x & 0xFFFFu), f16tof32(r.d.x >> 16), f16tof32(r.d.y & 0xFFFFu));
                T = normalize(ShrubOctDecode(r.d.z));
                N = normalize(ShrubOctDecode(r.d.w));
            }
            precise float3 X = cross(N, T);
            uint kind = (uint)(_ShrubTreeLeaf.x + 0.5);
            bool card = kind >= 1u;
            float aspect = kind == 3u ? SHRUB_FROND_ASPECT : kind == 2u ? 1.0 : _ShrubTreeLeaf.w;
            float petFrac = kind <= 1u ? s0 / max(L, 1e-4) : 0.0;   // the needle card keeps the leaf's (its uv.z)
            float2 xy = v.vid >= 48u ? ShrubLodVertexXY(v.vid, card, petFrac, _WidthRatio, aspect)
                      : card ? ShrubCardVertexXY(v.vid, aspect) : ShrubLeafVertexXY(v.vid, petFrac, _WidthRatio);
            // Task 7h leafy-twig card: the near rows narrowed to the spray's outline (= ShrubFrondVertex)
            if (kind == 3u && _ShrubCrown.w > 0.5 && v.vid < 32u) xy.x *= ShrubTwigOutline(xy.y);
            float far = (float)(r.b.w >> 24) * (1.0 / 255.0);
            // one placement for every shape, selected (no branches: the passes' position code stays one expression)
            float2 q = kind == 2u ? xy - float2(0.0, 0.5) : xy;   // clump cards: centred (ShrubClumpVertex)
            float fold = lerp(0.08, 0.2, (r.c.y & 0xFFu) * (1.0 / 255.0));
            float cup = lerp(0.05, 0.16, ((r.c.y >> 8) & 0xFFu) * (1.0 / 255.0));
            float arch = lerp(0.04, 0.15, ((r.c.y >> 16) & 0xFFu) * (1.0 / 255.0));
            precise float z = ShrubLeafShape(q, fold, cup, arch).x;
            // leaf / needle: petiole + blade along T, the fold / cup / arch along N; clump card: sagged back by 2 bend x
            // r^2; frond: the V fold (_ShrubCrown.z frond widths) and the droop (world down x sag x y^2)
            precise float2 curl = ShrubCurl(q.y, kind == 0u ? _ShrubBig.y : 0.0);
            precise float aT = (kind <= 1u ? s0 : 0.0) + curl.x * L;
            precise float aN = kind == 2u ? -s0 * dot(q, q) : kind == 3u ? -(_ShrubCrown.z * 2.0 * L * abs(q.x)) : (z - curl.y) * L;
            float3 droop = kind == 3u ? float3(f16tof32(r.c.z & 0xFFFFu), f16tof32(r.c.z >> 16), f16tof32(r.c.w & 0xFFFFu)) : float3(0.0, 0.0, 0.0);
            precise float3 p = base + T * aT + X * (q.x * L) + N * aN - droop * (L * q.y * q.y);
            // an entry whose record the full pool could not hold (CSLeafCullTree): NaN, the rasteriser drops it
            p = entry.x == 0xFFFFFFFFu ? asfloat(0x7FC00000u).xxx : p;
            float4 uv = kind == 3u ? float4(q.x * (1.0 / SHRUB_FROND_ASPECT), q.y - 0.5, 0.0, far) : float4(q, petFrac, far);
            ShrubV o = (ShrubV)0;
            o.posWS = p;
            o.normalWS = N;
            o.tangentWS = float4(T, 1.0);
            o.uv = uv;
            // the record's mass normal (Task 7h: crown-blended in the cull), puffed round the card's / leaf's own centre
            float hwP = kind == 2u ? 0.5 : card ? 0.5 * aspect : 0.5 * _WidthRatio;
            o.volN = ShrubPuffN(normalize(ShrubOctDecode(r.b.z)), X * (q.x / hwP) + T * (kind == 2u ? 2.0 * q.y : 2.0 * q.y - 1.0), _ShrubCrownNormal.y);
            o.ao = (float)((r.b.w >> 16) & 0xFFu) * (1.0 / 255.0);
            o.hash = hash;
            o.debug = f16tof32(r.c.x >> 16);
            o.level = 5.0;
            o.lodFade = 0.0;
            return o;
        }
    #endif

    #if defined(_SHRUB_TREELEAF) && defined(_SHRUB_INSTANCED)
        ShrubV ShrubBuildVertexPerVertex(ShrubVIn v, bool prev);
        ShrubV ShrubBuildVertex(ShrubVIn v, bool prev)
        {
        #if defined(SHRUB_PREP_FORCE)
            return ShrubDrawnVertex(v, prev);
        #else
            // the records, or the old per-vertex path (A/B); both arms whole, one return (the passes' flow stays alike)
            ShrubV o;
            [branch] if (_ShrubLeafPrep > 0.5) o = ShrubDrawnVertex(v, prev);
            else o = ShrubBuildVertexPerVertex(v, prev);
            return o;
        #endif
        }
        ShrubV ShrubBuildVertexPerVertex(ShrubVIn v, bool prev)
    #else
        ShrubV ShrubBuildVertex(ShrubVIn v, bool prev)
    #endif
        {
        #if defined(_SHRUB_INSTANCED)
            uint2 entry = _ShrubPartList[_ShrubListOffset + v.iid];
            ShrubBindInstance(entry.x);
            ShrubLeaf l = _Leaves[(uint)s_ShrubVar.firstLeaf + entry.y];
        #else
            uint li = _VisibleLeaves[_ShrubLeafRegion + v.iid];
            ShrubLeaf l = _Leaves[li];
        #endif
            uint vi = l.volumeRank & 0xFFFFu;
            uint seg = l.segmentT & 0xFFFFFu;
            float t = (l.segmentT >> 20) * (1.0 / 4095.0);
            precise float L = f16tof32(l.sizePetiole & 0xFFFFu);
            precise float pet = f16tof32(l.sizePetiole >> 16);
            float3 tip0 = ShrubOctDecode(l.tipOct);
            float roll = (l.rollHash & 0xFFFFu) * (6.2831853 / 65535.0);
            uint hash = l.rollHash >> 16;
            float3 n0 = ShrubLeafNormal(tip0, roll);

        #if defined(_SHRUB_INSTANCED)
            ShrubSegment s = _Segments[(uint)s_ShrubVar.firstSegment + seg];
            ShrubLeafVolume vol = _Volumes[(uint)s_ShrubVar.firstVolume + vi];
            ShrubVolState vs = ShrubSlotVolState(vi);
        #else
            ShrubSegment s = _Segments[seg];
            ShrubLeafVolume vol = _Volumes[vi];
            ShrubVolState vs = _VolState[vi];
        #endif
            float4 q0, q1; float3 pivot;
            ShrubFrame(seg, prev, q0, q1, pivot);

            // petiole base: on the twig's line at t, moved with the twig (never off it)
            precise float3 restBase = s.pivotLength.xyz + s.axisRadius0.xyz * (s.pivotLength.w * t);
            precise float3 base = ShrubMovePoint(q0, q1, pivot, s, t, restBase);
            precise float4 qt = ShrubFrameAt(q0, q1, t);
        #if defined(_SHRUB_TREELEAF)
            // Task 7h calmer foliage: the leaf / card turns with its twig only 1 - calm of the twig's own turn beyond the
            // pad's branch frame (its attach segment at the attach t); its base stays the moved twig point
            [branch] if (_ShrubCrownNormal.w > 0.0)
            {
                float4 c0, c1; float3 cp;
                ShrubFrame((uint)vol.attachSegment, prev, c0, c1, cp);
                qt = ShrubFrameAt(ShrubFrameAt(c0, c1, vol.radii.w), qt, 1.0 - _ShrubCrownNormal.w);
            }
            ShrubV oClump = (ShrubV)0;
            bool clumpCard = _ShrubTreeLeaf.x > 1.5;
            [branch] if (clumpCard)
            {
                [branch] if (_ShrubTreeLeaf.x > 2.5) oClump = ShrubFrondVertex(v.vid, l, vol, vs, restBase, base, qt, tip0, n0, hash, prev);
                else oClump = ShrubClumpVertex(v.vid, l, vol, vs, restBase, base, qt, tip0, n0, hash, prev);
            }
            else
            {
            // Task 7c merged crown: the leaf's petiole base rides its rest offset from the twig point (turned by the
            // segment's frame at t, as a card's centre); the petiole slot holds |offset| + the petiole
            [branch] if (_ShrubCrown.x > 0.5)
            {
                precise float3 offL = vol.attachPoint.xyz + l.localPos - restBase;
                base += ShrubQRotate(qt, offL);
                pet = max(pet - length(offL), 0.0);
            }
        #endif
            precise float3 T = ShrubQRotate(qt, tip0);
            precise float3 N = ShrubQRotate(qt, n0);

            // distance thinning per volume: kept leaves grow so the volume keeps its cover
            float3 cW = ShrubToWorld(vol.centreRadius.xyz, false);
            float dist = distance(cW, _ShrubEye.xyz);
            float keep = ShrubKeepFraction(dist, _ShrubThin);
            float grow = min(rsqrt(max(keep, 0.05)), 1.7);
            L *= grow;
            pet *= lerp(1.0, grow, 0.5);

            // --- the body about the petiole base: stream / press / flutter (the volume's wind, this or last frame)
            float4 wv = prev ? vs.windPrev : vs.wind;
            float U = length(wv.xyz);
            float3 dir = U > 1e-4 ? wv.xyz / U : float3(0.0, 0.0, 0.0);
            float gust = saturate(wv.w);
            float lean = ShrubLean(U) * (1.0 + SHRUB_GUST_GAIN * gust);
            float sLeaf = saturate(length(l.localPos) / max(vol.centreRadius.w, 1e-3));
            float3 rel = ShrubQRotate(qt, l.localPos);
            float side = dot(rel, dir) / max(length(rel), 1e-4);      // +1 downwind side .. -1 upwind side
            float hs1 = ShrubHash01(hash * 0x9E37u + 1u), hs2 = ShrubHash01(hash * 0x85EBu + 7u), hs3 = ShrubHash01(hash * 0xC2B2u + 3u);
            // stream: the tip turns with the wind, most on the downwind / outer side
            float aS = SHRUB_LEAF_STREAM * lean * (0.3 + 0.7 * sLeaf) * (0.35 + 0.65 * saturate(side + 0.3));
            float4 qb = ShrubQFromRotVec(cross(T, dir) * aS);
            // press: on the upwind side the face that meets the wind turns to it
            // (continuous: the face's sign weight goes through 0 edge-on instead of flipping)
            float aP = SHRUB_LEAF_PRESS * lean * saturate(-side) * (0.4 + 0.6 * sLeaf);
            qb = ShrubQMul(ShrubQFromRotVec(cross(N, -dir) * (aP * clamp(-4.0 * dot(N, dir), -1.0, 1.0))), qb);   // turns N toward -dir (re-review fix)
            // flutter: twist about the petiole + a flap, growing outward; a second, faster oscillator takes over in gusts
            float tau = prev ? _WindSwayTime.y : _WindSwayTime.x;
            float f1 = ShrubSnapHz(lerp(2.8, 4.6, hs1)), f2 = ShrubSnapHz(lerp(5.0, 7.5, hs2));
            float ph = 6.2831853 * hs3;
            float osc = lerp(sin(6.2831853 * f1 * tau + ph), sin(6.2831853 * f2 * tau + 2.0 * ph), gust);
            float flap = sin(6.2831853 * ShrubSnapHz(f1 * 1.31) * tau + 3.0 * ph);
            float amp = min((0.03 * saturate(U) + 0.26 * ShrubLean(U) + 0.3 * gust * sqrt(ShrubLean(U))) * (0.35 + 0.65 * sLeaf), 0.6);
        #if defined(_SHRUB_TREELEAF)
            amp *= 1.0 - _ShrubCrownNormal.w;   // Task 7h calmer foliage: less flutter
        #endif
            precise float3 Tb = ShrubQRotate(qb, T), Nb = ShrubQRotate(qb, N);
            precise float3 Xb = normalize(cross(Nb, Tb));
            precise float4 qf = ShrubQMul(ShrubQFromRotVec(Tb * (amp * osc)), ShrubQFromRotVec(Xb * (0.55 * amp * flap)));
            T = ShrubQRotate(qf, Tb);
            N = ShrubQRotate(qf, Nb);

            // --- billboard blend: far leaves turn toward the eye (continuous: an edge-on leaf turns by its sign)
            float bb = _BillboardMax * smoothstep(_ShrubShade.z, _ShrubShade.w, dist);
        #if defined(_SHRUB_INSTANCED)
            precise float3 Vo = normalize(ShrubInstanceToObject(s_ShrubInst, _ShrubEye.xyz) - base);
        #else
            precise float3 Vo = normalize(_ShrubEyeObj.xyz - base);
        #endif
            precise float nv = dot(N, Vo);
            N = normalize(N + Vo * (2.0 * bb * clamp(nv * 4.0, -1.0, 1.0)));
            T = normalize(T - N * dot(T, N));
            precise float3 X = cross(N, T);

            // --- the vertex
            float fold = lerp(0.08, 0.2, hs1), cup = lerp(0.05, 0.16, hs2), arch = lerp(0.04, 0.15, hs3);
            float petFrac = pet / max(L, 1e-4);
        #if defined(_SHRUB_TREELEAF)
            float2 xy = _ShrubTreeLeaf.x > 0.5 ? ShrubCardVertexXY(v.vid, _ShrubTreeLeaf.w) : ShrubLeafVertexXY(v.vid, petFrac, _WidthRatio);
        #else
            float2 xy = ShrubLeafVertexXY(v.vid, petFrac, _WidthRatio);
        #endif
            precise float z = ShrubLeafShape(float2(xy.x, xy.y), fold, cup, arch).x;
        #if defined(_SHRUB_TREELEAF)
            precise float2 curl = ShrubCurl(xy.y, _ShrubTreeLeaf.x > 0.5 ? 0.0 : _ShrubBig.y);
            precise float3 p = base + T * (pet + curl.x * L) + X * (xy.x * L) + N * ((z - curl.y) * L);
        #else
            precise float3 p = base + T * (pet + xy.y * L) + X * (xy.x * L) + N * (z * L);
        #endif

            // --- the volume's ellipsoid now (it rides on its attach segment)
        #if defined(_SHRUB_INSTANCED)
            ShrubSegment as = _Segments[(uint)s_ShrubVar.firstSegment + (uint)vol.attachSegment];
        #else
            ShrubSegment as = _Segments[vol.attachSegment];
        #endif
            float4 a0, a1; float3 ap;
            ShrubFrame((uint)vol.attachSegment, prev, a0, a1, ap);
            float4 qa = ShrubFrameAt(a0, a1, vol.radii.w);
            float3 attachNow = ap + ShrubQRotate(qa, vol.attachPoint.xyz - as.pivotLength.xyz);
            // + about half the volume's own deformation (its twigs bend by it in steps, the outer ones most)
            float4 dq = ShrubQFromRotVec(0.5 * vs.rot.xyz);
            float4 qv = ShrubQMul(dq, ShrubQMul(qa, vol.rotation));
            float3 centreNow = attachNow + ShrubQRotate(dq, ShrubQRotate(qa, vol.centreRadius.xyz - vol.attachPoint.xyz));
            float3 loc = ShrubQRotate(float4(-qv.xyz, qv.w), base - centreNow) / max(vol.radii.xyz, 1e-3);
            float3 volN = ShrubQRotate(qv, normalize(loc / max(vol.radii.xyz, 1e-3) + 1e-6));

            ShrubV o;
            precise float3 pw = ShrubToWorld(p, prev);
            o.posWS = pw;
            o.normalWS = ShrubToWorldDir(N);
            o.tangentWS = float4(ShrubToWorldDir(T), 1.0);
            o.uv = float4(xy, petFrac, smoothstep(_ShrubShade.x, _ShrubShade.y, dist));
        #if defined(_SHRUB_TREELEAF)
            // Task 7h crown normal (from the rest petiole base; the pad's wind rotation) and puffiness round the blade's middle
            float3 restPL = _ShrubCrown.x > 0.5 ? vol.attachPoint.xyz + l.localPos : restBase;
            volN = ShrubCrownBlendN(volN, restPL, ShrubLobeOf(l), vol.attachPoint.xyz, ShrubQMul(dq, qa), _ShrubCrownNormal);
            volN = ShrubPuffN(volN, X * (xy.x / (0.5 * (_ShrubTreeLeaf.x > 0.5 ? _ShrubTreeLeaf.w : _WidthRatio))) + T * (2.0 * xy.y - 1.0), _ShrubCrownNormal.y);
        #endif
            o.volN = ShrubToWorldDir(volN);
            o.ao = lerp(1.0 - _InnerShade, 1.0, smoothstep(0.15, 1.0, length(loc)));
        #if defined(_SHRUB_TREELEAF)
            if (_ShrubCloud.x > 1.5) o.ao = (float)((hash >> 10) & 63u) * (1.0 / 63.0);   // leafy shoots: the baked crown shade (ShrubLeafShade)
        #endif
            o.hash = hash;
            o.debug = length(vs.rot.xyz) * sLeaf + amp * 0.5;
            o.level = 5.0;
        #if defined(_SHRUB_INSTANCED)
            o.lodFade = 0.0;
        #endif
        #if defined(_SHRUB_TREELEAF)
            oClump = o;
            }
            return oClump;
        #else
            return o;
        #endif
        }
    #endif

    #if defined(_SHRUB_PART)
        // ---- berries and flowers (bramble plan 2026-12-22 Task 3; Materials/ShrubPart.mat, ShrubPartInstanced.mat) ----
        // One ShrubPart record per instance, 13 vertices: 0 the body centre, 1-8 an octagon around it (berry: a card
        // through the berry's centre turned to the eye / the light, the ellipsoid ray-cast per pixel with its own depth;
        // flower: a shallow cup facing along the stalk, five petals cut per pixel), 9-12 the stalk as a ribbon turned to
        // the view. The stalk base sits on the shoot segment's line at t, moved by that segment's frames (the leaf rule),
        // so a part cannot come off its shoot in any wind or at any LOD; the body rides the stalk rigidly. The base's
        // rest point is offset from that line onto the shoot's bark centreline (a thick shoot is a Hermite curve), and
        // moves by the same frame at t as the bark ring there: it stays inside the drawn shoot.
        // Berry texture set (Textures/Shrub/Berry_Drupelet_*, SOURCES.md): one whole berry as a full-sphere octahedral map
        // in the berry frame (+Z centre -> calyx), clamp; the normal is OBJECT-space in that frame, linear (decoded by
        // hand, never UnpackNormal); mask R gloss, G AO, B height, A sepal.
        StructuredBuffer<ShrubPart> _ShrubParts;   // ShrubData.Parts (ShrubSystem: packed, + the part variant's firstLeaf)
        TEXTURE2D(_BerryAlbedo);
        TEXTURE2D(_BerryNormal);
        TEXTURE2D(_BerryMask); SAMPLER(sampler_BerryMask);   // the mask is read in every pass (the depth clip), so its sampler always has its texture; Unity rejects a sampler whose texture a pass strips
        half4 _BerryGreen, _BerryRed, _BerryBlack, _BerrySepal;   // ShrubSpecies (property block), linear
        float4 _BerryGloss;                                        // smoothness scale green, red, black
        half4 _PetalColour, _PetalBlush, _FlowerCentre, _StalkColour;

        #define SHRUB_STALK_RADIUS 0.0009     // m (x the instance scale)
        #define SHRUB_FLOWER_CUP 0.22         // rim rise of the flower cup, in flower radii
        #define SHRUB_CARD_RING 1.0823922     // 1 / cos(22.5 deg): the octagon holds the unit circle
        #define SHRUB_BERRY_TEXELS 362.0      // texels across a hemisphere of the 512 oct map (mip pick)
        #define SHRUB_BERRY_BUMPS 0.07        // the outline is cut in by up to this x radius over the seams (mask B)

        struct ShrubPartV
        {
            float3 posWS;
            float3 prevWS;   // this vertex last frame (MotionVectors; flower and stalk)
            float2 uv;       // body: card / petal-plane coordinates in body radii; stalk: (across -1..1, along 0..1)
            float3 centre;   // berry / flower centre (world)
            float radius;    // body radius across (world)
            float3 axisX;    // body frame X (world)
            float3 axisZ;    // berry: centre -> calyx; flower: its facing (out along the stalk); stalk: base -> calyx
            float stalk;     // 1 on the stalk ribbon
            float lod;       // berry texture mip
            uint info;       // kind (bits 0-1) | ripeness unorm8 << 8 | hash << 16
            float3 delta;    // the centre last frame - now (berry MotionVectors)
        };

        float3 ShrubPartPerp(float3 n)
        {
            float3 r = abs(n.y) < 0.99 ? float3(0.0, 1.0, 0.0) : float3(1.0, 0.0, 0.0);
            return normalize(cross(r, n));
        }

        float ShrubPartScale()
        {
        #if defined(_SHRUB_INSTANCED)
            return s_ShrubInst.posScale.w;
        #else
            return length(mul((float3x3)_ShrubO2W, float3(1.0, 0.0, 0.0)));
        #endif
        }

        // The vertex vid of a part (view: the eye, or with viewIsDir the direction toward the light). Every camera pass
        // calls it with the same view (_WorldSpaceCameraPos), so their positions agree bit for bit (precise chain).
        ShrubPartV ShrubPartVertex(ShrubVIn v, bool prev, float3 view, bool viewIsDir)
        {
        #if defined(_SHRUB_INSTANCED)
            uint2 entry = _ShrubPartList[_ShrubListOffset + v.iid];
            ShrubBindInstance(entry.x);
            ShrubPart pr = _ShrubParts[(uint)s_ShrubVar.firstLeaf + entry.y];
            uint seg = pr.segmentT & 0xFFFFFu;
            ShrubSegment s = _Segments[(uint)s_ShrubVar.firstSegment + seg];
            ShrubLeafVolume vol = _Volumes[(uint)s_ShrubVar.firstVolume + (pr.volumeRank & 0xFFFFu)];
        #else
            ShrubPart pr = _ShrubParts[_VisibleLeaves[_ShrubLeafRegion + v.iid]];
            uint seg = pr.segmentT & 0xFFFFFu;
            ShrubSegment s = _Segments[seg];
            ShrubLeafVolume vol = _Volumes[pr.volumeRank & 0xFFFFu];
        #endif
            float t = (pr.segmentT >> 20) * (1.0 / 4095.0);
            float4 q0, q1; float3 pivot;
            ShrubFrame(seg, prev, q0, q1, pivot);
            // the stalk base on the shoot's line at t, moved with the shoot (never off it); the stalk turns with its frame
            // (its rest point is the line point + the offset onto the bark centreline: it moves exactly as the bark ring)
            float3 offset = float3(f16tof32(pr.baseXY & 0xFFFFu), f16tof32(pr.baseXY >> 16), f16tof32(pr.baseZ & 0xFFFFu));
            precise float3 restBase = s.pivotLength.xyz + s.axisRadius0.xyz * (s.pivotLength.w * t) + offset;
            precise float3 base = ShrubMovePoint(q0, q1, pivot, s, t, restBase);
            precise float4 qt = ShrubFrameAt(q0, q1, t);
            precise float3 stalkO = ShrubQRotate(qt, ShrubOctDecode(pr.stalkOct) * f16tof32(pr.reachStalk >> 16));
            precise float3 calO = base + stalkO;
            precise float3 baseW = ShrubToWorld(base, prev);
            precise float3 calW = ShrubToWorld(calO, prev);
            float3 dW = ShrubToWorldDir(stalkO);
            float sc = ShrubPartScale();
            // distance thinning (the leaves' keep fraction of its volume): a kept part grows by the square root of the
            // leaves' growth (the cull's sphere grows by the full amount)
            float dist = distance(ShrubToWorld(vol.centreRadius.xyz, false), _ShrubEye.xyz);
            float grow = min(rsqrt(max(ShrubKeepFraction(dist, _ShrubThin), 0.05)), 1.7);
            precise float rW = f16tof32(pr.kindRipeSize >> 16) * sqrt(grow) * sc;
            bool flower = (pr.kindRipeSize & 3u) == SHRUB_PART_FLOWER;

            // the body frame: Z (berry: centre -> calyx; flower: out along the stalk), X / Y spun about it by the roll
            precise float3 Z = flower ? dW : -dW;
            float3 X0 = ShrubPartPerp(Z), Y0 = cross(Z, X0);
            float sr, cr;
            sincos((pr.rollHash & 0xFFFFu) * (6.2831853 / 65535.0), sr, cr);
            precise float3 X = X0 * cr + Y0 * sr;
            precise float3 Y = cross(Z, X);
            precise float3 c = flower ? calW : calW + dW * (SHRUB_BERRY_ELONGATION * rW);

            ShrubPartV o;
            o.centre = c;
            o.radius = rW;
            o.axisX = X;
            o.axisZ = Z;
            o.info = (pr.kindRipeSize & 0xFF03u) | (pr.rollHash & 0xFFFF0000u);
            o.stalk = 0.0;
            o.delta = 0.0;
            precise float3 p;
            if (v.vid >= 9u)
            {
                // the stalk: base -> calyx (a little into the berry), a ribbon turned to the view
                uint k = v.vid - 9u;
                float along = k >= 2u ? 1.0 : 0.0;
                float across = (k & 1u) != 0u ? 1.0 : -1.0;
                precise float3 e = flower ? calW : calW + dW * (0.3 * rW);
                float3 sv = viewIsDir ? view : normalize(view - 0.5 * (baseW + e));
                float3 w = cross(dW, sv);
                w = dot(w, w) > 1e-10 ? normalize(w) : ShrubPartPerp(dW);
                p = lerp(baseW, e, along) + w * (across * SHRUB_STALK_RADIUS * sc);
                o.uv = float2(across, along);
                o.stalk = 1.0;
                o.axisZ = dW;
            }
            else
            {
                float ang = (float)(v.vid - 1u) * 0.78539816;
                float2 cs = v.vid == 0u ? float2(0.0, 0.0) : float2(cos(ang), sin(ang)) * SHRUB_CARD_RING;
                if (flower)
                {
                    p = c + (X * cs.x + Y * cs.y) * rW + Z * (v.vid == 0u ? 0.0 : SHRUB_FLOWER_CUP * rW);
                    o.uv = cs;
                }
                else
                {
                    // the berry card: through its centre, facing the view, wide enough for the ellipsoid's outline
                    // (its long axis 1.2 r, + 4 %; a near eye sees past the centre plane's circle: x D / sqrt(D^2 - R^2))
                    float3 V = viewIsDir ? view : normalize(view - c);
                    float3 A = cross(V, Z);
                    A = dot(A, A) > 1e-8 ? normalize(A) : ShrubPartPerp(V);
                    float3 B = cross(V, A);
                    float R = SHRUB_BERRY_ELONGATION * rW * 1.04;
                    float D = viewIsDir ? 1e4 : distance(view, c);
                    R *= min(D * rsqrt(max(D * D - R * R, 1e-8)), 2.0);
                    p = c + (A * cs.x + B * cs.y) * R;
                    o.uv = cs * (R / max(rW, 1e-6));
                }
            }
            o.posWS = p;
            o.prevWS = p;
            // the berry mip: texels of a hemisphere over the pixels across the berry
            float pxPerM = _ScreenParams.y * 0.5 * UNITY_MATRIX_P[1][1] / (unity_OrthoParams.w > 0.5 ? 1.0 : max(distance(_WorldSpaceCameraPos, c), 1e-3));
            o.lod = log2(max(SHRUB_BERRY_TEXELS / max(2.0 * rW * pxPerM, 1e-4), 1.0));
            return o;
        }

        // Task 1's convention: uv = OctEncode(d), d the unit direction in the berry frame
        float2 ShrubOctEncodeUv(float3 d)
        {
            d /= abs(d.x) + abs(d.y) + abs(d.z);
            float2 sg = float2(d.x >= 0.0 ? 1.0 : -1.0, d.y >= 0.0 ? 1.0 : -1.0);
            float2 xy = d.z >= 0.0 ? d.xy : (1.0 - abs(d.yx)) * sg;
            return xy * 0.5 + 0.5;
        }

        // The ray (origin, dir) against the berry ellipsoid (centre c, radius r across, 1.2 r along Z): pu = the hit on
        // the unit sphere of the berry frame (scaled), rim = the ray's closest approach in that sphere (> 1: a miss).
        void ShrubBerryRay(float3 origin, float3 dir, float3 c, float r, float3 X, float3 Z, out float3 pu, out float rim)
        {
            // precise: the hit feeds SV_Depth, which every camera pass must rebuild bit for bit
            precise float3 Y = cross(Z, X);
            precise float3 s3 = float3(r, r, SHRUB_BERRY_ELONGATION * r);
            precise float3 ro = origin - c;
            precise float3 o = float3(dot(ro, X), dot(ro, Y), dot(ro, Z)) / s3;
            precise float3 d = float3(dot(dir, X), dot(dir, Y), dot(dir, Z)) / s3;
            precise float a = max(dot(d, d), 1e-12), b = dot(o, d), cc = dot(o, o) - 1.0;
            precise float rm = sqrt(max(cc + 1.0 - b * b / a, 0.0));
            precise float disc = max(b * b - a * cc, 0.0);
            precise float3 h = o + d * ((-b - sqrt(disc)) / a);
            rim = rm;
            pu = h;
        }

        // The camera ray through a pixel's world position (perspective: from the eye; orthographic: along the view).
        float3 ShrubPartRay(float3 posWS, out float3 origin)
        {
            if (unity_OrthoParams.w > 0.5)
            {
                float3 f = -UNITY_MATRIX_V[2].xyz;
                precise float3 oo = posWS - f;
                origin = oo;
                return f;
            }
            origin = _WorldSpaceCameraPos;
            precise float3 dd = normalize(posWS - origin);
            return dd;
        }

        // Five petals (obovate, a little separated) around a small centre, in petal-plane coordinates of flower radii.
        float ShrubPetalCoverage(float2 p, uint hash, out float phi, out float rho)
        {
            rho = length(p);
            float th = atan2(p.y, p.x);
            const float sector = 6.2831853 / 5.0;
            float k = round(th / sector);
            phi = th - k * sector;
            float hp = ShrubHash01(hash * 0x9E37u + (uint)(k + 7.0) * 0x2C1Bu);
            float len = lerp(0.86, 1.0, hp);
            float along = rho * cos(phi), across = rho * sin(phi);
            float y = along / len;
            float halfW = 0.36 * (0.62 + 0.45 * saturate(y)) * sqrt(saturate(y * (1.0 - y) * 4.0 + 0.04));
            float petal = min(halfW - abs(across), (1.0 - y) * 0.5);
            return max(petal, 0.26 - rho);
        }

        struct ShrubPartSurf
        {
            float3 posWS;   // the shaded point (berry: on the ellipsoid)
            float3 n;       // shading normal (world, facing the viewer)
            float2 oct;     // berry texture uv
            float rho;      // flower: radius in flower radii
            float phi;      // flower: angle off the petal's midline
            float depth;    // SV_Depth (berry: the ellipsoid's; else the rasterised one)
        };

        // Every camera pass (Forward, DepthOnly, DepthNormals, MotionVectors) runs this, so the clips and the depth agree.
        ShrubPartSurf ShrubPartSurface(float4 positionCS, float3 posWS, float2 uv, float4 centreR, float4 axisX, float4 axisZ, uint info, bool wantNormal)
        {
            ShrubPartSurf o;
            o.posWS = posWS;
            o.oct = 0.0;
            o.rho = 0.0;
            o.phi = 0.0;
            o.depth = positionCS.z;
            float3 origin;
            float3 dir = ShrubPartRay(posWS, origin);
            float3 V = -dir;
            o.n = V;
            if (axisZ.w > 0.5)
            {
                // stalk: a round stem across the ribbon
                float3 w = cross(axisZ.xyz, V);
                w = dot(w, w) > 1e-10 ? normalize(w) : ShrubPartPerp(axisZ.xyz);
                float3 e = cross(w, axisZ.xyz);
                e = dot(e, V) < 0.0 ? -e : e;
                float x = clamp(uv.x, -1.0, 1.0);
                o.n = normalize(w * x + e * sqrt(saturate(1.0 - x * x)));
            }
            else if ((info & 3u) == SHRUB_PART_FLOWER)
            {
                float cov = ShrubPetalCoverage(uv, info >> 16, o.phi, o.rho);
                clip(cov);
                float3 Z = axisZ.xyz, X = axisX.xyz, Y = cross(Z, X);
                float2 rd = uv / max(o.rho, 1e-4);
                float3 radial = X * rd.x + Y * rd.y;
                // the cup's slope, and a soft crumple along each petal
                float crumple = 0.12 * sin(o.rho * 17.0 + (float)(info >> 16) * 0.37) * sin(o.phi * 9.0);
                float3 nf = normalize(Z - radial * (SHRUB_FLOWER_CUP / SHRUB_CARD_RING + crumple));
                o.n = dot(nf, V) < 0.0 ? -nf : nf;
            }
            else
            {
                float3 pu; float rim;
                ShrubBerryRay(origin, dir, centreR.xyz, centreR.w, axisX.xyz, axisZ.xyz, pu, rim);
                float3 du = normalize(pu);
                o.oct = ShrubOctEncodeUv(du);
                // the outline cut in over the seams between drupelets (mask B height: 0 seam, 1 drupelet top)
                float h = SAMPLE_TEXTURE2D_LOD(_BerryMask, sampler_BerryMask, o.oct, axisX.w).b;
                clip(1.0 - SHRUB_BERRY_BUMPS * (1.0 - h) - rim);
                precise float3 X = axisX.xyz, Z = axisZ.xyz, Y = cross(Z, X);
                float r = centreR.w;
                precise float3 hit = centreR.xyz + X * (pu.x * r) + Y * (pu.y * r) + Z * (pu.z * (SHRUB_BERRY_ELONGATION * r));
                o.posWS = hit;
                precise float4 hcs = TransformWorldToHClip(hit);
                precise float dz = hcs.z / hcs.w;
                o.depth = dz;
                float3 nb = du;
                if (wantNormal)
                {
                    float3 tn = SAMPLE_TEXTURE2D_LOD(_BerryNormal, sampler_BerryMask, o.oct, axisX.w).rgb * 2.0 - 1.0;
                    nb = dot(tn, tn) > 1e-4 ? normalize(tn) : du;   // object space in the berry frame
                }
                nb = float3(nb.x, nb.y, nb.z * (1.0 / SHRUB_BERRY_ELONGATION));   // the sphere's normal on the 1.2 x ellipsoid
                o.n = normalize(X * nb.x + Y * nb.y + Z * nb.z);
            }
            return o;
        }

        // The varyings every camera pass shares (one layout: the same interpolation in each, so clips and depth agree).
        struct ShrubPartVaryings
        {
            float4 positionCS : SV_POSITION;
            float3 posWS : TEXCOORD0;
            float4 uvFog : TEXCOORD1;                    // xy uv, z fog
            nointerpolation float4 centreR : TEXCOORD2;  // centre, radius
            nointerpolation float4 axisX : TEXCOORD3;    // X, w berry mip
            nointerpolation float4 axisZ : TEXCOORD4;    // Z, w 1 = stalk
            nointerpolation uint info : TEXCOORD5;
            float3 prevWS : TEXCOORD6;                   // MotionVectors
            nointerpolation float3 delta : TEXCOORD7;    // MotionVectors (berry)
        };

        ShrubPartVaryings ShrubPartOut(ShrubPartV b)
        {
            ShrubPartVaryings o;
            precise float4 pcs = TransformWorldToHClip(b.posWS); o.positionCS = pcs;
            o.posWS = b.posWS;
            o.uvFog = float4(b.uv, ComputeFogFactor(pcs.z), 0.0);
            o.centreR = float4(b.centre, b.radius);
            o.axisX = float4(b.axisX, b.lod);
            o.axisZ = float4(b.axisZ, b.stalk);
            o.info = b.info;
            o.prevWS = b.prevWS;
            o.delta = b.delta;
            return o;
        }

        ShrubPartVaryings ShrubPartVert(ShrubVIn v)
        {
            return ShrubPartOut(ShrubPartVertex(v, false, _WorldSpaceCameraPos, false));
        }

        ShrubPartSurf ShrubPartPixel(ShrubPartVaryings i, bool wantNormal)
        {
            return ShrubPartSurface(i.positionCS, i.posWS, i.uvFog.xy, i.centreR, i.axisX, i.axisZ, i.info, wantNormal);
        }
    #endif

    #if defined(_SHRUB_CORE)
        // ---- the volume core (shrub shell-core plan 2026-12-22; Materials/ShrubCore.mat, ShrubCoreInstanced.mat) -----
        // ShrubCore (ShrubData.cs) is the CPU side: record layout, vertex order, the lumps, the binding, the index buffer.
        StructuredBuffer<ShrubLeaf> _ShrubCores;   // ShrubData.Cores (ShrubSystem: packed, + the core variant's firstLeaf)
        StructuredBuffer<uint> _ShrubCoreBind;     // ShrubData.CoreBind: SHRUB_CORE_VERTS words per core (segment | t << 20)
        float4 _ShrubCoreFade;   // x takeover start (m), y end (m), z the core radius fraction past it, w 0
        float4 _ShrubCoreLook;   // x darken, y AO at the underside, z leafy edge band, w leaf-noise cells per radius

        #define SHRUB_CORE_VERTS 42u   // = ShrubCore.Vertices

        // = ShrubCore.Dir: 0 top pole (+Y of the volume frame), 1 bottom, 2 + 8 r + k ring r at pi (r + 1) / 6, azimuth k / 8
        float3 ShrubCoreDir(uint vid)
        {
            if (vid == 0u) return float3(0.0, 1.0, 0.0);
            if (vid == 1u) return float3(0.0, -1.0, 0.0);
            uint r = (vid - 2u) / 8u, k = (vid - 2u) - 8u * r;
            float st, ct, sp, cp;
            sincos(3.14159265 * (float)(r + 1u) / 6.0, st, ct);
            sincos(6.2831853 * (float)k / 8.0, sp, cp);
            return float3(st * cp, ct, st * sp);
        }

        // = ShrubCore.VertexLump: rings 1 and 3 (near-mesh only) take the mean of their far-ring neighbours' lumps, so they
        // never sink inside the far mesh that casts the shadow (no self-shadow patches on the near core)
        float ShrubCoreLump(uint volHash, uint vid, float amount)
        {
            float h = ShrubBuildHash01(ShrubBuildHash(volHash, vid));
            if (vid >= 2u)
            {
                uint r = (vid - 2u) / 8u;
                if ((r & 1u) != 0u) h = 0.5 * (ShrubBuildHash01(ShrubBuildHash(volHash, vid - 8u)) + ShrubBuildHash01(ShrubBuildHash(volHash, vid + 8u)));
            }
            return 1.0 - amount * h;
        }

        // Leaf blobs (ShrubBlobs.cs): the same mesh as the whole crown's lumps, lit as its leaves
        StructuredBuffer<uint2> _ShrubCoreShape;  // a vertex: f16 metres from the middle | unorm8 baked shade | unorm8 how dense; oct normal
        float4 _ShrubBlob;        // x 1 = blobs, y a leaf (m), z .. w they come in (m)
        float4 _ShrubBlob2;       // x how much the baked shade dims the sun, y the crown's share of a leaf's normal, z 1 = the shadow: all there, w how closed a camera sees them

        struct ShrubCoreV
        {
            float3 geoWS;     // blobs: straight out of the lump (normalWS: the light's normal)
            float3 blob;      // blobs: x a leaf (m), y how dense, z baked shade
            float3 centre;    // blobs: the middle, world
            float3 posWS;
            float3 normalWS;
            float3 local;    // the vertex on the unit core in the volume's rest frame (the noise moves with the core)
            float fade;      // 0 near .. 1 past the takeover
            uint hash;
            float debug;
        };

    #if defined(_SHRUB_INSTANCED)
        ShrubCoreV ShrubBlobVertex(uint vid, uint ci, ShrubLeaf rec, uint seg, ShrubSegment s, float t, bool prev)
        {
            uint2 shape = _ShrubCoreShape[ci * SHRUB_CORE_VERTS + vid];
            float3 d = ShrubCoreDir(vid);
            precise float3 rest = rec.localPos + d * f16tof32(shape.x & 0xFFFFu);
            float4 q0, q1; float3 pivot;
            ShrubFrame(seg, prev, q0, q1, pivot);
            precise float3 p = ShrubMovePoint(q0, q1, pivot, s, t, rest);
            precise float3 pw = ShrubToWorld(p, prev);
            float4 qt = ShrubFrameAt(q0, q1, t);
            float dist = distance(ShrubToWorld(rec.localPos, false), _ShrubEye.xyz);
            ShrubCoreV o;
            o.posWS = pw;
            o.centre = ShrubToWorld(ShrubMovePoint(q0, q1, pivot, s, t, rec.localPos), prev);
            o.normalWS = ShrubToWorldDir(ShrubQRotate(qt, ShrubOctDecode(shape.y)));
            o.geoWS = ShrubToWorldDir(ShrubQRotate(qt, d));
            o.local = rest - rec.localPos;
            o.fade = _ShrubBlob2.z > 0.5 ? 1.0 : smoothstep(_ShrubBlob.z, _ShrubBlob.w, dist);
            // never leaves under 2.5 pixels: twice as large in whole steps, every blob at a distance of its own
            float px = 2.5 * (unity_OrthoParams.w > 0.5 ? 1.0 : dist) * 2.0 / max(abs(UNITY_MATRIX_P._m11) * _ScreenParams.y, 1.0);
            float steps = _ShrubBlob2.z > 0.5 ? 0.0 : max(0.0, floor(log2(max(px / _ShrubBlob.y, 1.0)) + ShrubHash01(rec.rollHash)));
            o.blob = float3(_ShrubBlob.y * exp2(steps), (shape.x >> 24) * (1.0 / 255.0), ((shape.x >> 16) & 0xFFu) * (1.0 / 255.0));
            o.hash = rec.rollHash;
            o.debug = ShrubQAngleOf(ShrubQMul(float4(-q0.xyz, q0.w), q1));
            return o;
        }
    #endif

        ShrubCoreV ShrubCoreVertex(ShrubVIn v, bool prev)
        {
        #if defined(_SHRUB_INSTANCED)
            uint2 entry = _ShrubPartList[_ShrubListOffset + v.iid];
            ShrubBindInstance(entry.x);
            uint ci = (uint)s_ShrubVar.firstLeaf + entry.y;
            ShrubLeaf rec = _ShrubCores[ci];
            ShrubLeafVolume vol = _Volumes[(uint)s_ShrubVar.firstVolume + (rec.volumeRank & 0xFFFFu)];
            uint w = _ShrubCoreBind[ci * SHRUB_CORE_VERTS + v.vid];
            uint seg = w & 0xFFFFFu;
            ShrubSegment s = _Segments[(uint)s_ShrubVar.firstSegment + seg];
        #else
            uint ci = _VisibleLeaves[_ShrubLeafRegion + v.iid];
            ShrubLeaf rec = _ShrubCores[ci];
            ShrubLeafVolume vol = _Volumes[rec.volumeRank & 0xFFFFu];
            uint w = _ShrubCoreBind[ci * SHRUB_CORE_VERTS + v.vid];
            uint seg = w & 0xFFFFFu;
            ShrubSegment s = _Segments[seg];
        #endif
            float t = (w >> 20) * (1.0 / 4095.0);
        #if defined(_SHRUB_INSTANCED)
            [branch] if (_ShrubBlob.x > 0.5) return ShrubBlobVertex(v.vid, ci, rec, seg, s, t, prev);
        #endif
            // the takeover: the core grows toward the whole volume as the leaves fade out (the leaves' distance)
            float dist = distance(ShrubToWorld(vol.centreRadius.xyz, false), _ShrubEye.xyz);
            float fade = smoothstep(_ShrubCoreFade.x, max(_ShrubCoreFade.y, _ShrubCoreFade.x + 1e-3), dist);
            float3 d = ShrubCoreDir(v.vid);
            float lump = ShrubCoreLump(vol.hash, v.vid, rec.localPos.y);
            precise float sc = lerp(rec.localPos.x, _ShrubCoreFade.z, fade) * lump;
            precise float3 restLocal = d * vol.radii.xyz * sc;
            precise float3 rest = vol.centreRadius.xyz + ShrubQRotate(vol.rotation, restLocal);
            // rides on its twig point: the segment's frames at t, as a leaf base or a bark vertex there
            float4 q0, q1; float3 pivot;
            ShrubFrame(seg, prev, q0, q1, pivot);
            precise float3 p = ShrubMovePoint(q0, q1, pivot, s, t, rest);
            float4 qt = ShrubFrameAt(q0, q1, t);
            float3 nO = ShrubQRotate(qt, ShrubQRotate(vol.rotation, normalize(d / max(vol.radii.xyz, 1e-4))));
            ShrubCoreV o;
            precise float3 pw = ShrubToWorld(p, prev);
            o.posWS = pw;
            o.normalWS = ShrubToWorldDir(nO);
            o.local = d * lump;
            o.fade = fade;
            o.geoWS = o.normalWS; o.blob = 0.0; o.centre = pw;
            o.hash = vol.hash;
            o.debug = ShrubQAngleOf(ShrubQMul(float4(-q0.xyz, q0.w), q1));
            return o;
        }

        // 3D value noise 0..1 on an integer lattice (hash per corner), smooth
        float ShrubCoreValueNoise(float3 x, uint seed)
        {
            float3 i = floor(x), f = x - i;
            f = f * f * (3.0 - 2.0 * f);
            int3 c = (int3)i;
            float n000 = ShrubHash01((uint)c.x * 0x8DA6B343u ^ (uint)c.y * 0xD8163841u ^ (uint)c.z * 0xCB1AB31Fu ^ seed);
            float n100 = ShrubHash01((uint)(c.x + 1) * 0x8DA6B343u ^ (uint)c.y * 0xD8163841u ^ (uint)c.z * 0xCB1AB31Fu ^ seed);
            float n010 = ShrubHash01((uint)c.x * 0x8DA6B343u ^ (uint)(c.y + 1) * 0xD8163841u ^ (uint)c.z * 0xCB1AB31Fu ^ seed);
            float n110 = ShrubHash01((uint)(c.x + 1) * 0x8DA6B343u ^ (uint)(c.y + 1) * 0xD8163841u ^ (uint)c.z * 0xCB1AB31Fu ^ seed);
            float n001 = ShrubHash01((uint)c.x * 0x8DA6B343u ^ (uint)c.y * 0xD8163841u ^ (uint)(c.z + 1) * 0xCB1AB31Fu ^ seed);
            float n101 = ShrubHash01((uint)(c.x + 1) * 0x8DA6B343u ^ (uint)c.y * 0xD8163841u ^ (uint)(c.z + 1) * 0xCB1AB31Fu ^ seed);
            float n011 = ShrubHash01((uint)c.x * 0x8DA6B343u ^ (uint)(c.y + 1) * 0xD8163841u ^ (uint)(c.z + 1) * 0xCB1AB31Fu ^ seed);
            float n111 = ShrubHash01((uint)(c.x + 1) * 0x8DA6B343u ^ (uint)(c.y + 1) * 0xD8163841u ^ (uint)(c.z + 1) * 0xCB1AB31Fu ^ seed);
            return lerp(lerp(lerp(n000, n100, f.x), lerp(n010, n110, f.x), f.y), lerp(lerp(n001, n101, f.x), lerp(n011, n111, f.x), f.y), f.z);
        }

        // Leaf-sized cells on the unit core (two octaves), per volume
        float ShrubCoreLeafNoise(float3 local, uint hash)
        {
            float3 x = local * max(_ShrubCoreLook.w, 0.5);
            return 0.65 * ShrubCoreValueNoise(x, hash) + 0.35 * ShrubCoreValueNoise(x * 2.31 + 17.3, hash * 0x9E37u + 5u);
        }

        // The leafy outline: toward the silhouette (seen along view) only the leaf cells stay; > 0 = kept.
        float ShrubCoreCover(float3 local, float3 normalWS, float3 view, uint hash)
        {
            float rim = 1.0 - saturate(abs(dot(normalize(normalWS), view)));
            float band = max(_ShrubCoreLook.z, 1e-3);
            float cut = smoothstep(1.0 - band, 1.0, rim) * step(1e-3, _ShrubCoreLook.z);
            return ShrubCoreLeafNoise(local, hash) - cut + 1e-3;
        }

        // What of a blob's crown one sees at a point of its skin: two layers of separate leaves, each turned its own way, and leaves
        // deeper in behind them. They come in one by one with the fade, and toward the outline only the separate ones are left,
        // so its edge is leaves against the sky.
        struct ShrubBlobHit { precise float cov; uint leaf; float inner; };   // cov <= 0: a gap
        ShrubBlobHit ShrubBlobAt(float3 local, float3 geoWS, float3 view, uint hash, float cell, float dense, float fade)
        {
            ShrubBlobHit o; o.cov = -1.0; o.leaf = 0u; o.inner = 0.0;
            float3 a = abs(local);
            uint side = a.y >= max(a.x, a.z) ? 1u : a.x >= a.z ? 0u : 2u;
            precise float2 uv = (side == 0u ? local.yz : side == 1u ? local.xz : local.xy) / max(cell, 1e-3);
            side += (side == 0u ? local.x : side == 1u ? local.y : local.z) < 0.0 ? 3u : 0u;
            float wide = 0.62 * clamp(_WidthRatio, 0.35, 1.0);
            // one looks through less of a ball toward its edge, and leaves hang in sprays with air between them
            precise float through = (_ShrubBlob2.z > 0.5 ? 1.5 : _ShrubBlob2.w) * saturate(abs(dot(normalize(geoWS), view))) * lerp(0.1, 1.9, smoothstep(0.25, 0.75, ShrubCoreValueNoise(local / max(3.0 * cell, 1e-3) + 17.0, hash)));
            precise float cover = 1.0 - pow(max(1.0 - dense, 0.01), through);
            dense = cover;
            [unroll] for (uint k = 0u; k < 2u; k++)
            {
                precise float2 g = uv + k * float2(0.5, 0.41), f = frac(g) - 0.5;
                int2 c = (int2)floor(g);
                uint h = (uint)c.x * 0x8DA6B343u ^ (uint)c.y * 0xD8163841u ^ (side + 7u * k + 1u) * 0xCB1AB31Fu ^ hash;
                precise float sn, cs;
                sincos(6.2831853 * ShrubHash01(h * 31u + 7u), sn, cs);
                f -= 0.25 * (float2(ShrubHash01(h * 57u + 3u), ShrubHash01(h * 17u + 5u)) - 0.5);
                precise float2 q = float2(cs * f.x - sn * f.y, sn * f.x + cs * f.y);
                precise float cov = wide * (1.0 - q.y * q.y * (1.0 / 0.3844)) - abs(q.x);
                if (o.cov <= 0.0 && cov > 0.0 && ShrubHash01(h) < dense * fade) { o.cov = cov; o.leaf = h; }
            }
            // the rest of the cover the leaves really have
            precise float gaps = 1.0 - min(1.3333 * wide * 0.62, 0.7) * dense, deep = saturate(1.0 - (1.0 - dense) / (gaps * gaps));
            int2 i = (int2)floor(uv / 1.3 + 0.37);
            uint hi = (uint)i.x * 0x8DA6B343u ^ (uint)i.y * 0xD8163841u ^ (side + 23u) * 0xCB1AB31Fu ^ hash;
            if (o.cov <= 0.0 && ShrubHash01(hi) < deep * saturate(1.5 * fade - 0.5)) { o.cov = 0.01; o.leaf = hi; o.inner = 1.0; }
            return o;
        }

        // The varyings every camera pass shares (one layout: the same interpolation, so the clips agree).
        struct ShrubCoreVaryings
        {
            float4 positionCS : SV_POSITION;
            float3 posWS : TEXCOORD0;
            float3 normalWS : TEXCOORD1;
            float4 localFade : TEXCOORD2;          // xyz unit-core point, w takeover fade
            float3 fogDebug : TEXCOORD3;           // x fog, y wind response (debug view), z blobs: the baked shade
            nointerpolation uint hash : TEXCOORD4;
            nointerpolation float2 leaf : TEXCOORD6;   // blobs: a leaf (m), how dense
            float3 geoWS : TEXCOORD7;
            float3 prevWS : TEXCOORD5;             // MotionVectors
        };

        ShrubCoreVaryings ShrubCoreOut(ShrubCoreV b)
        {
            ShrubCoreVaryings o;
            precise float4 pcs = TransformWorldToHClip(b.posWS); o.positionCS = pcs;
            o.posWS = b.posWS;
            o.normalWS = b.normalWS;
            o.localFade = float4(b.local, b.fade);
            o.fogDebug = float3(ComputeFogFactor(pcs.z), b.debug, b.blob.z);
            o.leaf = b.blob.xy;
            o.geoWS = b.geoWS;
            o.hash = b.hash;
            o.prevWS = b.posWS;
            return o;
        }

        ShrubCoreVaryings ShrubCoreVert(ShrubVIn v) { return ShrubCoreOut(ShrubCoreVertex(v, false)); }

        // The view direction of a camera pass (perspective: toward the eye; orthographic: the view axis).
        float3 ShrubCoreView(float3 posWS)
        {
            return unity_OrthoParams.w > 0.5 ? UNITY_MATRIX_V[2].xyz : normalize(_WorldSpaceCameraPos - posWS);
        }

        ShrubBlobHit ShrubCoreClip(ShrubCoreVaryings i)      // what of a blob is there (nothing for a core)
        {
            ShrubBlobHit hit = (ShrubBlobHit)0;
            [branch] if (_ShrubBlob.x > 0.5)
            {
                hit = ShrubBlobAt(i.localFade.xyz, i.geoWS, ShrubCoreView(i.posWS), i.hash, i.leaf.x, i.leaf.y, i.localFade.w);
                clip(hit.cov);
                return hit;
            }
            clip(ShrubCoreCover(i.localFade.xyz, i.normalWS, ShrubCoreView(i.posWS), i.hash));
            return hit;
        }
    #endif

        // Bark LOD cross-fade (ShrubRenderer draws two bark LODs over a short distance band, complementary dithers, so
        // nothing pops; every pass applies it, the ShadowCaster too: both LODs cast, together one full shadow).
        void ShrubLodClip(float4 positionCS)
        {
        #if !defined(_SHRUB_LEAF) && !defined(_SHRUB_INSTANCED)
            if (_ShrubLodFade.y < 0.5) return;
            float d = frac(52.9829189 * frac(dot(positionCS.xy, float2(0.06711056, 0.00583715))));
            clip(_ShrubLodFade.y < 1.5 ? _ShrubLodFade.x - d : d - _ShrubLodFade.x + 1e-4);
        #endif
        }
    #if defined(_SHRUB_INSTANCED)
        // The same dither with the list entry's fade (ShrubSystem.compute CSInstanceCull) instead of _ShrubLodFade.
        void ShrubLodClipFade(float4 positionCS, float2 fade)
        {
        #if !defined(_SHRUB_LEAF)
            if (fade.y < 0.5) return;
            float d = frac(52.9829189 * frac(dot(positionCS.xy, float2(0.06711056, 0.00583715))));
            clip(fade.y < 1.5 ? fade.x - d : d - fade.x + 1e-4);
        #endif
        }
    #endif

        // ---- leaf surface (fragment) ------------------------------------------------------------------------------
        struct ShrubLeafSurf
        {
            float cov;      // > 0 inside
            float3 dz;      // x height, y dz/dx, z dz/dy (blade lengths)
            float vein;     // 0..1 lateral veins
            float midrib;   // 0..1
        #if defined(_SHRUB_TREELEAF)
            half3 card;     // needle card: the texture's grey detail / SHRUB_CARD_LUMA (1 on a lobed leaf)
        #endif
        };

    #if defined(_SHRUB_TREELEAF)
        // The sinus profile between oak lobes along the blade: 0 on a lobe, 1 at a sinus' bottom (rounded lobes and
        // rounded sinuses, cos^2); lobe centres at q = k + 0.5, sinuses at q = 1 .. lobes (the last one under the terminal lobe).
        // q runs over y 0.04 .. 0.97; per leaf (hash) the sides are offset a little and the depth varies.
        float ShrubLobeQ(float y, float lobes) { return (y - 0.04) * (lobes + 0.5) / 0.93; }

        // Task 13 (olive): the lanceolate factor on the hazel envelope (lobes 0): a cuneate base and an acute tip, 0.6 x
        // as wide at most - inward only, so the strip and the cull sphere hold it (= gen_cluster_atlas.py lance_shape)
        float ShrubLanceShape(float y)
        {
            float yy = saturate(y);
            return 0.6 * sqrt(smoothstep(0.0, 0.4, yy)) * (1.0 - 0.4 * smoothstep(0.5, 1.0, yy));
        }

        float ShrubLobeSinus(float q, float lobes)
        {
            float c = 0.5 + 0.5 * cos(6.2831853 * q);
            return c * c * step(0.5, q) * step(q, lobes + 0.5);
        }

        // Signed coverage of the lobed leaf: the hazel blade (ShrubLeafCoverage) with its half-width cut by the sinuses
        // (inward only: the hazel envelope holds it), its petiole and base lobes and damage as the hazel's. precise: fxc
        // reassociated the damage holes differently per pass (shader_parity), a clip mismatch under depth priming.
        float ShrubLobedCoverage(float2 p, float widthRatio, float petiole, float teeth, float toothFade, float damage, uint hash,
                                 float lobes, float depth, bool lance)
        {
            precise float ax = abs(p.x);
            precise float R = widthRatio;
            precise float pet = (p.y < 0.02 && p.y > -petiole) ? 0.014 - ax : -1.0;
            float yl = min(0.045, 0.45 * petiole);
            precise float lobe = -1.0;
            if (p.y < 0.0 && p.y > -yl && !lance)
            {
                float u = -p.y / yl;
                float g0 = R * 0.2104;
                lobe = min(g0 * (1.0 - 0.4 * u * u) - ax, ax - g0 * 0.6 * sqrt(u));
            }
            precise float blade = -1.0;
            if (p.y >= 0.0 && p.y <= 1.0)
            {
                float yy = p.y;
                float hl = ShrubHash01(hash * 0x2545u + 19u);
                float q = ShrubLobeQ(yy, lobes) + (p.x >= 0.0 ? 0.18 : -0.18) * (hl - 0.5);   // the two sides a little out of step
                float d = depth * lerp(0.8, 1.15, ShrubHash01(hash * 0x6A09u + 23u));
                float dent = 0.018 * smoothstep(0.03, 0.12, yy) * (1.0 - smoothstep(0.82, 0.97, yy)) * toothFade;
                float tq = yy * teeth / 0.94;
                float t1 = pow(1.0 - frac(tq), 1.6);
                float t2 = pow(1.0 - frac(2.0 * tq + 0.37), 1.6);
                precise float env = lance ? ShrubLanceShape(yy) : 1.0 - saturate(d) * ShrubLobeSinus(q, lobes);
                precise float hw = R * ShrubBladeHalfWidth(yy) * env - dent * (0.75 * t1 + 0.35 * t2) * step(0.5, teeth);
                blade = hw - ax;
            }
            precise float cov = max(pet, max(lobe, blade));
            float h1 = ShrubHash01(hash * 3u + 11u), h2 = ShrubHash01(hash * 7u + 5u), h3 = ShrubHash01(hash * 13u + 1u);
            if (h1 < damage)
            {
                precise float2 c1 = float2((h2 - 0.5) * 0.45 * R, 0.25 + 0.5 * h3);
                precise float r1 = 0.025 + 0.04 * h2;
                cov = min(cov, length(p - c1) - r1);
                if (h2 > 0.6)
                {
                    precise float2 c2 = float2((h3 - 0.5) * 0.35 * R, 0.55 + 0.3 * h1 / max(damage, 1e-3));
                    cov = min(cov, length(p - c2) - 0.6 * r1);
                }
            }
            return cov;
        }
    #endif

    #if defined(_SHRUB_TREELEAF)
        // Cuts between the side veins of a large leaf: vein coordinate q (whole numbers lie between two veins), t 0 midrib .. 1 edge.
        // A cut runs in from the edge to 'inner', round at its end, 'gap' wide there (q units, over f = veins per blade length).
        float ShrubCut(float ax, float hw, float q, float f, float inner, float gap)
        {
            float dq = abs(q - round(q)) / f, t = saturate((ax / max(hw, 1e-3) - inner) / max(1.0 - inner, 0.05));
            return length(float2(max(inner * hw - ax, 0.0), dq)) - gap * (0.45 + 0.9 * t);
        }

        // Signed coverage of a large leaf (> 0 inside; blade lengths) and its veins (y side veins, z midrib).
        float3 ShrubBigSurface(float2 p, float R, float petiole, uint hash, float footprint)
        {
            precise float ax = abs(p.x), H = 0.5 * R;
            float cuts = _ShrubBig.z, h1 = ShrubHash01(hash * 0x2545u + 19u);
            uint side = p.x >= 0.0 ? 1u : 0u;
            precise float stalk = (p.y < 0.03 && p.y > -petiole) ? 0.011 - ax : -1.0;
            precise float cov = -1.0;
            float vein = 0.0, rib = exp(-(p.x * p.x) / (0.011 * 0.011)) * step(0.0, p.y) * (1.0 - smoothstep(0.7, 0.97, p.y));
            [branch] if (_ShrubBig.x > 3.5)
            {
                // fan: narrow leaflets round the end of the stalk, joined for the first part of their length
                precise float2 d = p - float2(0.0, 0.45);
                precise float r = length(d), th = abs(atan2(d.x, d.y));
                float n = 3.0 * max(_ShrubTreeLeaf.y, 1.0), step1 = 5.4 / n;
                precise float s = th / step1 + 0.5, k = floor(s), off = (s - k - 0.5) * step1;
                float hk = ShrubHash01(hash * 31u + (uint)k * 2u + side);
                precise float ro = H * (1.0 - 0.3 * (k * step1 / 2.7) * (k * step1 / 2.7)) * (0.9 + 0.1 * hk);
                float inner = lerp(0.75, 0.3, cuts), t = saturate((r / ro - inner) / (1.0 - inner));
                precise float half1 = 0.5 * step1 * r * (1.0 - t * sqrt(t)) - 0.0015 * step(0.001, t);
                cov = th > 2.75 ? -1.0 : t <= 0.0 ? 0.02 : min(half1 - abs(off) * r, ro - r);
                stalk = (p.y < 0.45 && p.y > -petiole) ? 0.008 - ax : -1.0;
                vein = exp(-(off * off * r * r) / (0.004 * 0.004)) * MC_AADetailFade(footprint, 40.0);
                rib = 0.0;
            }
            else
            {
                bool paddle = _ShrubBig.x > 2.5;
                precise float hw;
                if (paddle) hw = p.y < 0.0 || p.y > 1.0 ? -1.0 : H * pow(saturate(sin(3.14159265 * pow(saturate(p.y), 0.85))), 0.5) * (1.0 - 0.18 * p.y);
                else
                {
                    // heart: widest a third up, a drawn-out tip, two lobes behind the stalk
                    precise float v = saturate((p.y + 0.22) / 1.22);
                    hw = p.y < -0.22 || p.y > 1.0 ? -1.0 : H * pow(saturate(sin(3.14159265 * pow(v, 0.63))), 0.72) * (1.0 - 0.45 * smoothstep(0.62, 0.95, v));
                }
                cov = hw - ax;
                if (!paddle && p.y < 0.0) cov = min(cov, ax + 0.55 * p.y + 0.012);
                // side veins: paddle many and nearly square to the midrib, heart few and forward
                float f = paddle ? 16.0 : 6.4, slope = paddle ? 0.22 : 0.42;
                float q = (p.y - slope * ax + (paddle ? 0.0 : 0.06)) * f, k = round(q);
                float hk = ShrubHash01(hash * 73u + (uint)(k + 8.0) * 2u + side), hk2 = ShrubHash01(hash * 191u + (uint)(k + 8.0) * 2u + side);
                float open = MC_AADetailFade(footprint, paddle ? 60.0 : 20.0);
                [flatten] if (paddle)
                {
                    // torn by the wind along the veins, here and there
                    if (hk < cuts && k > 1.0) cov = min(cov, ShrubCut(ax, H, q, f, 0.06 + 0.5 * hk2, 0.0065 * open));
                }
                else if (_ShrubBig.x > 1.5)
                {
                    if (k > 0.5 && k < 5.5) cov = min(cov, ShrubCut(ax, hw, q, f, lerp(0.72, 0.14, saturate(cuts + 0.25 * (hk - 0.5))), 0.02 + 0.012 * hk2));
                    // the small holes beside the midrib, each between two cuts
                    float qh = q - floor(q) - 0.5;
                    float kh = floor(q), hh = ShrubHash01(hash * 37u + (uint)(kh + 8.0) * 2u + side);
                    if (cuts < 0.75 && kh > 0.5 && kh < 4.5 && hh < 0.65)
                        cov = min(cov, (length(float2((ax - 0.2 * hw) / (0.085 * hw + 0.004), qh / 0.17)) - 1.0) * 0.02);
                }
                float qv = q + 0.5, c = saturate(0.5 + 0.5 * cos(6.2831853 * qv));   // a vein in the middle of each strip
                float c4 = c * c * c * c;
                vein = c4 * c4 * c4 * MC_AADetailFade(footprint, f) * smoothstep(0.01, 0.04, ax) * step(0.0, cov);
            }
            return float3(max(cov, stalk), vein, rib * MC_AADetailFade(footprint, 25.0));
        }

        // Tree leaves: 1 needle card (the texture's alpha at 0.5, u across the card, v along it; its mip from the footprint,
        // no derivatives in the branch, isotropic at the larger texel scale), else lobed (oak: the sinuses cut in, the
        // veins run out to the lobes, one pair per lobe). The same function in every pass (the clip).
        ShrubLeafSurf ShrubLeafSurface(float2 p, float petFrac, uint hash, float footprint)
        {
            ShrubLeafSurf o;
            o.card = 1.0h;
            float hs1 = ShrubHash01(hash * 0x9E37u + 1u), hs2 = ShrubHash01(hash * 0x85EBu + 7u), hs3 = ShrubHash01(hash * 0xC2B2u + 3u);
            float3 sh = ShrubLeafShape(p, lerp(0.08, 0.2, hs1), lerp(0.05, 0.16, hs2), lerp(0.04, 0.15, hs3));
            [branch] if (_ShrubTreeLeaf.x > 1.5)
            {
                // clump card: the atlas cell hash & 7 (4 x 2), mirrored by hash bit 3; p in [-0.5, 0.5]^2; the mip from
                // the footprint, at most 6 (the cells' transparent margins keep the neighbours out)
                uint cell = hash & 7u;
                float2 q = saturate(float2(((hash >> 3) & 1u) != 0u ? -p.x : p.x, p.y) + 0.5);
                float2 uvA = (float2((float)(cell & 3u), (float)(cell >> 2)) + q) * float2(0.25, 0.5);
                float lod = min(log2(max(footprint * SHRUB_CLUMP_TEXELS, 1.0)), 6.0);
                half4 tc = SAMPLE_TEXTURE2D_LOD(_ClusterCard, sampler_ClusterCard, uvA, lod);
                o.cov = (float)tc.a - 0.5;
                o.dz = 0.0;
                o.vein = 0.0;
                o.midrib = 0.0;
                o.card = tc.rgb * (half)(1.0 / SHRUB_CARD_LUMA);
            }
            else [branch] if (_ShrubTreeLeaf.x > 0.5)
            {
                float aspect = max(_ShrubTreeLeaf.w, 0.05);
                float2 uvC = float2(p.x / aspect + 0.5, p.y);
                float lod = log2(max(footprint * max(1024.0, 512.0 / aspect), 1.0));
                half4 tc = SAMPLE_TEXTURE2D_LOD(_NeedleCard, sampler_NeedleCard, uvC, lod);
                o.cov = (float)tc.a - 0.5;
                o.dz = sh;
                o.vein = 0.0;
                o.midrib = 0.0;
                o.card = tc.rgb * (half)(1.0 / SHRUB_CARD_LUMA);
            }
            else
            {
                float toothFade = MC_AADetailFade(footprint, 2.0 * _Teeth);
                float lobes = max(_ShrubTreeLeaf.y, 1.0);
                bool lance = _ShrubTreeLeaf.y < 0.5;   // Task 13: lanceolate (olive), no lobes, a midrib only
                o.cov = ShrubLobedCoverage(p, _WidthRatio, petFrac, _Teeth, toothFade, _DamageFrac, hash, lobes, _ShrubTreeLeaf.z, lance);
                // pinnate veins as the hazel's (sunken on top), spaced as the lobes: a vein meets the edge (|x| ~ 0.3 R)
                // at a lobe centre
                float vf = (lobes + 0.5) / 0.93;
                const float vs = 0.55;
                float vq0 = 0.5 - (0.04 - vs * 0.3 * _WidthRatio) * vf;
                float ax = abs(p.x);
                float sx = p.x >= 0.0 ? 1.0 : -1.0;
                float veinFade = MC_AADetailFade(footprint, vf) * smoothstep(0.03, 0.07, ax) * step(0.0, p.y) * (1.0 - smoothstep(0.85, 0.97, p.y));
                float q = (p.y - vs * ax) * vf + vq0;
                float c = saturate(0.5 + 0.5 * cos(6.2831853 * q));
                float c9 = pow(c, 9.0);
                o.vein = lance ? 0.0 : c9 * c * veinFade;
                float dVdq = lance ? 0.0 : -10.0 * c9 * 0.5 * 6.2831853 * sin(6.2831853 * q) * veinFade;
                float mr = exp(-(p.x * p.x) / (0.012 * 0.012)) * step(0.0, p.y) * (1.0 - smoothstep(0.8, 0.98, p.y));
                o.midrib = mr * MC_AADetailFade(footprint, 25.0);
                const float veinDepth = 0.004, ribDepth = 0.006;
                float dzdx = sh.y - veinDepth * dVdq * (-vs * sx * vf) + ribDepth * (2.0 * p.x / (0.012 * 0.012)) * o.midrib;
                float dzdy = sh.z - veinDepth * dVdq * vf;
                o.dz = float3(sh.x, dzdx, dzdy);
                [branch] if (_ShrubBig.x > 0.5)
                {
                    float3 big = ShrubBigSurface(p, _WidthRatio, petFrac, hash, footprint);
                    o.cov = big.x;
                    o.vein = min(big.y * _ShrubBig.w, 2.0);
                    o.midrib = big.z;
                    float ribX = 2.0 * p.x / (0.011 * 0.011) * 0.006 * big.z;
                    o.dz = float3(sh.x, sh.y + ribX - 0.12 * sx * (big.y - 0.3), sh.z);
                }
                // the curl's slope: the leaf's face turns over with it
                float turn = min(_ShrubBig.y * saturate(p.y), 1.35);
                o.dz.z -= tan(turn);
            }
            return o;
        }
    #else
        ShrubLeafSurf ShrubLeafSurface(float2 p, float petFrac, uint hash, float footprint)
        {
            ShrubLeafSurf o;
            float toothFade = MC_AADetailFade(footprint, 2.0 * _Teeth);
            o.cov = ShrubLeafCoverage(p, _WidthRatio, petFrac, _Teeth, toothFade, _DamageFrac, hash);
            float hs1 = ShrubHash01(hash * 0x9E37u + 1u), hs2 = ShrubHash01(hash * 0x85EBu + 7u), hs3 = ShrubHash01(hash * 0xC2B2u + 3u);
            float3 sh = ShrubLeafShape(p, lerp(0.08, 0.2, hs1), lerp(0.05, 0.16, hs2), lerp(0.04, 0.15, hs3));
            // pinnate lateral veins: ~7 straight pairs running forward from the midrib at ~53 deg; sunken on top
            float ax = abs(p.x);
            float sx = p.x >= 0.0 ? 1.0 : -1.0;
            float veinFade = MC_AADetailFade(footprint, 7.5) * smoothstep(0.03, 0.07, ax) * step(0.0, p.y) * (1.0 - smoothstep(0.85, 0.97, p.y));
            float q = (p.y - 0.75 * ax) * 7.5 + 0.35;
            float c = saturate(0.5 + 0.5 * cos(6.2831853 * q));
            float c9 = pow(c, 9.0);
            o.vein = c9 * c * veinFade;
            float dVdq = -10.0 * c9 * 0.5 * 6.2831853 * sin(6.2831853 * q) * veinFade;
            float mr = exp(-(p.x * p.x) / (0.012 * 0.012)) * step(0.0, p.y) * (1.0 - smoothstep(0.8, 0.98, p.y));
            o.midrib = mr * MC_AADetailFade(footprint, 25.0);
            const float veinDepth = 0.004, ribDepth = 0.006;
            float dzdx = sh.y - veinDepth * dVdq * (-0.75 * sx * 7.5) + ribDepth * (2.0 * p.x / (0.012 * 0.012)) * o.midrib;
            float dzdy = sh.z - veinDepth * dVdq * 7.5;
            o.dz = float3(sh.x, dzdx, dzdy);
            return o;
        }
    #endif

        float ShrubLeafFootprint(float2 p)
        {
            float2 dx = ddx(p), dy = ddy(p);
            return sqrt(max(dot(dx, dx), dot(dy, dy)));
        }

        // The debug colours (Task 4's debug key): branch level, or the wind response as heat.
        half3 ShrubDebugColour(float level, float response)
        {
            if (_ShrubDebug > 1.5)
            {
                float h = saturate(response / 0.35);
                return (half3)lerp(lerp(float3(0.05, 0.1, 0.6), float3(0.1, 0.9, 0.2), saturate(h * 2.0)), float3(1.0, 0.2, 0.05), saturate(h * 2.0 - 1.0));
            }
            static const float3 kLv[6] = { float3(0.55, 0.3, 0.15), float3(0.9, 0.6, 0.1), float3(0.2, 0.7, 0.9), float3(0.85, 0.2, 0.7), float3(0.95, 0.95, 0.3), float3(0.2, 0.8, 0.2) };
            return (half3)kLv[clamp((int)(level + 0.5), 0, 5)];
        }
        ENDHLSL

        Pass
        {
            Name "Forward"
            Tags { "LightMode" = "UniversalForward" }

            HLSLPROGRAM
            #pragma target 4.5
            #pragma shader_feature_local _ _SHRUB_LEAF _SHRUB_TUBE _SHRUB_PART _SHRUB_CORE _SHRUB_DRYWOOD _SHRUB_TREELEAF
            #pragma shader_feature_local _ _SHRUB_INSTANCED
            #pragma shader_feature_local _ _SHRUB_CUT
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile_fragment _ _SHADOWS_SOFT
            #pragma dynamic_branch _ FOG_LINEAR FOG_EXP FOG_EXP2
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "Sky/SkyShadow.hlsl"
            #include "Sky/SkyWet.hlsl"

            TEXTURE2D(_BarkAlbedo); SAMPLER(sampler_BarkAlbedo);
            TEXTURE2D(_BarkNormal); SAMPLER(sampler_BarkNormal);
        #if !defined(_SHRUB_DRYWOOD)
            TEXTURE2D(_BarkMask);
        #endif
            SAMPLER(sampler_BarkMask);
        #if defined(_SHRUB_DRYWOOD)
            // read with sampler_BarkNormal (Forward and DepthNormals read _BarkNormal, so the sampler always has its texture)
            TEXTURE2D(_DryAlbedo);
            TEXTURE2D(_DryNormal);
            TEXTURE2D(_DryMask);
        #endif

            #define SHRUB_SPEC_CAP 8.0

        #if defined(_SHRUB_PART)
            ShrubPartVaryings Vert(ShrubVIn v) { return ShrubPartVert(v); }
        #elif defined(_SHRUB_CORE)
            ShrubCoreVaryings Vert(ShrubVIn v) { return ShrubCoreVert(v); }
        #else
            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float4 posFog : TEXCOORD0;      // xyz world, w fog
                float3 normalWS : TEXCOORD1;
                float4 tangentWS : TEXCOORD2;
                float4 uv : TEXCOORD3;
                float4 volNAo : TEXCOORD4;      // xyz volume normal (leaves), w ao
                float2 dbg : TEXCOORD5;         // x wind response, y level
                nointerpolation uint hash : TEXCOORD6;
            #if defined(_SHRUB_INSTANCED)
                nointerpolation float2 lodFade : TEXCOORD7;
            #endif
            #if defined(SHRUB_DRY)
                float2 dry : TEXCOORD8;         // x damage d, y the tree's deadwood hue
            #endif
            #if defined(_SHRUB_DRYWOOD)
                float4 fillet : TEXCOORD9;      // joint fillets: the parent's bark U, V, weight, +-girth
                float4 filletAxis : TEXCOORD10; // joint fillets: the parent's axis (its bark's tangent frame), w its level
            #endif
            #if defined(SHRUB_CUT_ON)
                float2 cutRun : TEXCOORD14;                      // the run test (ShrubCutClip): interpolated
                nointerpolation float2 cutRunFlat : TEXCOORD15;  // and flat
            #endif
            };

            Varyings Vert(ShrubVIn v)
            {
                ShrubV b = ShrubBuildVertex(v, false);
                Varyings o;
                precise float4 pcs = TransformWorldToHClip(b.posWS); o.positionCS = pcs;
            #if defined(_SHRUB_DRYWOOD)
                o.fillet = b.fillet;
                o.filletAxis = b.filletAxis;
            #endif
                o.posFog = float4(b.posWS, ComputeFogFactor(o.positionCS.z));
                o.normalWS = b.normalWS;
                o.tangentWS = b.tangentWS;
                o.uv = b.uv;
                o.volNAo = float4(b.volN, b.ao);
                o.dbg = float2(b.debug, b.level);
                o.hash = b.hash;
            #if defined(_SHRUB_INSTANCED)
                o.lodFade = b.lodFade;
            #endif
            #if defined(SHRUB_DRY)
                o.dry = b.dry;
            #endif
            #if defined(SHRUB_CUT_ON)
                o.cutRun = b.cutRun;
                o.cutRunFlat = b.cutRun;
            #endif
                return o;
            }
        #endif

            // GGX x Schlick (as Grass.shader), capped in float.
            float ShrubSpec(float3 n, float3 L, float3 V, float rough, float f0, float variance)
            {
                float a2 = MC_SpecAAAlpha2(rough * rough * rough * rough, variance);
                float3 H = normalize(L + V);
                float nh = saturate(dot(n, H));
                float lh = saturate(dot(L, H));
                float d = nh * nh * (a2 - 1.0) + 1.00001;
                float ggx = a2 / ((d * d) * max(0.1, lh * lh) * (sqrt(a2) * 4.0 + 2.0));
                float fl = 1.0 - lh;
                float fresnel = f0 + (1.0 - f0) * ((fl * fl) * (fl * fl) * fl);
                return min(ggx * fresnel * saturate(dot(n, L)), SHRUB_SPEC_CAP);
            }

            Light ShrubMainLight(float3 posWS)
            {
                float4 shadowCoord = TransformWorldToShadowCoord(posWS);
            #if defined(_MAIN_LIGHT_SHADOWS_SCREEN)
                Light L = GetMainLight(shadowCoord);
            #else
                Light L = GetMainLight();
                [branch] if (!(BEYOND_SHADOW_FAR(shadowCoord)))
                    L.shadowAttenuation = MainLightRealtimeShadow(shadowCoord);
            #endif
                L.color *= SkySunShadow(posWS);
                return L;
            }

        #if defined(_SHRUB_PART)
            // Berries (the drupelet set: ripeness tint, gloss scaled by ripeness, AO, the calyx; a little light through
            // unripe drupelets), flowers (white petals, faint veins, a green centre with a ring of anthers, translucent)
            // and stalks. The berry depth is its own (SV_Depth, the same in every camera pass).
            half4 Frag(ShrubPartVaryings i, out float depthOut : SV_Depth) : SV_Target
            {
                ShrubPartSurf sf = ShrubPartPixel(i, true);
                depthOut = sf.depth;
                float3 rayOrigin;
                float3 V = -ShrubPartRay(sf.posWS, rayOrigin);
                Light L = ShrubMainLight(sf.posWS);
                float3 Ld = L.direction;
                float3 n = sf.n;
                float specVar = MC_NormalVariance(n);
                half ndl = (half)dot(n, Ld);
                uint info = i.info;
                half3 rgb;
                if (i.axisZ.w > 0.5)
                {
                    half diffuse = max(saturate((ndl + _Wrap * 0.5h) / (1.0h + _Wrap * 0.5h)), _AmbientFloor);
                    rgb = _StalkColour.rgb * (L.color * (L.shadowAttenuation * diffuse) + SampleSH((half3)n));
                }
                else if ((info & 3u) == SHRUB_PART_FLOWER)
                {
                    float h1 = ShrubHash01((info >> 16) * 31u + 5u);
                    half3 petal = lerp(_PetalColour.rgb, _PetalBlush.rgb, (half)(h1 < 0.35 ? smoothstep(0.35, 1.0, sf.rho) * (0.4 + h1) : 0.0));
                    petal *= (half)(1.0 - 0.07 * pow(abs(sin(sf.phi * 16.0)), 6.0) * smoothstep(0.3, 0.6, sf.rho));   // faint veins
                    float ring = smoothstep(0.09, 0.14, sf.rho) * (1.0 - smoothstep(0.30, 0.36, sf.rho));
                    float anther = ring * saturate((cos(sf.phi * 25.0) * cos((sf.rho - 0.23) * 60.0) - 0.25) * 2.0);
                    half3 alb = lerp(petal, _FlowerCentre.rgb, (half)(1.0 - smoothstep(0.20, 0.30, sf.rho)));
                    alb = lerp(alb, SRGBToLinear(half3(0.92, 0.82, 0.42)), (half)anther);   // anthers, authored sRGB
                    half occ = (half)lerp(0.65, 1.0, smoothstep(0.05, 0.5, sf.rho));
                    half diffuse = max(saturate((ndl + _Wrap) / (1.0h + _Wrap)), _AmbientFloor);
                    half3 sun = L.color * (L.shadowAttenuation * diffuse);
                    half backlit = (half)saturate(-dot(n, Ld));
                    half3 trans = alb * (0.55h * backlit) * L.shadowAttenuation * (half)smoothstep(0.3, 0.6, sf.rho);
                    float spec = ShrubSpec(n, Ld, V, 0.55, 0.04, specVar) * 0.3 * L.shadowAttenuation;
                    rgb = alb * (sun * lerp(0.7h, 1.0h, occ) + SampleSH((half3)n) * occ) + L.color * trans + (half3)(L.color * spec);
                }
                else
                {
                    half4 alb = SAMPLE_TEXTURE2D_LOD(_BerryAlbedo, sampler_BerryMask, sf.oct, i.axisX.w);
                    half4 mk = SAMPLE_TEXTURE2D_LOD(_BerryMask, sampler_BerryMask, sf.oct, i.axisX.w);
                    float ripe = ((info >> 8) & 0xFFu) * (1.0 / 255.0);
                    float r2 = saturate(ripe * 2.0), b2 = saturate(ripe * 2.0 - 1.0);
                    half3 tint = lerp(lerp(_BerryGreen.rgb, _BerryRed.rgb, (half)r2), _BerryBlack.rgb, (half)b2);
                    float gloss = lerp(lerp(_BerryGloss.x, _BerryGloss.y, r2), _BerryGloss.z, b2);
                    // drupelet tops are ~0.85 sRGB (0.70 linear) in the neutral albedo: / 0.70 brings them to the tint
                    half3 albedo = lerp(alb.rgb * tint * (1.0h / 0.70h), _BerrySepal.rgb, mk.a);
                    float smooth = saturate((float)mk.r * gloss) * (1.0 - (float)mk.a);
                    float rough = max(1.0 - smooth, 0.12);
                    half occ = mk.g;
                    half diffuse = max(saturate((ndl + 0.15h) / 1.15h), _AmbientFloor);
                    half3 sun = L.color * (L.shadowAttenuation * diffuse);
                    float spec = ShrubSpec(n, Ld, V, rough, 0.05, specVar) * 1.5 * L.shadowAttenuation * occ;
                    // unripe drupelets let a little light through (seen against the sun)
                    half3 trans = albedo * (half)((1.0 - 0.85 * b2) * 0.45 * pow(saturate(dot(V, -Ld)), 3.0)) * L.shadowAttenuation;
                    rgb = albedo * (sun * lerp(0.7h, 1.0h, occ) + SampleSH((half3)n) * occ) + L.color * trans + (half3)(L.color * spec);
                }
                SkyWetFilm(SkyWetEven(sf.posWS, n), rgb, sf.posWS, n, n, Ld, L.color * L.shadowAttenuation, 0.7, specVar);
                if (_ShrubDebug > 0.5) rgb = ShrubDebugColour(5.0, 0.0) * (0.35h + 0.65h * (half)saturate(dot(n, Ld) * 0.5 + 0.5));
                rgb = MixFog(rgb, i.uvFog.z);
                return half4(rgb, 1.0h);
            }
        #elif defined(_SHRUB_CORE)
            // A leaf of a blob, by the far leaves' own sums (the last Frag below, far 1): keep the two the same, or a crown
            // changes brightness where it goes over to blobs
            half4 ShrubBlobColour(ShrubCoreVaryings i, ShrubBlobHit hit)
            {
                float3 posWS = i.posWS, V = ShrubCoreView(posWS), geo = normalize(i.geoWS);
                Light L = ShrubMainLight(posWS);
                float3 Ld = L.direction;
                float h1 = ShrubHash01(hit.leaf * 31u + 17u), h2 = ShrubHash01(hit.leaf * 57u + 3u), h3 = ShrubHash01(hit.leaf * 13u + 29u);
                bool top = h3 > 0.4;
                // which way this leaf faces: any, on the side one sees
                float3 face = normalize(float3(h1, h2, ShrubHash01(hit.leaf * 7u + 41u)) - 0.5 + 1e-3);
                face = dot(face, V) < 0.0 ? -face : face;
                float3 n = normalize(lerp(face, normalize(i.normalWS), max((float)_VolumeNormalFar, _ShrubBlob2.y)));
                half3 base = top ? _LeafTop.rgb : _LeafUnder.rgb;
                half3 tintL = (half3)(lerp(0.86, 1.12, h1) * lerp(float3(1.0, 1.0, 1.0), float3(1.12, 1.05, 0.7), 0.35 * h2));
                half3 albedo = base * tintL;
                albedo = lerp(albedo, _LeafAutumn.rgb * tintL, (half)(h2 < _YellowFrac ? 0.5 * lerp(0.55, 1.0, h1) : 0.0));
                albedo = lerp(albedo, base * 1.05h, 0.5h);
                albedo *= (half3)lerp(float3(0.9, 0.9, 0.9), float3(1.75, 1.45, 1.15), 0.04 + 0.4 * h1 * h1);
                SkyWetAlbedo(SkyWetEven(posWS, geo), 0.25, albedo);
                half occ = (half)(i.fogDebug.z * lerp(1.0, 0.62, hit.inner));
                half diffuse = max(saturate(((half)dot(n, Ld) + _Wrap) / (1.0h + _Wrap)), _AmbientFloor);
                half3 sun = L.color * (L.shadowAttenuation * diffuse);
                half backlit = (half)saturate(-dot(face, Ld)), forward = (half)pow(saturate(dot(V, -Ld)), 4.0);
                half3 transCol = saturate(albedo * half3(1.5h, 1.75h, 0.6h) + half3(0.02h, 0.03h, 0.0h));
                half3 trans = transCol * (_Translucency * (0.65h * backlit + 0.55h * forward)) * (L.shadowAttenuation * lerp(0.6h, 1.0h, occ));
                float spec = top ? ShrubSpec(n, Ld, V, 0.65, 0.04, MC_NormalVariance(normalize(i.normalWS))) * _LeafSpecular * L.shadowAttenuation * occ : 0.0;
                half sunOcc = (half)lerp(1.0 - _ShrubBlob2.x, 1.0, (float)occ);
                half3 rgb = albedo * (sun * sunOcc + SampleSH((half3)n) * occ) + L.color * trans + (half3)(L.color * spec);
                if (_ShrubDebug > 0.5) rgb = ShrubDebugColour(5.0, i.fogDebug.y) * (0.2h + 0.4h * (half)saturate(dot(n, Ld) * 0.5 + 0.5));
                return half4(MixFog(rgb, i.fogDebug.x), 1.0h);
            }

            // Shadowed interior foliage: the leaf colours darkened (coreDarken), AO toward the underside, leaf-noise
            // breakup of colour and occlusion, wrap-lit with the main light's shadows (the shell's leaves shadow it),
            // no translucency, no gloss. Past the takeover it lightens toward the whole volume's look.
            half4 Frag(ShrubCoreVaryings i) : SV_Target
            {
                ShrubBlobHit hit = ShrubCoreClip(i);
                [branch] if (_ShrubBlob.x > 0.5) return ShrubBlobColour(i, hit);
                float3 posWS = i.posWS;
                float3 n = normalize(i.normalWS);
                Light L = ShrubMainLight(posWS);
                float3 Ld = L.direction;
                float f = i.localFade.w;
                float3 lp = i.localFade.xyz;
                float nz = ShrubCoreLeafNoise(lp, i.hash);
                float nc = ShrubCoreValueNoise(lp * (1.7 * max(_ShrubCoreLook.w, 0.5)) + 41.0, i.hash * 0x85EBu + 9u);
                half3 leaf = lerp(_LeafTop.rgb, _LeafUnder.rgb, (half)(0.15 + 0.25 * nc));
                half3 albedo = leaf * (half)(lerp(_ShrubCoreLook.x, 0.92, f) * lerp(0.72, 1.18, nz));
                SkyWetAlbedo(SkyWetEven(posWS, n), 0.25, albedo);   // rain and snow, as the leaves
                // occlusion: deep at the underside, the leaf-noise cells read as gaps between leaves
                half occ = (half)(lerp((float)_ShrubCoreLook.y, 1.0, saturate(lp.y * 0.5 + 0.5)) * lerp(0.6, 1.0, nz));
                occ = lerp(occ, (half)1.0, (half)(0.6 * f));
                half ndl = (half)dot(n, Ld);
                half diffuse = max(saturate((ndl + _Wrap) / (1.0h + _Wrap)), _AmbientFloor);
                half3 sun = L.color * (L.shadowAttenuation * diffuse);
                half3 rgb = albedo * (sun * lerp(0.55h, 1.0h, occ) + SampleSH((half3)n) * occ);
                if (_ShrubDebug > 0.5) rgb = ShrubDebugColour(5.0, i.fogDebug.y) * (0.2h + 0.4h * (half)saturate(dot(n, Ld) * 0.5 + 0.5));
                rgb = MixFog(rgb, i.fogDebug.x);
                return half4(rgb, 1.0h);
            }
        #else
            half4 Frag(Varyings i) : SV_Target
            {
                ShrubLodClip(i.positionCS);
            #if defined(_SHRUB_INSTANCED)
                ShrubLodClipFade(i.positionCS, i.lodFade);
            #endif
            #if defined(SHRUB_CUT_ON)
                ShrubCutClip(i.cutRun, i.cutRunFlat);
            #endif
                float3 posWS = i.posFog.xyz;
                float3 V = normalize(_WorldSpaceCameraPos - posWS);
                Light L = ShrubMainLight(posWS);
                float3 Ld = L.direction;
                half3 rgb;
            #if !defined(_SHRUB_LEAF)
                // --- bark: metres -> tiles; the girth seam blended with the sample one girth back
                float girth = i.uv.z;
                float2 uvA = i.uv.xy / max(_BarkTile, 1e-3);
                float2 uvB = uvA - float2(girth / max(_BarkTile, 1e-3), 0.0);
                float band = min(0.25 * girth, 0.03);
            #if defined(_SHRUB_DRYWOOD)
                float ws = girth > 1e-4 ? smoothstep(girth - band, girth, i.uv.w) : 0.0;   // uv.w: the seam coordinate (twisted bark)
                // --- close-up bark relief (Task 7i look round): parallax occlusion mapping of the mask height (B, 1 = ridge
                // top) in the tangent frame (x = U around, y = V along, as the normal map). Shading only: SV_Position and
                // every depth pass are untouched (no depth offset), so the depth prepass and parity hold. The derivatives
                // are taken before the branch; the march reads with them (no divergent implicit gradients).
                float pomShadow = 1.0, pomCav = 1.0, pomWv = 0.0;
                float3 pomWS = float3(0.0, 0.0, 0.0);   // the parallax shift in world metres (the fillet's parent bark rides it)
                float2 pGx = ddx(uvA), pGy = ddy(uvA);
                {
                    float pomDist = length(_WorldSpaceCameraPos - posWS);
                    float pomW = _ShrubBarkPom.x > 0.0 ? saturate(1.0 - (pomDist - _ShrubBarkPom.y) * _ShrubBarkPom.z) : 0.0;
                    [branch] if (pomW > 0.0)
                    {
                        float3 pN = normalize(i.normalWS);
                        float3 pT = normalize(i.tangentWS.xyz - pN * dot(i.tangentWS.xyz, pN));
                        float3 pB = cross(pN, pT) * i.tangentWS.w;
                        float3 vts = float3(dot(V, pT), dot(V, pB), dot(V, pN));
                        float2 hGx = pGx * max(_ShrubBarkPom2.y, 1.0), hGy = pGy * max(_ShrubBarkPom2.y, 1.0);   // blurrier height: wider furrows
                        float depthT = _ShrubBarkPom.x * pomW / max(_BarkTile, 1e-3);   // metres -> tiles
                        float2 pDir = vts.xy / max(vts.z, 0.3) * depthT;                    // the uv shift over the full depth
                        float steps = round(_ShrubBarkPom.w * lerp(2.0, 1.0, saturate(vts.z)));
                        float dl = 1.0 / steps;
                        float layer = 0.0, hPrev = 0.0, dPrev = 0.0;
                        float2 off = 0.0;
                        float hCur = lerp(SAMPLE_TEXTURE2D_GRAD(_BarkMask, sampler_BarkMask, uvA, hGx, hGy).b,
                                          SAMPLE_TEXTURE2D_GRAD(_BarkMask, sampler_BarkMask, uvB, hGx, hGy).b, ws);
                        [loop] for (int k = 0; k < 24 && k < (int)steps && layer < 1.0 - hCur; k++)
                        {
                            hPrev = hCur; dPrev = layer;
                            layer += dl; off -= pDir * dl;
                            hCur = lerp(SAMPLE_TEXTURE2D_GRAD(_BarkMask, sampler_BarkMask, uvA + off, hGx, hGy).b,
                                        SAMPLE_TEXTURE2D_GRAD(_BarkMask, sampler_BarkMask, uvB + off, hGx, hGy).b, ws);
                        }
                        // refine between the last two layers (the depth curve 1 - h crossing the ray)
                        float a0 = (1.0 - hPrev) - dPrev, a1 = (1.0 - hCur) - layer;
                        float fr = layer > 0.0 ? saturate(a1 / min(a1 - a0, -1e-5)) : 0.0;
                        off += pDir * dl * fr;
                        float hHit = lerp(hCur, hPrev, fr);
                        uvA += off; uvB += off;
                        pomWS = (pT * off.x + pB * off.y) * max(_BarkTile, 1e-3);
                        pomWv = pomW;
                        // cavity: the furrow floor sees less sky (the depth below the ridge tops), with the self-shadow strength
                        pomCav = lerp(1.0, saturate(0.15 + 1.1 * hHit), pomW * _ShrubBarkPom2.x);
                        // furrow self-shadow: march from the hit toward the sun through the height (6 steps)
                        [branch] if (_ShrubBarkPom2.x > 0.0)
                        {
                            float3 lts = float3(dot(Ld, pT), dot(Ld, pB), dot(Ld, pN));
                            if (lts.z > 0.02)
                            {
                                float2 lDir = lts.xy / max(lts.z, 0.15) * depthT * (1.0 - hHit) / 6.0;
                                float occl = 0.0;
                                [unroll] for (int q = 1; q <= 6; q++)
                                {
                                    float hq = lerp(SAMPLE_TEXTURE2D_GRAD(_BarkMask, sampler_BarkMask, uvA + lDir * q, hGx, hGy).b,
                                                    SAMPLE_TEXTURE2D_GRAD(_BarkMask, sampler_BarkMask, uvB + lDir * q, hGx, hGy).b, ws);
                                    float rayH = hHit + (1.0 - hHit) * (q / 6.0);
                                    occl = max(occl, saturate((hq - rayH) * 8.0) * (1.0 - (q - 1) / 6.0));
                                }
                                pomShadow = 1.0 - _ShrubBarkPom2.x * occl * pomW;
                            }
                            else pomShadow = 1.0 - _ShrubBarkPom2.x * pomW;
                        }
                    }
                }
            #else
                float ws = girth > 1e-4 ? smoothstep(girth - band, girth, i.uv.x) : 0.0;
            #endif
            #if defined(_SHRUB_DRYWOOD)
                #define SHRUB_BARK_SAMPLE(t, sm, uv) SAMPLE_TEXTURE2D_GRAD(t, sm, uv, pGx, pGy)   // the parallax shift is not differentiated
            #else
                #define SHRUB_BARK_SAMPLE(t, sm, uv) SAMPLE_TEXTURE2D(t, sm, uv)
            #endif
                half3 alb = lerp(SHRUB_BARK_SAMPLE(_BarkAlbedo, sampler_BarkAlbedo, uvA).rgb, SHRUB_BARK_SAMPLE(_BarkAlbedo, sampler_BarkAlbedo, uvB).rgb, (half)ws);
                half4 nA = SHRUB_BARK_SAMPLE(_BarkNormal, sampler_BarkNormal, uvA), nB = SHRUB_BARK_SAMPLE(_BarkNormal, sampler_BarkNormal, uvB);
                half3 tn = normalize(lerp(UnpackNormalScale(nA, _BarkNormalScale), UnpackNormalScale(nB, _BarkNormalScale), (half)ws));
                half4 mask = lerp(SHRUB_BARK_SAMPLE(_BarkMask, sampler_BarkMask, uvA), SHRUB_BARK_SAMPLE(_BarkMask, sampler_BarkMask, uvB), (half)ws);
                #undef SHRUB_BARK_SAMPLE
            #if defined(_SHRUB_DRYWOOD)
                // --- joint fillets (Task 3e): the parent's bark flows up the child's base (UV3 = the parent's U, V there,
                // the weight 1 at the crease .. 0 half a fillet up), a narrow height blend (the parent's plates win where
                // they stand higher); its normal in the parent's own frame (around its axis; - girth = mirrored U).
                // A pixel across the parent's U seam (a jump of a girth) keeps its own bark: a thin seam strip, declared.
                // The derivatives are taken before the per-pixel branch (none inside divergent flow).
                float fR = 0.0;
                float3 fN = float3(0.0, 0.0, 1.0);
                float2 fA = i.fillet.xy / max(_BarkTile, 1e-3);
                float2 fGx = ddx(fA), fGy = ddy(fA);
                bool fOn = i.fillet.z > 0.0 && abs(i.fillet.w) > 1e-4 && fwidth(i.fillet.x) < 0.25 * abs(i.fillet.w);
                [branch] if (fOn)
                {
                    float fs = i.fillet.w < 0.0 ? -1.0 : 1.0;
                    float3 fn0 = normalize(i.normalWS);
                    float3 ft = cross(i.filletAxis.xyz, fn0);
                    ft = dot(ft, ft) > 1e-8 ? normalize(ft) * fs : normalize(i.tangentWS.xyz);
                    float3 fb = cross(fn0, ft) * fs;
                    // Task 7i fix round 1 (I2): the parent's bark on the collar takes the same parallax shift (the world
                    // shift in the parent's U / V frame), so its plates continue the trunk's across the crease
                    fA += float2(dot(pomWS, ft), dot(pomWS, fb)) / max(_BarkTile, 1e-3);
                    half3 fAlb = SAMPLE_TEXTURE2D_GRAD(_BarkAlbedo, sampler_BarkAlbedo, fA, fGx, fGy).rgb;
                    half3 fTn = UnpackNormalScale(SAMPLE_TEXTURE2D_GRAD(_BarkNormal, sampler_BarkNormal, fA, fGx, fGy), _BarkNormalScale);
                    half4 fMask = SAMPLE_TEXTURE2D_GRAD(_BarkMask, sampler_BarkMask, fA, fGx, fGy);
                    // Task 7i: the height contrast and edge softness per species (_ShrubJointBark; 0 = the Task 3e 0.6 / 0.2)
                    float jbH = _ShrubJointBark.x > 0.0 ? _ShrubJointBark.x : 0.6;
                    float jbS = _ShrubJointBark.y > 0.0 ? _ShrubJointBark.y : 0.2;
                    fR = smoothstep(-jbS, jbS, 2.0 * i.fillet.z - 1.0 + jbH * ((float)fMask.b - (float)mask.b)) * saturate(10.0 * i.fillet.z);
                    fN = normalize(ft * fTn.x + fb * fTn.y + fn0 * fTn.z);
                    alb = lerp(alb, fAlb, (half)fR);
                    mask = lerp(mask, fMask, (half)fR);
                    // the furrow cavity and shadow of the bark that shows: the parent's from its own height where it paints
                    float hP = (float)fMask.b;
                    float cavP = lerp(1.0, saturate(0.15 + 1.1 * hP), pomWv * _ShrubBarkPom2.x);
                    float shP = 1.0 - _ShrubBarkPom2.x * pomWv * saturate(1.0 - 1.2 * hP);
                    pomCav = lerp(pomCav, cavP, fR);
                    pomShadow = lerp(pomShadow, shP, fR);
                }
                // --- tree dry wood: bare where d + 0.3 (bark height - 0.5) >= 0.5 (the edge follows the bark plates),
                // the callus lip (0.15 <= d < 0.5) below it; the dry set in the bark's UV0 (its grain follows the twist)
                // with the same seam blend, sampled only where some dry wood shows (explicit gradients)
                float dE = i.dry.x + 0.3 * ((float)mask.b - 0.5);
                float dAa = clamp(fwidth(dE), 0.02, 0.25);
                float dryOn = _ShrubDryLook.w;   // 0 without a dry set (SetTree): no dry wood, no lip
                float wDry = smoothstep(0.5 - dAa, 0.5 + dAa, dE) * dryOn;
                float lip = smoothstep(0.12, 0.3, i.dry.x) * (1.0 - wDry) * dryOn;   // the rolled lip's crown
                float crease = smoothstep(0.36, 0.5, dE) * (1.0 - wDry) * dryOn;     // where it rolls into the dry wood
                float dTile = max(_ShrubDryWood.x, 1e-3);
                float2 dA = i.uv.xy / dTile;
                float2 dB = dA - float2(girth / dTile, 0.0);
                float2 dGx = ddx(dA), dGy = ddy(dA);
                half3 dAlb = half3(0.5h, 0.5h, 0.5h);
                half4 dMask = half4(0.6h, 1.0h, 1.0h, 1.0h);
                half dMean = 0.5h;
                tn = normalize(lerp(tn, half3(0.0h, 0.0h, 1.0h), (half)(0.5 * lip)));   // the lip is smooth, rolled
                [branch] if (wDry > 0.0)
                {
                    dAlb = lerp(SAMPLE_TEXTURE2D_GRAD(_DryAlbedo, sampler_BarkNormal, dA, dGx, dGy).rgb, SAMPLE_TEXTURE2D_GRAD(_DryAlbedo, sampler_BarkNormal, dB, dGx, dGy).rgb, (half)ws);
                    half4 dnA = SAMPLE_TEXTURE2D_GRAD(_DryNormal, sampler_BarkNormal, dA, dGx, dGy), dnB = SAMPLE_TEXTURE2D_GRAD(_DryNormal, sampler_BarkNormal, dB, dGx, dGy);
                    half3 dTn = normalize(lerp(UnpackNormalScale(dnA, (half)_ShrubDryWood.z), UnpackNormalScale(dnB, (half)_ShrubDryWood.z), (half)ws));
                    dMask = lerp(SAMPLE_TEXTURE2D_GRAD(_DryMask, sampler_BarkNormal, dA, dGx, dGy), SAMPLE_TEXTURE2D_GRAD(_DryMask, sampler_BarkNormal, dB, dGx, dGy), (half)ws);
                    // the scan's mean luminance (its last mip): the grain is the luminance around it
                    dMean = dot(SAMPLE_TEXTURE2D_LOD(_DryAlbedo, sampler_BarkNormal, float2(0.5, 0.5), 12.0).rgb, half3(0.2126h, 0.7152h, 0.0722h));
                    tn = normalize(lerp(tn, dTn, (half)wDry));
                }
            #endif
                float3 nG = normalize(i.normalWS);
                float3 tG = normalize(i.tangentWS.xyz - nG * dot(i.tangentWS.xyz, nG));
                float3 bG = cross(nG, tG) * i.tangentWS.w;
                float3 n = normalize(tG * tn.x + bG * tn.y + nG * tn.z);
            #if defined(_SHRUB_DRYWOOD)
                n = fR > 0.0 ? normalize(lerp(n, fN, fR)) : n;
            #endif
                float specVar = MC_NormalVariance(n);
                // hazel grey-brown: the pale grey-green scan desaturated, then tinted; twigs toward the young olive-brown
                half lum = dot(alb, half3(0.2126h, 0.7152h, 0.0722h));
            #if defined(_SHRUB_DRYWOOD)
                half young = (half)saturate((i.dbg.y - 1.0) * 0.6);   // the level (uv.w is the seam coordinate here)
                // joint fillets: where the parent's bark shows, its level's tint too (no tint seam at the skirt)
                young = lerp(young, (half)saturate((i.filletAxis.w - 1.0) * 0.6), (half)fR);
            #else
                half young = (half)saturate((i.uv.w - 1.0) * 0.6);
            #endif
                half3 tint = lerp(_BarkTint.rgb, _YoungBarkTint.rgb, young);
                half3 albedo = lerp(alb, lum.xxx * 1.15h, _BarkDesaturate) * tint;
            #if defined(_SHRUB_DRYWOOD)
                // the callus lip: a lighter, greyer rolled-bark crown, a dark crease where it rolls into the dry wood
                half lumB = dot(albedo, half3(0.2126h, 0.7152h, 0.0722h));
                albedo = lerp(albedo, lumB * half3(1.45h, 1.38h, 1.28h), (half)(0.5 * lip));
                albedo *= (half)lerp(1.0, _ShrubDryWood.y, crease);
                // dry wood: the tree's deadwood tint x the scan's grain (its luminance around the mean, contrast x
                // _ShrubDryLook.y) x the cracks (mask height); the dark cracks shift toward the warmer tints
                half gDry = dot(dAlb, half3(0.2126h, 0.7152h, 0.0722h)) / max(dMean, 0.001h);
                half gc = max(1.0h + (gDry - 1.0h) * (half)_ShrubDryLook.y, 0.35h);   // soft floor: satiny fibre streaks, not black pepper
                half cav = lerp(0.55h, 1.0h, saturate((dMask.b - 0.4h) * 2.0h));
                half3 dryAlb = ShrubDryColour(i.dry.y, 0.25 * _ShrubDryLook.x * saturate(1.0 - (float)gc)) * (gc * cav);
                albedo = lerp(albedo, dryAlb, (half)wDry);
                // dark holes (olive fix round 1): UV1.w at ShrubOlive.DarkMark (0.40 +- 0.05; knot-hole sockets, cavity
                // floors) darkens by _ShrubDryWood.w, independent of the bark height; w 0 (every other species) = no change
                half holeDark = (half)(_ShrubDryWood.w * saturate(1.0 - abs(i.dry.x - 0.40) * 20.0));
                albedo *= 1.0h - holeDark;
            #elif defined(_SHRUB_TUBE)
                // far wood: a dead strand segment (a jin, a dead apex) in the tree's deadwood tint (no dry textures; the
                // area-mean of the mesh bark's dry wood), its dry share blended
                albedo = lerp(albedo, ShrubDryColour(i.dry.y, 0.0) * (half)lerp(0.85, 1.05, (float)mask.b), (half)(saturate(i.dry.x) * _ShrubDryLook.w));
            #endif
                SkyWet rain = SkyWetness(posWS, nG);
                SkyWetAlbedo(rain, 0.9, albedo);
                half occ = mask.g * (half)i.volNAo.w;
                float rough = max(0.6, (float)mask.r);
            #if defined(_SHRUB_DRYWOOD)
                occ = lerp(occ, dMask.g * (half)i.volNAo.w, (half)wDry);
                occ *= (half)lerp(pomCav, 1.0, wDry);   // the parallax furrows' cavity (bark only; 1 when the relief is off)
                occ *= 1.0h - holeDark;                  // a hole sees no sky and gives no highlight
                rough = lerp(lerp(rough, max(rough, 0.8), lip), max(0.6, (float)dMask.r), wDry);
            #endif
                half ndl = (half)dot(n, Ld);
                half diffuse = max(saturate((ndl + _Wrap * 0.5h) / (1.0h + _Wrap * 0.5h)), _AmbientFloor);
                half3 sun = L.color * (L.shadowAttenuation * diffuse);
                float spec = ShrubSpec(n, Ld, V, rough, 0.035, specVar) * _BarkSpecular * L.shadowAttenuation * occ;
            #if defined(_SHRUB_DRYWOOD)
                sun *= (half)pomShadow; spec *= pomShadow;   // the furrows shade themselves (1 when the relief is off)
            #endif
                rgb = albedo * (sun * lerp(0.7h, 1.0h, occ) + SampleSH((half3)n) * occ) + (half3)(L.color * spec);
                SkyWetFilm(rain, rgb, posWS, n, nG, Ld, L.color * (L.shadowAttenuation * occ), occ, specVar);
            #else
                // --- leaf
                float2 p = i.uv.xy;
                float fp = ShrubLeafFootprint(p);
                ShrubLeafSurf sf = ShrubLeafSurface(p, i.uv.z, i.hash, fp);
                clip(sf.cov);
                float far = i.uv.w;
                float3 N = normalize(i.normalWS);
                float3 T = normalize(i.tangentWS.xyz - N * dot(i.tangentWS.xyz, N));
                float3 X = cross(N, T);
                float3 nTop = normalize(N - X * sf.dz.y - T * sf.dz.z);
                bool top = dot(N, V) >= 0.0;
                float3 nFace = top ? nTop : -nTop;
                float3 nGeoV = top ? N : -N;                // the geometric normal on the side we see
                float vb = lerp((float)_VolumeNormalNear, (float)_VolumeNormalFar, far);
            #if defined(_SHRUB_TREELEAF)
                bool card = _ShrubTreeLeaf.x > 0.5;
                if (card) vb = max(vb, 0.6);   // a needle spray is lit as a tuft, mostly by the pad's (volume's) normal
                if (_ShrubTreeLeaf.x > 1.5) vb = max(vb, SHRUB_CLUMP_VB);   // a clump card: by the mass normal
                vb = max(vb, (float)_ShrubCrownNormal.x);   // Task 7h: the crown normal's blend (both faces: the same normal)
            #endif
                float3 n = normalize(lerp(nFace, normalize(i.volNAo.xyz), vb));
                float specVar = MC_NormalVariance(n);

                // colour: per leaf tint, paler veins, the paler underside, edge yellowing, damage rims
                float h1 = ShrubHash01((uint)i.hash * 31u + 17u), h2 = ShrubHash01((uint)i.hash * 57u + 3u);
                half3 tintL = (half3)(lerp(0.86, 1.12, h1) * lerp(float3(1.0, 1.0, 1.0), float3(1.12, 1.05, 0.7), 0.35 * h2));
                half3 albedo = (top ? _LeafTop.rgb : _LeafUnder.rgb) * tintL;
                albedo *= (half)(1.0 + (top ? 0.16 : 0.3) * sf.vein + (top ? 0.3 : 0.4) * sf.midrib);
                half yellowAmt = 0.0h;
            #if defined(_SHRUB_TREELEAF)
                // needles: the same colour both sides (a little of the underside's), the card's needle detail and twig AO;
                // no edge yellowing or bites (the card's edges are needle tips): an old card browns whole by hash
                if (card)
                {
                    albedo = lerp(_LeafTop.rgb, _LeafUnder.rgb, top ? 0.0h : 0.3h) * tintL * sf.card;
                    albedo = lerp(albedo, _LeafAutumn.rgb * tintL * sf.card, (half)(h2 < _YellowFrac ? 0.35 + 0.4 * h1 : 0.0));
                }
                else
            #endif
                if (h2 < _YellowFrac)
                {
                    float edge = 1.0 - smoothstep(0.0, 0.07 + 0.1 * h1, sf.cov);
                    float blotch = smoothstep(0.55, 0.9, sin(p.x * 23.0 + h1 * 9.0) * sin(p.y * 17.0 + h2 * 13.0));
                    yellowAmt = (half)saturate((edge + 0.5 * blotch) * lerp(0.55, 1.0, h1));
                }
                albedo = lerp(albedo, _LeafAutumn.rgb * tintL, yellowAmt);
            #if defined(_SHRUB_TREELEAF)
                if (!card)
            #endif
                if (ShrubHash01((uint)i.hash * 3u + 11u) < _DamageFrac)
                    albedo = lerp(albedo, _LeafAutumn.rgb * 0.45h, (half)(0.7 * (1.0 - smoothstep(0.0, 0.015, sf.cov))));
                // far: the vein / tint contrast flattens to the mean
            #if defined(_SHRUB_TREELEAF)
                if (!card)
            #endif
                albedo = lerp(albedo, (top ? _LeafTop.rgb : _LeafUnder.rgb) * 1.05h, (half)(far * 0.5));

            #if defined(_SHRUB_TREELEAF)
                if (_ShrubCloud.x > 1.5) albedo *= (half3)lerp(float3(0.9, 0.9, 0.9), float3(1.75, 1.45, 1.15), 0.04 + 0.4 * h1 * h1);   // some leaves young and yellow-green
            #endif
                SkyWet rain = SkyWetEven(posWS, nGeoV);
                SkyWetAlbedo(rain, 0.25, albedo);
                rain.film *= 1.0 - 0.6 * far;
                half occ = (half)i.volNAo.w;
                half ndl = (half)dot(n, Ld);
                half diffuse = max(saturate((ndl + _Wrap) / (1.0h + _Wrap)), _AmbientFloor);
                half3 sun = L.color * (L.shadowAttenuation * diffuse);
                // translucency: light through the blade from the other side, warmer and brighter, veins block it
                half backlit = (half)saturate(-dot(nGeoV, Ld));
                half forward = (half)pow(saturate(dot(V, -Ld)), 4.0);
                half3 transCol = saturate(albedo * half3(1.5h, 1.75h, 0.6h) + half3(0.02h, 0.03h, 0.0h));
                half3 trans = transCol * (_Translucency * (0.65h * backlit + 0.55h * forward) * (1.0h - 0.45h * (half)sf.vein - 0.5h * (half)sf.midrib))
                            * (L.shadowAttenuation * lerp(0.6h, 1.0h, occ));
                // gloss on the top only (hazel is softly hairy beneath), low: a waxy sheen, not a mirror
                float smooth = top ? (float)_LeafGloss * (1.0 - 0.6 * (float)yellowAmt) : 0.2;
                float rough = lerp(1.0 - smooth, 0.65, far);
                float spec = top ? ShrubSpec(n, Ld, V, rough, 0.04, specVar) * _LeafSpecular * L.shadowAttenuation * occ : 0.0;
            #if defined(_SHRUB_TREELEAF)
                // Task 7j cloud clumps (frond / twig cards): the baked clump AO also shades the sun (the clump's own shadow:
                // dark insides and undersides), and the skin facing the sun gets a lit rim (the clump normal . L x skin);
                // the light through the blade too (its 0.6 floor would make dark inner tufts glow back-lit): lerp(0.15, 1, ao)
                half sunOcc = lerp(0.6h, 1.0h, occ);
                if (_ShrubCloud.x > 1.5) sunOcc = (half)lerp(1.0 - _ShrubCloud.y, 1.0, (float)occ);   // leafy shoots: the baked shade is the colour's own depth
                else if (_ShrubCloud.x > 0.5 && _ShrubTreeLeaf.x > 2.5)
                {
                    sunOcc = (half)(lerp(1.0 - _ShrubCloud.y, 1.0, (float)occ)
                                    * (1.0 + _ShrubCloud.z * saturate(dot(normalize(i.volNAo.xyz), Ld)) * (float)(occ * occ)));
                    trans *= lerp(0.15h, 1.0h, occ) / lerp(0.6h, 1.0h, occ);
                }
                rgb = albedo * (sun * sunOcc + SampleSH((half3)n) * occ) + L.color * trans + (half3)(L.color * spec);
            #else
                rgb = albedo * (sun * lerp(0.6h, 1.0h, occ) + SampleSH((half3)n) * occ) + L.color * trans + (half3)(L.color * spec);
            #endif
                SkyWetFilm(rain, rgb, posWS, n, nGeoV, Ld, L.color * (L.shadowAttenuation * occ), 0.8 * occ, specVar);
            #endif
                if (_ShrubDebug > 0.5) rgb = ShrubDebugColour(i.dbg.y, i.dbg.x) * (0.35h + 0.65h * (half)saturate(dot(normalize(i.normalWS), Ld) * 0.5 + 0.5));
                rgb = MixFog(rgb, i.posFog.w);
                return half4(rgb, 1.0h);
            }
        #endif
            ENDHLSL
        }

        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode" = "ShadowCaster" }
            ZWrite On
            ZTest LEqual
            ColorMask 0

            HLSLPROGRAM
            #pragma target 4.5
            #pragma shader_feature_local _ _SHRUB_LEAF _SHRUB_TUBE _SHRUB_PART _SHRUB_CORE _SHRUB_DRYWOOD _SHRUB_TREELEAF
            #pragma shader_feature_local _ _SHRUB_INSTANCED
            #pragma shader_feature_local _ _SHRUB_CUT
            #pragma vertex ShadowVert
            #pragma fragment ShadowFrag
            #pragma multi_compile_vertex _ _CASTING_PUNCTUAL_LIGHT_SHADOW
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Shadows.hlsl"

            float3 _LightDirection;
            float3 _LightPosition;

        #if defined(_SHRUB_PART)
            // Berry cards turn to the light (the ellipsoid cast along the light's rays, no depth of its own: a card through
            // the centre lights the near half and shadows the far half, as N.L does); flowers cast their petals.
            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 posWS : TEXCOORD0;
                float2 uv : TEXCOORD1;
                nointerpolation float4 centreR : TEXCOORD2;
                nointerpolation float4 axisX : TEXCOORD3;
                nointerpolation float4 axisZ : TEXCOORD4;
                nointerpolation uint info : TEXCOORD5;
                nointerpolation float4 light : TEXCOORD6;   // xyz the light's position (w 1) or the direction toward it (w 0)
            };

            Varyings ShadowVert(ShrubVIn v)
            {
            #if _CASTING_PUNCTUAL_LIGHT_SHADOW
                ShrubPartV b = ShrubPartVertex(v, false, _LightPosition, false);
                float3 lightDir = normalize(_LightPosition - b.posWS);
                float4 light = float4(_LightPosition, 1.0);
            #else
                ShrubPartV b = ShrubPartVertex(v, false, _LightDirection, true);
                float3 lightDir = _LightDirection;
                float4 light = float4(_LightDirection, 0.0);
            #endif
                float4 positionCS = TransformWorldToHClip(ApplyShadowBias(b.posWS, lightDir, lightDir));
            #if UNITY_REVERSED_Z
                positionCS.z = min(positionCS.z, UNITY_NEAR_CLIP_VALUE);
            #else
                positionCS.z = max(positionCS.z, UNITY_NEAR_CLIP_VALUE);
            #endif
                Varyings o;
                o.positionCS = positionCS;
                o.posWS = b.posWS;
                o.uv = b.uv;
                o.centreR = float4(b.centre, b.radius);
                o.axisX = float4(b.axisX, b.lod);
                o.axisZ = float4(b.axisZ, b.stalk);
                o.info = b.info;
                o.light = light;
                return o;
            }

            half4 ShadowFrag(Varyings i) : SV_Target
            {
                if (i.axisZ.w < 0.5)
                {
                    if ((i.info & 3u) == SHRUB_PART_FLOWER)
                    {
                        float phi, rho;
                        clip(ShrubPetalCoverage(i.uv, i.info >> 16, phi, rho));
                    }
                    else
                    {
                        float3 dir = i.light.w > 0.5 ? normalize(i.posWS - i.light.xyz) : -i.light.xyz;
                        float3 pu; float rim;
                        ShrubBerryRay(i.posWS - dir, dir, i.centreR.xyz, i.centreR.w, i.axisX.xyz, i.axisZ.xyz, pu, rim);
                        clip(1.0 - rim);
                    }
                }
                return 0;
            }
        #elif defined(_SHRUB_CORE)
            // The core casts (the far 26-vertex mesh, ShadowsOnly list), its leafy outline cut as seen from the light.
            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 posWS : TEXCOORD0;
                float3 normalWS : TEXCOORD1;
                float3 local : TEXCOORD2;
                nointerpolation uint hash : TEXCOORD3;
                nointerpolation float2 leaf : TEXCOORD5;
                nointerpolation float4 light : TEXCOORD4;   // xyz the light's position (w 1) or the direction toward it (w 0)
            };

            Varyings ShadowVert(ShrubVIn v)
            {
                ShrubCoreV b = ShrubCoreVertex(v, false);
            #if _CASTING_PUNCTUAL_LIGHT_SHADOW
                float3 lightDir = normalize(_LightPosition - b.posWS);
                float4 light = float4(_LightPosition, 1.0);
            #else
                float3 lightDir = _LightDirection;
                float4 light = float4(_LightDirection, 0.0);
            #endif
                // a blob casts as a disc through its middle: the half of its leaves behind that is in shade, as among real leaves
                if (_ShrubBlob.x > 0.5) b.posWS -= lightDir * dot(b.posWS - b.centre, lightDir);
                float4 positionCS = TransformWorldToHClip(ApplyShadowBias(b.posWS, _ShrubBlob.x > 0.5 ? 0.0 : b.normalWS, lightDir));
            #if UNITY_REVERSED_Z
                positionCS.z = min(positionCS.z, UNITY_NEAR_CLIP_VALUE);
            #else
                positionCS.z = max(positionCS.z, UNITY_NEAR_CLIP_VALUE);
            #endif
                Varyings o;
                o.positionCS = positionCS;
                o.posWS = b.posWS;
                o.normalWS = b.geoWS;
                o.leaf = b.blob.xy;
                o.local = b.local;
                o.hash = b.hash;
                o.light = light;
                return o;
            }

            half4 ShadowFrag(Varyings i) : SV_Target
            {
                float3 toLight = i.light.w > 0.5 ? normalize(i.light.xyz - i.posWS) : i.light.xyz;
                if (_ShrubBlob.x > 0.5) clip(ShrubBlobAt(i.local, i.normalWS, toLight, i.hash, i.leaf.x, i.leaf.y, 1.0).cov);
                else clip(ShrubCoreCover(i.local, i.normalWS, toLight, i.hash));
                return 0;
            }
        #else
            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float4 uv : TEXCOORD0;
                nointerpolation uint hash : TEXCOORD1;
            #if defined(_SHRUB_INSTANCED)
                nointerpolation float2 lodFade : TEXCOORD2;
            #endif
            #if defined(SHRUB_CUT_ON)
                float2 cutRun : TEXCOORD14;                      // the run test (ShrubCutClip): interpolated
                nointerpolation float2 cutRunFlat : TEXCOORD15;  // and flat
            #endif
            };

            Varyings ShadowVert(ShrubVIn v)
            {
                ShrubV b = ShrubBuildVertex(v, false);
            #if _CASTING_PUNCTUAL_LIGHT_SHADOW
                float3 lightDir = normalize(_LightPosition - b.posWS);
            #else
                float3 lightDir = _LightDirection;
            #endif
                // a two-sided leaf biases along the normal that faces the light (as the grass)
                float3 nL = b.normalWS;
            #if defined(_SHRUB_LEAF)
                nL = dot(nL, lightDir) < 0.0 ? -nL : nL;
            #endif
                float4 positionCS = TransformWorldToHClip(ApplyShadowBias(b.posWS, nL, lightDir));
            #if UNITY_REVERSED_Z
                positionCS.z = min(positionCS.z, UNITY_NEAR_CLIP_VALUE);
            #else
                positionCS.z = max(positionCS.z, UNITY_NEAR_CLIP_VALUE);
            #endif
                Varyings o;
                o.positionCS = positionCS;
                o.uv = b.uv;
                o.hash = b.hash;
            #if defined(_SHRUB_INSTANCED)
                o.lodFade = b.lodFade;
            #endif
            #if defined(SHRUB_CUT_ON)
                o.cutRun = b.cutRun;
                o.cutRunFlat = b.cutRun;
            #endif
                return o;
            }

            half4 ShadowFrag(Varyings i) : SV_Target
            {
                // both cross-fading bark LODs cast, with the same complementary dithers (no shadow pop)
                ShrubLodClip(i.positionCS);
            #if defined(_SHRUB_INSTANCED)
                ShrubLodClipFade(i.positionCS, i.lodFade);
            #endif
            #if defined(SHRUB_CUT_ON)
                ShrubCutClip(i.cutRun, i.cutRunFlat);
            #endif
            #if defined(_SHRUB_LEAF)
                clip(ShrubLeafSurface(i.uv.xy, i.uv.z, i.hash, ShrubLeafFootprint(i.uv.xy)).cov);
            #endif
                return 0;
            }
        #endif
            ENDHLSL
        }

        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode" = "DepthOnly" }
            ZWrite On
            ColorMask R

            HLSLPROGRAM
            #pragma target 4.5
            #pragma shader_feature_local _ _SHRUB_LEAF _SHRUB_TUBE _SHRUB_PART _SHRUB_CORE _SHRUB_DRYWOOD _SHRUB_TREELEAF
            #pragma shader_feature_local _ _SHRUB_INSTANCED
            #pragma shader_feature_local _ _SHRUB_CUT
            #pragma vertex DepthVert
            #pragma fragment DepthFrag

        #if defined(_SHRUB_PART)
            ShrubPartVaryings DepthVert(ShrubVIn v) { return ShrubPartVert(v); }

            half DepthFrag(ShrubPartVaryings i, out float depthOut : SV_Depth) : SV_Target
            {
                depthOut = ShrubPartPixel(i, false).depth;
                return 0;
            }
        #elif defined(_SHRUB_CORE)
            ShrubCoreVaryings DepthVert(ShrubVIn v) { return ShrubCoreVert(v); }

            half DepthFrag(ShrubCoreVaryings i) : SV_Target
            {
                ShrubCoreClip(i);
                return 0;
            }
        #else
            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float4 uv : TEXCOORD0;
                nointerpolation uint hash : TEXCOORD1;
            #if defined(_SHRUB_INSTANCED)
                nointerpolation float2 lodFade : TEXCOORD2;
            #endif
            #if defined(SHRUB_CUT_ON)
                float2 cutRun : TEXCOORD14;                      // the run test (ShrubCutClip): interpolated
                nointerpolation float2 cutRunFlat : TEXCOORD15;  // and flat
            #endif
            };

            Varyings DepthVert(ShrubVIn v)
            {
                ShrubV b = ShrubBuildVertex(v, false);
                Varyings o;
                precise float4 pcs = TransformWorldToHClip(b.posWS); o.positionCS = pcs;
                o.uv = b.uv;
                o.hash = b.hash;
            #if defined(_SHRUB_INSTANCED)
                o.lodFade = b.lodFade;
            #endif
            #if defined(SHRUB_CUT_ON)
                o.cutRun = b.cutRun;
                o.cutRunFlat = b.cutRun;
            #endif
                return o;
            }

            half DepthFrag(Varyings i) : SV_Target
            {
                ShrubLodClip(i.positionCS);
            #if defined(_SHRUB_INSTANCED)
                ShrubLodClipFade(i.positionCS, i.lodFade);
            #endif
            #if defined(SHRUB_CUT_ON)
                ShrubCutClip(i.cutRun, i.cutRunFlat);
            #endif
            #if defined(_SHRUB_LEAF)
                clip(ShrubLeafSurface(i.uv.xy, i.uv.z, i.hash, ShrubLeafFootprint(i.uv.xy)).cov);
            #endif
                return 0;
            }
        #endif
            ENDHLSL
        }

        // SSAO runs from depth + normals: URP fills _CameraDepthTexture from this pass (DepthNormalsOut.hlsl).
        Pass
        {
            Name "DepthNormals"
            Tags { "LightMode" = "DepthNormals" }
            ZWrite On

            HLSLPROGRAM
            #pragma target 4.5
            #pragma shader_feature_local _ _SHRUB_LEAF _SHRUB_TUBE _SHRUB_PART _SHRUB_CORE _SHRUB_DRYWOOD _SHRUB_TREELEAF
            #pragma shader_feature_local _ _SHRUB_INSTANCED
            #pragma shader_feature_local _ _SHRUB_CUT
            #pragma vertex DepthNormalsVert
            #pragma fragment DepthNormalsFrag
            #pragma multi_compile_fragment _ _GBUFFER_NORMALS_OCT
            #include "DepthNormalsOut.hlsl"

            TEXTURE2D(_BarkNormal); SAMPLER(sampler_BarkNormal);
        #if defined(_SHRUB_DRYWOOD)
            // _BarkMask (HLSLINCLUDE, Task 7i): the dry edge follows the bark height; read with sampler_BarkNormal, as the dry set
            TEXTURE2D(_DryNormal);
        #endif

        #if defined(_SHRUB_PART)
            ShrubPartVaryings DepthNormalsVert(ShrubVIn v) { return ShrubPartVert(v); }

            half4 DepthNormalsFrag(ShrubPartVaryings i, out float depthOut : SV_Depth) : SV_Target
            {
                ShrubPartSurf sf = ShrubPartPixel(i, true);
                depthOut = sf.depth;
                return MC_DepthNormalsOut(sf.n);
            }
        #elif defined(_SHRUB_CORE)
            ShrubCoreVaryings DepthNormalsVert(ShrubVIn v) { return ShrubCoreVert(v); }

            half4 DepthNormalsFrag(ShrubCoreVaryings i) : SV_Target
            {
                ShrubCoreClip(i);
                return MC_DepthNormalsOut(normalize(_ShrubBlob.x > 0.5 ? i.geoWS : i.normalWS));
            }
        #else
            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 normalWS : TEXCOORD0;
                float4 tangentWS : TEXCOORD1;
                float4 uv : TEXCOORD2;
                float3 volN : TEXCOORD3;
                float3 posWS : TEXCOORD4;
                nointerpolation uint hash : TEXCOORD5;
            #if defined(_SHRUB_INSTANCED)
                nointerpolation float2 lodFade : TEXCOORD6;
            #endif
            #if defined(_SHRUB_DRYWOOD)
                float dry : TEXCOORD7;          // damage d
                float4 fillet : TEXCOORD8;      // joint fillets (as Forward)
                float4 filletAxis : TEXCOORD9;
            #endif
            #if defined(SHRUB_CUT_ON)
                float2 cutRun : TEXCOORD14;                      // the run test (ShrubCutClip): interpolated
                nointerpolation float2 cutRunFlat : TEXCOORD15;  // and flat
            #endif
            };

            Varyings DepthNormalsVert(ShrubVIn v)
            {
                ShrubV b = ShrubBuildVertex(v, false);
                Varyings o;
                precise float4 pcs = TransformWorldToHClip(b.posWS); o.positionCS = pcs;
                o.normalWS = b.normalWS;
                o.tangentWS = b.tangentWS;
                o.uv = b.uv;
                o.volN = b.volN;
                o.posWS = b.posWS;
                o.hash = b.hash;
            #if defined(_SHRUB_INSTANCED)
                o.lodFade = b.lodFade;
            #endif
            #if defined(_SHRUB_DRYWOOD)
                o.dry = b.dry.x;
                o.fillet = b.fillet;
                o.filletAxis = b.filletAxis;
            #endif
            #if defined(SHRUB_CUT_ON)
                o.cutRun = b.cutRun;
                o.cutRunFlat = b.cutRun;
            #endif
                return o;
            }

            half4 DepthNormalsFrag(Varyings i) : SV_Target
            {
                ShrubLodClip(i.positionCS);
            #if defined(_SHRUB_INSTANCED)
                ShrubLodClipFade(i.positionCS, i.lodFade);
            #endif
            #if defined(SHRUB_CUT_ON)
                ShrubCutClip(i.cutRun, i.cutRunFlat);
            #endif
                float3 nG = normalize(i.normalWS);
            #if !defined(_SHRUB_LEAF)
                // the same mapped normal as Forward (without the seam blend: SSAO cannot see it)
                float2 uvA = i.uv.xy / max(_BarkTile, 1e-3);
                half3 tn = UnpackNormalScale(SAMPLE_TEXTURE2D(_BarkNormal, sampler_BarkNormal, uvA), _BarkNormalScale);
            #if defined(_SHRUB_DRYWOOD)
                // the dry wood and the callus lip as Forward (the same edge from the bark height at uvA)
                float dE = i.dry + 0.3 * ((float)SAMPLE_TEXTURE2D(_BarkMask, sampler_BarkNormal, uvA).b - 0.5);
                float dAa = clamp(fwidth(dE), 0.02, 0.25);
                float wDry = smoothstep(0.5 - dAa, 0.5 + dAa, dE) * _ShrubDryLook.w;
                float lip = smoothstep(0.12, 0.3, i.dry) * (1.0 - wDry) * _ShrubDryLook.w;
                tn = normalize(lerp(tn, half3(0.0h, 0.0h, 1.0h), (half)(0.5 * lip)));
                float2 dA = i.uv.xy / max(_ShrubDryWood.x, 1e-3);
                float2 dGx = ddx(dA), dGy = ddy(dA);
                [branch] if (wDry > 0.0)
                    tn = normalize(lerp(tn, UnpackNormalScale(SAMPLE_TEXTURE2D_GRAD(_DryNormal, sampler_BarkNormal, dA, dGx, dGy), (half)_ShrubDryWood.z), (half)wDry));
            #endif
                float3 tG = normalize(i.tangentWS.xyz - nG * dot(i.tangentWS.xyz, nG));
                float3 bG = cross(nG, tG) * i.tangentWS.w;
            #if defined(_SHRUB_DRYWOOD)
                // joint fillets: the parent's bark normal blended in as Forward (the same weight from the two heights)
                float3 nOut = normalize(tG * tn.x + bG * tn.y + nG * tn.z);
                // the own height with Forward's seam blend (the same blend weight), derivatives before the branch
                float fGirth = i.uv.z;
                float2 fUvA = i.uv.xy / max(_BarkTile, 1e-3);
                float2 fUvB = fUvA - float2(fGirth / max(_BarkTile, 1e-3), 0.0);
                float2 oGx = ddx(fUvA), oGy = ddy(fUvA);
                float fWs = fGirth > 1e-4 ? smoothstep(fGirth - min(0.25 * fGirth, 0.03), fGirth, i.uv.w) : 0.0;
                float2 fA = i.fillet.xy / max(_BarkTile, 1e-3);
                float2 fGx = ddx(fA), fGy = ddy(fA);
                bool fOn = i.fillet.z > 0.0 && abs(i.fillet.w) > 1e-4 && fwidth(i.fillet.x) < 0.25 * abs(i.fillet.w);
                [branch] if (fOn)
                {
                    half3 fTn = UnpackNormalScale(SAMPLE_TEXTURE2D_GRAD(_BarkNormal, sampler_BarkNormal, fA, fGx, fGy), _BarkNormalScale);
                    float hF = (float)SAMPLE_TEXTURE2D_GRAD(_BarkMask, sampler_BarkNormal, fA, fGx, fGy).b;
                    float hO = lerp((float)SAMPLE_TEXTURE2D_GRAD(_BarkMask, sampler_BarkNormal, fUvA, oGx, oGy).b,
                                    (float)SAMPLE_TEXTURE2D_GRAD(_BarkMask, sampler_BarkNormal, fUvB, oGx, oGy).b, fWs);
                    float jbH = _ShrubJointBark.x > 0.0 ? _ShrubJointBark.x : 0.6;   // Task 7i: = Forward
                    float jbS = _ShrubJointBark.y > 0.0 ? _ShrubJointBark.y : 0.2;
                    float fR = smoothstep(-jbS, jbS, 2.0 * i.fillet.z - 1.0 + jbH * (hF - hO)) * saturate(10.0 * i.fillet.z);
                    float fs = i.fillet.w < 0.0 ? -1.0 : 1.0;
                    float3 ft = cross(i.filletAxis.xyz, nG);
                    ft = dot(ft, ft) > 1e-8 ? normalize(ft) * fs : tG;
                    float3 fb = cross(nG, ft) * fs;
                    nOut = normalize(lerp(nOut, normalize(ft * fTn.x + fb * fTn.y + nG * fTn.z), fR));
                }
                return MC_DepthNormalsOut(nOut);
            #else
                return MC_DepthNormalsOut(normalize(tG * tn.x + bG * tn.y + nG * tn.z));
            #endif
            #else
                ShrubLeafSurf sf = ShrubLeafSurface(i.uv.xy, i.uv.z, i.hash, ShrubLeafFootprint(i.uv.xy));
                clip(sf.cov);
                float3 T = normalize(i.tangentWS.xyz - nG * dot(i.tangentWS.xyz, nG));
                float3 X = cross(nG, T);
                float3 nTop = normalize(nG - X * sf.dz.y - T * sf.dz.z);
                bool top = dot(nG, _WorldSpaceCameraPos - i.posWS) >= 0.0;
                float vb = lerp((float)_VolumeNormalNear, (float)_VolumeNormalFar, i.uv.w);
            #if defined(_SHRUB_TREELEAF)
                if (_ShrubTreeLeaf.x > 0.5) vb = max(vb, 0.6);   // as Forward
                if (_ShrubTreeLeaf.x > 1.5) vb = max(vb, SHRUB_CLUMP_VB);
                vb = max(vb, (float)_ShrubCrownNormal.x);   // as Forward
            #endif
                return MC_DepthNormalsOut(normalize(lerp(top ? nTop : -nTop, normalize(i.volN), vb)));
            #endif
            }
        #endif
            ENDHLSL
        }

        // TAA motion: the shrub this frame and with last frame's segment frames, volume wind, sway clock and object
        // matrix, both through the non-jittered matrices. ShrubRenderer draws with motionVectorMode Object and the
        // SubShader's AlwaysRenderMotionVectors tag, so URP runs this pass every frame.
        Pass
        {
            Name "MotionVectors"
            Tags { "LightMode" = "MotionVectors" }
            ColorMask RG
            // marks the motion depth buffer for GrassSoft.shader (shrubs: movement only, no edge softening); no one else uses that buffer's stencil
            Stencil { Ref 32 WriteMask 96 Pass Replace }

            HLSLPROGRAM
            #pragma target 4.5
            #pragma shader_feature_local _ _SHRUB_LEAF _SHRUB_TUBE _SHRUB_PART _SHRUB_CORE _SHRUB_DRYWOOD _SHRUB_TREELEAF
            #pragma shader_feature_local _ _SHRUB_INSTANCED
            #pragma shader_feature_local _ _SHRUB_CUT
            #pragma vertex MotionVert
            #pragma fragment MotionFrag

        #if defined(_SHRUB_PART)
            // last frame's frames for every vertex; a berry pixel moves with its centre (its ellipsoid hit + the centre's motion)
            ShrubPartVaryings MotionVert(ShrubVIn v)
            {
                ShrubPartV b = ShrubPartVertex(v, false, _WorldSpaceCameraPos, false);
                ShrubPartV p = ShrubPartVertex(v, true, _WorldSpaceCameraPos, false);
                b.prevWS = p.posWS;
                b.delta = p.centre - b.centre;
                return ShrubPartOut(b);
            }

            float4 MotionFrag(ShrubPartVaryings i, out float depthOut : SV_Depth) : SV_Target
            {
                ShrubPartSurf sf = ShrubPartPixel(i, false);
                depthOut = sf.depth;
                bool berry = i.axisZ.w < 0.5 && (i.info & 3u) != SHRUB_PART_FLOWER;
                float3 prevP = berry ? sf.posWS + i.delta : i.prevWS;
                float4 curCS = mul(_NonJitteredViewProjMatrix, float4(sf.posWS, 1.0));
                float4 prevCS = mul(_PrevViewProjMatrix, float4(prevP, 1.0));
                return float4(MC_MotionVector(curCS, prevCS), 0.0, 0.0);
            }
        #elif defined(_SHRUB_CORE)
            // last frame's frames for every core vertex (the core rides on its twigs)
            ShrubCoreVaryings MotionVert(ShrubVIn v)
            {
                ShrubCoreVaryings o = ShrubCoreOut(ShrubCoreVertex(v, false));
                o.prevWS = ShrubCoreVertex(v, true).posWS;
                return o;
            }

            float4 MotionFrag(ShrubCoreVaryings i) : SV_Target
            {
                ShrubCoreClip(i);
                float4 curCS = mul(_NonJitteredViewProjMatrix, float4(i.posWS, 1.0));
                float4 prevCS = mul(_PrevViewProjMatrix, float4(i.prevWS, 1.0));
                return float4(MC_MotionVector(curCS, prevCS), 0.0, 0.0);
            }
        #else
            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float4 curCS : TEXCOORD0;
                float4 prevCS : TEXCOORD1;
                float4 uv : TEXCOORD2;
                nointerpolation uint hash : TEXCOORD3;
            #if defined(_SHRUB_INSTANCED)
                nointerpolation float2 lodFade : TEXCOORD4;
            #endif
            #if defined(SHRUB_CUT_ON)
                float2 cutRun : TEXCOORD14;                      // the run test (ShrubCutClip): interpolated
                nointerpolation float2 cutRunFlat : TEXCOORD15;  // and flat
            #endif
            };

            Varyings MotionVert(ShrubVIn v)
            {
                ShrubV b = ShrubBuildVertex(v, false);
                ShrubV p = ShrubBuildVertex(v, true);
                Varyings o;
                precise float4 pcs = TransformWorldToHClip(b.posWS); o.positionCS = pcs;
                o.curCS = mul(_NonJitteredViewProjMatrix, float4(b.posWS, 1.0));
                o.prevCS = mul(_PrevViewProjMatrix, float4(p.posWS, 1.0));
                o.uv = b.uv;
                o.hash = b.hash;
            #if defined(_SHRUB_INSTANCED)
                o.lodFade = b.lodFade;
            #endif
            #if defined(SHRUB_CUT_ON)
                o.cutRun = b.cutRun;
                o.cutRunFlat = b.cutRun;
            #endif
                return o;
            }

            float4 MotionFrag(Varyings i) : SV_Target
            {
                ShrubLodClip(i.positionCS);
            #if defined(_SHRUB_INSTANCED)
                ShrubLodClipFade(i.positionCS, i.lodFade);
            #endif
            #if defined(SHRUB_CUT_ON)
                ShrubCutClip(i.cutRun, i.cutRunFlat);
            #endif
            #if defined(_SHRUB_LEAF)
                clip(ShrubLeafSurface(i.uv.xy, i.uv.z, i.hash, ShrubLeafFootprint(i.uv.xy)).cov);
            #endif
                return float4(MC_MotionVector(i.curCS, i.prevCS), 0.0, 0.0);
            }
        #endif
            ENDHLSL
        }
    }
}

// Procedural grass blades (URP). Drawn with Graphics.RenderPrimitivesIndexedIndirect
// by GrassSystem: there is no blade mesh. Each instance is one blade whose
// 32-byte record (root, up, facing/tilt/bend, height/width/side curve, seed,
// colours; GrassCommon.hlsl) the vertex shader turns into
// a tapered strip of 7 or 3 segments (by LOD, the 7 morphing into the 3) along a cubic Bezier whose control points the wind
// moves (GrassBlade.hlsl), with a rounded normal and a glancing-angle widen (Ghost of Tsushima).
//
//   _Blades        the pool GrassScatter.compute filled
//   _VisibleBlades indices into it that survived this frame's CSCull, one
//                  region per LOD; _LodOffset selects the region (bit 31 of an entry: a short blade's second blade)
//   _Segments      strip segments for this draw (index buffer must match): 7 high, 3 low
//   _GrassLod      x high-LOD distance, y morph range, z 1 = this draw is the high LOD (it morphs)
//   _GrassEye      the eye CSCull measured from: the far widen/shrink and the morph use the same distance
//   _GrassShadow   shadows (look pass 1 Task 7): the LOD draws cast nothing; a third ShadowsOnly draw (3 segments) holds
//                  the blades within shadowDistance, culled by distance + a light-swept frustum test, not by the
//                  camera frustum or Hi-Z. Far blades get a cheap fake self-shadow in Forward instead.
//
// Shading (Ghost of Tsushima, grass-ghost Task 7): hand-lit main light with wrap, SH ambient, main-light shadows.
//   albedo        biome base -> tip by t^0.8 (the record's tip already carries dryness/clump yellow), toward a dry
//                 yellow by _TipYellow x t^2, x a per-blade tint 0.88..1.12 (BuildBlade: AlbedoDebug reads this),
//                 then in the Forward pass x _GrassColorTex (world xz / _ColorTile, 2x detail convention) x
//                 _GrassVeinTex across the width (normalised by its mean)
//   specular      GGX x Schlick Fresnel (F0 0.045) on the spec normal (the shading normal leaned toward the clump/terrain
//                 up by _SpecNormalUp, so upright blades catch the sun), smoothness = _GrassGlossTex across the width
//                 x lerp(0.75, 1.1, t) toward the tip (cap 0.9), x _Specular (1) x sun shadow x (1 - 0.3 far), widened
//                 by the specular AA; far, the roughness goes to 0.5 (a broad sheen, not a mirror stripe); capped at 16
//                 in float before any half maths; the far sheen is kept (GoT reduces far gloss, it does not remove it)
//   translucency  saturate(dot(V, -L))^4 x _Translucency x (0.3 + 0.7 t) x (1 - AO), tinted (1, 0.95, 0.55)
//   AO            constant root darkening (_RootDarken) x baked AO; its root/tip gradient fades with the far flatten
//   far blend     the shading normal goes from the rounded blade normal to the terrain up (the clump normal) over
//                 the far thinning (_FadeParams), in Forward and DepthNormals alike; the back face mirrors the
//                 rounded normal (GrassShadingNormal)
//
// Anti-aliasing (2026-12-17, the per-pixel sparkle on camera motion; AntiAliasing.hlsl):
//   pixel floor   a blade is never narrower than _PixelFloor.y pixels: it widens, and GrassScatter.compute's
//                 CSCull keeps 1 / widen of the blades, so the covered area stays the same (fewer, wider blades)
//   far flatten   with the distance fade the colour goes to the blade's mean (no root/tip or per-blade tint
//                 contrast) and the tip translucency fades out (_FarFlatten); the sheen only drops 30 %
//   specular AA   the sheen's exponent widens with the normal's change across the pixel
//   motion        a MotionVectors pass rebuilds the blade at last frame's time (wind), so TAA does not ghost
Shader "MarchingCubes/Grass"
{
    Properties
    {
        _Wrap ("Wrap lighting", Range(0, 1)) = 0.45
        _AmbientFloor ("Ambient floor", Range(0, 1)) = 0.12
        _Translucency ("Translucency (back-lit)", Range(0, 2)) = 0.6
        _Specular ("Specular (above 1 = stylised extra shine)", Range(0, 3)) = 1.3
        _SpecNormalUp ("Spec normal toward the clump/terrain normal", Range(0, 1)) = 0.45
        _RootDarken ("Root darkening", Range(0, 1)) = 0.55
        _FarFlatten ("Flatten colour and shine with the distance fade", Range(0, 1)) = 0.8
        _TipYellow ("Tip yellow", Range(0, 1)) = 0.35
        _GrassColorTex ("Colour map (sRGB, grey 0.5 = x1)", 2D) = "grey" {}
        _ColorTile ("Colour map tile (m)", Float) = 25
        _GrassVeinTex ("Vein strip (across the width, linear)", 2D) = "white" {}
        _GrassGlossTex ("Gloss strip (across the width, linear)", 2D) = "grey" {}
    }

    SubShader
    {
        // AlwaysRenderMotionVectors: the blades move in the wind while the draw itself never moves
        Tags { "RenderType" = "Opaque" "Queue" = "Geometry" "RenderPipeline" = "UniversalPipeline" "AlwaysRenderMotionVectors" = "true" }
        Cull Off

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        #include "Compute/GrassCommon.hlsl"
        #include "Compute/GrassBlade.hlsl"
        #include "Compute/WindCommon.hlsl"
        #include "SrgbColor.hlsl"
        #include "AntiAliasing.hlsl"

        CBUFFER_START(UnityPerMaterial)
        half _Wrap;
        half _AmbientFloor;
        half _Translucency;
        half _Specular;
        half _SpecNormalUp;
        half _RootDarken;
        half _FarFlatten;
        half _TipYellow;
        float _ColorTile;
        float4 _GrassColorTex_ST;
        float4 _GrassVeinTex_ST;
        float4 _GrassGlossTex_ST;
        CBUFFER_END

        // GrassBladeAlbedo, the colour map and the far colour, shared with GrassLabGround.shader
        #include "Compute/GrassFarColor.hlsl"
        #include "Snow/SnowGrass.hlsl"

        // Per-draw / per-frame, from GrassSystem's property blocks.
        StructuredBuffer<Blade> _Blades;
        StructuredBuffer<uint> _BladeSnow;   // as _Blades: what snow does to each (CSCull, while there is snow)
        StructuredBuffer<uint> _VisibleBlades;
        uint _LodOffset;
        uint _Segments;
        float4 _BladeSize;    // y mean width (decodes the record's width byte); x height, z/w variations are baked into the record
        float4 _FadeParams;   // x far thinning start, y fade end (no blades beyond)
        float4 _GrassLod;     // x high-LOD distance, y morph range, z 1 = high draw (morphs)
        float _TipBias;       // vertex rows toward the tip: t = 1 - (1 - row/segments)^_TipBias (GrassSettings.vertexTipBias)
        float4 _GrassEye;     // xyz: the eye CSCull measured distances from
        float4 _PlanetCenter; // w = 1 on a globe
        float4 _PixelFloor;   // x 2 tan(fov/2) / pixel height, y min blade pixels, z max widen, w blade width (0 = off)
        float4 _GrassShadow;  // x shadowDistance, y its fade band, z far fake strength (0 = no casters), w shadow-pass depth offset (m)
        // Layers (grass ground pass Task 2, the thatch; GrassSettings.layer*; GrassSystem.LayerUniforms), per draw so two
        // GrassSystems sharing this material never see each other's: x wind scale (push, bob, flutter; every pass, it
        // moves the position), y spec scale, z olive variation (per blade, the green tint toward GRASS_LAYER_OLIVE),
        // w twin height variation (a short blade's second blade x (1 - w x hash); every pass, it moves the position).
        // _GrassLayerTint: linear rgb green tint x the blade colours. _GrassLayerDry: linear rgb straw colour, a the
        // fraction of blades (hash) drawn dry. The main layer sends (1, 1, 0, 0), white and a = 0: exactly neutral
        // (x 1, never dry); a hand-made block that leaves _GrassLayerDry unset reads 0 = no dry blades.
        float4 _GrassLayer;
        float4 _GrassLayerTint;
        float4 _GrassLayerDry;
        #define GRASS_LAYER_OLIVE half3(1.0, 0.80, 0.36)   // linear multiplier: yellower, less blue, a little darker

        // Straws (straws/thatch/ground pass Task 4): the _GRASS_STRAW variant (Materials/GrassStraw.mat) draws each record
        // as a round stiff stem (GrassBlade.hlsl, GrassStrawShape); the grass variant never compiles any of it. Per draw
        // (GrassSystem.StrawUniforms), per kind = the record's type byte (GrassSettings.types):
        //   _GrassStraw      x rounded-normal angle at the strip's edges (rad; ~0.45 pi: a tube), y sway frequency
        //                    reduction (bob and flutter Hz x (1 - y)), z the wind's share on p2 (stiff: the bend sits in
        //                    the top third), w stem smoothness
        //   _GrassStrawNode  x node widen, y node darkening (per pixel rings), z root darkening, w the ShadowCaster's
        //                    narrowest strip (m)
        //   _GrassKindShape  x head length (fraction of the stem, 0 = no head), y head width (x stem), z head shape
        //                    (0 ear .. 1 cylinder), w the stem's top taper
        //   _GrassKindKink   x node kink (rad, max), y chance of a second node kink, z chance the stem is broken, w the
        //                    broken node's fold (rad)
        //   _GrassKindHead   x head smoothness, y head translucency (x the material's), zw -
        // The record's base colour is the stem's, its tip colour the head's (headless kinds: the bleached tip), both
        // chosen per cluster at scatter (GrassScatterClusters).
        // Pendant pieces (meadow pass Task 2): a straw strip of GRASS_STRAW_STEM_SEGS + n x GRASS_STRAW_PIECE_SEGS segments
        // draws the stem on its first 12 segments (the same rows as a 12-segment straw; the top row zero-width) and then n
        // pieces of 5 rows each, every piece starting and ending in a zero-width row, so the joins are zero-area (as the
        // flower head's lobes). A piece hangs from the stem's top: a pedicel out from the stem, then a body (a spikelet, a
        // plume branch or an awn) that droops under gravity, swings with the wind and flutters (GrassStrawPiecePoint).
        // Kinds without pieces (and unused pieces) put their rows on one point (the root): zero area, a cheap early out.
        //   _GrassStraw2        x sway coherence (0 = every stem its own bob/flutter phase; a stand: one frequency and a slow
        //                       world-space phase wave), y that wave's spatial frequency (cycles/m), z piece flutter Hz, w 0
        //   _GrassKindPendant   per kind: x pieces (0 = none), y t where they start along the stem, z splay from the stem
        //                       (rad), w droop (0 along the splay .. 1 straight down)
        //   _GrassKindPendant2  per kind: x pedicel length (m), y body length (m), z body width (m), w azimuth spread
        //                       (1 all around the stem .. 0 one-sided, toward the stem's tilt / nod)
        //   _GrassKindPendant3  per kind: x wind swing (x the stem's push), y flutter amplitude, z body curve, w 0
        #if defined(_GRASS_STRAW)
        float4 _GrassStraw;
        float4 _GrassStrawNode;
        float4 _GrassStraw2;
        float4 _GrassKindShape[GRASS_MAX_TYPES];
        float4 _GrassKindKink[GRASS_MAX_TYPES];
        float4 _GrassKindHead[GRASS_MAX_TYPES];
        float4 _GrassKindPendant[GRASS_MAX_TYPES];
        float4 _GrassKindPendant2[GRASS_MAX_TYPES];
        float4 _GrassKindPendant3[GRASS_MAX_TYPES];
        // Which way the strips face: w 0 the camera, 1 the direction xyz, 2 toward the position xyz. The ShadowCaster
        // turns them to the light, so a stem casts its full width.
        static float4 g_GrassFaceDir = float4(0.0, 0.0, 0.0, 0.0);
        // Half the narrowest strip the ShadowCaster draws (m; 0 elsewhere): a 5 mm stem is below a shadow texel at 25 m,
        // so its caster is widened to about one texel (GrassSettings.strawShadowMinWidth, _GrassStrawNode.w).
        static float g_GrassMinHalfWidth = 0.0;
        // Meadow LOD (Task 6 fix round 1): the head profile (0..1, GrassStrawHeadProfile's space) this row draws, < 0 =
        // GrassStrawWidth's own (BuildBladeCore sets it on head rows of a meadow LOD draw)
        static float g_GrassStrawHeadP = -1.0;

        // The tube normal at the pixel (Forward and DepthNormals), from the strip's facing N and across direction B (both
        // unit, the same on both edges, so they interpolate cleanly) and u (0 .. 1 across the strip): a true circle
        // profile n = N sqrt(1 - s^2) + B s, s = (2u - 1) sin(_GrassStraw.x). Per vertex (+-a at the edges, interpolated)
        // the profile was atan(5.8 s): sideways over most of the width, a creased ribbon with a hairline highlight.
        void GrassStrawTubeParts(float3 N, float3 B, float u, out float3 faceN, out float3 acrossN)
        {
            float sx = (2.0 * u - 1.0) * sin(_GrassStraw.x);
            faceN = N * sqrt(saturate(1.0 - sx * sx));
            acrossN = B * sx;
        }

        // 0..1 per pixel: how close t is to a node (nodes: t of node A / B), so a node reads as a ring.
        float GrassStrawNodeRing(float t, float2 nodes)
        {
            return saturate(1.0 - abs(t - nodes.x) / GRASS_STRAW_NODE_BAND) + saturate(1.0 - abs(t - nodes.y) / GRASS_STRAW_NODE_BAND);
        }
        #endif

        // Flowers (straws/thatch/ground pass Task 6): the _GRASS_FLOWER variant (Materials/GrassFlower.mat) draws each record
        // as a thin stem with a procedural head built from the same strip: GRASS_FLOWER_STEM_SEGS stem segments, then
        // GRASS_FLOWER_LOBES lobes of 5 rows each (a petal, a disc, a pedicel or a leaf), every lobe starting and ending in a
        // zero-width row, so the connecting segments between lobes are zero-area (GrassFlowerRowOf, GrassFlowerHeadPt).
        // Per draw (GrassSystem.FlowerUniforms), per kind = the record's type byte (GrassSettings.types):
        //   _GrassFlower       xyz unit direction toward the sun (the main light), w how far heads turn toward it (0..1)
        //   _GrassFlower2      x far heads turn this far toward the camera (colour dots; 0 near .. x past 16 m), y head bob
        //                      (rad) in calm air, z bob added at full wind (rad), w bob Hz
        //   _GrassFlower3      x the wind's share on the stem's p2, y stem smoothness, z sway slowdown, w the ShadowCaster's
        //                      narrowest stem (m)
        //   _GrassFlowerKind   x head type (0 daisy, 1 cup, 2 clustered heads, 3 ball; meadow pass Task 3: 4 dandelion, 5 poppy,
        //                      6 cornflower, 7 yarrow), y head radius (m), z petals (daisy, cup) / heads (clustered) / florets
        //                      (cornflower), w cup angle (rad; daisy, dandelion: the petals' slight rise; cornflower: the flare)
        //   _GrassFlowerKind2  x petal smoothness, y petal translucency (x the material's), z random head tilt (sin), w accent
        //                      chance (daisy: pink-tipped petals; dandelion: a seed clock instead; poppy: a nodding bud instead)
        //   _GrassFlowerKind3  x petal half width (x head radius; yarrow: a floret cluster's radius), y centre radius (x head
        //                      radius), z ball bulge (radial
        //                      normals lean this much toward the viewer: a card ball shades like a sphere), w 0
        //   _GrassFlowerCentre sRGB rgb centre colour (disc, cup centre, the clover's pale floret bases), a 0
        //   _GrassFlowerAccent sRGB rgb accent colour (petal tips), a 0
        //   _GrassWeedKind     weeds (meadow pass Task 4, head types 8 plantain, 9 dandelion rosette, 10 fern, 11 sorrel; their
        //                      _GrassFlowerKind.y is the leaf length, .z the leaves, .w their rise, _GrassFlowerKind3.x a leaf's half
        //                      width x its length, .y the spike / panicle's share of the stalk or the fern's bare stipe): x spike
        //                      radius / seed branch half width (m), y leaf sag, z ribs, w second stalk / frond chance.
        //                      12 white clover (bramble + clover plan Task 2): .y the leaf length (petiole + leaflet), .z
        //                      trefoils, .w the petioles' rise, _GrassFlowerKind3.x a leaflet's half width x its length, .y
        //                      the leaflet's share of the leaf, .z the head's ball bulge, _GrassFlowerKind2.w the flowering
        //                      share; _GrassWeedKind.x the head radius (m)
        // The record's base colour is the stem's, its tip colour the petals' (both chosen at scatter, GrassScatterPatches).
        #if defined(_GRASS_FLOWER)
        float4 _GrassFlower;
        float4 _GrassFlower2;
        float4 _GrassFlower3;
        float4 _GrassFlowerKind[GRASS_MAX_TYPES];
        float4 _GrassFlowerKind2[GRASS_MAX_TYPES];
        float4 _GrassFlowerKind3[GRASS_MAX_TYPES];
        float4 _GrassFlowerCentre[GRASS_MAX_TYPES];
        float4 _GrassFlowerAccent[GRASS_MAX_TYPES];
        float4 _GrassWeedKind[GRASS_MAX_TYPES];   // meadow pass Task 4, weed heads: GrassWeedPoint
        float4 _GrassWeed;                         // weeds: x the layer's upBlend (ground normal), y rosette leaf widen cap
        static float g_GrassHeadWiden = 1.0;       // sqrt(widen) of the blade being built (BuildBladeCore; weed leaf cap)
        // Meadow LOD (meadow pass Task 6; GrassSystem.FlowerLodUniforms): per kind x / y the low / far strip's lobe map (5
        // bits per strip lobe: bits 0-3 the head lobe it draws, 15 none; bit 4 its flat parts widen), z / w those levels'
        // widen; Alt: the same for the accent geometry (seed clocks, poppy buds). GrassFlowerLodLobe sets, per vertex:
        // g_GrassLobeW the width factor of flat parts (petals, leaves, flat discs, ribbons), g_GrassLobeK that of radial
        // discs and pedicels (1 at full detail; toward 0 for a lobe the next level drops).
        float4 _GrassFlowerLod[GRASS_MAX_TYPES];
        float4 _GrassFlowerLodAlt[GRASS_MAX_TYPES];
        static float g_GrassLobeW = 1.0;
        static float g_GrassLobeK = 1.0;
        // a fern pinna pair's width on the rachis (row 2) x its length: 0.55 in a 5-row lobe; a collapsed 3-row lobe (rows
        // 0, 2, 4: a kite) GRASS_LOD_PINNA_MID, so the kite keeps the pair's area (fix round 1: no slivers far off)
        static float g_GrassPinnaMid = 0.55;
        // bramble + clover plan Task 2: 0 in a 5-row lobe, 1 in a collapsed 3-row one (morphing between): a white clover
        // leaflet's row 0 slides from the root (the petiole) to the petiole's top, so its kite is the leaflet alone
        static float g_GrassLobeKite = 0.0;
        // as the straw variant: the ShadowCaster turns the stems (and pedicels) to the light and widens them
        static float4 g_GrassFaceDir = float4(0.0, 0.0, 0.0, 0.0);
        static float g_GrassMinHalfWidth = 0.0;
        #endif

        struct BladeVertex
        {
            float3 posWS;
            float3 normalWS;   // the front face's rounded normal (shadow bias); shading uses the parts below
            float3 faceN;      // rounded normal, face part (GrassRoundedNormalParts)
            float3 acrossN;    // rounded normal, across part
            float3 up;         // the blade's up (terrain normal): the far blend's clump normal
            float3 restFacing; // the blade's face normal at rest (per blade): the ShadowCaster's normal flip
            half side;         // -1 .. 1 across the blade (0 at the tip)
            half3 albedo;      // without the texture terms (AlbedoDebug)
            half t;        // 0 root .. 1 tip
            half ao;
            half3 meanAlbedo;  // the blade's colour without root/tip and tint contrast (far flatten)
            half far;          // the far thinning, 0 near .. 1 at the fade end
            float3 still;      // xz root, y m along the blade: its glitter in snow sways with it
            half snow;         // 0; frozen stiff: up to 1; trodden into the snow: down to -1
        #if defined(_GRASS_STRAW)
            float4 strawLook;  // x smoothness, y translucency multiplier (stem .. head), zw t of node A / B
        #endif
        #if defined(_GRASS_FLOWER)
            float4 flowerLook; // x smoothness, y translucency multiplier, z 1 = two-sided flat part, w 1 = head (no colour map)
        #endif
        };

        // The shading normal (Forward lighting and DepthNormals): the rounded normal of the face the camera sees,
        // mirrored on the back face (the blade bulges toward the viewer on both sides), blended to the terrain up by
        // far (0 near .. 1 at the fade end): GoT's clump normal, which also keeps far shading from sparkling.
        float3 GrassShadingNormal(float3 faceN, float3 acrossN, float3 up, float far, bool isFront)
        {
            float3 n = normalize((isFront ? faceN : -faceN) + acrossN);
            return normalize(lerp(n, up, saturate(far)));
        }

        // The per-blade inputs of the sway (bob + flutter), the same for every vertex of a blade (look pass 1 Task 4).
        struct GrassSway
        {
            float time;      // _WindSwayTime.x (wind clock mod 256 s), or .y for the motion-vector pass' previous position
            float hashBob;   // 0..1, the bob's phase and frequency spread
            float hashFlut;  // 0..1, the flutter's (an independent hash)
            float wind01;    // saturate(U / leanU0), U the local wind speed (m/s)
            float gust;      // the wind texture's gust channel (b), 0..1
        };

        // One point of the blade at t (0 root .. 1 tip) and side (-1 .. 1 across; 0 at the tip): the Bezier centre line
        // (wind + per-vertex bob and flutter), widened along the frame's binormal (twisted by the flutter) plus the
        // glancing extra. halfWidth is half the blade's width with the far widen applied. Every LOD and the morph's
        // low-shape points come through here, so the same t gives the same point in every draw and pass.
        void GrassBladePoint(GrassBladeParams bp, float3 wind, GrassSway sw, float halfWidth,
                             float t, float side, out float3 outPos, out float3 outFaceN, out float3 outAcrossN)
        {
            precise float bob = GrassBob(sw.time, sw.hashBob, t, sw.wind01, _WindGrassBob) * _GrassLayer.x;
            precise float flutter = GrassFlutter(sw.time, sw.hashFlut, sw.gust, _WindGrassBob.w, _WindGrassFlutter.x, _WindGrassFlutter.y) * _GrassLayer.x;
            precise float3 sway = bp.facingDir * bob + bp.sideDir * flutter;

            // precise on the values the position reads as well as posWS: some (B, faceN) also feed the normal, which
            // only some passes output. FXC already marks them through posWS today; this keeps it explicit.
            precise float3 p0, p1, p2, p3;
            GrassControlPoints(bp, wind, sway, p0, p1, p2, p3);
            precise float3 curvePos, tangent;
            GrassBezier(p0, p1, p2, p3, t, curvePos, tangent);
            precise float3 twistedSide = GrassFlutterTwist(bp.sideDir, bp.facingDir, flutter, _WindGrassFlutter.z, t);
            precise float3 T, B, faceN;
            GrassBladeFrame(tangent, twistedSide, bp.up, T, B, faceN);

            // precise (depth priming): every pass must rebuild the blade bit for bit, or the Forward pass' ZTest Equal
            // against the DepthNormals prepass speckles. Without it FXC reassociates the curve maths (which feeds
            // the frame -> the widen -> the position) differently per pass (Tools~/ShaderParity).
            precise float3 posWS = curvePos;
            precise float3 V = normalize(_WorldSpaceCameraPos - posWS);
            float taper = 1.0 - t * (0.4 + 0.6 * t);   // slender: 0.86 at a quarter, 0.65 halfway, 0 at the tip
            // side multiplies last: as (side x 0.5) FXC folds the constant into side's select in passes that use side for
            // nothing else (DepthOnly), and the parity check reads that as a different position.
            precise float halfW = side * (halfWidth * taper);
            // Glancing fix: edge-on blades get the extra width across the blade as the camera sees it (view space),
            // so a blade seen side-on keeps a sliver instead of collapsing to a line.
            precise float glance = GrassGlancingWiden(V, faceN);
            posWS += B * halfW + GrassGlancingDir(V, T, B, faceN) * (halfW * (glance - 1.0));
            outPos = posWS;
            GrassRoundedNormalParts(faceN, B, side, outFaceN, outAcrossN);
        }

        // Across the blade at facing angle ang (GrassCommon.hlsl's tangent frame, the one CSScatter measured in).
        float3 GrassSideDir(float3 up, float ang)
        {
            return GrassTangentDir(up, ang);
        }

        #if defined(_GRASS_STRAW) || defined(_GRASS_FLOWER)
        // Meadow LOD (meadow pass Task 6, GrassSettings.meadowLod; GrassSystem.StripLodUniform*, per draw): three detail
        // levels per straw / flower layer, each its own strip and indirect draw (CSCull bins 0 full, 1 low, 2 far).
        //   _GrassStripLod   x stem segments, y pieces (straw pendants) / lobes (flower and weed heads), z rows per piece (5
        //                    the full shape, 3 collapsed to the full piece's rows 0, 2, 4), w level (0 full: the strip is read
        //                    from _Segments exactly as before; 1 low; 2 far)
        //   _GrassStripLod2  x the full strip's pendant room (the low / far pieces map onto its pieces), y the next level's
        //                    pieces / lobes, z its rows per piece, w its switch distance (m; 0 = no next level, no morph: the
        //                    far draw, the shadow bin, a layer without meadowLod)
        //   _GrassLod.w      the switch dither (m): every plant's switch distances move by w x (its own hash - 0.5)
        //                    (GRASS_LOD_DITHER_SALT, as CSCull; centred, fix round 1), so no switch forms a ring
        // Over the morphRange (_GrassLod.y) before its own switch a plant morphs into the next level's shape: dropped pieces /
        // lobes narrow to zero width, kept ones widen to the next level's cover, a 5-row straw piece's rows 1 and 3 slide
        // onto the 3-row piece's straight edges; at the switch the strip IS the next one (zero-area joins throughout).
        //   _GrassStripLod3  x the next level's stem segments (its head rows: GrassStrawHeadSegsOf), yzw 0
        float4 _GrassStripLod;
        float4 _GrassStripLod2;
        float4 _GrassStripLod3;

        // 0 .. 1 toward the next level, from this plant's own (dithered) switch distance; the same distance and hash as
        // CSCull's bin, so the morph is complete where the plant changes bins.
        float GrassMeadowMorph(Blade b, float eyeDist)
        {
            if (_GrassStripLod2.w <= 0.0) return 0.0;
            float sw = _GrassStripLod2.w - _GrassLod.w * (GrassHash01(GrassBladeHash(b) ^ GRASS_LOD_DITHER_SALT) - 0.5);   // centred (fix round 1)
            return GrassLodMorph(eyeDist, sw, _GrassLod.y);
        }

        #if defined(_GRASS_STRAW)
        // Meadow LOD (fix round 1): the seed head profile an H-row head draws at s (0 the head's base .. 1 its tip),
        // piecewise linear through its rows (= the drawn strip); a 2-row head's middle row is raised so its profile area,
        // and so the ear's coverage and gold, is the 4-row head's. = GrassBladeCpu.StrawHeadNodeP.
        float GrassStrawHeadNodeP(float s, uint H, float shape)
        {
            float p0 = GrassStrawHeadProfile(0.0, shape), p1 = GrassStrawHeadProfile(1.0, shape);
            float pq = GrassStrawHeadProfile(0.25, shape), ph = GrassStrawHeadProfile(0.5, shape), p3q = GrassStrawHeadProfile(0.75, shape);
            if (H >= 4u)
            {
                float x = saturate(s) * 4.0;
                float a = x < 1.0 ? p0 : (x < 2.0 ? pq : (x < 3.0 ? ph : p3q));
                float c = x < 1.0 ? pq : (x < 2.0 ? ph : (x < 3.0 ? p3q : p1));
                return lerp(a, c, x - min(floor(x), 3.0));
            }
            if (H == 2u)
            {
                float a4 = 0.25 * (0.5 * p0 + pq + ph + p3q + 0.5 * p1);
                float mid = 2.0 * a4 - 0.5 * (p0 + p1);
                return s < 0.5 ? lerp(p0, mid, s * 2.0) : lerp(mid, p1, s * 2.0 - 1.0);
            }
            return lerp(p0, p1, saturate(s));
        }
        #endif

        float3 GrassStrawFacingV(float3 posWS)
        {
            if (g_GrassFaceDir.w > 1.5) return normalize(g_GrassFaceDir.xyz - posWS);
            if (g_GrassFaceDir.w > 0.5) return g_GrassFaceDir.xyz;
            return normalize(_WorldSpaceCameraPos - posWS);
        }
        #endif

        #if defined(_GRASS_STRAW)
        // The record's straw shape: its kind's head and taper, node heights / turns from its hash; a broken stem (the
        // kind's chance) folds over at node A, outward along its tilt direction.
        GrassStrawShape GrassStrawShapeOf(Blade b, float3 up, float3 tiltDir)
        {
            uint kind = min(GrassBladeType(b), (uint)GRASS_MAX_TYPES - 1u);
            float4 ks = _GrassKindShape[kind];
            float4 kk = _GrassKindKink[kind];
            uint h = GrassBladeHash(b);
            GrassStrawShape s;
            s.top = ks.x > 0.0 ? 1.0 - min(ks.x, 0.5) : 1.0;
            s.headWidth = max(ks.y, 0.0);
            s.headShape = saturate(ks.z);
            s.tipTaper = saturate(ks.w);
            s.nodeWiden = _GrassStrawNode.x;
            bool broken = GrassHash01(h ^ 0x4F1BBCDCu) < kk.z;
            s.nodeA = s.top * (broken ? lerp(0.38, 0.6, GrassHash01(h ^ 0x1B873593u)) : lerp(0.22, 0.42, GrassHash01(h ^ 0x1B873593u)));
            s.nodeB = s.top * lerp(0.52, 0.76, GrassHash01(h ^ 0x85EBCA77u));
            float az = GrassHash01(h ^ 0xC2B2AE3Du) * GRASS_TWO_PI;
            float3 dA = broken ? tiltDir : GrassTangentDir(up, az);
            float3 dB = GrassTangentDir(up, az + 3.14159265 + (GrassHash01(h ^ 0x27D4EB2Fu) - 0.5) * 1.2);   // zigzag
            s.angA = broken ? kk.w * lerp(0.85, 1.15, GrassHash01(h ^ 0x165667B1u)) : kk.x * lerp(0.4, 1.0, GrassHash01(h ^ 0x165667B1u));
            s.angB = (!broken && GrassHash01(h ^ 0xD3A2646Cu) < kk.y) ? kk.x * lerp(0.4, 1.0, GrassHash01(h ^ 0xFD7046C5u)) : 0.0;
            s.axisA = normalize(cross(up, dA));
            s.axisB = normalize(cross(up, dB));
            return s;
        }

        // = GrassBladePoint for a straw: the sway at the layer's lower frequencies, the stiff control points, the nodes,
        // a strip facing the camera (or the light, g_GrassFaceDir) widened by GrassStrawWidth (at least
        // g_GrassMinHalfWidth). outFaceN / outAcrossN: the strip's unit N and B; the fragment rebuilds the tube normal
        // from them (GrassStrawTubeParts).
        // +-_GrassStraw.x across it. outN: the strip's unit facing (the shadow bias normal).
        // The straw's bob (x) and flutter (y) at t, blade heights, at the layer's lower frequencies. _GrassStraw2.x 0 (the
        // straw layer): GrassBob / GrassFlutter with each stem's own hashes, as before. Above 0 (a stand): every stem shares
        // one frequency (no drift between neighbours) and a phase that drifts slowly over the ground (a wave of
        // _GrassStraw2.y cycles/m) plus (1 - c) x its own; frac(c x wave) only ever jumps by whole cycles.
        float2 GrassStrawBobFlutter(GrassBladeParams bp, GrassSway sw, float t)
        {
            float fm = 1.0 - _GrassStraw.y;
            float2 r;
            [branch] if (_GrassStraw2.x > 0.0)
            {
                float c = saturate(_GrassStraw2.x);
                float wave = dot(bp.root.xz, float2(0.83, 0.56)) * _GrassStraw2.y;
                // one frequency for every stem (any spread drifts neighbours apart within seconds): GrassSwayHz of the same
                // value snaps them all to the same whole number of cycles per 256 s; only the phase keeps a per-stem part
                float hb = 0.5, hf = 0.5;
                float pb = sw.hashBob * (1.0 - c) + frac(c * wave);
                float pf = sw.hashFlut * (1.0 - c) + frac(c * wave + 0.37);
                float hzB = GrassSwayHz(_WindGrassBob.x * fm * (1.0 + GRASS_BOB_HZ_VAR * (2.0 * hb - 1.0)));
                float hzF = GrassSwayHz(_WindGrassBob.w * fm * (1.0 + GRASS_FLUTTER_HZ_VAR * (2.0 * hf - 1.0)));
                r.x = sin(GRASS_TWO_PI * frac(hzB * sw.time) + pb * GRASS_TWO_PI - t * GRASS_BOB_LAG) * (_WindGrassBob.y + _WindGrassBob.z * sw.wind01);
                r.y = sin(GRASS_TWO_PI * frac(hzF * sw.time) + pf * GRASS_TWO_PI) * (_WindGrassFlutter.x + _WindGrassFlutter.y * saturate(sw.gust));
            }
            else
            {
                r.x = GrassBob(sw.time, sw.hashBob, t, sw.wind01, float4(_WindGrassBob.x * fm, _WindGrassBob.yzw));
                r.y = GrassFlutter(sw.time, sw.hashFlut, sw.gust, _WindGrassBob.w * fm, _WindGrassFlutter.x, _WindGrassFlutter.y);
            }
            return r * _GrassLayer.x;
        }

        void GrassStrawPoint(GrassBladeParams bp, GrassStrawShape ss, float3 wind, GrassSway sw, float halfWidth,
                             float t, float side, out float3 outPos, out float3 outFaceN, out float3 outAcrossN, out float3 outN)
        {
            precise float2 bf = GrassStrawBobFlutter(bp, sw, t);
            precise float bob = bf.x;
            precise float flutter = bf.y;
            precise float3 sway = bp.facingDir * bob + bp.sideDir * flutter;

            precise float3 p0, p1, p2, p3;
            GrassStrawControlPoints(bp, wind, sway, _GrassStraw.z, p0, p1, p2, p3);
            precise float3 curvePos, tangent;
            GrassBezier(p0, p1, p2, p3, t, curvePos, tangent);
            // the upper node first, then the lower (its turn carries the upper part along)
            [branch] if (ss.angB != 0.0)
            {
                precise float3 pv, tv;
                GrassBezier(p0, p1, p2, p3, ss.nodeB, pv, tv);
                GrassStrawNode(pv, ss.axisB, ss.angB, ss.nodeB, t, curvePos, tangent);
            }
            [branch] if (ss.angA != 0.0)
            {
                precise float3 pv, tv;
                GrassBezier(p0, p1, p2, p3, ss.nodeA, pv, tv);
                GrassStrawNode(pv, ss.axisA, ss.angA, ss.nodeA, t, curvePos, tangent);
            }

            precise float3 V = GrassStrawFacingV(curvePos);
            precise float3 T, B, N;
            GrassStrawFrame(tangent, V, bp.sideDir, bp.up, T, B, N);
            float wS = g_GrassStrawHeadP >= 0.0 ? lerp(1.0 - ss.tipTaper, ss.headWidth, g_GrassStrawHeadP) : GrassStrawWidth(t, ss);
            precise float halfW = side * max(halfWidth * wS, g_GrassMinHalfWidth);
            precise float3 posWS = curvePos + B * halfW;
            outPos = posWS;
            outFaceN = N;
            outAcrossN = B;
            outN = N;
        }

        // ---- pendant pieces (meadow pass Task 2; the header above _GrassStraw2)
        #define GRASS_STRAW_STEM_SEGS 12u     // a pendant strip's stem segments (the straw layer's old strip; row 12 = its top)
        #define GRASS_STRAW_PIECE_SEGS 5u     // per piece: the zero-area join from the previous row + 4 inside its 5 rows
        #define GRASS_STRAW_PIECES_MAX 10u    // 12 + 10 x 5 = 62 segments (GrassSystem.MaxHighSegments 65)
        #define GRASS_STRAW_PIECE_TOP 0.985   // the last attachment's t (pieces sit along [start, this])
        #define GRASS_STRAW_PIECE_MIN_PX 0.35 // a piece's body is never narrower than this many pixels (awns, pedicels)

        // Piece rows: k 0 the attachment on the stem (zero width), 1 the pedicel's end (the body's base), 2..4 the body
        // (s along it), 4 zero width. Half widths x the body's.
        static const float kGrassStrawPieceS[5] = { 0.0, 0.0, 0.35, 0.72, 1.0 };
        static const float kGrassStrawPieceW[5] = { 0.0, 0.2, 1.0, 0.72, 0.0 };

        struct GrassStrawRow
        {
            bool piece;      // a piece row (row > GRASS_STRAW_STEM_SEGS of a pendant strip)
            bool top;        // the stem's zero-width top row of a pendant strip
            uint idx;        // piece index
            uint k;          // row inside the piece (0..4)
            uint stemSegs;   // the stem's segments (GrassStrawRowT): 12 on a pendant strip, else the strip's own
            uint pieces;     // pieces the strip has room for
            uint rows;       // rows per piece in this strip (5; a meadow LOD strip's collapsed pieces: 3 = rows 0, 2, 4)
        };

        // A strip of fewer than 12 + 5 segments (the straw layer before Task 2, the 3-segment shadow caster) is all stem,
        // exactly as before.
        // A meadow LOD strip (_GrassStripLod.w > 0): _GrassStripLod.x stem segments, then .y pieces of .z rows (none: a plain
        // stem of the strip's segments); k is the full piece's row a collapsed piece's row stands for (0, 2, 4).
        GrassStrawRow GrassStrawRowOf(uint row, uint segs)
        {
            GrassStrawRow r;
            [branch] if (_GrassStripLod.w > 0.5)
            {
                uint lp = min((uint)(_GrassStripLod.y + 0.5), GRASS_STRAW_PIECES_MAX);
                bool hasP = lp > 0u;
                r.stemSegs = hasP ? max((uint)(_GrassStripLod.x + 0.5), 2u) : segs;
                r.pieces = lp;
                r.rows = _GrassStripLod.z > 4.0 ? GRASS_STRAW_PIECE_SEGS : 3u;
                r.piece = hasP && row > r.stemSegs;
                r.top = hasP && row == r.stemSegs;
                uint q = r.piece ? row - r.stemSegs - 1u : 0u;
                r.idx = q / r.rows;
                uint kk = q - r.idx * r.rows;
                r.k = r.rows == GRASS_STRAW_PIECE_SEGS ? kk : 2u * kk;
            }
            else
            {
                bool full = segs >= GRASS_STRAW_STEM_SEGS + GRASS_STRAW_PIECE_SEGS;
                r.stemSegs = full ? GRASS_STRAW_STEM_SEGS : segs;
                r.pieces = full ? min((segs - GRASS_STRAW_STEM_SEGS) / GRASS_STRAW_PIECE_SEGS, GRASS_STRAW_PIECES_MAX) : 0u;
                r.rows = GRASS_STRAW_PIECE_SEGS;
                r.piece = full && row > GRASS_STRAW_STEM_SEGS;
                r.top = full && row == GRASS_STRAW_STEM_SEGS;
                uint q = r.piece ? row - GRASS_STRAW_STEM_SEGS - 1u : 0u;
                r.idx = q / GRASS_STRAW_PIECE_SEGS;
                r.k = q - r.idx * GRASS_STRAW_PIECE_SEGS;
            }
            return r;
        }

        // Meadow LOD: the full strip's piece index that piece slot j of a strip drawing nUse of the kind's nf pieces stands
        // for (an evenly spaced subset: 0, nf / nUse, ...; the far subset lies inside the low one when the counts divide),
        // and whether full piece idx is among a strip's nNext.
        uint GrassStrawLodPiece(uint j, uint nUse, uint nf) { return nUse >= nf ? j : (j * nf) / max(nUse, 1u); }
        bool GrassStrawLodKept(uint idx, uint nNext, uint nf)
        {
            if (nNext >= nf) return true;
            if (nNext == 0u) return false;
            uint jn = (idx * nNext + nf - 1u) / nf;   // the smallest slot that can map onto idx
            return jn < nNext && (jn * nf) / nNext == idx;
        }

        // An unused piece row (a kind without pieces, or past its count): every such vertex of the record sits on its
        // root, so the joins to it and its own triangles have zero area; nothing else is computed.
        BladeVertex GrassStrawUnusedVertex(Blade b)
        {
            BladeVertex o = (BladeVertex)0;
            o.posWS = b.pos;
            o.normalWS = float3(0.0, 1.0, 0.0);
            o.faceN = float3(0.0, 1.0, 0.0);
            o.up = float3(0.0, 1.0, 0.0);
            o.restFacing = float3(0.0, 1.0, 0.0);
            o.t = 1.0h;
            o.ao = 1.0h;
            return o;
        }

        // Row k of piece idx of a straw (kind's _GrassKindPendant*). The attachment is the stem's own centre line at the
        // piece's t (the same sway, control points and nodes as GrassStrawPoint), so a piece never leaves the stem, at any
        // fade (lenScale = the stem's far / edge shrink) or wind. From there a pedicel leaves at the splay angle (sagging
        // a little), and the body hangs from its end toward lerp(splay direction, down, droop), curved by the body curve,
        // pushed by the stem's wind and sway x the swing and fluttering across (its own snapped frequency). Gravity is
        // world up (the planet's radial up on a globe), not the blade's up. The strip faces the camera (the light in the
        // ShadowCaster) like the stem; outFaceN / outAcrossN: its unit N and B (the fragment's tube normal).
        void GrassStrawPiecePoint(GrassBladeParams bp, GrassStrawShape ss, uint kind, uint h, float3 wind, GrassSway sw,
                                  float lenScale, float widthScale, float eyeDist, uint idx, uint k, uint room, float side,
                                  float keepW, float rowMorph,
                                  out float3 outPos, out float3 outFaceN, out float3 outAcrossN, out float3 outN)
        {
            float4 kp = _GrassKindPendant[kind], kp2 = _GrassKindPendant2[kind], kp3 = _GrassKindPendant3[kind];
            uint ph = GrassHash(h ^ (idx * 0x9E3779B9u + 0x5851F42Du));
            float j0 = GrassHash01(ph), j1 = GrassHash01(ph ^ 0x68E31DA4u), j2 = GrassHash01(ph ^ 0xB5297A4Du), j3 = GrassHash01(ph ^ 0x1B56C4E9u);
            float n = max(min(kp.x, (float)room), 1.0);   // the pieces drawn: the kind's, at most the strip's room
            float ta = lerp(saturate(kp.y), GRASS_STRAW_PIECE_TOP, saturate(((float)idx + 0.5 + (j0 - 0.5) * 0.6) / n));

            // the attachment: the stem's centre at ta
            precise float2 bf = GrassStrawBobFlutter(bp, sw, ta);
            precise float3 sway = bp.facingDir * bf.x + bp.sideDir * bf.y;
            precise float3 p0, p1, p2, p3;
            GrassStrawControlPoints(bp, wind, sway, _GrassStraw.z, p0, p1, p2, p3);
            precise float3 A, tangent;
            GrassBezier(p0, p1, p2, p3, ta, A, tangent);
            [branch] if (ss.angB != 0.0)
            {
                precise float3 pv, tv;
                GrassBezier(p0, p1, p2, p3, ss.nodeB, pv, tv);
                GrassStrawNode(pv, ss.axisB, ss.angB, ss.nodeB, ta, A, tangent);
            }
            [branch] if (ss.angA != 0.0)
            {
                precise float3 pv, tv;
                GrassBezier(p0, p1, p2, p3, ss.nodeA, pv, tv);
                GrassStrawNode(pv, ss.axisA, ss.angA, ss.nodeA, ta, A, tangent);
            }

            // directions around the stem: azimuth 0 = the stem's tilt (its nod), so a one-sided plume hangs over the nod
            precise float3 T = normalize(tangent + bp.up * 1e-6);
            precise float3 D = bp.tiltDir - T * dot(bp.tiltDir, T);
            float dl = length(D);
            D = dl > 1e-4 ? D / dl : normalize(cross(T, abs(T.y) < 0.9 ? float3(0.0, 1.0, 0.0) : float3(1.0, 0.0, 0.0)));
            precise float3 E2 = cross(T, D);
            float phi = (frac((float)idx * 0.618034 + j1 * 0.2 + GrassHash01(h ^ 0x3E5F7A91u)) - 0.5) * GRASS_TWO_PI * saturate(kp2.w);
            precise float3 outDir = D * cos(phi) + E2 * sin(phi);
            precise float3 G = _PlanetCenter.w > 0.5 ? normalize(A - _PlanetCenter.xyz) : float3(0.0, 1.0, 0.0);
            float alpha = kp.z * lerp(0.8, 1.2, j2);
            precise float3 d0 = T * cos(alpha) + outDir * sin(alpha);
            float js = lerp(0.85, 1.15, j3);
            float Lp = kp2.x * lenScale * js, Ls = kp2.y * lenScale * js;
            float W = 0.5 * kp2.z * widthScale * js;

            // wind: the stem's push + sway x swing, and a flutter across the hanging direction
            float hz = GrassSwayHz(_GrassStraw2.z * lerp(0.8, 1.25, j1));
            precise float fl = sin(GRASS_TWO_PI * frac(hz * sw.time) + j0 * GRASS_TWO_PI) * kp3.y
                             * (0.3 + 0.7 * sw.wind01 + 0.5 * saturate(sw.gust)) * _GrassLayer.x;
            precise float3 hang = normalize(lerp(d0, -G, saturate(kp.w)) + outDir * 1e-3);
            precise float3 fDir = cross(G, hang);
            float fdl = length(fDir);
            fDir = fdl > 1e-4 ? fDir / fdl : E2;
            precise float3 swing = (wind + sway) * kp3.x + fDir * fl;
            // the pedicel loses its rise and sags by the droop (an oat's pedicels arch out, then down)
            precise float3 dP = normalize(d0 - G * (saturate(kp.w) * (max(dot(d0, G), 0.0) + 0.6)) + swing * 0.35 + G * 1e-5);
            precise float3 hdir = normalize(hang + swing + G * 1e-5);
            precise float3 E = A + dP * Lp;
            float sk = kGrassStrawPieceS[k];
            float c = kp3.z;
            precise float3 P = k == 0u ? A : E + (hdir * sk + (dP - hdir) * (sk * (1.0 - sk) * c)) * Ls;
            precise float3 dirk = k <= 1u ? dP : normalize(hdir + (dP - hdir) * ((1.0 - 2.0 * sk) * c) + G * 1e-5);
            // meadow LOD (Task 6): keepW = this level's widen (sqrt(full / kept) pieces), blended toward the next level's (0 for
            // a piece it drops); the pixel floor shrinks with it, so a dropped piece narrows all the way to zero area
            float wMin = 0.5 * GRASS_STRAW_PIECE_MIN_PX * _PixelFloor.x * eyeDist;
            precise float w = kGrassStrawPieceW[k] * W;
            w = w > 0.0 ? max(w * keepW, wMin * min(keepW, 1.0)) : 0.0;
            // a 5-row piece morphing into a 3-row one (rows 0, 2, 4): rows 1 and 3 slide onto its straight edges, the middle
            // of row 0 - 2 / row 2 - 4, at the width there and across row 2's direction
            [branch] if (rowMorph > 0.0 && (k == 1u || k == 3u))
            {
                float s2 = kGrassStrawPieceS[2];
                precise float3 P2 = E + (hdir * s2 + (dP - hdir) * (s2 * (1.0 - s2) * c)) * Ls;
                precise float3 PE = k == 1u ? A : E + hdir * Ls;   // row 0 (the attachment) or row 4 (s = 1: the body tip)
                precise float3 dir2 = normalize(hdir + (dP - hdir) * ((1.0 - 2.0 * s2) * c) + G * 1e-5);
                float w2 = max(kGrassStrawPieceW[2] * W * keepW, wMin * min(keepW, 1.0));
                P = lerp(P, 0.5 * (PE + P2), rowMorph);
                dirk = normalize(lerp(dirk, dir2, rowMorph) + G * 1e-5);
                w = lerp(w, 0.5 * w2, rowMorph);
            }

            precise float3 V = GrassStrawFacingV(P);
            precise float3 acr = cross(dirk, V);
            float al = length(acr);
            acr = al > 1e-5 ? acr / al : E2;
            outPos = P + acr * (w * side);
            outFaceN = normalize(cross(acr, dirk) + V * 1e-5);
            outAcrossN = acr;
            outN = outFaceN;
        }
        #endif

        #if defined(_GRASS_FLOWER)
        #define GRASS_FLOWER_STEM_SEGS 5u   // stem segments (rows 0..5; row 5, the top, has zero width under the head)
        #define GRASS_FLOWER_LOBES 12u      // head lobes
        #define GRASS_FLOWER_LOBE_SEGS 5u   // per lobe: the zero-area connector from the previous row + 4 inside its 5 rows
        #define GRASS_FLOWER_SEGS (GRASS_FLOWER_STEM_SEGS + GRASS_FLOWER_LOBES * GRASS_FLOWER_LOBE_SEGS)   // 65 = GrassSystem.FlowerSegments
        #define GRASS_FLOWER_STEM_TOP 0.97  // t of the last full-width stem row (the stem tapers to a point over the rest)
        #define GRASS_FLOWER_FACE_NEAR 4.0  // m: heads start turning toward the camera (_GrassFlower2.x) here ..
        #define GRASS_FLOWER_FACE_FAR 16.0  // .. and are fully turned from here

        // Which part of the flower a strip row is: the stem (t along it) or row k (0..4) of head lobe 'lobe'.
        struct GrassFlowerRow
        {
            bool head;
            bool top;    // the stem's zero-width top row
            uint lobe;   // the head lobe this row draws (a meadow LOD strip: its slot until GrassFlowerLodLobe maps it)
            uint k;
            float t;     // stem: 0 root .. 1 top; head rows: 1
            uint rows;   // rows per lobe of this strip (5; a meadow LOD strip's collapsed lobes: 3 = rows 0, 2, 4)
        };

        // A strip of fewer than GRASS_FLOWER_SEGS segments (a misconfigured layer) draws the stem only. A meadow LOD strip
        // (_GrassStripLod.w > 0, Task 6): _GrassStripLod.x stem segments, then .y lobes of .z rows.
        GrassFlowerRow GrassFlowerRowOf(uint row, uint segs)
        {
            GrassFlowerRow r;
            r.lobe = 0u;
            r.k = 0u;
            bool lod = _GrassStripLod.w > 0.5;
            uint S = lod ? max((uint)(_GrassStripLod.x + 0.5), 2u) : GRASS_FLOWER_STEM_SEGS;
            r.rows = (!lod || _GrassStripLod.z > 4.0) ? GRASS_FLOWER_LOBE_SEGS : 3u;
            bool full = lod ? _GrassStripLod.y > 0.5 : segs >= GRASS_FLOWER_SEGS;
            r.head = full && row > S;
            r.top = full && row == S;
            if (r.head)
            {
                uint q = row - S - 1u;
                r.lobe = q / r.rows;
                uint kk = q - r.lobe * r.rows;
                r.k = r.rows == GRASS_FLOWER_LOBE_SEGS ? kk : 2u * kk;
                r.t = 1.0;
            }
            else if (full)
            {
                // rows 0..S-1 up to GRASS_FLOWER_STEM_TOP, a little denser toward the top (the bend), then the top row
                float u = (float)row / (float)(S - 1u);
                r.t = r.top ? 1.0 : GRASS_FLOWER_STEM_TOP * (1.0 - pow(saturate(1.0 - u), 1.3));
            }
            else
                r.t = (float)row / (float)max(segs, 1u);
            return r;
        }

        // One vertex of a head lobe, in head space (x, y across the head, z its facing; units of the head radius).
        struct GrassFlowerPt
        {
            float3 pos;
            float3 n;        // unit shading normal (a flat part's front side)
            float3 across;   // unit, the side offset's direction (a slight roll of the normal across a petal)
            float centre;    // colour weights: the centre colour,
            float stem;      // the stem colour (pedicels, leaves),
            float accent;    // the accent colour; the rest is the petal colour
            float sided;     // 1: a flat two-sided part (its normal mirrors to the side the camera sees), 0: radial / facing
            float ribs;      // weed leaves (meadow pass Task 4): paler veins drawn per pixel (1 midrib, 3 / 5 / 7 parallel), 0 none
            float shade;     // weed leaves: the colour darkened by this (older outer leaves)
        };

        // Petal profile over its 5 rows: radius fraction (r0 .. 1) and half width (x the petal's), zero at both ends.
        static const float kGrassPetalR[5] = { 0.0, 0.3, 0.64, 0.89, 1.0 };
        static const float kGrassPetalW[5] = { 0.0, 0.78, 1.0, 0.78, 0.0 };
        // Disc rows (an octagon): along the axis and half width, x the radius.
        static const float kGrassDiscX[5] = { -1.0, -0.70710678, 0.0, 0.70710678, 1.0 };
        static const float kGrassDiscW[5] = { 0.0, 0.70710678, 1.0, 0.70710678, 0.0 };

        // A petal (or a leaf) along azimuth ang from radius r0 to 1 (x rScale), rising lift x r^2 (a cup) plus droop x r,
        // from height z0; pw its half width.
        void GrassFlowerPetal(float ang, float r0, float rScale, float z0, float lift, float droop, float pw, uint k, float side,
                              inout GrassFlowerPt p)
        {
            precise float ca = cos(ang), sa = sin(ang);
            precise float3 dA = float3(ca, sa, 0.0), dB = float3(-sa, ca, 0.0);
            precise float r = lerp(r0, 1.0, kGrassPetalR[k]);
            precise float rad = r - 0.35 * lift * r * r;            // a rising petal keeps about its length
            precise float z = z0 + lift * r * r + droop * r;
            p.pos = (dA * rad + float3(0.0, 0.0, z)) * rScale + dB * (kGrassPetalW[k] * (pw * g_GrassLobeW) * side * rScale);
            p.n = normalize(float3(0.0, 0.0, 1.0) * (1.0 - 0.7 * lift * r) - dA * (2.0 * lift * r + droop));
            p.across = dB;
            p.sided = 1.0;
        }

        // A disc of radius rho around c, spanned by the unit axis a and across direction bdir (5 rows: an octagon). Radial
        // (a ball's discs): the normal points out of the ball (ellipsoid, z stretched by zStretch). Flat: a dome-ish normal.
        void GrassFlowerDisc(float3 c, float3 a, float3 bdir, float rho, float zStretch, float dome, bool radial, float3 bulge,
                             uint k, float side, inout GrassFlowerPt p)
        {
            // from tables, not cos / sin of k pi/4 behind a select: FXC folded that select into the products differently per
            // pass (ShaderParity); the ends' width is exactly zero, so the connectors stay zero-area
            precise float x = kGrassDiscX[k];
            precise float w = kGrassDiscW[k];
            precise float3 q = (a * x + bdir * (w * side * (radial ? g_GrassLobeK : g_GrassLobeW))) * rho;   // meadow LOD widths
            q.z *= zStretch;
            // the dome falls off over both axes (a cap, not a ridge along the axis)
            p.pos = c + q + float3(0.0, 0.0, dome * rho * saturate(1.0 - x * x - w * w));
            float3 qn = q * float3(1.0, 1.0, 1.0 / (zStretch * zStretch)) + float3(0.0, 0.0, 1e-5);
            // radial: every row is on the card's rim, so its normals lie in the card's plane; bulge (the view direction in head
            // space x the kind's bulge, the light's in the ShadowCaster) leans them toward the viewer, as a sphere's are
            p.n = radial ? normalize(normalize(qn) + bulge + float3(0.0, 0.0, 1e-4)) : normalize(float3(0.0, 0.0, 1.0) - (a * x + bdir * (w * side)) * 0.5);
            p.across = bdir;
            p.sided = radial ? 0.0 : 1.0;
        }

        // A pedicel from a0 to a1 (head space), half width hw, facing the view direction vl (head space).
        void GrassFlowerPedicel(float3 a0, float3 a1, float hw, float3 vl, uint k, float side, inout GrassFlowerPt p)
        {
            float3 d = a1 - a0;
            precise float3 acr = cross(d, vl);
            precise float al = length(acr);
            acr = al > 1e-6 ? acr / al : float3(1.0, 0.0, 0.0);
            precise float w = hw * kGrassPetalW[k] * g_GrassLobeK;   // 0 at both ends (the connectors)
            p.pos = lerp(a0, a1, (float)k * 0.25) + acr * (w * side);
            float3 n = cross(acr, d);
            float nl = length(n);
            p.n = nl > 1e-6 ? n / nl : float3(0.0, 0.0, 1.0);
            p.across = acr;
            p.sided = 0.0;
            p.stem = 1.0;
        }

        float3 GrassFlowerDir(float ang) { precise float3 d = float3(cos(ang), sin(ang), 0.0); return d; }

        // Petal profiles of the meadow pass Task 3 kinds (radius fraction, half width over the 5 rows; zero width at both
        // ends, so the lobe joins stay zero-area): the dandelion's blunt strap, the poppy's broad rounded petal, the
        // cornflower's funnel floret (narrow tube, flared mouth, its tip row past the mouth: the tooth).
        static const float kGrassStrapR[5] = { 0.0, 0.3, 0.64, 0.92, 1.0 };
        static const float kGrassStrapW[5] = { 0.0, 0.85, 1.0, 0.9, 0.0 };
        static const float kGrassPoppyR[5] = { 0.0, 0.3, 0.68, 0.95, 1.0 };
        static const float kGrassPoppyW[5] = { 0.0, 0.62, 1.0, 0.82, 0.0 };
        static const float kGrassFunnelR[5] = { 0.0, 0.38, 0.64, 0.9, 1.15 };
        static const float kGrassFunnelW[5] = { 0.0, 0.28, 0.5, 1.0, 0.0 };
        static const float kGrassFunnelS[5] = { 0.0, 0.0, 0.0, 0.0, 1.0 };   // the tooth's shift (only the tip row)

        // GrassFlowerPetal with the row's radius fraction rk and half width wk given (a profile table's row k), and shift
        // (x pw) moving the row across the petal (a lopsided tip).
        void GrassFlowerPetalT(float ang, float r0, float rScale, float z0, float lift, float droop, float pw, float rk, float wk,
                               float shift, float side, inout GrassFlowerPt p)
        {
            precise float ca = cos(ang), sa = sin(ang);
            precise float3 dA = float3(ca, sa, 0.0), dB = float3(-sa, ca, 0.0);
            precise float r = lerp(r0, 1.0, rk);
            precise float rad = r - 0.35 * lift * r * r;
            precise float z = z0 + lift * r * r + droop * r;
            p.pos = (dA * rad + float3(0.0, 0.0, z)) * rScale + dB * ((wk * side + shift) * (pw * g_GrassLobeW) * rScale);
            p.n = normalize(float3(0.0, 0.0, 1.0) * max(1.0 - 0.7 * lift * r, 0.05) - dA * (2.0 * lift * r + droop));
            p.across = dB;
            p.sided = 1.0;
        }

        // Row k of lobe 'lobe' of a head of type 'type' (head space). h: the record's hash; stemHW: the stem's half width in
        // head radii; tl / vl: the stem's top tangent and the view direction in head space. Unused lobes collapse onto the
        // head's origin (zero area).
        GrassFlowerPt GrassFlowerHeadPt(uint type, uint lobe, uint k, float side, uint h, float4 fk, float4 fk2, float4 fk3,
                                        float stemHW, float3 tl, float3 vl)
        {
            GrassFlowerPt p = (GrassFlowerPt)0;
            p.n = float3(0.0, 0.0, 1.0);
            p.across = float3(1.0, 0.0, 0.0);
            float phi0 = GrassHash01(h ^ 0x3E5F7A91u) * GRASS_TWO_PI;
            uint lh = GrassHash(h ^ (lobe * 0x9E3779B9u + 0x7F4A7C15u));   // per lobe
            float j01 = GrassHash01(lh);
            float j02 = GrassHash01(lh ^ 0x2C1B3C6Du);
            float3 X = float3(1.0, 0.0, 0.0), Y = float3(0.0, 1.0, 0.0), Z = float3(0.0, 0.0, 1.0);
            if (type == 0u)
            {
                // daisy: a raised, domed yellow disc and petals (fk.z) spread almost flat around it, each a little up or
                // down; some flowers' petals have pink tips (fk2.w)
                uint petals = (uint)clamp(fk.z, 3.0, (float)(GRASS_FLOWER_LOBES - 1u));
                float c = max(fk3.y, 0.05);
                if (lobe == 0u)
                {
                    GrassFlowerDisc(float3(0.0, 0.0, 0.06), GrassFlowerDir(phi0), GrassFlowerDir(phi0 + 1.5707963), c, 1.0, 0.35, false, (float3)0.0, k, side, p);
                    p.centre = 1.0;
                }
                else if (lobe <= petals)
                {
                    float step = GRASS_TWO_PI / (float)petals;
                    float ang = phi0 + step * ((float)(lobe - 1u) + (j01 - 0.5) * 0.45);
                    float lift = fk.w + (j02 - 0.5) * 0.25;
                    GrassFlowerPetal(ang, c * 0.4, 1.0, 0.0, lift, (j01 - 0.5) * 0.12, fk3.x * lerp(0.85, 1.15, j02), k, side, p);
                    bool tipped = GrassHash01(h ^ 0x5A17C3E9u) < fk2.w;
                    p.accent = tipped ? smoothstep(0.6, 1.0, kGrassPetalR[k]) * 0.85 : 0.0;
                }
            }
            else if (type == 1u)
            {
                // cup (buttercup): broad, overlapping petals (fk.z) rising by the cup angle around a small centre; the
                // petal bases lean toward the centre colour
                uint petals = (uint)clamp(fk.z, 3.0, (float)(GRASS_FLOWER_LOBES - 1u));
                float c = max(fk3.y, 0.05);
                if (lobe == 0u)
                {
                    GrassFlowerDisc(float3(0.0, 0.0, 0.05), GrassFlowerDir(phi0), GrassFlowerDir(phi0 + 1.5707963), c, 1.0, 0.5, false, (float3)0.0, k, side, p);
                    p.centre = 1.0;
                }
                else if (lobe <= petals)
                {
                    float step = GRASS_TWO_PI / (float)petals;
                    float ang = phi0 + step * ((float)(lobe - 1u) + (j01 - 0.5) * 0.25);
                    float lift = sin(fk.w) * lerp(0.8, 1.0, j02);
                    GrassFlowerPetal(ang, 0.08, 1.0, 0.0, lift, 0.0, fk3.x * lerp(0.9, 1.1, j01), k, side, p);
                    p.centre = 0.45 * (1.0 - kGrassPetalR[k]);
                }
            }
            else if (type == 2u)
            {
                // clustered: fk.z small heads (1..3), each a ball of three crossed discs; the first sits on the stem's top,
                // the others hang at the sides on pedicels from the stem below it
                uint heads = (uint)clamp(fk.z, 1.0, 3.0);
                uint j = lobe < 3u ? 0u : 1u + (lobe - 3u) / 4u;
                uint i = lobe < 3u ? lobe + 1u : (lobe - 3u) % 4u;   // 0 = pedicel, 1..3 = the head's discs
                if (j < heads)
                {
                    float rho = j == 0u ? 1.0 : 0.85;
                    float zs = 1.25;
                    float aj = phi0 + 3.14159265 * ((float)j - 1.0) + (GrassHash01(h ^ (0x6B43A9B5u + j)) - 0.5) * 0.8;
                    float3 cj = j == 0u ? float3(0.0, 0.0, 1.1) : GrassFlowerDir(aj) * 2.1 + float3(0.0, 0.0, -1.0 - 1.4 * ((float)j - 1.0));
                    if (i == 0u)
                        GrassFlowerPedicel(-tl * (1.6 + 1.5 * (float)j), cj - float3(0.0, 0.0, rho * zs * 0.8), stemHW, vl, k, side, p);
                    else
                    {
                        float ph = phi0 + 1.1 * (float)j;
                        float3 a = i == 1u ? GrassFlowerDir(ph) : Z;
                        float3 bd = i == 1u ? GrassFlowerDir(ph + 1.5707963) : GrassFlowerDir(ph + (i == 2u ? 0.0 : 1.5707963));
                        GrassFlowerDisc(cj, a, bd, rho, zs, 0.0, true, vl * fk3.z, k, side, p);
                        p.centre = 0.5 * saturate(-(p.pos.z - cj.z) / (rho * zs));   // the lower half darker
                    }
                }
            }
            else if (type == 3u)
            {
                // ball (clover): six crossed discs around one centre (a horizontal one, three upright ones 60 deg apart,
                // two at 45 deg), radial normals, the florets paler toward the bottom; three leaflets under the head
                float3 cb = float3(0.0, 0.0, 0.9);
                if (lobe < 6u)
                {
                    float3 a, bd;
                    if (lobe == 0u) { a = GrassFlowerDir(phi0); bd = GrassFlowerDir(phi0 + 1.5707963); }
                    else if (lobe < 4u) { a = Z; bd = GrassFlowerDir(phi0 + 1.0471976 * (float)(lobe - 1u)); }
                    else
                    {
                        float th = phi0 + 0.5235988 + 3.14159265 * (float)(lobe - 4u);
                        a = normalize(Z + GrassFlowerDir(th));
                        bd = GrassFlowerDir(th + 1.5707963);
                    }
                    GrassFlowerDisc(cb, a, bd, 1.0, 1.1, 0.0, true, vl * fk3.z, k, side, p);
                    p.centre = saturate(0.45 - 0.55 * (p.pos.z - cb.z));
                }
                else if (lobe < 9u)
                {
                    float ang = phi0 + 1.0471976 + 2.0943951 * (float)(lobe - 6u) + (j01 - 0.5) * 0.4;
                    GrassFlowerPetal(ang, 0.12, 2.0, -0.2, -0.04, -0.06 - 0.06 * j02, 0.42, k, side, p);
                    p.stem = 1.0;
                }
            }
            else if (type == 4u)
            {
                // dandelion (meadow pass Task 3): a full, flat head of blunt strap florets in two rings (8 outer, 3 shorter
                // inner ones rising over the centre) around a small domed disc, the inner florets and the bases deeper yellow.
                // A fraction fk2.w of the flowers (hash) is a seed clock instead: a white ball of six crossed discs (radial
                // normals bulged toward the viewer, so it shades as a sphere) with five fine filaments poking out of it, so
                // the outline is fuzzy instead of an octagon; translucent like the florets (it glows against the sun).
                bool clock = GrassHash01(h ^ 0x5A17C3E9u) < fk2.w;
                [branch] if (!clock)
                {
                    float c = max(fk3.y, 0.05);
                    if (lobe == 0u)
                    {
                        GrassFlowerDisc(float3(0.0, 0.0, 0.1), GrassFlowerDir(phi0), GrassFlowerDir(phi0 + 1.5707963), c, 1.0, 0.6, false, (float3)0.0, k, side, p);
                        p.centre = 1.0;
                    }
                    else if (lobe < 9u)
                    {
                        float ang = phi0 + 0.78539816 * ((float)(lobe - 1u) + (j01 - 0.5) * 0.35);
                        GrassFlowerPetalT(ang, 0.15, 1.0, 0.0, fk.w + (j02 - 0.5) * 0.2, (j01 - 0.5) * 0.1, fk3.x * lerp(0.85, 1.15, j02),
                                          kGrassStrapR[k], kGrassStrapW[k], 0.0, side, p);
                        p.centre = 0.25 * (1.0 - kGrassStrapR[k]);
                    }
                    else if (lobe < 12u)
                    {
                        float ang = phi0 + 2.0943951 * ((float)(lobe - 9u) + 0.5 + (j01 - 0.5) * 0.3);
                        GrassFlowerPetalT(ang, 0.1, 0.62, 0.06, 0.35 + 0.15 * j02, 0.0, fk3.x * 0.9, kGrassStrapR[k], kGrassStrapW[k], 0.0, side, p);
                        p.centre = 0.55;
                    }
                }
                else
                {
                    float3 cb = float3(0.0, 0.0, 1.0);
                    float rho = 1.15;
                    if (lobe < 6u)
                    {
                        float3 a, bd;
                        if (lobe == 0u) { a = GrassFlowerDir(phi0); bd = GrassFlowerDir(phi0 + 1.5707963); }
                        else if (lobe < 4u) { a = Z; bd = GrassFlowerDir(phi0 + 1.0471976 * (float)(lobe - 1u)); }
                        else
                        {
                            float th = phi0 + 0.5235988 + 3.14159265 * (float)(lobe - 4u);
                            a = normalize(Z + GrassFlowerDir(th));
                            bd = GrassFlowerDir(th + 1.5707963);
                        }
                        GrassFlowerDisc(cb, a, bd, rho, 1.0, 0.0, true, vl * fk3.z, k, side, p);
                        p.accent = 1.0;
                    }
                    else if (lobe < 11u)
                    {
                        // a filament: from inside the ball out past its rim (golden-angle azimuths, random elevation)
                        float th = phi0 + 2.3999632 * (float)(lobe - 6u);
                        float el = (j01 - 0.4) * 2.2;
                        float ce = cos(el);
                        float3 d = float3(cos(th) * ce, sin(th) * ce, sin(el));
                        GrassFlowerPedicel(cb + d * (rho * 0.55), cb + d * (rho * (1.2 + 0.25 * j02)), stemHW * 0.7, vl, k, side, p);
                        p.stem = 0.0;
                        p.accent = 1.0;
                    }
                }
            }
            else if (type == 5u)
            {
                // poppy: four broad, blunt petals (an outer pair and a slightly smaller, higher inner pair across it) rising
                // as a cup (fk.w), each with a dark blotch at its base (the centre colour), around a ring of dark stamens
                // and a pale green seed capsule (the stem colour). A fraction fk2.w (hash) is a nodding bud instead: the
                // stem top hooks over and the hairy green ovoid hangs from it (in head space, like the clustered heads'
                // pedicels: no extra strip, the hook just bends the head's own frame down).
                bool bud = GrassHash01(h ^ 0x5A17C3E9u) < fk2.w;
                [branch] if (!bud)
                {
                    float c = max(fk3.y, 0.05);
                    if (lobe == 0u)
                    {
                        GrassFlowerDisc(float3(0.0, 0.0, 0.16), GrassFlowerDir(phi0), GrassFlowerDir(phi0 + 1.5707963), c * 0.55, 1.0, 0.9, false, (float3)0.0, k, side, p);
                        p.stem = 0.8;
                    }
                    else if (lobe == 1u)
                    {
                        GrassFlowerDisc(float3(0.0, 0.0, 0.07), GrassFlowerDir(phi0 + 0.3926991), GrassFlowerDir(phi0 + 1.9634954), c, 1.0, 0.3, false, (float3)0.0, k, side, p);
                        p.centre = 1.0;
                    }
                    else if (lobe < 6u)
                    {
                        uint i = lobe - 2u;
                        bool inner = i >= 2u;
                        float ang = phi0 + 3.14159265 * (float)(i & 1u) + (inner ? 1.5707963 : 0.0) + (j01 - 0.5) * 0.3;
                        float lift = sin(fk.w) * lerp(0.8, 1.05, j02) * (inner ? 1.15 : 1.0);
                        GrassFlowerPetalT(ang, 0.06, inner ? 0.88 : 1.0, inner ? 0.03 : 0.0, lift, (j02 - 0.5) * 0.2,
                                          fk3.x * lerp(0.9, 1.1, j01), kGrassPoppyR[k], kGrassPoppyW[k], 0.0, side, p);
                        p.centre = saturate(1.0 - 2.6 * kGrassPoppyR[k]);
                    }
                }
                else
                {
                    float3 dh = GrassFlowerDir(phi0);
                    float3 cbud = dh * 1.2 - Z * 0.36;
                    if (lobe == 0u)
                        GrassFlowerPedicel((float3)0.0, dh * 0.55 + Z * 0.6, stemHW, vl, k, side, p);
                    else if (lobe == 1u)
                        GrassFlowerPedicel(dh * 0.55 + Z * 0.6, dh * 1.15 + Z * 0.08, stemHW, vl, k, side, p);
                    else if (lobe < 5u)
                    {
                        GrassFlowerDisc(cbud, Z, GrassFlowerDir(phi0 + 1.0471976 * (float)(lobe - 2u)), 0.3, 1.45, 0.0, true, vl * fk3.z, k, side, p);
                        p.stem = 1.0;
                    }
                }
            }
            else if (type == 6u)
            {
                // cornflower: a ring of fk.z funnel florets flaring out and up (fk.w), each ending in a lopsided tooth, of
                // random length and angle (ragged), their throats toward the centre colour; a small dark purple centre;
                // under the head a green involucre (two crossed radial discs, the stem colour)
                uint florets = (uint)clamp(fk.z, 5.0, 9.0);
                float c = max(fk3.y, 0.05);
                if (lobe == 0u)
                {
                    GrassFlowerDisc(float3(0.0, 0.0, 0.12), GrassFlowerDir(phi0), GrassFlowerDir(phi0 + 1.5707963), c, 1.0, 0.6, false, (float3)0.0, k, side, p);
                    p.centre = 1.0;
                }
                else if (lobe <= florets)
                {
                    float ang = phi0 + (GRASS_TWO_PI / (float)florets) * ((float)(lobe - 1u) + (j01 - 0.5) * 0.5);
                    float lift = fk.w * lerp(0.7, 1.3, j02);
                    float tooth = kGrassFunnelS[k] * (j02 - 0.5) * 1.6;
                    GrassFlowerPetalT(ang, 0.12, lerp(0.8, 1.1, j02), 0.04, lift, (j01 - 0.5) * 0.15, fk3.x * lerp(0.8, 1.2, j01),
                                      kGrassFunnelR[k], kGrassFunnelW[k], tooth, side, p);
                    p.centre = 0.4 * saturate(1.0 - 1.6 * kGrassFunnelR[k]);
                }
                else if (lobe >= 10u)
                {
                    GrassFlowerDisc(float3(0.0, 0.0, -0.3), Z, GrassFlowerDir(phi0 + 1.5707963 * (float)(lobe - 10u)), 0.34, 1.25, 0.0, true, vl * fk3.z, k, side, p);
                    p.stem = 1.0;
                }
            }
            else
            {
                // yarrow: a flat-topped umbel: nine small domed discs (floret clusters, radius fk3.x; one central, eight
                // around it at slightly varied heights and angles), each a little white to cream (the centre colour) by
                // hash, over three rays (pedicels) from below the stem top
                if (lobe < 9u)
                {
                    float3 cc;
                    if (lobe == 0u) cc = float3(0.0, 0.0, 0.32);
                    else
                    {
                        float ang = phi0 + 0.78539816 * ((float)(lobe - 1u) + (j01 - 0.5) * 0.45);
                        cc = GrassFlowerDir(ang) * (0.62 * lerp(0.85, 1.1, j02)) + float3(0.0, 0.0, 0.24 + 0.1 * (j01 - 0.5));
                    }
                    float ph = phi0 + GRASS_TWO_PI * j02;
                    GrassFlowerDisc(cc, GrassFlowerDir(ph), GrassFlowerDir(ph + 1.5707963), fk3.x * lerp(0.85, 1.15, j01), 1.0, 0.45, false, (float3)0.0, k, side, p);
                    p.centre = 0.7 * j02;
                }
                else if (lobe < 12u)
                {
                    float ang = phi0 + 2.0943951 * (float)(lobe - 9u) + 0.4;
                    GrassFlowerPedicel(-tl * 1.2, GrassFlowerDir(ang) * 0.42 + float3(0.0, 0.0, 0.12), stemHW, vl, k, side, p);
                }
            }
            return p;
        }

        // ------------------------------------------------------------------ weeds (meadow pass Task 4)
        // Low meadow weeds (Config/GrassWeedSettings.asset) are head types 8..11 of the flower strip: the same stem rows and
        // 12 lobes of 5 rows with zero-width ends (zero-area joins). Unlike a flower head, a weed's lobes are placed in world
        // space around the plant (GrassWeedPoint): rosette leaves in the ground frame at the root (the record's up, sideDir,
        // facingDir), spikes, seed branches and fern pinnae on the stalk's own Bezier (the curve the stem rows draw, so they
        // never detach from it), a second stalk or frond on a sibling curve (the record's control points turned about up,
        // GrassWeedSibling). Lobe order is by importance, so a shorter strip keeping the first lobes (Task 6's LOD) keeps a
        // coherent plant: spikes / the main frond first, then the second stalk / frond, then the leaves.
        #define GRASS_WEED_FIRST 7.5           // _GrassFlowerKind.x above this: a weed (FlowerHead.Plantain ..)
        #define GRASS_WEED_LEAF_LIFT 0.012     // m: rosette leaves start this far above the (1 cm sunk) root
        #define GRASS_WEED_LEAF_WIND 0.2       // a rosette leaf's tip takes this share of the stalk's tip push (x r^2)
        #define GRASS_WEED_GOLDEN 2.39996323   // rad: the golden angle between successive leaves
        #define GRASS_WEED_LEAF_STEP 0.002     // m: each successive rosette leaf starts this much higher (no z-fighting overlaps)
        #define GRASS_WEED_SINUS_W 0.1         // the dandelion sinus rows' half width (x the leaf's): a narrow midrib wing
        // Leaf profiles over a lobe's 5 rows (radius fraction, half width; zero width at both ends): the plantain's petiole +
        // broad oval blade; the dandelion's inner segment (a winged petiole, then a tooth hooked back) and its end segment
        // (a back-pointing barb pair right after the sinus, then the arrow-head end lobe); the sorrel's arrow leaf (petiole,
        // barbs swept back behind its top, blade). A row behind the previous one is fine (a barb: the quad folds back).
        static const float kGrassPlantainR[5] = { 0.0, 0.3, 0.52, 0.8, 1.0 };
        static const float kGrassPlantainW[5] = { 0.0, 0.16, 1.0, 0.82, 0.0 };
        static const float kGrassToothInR[5] = { 0.0, 0.5, 0.46, 0.82, 1.0 };
        static const float kGrassToothInW[5] = { 0.0, 0.15, 0.75, 0.35, 0.0 };
        static const float kGrassToothR[5] = { 0.0, -0.04, 0.42, 0.76, 1.0 };
        static const float kGrassToothW[5] = { 0.0, 1.0, 0.7, 0.38, 0.0 };
        static const float kGrassArrowR[5] = { 0.0, 0.38, 0.3, 0.72, 1.0 };
        static const float kGrassArrowW[5] = { 0.0, 0.12, 1.0, 0.5, 0.0 };
        // Along a ribbon (spike, stalk, seed branch): the rows' fraction of its length, and widths (spike, seed branch).
        static const float kGrassRowS[5] = { 0.0, 0.04, 0.4, 0.78, 1.0 };
        static const float kGrassSpikeW[5] = { 0.0, 1.0, 1.0, 0.8, 0.0 };
        static const float kGrassBranchW[5] = { 0.0, 0.7, 1.0, 0.65, 0.0 };
        // White clover (bramble + clover plan Task 2): a leaflet lobe's rows - row 0 on the root (with row 1 the thin petiole
        // wedge), rows 1-4 the obovate leaflet from the petiole's top (narrow base, widest past the middle, a blunt tip).
        static const float kGrassCloverR[5] = { 0.0, 0.02, 0.38, 0.8, 1.0 };
        static const float kGrassCloverW[5] = { 0.0, 0.1, 0.8, 1.0, 0.0 };
        #define GRASS_WEED_CLOVER_WIND 0.5       // a clover petiole's top moves by the stalk's lean (wind + sway) x this x its length
        #define GRASS_WEED_CLOVER_RISE 0.12      // rad: a leaflet's midrib rises this much off the petiole's top before it sags
        #define GRASS_WEED_CLOVER_CHEVRON 0.4    // the pale chevron: a leaflet's row 2 this far toward the centre colour
        #define GRASS_WEED_CLOVER_HEAD_LIFT 0.75 // the head ball's centre sits this many radii past the stalk's top

        // Vein lines across a weed leaf (Forward): x 0 on the midrib .. 1 at the edge, aa its screen-space rate, n veins in
        // all (1 = the midrib alone; 3 / 5 / 7: the midrib + 1 / 2 / 3 a side, the outermost at 82 % of the half width).
        // 1 on a vein, 0 between them.
        float GrassWeedRibs(float x, float aa, float n)
        {
            float m = floor(max(n - 1.0, 0.0) * 0.5);
            float spacing = 0.82 / max(m, 1.0);
            float f = x / spacing;
            float d = m > 0.0 ? abs(f - min(round(f), m)) * spacing : x;
            float w = 0.05;
            return 1.0 - smoothstep(w - aa, w + aa + 1e-4, d);
        }

        // A rosette leaf in the ground frame (gx, gy, gz at root): azimuth ang, length len (m), rising at rise (rad) and
        // arching back down by sag x r^2 (never more than 4 mm below its base), half width pw (x len); rk, wk: the row's
        // radius fraction and half width from a profile. windTip: the push on its tip (m), x r^2. n: the unit normal of the
        // arch (up side), across: the unit width direction.
        void GrassWeedLeaf(float3 root, float3 gx, float3 gy, float3 gz, float ang, float len, float rise, float sag, float pw,
                           float rk, float wk, float side, float lift, float3 windTip, out float3 pos, out float3 n, out float3 across)
        {
            precise float3 dA = gx * cos(ang) + gy * sin(ang);
            precise float3 dB = cross(gz, dA);
            precise float cr = cos(rise), sr = sin(rise);
            precise float z = max(len * (rk * sr - sag * rk * rk), -0.004);
            precise float3 p = root + gz * (GRASS_WEED_LEAF_LIFT + lift + z) + dA * (len * rk * cr) + dB * (wk * side * (pw * g_GrassLobeW) * len) + windTip * (rk * rk);
            pos = p;
            n = normalize(gz * cr - dA * (sr - 2.0 * sag * rk));
            across = dB;
        }

        // A ribbon facing the camera (the light in the ShadowCaster) at c along tangent, half width hw: a round stalk, spike
        // or seed branch (GrassStrawFrame: sideDir / up are its tie-breakers).
        void GrassWeedRibbon(float3 c, float3 tangent, float hw, float side, float3 sideDir, float3 up,
                             out float3 pos, out float3 faceN, out float3 acrossN)
        {
            precise float3 V = GrassStrawFacingV(c);
            precise float3 T, B, N;
            GrassStrawFrame(tangent, V, sideDir, up, T, B, N);
            precise float3 p = c + B * (hw * g_GrassLobeW * side);
            pos = p;
            GrassRoundedNormalParts(N, B, side, faceN, acrossN);
        }

        // A sibling stalk / frond from the same root: the record's control points with its tilt direction turned about up
        // by turn, its height x hk and its tilt x tk (at least tiltMin rad, so an upright pair never coincides); the same
        // wind, sway and stiffness.
        void GrassWeedSibling(GrassBladeParams bp, float3 wind, float3 sway, float turn, float hk, float tk, float tiltMin,
                              out float3 q0, out float3 q1, out float3 q2, out float3 q3)
        {
            GrassBladeParams b2 = bp;
            b2.tiltDir = GrassRotateAbout(bp.tiltDir, bp.up, turn);
            b2.height = bp.height * hk;
            b2.tilt = clamp(bp.tilt * tk, tiltMin, 1.4);
            GrassStrawControlPoints(b2, wind, sway, _GrassFlower3.x, q0, q1, q2, q3);
        }

        // The ground normal under a weed, recovered from its record's up v = normalize(lerp(n, G, b)) (CSScatter: n the ground
        // normal, G gravity up, b = upBlend): (1 - b) n = k v - b G with |n| = 1 gives k = b (v.G) + sqrt(b^2 (v.G)^2 + (1 - b)^2
        // - b^2). Rosette leaves lie on the ground in this frame; stalks and fronds keep the record's up.
        float3 GrassWeedGroundNormal(float3 v, float3 root, float b)
        {
            precise float3 G = _PlanetCenter.w > 0.5 ? normalize(root - _PlanetCenter.xyz) : float3(0.0, 1.0, 0.0);
            precise float vg = dot(v, G);
            precise float disc = max(b * b * vg * vg + (1.0 - b) * (1.0 - b) - b * b, 0.0);
            precise float k = b * vg + sqrt(disc);
            precise float3 n = k * v - b * G;
            float nl = length(n);
            return (b < 0.95 && nl > 1e-4) ? n / nl : v;
        }

        // Row k of lobe 'lobe' of a weed, in world space. p0..p3: the stalk's control points (the stem rows' curve), built
        // from wind and sway; L: the leaf length (m, with the far shrink and sqrt(widen)); leafK: x L for rosette leaves (the
        // widen capped at _GrassWeed.y, so thinned-out survivors' leaves stay inside the cull's per-blade bound); headScale:
        // the far shrink x sqrt(widen) (spikes, seed branches); stemHW: the stalk's half width (m); h: the record's hash.
        // Unused lobes collapse onto the root. Leaves come first (largest first) so a shorter strip keeps the rosette.
        //   8 plantain   lobes 0.. the leaves (fk.z, at most 9; outer first: longest, flattest), ribbed (wk.z); 9 the seed
        //                spike on the stalk's top (fk3.y of it), 10 + 11 a second stalk and its spike (chance wk.w)
        //   9 dandelion  no stalk; leaves (fk.z, at most 6) of two runcinate segments: lobe 2i the inner, 2i + 1 the end
        //   rosette      segment; the join between them (a narrow midrib wing, both rows the same) is the deep sinus
        //   10 fern      lobes 0..5 pinna pairs up the record's frond (its rachis = the stem rows) above the bare stipe
        //                (fk3.y); 6 a second frond's rachis and 7..11 its pinna pairs (chance wk.w)
        //   11 sorrel    lobes 0..3 arrow leaves (fk.z, at most 4) rising steeply, 4..11 rust seed branches up the stalk's
        //                top fk3.y (lowest first, longest; seeds in the centre colour)
        //   12 white     leaf i = lobes 3i .. 3i + 2: three leaflets 120 deg apart on one petiole rising at fk.w from the
        //   clover       root (each leaflet lobe's rows 0-1 are a thin petiole wedge), lying near the ground; fk.z trefoils
        //                (1..3). A flowering plant (fk2.w, the alt LOD map's hash) has a round white head on the stalk's
        //                top: lobe 9 a disc facing the camera, 10 + 11 two upright discs crossed about the stalk's tangent
        //                (radius wk.x, radial normals with the ball bulge fk3.z); a leafy plant has no stalk and a fourth
        //                trefoil in lobes 9..11
        void GrassWeedPoint(GrassBladeParams bp, float3 p0, float3 p1, float3 p2, float3 p3, float3 wind, float3 sway,
                            float4 fk, float4 fk2, float4 fk3, float4 wk, uint h, float L, float leafK, float headScale, float stemHW,
                            uint lobe, uint k, float side,
                            out float3 outPos, out float3 outFaceN, out float3 outAcrossN, inout GrassFlowerPt fp)
        {
            uint type = (uint)(fk.x + 0.5);
            float phi0 = GrassHash01(h ^ 0x3E5F7A91u) * GRASS_TWO_PI;
            uint lh = GrassHash(h ^ (lobe * 0x9E3779B9u + 0x7F4A7C15u));   // per lobe
            float j01 = GrassHash01(lh);
            float j02 = GrassHash01(lh ^ 0x2C1B3C6Du);
            // rosette leaves: the ground frame (ground normal, the record's sideDir projected into it)
            precise float3 gz = GrassWeedGroundNormal(bp.up, bp.root, _GrassWeed.x);
            precise float3 gx0 = bp.sideDir - gz * dot(bp.sideDir, gz);
            float gxl = length(gx0);
            precise float3 gx = gxl > 1e-4 ? gx0 / gxl : bp.sideDir;
            precise float3 gy = cross(gx, gz);
            precise float Lf = L * leafK;   // rosette leaf length (capped widen)
            precise float3 windTip = (wind + sway) * (Lf * GRASS_WEED_LEAF_WIND);
            precise float3 pos = bp.root;   // unused lobes: every row on the root (zero area)
            float3 nF = gz, nA = (float3)0.0;
            fp.sided = 1.0;
            uint leaves = (uint)clamp(fk.z, 1.0, 11.0);
            float rise = fk.w, sag = wk.y, pw = fk3.x;
            bool second = GrassHash01(h ^ 0x6D2B79F5u) < wk.w;
            bool ripe = GrassHash01(h ^ 0x51B3C7E5u) < fk2.w;
            float tTop = 1.0 - clamp(fk3.y, 0.05, 0.6);   // plantain spike / sorrel panicle start (t)
            float s = kGrassRowS[k];
            if (type == 8u)
            {
                uint nLeaves = min(leaves, 9u);
                if (lobe == 9u || (lobe >= 10u && second))
                {
                    precise float3 q0 = p0, q1 = p1, q2 = p2, q3 = p3;
                    [branch] if (lobe > 9u)
                        GrassWeedSibling(bp, wind, sway, 2.2 + 1.8 * GrassHash01(h ^ 0x1F123BB5u), lerp(0.7, 0.92, GrassHash01(h ^ 0x5F356495u)),
                                         1.0, 0.18, q0, q1, q2, q3);
                    bool stalk = lobe == 10u;
                    precise float3 c, tg;
                    GrassBezier(q0, q1, q2, q3, stalk ? s : lerp(tTop, 1.0, s), c, tg);
                    float lump = 1.0 + 0.2 * (GrassHash01(lh ^ (k * 0x85EBCA6Bu + 0x165667B1u)) - 0.5);
                    float hw = stalk ? max(stemHW, g_GrassMinHalfWidth) * kGrassSpikeW[k] : wk.x * headScale * kGrassSpikeW[k] * lump;
                    // a spike sits a little toward the viewer, over the stalk it sheathes
                    precise float3 cc = c + GrassStrawFacingV(c) * (stalk ? 0.0 : 0.6 * wk.x * headScale);
                    GrassWeedRibbon(cc, tg, hw, side, bp.sideDir, bp.up, pos, nF, nA);
                    fp.sided = 0.0;
                    fp.stem = stalk ? 1.0 : 0.0;
                    fp.centre = stalk ? 0.0 : 1.0;
                    fp.accent = (!stalk && ripe) ? lerp(1.0, 0.35, s) : 0.0;   // ripening from the bottom up
                }
                else if (lobe < nLeaves)
                {
                    uint i = lobe;
                    float a = (float)i / max((float)nLeaves - 1.0, 1.0);   // 0 outer .. 1 inner (younger)
                    float ang = phi0 + GRASS_WEED_GOLDEN * (float)i + (j01 - 0.5) * 0.5;
                    precise float len = Lf * lerp(1.0, 0.62, a) * lerp(0.85, 1.15, j02);
                    float3 nAc;
                    GrassWeedLeaf(bp.root, gx, gy, gz, ang, len, rise * lerp(0.8, 1.6, a), sag * lerp(1.0, 0.4, a), pw * lerp(0.9, 1.1, j01),
                                  kGrassPlantainR[k], kGrassPlantainW[k], side, GRASS_WEED_LEAF_STEP * (float)i, windTip, pos, nF, nAc);
                    nA = nAc * (-0.3 * side);   // a shallow channel: the halves face in a little
                    fp.ribs = wk.z;
                    fp.shade = 0.14 * (1.0 - a) * j02;   // the old outer leaves a little darker
                }
            }
            else if (type == 9u)
            {
                uint i = lobe >> 1;
                uint seg = lobe & 1u;
                uint nLeaves = min(leaves, 6u);
                if (i < nLeaves)
                {
                    uint lh2 = GrassHash(h ^ (i * 0x9E3779B9u + 0x2545F491u));   // per leaf (both segments)
                    float lj1 = GrassHash01(lh2), lj2 = GrassHash01(lh2 ^ 0x68E31DA4u);
                    float a = (float)i / max((float)nLeaves - 1.0, 1.0);
                    float ang = phi0 + GRASS_WEED_GOLDEN * (float)i + (lj1 - 0.5) * 0.5;
                    precise float len = Lf * lerp(1.0, 0.7, a) * lerp(0.85, 1.15, lj2);
                    float rj = lerp(0.42, 0.55, lj1);   // the sinus between the two segments
                    float rk = seg == 0u ? kGrassToothInR[k] * rj : lerp(rj, 1.0, kGrassToothR[k]);
                    float wv = seg == 0u ? kGrassToothInW[k] * 0.8 : kGrassToothW[k] * 1.15;
                    // the sinus: the inner segment's last row and the end segment's first row are the same point with the
                    // same narrow wing, so the midrib wing is continuous and the join quad stays zero-area
                    if ((seg == 0u && k == 4u) || (seg == 1u && k == 0u)) wv = GRASS_WEED_SINUS_W;
                    float3 nAc;
                    GrassWeedLeaf(bp.root, gx, gy, gz, ang, len, rise * lerp(0.8, 1.6, a), sag * lerp(1.0, 0.5, a), pw * lerp(0.9, 1.1, lj2),
                                  rk, wv, side, GRASS_WEED_LEAF_STEP * (float)i, windTip, pos, nF, nAc);
                    nA = nAc * (0.12 * side);
                    fp.ribs = wk.z;
                    fp.shade = 0.12 * (1.0 - a) * lj1;
                }
            }
            else if (type == 10u)
            {
                uint f = lobe < 6u ? 0u : 1u;
                if (f == 0u || second)
                {
                    precise float3 q0 = p0, q1 = p1, q2 = p2, q3 = p3;
                    float3 tiltD = bp.tiltDir;
                    [branch] if (f == 1u)
                    {
                        float turn = 2.3 + 1.7 * GrassHash01(h ^ 0x1F123BB5u);
                        GrassWeedSibling(bp, wind, sway, turn, lerp(0.72, 0.92, GrassHash01(h ^ 0x5F356495u)), lerp(0.8, 1.2, GrassHash01(h ^ 0x7FEB352Du)),
                                         0.35, q0, q1, q2, q3);
                        tiltD = GrassRotateAbout(bp.tiltDir, bp.up, turn);
                    }
                    if (lobe == 6u)
                    {
                        // the second frond's rachis (the first one's is the stem rows)
                        precise float3 c, tg;
                        GrassBezier(q0, q1, q2, q3, s, c, tg);
                        GrassWeedRibbon(c, tg, max(stemHW, g_GrassMinHalfWidth) * kGrassSpikeW[k], side, bp.sideDir, bp.up, pos, nF, nA);
                        fp.sided = 0.0;
                        fp.stem = 1.0;
                    }
                    else
                    {
                        // a pinna pair across the rachis: rows 0-1 the left pinna (tip, middle), 2 on the rachis, 3-4 the right
                        // one, so one 5-row lobe is both; the width runs along the rachis
                        uint j = f == 0u ? lobe : lobe - 7u;
                        float pairs = f == 0u ? 6.0 : 5.0;
                        float fj = ((float)j + 0.5) / pairs;
                        float stipe = clamp(fk3.y, 0.05, 0.6);   // the bare stipe's share of the frond
                        float tj = lerp(stipe, 0.94, saturate(((float)j + 0.3 * (j01 - 0.5)) / (pairs - 1.0)));
                        precise float3 A, tg;
                        GrassBezier(q0, q1, q2, q3, tj, A, tg);
                        precise float3 T = normalize(tg + bp.up * 1e-6);
                        precise float3 lat0 = cross(bp.up, tiltD);   // across the frond (its blade holds the rachis and this)
                        precise float3 lat1 = lat0 - T * dot(lat0, T);
                        precise float latL = length(lat1);
                        precise float3 lat = latL > 1e-4 ? lat1 / latL : bp.sideDir;
                        precise float3 nFr = normalize(cross(T, lat));   // the frond's upper face
                        // outline: longest a third of the way up, short at the tip
                        precise float outline = 0.3 + 0.7 * pow(sin(3.14159265 * (0.18 + 0.8 * fj)), 0.8);
                        precise float P = Lf * outline * lerp(0.88, 1.12, j02);
                        float sdir = k < 2u ? -1.0 : 1.0;
                        float along = k == 2u ? 0.0 : ((k == 1u || k == 3u) ? 0.5 : 1.0);
                        precise float3 dir = normalize(lat * sdir + T * 0.42 - nFr * 0.12);
                        precise float3 c = A + dir * (P * along) - nFr * (sag * P * along * along);
                        precise float3 wdir = k == 2u ? T : normalize(T - dir * dot(T, dir));
                        float wv = k == 2u ? g_GrassPinnaMid : (along < 0.75 ? 1.0 : 0.0);
                        precise float3 pp = c + wdir * (wv * (pw * g_GrassLobeW) * P * side);
                        pos = pp;
                        nF = nFr;
                        nA = wdir * (0.15 * side);
                        fp.ribs = wk.z;
                        fp.shade = 0.1 * j01;
                    }
                }
            }
            else if (type == 12u)
            {
                bool flowering = GrassHash01(h ^ 0x5A17C3E9u) < fk2.w;   // = the alt LOD map's test and the stalk's
                uint nLeaves = min((uint)clamp(fk.z, 1.0, 3.0) + (flowering ? 0u : 1u), 4u);
                if (flowering && lobe >= 9u)
                {
                    // the head: a ball of three discs over the stalk's top (the stalk's top row is zero-width inside it)
                    precise float3 ct, tg;
                    GrassBezier(p0, p1, p2, p3, 1.0, ct, tg);
                    precise float3 T = normalize(tg + bp.up * 1e-6);
                    precise float rho = wk.x * headScale;
                    precise float3 cb = p3 + T * (GRASS_WEED_CLOVER_HEAD_LIFT * rho);
                    precise float3 V = GrassStrawFacingV(cb);
                    precise float3 a, bd;
                    [branch] if (lobe == 9u)
                    {
                        // facing the camera (the light in the ShadowCaster), so one disc reads as the head from every side
                        // (the one the low / far strips keep)
                        precise float3 a0 = T - V * dot(T, V);
                        precise float3 s0 = bp.sideDir - V * dot(bp.sideDir, V);
                        float al = length(a0);
                        a = al > 1e-4 ? a0 / al : normalize(s0 + 1e-6);
                        bd = cross(V, a);
                    }
                    else
                    {
                        precise float3 x0 = bp.sideDir - T * dot(bp.sideDir, T);
                        float xl = length(x0);
                        precise float3 X = xl > 1e-4 ? x0 / xl : bp.facingDir;
                        a = T;
                        bd = lobe == 10u ? X : cross(T, X);
                    }
                    precise float3 q = (a * kGrassDiscX[k] + bd * (kGrassDiscW[k] * side * g_GrassLobeK)) * rho;
                    pos = cb + q;
                    // radial normals leaning toward the viewer (GrassFlowerDisc's ball bulge): the cards shade as a sphere
                    nF = normalize(normalize(q + a * (1e-5 * rho + 1e-8)) + V * fk3.z + bp.up * 1e-4);
                    nA = (float3)0.0;
                    fp.sided = 0.0;
                    fp.centre = 1.0;
                    // some heads have old florets folded down around the bottom (the accent colour)
                    fp.accent = 0.9 * GrassHash01(h ^ 0x1D8E4E27u) * saturate(-dot(q, T) / max(rho, 1e-6) - 0.1);
                }
                else if (lobe < 3u * nLeaves)
                {
                    uint i = lobe / 3u;
                    uint j = lobe - 3u * i;
                    uint lh2 = GrassHash(h ^ (i * 0x9E3779B9u + 0x2545F491u));   // per leaf (its three leaflets)
                    float lj1 = GrassHash01(lh2), lj2 = GrassHash01(lh2 ^ 0x68E31DA4u), lj3 = GrassHash01(lh2 ^ 0x1B873593u);
                    float a = (float)i / max((float)nLeaves - 1.0, 1.0);   // 0 the first (largest) .. 1 the youngest
                    float ang = phi0 + GRASS_WEED_GOLDEN * (float)i + (lj1 - 0.5) * 0.6;
                    precise float len = Lf * lerp(1.0, 0.8, a) * lerp(0.85, 1.15, lj2);
                    float share = clamp(fk3.y, 0.05, 0.6);
                    precise float lp = len * (1.0 - share);   // the petiole
                    precise float ll = len * share;           // a leaflet
                    float pr = clamp(rise * lerp(0.75, 1.25, lj3), 0.05, 1.45);
                    precise float3 dP = gx * cos(ang) + gy * sin(ang);
                    precise float3 top = bp.root + gz * (GRASS_WEED_LEAF_LIFT + GRASS_WEED_LEAF_STEP * (float)i + lp * sin(pr)) + dP * (lp * cos(pr))
                                       + (wind + sway) * (lp * GRASS_WEED_CLOVER_WIND);
                    // leaflet j: 120 deg apart about the petiole's top, its midrib nearly level, sagging by sag x r^2
                    float bj = ang + 2.0943951 * (float)j + (j01 - 0.5) * 0.3;
                    precise float3 dA = gx * cos(bj) + gy * sin(bj);
                    precise float3 dB = cross(gz, dA);
                    float rk = kGrassCloverR[k];
                    precise float z = ll * (rk * sin(GRASS_WEED_CLOVER_RISE) - sag * rk * rk);
                    precise float3 pl = top + dA * (ll * rk * cos(GRASS_WEED_CLOVER_RISE)) + gz * z
                                      + dB * (kGrassCloverW[k] * side * (pw * lerp(0.9, 1.1, j02) * g_GrassLobeW) * ll) + windTip * (rk * rk);
                    // row 0: the root (the petiole wedge), sliding to the petiole's top in a collapsed lobe (its kite is the
                    // leaflet alone)
                    precise float3 r0 = lerp(bp.root, top, g_GrassLobeKite);
                    pos = k == 0u ? r0 : pl;
                    nF = normalize(gz * cos(GRASS_WEED_CLOVER_RISE) - dA * (sin(GRASS_WEED_CLOVER_RISE) - 2.0 * sag * rk));
                    nA = dB * (-0.2 * side);   // the halves fold up a little along the midrib
                    fp.stem = k == 0u ? 1.0 : (k == 1u ? 0.5 : 0.0);
                    fp.centre = k == 2u ? GRASS_WEED_CLOVER_CHEVRON : 0.0;   // the pale chevron band
                    fp.ribs = wk.z;
                    fp.shade = 0.1 * lj1;
                }
            }
            else
            {
                if (lobe >= 4u)
                {
                    float fj = (float)(lobe - 4u) / 7.0;
                    precise float3 A, tg;
                    GrassBezier(p0, p1, p2, p3, lerp(tTop, 0.97, fj), A, tg);
                    precise float3 T = normalize(tg + bp.up * 1e-6);
                    precise float3 rad0 = GrassTangentDir(bp.up, phi0 + GRASS_WEED_GOLDEN * (float)lobe);
                    precise float3 rad1 = rad0 - T * dot(rad0, T);
                    precise float radL = length(rad1);
                    precise float3 rad = radL > 1e-4 ? rad1 / radL : bp.sideDir;
                    precise float spread = lerp(0.5, 0.15, fj);   // rad from the stalk: the low branches stand out most
                    precise float3 d = T * cos(spread) + rad * sin(spread);
                    precise float len = (1.0 - tTop) * bp.height * lerp(0.4, 0.14, fj) * lerp(0.8, 1.2, j01);
                    precise float3 c = A + d * (len * s);
                    float lump = 1.0 + 0.3 * (GrassHash01(lh ^ (k * 0x85EBCA6Bu + 0x165667B1u)) - 0.5);
                    GrassWeedRibbon(c, d, wk.x * headScale * kGrassBranchW[k] * lump, side, bp.sideDir, bp.up, pos, nF, nA);
                    fp.sided = 0.0;
                    fp.centre = k <= 1u ? 0.6 : 1.0;
                    fp.stem = k <= 1u ? 0.4 : 0.0;
                    fp.accent = ripe ? 0.7 * j02 : 0.0;
                }
                else if (lobe < min(leaves, 4u))
                {
                    uint i = lobe;
                    float a = (float)i / max((float)min(leaves, 4u) - 1.0, 1.0);
                    float ang = phi0 + GRASS_WEED_GOLDEN * (float)i + (j01 - 0.5) * 0.6;
                    precise float len = Lf * lerp(1.0, 0.75, a) * lerp(0.85, 1.15, j02);
                    float3 nAc;
                    GrassWeedLeaf(bp.root, gx, gy, gz, ang, len, rise * lerp(0.85, 1.25, a), sag, pw * lerp(0.9, 1.1, j01),
                                  kGrassArrowR[k], kGrassArrowW[k], side, GRASS_WEED_LEAF_STEP * (float)i, windTip, pos, nF, nAc);
                    nA = nAc * (0.12 * side);
                    fp.ribs = wk.z;
                    fp.shade = 0.1 * (1.0 - a) * j02;
                }
            }
            outPos = pos;
            outFaceN = nF;   // leaves: unit; ribbons: the rounded normal's face part (as the stem rows)
            outAcrossN = nA;
        }

        // ------------------------------------------------------------------ meadow LOD (meadow pass Task 6)
        #define GRASS_LOD_ROW_COMP 1.35   // a 3-row lobe (rows 0, 2, 4: a kite) widens this much to keep a 5-row lobe's area
        #define GRASS_LOD_PINNA_MID 0.95  // a collapsed fern pinna pair's rachis-row width (g_GrassPinnaMid; x 1.35 = 1.28)
        #define GRASS_LOD_ODD_ROW 0.66    // a 5-row lobe morphing into a 3-row one: rows 1 and 3 narrow to this (about half of
                                          // row 2's width over their own: where the kite's edges pass them)
        // Entry j of a packed lobe map (GrassSystem.PackLodMap): bits 0-3 the head lobe (15 = none), bit 4 widen.
        uint GrassLodMapEntry(float map, uint j) { return ((uint)(map + 0.5) >> (5u * j)) & 31u; }

        // A head row's lobe in a meadow LOD strip and its widths (g_GrassLobeW / K): level 0 draws every lobe as before; a low
        // / far strip's slot j draws the lobe its map names (none: GRASS_FLOWER_LOBES, collapsed), its flat parts widened by
        // the level's widen when flagged, a 3-row lobe by GRASS_LOD_ROW_COMP. Over the morph toward the next level a lobe
        // that level keeps blends to its widths there, one it drops narrows to zero.
        void GrassFlowerLodLobe(uint kind, uint h, float morph, inout GrassFlowerRow fr)
        {
            g_GrassLobeW = 1.0;
            g_GrassLobeK = 1.0;
            g_GrassPinnaMid = 0.55;
            g_GrassLobeKite = 0.0;
            if (!fr.head) return;
            float pinCur = fr.rows == GRASS_FLOWER_LOBE_SEGS ? 0.55 : GRASS_LOD_PINNA_MID;
            g_GrassPinnaMid = pinCur;
            float kiteCur = fr.rows == GRASS_FLOWER_LOBE_SEGS ? 0.0 : 1.0;
            g_GrassLobeKite = kiteCur;
            bool alt = GrassHash01(h ^ 0x5A17C3E9u) < _GrassFlowerKind2[kind].w;   // = GrassFlowerHeadPt's clock / bud test
            float4 fl = alt ? _GrassFlowerLodAlt[kind] : _GrassFlowerLod[kind];
            uint level = (uint)(_GrassStripLod.w + 0.5);
            float comp = fr.rows == GRASS_FLOWER_LOBE_SEGS ? 1.0 : GRASS_LOD_ROW_COMP;
            float gW = comp, gK = comp;
            if (level > 0u)
            {
                uint e = fr.lobe < 4u ? GrassLodMapEntry(level == 1u ? fl.x : fl.y, fr.lobe) : 15u;
                fr.lobe = (e & 15u) >= 15u ? GRASS_FLOWER_LOBES : (e & 15u);
                if ((e & 16u) != 0u) gW *= level == 1u ? fl.z : fl.w;
            }
            [branch] if (morph > 0.0 && fr.lobe < GRASS_FLOWER_LOBES)
            {
                float nextMap = level == 0u ? fl.x : fl.y;
                uint nNext = min((uint)(_GrassStripLod2.y + 0.5), 4u);
                uint found = 0u;
                [unroll] for (uint j = 0u; j < 4u; j++)
                {
                    uint e2 = GrassLodMapEntry(nextMap, j);
                    if (j < nNext && (e2 & 15u) == fr.lobe) found = 1u + ((e2 >> 4) & 1u);
                }
                bool nextCollapsed = _GrassStripLod2.z < 4.0;
                float compN = nextCollapsed ? GRASS_LOD_ROW_COMP : 1.0;
                float nW = found == 0u ? 0.0 : compN * (found == 2u ? (level == 0u ? fl.z : fl.w) : 1.0);
                float nK = found == 0u ? 0.0 : compN;
                // 5 rows -> 3: rows 1 and 3 narrow toward the kite's edges
                float odd = (nextCollapsed && fr.rows == GRASS_FLOWER_LOBE_SEGS && (fr.k & 1u) != 0u) ? GRASS_LOD_ODD_ROW : 1.0;
                gW = lerp(gW, nW * odd, morph);
                g_GrassPinnaMid = lerp(pinCur, nextCollapsed ? GRASS_LOD_PINNA_MID : 0.55, morph);
                g_GrassLobeKite = lerp(kiteCur, nextCollapsed ? 1.0 : 0.0, morph);
                gK = lerp(gK, nK * odd, morph);
            }
            g_GrassLobeW = gW;
            g_GrassLobeK = gK;
        }

        // = GrassStrawPoint for a flower. Stem rows: a stiff, camera-facing strip (the straw's control points and frame,
        // the wind's p2 share _GrassFlower3.x), its top row zero-width. Head rows: the head's origin is the stem's top; it
        // faces up, toward the sun (_GrassFlower.w), a random tilt, nods with the stem's top tangent (wind, bend) and bobs
        // (_GrassFlower2.yzw); far away it turns toward the camera (_GrassFlower2.x; never in the ShadowCaster). headScale:
        // the far shrink x sqrt(far widen) (the cull keeps 1 / widen of them: the head area keeps the coverage).
        // outN: the shadow-bias normal.
        void GrassFlowerPoint(GrassBladeParams bp, uint kind, uint h, float3 wind, GrassSway sw, float halfWidth, float headScale,
                              float eyeDist, GrassFlowerRow fr, float side,
                              out float3 outPos, out float3 outFaceN, out float3 outAcrossN, out float3 outN, out GrassFlowerPt fp)
        {
            float fm = 1.0 - _GrassFlower3.z;
            precise float bob = GrassBob(sw.time, sw.hashBob, fr.t, sw.wind01, float4(_WindGrassBob.x * fm, _WindGrassBob.yzw)) * _GrassLayer.x;
            precise float flutter = GrassFlutter(sw.time, sw.hashFlut, sw.gust, _WindGrassBob.w * fm, _WindGrassFlutter.x, _WindGrassFlutter.y) * _GrassLayer.x;
            precise float3 sway = bp.facingDir * bob + bp.sideDir * flutter;

            precise float3 p0, p1, p2, p3;
            GrassStrawControlPoints(bp, wind, sway, _GrassFlower3.x, p0, p1, p2, p3);
            precise float3 curvePos, tangent;
            GrassBezier(p0, p1, p2, p3, fr.t, curvePos, tangent);
            fp = (GrassFlowerPt)0;
            [branch] if (!fr.head)
            {
                precise float3 V = GrassStrawFacingV(curvePos);
                precise float3 T, B, N;
                GrassStrawFrame(tangent, V, bp.sideDir, bp.up, T, B, N);
                precise float halfW = side * (fr.top ? 0.0 : max(halfWidth * (1.0 - 0.25 * fr.t), g_GrassMinHalfWidth));
                outPos = curvePos + B * halfW;
                GrassRoundedNormalParts(N, B, side, outFaceN, outAcrossN);
                outN = N;
                fp.n = float3(0.0, 0.0, 1.0);
                fp.stem = 1.0;
                // weeds (meadow pass Task 4): the dandelion rosette has no stalk (its rows sit on the root: zero area); the
                // sorrel's stalk reddens into its seed panicle (toward the centre colour)
                float4 fkS = _GrassFlowerKind[kind];
                [branch] if (fkS.x > GRASS_WEED_FIRST)
                {
                    uint wtype = (uint)(fkS.x + 0.5);
                    // white clover (bramble + clover plan Task 2): only flowering plants (= GrassWeedPoint's test) have a stalk
                    bool leafy = wtype == 12u && !(GrassHash01(h ^ 0x5A17C3E9u) < _GrassFlowerKind2[kind].w);
                    if (wtype == 9u || leafy) outPos = bp.root;
                    else if (wtype == 11u)
                    {
                        float tTop = 1.0 - clamp(_GrassFlowerKind3[kind].y, 0.05, 0.6);
                        float red = 0.85 * smoothstep(tTop - 0.12, tTop + 0.05, fr.t);
                        fp.centre = 1.0;
                        fp.stem = 1.0 - red;
                    }
                }
            }
            else
            {
                float4 fk = _GrassFlowerKind[kind], fk2 = _GrassFlowerKind2[kind], fk3 = _GrassFlowerKind3[kind];
                [branch] if (fr.lobe >= GRASS_FLOWER_LOBES)
                {
                    // meadow LOD (Task 6): a slot its level's map leaves empty collapses onto the head (weeds: the root)
                    outPos = fk.x > GRASS_WEED_FIRST ? bp.root : p3;
                    outFaceN = bp.up;
                    outAcrossN = (float3)0.0;
                    outN = bp.up;
                }
                else [branch] if (fk.x > GRASS_WEED_FIRST)
                {
                    // a weed (meadow pass Task 4): its lobes around the plant, in world space (GrassWeedPoint)
                    float leafL = fk.y * lerp(0.85, 1.15, GrassHash01(h ^ 0x19F3C2A7u)) * headScale;
                    float leafK = min(g_GrassHeadWiden, max(_GrassWeed.y, 1.0)) / max(g_GrassHeadWiden, 1e-4);
                    GrassWeedPoint(bp, p0, p1, p2, p3, wind, sway, fk, fk2, fk3, _GrassWeedKind[kind], h, leafL, leafK, headScale, halfWidth,
                                   fr.lobe, fr.k, side, outPos, outFaceN, outAcrossN, fp);
                    outN = outFaceN;
                }
                else
                {
                    precise float3 T1 = normalize(tangent + bp.up * 1e-6);
                    precise float3 dir0 = bp.up * cos(bp.tilt) + bp.tiltDir * sin(bp.tilt);   // the stem's straight rest axis
                    precise float3 sunH = _GrassFlower.xyz - bp.up * dot(_GrassFlower.xyz, bp.up);
                    float tiltAz = GrassHash01(h ^ 0x2F1A6B3Du) * GRASS_TWO_PI;
                    precise float3 hn = normalize(bp.up + sunH * _GrassFlower.w + GrassTangentDir(bp.up, tiltAz) * (fk2.z * GrassHash01(h ^ 0x6C8E9CF5u)));
                    hn += T1 - dir0;   // the stem's nod carries the head
                    // bob: a nod along the facing and a smaller one across, at two snapped frequencies
                    float bh = GrassHash01(h ^ 0x4BEF3A1Du);
                    float hz = GrassSwayHz(_GrassFlower2.w * (1.0 + 0.25 * (2.0 * bh - 1.0)));
                    float hz2 = GrassSwayHz(_GrassFlower2.w * 1.37 * (1.0 + 0.25 * (1.0 - 2.0 * bh)));
                    precise float amp = (_GrassFlower2.y + _GrassFlower2.z * sw.wind01) * _GrassLayer.x;
                    precise float nodF = sin(GRASS_TWO_PI * frac(hz * sw.time) + bh * GRASS_TWO_PI);
                    precise float nodS = 0.5 * sin(GRASS_TWO_PI * frac(hz2 * sw.time) + bh * 4.1);
                    hn += (bp.facingDir * nodF + bp.sideDir * nodS) * amp;
                    hn = normalize(hn + bp.up * 1e-4);
                    float faceK = g_GrassFaceDir.w > 0.5 ? 0.0 : _GrassFlower2.x * smoothstep(GRASS_FLOWER_FACE_NEAR, GRASS_FLOWER_FACE_FAR, eyeDist);
                    precise float3 Vh = normalize(_WorldSpaceCameraPos - p3);
                    hn = normalize(lerp(hn, Vh, faceK) + bp.up * 1e-4);

                    precise float3 hx = bp.sideDir - hn * dot(bp.sideDir, hn);
                    float hxl = length(hx);
                    hx = hxl > 1e-4 ? hx / hxl : normalize(cross(hn, abs(hn.y) < 0.9 ? float3(0.0, 1.0, 0.0) : float3(1.0, 0.0, 0.0)));
                    precise float3 hy = cross(hn, hx);
                    precise float R = fk.y * lerp(0.85, 1.15, GrassHash01(h ^ 0x19F3C2A7u)) * headScale;
                    float3 tl = float3(dot(T1, hx), dot(T1, hy), dot(T1, hn));
                    float3 vw = GrassStrawFacingV(p3);
                    float3 vl = float3(dot(vw, hx), dot(vw, hy), dot(vw, hn));
                    fp = GrassFlowerHeadPt((uint)fk.x, fr.lobe, fr.k, side, h, fk, fk2, fk3, (0.75 * halfWidth) / max(R, 1e-4), tl, vl);
                    precise float3 lp = fp.pos;
                    outPos = p3 + (hx * lp.x + hy * lp.y + hn * lp.z) * R;
                    outFaceN = normalize(hx * fp.n.x + hy * fp.n.y + hn * fp.n.z);
                    outAcrossN = (hx * fp.across.x + hy * fp.across.y + hn * fp.across.z) * (0.25 * side * fp.sided);
                    outN = outFaceN;
                }
            }
        }
        #endif

        // windTime: _WindSwayTime.x for this frame, .y for the motion-vector pass' previous position (both the wind
        // clock wrapped by GRASS_SWAY_PERIOD; the sway snaps its frequencies to it, GrassSwayHz);
        // prevWind picks WindSamplePrev for that pass.
        BladeVertex BuildBladeCore(uint vid, uint iid, float windTime, bool prevWind)
        {
            uint entry = _VisibleBlades[_LodOffset + iid];
            bool second = (entry & GRASS_SECOND_BLADE) != 0u;
            Blade b = _Blades[entry & ~GRASS_SECOND_BLADE];

            uint segs = max(_Segments, 1u);
            bool tip = vid >= segs * 2u;
            uint row = tip ? segs : (vid >> 1);
            float side = tip ? 0.0 : ((vid & 1u) ? 1.0 : -1.0);
            float u = (float)row / (float)segs;       // the row's fraction (the LOD morph is in this space)
            float t = GrassTipT(u, _TipBias);         // true arc parameter: taper, colour, AO, wind and the curve use this
        #if defined(_GRASS_STRAW)
            // pendant strips (meadow pass Task 2): the stem's top row is zero-width (the join to the pieces); a row of an
            // unused piece never gets here (BuildBladeAt sends it to GrassStrawUnusedVertex)
            GrassStrawRow sr = GrassStrawRowOf(row, segs);
            if (sr.top) side = 0.0;
        #endif

            // --- far density and LOD (GrassCommon.hlsl), from the first blade's root and the eye CSCull measured from,
            // so the widen, the shrink and the morph agree with the cull's keep and bin for this blade.
            float eyeDist = distance(b.pos, _GrassEye.xyz);
            float pixelWiden = MC_PixelWidenFactor(_PixelFloor.w, eyeDist, _PixelFloor.x, _PixelFloor.y, _PixelFloor.z);
            float widen = GrassFarWiden(eyeDist, _FadeParams.x, _FadeParams.y, pixelWiden);
            float heightScale = GrassFarShrink(GrassKeepHash01(b), widen) * GrassEdgeFade(eyeDist, _FadeParams.x, _FadeParams.y);
            [branch] if (_SnowHere.w > 0.0) heightScale *= SnowBladeEnds(eyeDist, _FadeParams.y, saturate(GrassKeepHash01(b) * widen));
            float morph = GrassLodMorph(eyeDist, _GrassLod.x, _GrassLod.y);
        #if defined(_GRASS_STRAW) || defined(_GRASS_FLOWER)
            float meadowMorph = GrassMeadowMorph(b, eyeDist);   // meadow LOD (Task 6): toward the next level
        #endif

            // snow: what CSCull worked out for the first blade (Snow/SnowGrass.hlsl)
            SnowOnGrass snow = (SnowOnGrass)0;
            [branch] if (_SnowHere.w > 0.0) { snow = SnowOnGrassRead(_BladeSnow[entry & ~GRASS_SECOND_BLADE]); heightScale *= snow.height; }
            float buried = snow.lift * GrassBladeHeight(b);      // m: in a drift the root stands in its surface

            float ao = GrassBladeAO(b);
            float3 up = GrassUnpackOct(b.upOct);
            float3 sideDir = GrassSideDir(up, GrassBladeFacing(b));
            // Short blade's second blade (CSCull, high-LOD distance only): own hash and facing, offset along the first
            // one's sideDir; it shrinks away over the morph band, so at the switch distance only the first is left.
            if (second)
            {
                b = GrassSecondBlade(b);
                b.pos += sideDir * GRASS_SECOND_OFFSET;
                sideDir = GrassSideDir(up, GrassBladeFacing(b));
                heightScale *= 1.0 - morph;
                // the layer's twin variety (thatch v2): its own height, so the two stems differ (w 0: x 1, unchanged)
                heightScale *= 1.0 - _GrassLayer.w * GrassHash01(GrassBladeHash(b) ^ 0x9B05688Cu);
            }
            float3 facingDir = cross(sideDir, up);             // blade face normal at rest
            // The static tilt's own direction (record azimuth: random blended away from the clump centre, + downhill),
            // read after the second-blade swap (its azimuth is turned a little, GrassSecondBlade).
            precise float3 tiltDir = GrassTangentDir(up, GrassBladeTiltAzimuth(b));

            // Record (Task 2): facing, height, width, tilt, bend and side curve come from the scatter (clumps + map).
            float lean = asin(GrassBladeTilt(b)), arch = GrassBladeBend(b); float4 load = float4(0.0, 0.0, 0.0, 1.0);
            [branch] if (_SnowHere.w > 0.0) { float3 d = tiltDir; SnowBends(snow, up, d, lean, arch, load); tiltDir = d; }
            GrassBladeParams bp;
            bp.root = b.pos; [branch] if (buried > 0.0) bp.root.y += buried;
            bp.up = up;
            bp.facingDir = facingDir;
            bp.tiltDir = tiltDir;
            bp.sideDir = sideDir;
            bp.height = GrassBladeHeight(b) * heightScale;
            bp.tilt = lean;   // static lean: the record holds sin(tilt) (CSScatter: lean x tilt01 + slope)
            bp.bend = arch;
            bp.sideCurve = GrassBladeSideCurve(b);
            float width = GrassBladeWidth(b, _BladeSize.y);
        #if defined(_GRASS_STRAW)
            // straws: their own rows (one on each node, the head's rows over its length), from the shape of this record
            GrassStrawShape ss = GrassStrawShapeOf(b, up, tiltDir);
            t = sr.piece ? 1.0 : GrassStrawRowT(row, sr.stemSegs, ss);
            // meadow LOD (fix round 1): a headed stem's head rows keep the 4-row head's profile area at every level and,
            // over the morph, move onto the next strip's head profile at the same t (its 2 rows: the odd rows land on its
            // straight edges), so the ear neither shrinks nor pops at a switch
            g_GrassStrawHeadP = -1.0;
            [branch] if (!sr.piece && ss.top < 1.0 && (_GrassStripLod.w > 0.5 || _GrassStripLod2.w > 0.0))
            {
                uint hC = GrassStrawHeadSegsOf(sr.stemSegs, ss.top);
                uint rS = sr.stemSegs - min(hC, sr.stemSegs - 1u);
                if (row >= rS && row <= sr.stemSegs)
                {
                    float sH = (float)(row - rS) / (float)max(sr.stemSegs - rS, 1u);
                    float pC = GrassStrawHeadNodeP(sH, hC, ss.headShape);
                    float pN = meadowMorph > 0.0 ? GrassStrawHeadNodeP(sH, GrassStrawHeadSegsOf((uint)(_GrassStripLod3.x + 0.5), ss.top), ss.headShape) : pC;
                    g_GrassStrawHeadP = lerp(pC, pN, meadowMorph);
                }
            }
        #endif
        #if defined(_GRASS_FLOWER)
            // flowers: the stem's rows, then the head's lobes (GrassFlowerRowOf)
            GrassFlowerRow fr = GrassFlowerRowOf(row, segs);
            t = fr.t;
        #endif

            // --- wind (WindCommon.hlsl, the WindField). Tip push in blade heights: inside the interaction texture the
            // WindField's underdamped spring, whose rest point is the absolute-speed lean (leanMax x (1 - exp(-U^2/U0^2)),
            // pushed as tan(lean)) + the trample; past it the same lean of this sample directly, blended over 8 m
            // (WindGrassPush). The MotionVectors pass' previous position reads last frame's textures (the Prev variants)
            // and last frame's fine-noise scroll. GrassControlPoints puts the push on p3 fully and p2 half.
            precise float4 ws = prevWind ? WindSamplePrev(b.pos) : WindSample(b.pos);
            precise float windU = length(ws.xz);
            // Layers (Task 2 fix round 1): _GrassLayer.x scales only the steady wind lean; the spring's deviation from it
            // (trample, gust overshoot) stays at full strength, so every character flattens the thatch as fully as the grass.
            precise float3 wind = WindGrassPush(b.pos, up, ws, prevWind) - (1.0 - _GrassLayer.x) * WindGrassLean(ws.xyz, up);
            float wind01 = saturate(windU * _WindGrass.z);

            // --- fine per-blade noise (no texture): ~1.5 m value noise scrolling at 3x the global wind, along the local
            // wind, x the lean fraction 1 - exp(-U^2 / U0^2) (the lean's own U^2 drag curve: 0.06 at 2 m/s, 0.9 at
            // 12 m/s, so calm air adds almost nothing): chaos finer than the 1.25 m wind texels hold.
            precise float fineN = WindFineNoise(b.pos.xz, prevWind ? _WindFinePrev : _WindFine);
            precise float3 windDir = windU > 1e-4 ? ws.xyz / windU : float3(0.0, 0.0, 0.0);
            precise float leanFrac = 1.0 - exp(-(windU * windU) * _WindGrass.y);
            precise float3 fine = (windDir - up * dot(windDir, up)) * (fineN * _WindFine.y * leanFrac);
            wind += fine * _GrassLayer.x;   // the layer's wind scale (the thatch sways less under the same WindField)

            float hash01 = GrassHash01(GrassBladeHash(b) ^ 0x2C1B3C6Du);
            GrassSway sw;
            sw.time = windTime;
            sw.hashBob = hash01;
            sw.hashFlut = GrassHash01(GrassBladeHash(b) ^ 0x6A09E667u);
            sw.wind01 = wind01;
            sw.gust = ws.w;
            [branch] if (_SnowHere.w > 0.0)
            {
                wind = wind * load.w + load.xyz; sw.wind01 *= load.w; sw.gust *= load.w;
                if (snow.stiff > 0.5) sw.time = 0.0;
            }
            // Far blades widen by the same factor CSCull thinned them by (3-of-4 thinning or pixel floor, the larger).
            float halfWidth = 0.5 * width * widen;

            precise float3 posWS;
            float3 faceN, acrossN;
        #if defined(_GRASS_STRAW)
            float3 strawN;
            [branch] if (sr.piece)
            {
                // meadow LOD (Task 6): a low / far strip's piece slot stands for an evenly spaced full piece, widened by
                // sqrt(full / kept); toward the next level it widens to that level's share or narrows away if dropped there
                uint kindP = min(GrassBladeType(b), (uint)GRASS_MAX_TYPES - 1u);
                uint nKind = (uint)clamp(_GrassKindPendant[kindP].x, 0.0, (float)GRASS_STRAW_PIECES_MAX);
                uint fullRoom = _GrassStripLod.w > 0.5 ? (uint)(_GrassStripLod2.x + 0.5) : sr.pieces;
                uint nf = max(min(nKind, fullRoom), 1u);
                uint nUse = max(min(nf, sr.pieces), 1u);
                uint idx = GrassStrawLodPiece(sr.idx, nUse, nf);
                float wCur = sqrt((float)nf / (float)nUse);
                float wNext = wCur, rowM = 0.0;
                [branch] if (meadowMorph > 0.0)
                {
                    uint nNext = min(nf, (uint)(_GrassStripLod2.y + 0.5));
                    wNext = GrassStrawLodKept(idx, nNext, nf) ? sqrt((float)nf / (float)max(nNext, 1u)) : 0.0;
                    rowM = (sr.rows == GRASS_STRAW_PIECE_SEGS && _GrassStripLod2.z < 4.0) ? meadowMorph : 0.0;
                }
                GrassStrawPiecePoint(bp, ss, kindP, GrassBladeHash(b), wind, sw,
                                     heightScale, widen, eyeDist, idx, sr.k, fullRoom, side, lerp(wCur, wNext, meadowMorph), rowM,
                                     posWS, faceN, acrossN, strawN);
            }
            else
                GrassStrawPoint(bp, ss, wind, sw, halfWidth, t, side, posWS, faceN, acrossN, strawN);
        #elif defined(_GRASS_FLOWER)
            float3 flowerN;
            GrassFlowerPt fp;
            g_GrassHeadWiden = sqrt(widen);   // weed leaves cap their share of it (GrassWeedPoint)
            // meadow LOD (Task 6): the lobe a low / far strip's row draws and its widths
            GrassFlowerLodLobe(min(GrassBladeType(b), (uint)GRASS_MAX_TYPES - 1u), GrassBladeHash(b), meadowMorph, fr);
            GrassFlowerPoint(bp, min(GrassBladeType(b), (uint)GRASS_MAX_TYPES - 1u), GrassBladeHash(b), wind, sw, halfWidth,
                             heightScale * sqrt(widen), eyeDist, fr, side, posWS, faceN, acrossN, flowerN, fp);
        #else
            GrassBladePoint(bp, wind, sw, halfWidth, t, side, posWS, faceN, acrossN);
        #endif

            // LOD morph (high draw only, _GrassLod.z): over the last morphRange metres the 7-segment vertex slides onto
            // the 3-segment blade's straight edge (its rows sit at GrassTipT(k / 3), the same mapping) at the same t, so at
            // the switch distance it IS the low blade.
        #if !defined(_GRASS_STRAW) && !defined(_GRASS_FLOWER)   // straws and flowers draw every row at their own t (no morph;
                                                                 // their layers keep one LOD to fadeEnd)
            [branch] if (_GrassLod.z > 0.5 && morph > 0.0)
            {
                float lt = u * (float)GRASS_LOW_SEGMENTS;
                float k = min(floor(lt), (float)GRASS_LOW_SEGMENTS - 1.0);
                float kt1 = k + 1.0;
                float tA = GrassTipT(k / (float)GRASS_LOW_SEGMENTS, _TipBias);
                float tB = GrassTipT(kt1 / (float)GRASS_LOW_SEGMENTS, _TipBias);
                float f = (t - tA) / max(tB - tA, 1e-5);
                float side1 = kt1 >= (float)GRASS_LOW_SEGMENTS ? 0.0 : side;   // the low blade's tip row has one vertex
                precise float3 lowA, lowB;
                float3 fA, cA, fB, cB;
                GrassBladePoint(bp, wind, sw, halfWidth, tA, side, lowA, fA, cA);
                GrassBladePoint(bp, wind, sw, halfWidth, tB, side1, lowB, fB, cB);
                precise float3 lowP = lerp(lowA, lowB, f);
                posWS = lerp(posWS, lowP, morph);
                faceN = lerp(faceN, lerp(fA, fB, f), morph);
                acrossN = lerp(acrossN, lerp(cA, cB, f), morph);
            }
        #endif

            // Colours were biome-blended when the blade was scattered. The
            // record holds them in sRGB, as authored (Biome.grassColorBase/Tip
            // reach the compute through SetVectorArray, which never converts):
            // decoded here, once. Not on the C# side: 5/6/5-bit LINEAR colour
            // would crush dark greens (sRGB 0.06 -> linear 0.005 -> 0 of 31).
            half3 base = (half3)MC_SrgbToLinear(GrassUnpack565(b.colors & 0xFFFFu));
            half3 tipC = (half3)MC_SrgbToLinear(GrassUnpack565(b.colors >> 16));
            half tint = (half)lerp(0.88, 1.12, GrassHash01(GrassBladeHash(b) ^ 0x51ED270Bu));

            BladeVertex o;
            o.posWS = posWS;
            o.normalWS = normalize(faceN + acrossN);
            o.faceN = faceN;
            o.acrossN = acrossN;
            o.up = up;
            o.restFacing = facingDir;
            o.side = (half)side;
            // Layer colour (thatch v2): the green tint, per blade turned toward olive by up to _GrassLayer.z; a fraction
            // _GrassLayerDry.a of the blades (hash) is dry straw instead, by a per-blade amount 0.6 .. 1 (the tip-yellow
            // ramp only partly carries over: the dry target runs it on the straw colours, which already sit close to its dry
            // yellow). Main layer: z 0 (tint x exactly 1) and a 0 (never dry), the same albedo as before.
            uint lh = GrassBladeHash(b);
            half olive = (half)(_GrassLayer.z * GrassHash01(lh ^ 0x3C6EF372u));
            half3 layerTint = (half3)_GrassLayerTint.rgb * lerp((half3)1.0, GRASS_LAYER_OLIVE, olive);
            half3 albedo = GrassBladeAlbedo(base, tipC, (half)t) * tint * layerTint;
            half3 meanAlbedo = GrassFarMeanAlbedo(base, tipC) * layerTint;
            [branch] if (GrassHash01(lh ^ 0xA54FF53Au) < _GrassLayerDry.a)
            {
                half3 straw = (half3)_GrassLayerDry.rgb;
                half3 dryBase = straw * 0.62h, dryTip = straw * 1.12h;   // darker root, paler bleached tip
                half k = (half)lerp(0.6, 1.0, GrassHash01(lh ^ 0x510E527Fu));
                albedo = lerp(albedo, GrassBladeAlbedo(dryBase, dryTip, (half)t) * tint, k);
                meanAlbedo = lerp(meanAlbedo, GrassFarMeanAlbedo(dryBase, dryTip), k);
            }
        #if defined(_GRASS_STRAW)
            // Straw colour: the record's stem colour, darker toward the root and at the nodes, into the head colour over
            // the head (headless: toward the bleached tip over the top half); the per-blade tint and the layer tint.
            {
                half rootK = (half)lerp(1.0 - _GrassStrawNode.z, 1.0, saturate(t / 0.35));
                bool headed = ss.top < 1.0;
                half headM = headed ? (half)smoothstep(ss.top - 0.015, ss.top + 0.02, t) : 0.0h;
                half tipM = headed ? headM : (half)(0.6 * smoothstep(0.55, 1.0, t));
                albedo = lerp(base * rootK, tipC, tipM) * tint * layerTint;   // node rings: per pixel (Forward)
                meanAlbedo = lerp(base * 0.92h, tipC, headed ? 0.15h : 0.2h) * layerTint;
                uint kind = min(GrassBladeType(b), (uint)GRASS_MAX_TYPES - 1u);
                float4 kh = _GrassKindHead[kind];
                o.strawLook = float4(lerp(_GrassStraw.w, kh.x, (float)headM), lerp(1.0, kh.y, (float)headM), ss.nodeA, ss.nodeB);
                [branch] if (sr.piece)
                {
                    // a piece: the pedicel in the stem colour, the body in the head colour, the head's look
                    half bodyK = sr.k >= 2u ? 1.0h : (sr.k == 1u ? 0.3h : 0.0h);
                    albedo = lerp(base * 1.05h, tipC, bodyK) * tint * layerTint;
                    meanAlbedo = lerp(base, tipC, 0.75h) * layerTint;
                    o.strawLook = float4(lerp(_GrassStraw.w, kh.x, (float)bodyK), lerp(1.0, kh.y, (float)bodyK), ss.nodeA, ss.nodeB);
                }
                o.normalWS = strawN;     // the strip faces the camera (the light in the ShadowCaster): bias along it
                o.restFacing = strawN;
            }
        #endif
        #if defined(_GRASS_FLOWER)
            // Flower colour: the stem's (record base), the petals' (record tip) toward the kind's centre and accent colours
            // by the lobe's weights; heads take half the per-blade tint. Smoothness and translucency per part.
            {
                uint kind = min(GrassBladeType(b), (uint)GRASS_MAX_TYPES - 1u);
                half3 centreC = (half3)MC_SrgbToLinear(_GrassFlowerCentre[kind].rgb);
                half3 accentC = (half3)MC_SrgbToLinear(_GrassFlowerAccent[kind].rgb);
                half3 c = lerp(tipC, centreC, (half)saturate(fp.centre));
                c = lerp(c, accentC, (half)saturate(fp.accent));
                c = lerp(c, base * (fr.head ? 1.05h : 1.0h), (half)saturate(fp.stem));
                c *= fr.head ? lerp(1.0h, tint, 0.5h) : tint;
                c *= 1.0h - (half)fp.shade;   // weed leaves (0 for every flower part)
                albedo = c * layerTint;
                meanAlbedo = (fr.head ? c : base) * layerTint;
                float4 fk2 = _GrassFlowerKind2[kind];
                float smooth = lerp(lerp(fk2.x, 0.3, saturate(fp.centre)), _GrassFlower3.y, saturate(fp.stem));
                float trans = lerp(lerp(fk2.y, 0.5 * fk2.y, saturate(fp.centre)), 0.6, saturate(fp.stem));
                // w: 0 stem, 1 head part, 1 + ribs a ribbed weed leaf (meadow pass Task 4)
                o.flowerLook = float4(smooth, trans, fr.head ? fp.sided : 0.0, fr.head ? 1.0 + fp.ribs : 0.0);
                o.normalWS = flowerN;   // stems face the camera (the light in the ShadowCaster): bias along it
                o.restFacing = flowerN;
            }
        #endif
            o.albedo = albedo;
            o.t = (half)t;
            o.still = float3(b.pos.x, (float)o.t * bp.height, b.pos.z);
            o.ao = (half)ao;
            o.meanAlbedo = meanAlbedo;
            o.snow = (half)(snow.stiff - snow.trod);
            o.far = (half)smoothstep(_FadeParams.x, _FadeParams.y, eyeDist);
            return o;
        }

    #if defined(_GRASS_STRAW)
        // Straws: a row of an unused pendant piece (a kind without pieces, or past its count) goes straight to the root
        // (GrassStrawUnusedVertex: zero area, nothing else computed); every other row is BuildBladeCore's.
        BladeVertex BuildBladeAt(uint vid, uint iid, float windTime, bool prevWind)
        {
            Blade b = _Blades[_VisibleBlades[_LodOffset + iid] & ~GRASS_SECOND_BLADE];
            uint segs = max(_Segments, 1u);
            GrassStrawRow sr = GrassStrawRowOf(vid >= segs * 2u ? segs : (vid >> 1), segs);
            uint pieces = (uint)clamp(_GrassKindPendant[min(GrassBladeType(b), (uint)GRASS_MAX_TYPES - 1u)].x, 0.0, (float)GRASS_STRAW_PIECES_MAX);
            // meadow LOD (Task 6): a low / far strip draws at most the kind's pieces of the full strip's room
            uint fullRoom = _GrassStripLod.w > 0.5 ? (uint)(_GrassStripLod2.x + 0.5) : sr.pieces;
            BladeVertex o;
            [branch] if (sr.piece && sr.idx >= min(min(pieces, fullRoom), sr.pieces))
                o = GrassStrawUnusedVertex(b);
            else
                o = BuildBladeCore(vid, iid, windTime, prevWind);
            return o;
        }
    #else
        BladeVertex BuildBladeAt(uint vid, uint iid, float windTime, bool prevWind) { return BuildBladeCore(vid, iid, windTime, prevWind); }
    #endif

        BladeVertex BuildBlade(uint vid, uint iid) { return BuildBladeAt(vid, iid, _WindSwayTime.x, false); }
        ENDHLSL

        Pass
        {
            Name "Forward"
            Tags { "LightMode" = "UniversalForward" }

            HLSLPROGRAM
            #pragma target 4.5
            #pragma shader_feature_local _ _GRASS_STRAW _GRASS_FLOWER
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile_fragment _ _SHADOWS_SOFT
            #pragma dynamic_branch _ FOG_LINEAR FOG_EXP FOG_EXP2
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "Sky/SkyShadow.hlsl"
            #include "Sky/SkyWet.hlsl"

            TEXTURE2D(_GrassVeinTex);  SAMPLER(sampler_GrassVeinTex);
            TEXTURE2D(_GrassGlossTex); SAMPLER(sampler_GrassGlossTex);

            #define GRASS_SPEC_F0 0.045       // waxy leaf cuticle reflectance at normal incidence (Schlick Fresnel base)
            #define GRASS_TIP_GLOSS_ROOT 0.75  // smoothness x lerp(root, tip, t): the gloss rises toward the tip (GoT)
            #define GRASS_TIP_GLOSS_TIP 1.1
            #define GRASS_SMOOTH_MAX 0.9       // the tip ramp never makes a mirror (and keeps the spec AA in range)
            #define GRASS_FAR_ROUGH 0.5        // far: roughness -> 0.5 by the fade end (the far normal is ~constant, so the
                                               // spec AA sees no variance: without this the far field is a mirror stripe)
            #define GRASS_SPEC_CAP 16.0        // spec (x the light colour) never above 16: a glint of 16x the sun is white
                                               // after tonemapping anyway; above it only feeds bloom/TAA fireflies, and the
                                               // GGX peak (~5e4 at nh = 1) must not reach half (65504 x an HDR sun = inf)
            #define GRASS_SPEC_FAR_DROP 0.3    // spec x (1 - 0.3 far): GoT reduces gloss with distance, it keeps the sheen

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float4 posU : TEXCOORD0;      // xyz world position, w across the width (0 edge .. 0.5 centre .. 1 edge)
                float4 faceNFar : TEXCOORD1;  // xyz rounded normal's face part, w far (0 near .. 1 at the fade end)
                float3 acrossN : TEXCOORD2;   // rounded normal's across part
                half3 up : TEXCOORD3;         // terrain up: the far blend's clump normal
                half4 color : COLOR;          // rgb albedo without the texture terms, a = t
                half4 misc : TEXCOORD4;       // x ao, y fog, z far flatten (0..1), w BladeVertex.snow
                half3 meanAlbedo : TEXCOORD5; // the far-flatten colour before the texture terms
                float3 still : TEXCOORD7;     // BladeVertex.still
            #if defined(_GRASS_STRAW)
                float4 strawLook : TEXCOORD6; // x smoothness, y translucency multiplier, zw t of the nodes
            #endif
            #if defined(_GRASS_FLOWER)
                float4 flowerLook : TEXCOORD6; // x smoothness, y translucency multiplier, z two-sided flat part, w head
            #endif
            };

            Varyings Vert(uint vid : SV_VertexID, uint iid : SV_InstanceID)
            {
                BladeVertex b = BuildBlade(vid, iid);
                Varyings o;
                precise float4 pcs = TransformWorldToHClip(b.posWS); o.positionCS = pcs;
                o.posU = float4(b.posWS, b.side * 0.5 + 0.5);
                o.faceNFar = float4(b.faceN, b.far);
                o.acrossN = b.acrossN;
                o.up = (half3)b.up;
                o.color = half4(b.albedo, b.t);
                o.misc = half4(b.ao, ComputeFogFactor(o.positionCS.z), b.far * _FarFlatten, b.snow);
                o.meanAlbedo = b.meanAlbedo; o.still = b.still;
            #if defined(_GRASS_STRAW)
                o.strawLook = b.strawLook;
            #endif
            #if defined(_GRASS_FLOWER)
                o.flowerLook = b.flowerLook;
            #endif
                return o;
            }

            half4 Frag(Varyings i, bool isFront : SV_IsFrontFace) : SV_Target
            {
                float3 posWS = i.posU.xyz;
                float u = i.posU.w;
            #if defined(_GRASS_STRAW)
                isFront = true;   // the strip always faces the camera and its normals already face it
            #endif
            #if defined(_GRASS_FLOWER)
                // stems face the camera and ball heads have radial normals: never mirrored; a flat petal shows the side
                // its normal faces from the camera (per pixel: the lobes' winding is not consistent)
                isFront = i.flowerLook.z < 0.5 || dot(i.faceNFar.xyz, _WorldSpaceCameraPos - posWS) >= 0.0;
            #endif
            #if defined(_GRASS_STRAW)
                float3 tubeF, tubeC;
                GrassStrawTubeParts(normalize(i.faceNFar.xyz), normalize(i.acrossN), i.posU.w, tubeF, tubeC);
                float3 nS = GrassShadingNormal(tubeF, tubeC, i.up, i.faceNFar.w, isFront);
            #else
                float3 nS = GrassShadingNormal(i.faceNFar.xyz, i.acrossN, i.up, i.faceNFar.w, isFront);
            #endif
                // Spec normal: the shading normal leaned toward the clump/terrain normal (up) by _SpecNormalUp, so an
                // upright blade (rounded normal near horizontal) can reach the sun's half-vector; diffuse keeps nS.
                float3 nSpec = normalize(lerp(nS, (float3)i.up, (float)_SpecNormalUp));
                float specVar = MC_NormalVariance(nSpec);   // before any branch: derivatives
                half3 n = (half3)nS;
                half farFlat = i.misc.z;
                half t = i.color.a;
                half tShade = lerp(t, 0.6h, farFlat);   // far: the root-to-tip shading flattens to its mean

                // --- albedo: the blade colour x the world colour map x the vein strip (mean-normalised; it flattens
                // to 1 far away), then toward the far-flatten target.
                half3 colourMul = GrassFarColourMul(posWS);
                half vein = SAMPLE_TEXTURE2D(_GrassVeinTex, sampler_GrassVeinTex, float2(u, 0.5)).r;
                half veinMean = SAMPLE_TEXTURE2D_LOD(_GrassVeinTex, sampler_GrassVeinTex, float2(0.5, 0.5), 8.0).r;   // 1x1 mip
                vein = lerp(vein / max(veinMean, 0.05h), 1.0h, farFlat);
            #if defined(_GRASS_STRAW)
                // a round stem has no leaf veins across it; its nodes are darker rings (per pixel from t)
                vein = (half)(1.0 - _GrassStrawNode.y * saturate(GrassStrawNodeRing((float)i.color.a, i.strawLook.zw)));
            #endif
            #if defined(_GRASS_FLOWER)
                vein = 1.0h;   // no leaf veins; the heads keep their own colours (no world colour map on them)
                colourMul = lerp(colourMul, (half3)1.0, (half)saturate(i.flowerLook.w));
                // weed leaves (meadow pass Task 4): flowerLook.w - 1 paler veins (a midrib; 3 / 5 / 7 parallel ones), from u
                // across the strip, so they converge at the leaf's ends as real parallel veins do; anti-aliased by the
                // screen-space rate of u (no branch before it), gone with the far flatten
                {
                    float ribN = (float)i.flowerLook.w - 1.0;
                    float ribX = abs(u - 0.5) * 2.0;
                    float ribAA = fwidth(ribX);
                    float rib = ribN > 0.5 ? GrassWeedRibs(ribX, ribAA, ribN) : 0.0;
                    vein = (half)(1.0 + 0.22 * rib * saturate(1.0 - 3.0 * ribAA) * (1.0 - (float)farFlat));
                }
            #endif
                half gloss = SAMPLE_TEXTURE2D(_GrassGlossTex, sampler_GrassGlossTex, float2(u, 0.5)).r;
            #if defined(_GRASS_FLOWER)
                // heads keep their own colour far away too: no world colour map in their far target
                half3 farTarget = lerp(GrassFarFlattenTarget(posWS, i.meanAlbedo), i.meanAlbedo, (half)saturate(i.flowerLook.w));
                half3 albedo = lerp(i.color.rgb * colourMul * vein, farTarget, farFlat);
            #else
                half3 albedo = lerp(i.color.rgb * colourMul * vein, GrassFarFlattenTarget(posWS, i.meanAlbedo), farFlat);
            #endif

                float4 shadowCoord = TransformWorldToShadowCoord(posWS);
            #if defined(_MAIN_LIGHT_SHADOWS_SCREEN)
                Light L = GetMainLight(shadowCoord);
            #else
                // URP returns 1.0 beyond the shadow distance only after the soft filter (BEYOND_SHADOW_FAR,
                // same coord): test first, identical output (as SandTerrain.shader)
                Light L = GetMainLight();
                [branch] if (!(BEYOND_SHADOW_FAR(shadowCoord)))
                    L.shadowAttenuation = MainLightRealtimeShadow(shadowCoord);   // = GetMainLight(shadowCoord)
            #endif
                L.color *= SkySunShadow(posWS);
                SkyWet rain = SkyWetEven(posWS, (float3)i.up);
                [branch] if (rain.snow > 0.0)
                {
                    // a frozen one is pale all over
                    float cm = SkySnowDepth(posWS), x = saturate(0.09 * cm);
                    rain.snow = SnowBladeWhite(cm, rain.snow, t);
                    // a trodden one has lost much of it and has crumbs pressed into it, else it lies there as if cut out
                    [branch] if (i.misc.w < 0.0h) rain.snow = lerp(rain.snow, saturate(5.0 * x) * (0.30 + 0.60 * smoothstep(0.40, 0.62, SkySnowGrain(posWS, distance(_WorldSpaceCameraPos, posWS)).y)), saturate(-i.misc.w));
                    rain.snow = max(rain.snow, 0.80 * saturate(i.misc.w) * (0.7 + 0.3 * t));
                    [branch] if (_SandOn.x > 0.0) rain.snow = max(rain.snow, _SandOn.x * saturate(2.0 * i.misc.w) * lerp(0.85, 0.15, smoothstep(0.1, 0.8, t)));     // beside a drift of sand: dusty from below
                    n = (half3)normalize(lerp(nS, (float3)i.up, 0.65 * rain.snow));      // what lies on it faces the sky
                }
                SkyWetAlbedo(rain, 0.3, albedo);
                rain.film *= 1.0 - 0.5 * i.faceNFar.w;
                // Beyond shadowDistance no blade casts (Task 7), so the far field would read brighter than the near one,
                // which the blades shadow themselves: a cheap fake, the sun dimmed toward the root by up to
                // _GrassShadow.z x (1 - t), faded in over the casters' own cutoff band. Multiplies the terrain's real
                // shadow the blade stands in (already in shadowAttenuation).
                half fakeW = (half)(_GrassShadow.z * smoothstep(_GrassShadow.x - _GrassShadow.y, _GrassShadow.x, distance(posWS, _GrassEye.xyz)));
                L.shadowAttenuation *= 1.0h - fakeW * (1.0h - tShade);
                half3 V = (half3)normalize(_WorldSpaceCameraPos - posWS);
                half3 Ld = (half3)L.direction;

                half ndl = dot(n, Ld);
                half diffuse = saturate((ndl + _Wrap) / (1.0h + _Wrap));
                diffuse = max(diffuse, _AmbientFloor);
                half3 sun = L.color * (L.shadowAttenuation * diffuse);

                // --- AO: constant root darkening (its gradient flattens with the far flatten, tShade) x baked AO.
                half occ = lerp(1.0h - _RootDarken, 1.0h, tShade) * lerp(0.6h, 1.0h, i.misc.x);

                // --- translucency: thin blades glow when the sun is behind them, more toward the tip, less where
                // occluded; warm-tinted (the light comes through chlorophyll). Fades with the far flatten (shine).
                half shine = 1.0h - farFlat;   // sub-pixel blades far away: no tip glow
                half back = pow(saturate(dot(V, -Ld)), 4.0h);
                half3 trans = back * _Translucency * (0.3h + 0.7h * tShade) * occ * half3(1.0h, 0.95h, 0.55h)
                            * (L.shadowAttenuation * shine);
            #if defined(_GRASS_STRAW)
                trans *= i.strawLook.y;   // the head's own (a foxtail glows back-lit)
            #endif
            #if defined(_GRASS_FLOWER)
                trans *= i.flowerLook.y;  // thin petals glow back-lit
            #endif
                sun += L.color * trans;

                // --- specular (GoT "very glossy"): GGX (URP's minimal-roughness D x V approximation) on the spec normal,
                // smoothness = the gloss strip (0.85 vein .. 0.55 edges) x lerp(0.75, 1.1, t) toward the tip,
                // widened by the specular AA (alpha^2 + normal variance); Schlick Fresnel from F0 0.045. White light
                // only (never tints the albedo). Far: x (1 - 0.3 far), the field-wide sheen stays to the fade end.
                float smoothness = min((float)gloss * lerp(GRASS_TIP_GLOSS_ROOT, GRASS_TIP_GLOSS_TIP, (float)t), GRASS_SMOOTH_MAX);
            #if defined(_GRASS_STRAW)
                // straw is glossy along its whole length (the tube's normals make the highlight a narrow stripe); the
                // head has its own
                smoothness = min((float)i.strawLook.x, GRASS_SMOOTH_MAX);
            #endif
            #if defined(_GRASS_FLOWER)
                smoothness = min((float)i.flowerLook.x, GRASS_SMOOTH_MAX);   // petals low, buttercups glossy (per kind)
            #endif
                float farS = saturate(i.faceNFar.w);
                float rough = lerp(1.0 - smoothness, GRASS_FAR_ROUGH, farS);   // perceptual; alpha = rough^2, alpha^2 = rough^4
                float a2 = MC_SpecAAAlpha2(rough * rough * rough * rough, specVar);
                float3 H = normalize((float3)Ld + (float3)V);
                float nh = saturate(dot(nSpec, H));
                float lh = saturate(dot((float3)Ld, H));
                float d = nh * nh * (a2 - 1.0) + 1.00001;
                float ggx = a2 / ((d * d) * max(0.1, lh * lh) * (sqrt(a2) * 4.0 + 2.0));
                float fl = 1.0 - lh;
                float fresnel = GRASS_SPEC_F0 + (1.0 - GRASS_SPEC_F0) * ((fl * fl) * (fl * fl) * fl);
                float specFar = 1.0 - GRASS_SPEC_FAR_DROP * farS;
                // float until capped: the raw peak overflows half
                float spec = min(ggx * fresnel * saturate(dot(nSpec, (float3)Ld)) * specFar, GRASS_SPEC_CAP)
                           * (float)_Specular * _GrassLayer.y * (float)L.shadowAttenuation;
                half3 specRGB = (half3)((float3)L.color * spec);

                half3 ambient = SampleSH(n) * occ;

                half3 rgb = albedo * (sun * lerp(0.75h, 1.0h, occ) + ambient) + specRGB;
            #if defined(_GRASS_FLOWER)
                rain.snow = 0.0;      // no glitter on petals: all of one is the same way along the stem
            #else
                rain.still = i.still + float3(-0.56, 0.0, 0.83) * (0.012 * (u - 0.5));
            #endif
                SkyWetFilm(rain, rgb, posWS, nSpec, (float3)i.up, (float3)Ld, L.color * (0.5 * L.shadowAttenuation), 0.6 * occ, specVar);
                rgb = MixFog(rgb, i.misc.y);
                return half4(rgb, 1.0h);
            }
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
            #pragma shader_feature_local _ _GRASS_STRAW _GRASS_FLOWER
            #pragma vertex ShadowVert
            #pragma fragment ShadowFrag
            #pragma multi_compile_vertex _ _CASTING_PUNCTUAL_LIGHT_SHADOW
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Shadows.hlsl"

            float3 _LightDirection;
            float3 _LightPosition;

            struct Varyings { float4 positionCS : SV_POSITION; };

            Varyings ShadowVert(uint vid : SV_VertexID, uint iid : SV_InstanceID)
            {
                // GrassSystem's shadow bin only (ShadowsOnly, 3 segments, no morph; short blades as the same twins as
                // bin 1): the same BuildBlade chain as every other pass, so the caster is the drawn blade up to the
                // 7-vs-3-segment chord near the camera, which the offset below covers.
            #if defined(_GRASS_STRAW)
                // straws face the light here, so a stem casts its full width
                #if _CASTING_PUNCTUAL_LIGHT_SHADOW
                g_GrassFaceDir = float4(_LightPosition, 2.0);
                #else
                g_GrassFaceDir = float4(_LightDirection, 1.0);
                #endif
                g_GrassMinHalfWidth = 0.5 * _GrassStrawNode.w;
            #endif
            #if defined(_GRASS_FLOWER)
                // stems and pedicels face the light here; heads keep their own facing
                #if _CASTING_PUNCTUAL_LIGHT_SHADOW
                g_GrassFaceDir = float4(_LightPosition, 2.0);
                #else
                g_GrassFaceDir = float4(_LightDirection, 1.0);
                #endif
                g_GrassMinHalfWidth = 0.5 * _GrassFlower3.w;
            #endif
                BladeVertex b = BuildBlade(vid, iid);
            #if _CASTING_PUNCTUAL_LIGHT_SHADOW
                float3 lightDir = normalize(_LightPosition - b.posWS);
            #else
                float3 lightDir = _LightDirection;
            #endif
                // Self-shadow acne on a double-sided strip: URP's normal bias moves the caster along -normal, which is
                // away from the light only for the normal facing the light, so flip it to face the light (the full
                // normal bias then lands at grazing angles, where acne starts); then push the caster a further
                // _GrassShadow.w metres away from the light (chord + sway mismatch; shadowDepthOffset).
                // The flip is decided once per blade, from its rest face normal: per vertex, the rounded normal's two
                // edges flip differently at grazing light and the bias would narrow / widen the blade by 2x the bias.
                float3 nL = dot(b.restFacing, lightDir) < 0.0 ? -b.normalWS : b.normalWS;
                float3 casterWS = b.posWS - lightDir * _GrassShadow.w;
                float4 positionCS = TransformWorldToHClip(ApplyShadowBias(casterWS, nL, lightDir));
            #if UNITY_REVERSED_Z
                positionCS.z = min(positionCS.z, UNITY_NEAR_CLIP_VALUE);
            #else
                positionCS.z = max(positionCS.z, UNITY_NEAR_CLIP_VALUE);
            #endif
                Varyings o;
                o.positionCS = positionCS;
                return o;
            }

            half4 ShadowFrag(Varyings i) : SV_Target { return 0; }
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
            #pragma shader_feature_local _ _GRASS_STRAW _GRASS_FLOWER
            #pragma vertex DepthVert
            #pragma fragment DepthFrag

            struct Varyings { float4 positionCS : SV_POSITION; };

            Varyings DepthVert(uint vid : SV_VertexID, uint iid : SV_InstanceID)
            {
                BladeVertex b = BuildBlade(vid, iid);
                Varyings o;
                precise float4 pcs = TransformWorldToHClip(b.posWS); o.positionCS = pcs;
                return o;
            }

            half DepthFrag(Varyings i) : SV_Target { return 0; }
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
            #pragma shader_feature_local _ _GRASS_STRAW _GRASS_FLOWER
            #pragma vertex DepthNormalsVert
            #pragma fragment DepthNormalsFrag
            #pragma multi_compile_fragment _ _GBUFFER_NORMALS_OCT
            #include "DepthNormalsOut.hlsl"

            // The same shading normal as the Forward pass (mirrored on the back face, blended to up far away).
            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float4 faceNFar : TEXCOORD0;   // xyz rounded normal's face part, w far
                float3 acrossN : TEXCOORD1;
                float3 up : TEXCOORD2;
            #if defined(_GRASS_STRAW)
                float side01 : TEXCOORD3;      // across the strip, 0 .. 1 (the tube normal)
            #endif
            #if defined(_GRASS_FLOWER)
                float4 posSided : TEXCOORD3;   // xyz world position, w two-sided flat part (as the Forward pass)
            #endif
            };

            Varyings DepthNormalsVert(uint vid : SV_VertexID, uint iid : SV_InstanceID)
            {
                BladeVertex b = BuildBlade(vid, iid);
                Varyings o;
                precise float4 pcs = TransformWorldToHClip(b.posWS); o.positionCS = pcs;
                o.faceNFar = float4(b.faceN, b.far);
                o.acrossN = b.acrossN;
                o.up = b.up;
            #if defined(_GRASS_STRAW)
                o.side01 = b.side * 0.5 + 0.5;
            #endif
            #if defined(_GRASS_FLOWER)
                o.posSided = float4(b.posWS, b.flowerLook.z);
            #endif
                return o;
            }

            half4 DepthNormalsFrag(Varyings i, bool isFront : SV_IsFrontFace) : SV_Target
            {
            #if defined(_GRASS_STRAW)
                isFront = true;   // as the Forward pass
            #endif
            #if defined(_GRASS_FLOWER)
                isFront = i.posSided.w < 0.5 || dot(i.faceNFar.xyz, _WorldSpaceCameraPos - i.posSided.xyz) >= 0.0;   // as the Forward pass
            #endif
            #if defined(_GRASS_STRAW)
                float3 tubeF, tubeC;
                GrassStrawTubeParts(normalize(i.faceNFar.xyz), normalize(i.acrossN), i.side01, tubeF, tubeC);
                return MC_DepthNormalsOut(GrassShadingNormal(tubeF, tubeC, i.up, i.faceNFar.w, isFront));
            #else
                return MC_DepthNormalsOut(GrassShadingNormal(i.faceNFar.xyz, i.acrossN, i.up, i.faceNFar.w, isFront));
            #endif
            }
            ENDHLSL
        }

        // TAA motion: the blade this frame and at last frame's wind time, both through the non-jittered matrices.
        // GrassSystem draws with motionVectorMode Object and the SubShader's AlwaysRenderMotionVectors tag, so URP
        // runs this pass every frame (the draw's own matrix never moves). Last frame's camera-dependent widening and
        // trample are approximated by this frame's (sub-centimetre).
        Pass
        {
            Name "MotionVectors"
            Tags { "LightMode" = "MotionVectors" }
            ColorMask RG
            // marks the motion depth buffer for GrassSoft.shader (grass); no one else uses that buffer's stencil
            Stencil { Ref 64 WriteMask 96 Pass Replace }

            HLSLPROGRAM
            #pragma target 4.5
            #pragma shader_feature_local _ _GRASS_STRAW _GRASS_FLOWER
            #pragma vertex MotionVert
            #pragma fragment MotionFrag

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float4 curCS : TEXCOORD0;
                float4 prevCS : TEXCOORD1;
            };

            Varyings MotionVert(uint vid : SV_VertexID, uint iid : SV_InstanceID)
            {
                BladeVertex b = BuildBladeAt(vid, iid, _WindSwayTime.x, false);
                BladeVertex p = BuildBladeAt(vid, iid, _WindSwayTime.y, true);
                Varyings o;
                precise float4 pcs = TransformWorldToHClip(b.posWS); o.positionCS = pcs;
                o.curCS = mul(_NonJitteredViewProjMatrix, float4(b.posWS, 1.0));
                o.prevCS = mul(_PrevViewProjMatrix, float4(p.posWS, 1.0));
                return o;
            }

            float4 MotionFrag(Varyings i) : SV_Target { return float4(MC_MotionVector(i.curCS, i.prevCS), 0.0, 0.0); }
            ENDHLSL
        }

        // Unlit albedo, for TerrainGrassColourSpaceTests only. The LightMode
        // tag is one no URP renderer draws, so it never runs in a frame; the
        // test selects it by name and reads back BuildBlade's linear albedo:
        // biome decode + t^0.8 + tip yellow + tint, WITHOUT the Forward pass'
        // texture terms (colour map, vein), so it checks the biome decode.
        Pass
        {
            Name "AlbedoDebug"
            Tags { "LightMode" = "MarchingCubesAlbedoDebug" }
            ZWrite Off
            ZTest Always

            HLSLPROGRAM
            #pragma target 4.5
            #pragma shader_feature_local _ _GRASS_STRAW _GRASS_FLOWER
            #pragma vertex AlbedoVert
            #pragma fragment AlbedoFrag

            struct Varyings { float4 positionCS : SV_POSITION; float3 albedo : TEXCOORD0; };

            Varyings AlbedoVert(uint vid : SV_VertexID, uint iid : SV_InstanceID)
            {
                BladeVertex b = BuildBlade(vid, iid);
                Varyings o;
                precise float4 pcs = TransformWorldToHClip(b.posWS); o.positionCS = pcs;
                o.albedo = b.albedo;
                return o;
            }

            float4 AlbedoFrag(Varyings i) : SV_Target { return float4(i.albedo, 1.0); }
            ENDHLSL
        }
    }
}

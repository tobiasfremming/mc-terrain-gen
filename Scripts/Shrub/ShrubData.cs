using System;
using System.Runtime.InteropServices;
using UnityEngine;

// What ShrubBuild produces for one (species, seed): the skeleton as a branch
// table the GPU can read, the leaf volumes, one compact record per leaf and
// the bark mesh. Built once per variant on the CPU; the renderer (Task 3)
// uploads Segments / Volumes / Leaves as StructuredBuffers and draws the bark
// mesh and the procedural leaves from the SAME branch table, so wind moves
// them as one.
//
// Everything is in the shrub's object space, rest pose, metres, +Y up, the
// stool at the origin.
public sealed class ShrubData
{
    // Parents before children: Segments[i].parent < i for every i. The array
    // is stably sorted by chainDepth (number of ancestors), so all segments of
    // chain depth d sit in [DepthStart[d], DepthStart[d + 1]). A per-level
    // compose kernel can run one dispatch per depth; a per-vertex walk up the
    // parent chain works too.
    public ShrubSegment[] Segments;
    public int[] DepthStart;
    public ShrubLeafVolume[] Volumes;
    // Grouped by volume: Volumes[v].firstLeaf .. + leafCount.
    public ShrubLeaf[] Leaves;
    // The raw streams of Bark, kept so tests and tools can read them without
    // a GPU round trip.
    public ShrubBarkGeometry BarkGeometry;
    // Null when built through ShrubBuild.BuildFromSkeleton(..., createMesh: false).
    public Mesh Bark;
    // Distance LODs of the bark (ShrubBuild): [0] ~1/3 of Bark's triangles (fewer sides and rings, the side twigs in
    // the leaf volumes dropped), [1] ~1/10 (the volume twigs and the thinnest side axes dropped too). Same vertex
    // streams as Bark (UV1 = segment id, t), so the wind moves every LOD the same way. Meshes null without createMesh.
    public ShrubBarkGeometry[] BarkLodGeometry;
    public Mesh[] BarkLods;
    // Main memory given back once the meshes are made: a big tree's bark lies there twice, some 20 MB in all. The graphics card keeps
    // its copy; what ShrubSystem still reads of the geometry (the rings of each segment, per LOD) stays. Only for an owner that
    // never asks for the geometry or the meshes' vertices again.
    public Vector2[][] KeptRings;
    // For labels once nothing draws the plant itself: the numbers without the arrays
    public ShrubData NumbersOnly()
    {
        var d = (ShrubData)MemberwiseClone();
        d.Segments = null; d.DepthStart = null; d.Volumes = null; d.Leaves = null; d.BarkGeometry = null; d.BarkLodGeometry = null; d.Bark = null; d.BarkLods = null; d.KeptRings = null;
        d.Tubes = null; d.Parts = null; d.Cores = null; d.CoreBind = null; d.CoreShape = null; d.Cards = null; d.VolumeLobes = null;
        return d;
    }
    public void LetGoOfBark()
    {
        if (KeptRings != null || BarkGeometry == null || Segments == null) return;
        var kept = new Vector2[1 + (BarkLodGeometry != null ? BarkLodGeometry.Length : 0)][];
        kept[0] = ShrubCut.RingSpans(BarkGeometry, Segments.Length);
        for (int l = 1; l < kept.Length; l++) kept[l] = ShrubCut.RingSpans(BarkLodGeometry[l - 1], Segments.Length);
        KeptRings = kept; BarkGeometry = null; BarkLodGeometry = null;
        if (Bark != null) Bark.UploadMeshData(true);
        if (BarkLods != null) foreach (var m in BarkLods) if (m != null) m.UploadMeshData(true);
    }

    // Bark tube strands (shrub GPU system plan, Task 6; ShrubTubeCpu mirrors the tube vertex shader): every axis chain cut
    // into runs of <= ShrubTubeCpu.MaxStrandSegments consecutive segments, axis by axis in segment order. Filled by every
    // build (after the LOD0 sweep, so the seam sides are recorded); ShrubSystem draws them when barkMode is Tubes.
    public ShrubTube[] Tubes;

    public Bounds Bounds;           // bark + volumes
    public float BarkPad;           // Task 7i: the bark shader's max displacement along the normal (bounds pad), metres; 0 = none
    public float Height;            // top of the bark or of a volume, metres
    public float Width;             // largest horizontal extent, metres
    public float FitScale;          // uniform scale applied to the grammar's output to land in the species height range
    public int MaxLevel;            // 0 stems .. 4 volume side twigs
    public int GrammarSegmentCount; // segments from the L-system (the rest are volume twigs)
    public bool Truncated;          // the rewriter hit MaxModules (should never be true)
    public uint Seed;
    // Where this build's time went (GPU trees plan Task 7e; Stopwatch ticks, ShrubBuildTimes): diagnostics only, never
    // part of a digest or an upload.
    public ShrubBuildTimes Times;
    // ShrubBuildSettings.rootCaneTips: the segments (sorted indices) whose end is a cane tip cut tipBuryDepth below the
    // ground, or with tipClearance > 0 cut tipClearance above the looked-up ground (a cane that ran out of segments
    // below the ground is listed too). Empty for species without rooting canes. CPU only (tests, harness), not uploaded.
    public int[] GroundedTips = System.Array.Empty<int>();
    public int CaneCount;           // level 0 axes (stems / canes)
    // The species' wind response (ShrubBuildSettings "Wind response"; identity = the shared constants, the hazel), read by
    // ShrubWindModel.Step; the GPU paths take the same values from the species as uniforms (ShrubWindResponse.Uniforms).
    public ShrubWindResponse Wind = ShrubWindResponse.Identity;

    // Berries and flowers (bramble plan 2026-12-22 Task 3; ShrubBuildSettings.berryClusterChance > 0): clusters at the
    // side-shoot ends, one 32-byte record per berry or flower, pinned to its shoot like a leaf (stalk base on the
    // segment line at t). Drawn by Shrub.shader _SHRUB_PART, culled by the leaf cull kernels (the record shares the
    // ShrubLeaf words the cull reads). Empty for species without them (the hazel).
    public ShrubPart[] Parts = System.Array.Empty<ShrubPart>();
    public int BerryCount, FlowerCount;

    // Bark damage (GPU trees plan 2026-12-23, Task 4; ShrubBuildSettings.shariChance > 0): dry-wood strips written into the
    // bark meshes' UV1.w (ShrubDamage). 0 on undamaged trees. CPU only.
    public int ShariStrips;

    // Broken branches and jin (GPU trees plan 2026-12-23, Task 5; ShrubDamage.ChooseBreaks). CPU only; 0 / empty / -1 on
    // undamaged trees. BrokenTips: sorted segment ids of the cut ends (each carries the jagged cap); JinAxes: sorted axis
    // start ids of the jins (their subtrees are dead: no foliage, UV1.w 1); DeadApex: the first dead segment of the
    // leader (the dead top, a jin on the leader; not in JinAxes); DeadStubs: broken limbs with no foliage left, dry wood.
    public int BrokenBranches, JinBranches, DeadStubs;
    public int[] BrokenTips = System.Array.Empty<int>();
    public int[] JinAxes = System.Array.Empty<int>();
    public int DeadApex = -1;

    // Leaf shell + volume core (shrub shell-core plan 2026-12-22; ShrubBuildSettings.shellInner > 0 and
    // ShrubBuild.ShellCoreEnabled): one core record per shell volume, in the ShrubLeaf layout the leaf cull reads (see
    // ShrubCore), and per core ShrubCore.Vertices binding words (segment | t unorm12 << 20: the pin of the volume's leaf
    // nearest each core vertex, i.e. that leaf's segmentT; the vertex moves by that segment's frame at t, like the leaf).
    // Core c's words are CoreBind[c x Vertices ..].
    // Empty without a shell (the hazel / bramble with key 7 off).
    public ShrubLeaf[] Cores = System.Array.Empty<ShrubLeaf>();
    public uint[] CoreBind = System.Array.Empty<uint>();
    // Leaf blobs (ShrubBlobs): the cores are the whole crown as lumpy balls, not the inside of a shell; 2 words a vertex
    public bool Blobs;
    public uint[] CoreShape = System.Array.Empty<uint>();
    // Clump cards (GPU trees plan Task 7b; ShrubBuildSettings.clumpCards, else empty): square leaf-cluster cards on the
    // volumes' ellipsoids, one ShrubLeaf record each (its own list, drawn as _ShrubTreeLeaf.x = 2):
    //   volumeRank  volume | rank (golden ratio per volume: thinned only far out, by the card curve)
    //   segmentT    the nearest twig point (segment | unorm12 t): the card rides it in the wind
    //   localPos    the card's rest centre - the volume's attach point (the shader: off = attach + localPos - the twig's
    //               rest point at t; the moved centre = the moved twig point + off turned by the segment's frame at t)
    //   sizePetiole f16 reach (|off| + half-size x sqrt 2, rounded up) | f16 bend (the corner's sag, rounded up) << 16
    //   tipOct      the card's up, in the pad's tangent plane; rollHash: the roll gives the pad normal (EncodeRoll) | hash
    //               (atlas cell = hash bits 16-18, mirror bit 19)
    public ShrubLeaf[] Cards = System.Array.Empty<ShrubLeaf>();
    // The crown box (the volumes' rest AABB, object space): the clump cards' crown normal. Zero without cards.
    // (Task 7c: with a merged crown it also holds every card and loose leaf.)
    public Bounds Crown;
    // Task 7c: what the cards are. Clump (7b: square cards on each pad's ellipsoid, as above); Frond (pines: tall branchlet
    // cards along the twigs; localPos = the card's BASE - attach, sizePetiole = f16 reach (|base off| + L x FrondReach) |
    // f16 extra (fold + droop, rounded up), tipOct = the along axis, hash bits 4-9 = the droop (FrondDroop)); Crown (oak:
    // square cards on the merged crown surface, the roll gives the blurred crown normal, hash bits 4-9 = the crown AO).
    public ShrubCardKind CardKind;
    // The cover the build aimed at per square metre (frondCoverage / clumpCoverage x the budget's cover scale): the checks'
    // target. 0 without cards.
    public float CardCoverTarget;
    // Task 7c merged crown: the crown surface's area, m^2 (ShrubCrownField.Area; 0 otherwise)
    public float CrownArea;
    // Task 7c (merged crown): the loose leaves sit on the crown surface, a fixed rest offset from their twig point
    // (localPos = the petiole base - attach; the petiole slot holds |offset| + the petiole, rounded up; the shader moves the
    // offset with the twig's frame at t, as a card's). False: every leaf's petiole base is on its twig (the old rule).
    public bool LeafOffsets;
    // Task 7c fix 1 (frond cards): how grown the tree is for its fronds (ShrubBuild.FrondGrown: 0 young, tips up .. 1 grown:
    // pads levelled, no rising spine, droop); 0 without fronds
    public float FrondGrown;
    // Task 7h crown normals (ShrubBuildSettings.crownNormalBlend / crownPuffiness > 0, else null): per volume the centre
    // its leaves' and cards' shading normals turn away from (object rest space; w 1): the merged crown's lobe centre
    // (ShrubBuild.CrownLobes: a mean shift over the crown field's blobs, kernel crownLobeRadius), or the crown box's
    // centre (no lobes: the pines). Shading only: no record or position reads it.
    public Vector4[] VolumeLobes;
    // Task 7j cloud clumps (ShrubBuildSettings.cloudClumps): the frond / twig cards fill each foliage clump's VOLUME (a
    // metaball field over the pads, ShrubBuild.BuildCloudField) instead of lining the twigs: a shell of tufts lying along
    // the surface + inner tufts, each tied to its nearest twig point (localPos may sit off the twig, up to
    // ShrubClumps.MaxCrownOffset). Hash bits 10-15 = the baked clump AO (depth into the clump x what lies above it; the
    // shader reads it with _ShrubCloud.x on). CrownArea = the clump field's surface area. False = the old placement.
    public bool CloudClumps;
}

// Task 7h: Twig = the oak's leafy-twig cards (frond geometry along the real twigs, cut to the spray outline in the
// shader; the merged crown's loose leaves stay). Appended: the older kinds keep their values.
public enum ShrubCardKind { None, Clump, Frond, Crown, Twig }

public static class ShrubCardKinds
{
    // frond geometry (ShrubFrondVertex, shader kind 3): the pines' fronds and the oak's twig cards
    public static bool FrondLike(ShrubCardKind k) => k == ShrubCardKind.Frond || k == ShrubCardKind.Twig;
}

// The volume core (shrub shell-core plan 2026-12-22; Shrub.shader _SHRUB_CORE is the GPU side, keep them in step).
// One record per shell volume (a ShrubLeaf, so both CSLeafCull kernels cull a core buffer bound as _Leaves; the only
// compute change of the plan, _ShrubCoreCull, is 0 for the core dispatch):
//   volumeRank   the volume | thinning rank 0 << 16 (always kept while the keep fraction > 0)
//   segmentT     the volume's attach segment | t (unorm12) << 20: the cull sphere's centre is the moved attach point
//   localPos     x core radius fraction (coreScale x the shell's cover, shrunk off berries / flowers), y lump amount
//                (coreLump), z the shell's cover factor k (information)
//   sizePetiole  f16 reach (every core vertex at coreFarScale lies within it of the attach point along the twig chain:
//                rotations about the chain's pivots never carry it farther) | f16 0 << 16
//   tipOct       0;  rollHash  the volume's hash
// The mesh: a lat-long ellipsoid from SV_VertexID. Vertex 0 the top pole (+Y of the volume frame), 1 the bottom pole,
// 2 + 8 r + k ring r (0..4, polar angle pi (r + 1) / 6) at azimuth 2 pi k / 8. Near 80 triangles over all 42 vertices,
// far 48 over the poles + rings 0, 2, 4 (a subset of the near vertices: the LOD switch changes only the outline).
// Rest vertex = centre + rotation (dir x radii x scale x (1 - lump x hash01(ShrubBuildHash(volume hash, vid)))).
public static class ShrubCore
{
    public const int Rings = 5, Sides = 8, Vertices = 2 + Rings * Sides;   // 42
    public const int NearIndexCount = 240, FarIndexCount = 144;

    public static Vector3 Dir(int vid)
    {
        if (vid <= 0) return Vector3.up;
        if (vid == 1) return Vector3.down;
        int r = (vid - 2) / Sides, k = (vid - 2) % Sides;
        float th = Mathf.PI * (r + 1) / (Rings + 1), ph = 2f * Mathf.PI * k / Sides;
        float st = (float)Math.Sin(th);
        return new Vector3(st * (float)Math.Cos(ph), (float)Math.Cos(th), st * (float)Math.Sin(ph));
    }

    // = ShrubBuild.Hash / ShrubBuildHash
    public static uint Hash(uint a, uint b)
    {
        uint h = a * 0x9E3779B1u ^ (b + 0x7F4A7C15u) * 0x85EBCA77u;
        h ^= h >> 15; h *= 0x2C1B3C6Du;
        h ^= h >> 12; h *= 0x297A2D39u;
        h ^= h >> 15;
        return h;
    }

    public static float Lump(uint volumeHash, int vid, float amount) => 1f - amount * ((Hash(volumeHash, (uint)vid) >> 8) * (1f / 16777216f));

    // = ShrubCoreLump (Shrub.shader): rings 1 and 3 exist only in the near mesh; they take the mean of their far-ring
    // neighbours' lumps (vid -+ 8), so they never sink inside the far mesh that casts the core's shadow.
    public static float VertexLump(uint volumeHash, int vid, float amount)
    {
        float H(int v) => (Hash(volumeHash, (uint)v) >> 8) * (1f / 16777216f);
        float h = H(vid);
        if (vid >= 2 && (((vid - 2) / Sides) & 1) != 0) h = 0.5f * (H(vid - Sides) + H(vid + Sides));
        return 1f - amount * h;
    }

    // The rest position of core vertex vid at radius fraction scale (object space).
    public static Vector3 RestVertex(in ShrubLeafVolume vol, int vid, float scale, float lump)
    {
        Vector3 d = Dir(vid), r = vol.Radii;
        Vector3 local = new Vector3(d.x * r.x, d.y * r.y, d.z * r.z) * (scale * VertexLump(vol.hash, vid, lump));
        return vol.Centre + vol.Rotation * local;
    }

    // = CSLeafCull (both computes): the rank a leaf must stay under to be drawn at distance d (thin = _ShrubThin, cull =
    // _ShrubCoreCull: the takeover band x, y and the shadow share z; zero = the old cull). shadow: the caster test.
    // coreless: the leaf's volume has no core (attachPoint.w < 0): no takeover, no shadow thinning.
    public static float LeafKeep(float d, Vector4 thin, Vector4 cull, bool shadow = false, bool coreless = false)
    {
        float keep = Mathf.Lerp(1f, thin.w, Smooth(thin.x, Mathf.Max(thin.y, thin.x + 1e-3f), d));
        float k = keep;
        if (coreless) return k;
        if (cull.y > 0f) k = Mathf.Min(k, keep * (1f - Smooth(cull.x, cull.y, d)));
        if (shadow && cull.z > 0f) k = Mathf.Min(k, keep * (1f - cull.z));
        return k;
    }

    // = HLSL smoothstep
    public static float Smooth(float a, float b, float x)
    {
        float t = Mathf.Clamp01((x - a) / (b - a));
        return t * t * (3f - 2f * t);
    }

    public static float Scale(in ShrubLeaf core) => core.localPos.x;
    public static float LumpAmount(in ShrubLeaf core) => core.localPos.y;
    public static float Reach(in ShrubLeaf core) => core.BladeLength;
    public static int BindSegment(uint w) => (int)(w & 0xFFFFFu);
    public static float BindT(uint w) => (w >> 20) / 4095f;

    // Near (0 .. 239): 2 caps x 8 + 4 bands x 16 triangles; far (240 ..): caps on rings 0 / 4 + bands 0-2, 2-4.
    public static ushort[] Indices()
    {
        var idx = new System.Collections.Generic.List<ushort>(NearIndexCount + FarIndexCount);
        void T(int a, int b, int c) { idx.Add((ushort)a); idx.Add((ushort)b); idx.Add((ushort)c); }
        int V(int r, int k) => 2 + r * Sides + (k % Sides);
        void Mesh(int[] rings)
        {
            for (int k = 0; k < Sides; k++) T(0, V(rings[0], k + 1), V(rings[0], k));
            for (int j = 0; j + 1 < rings.Length; j++)
                for (int k = 0; k < Sides; k++)
                {
                    int a = rings[j], b = rings[j + 1];
                    T(V(a, k), V(a, k + 1), V(b, k));
                    T(V(a, k + 1), V(b, k + 1), V(b, k));
                }
            int last = rings[rings.Length - 1];
            for (int k = 0; k < Sides; k++) T(1, V(last, k), V(last, k + 1));
        }
        Mesh(new[] { 0, 1, 2, 3, 4 });
        Mesh(new[] { 0, 2, 4 });
        return idx.ToArray();
    }
}

public sealed class ShrubBarkGeometry
{
    public Vector3[] Positions;
    public Vector3[] Normals;
    // xyz = around the girth (direction of increasing UV0.x), w = +1:
    // bitangent = cross(normal, tangent) * w points along the branch (+UV0.y).
    public Vector4[] Tangents;
    // x = metres around the girth from the seam (0 .. girth), y = metres along
    // the axis from the stool, z = girth of this ring in metres (2 pi r; 0 on
    // tip-cap vertices; a broken end's cap carries its ring's girth, for the
    // shader's seam blend), w = 0 (twisted bark: the ring's low-end U >= 0; a
    // broken end's cap: -1 - its ring's low-end U, so lowU = w < -0.5 ? -1 - w : w;
    // see IsRingVertex). Isotropic: one UV unit is one metre in both
    // directions at every radius, so the shader picks the tile size
    // (ShrubSpecies.barkTileMetres) and thin twigs are never stretched. The
    // seam (x = 0 == x = girth) runs along the underside; the shader can hide
    // it by blending tex(x) with tex(x - girth) over the last few percent of
    // the girth.
    public Vector4[] Uv0;
    // x = segment index (exact as float), y = t along that segment 0..1 (the
    // sunk start ring of a lateral is t = 0 and sits inside its parent),
    // z = branch level, w = 0.
    public Vector4[] Uv1;
    // Joint fillets (GPU trees plan Task 3e, ShrubJoint; null = off: the mesh has no UV2 / UV3, as before). Per vertex:
    // Uv2 = (the other segment id, t on it, wind weight 0..1, 0): the tree bark variant moves the vertex by
    // lerp(own frame point, other frame point, weight); 0 = only its own segment. Uv3 = (the parent's U, V in metres at
    // the nearest parent point, bark weight 0..1, +-that parent ring's girth; negative: the parent's U runs mirrored):
    // the tree variant height-blends the parent's bark in by the weight (child vertices at a crease; 0 elsewhere). Every
    // bark LOD of a fillet species carries both (the far LOD all zeros).
    public Vector4[] Uv2;
    public Vector4[] Uv3;
    public int[] Indices;

    // A vertex of a bark ring (a ring run of a sweep), not of a tip cap (UV0.z 0) or a broken end's cap (UV0.w <= -1).
    // The -0.5 threshold also keeps a ring whose low-end U rounds to a tiny negative (a counter-twisted axis end).
    public static bool IsRingVertex(Vector4 uv0) => uv0.z != 0f && uv0.w > -0.5f;

    // The ring's low-end U a vertex carries (a broken end's cap encodes it as -1 - lowU): Task 6's seam coordinate is
    // U - this.
    public static float LowEndU(Vector4 uv0) => uv0.w < -0.5f ? -1f - uv0.w : uv0.w;
}

// One skeleton segment, as the GPU reads it. 80 bytes, std430-friendly
// (four float4s, then an int4).
//
//   HLSL mirror:
//   struct ShrubSegment {
//       float4 pivotLength;  // xyz pivot = rest start point, w = length (m)
//       float4 axisRadius0;  // xyz unit axis (pivot -> end), w = radius at the pivot (m)
//       float4 sideRadius1;  // xyz unit side vector ⟂ axis (the bark ring's seam direction), w = radius at the end
//       float4 wind;         // x stiffness 0..1, y arc length from the stool to the pivot (m),
//                            // z per-axis hash 0..1 (phase), w = t on the parent where this segment starts
//       int    parent;       // -1 for a stem's first segment; always < own index
//       int    level;        // 0 stem, 1 side branch, 2 twig (grammar); 3 leader twig run into a leaf
//                            // volume, 4 side twig off a leader (ShrubBuild); never lower than the parent's
//       int    chainDepth;   // number of ancestors (parent's + 1)
//       int    axisStart;    // index of the first segment of the axis (branch) this segment belongs to
//   };
//
// A segment either CONTINUES its parent's axis (same level, wind.w = 1,
// starts at the parent's end) or STARTS a new axis off it (level + 1, wind.w
// = where along the parent it sprouts; 1 for grammar laterals, which sprout
// at a node). Stiffness is (r0 / r0max)^2: 1 at the base of the thickest
// stem, ~0.01 on twigs; the renderer maps it to spring constants.
[Serializable, StructLayout(LayoutKind.Sequential)]
public struct ShrubSegment
{
    public Vector4 pivotLength;
    public Vector4 axisRadius0;
    public Vector4 sideRadius1;
    public Vector4 wind;
    public int parent;
    public int level;
    public int chainDepth;
    public int axisStart;

    public const int Stride = 80;

    public Vector3 Pivot => pivotLength;
    public Vector3 Axis => axisRadius0;
    public float Length => pivotLength.w;
    public Vector3 End => (Vector3)pivotLength + (Vector3)axisRadius0 * pivotLength.w;
    public Vector3 PointAt(float t) => (Vector3)pivotLength + (Vector3)axisRadius0 * (pivotLength.w * t);
}

// A soft ellipsoid of foliage riding on a branch segment. 80 bytes.
//
//   HLSL mirror:
//   struct ShrubLeafVolume {
//       float4 centreRadius;  // xyz rest centre, w = largest radius
//       float4 radii;         // xyz radii in the volume frame (x side, y up, z along the twig), w = attach t
//       float4 rotation;      // quaternion xyzw, volume frame -> object space
//       float4 attachPoint;   // xyz rest attach point (lies on the attach segment), w = marker radius r (m)
//       int    attachSegment; // the segment it rides on (the twig the grammar ended in V)
//       int    firstLeaf;     // Leaves[firstLeaf .. firstLeaf + leafCount)
//       int    leafCount;
//       uint   hash;
//   };
//
// The attach point is the twig tip; the centre sits ahead of it along the
// twig, so leaf motion can scale with distance from the attach point (the
// user's "volumes deform" idea: outer leaves swing farther and lag).
[Serializable, StructLayout(LayoutKind.Sequential)]
public struct ShrubLeafVolume
{
    public Vector4 centreRadius;
    public Vector4 radii;
    public Vector4 rotation;
    public Vector4 attachPoint;
    public int attachSegment;
    public int firstLeaf;
    public int leafCount;
    public uint hash;

    public const int Stride = 80;

    public Vector3 Centre => centreRadius;
    public Vector3 Radii => radii;
    public Vector3 AttachPoint => attachPoint;
    public Quaternion Rotation => new Quaternion(rotation.x, rotation.y, rotation.z, rotation.w);
}

// One leaf. 32 bytes.
//
//   HLSL mirror:
//   struct ShrubLeaf {
//       uint   volumeRank;   // bits 0..15 volume index, 16..31 thinning rank (unorm16; keep if rank < keepFraction)
//       uint   segmentT;     // bits 0..19 the twig segment the petiole sits on, 20..31 t along it (unorm12)
//       float3 localPos;     // petiole base minus the volume's attach point, object axes, rest pose (m)
//       uint   sizePetiole;  // f16 blade length (m) | f16 petiole length (m) << 16
//       uint   tipOct;       // blade tip direction, octahedral, snorm16 x | snorm16 y << 16 (object space, rest)
//       uint   rollHash;     // bits 0..15 roll of the blade normal about the tip (unorm16 of 2 pi), 16..31 hash
//   };
//
// Blade normal from tip T and roll r (DecodeNormal mirrors it):
//   R = abs(T.y) < 0.999 ? (0,1,0) : (0,0,1); X = normalize(cross(R, T)); Y = cross(T, X);
//   N = Y * cos(r) + X * sin(r)       // roll 0 = as close to world up as the tip allows
// The petiole base lies exactly on segment segmentT (at t), which is one of
// the thin twigs ShrubBuild runs into the volume, so a renderer that pins the
// base to that twig can never let a leaf come off.
[Serializable, StructLayout(LayoutKind.Sequential)]
public struct ShrubLeaf
{
    public uint volumeRank;
    public uint segmentT;
    public Vector3 localPos;
    public uint sizePetiole;
    public uint tipOct;
    public uint rollHash;

    public const int Stride = 32;

    public int Volume => (int)(volumeRank & 0xFFFFu);
    public float Rank => (volumeRank >> 16) / 65535f;
    public int Segment => (int)(segmentT & 0xFFFFFu);
    public float T => (segmentT >> 20) / 4095f;
    public float BladeLength => ShrubPack.HalfToFloat((ushort)(sizePetiole & 0xFFFFu));
    public float PetioleLength => ShrubPack.HalfToFloat((ushort)(sizePetiole >> 16));
    public Vector3 Tip => ShrubPack.OctDecode(tipOct);
    public float Roll => (rollHash & 0xFFFFu) / 65535f * (2f * Mathf.PI);
    public uint Hash16 => rollHash >> 16;
    public Vector3 Normal => ShrubPack.DecodeNormal(Tip, Roll);
}

// One berry or flower (bramble plan 2026-12-22 Task 3). 32 bytes, the ShrubLeaf layout where the leaf cull reads it
// (words 0, 1 and 5: volume + thinning rank, segment + t, f16 reach | f16 stalk), so ShrubWind.compute's and
// ShrubSystem.compute's CSLeafCull cull a part buffer bound as their _Leaves unchanged: the cull sphere is the moved
// segment line point at t with radius (stalk + reach) x grow + 0.02 m (reach includes the base offset).
//
//   HLSL mirror (ShrubCommon.hlsl):
//   struct ShrubPart {
//       uint volumeRank;    // bits 0..15 the nearest leaf volume (distance thinning), 16..31 thinning rank (unorm16)
//       uint segmentT;      // bits 0..19 the shoot segment the stalk sits on, 20..31 t along it (unorm12)
//       uint baseXY;        // f16 x | f16 y << 16 of the stalk base's rest offset from the segment line point at t: the
//       uint baseZ;         // f16 z (| 16 spare bits, 0): the base sits on the shoot's BARK centreline (a shoot thicker
//                           // than straightBelowRadius is a Hermite curve, up to ~5 mm off its segment line), and like
//                           // every bark vertex it moves by the segment's frame at t, so it stays inside the drawn shoot
//       uint stalkOct;      // rest stalk direction, octahedral snorm16 x | y << 16 (object space)
//       uint reachStalk;    // f16 reach beyond the stalk end, from the line point (body + base offset) | f16 stalk length << 16
//       uint kindRipeSize;  // bits 0..1 kind (0 berry, 1 flower), 8..15 ripeness unorm8 (berry: 0 green, 0.5 red,
//                           // 1 black), 16..31 f16 body radius (berry: across; it is 1.2 x longer along its axis)
//       uint rollHash;      // bits 0..15 spin about the stalk axis (unorm16 of 2 pi), 16..31 hash
//   };
//
// Moved: base = pivot + nlerp(q0, q1, t) (linePoint + offset - pivot); calyx = base + nlerp(q0, q1, t) (stalkDir x stalk
// length). A berry's centre is calyx + 1.2 r along the stalk direction; its frame (the drupelet texture's,
// Textures/Shrub/SOURCES.md) has +Z from the centre back to the calyx and X / Y spun by the roll. A flower faces along
// the stalk.
[Serializable, StructLayout(LayoutKind.Sequential)]
public struct ShrubPart
{
    public uint volumeRank;
    public uint segmentT;
    public uint baseXY;
    public uint baseZ;
    public uint stalkOct;
    public uint reachStalk;
    public uint kindRipeSize;
    public uint rollHash;

    public const int Stride = 32;
    public const int KindBerry = 0, KindFlower = 1;
    public const float BerryElongation = 1.2f;   // a berry is this much longer along its axis than across

    public int Volume => (int)(volumeRank & 0xFFFFu);
    public float Rank => (volumeRank >> 16) / 65535f;
    public int Segment => (int)(segmentT & 0xFFFFFu);
    public float T => (segmentT >> 20) / 4095f;
    public Vector3 BaseOffset => new Vector3(ShrubPack.HalfToFloat((ushort)(baseXY & 0xFFFFu)), ShrubPack.HalfToFloat((ushort)(baseXY >> 16)),
                                             ShrubPack.HalfToFloat((ushort)(baseZ & 0xFFFFu)));
    public Vector3 StalkDir => ShrubPack.OctDecode(stalkOct);
    public float Reach => ShrubPack.HalfToFloat((ushort)(reachStalk & 0xFFFFu));
    public float StalkLength => ShrubPack.HalfToFloat((ushort)(reachStalk >> 16));
    public Vector3 Stalk => StalkDir * StalkLength;
    public int Kind => (int)(kindRipeSize & 3u);
    public float Ripeness => ((kindRipeSize >> 8) & 0xFFu) / 255f;
    public float Radius => ShrubPack.HalfToFloat((ushort)(kindRipeSize >> 16));
    public float Roll => (rollHash & 0xFFFFu) / 65535f * (2f * Mathf.PI);
    public uint Hash16 => rollHash >> 16;
    // The leaf record the cull kernels read (same 32 bytes; only words 0, 1, 5 mean the same).
    public ShrubLeaf AsLeaf() => new ShrubLeaf
    {
        volumeRank = volumeRank, segmentT = segmentT,
        localPos = new Vector3(BitConverter.Int32BitsToSingle((int)baseXY), BitConverter.Int32BitsToSingle((int)baseZ), BitConverter.Int32BitsToSingle((int)stalkOct)),
        sizePetiole = reachStalk, tipOct = kindRipeSize, rollHash = rollHash,
    };
}

// ---- ShrubSystem records (shrub GPU system plan, Task 5; HLSL mirrors in Shaders/Compute/ShrubCommon.hlsl) ----------
// One built variant inside ShrubSystem's concatenated buffers. 64 bytes (10 ints + 2 float3, std430). Every id inside a
// variant's records stays variant-local (segment parents, leaf segment / volume ids, volume attach segment / first
// leaf); a shader adds the variant's first* to index the shared buffers.
//
//   HLSL mirror:
//   struct ShrubVariant {
//       int firstSegment, segmentCount;   // _Segments range
//       int firstDepth, depthCount;       // _DepthStart range: depthCount ENTRIES (chain depths + 1, local values)
//       int firstVolume, volumeCount;     // _Volumes range
//       int firstLeaf, leafCount;         // _Leaves range
//       int firstTube, tubeCount;         // _Tubes range (0 until Task 6)
//       float3 restCentre, restExtents;   // rest AABB, object space: bark + volumes + every leaf's reach (x 1.7 grow)
//   };
[Serializable, StructLayout(LayoutKind.Sequential)]
public struct ShrubVariant
{
    public int firstSegment, segmentCount;
    public int firstDepth, depthCount;
    public int firstVolume, volumeCount;
    public int firstLeaf, leafCount;
    public int firstTube, tubeCount;
    public Vector3 restCentre, restExtents;

    public const int Stride = 64;

    // Top of the rest AABB (object space): the height the wind reach is measured from.
    public float Top => restCentre.y + restExtents.y;
}

// One placed shrub. 48 bytes. Instances do not move (prev matrix = this one).
//
//   HLSL mirror:
//   struct ShrubInstance {
//       float4 posScale;   // xyz world position of the stool, w uniform scale
//       float4 rotation;   // quaternion xyzw, object -> world
//       uint variant;      // index into _Variants
//       uint windSlot;     // wind state slot (0xFFFFFFFF = rest pose: identity frames, no state)
//       uint hash;         // per-instance hash (leaf LOD dither)
//       uint flags;        // bit 0 alive
//   };
[Serializable, StructLayout(LayoutKind.Sequential)]
public struct ShrubInstance
{
    public Vector4 posScale;
    public Vector4 rotation;
    public uint variant;
    public uint windSlot;
    public uint hash;
    public uint flags;

    public const int Stride = 48;
    public const uint RestPose = 0xFFFFFFFFu;
    public const uint FlagAlive = 1u;
}

// One bark tube strand (shrub GPU system plan, Task 6). 32 bytes. A strand is <= 4 consecutive segments of one axis
// (segment ids are not contiguous: Segments are sorted by chainDepth), drawn as one instance of a fixed per-bin ring
// template (Shrub.shader _SHRUB_TUBE; CPU mirror ShrubTubeCpu). Ids are variant-local.
//
//   HLSL mirror:
//   struct ShrubTube {
//       uint segs01, segs23;   // 16-bit segment ids along one axis (low half first; 0xFFFF unused)
//       uint nextPrev;         // 16-bit next segment after the strand (end tangent) | 16-bit previous (start tangent << 16), 0xFFFF none
//       uint sinkParentR;      // f16 sink of the axis start ring | f16 parent radius at the sprout << 16 (0 for a root)
//       uint flags;            // bits 0-2 level (min 7), 3 root, 4 straight, 5 collar, 6-8 count (1..4), 9 firstOfAxis, 10 endsAxis
//       float maxRadius;       // reach of the bark around the strand's moved centreline end points (m, object space):
//                              // radius x (1 + collar / flare) x (1 + lumps) x (1 + ovality) + the Hermite bulge + the sink
//       uint axisStart;        // the axis's first segment (own radius, arc length at the pivot)
//       uint pad;              // GPU trees Task 6: unorm8 dry share of the strand's segment k in bits 8k..8k+7 (the LOD0
//                              // bark's dry ring vertices; Shrub.shader _SHRUB_TUBE tints dead wood); 0 without damage
//   };
[Serializable, StructLayout(LayoutKind.Sequential)]
public struct ShrubTube
{
    public uint segs01, segs23;
    public uint nextPrev;
    public uint sinkParentR;
    public uint flags;
    public float maxRadius;
    public uint axisStart;
    public uint pad;

    public const int Stride = 32;
    public const uint None = 0xFFFFu;
    public const uint FlagRoot = 1u << 3, FlagStraight = 1u << 4, FlagCollar = 1u << 5, FlagFirst = 1u << 9, FlagEnds = 1u << 10;

    public int Level => (int)(flags & 7u);
    public int Count => (int)((flags >> 6) & 7u);
    public bool Root => (flags & FlagRoot) != 0u;
    public bool Straight => (flags & FlagStraight) != 0u;
    public bool Collar => (flags & FlagCollar) != 0u;
    public bool FirstOfAxis => (flags & FlagFirst) != 0u;
    public bool EndsAxis => (flags & FlagEnds) != 0u;
    // k-th segment (0..3), or -1 past Count
    public int Segment(int k)
    {
        uint w = k < 2 ? segs01 : segs23;
        uint id = (k & 1) == 0 ? w & 0xFFFFu : w >> 16;
        return k < Count && id != None ? (int)id : -1;
    }
    public int Next => (nextPrev & 0xFFFFu) == None ? -1 : (int)(nextPrev & 0xFFFFu);
    public int Prev => (nextPrev >> 16) == None ? -1 : (int)(nextPrev >> 16);
    public float Sink => ShrubPack.HalfToFloat((ushort)(sinkParentR & 0xFFFFu));
    public float ParentRadius => ShrubPack.HalfToFloat((ushort)(sinkParentR >> 16));
}

// Bit packing shared by the build and its tests. Managed only (no Unity
// native calls), so it also runs in an offline harness.
public static class ShrubPack
{
    public static uint Unorm(float v, int bits)
    {
        uint max = (1u << bits) - 1u;
        float c = v < 0f ? 0f : (v > 1f ? 1f : v);
        return (uint)Math.Round(c * max);
    }

    static uint Snorm16(float v)
    {
        float c = v < -1f ? -1f : (v > 1f ? 1f : v);
        int i = (int)Math.Round(c * 32767f);
        return (uint)(i & 0xFFFF);
    }

    static float FromSnorm16(uint bits)
    {
        short s = unchecked((short)(bits & 0xFFFFu));
        return Math.Max(-1f, s / 32767f);
    }

    public static uint OctEncode(Vector3 n)
    {
        float l1 = Math.Abs(n.x) + Math.Abs(n.y) + Math.Abs(n.z);
        if (l1 < 1e-12f) return OctEncode(Vector3.up);
        float px = n.x / l1, py = n.y / l1;
        if (n.z < 0f)
        {
            float ox = (1f - Math.Abs(py)) * (px >= 0f ? 1f : -1f);
            float oy = (1f - Math.Abs(px)) * (py >= 0f ? 1f : -1f);
            px = ox; py = oy;
        }
        return Snorm16(px) | (Snorm16(py) << 16);
    }

    public static Vector3 OctDecode(uint packed)
    {
        float px = FromSnorm16(packed), py = FromSnorm16(packed >> 16);
        float z = 1f - Math.Abs(px) - Math.Abs(py);
        if (z < 0f)
        {
            float ox = (1f - Math.Abs(py)) * (px >= 0f ? 1f : -1f);
            float oy = (1f - Math.Abs(px)) * (py >= 0f ? 1f : -1f);
            px = ox; py = oy;
        }
        var v = new Vector3(px, py, z);
        return v.normalized;
    }

    // The frame the roll angle is measured in; see ShrubLeaf.
    public static void RollFrame(Vector3 tip, out Vector3 x, out Vector3 y)
    {
        Vector3 r = Math.Abs(tip.y) < 0.999f ? Vector3.up : Vector3.forward;
        x = Vector3.Cross(r, tip).normalized;
        y = Vector3.Cross(tip, x);
    }

    public static Vector3 DecodeNormal(Vector3 tip, float roll)
    {
        RollFrame(tip, out Vector3 x, out Vector3 y);
        return y * (float)Math.Cos(roll) + x * (float)Math.Sin(roll);
    }

    public static float EncodeRoll(Vector3 tip, Vector3 normal)
    {
        RollFrame(tip, out Vector3 x, out Vector3 y);
        float a = (float)Math.Atan2(Vector3.Dot(normal, x), Vector3.Dot(normal, y));
        if (a < 0f) a += 2f * (float)Math.PI;
        return a;
    }

    // IEEE 754 binary16, round to nearest; enough for sizes in metres.
    public static ushort FloatToHalf(float f)
    {
        uint x = BitConverter.ToUInt32(BitConverter.GetBytes(f), 0);
        uint sign = (x >> 16) & 0x8000u;
        int exp = (int)((x >> 23) & 0xFF) - 127 + 15;
        uint mant = x & 0x7FFFFFu;
        if (exp <= 0)
        {
            if (exp < -10) return (ushort)sign;
            mant |= 0x800000u;
            int shift = 14 - exp;
            uint half = mant >> shift;
            if (((mant >> (shift - 1)) & 1u) != 0u) half++;
            return (ushort)(sign | half);
        }
        if (exp >= 31) return (ushort)(sign | 0x7C00u);
        uint h = sign | ((uint)exp << 10) | (mant >> 13);
        if ((mant & 0x1000u) != 0u) h++;
        return (ushort)h;
    }

    // A positive size as the nearest binary16 at or above it (a cull reach must never shrink in the packing).
    public static ushort FloatToHalfUp(float f)
    {
        ushort h = FloatToHalf(Math.Max(0f, f));
        if (HalfToFloat(h) < f && h < 0x7BFF) h++;
        return h;
    }

    public static float HalfToFloat(ushort h)
    {
        int sign = (h >> 15) & 1, exp = (h >> 10) & 0x1F, mant = h & 0x3FF;
        float v;
        if (exp == 0) v = mant * (1f / 16777216f);                  // subnormal: mant * 2^-24
        else if (exp == 31) v = float.PositiveInfinity;
        else v = (1f + mant / 1024f) * (float)Math.Pow(2, exp - 15);
        return sign != 0 ? -v : v;
    }
}

// Per-stage build time of one ShrubData (GPU trees plan Task 7e), in Stopwatch ticks, so a grove build can log where the
// CPU goes (and whether Burst would pay). grammar = rewrite + turtle; sweep = every SweepBark (incl. the damage pre-sweep);
// deform = ShrubGnarl Prepare + Deform; joint = ShrubJoint.Apply; leaves = leaves + cards (crown field included);
// mesh = CreateBarkMesh (main thread); total = the whole build (maths on its thread + mesh).
public struct ShrubBuildTimes
{
    public long grammar, sweep, deform, joint, leaves, mesh, total;

    public void Add(in ShrubBuildTimes o)
    {
        grammar += o.grammar; sweep += o.sweep; deform += o.deform; joint += o.joint; leaves += o.leaves; mesh += o.mesh; total += o.total;
    }

    static double Ms(long t) => t * 1000.0 / System.Diagnostics.Stopwatch.Frequency;

    // "grammar 812 ms, sweep 2301 ms, ..." (summed over builds; other = total minus the named stages)
    public override string ToString()
    {
        long other = total - grammar - sweep - deform - joint - leaves - mesh;
        return string.Format(System.Globalization.CultureInfo.InvariantCulture,
            "grammar {0:F0} ms, sweep {1:F0} ms, deform {2:F0} ms, joint {3:F0} ms, leaves/cards {4:F0} ms, mesh {5:F0} ms, other {6:F0} ms (sum {7:F0} ms)",
            Ms(grammar), Ms(sweep), Ms(deform), Ms(joint), Ms(leaves), Ms(mesh), Ms(other), Ms(total));
    }
}

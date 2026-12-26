using System;
using UnityEngine;

// Tree leaves drawn fast (GPU trees plan 2026-12-23, Task 7d; design docs/research/2026-12-23-fast-many-leaves.md): the
// CPU half of ShrubSystem.compute CSPadCull / CSLeafCullTree. Pure (no GPU), so the offline harness and EditMode tests
// run it.
//   LOD        a kept leaf / card is drawn near (18 vertices, the full strip), mid (6, the folded blade) or far (4, a quad)
//              by its blade's on-screen size: px = L x grow x scale x focal / distance (the volume centre's), the
//              switches dithered per leaf x 0.8 .. 1.2. Every LOD keeps the near shape's parametric uv: the pixel shader
//              cuts the same outline, only the fold / cup / arch is coarser. Index buffer: near 63 | old far strip 30 |
//              mid 12 | quad 6 (Indices: ShrubRenderer.LeafIndices + MidQuadIndices).
//   shadows    the loose leaves' casters are the camera-kept ones of rank < keep x ShadowKeep, each grown by
//              1 / sqrt(keep x ShadowKeep) (capped): the same covered area from ~1 / 3 of the leaves, drawn as quads.
//              Cards cast all (keep 1), as quads. The loose-leaf shadow radius (ShrubTreeScale.LooseShadowDistance)
//              stays.
//   PadBounds  per leaf volume (a "pad"): x = the longest skeleton path (rest lengths, x PadSlack + PadMargin) from the
//              pad's attach point to any of its leaves' twig points, y = the largest leaf reach (L + petiole; cards:
//              reach + bend). The wind moves segments rigidly about their pivots, so a twig point stays within x of the
//              moved attach point; the pad's sphere x + y x grow holds every leaf's cull sphere (CSPadCull).
public static class ShrubLeafLod
{
    public const float NearPixels = 24f, MidPixels = 10f;   // ShrubSystemSettings.leafLodPixels defaults (near 40 -> 24: fix round 1)
    public const float ShadowKeep = 0.35f, ShadowGrowCap = 3f;
    // Task 7h look round: twig cards are big (0.8-1.4 m) and would stay on the 18-vertex near mesh far out; their species'
    // twigLodPixelScale raises both pixel thresholds (the near outline mesh only where it reads)
    public static Vector2 CardLodPixels(Vector2 px, ShrubBuildSettings s, ShrubCardKind kind) =>
        kind == ShrubCardKind.Twig && s != null ? px * Mathf.Max(1f, s.twigLodPixelScale) : px;
    public const int NearVertices = 18, OldFarVertices = 10, MidVertices = 6, QuadVertices = 4;
    public const int NearIndexCount = 63, FarIndexCount = 30, MidIndexCount = 12, QuadIndexCount = 6;
    public const int MidIndexStart = NearIndexCount + FarIndexCount, QuadIndexStart = MidIndexStart + MidIndexCount;
    public const int IndexCount = QuadIndexStart + QuadIndexCount;   // 111
    public const float PadSlack = 1.1f, PadMargin = 0.05f;
    public const int DrawnLeafStride = 64;   // = ShrubLeafPrep.hlsl SHRUB_DRAWN_STRIDE

    // focal length in pixels (pixel height / (2 tan(fov / 2)))
    public static float FocalPixels(float fovDegrees, int pixelHeight) =>
        pixelHeight / (2f * Mathf.Tan(0.5f * Mathf.Deg2Rad * Mathf.Clamp(fovDegrees, 1f, 179f)));

    // = CSLeafCullTree: 0 near, 2 mid, 1 far (the draw's order: DrawLeafNear, DrawLeafFar, DrawLeafMid); dither01 = the
    // leaf's ShrubHash01(li x 0x2C1B3C6D + 0x297A2D39 + instance hash)
    public static int Pick(float bladeLength, float grow, float scale, float distance, float focal, float dither01, Vector2 pixels)
    {
        float px = bladeLength * grow * scale * focal / Math.Max(distance, 1e-3f);
        float j = 0.8f + 0.4f * dither01;
        return px >= pixels.x * j ? 0 : px >= pixels.y * j ? 2 : 1;
    }

    public static int Vertices(int lod) => lod == 0 ? NearVertices : lod == 2 ? MidVertices : QuadVertices;

    public const float GrowMax = 1.7f;   // = ShrubSystemCpu.LeafGrowMax (the cull's cap)
    public static float Grow(float keep) => Mathf.Min(1f / Mathf.Sqrt(Mathf.Max(keep, 0.05f)), GrowMax);
    public static float ShadowGrow(float keep, float shadowKeep, float cap) =>
        Mathf.Min(1f / Mathf.Sqrt(Mathf.Max(keep * shadowKeep, 0.05f)), cap);

    // mid (2 rows x 3 columns, vid 48..53) and quad (2 x 2, vid 56..59), the leaf strip's winding
    public static ushort[] MidQuadIndices()
    {
        return new ushort[] { 48, 49, 52, 48, 52, 51, 49, 50, 53, 49, 53, 52, 56, 57, 59, 56, 59, 58 };
    }

    // The skeleton path length between two points on segments (rest lengths): up both chains to their common segment.
    public sealed class Skeleton
    {
        readonly ShrubSegment[] _s;
        readonly int[] _depth;
        readonly float[] _upT, _gap;
        public Skeleton(ShrubSegment[] segs)
        {
            _s = segs ?? Array.Empty<ShrubSegment>();
            int n = _s.Length;
            _depth = new int[n]; _upT = new float[n]; _gap = new float[n];
            for (int i = 0; i < n; i++) _depth[i] = -1;
            for (int i = 0; i < n; i++) Depth(i);
            for (int i = 0; i < n; i++)
            {
                int p = _s[i].parent;
                if (p < 0 || p >= n) continue;
                // the child's pivot onto its parent's line: where it hangs and how far off (a rigid offset in the wind)
                var ps = _s[p];
                float len = Mathf.Max(ps.Length, 1e-6f);
                float t = Mathf.Clamp01(Vector3.Dot((Vector3)_s[i].pivotLength - (Vector3)ps.pivotLength, ps.Axis) / len);
                _upT[i] = t;
                _gap[i] = ((Vector3)_s[i].pivotLength - ps.PointAt(t)).magnitude;
            }
        }
        int Depth(int i)
        {
            if (_depth[i] >= 0) return _depth[i];
            int p = _s[i].parent;
            _depth[i] = 0;   // (a cycle would stop here)
            _depth[i] = p < 0 || p >= _s.Length || p == i ? 0 : Depth(p) + 1;
            return _depth[i];
        }
        public float Path(int a, float ta, int b, float tb)
        {
            float acc = 0f;
            int guard = 4 * _s.Length + 4;
            while (a != b && guard-- > 0)
            {
                bool upA = _depth[a] >= _depth[b];
                int c = upA ? a : b;
                int p = _s[c].parent;
                if (p < 0 || p >= _s.Length)
                {
                    int o = upA ? b : a;
                    if (_s[o].parent >= 0 && _s[o].parent < _s.Length) { upA = !upA; c = o; p = _s[c].parent; }
                    else
                    {
                        // two roots (stems): both pivots are fixed in the ground
                        acc += ta * _s[a].Length + tb * _s[b].Length + ((Vector3)_s[a].pivotLength - (Vector3)_s[b].pivotLength).magnitude;
                        return acc;
                    }
                }
                if (upA) { acc += ta * _s[a].Length + _gap[a]; ta = _upT[a]; a = p; }
                else { acc += tb * _s[b].Length + _gap[b]; tb = _upT[b]; b = p; }
            }
            return acc + Mathf.Abs(ta - tb) * (a >= 0 && a < _s.Length ? _s[a].Length : 0f);
        }
    }

    // Per volume of d (its local order = the packed order from the variant's firstVolume): x the twig points' reach
    // from the attach point (object m, slack + margin included), y the largest leaf reach. cards: d.Cards instead.
    public static Vector2[] PadBounds(ShrubData d, bool cards)
    {
        var vols = d.Volumes ?? Array.Empty<ShrubLeafVolume>();
        var list = (cards ? d.Cards : d.Leaves) ?? Array.Empty<ShrubLeaf>();
        var r = new Vector2[vols.Length];
        if (vols.Length == 0 || d.Segments == null || d.Segments.Length == 0) return r;
        var sk = new Skeleton(d.Segments);
        var x = new float[vols.Length];
        var y = new float[vols.Length];
        foreach (var l in list)
        {
            int v = l.Volume;
            if (v < 0 || v >= vols.Length) continue;
            var vol = vols[v];
            int a = Mathf.Clamp(vol.attachSegment, 0, d.Segments.Length - 1);
            int s = Mathf.Clamp(l.Segment, 0, d.Segments.Length - 1);
            x[v] = Mathf.Max(x[v], sk.Path(a, vol.radii.w, s, l.T));
            y[v] = Mathf.Max(y[v], l.BladeLength + l.PetioleLength);
        }
        for (int v = 0; v < vols.Length; v++) r[v] = new Vector2(x[v] * PadSlack + PadMargin, y[v]);
        return r;
    }

    // Task 7h: the crown-normal centres (ShrubData.VolumeLobes; w 0 = none: the shader keeps the old normal), per volume,
    // concatenated as ShrubSystemCpu.Pack lays out the volumes.
    public static Vector4[] PackLobes(System.Collections.Generic.IReadOnlyList<ShrubData> variants)
    {
        int n = 0;
        foreach (var d in variants) n += d?.Volumes?.Length ?? 0;
        var all = new Vector4[Math.Max(1, n)];
        int o = 0;
        foreach (var d in variants)
        {
            if (d == null) continue;
            if (d.VolumeLobes != null) Array.Copy(d.VolumeLobes, 0, all, o, Math.Min(d.VolumeLobes.Length, d.Volumes.Length));
            o += d.Volumes.Length;
        }
        return all;
    }

    // Concatenated as ShrubSystemCpu.Pack lays out the volumes.
    public static Vector2[] PackPadBounds(System.Collections.Generic.IReadOnlyList<ShrubData> variants, bool cards)
    {
        int n = 0;
        foreach (var d in variants) n += d?.Volumes?.Length ?? 0;
        var all = new Vector2[Math.Max(1, n)];
        int o = 0;
        foreach (var d in variants)
        {
            if (d == null) continue;
            var b = PadBounds(d, cards);
            Array.Copy(b, 0, all, o, b.Length);
            o += b.Length;
        }
        return all;
    }
}

// The baked shade of a leafy-shoot crown (ShrubBuildSettings.leafCrownShade): the leaves are counted in a 48^3 grid, the
// count spreads downward, and a leaf under much foliage is dark. Times a tone per spray and per shoot, so the crown reads as
// layered masses and not as noise. Into hash bits 10-15 (rollHash 26-31), where the clump cards keep theirs.
// Method and numbers: ProcThreeTree canopyDensity / shadeCanopy (MIT, Scripts/TreeGen/THIRD_PARTY.md).
public static class ShrubLeafShade
{
    const int N = 48, Layer = N * N;

    public static float Read(uint rollHash) => (rollHash >> 26) * (1f / 63f);

    static int Cell(float v, float h, float shift) => Mathf.Clamp(Mathf.FloorToInt((v / h + shift) * N / 1.7f), 0, N - 1);

    public static void Bake(ShrubLeaf[] leaves, ShrubLeafVolume[] vols, uint seed)
    {
        float height = 0.1f;
        foreach (ShrubLeaf l in leaves) height = Mathf.Max(height, vols[l.Volume].AttachPoint.y + l.localPos.y);
        var grid = new float[N * Layer];
        var cell = new int[leaves.Length];
        for (int i = 0; i < leaves.Length; i++)
        {
            ShrubLeaf l = leaves[i];
            Vector3 p = vols[l.Volume].AttachPoint + l.localPos;
            cell[i] = Cell(p.x, height, 0.85f) + N * Cell(p.z, height, 0.85f) + Layer * Cell(p.y, height, 0.08f);
            float size = l.BladeLength * 10f / height;
            grid[cell[i]] += size * size * 0.48f;
        }
        for (int y = N - 2; y >= 0; y--)
            for (int z = 1; z < N - 1; z++)
                for (int x = 1; x < N - 1; x++)
                {
                    int i = x + z * N + y * Layer, j = i + Layer;
                    grid[i] += 0.86f * (grid[j] * 0.4f + 0.15f * (grid[j - 1] + grid[j + 1] + grid[j - N] + grid[j + N]));
                }
        for (int i = 0; i < leaves.Length; i++)
        {
            ShrubLeaf l = leaves[i];
            float open = 0.18f + 0.82f * (float)System.Math.Exp(-grid[cell[i]] * 1.28f);
            float spray = 0.72f + 0.28f * Tone(vols[l.Volume].hash), shoot = 0.8f + 0.2f * Tone(seed ^ (l.segmentT & 0xFFFFFu) * 0x9E3779B1u);
            l.rollHash = (l.rollHash & 0x03FFFFFFu) | (ShrubPack.Unorm((0.48f + 0.52f * open) * spray * shoot, 6) << 26);
            leaves[i] = l;
        }
    }

    // The same for a plant of few, large leaves (ShrubBuildSettings.placedLeaves): a leaf is dark by what hangs right over it.
    public static void BakeFew(ShrubLeaf[] leaves, ShrubLeafVolume[] vols)
    {
        var mid = new Vector3[leaves.Length]; var blade = new float[leaves.Length]; var dims = new float[leaves.Length];   // read once: bamboo has 6,000 leaves
        for (int i = 0; i < leaves.Length; i++) { blade[i] = leaves[i].BladeLength; dims[i] = vols[leaves[i].Volume].leafCount > 1 ? 0.12f : 0.8f; }
        for (int i = 0; i < leaves.Length; i++) mid[i] = vols[leaves[i].Volume].AttachPoint + leaves[i].localPos + leaves[i].Tip * (leaves[i].PetioleLength + 0.5f * leaves[i].BladeLength);
        for (int i = 0; i < leaves.Length; i++)
        {
            float over = 0f;
            Vector3 at = mid[i];
            for (int j = 0; j < mid.Length; j++)
            {
                float up = mid[j].y - at.y, len = blade[j];
                if (up < 0.15f * len) continue;
                float dx = mid[j].x - at.x, dz = mid[j].z - at.z, d2 = dx * dx + dz * dz, reach = 0.6f * len;
                if (d2 < reach * reach) over += (1f - (float)System.Math.Sqrt(d2) / reach) * dims[j];
            }
            float shade = (0.36f + 0.64f * (float)System.Math.Exp(-0.75f * over)) * (0.86f + 0.14f * Tone((uint)i * 0x9E3779B1u + 77u));
            leaves[i].rollHash = (leaves[i].rollHash & 0x03FFFFFFu) | (ShrubPack.Unorm(shade, 6) << 26);
        }
    }

    static float Tone(uint h) => (ShrubCore.Hash(h, 0x70E5u) >> 8) * (1f / 16777216f);
}

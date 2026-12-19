using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;

// Caves Task 7D / 8A: the dripstones that are not density-field geometry - stalactites, soda straws, curtains,
// stalagmites and columns - as GPU-instanced meshes through the rock material (Rock.shader, INSTANCING_ON:
// Graphics.RenderMeshInstanced). The SDF formations (CaveNetwork.Formations) stay as the collidable anchors.
//
// Task 8A: they read as dripstones. A Poisson-cluster (Neyman-Scott) process, as the rocks: cluster centres on a
// hashed plan grid, likelier on the ceiling's crack bands; each cluster is one big member and 5-40 smaller ones
// round it (sizes fall off with distance from the centre), straw patches, and curtains strung along the band.
// Lengths 0.5-4 m typical with a tail to 8 m under high ceilings, bases 0.15-1.2 m; a big member's drip point
// grows a stalagmite (to 6 m, fat base) and where the two would meet a column. Meshes: ringed taper, bulbous
// double cone, slender, curtain sheet, two stalagmites, column. Wet: the draws set Rock.shader's _Wetness.
//
// Placement follows the carved surface: from a point in the air the field is marched up to the ceiling and down
// to the floor (CPU DensityField.Sample, the GPU's twin within parity), on one background thread. Walkways stay
// clear: a stalactite leaves 2.6 m of headroom, stalagmites stand only off the middle of a cavern (or in a great
// cavern) and never in a lake or a gallery. Each instance's sky visibility (CaveLight just off its surface)
// picks one of four draws with _CaveV = 0, 1/3, 2/3, 1.
//
// Sites: the ordinary caverns, the great caverns and the galleries within `radius` of the viewer; a site's
// instances are built once and dropped when the viewer is 1.5 x radius away.
public class CaveDripstones : MonoBehaviour
{
    public Material material;            // Config/Rocks/Rock.mat (GPU instancing on): the fallback
    [Tooltip("The terrain's material (the chunks' own): dripstones and rocks are baked into per-site meshes in the terrain's vertex format and drawn with it, so they colour-match the cave rock. None: the instanced Rock.mat fallback.")]
    public Material terrainMaterial;
    public Transform viewer;
    public float radius = 240f;
    [Tooltip("Plan spacing (m) of the cluster grid.")]
    public float clusterSpacing = 7f;
    [Range(0f, 1f)] public float density = 0.55f;
    [Range(0f, 1f)] public float galleryDensity = 0.35f;
    [Range(0f, 1f)] public float wetness = 0.8f;
    public int maxPerSite = 6000;

    // meshes: 0-2 stalactites (ringed, bulbous, slender), 3 curtain, 4-5 stalagmites, 6 column, 7-10 loose rocks
    const int kMeshes = 11, kCurtain = 3, kMite0 = 4, kColumn = 6, kRock0 = 7, kRocks = 4;
    const int kBuckets = 4;               // sky visibility V per instance, drawn in 4 steps (0, 1/3, 2/3, 1)
    const float kHeadroom = 2.6f;

    DensityField _field;
    CaveNetwork _net;
    Mesh[] _meshes;
    readonly Dictionary<long, Site> _sites = new Dictionary<long, Site>();
    readonly ConcurrentQueue<Site> _done = new ConcurrentQueue<Site>();
    readonly BlockingCollection<Site> _jobs = new BlockingCollection<Site>();
    Thread _worker;
    float _nextScan;
    MaterialPropertyBlock[] _mpb;
    static readonly int ID_CaveV = Shader.PropertyToID("_CaveV"), ID_Wetness = Shader.PropertyToID("_Wetness"),
                        ID_CaveTexture = Shader.PropertyToID("_CaveTexture");
    [Tooltip("Feedback C4: loose rocks (breakdown) per m2 of cavern floor.")]
    [Range(0f, 0.2f)] public float rockDensity = 0.05f;
    readonly Matrix4x4[] _batch = new Matrix4x4[1023];

    sealed class Site
    {
        public long key;
        public int kind;                   // 0 cavern, 1 great cavern, 2 gallery
        public CaveNode node;
        public GreatCavern great;
        public CaveEdge edge;
        public Vector3 centre;
        public readonly List<Matrix4x4>[] lists = NewLists();   // [bucket * kMeshes + mesh]
        public Bounds bounds;
        public volatile bool ready;
        // feedback (colour match): the instances baked into one mesh in the terrain's own vertex format, drawn
        // with the terrain material - so a dripstone or rock is shaded exactly as the cave wall at its position
        public Vector3 origin;
        public int fused;
        public readonly List<Vector3> fusedV = new List<Vector3>(), fusedN = new List<Vector3>();
        public readonly List<int> fusedI = new List<int>();
        public readonly List<float> fusedDark = new List<float>();
        public List<Vector3> bakeV, bakeN;
        public List<Color> bakeC;
        public List<int> bakeI;
        public Mesh mesh;
        static List<Matrix4x4>[] NewLists() { var l = new List<Matrix4x4>[kMeshes * kBuckets]; for (int i = 0; i < l.Length; i++) l[i] = new List<Matrix4x4>(); return l; }
    }

    public int InstanceCount { get { int n = 0; foreach (var s in _sites.Values) if (s.ready) foreach (var l in s.lists) n += l.Count; return n; } }

    public void Init(DensityField field, CaveNetwork net, Transform view)
    {
        _field = field;
        _net = net;
        viewer = view;
        foreach (var s in _sites.Values) s.ready = false;
        _sites.Clear();
        _nextScan = 0f;
    }

    void OnEnable()
    {
        EnsureMeshes();
        _mpb = new MaterialPropertyBlock[kBuckets];
        for (int b = 0; b < kBuckets; b++) { _mpb[b] = new MaterialPropertyBlock(); _mpb[b].SetFloat(ID_CaveV, b / (kBuckets - 1f)); }
        _worker = new Thread(Work) { IsBackground = true, Name = "CaveDripstones" };
        _worker.Start();
    }

    // The meshes and their data (main thread; OnEnable, or the test hook in edit mode where OnEnable may not run).
    void EnsureMeshes()
    {
        if (_src != null) return;
        _meshes = new Mesh[kMeshes];
        _meshes[0] = BuildSpike(17u, true, 0);
        _meshes[1] = BuildSpike(7919u, true, 1);
        _meshes[2] = BuildSpike(104729u, true, 2);
        _meshes[kCurtain] = BuildCurtain(31u);
        _meshes[kMite0] = BuildSpike(3u, false, 0);
        _meshes[kMite0 + 1] = BuildSpike(57u, false, 1);
        _meshes[kColumn] = BuildColumn(91u);
        // feedback C4: loose breakdown rocks from the rocks module (unit radius; RockStylePresets)
        for (int i = 0; i < kRocks; i++)
        {
            var style = RockStylePresets.Create(i % 2 == 0 ? "Breakdown" : "Blocky");
            _meshes[kRock0 + i] = RockMeshBuilder.BuildMesh(style, (uint)(7919 * i + 101), 0, RockSizeClass.Boulder);
            _meshes[kRock0 + i].hideFlags = HideFlags.DontSave;
            if (Application.isPlaying) Destroy(style); else DestroyImmediate(style);
        }
        // the source meshes' data, for baking on the worker (the Mesh API is main-thread only)
        _src = new SrcMesh[kMeshes];
        for (int i = 0; i < kMeshes; i++)
            _src[i] = new SrcMesh { v = _meshes[i].vertices, n = _meshes[i].normals, c = _meshes[i].colors, t = _meshes[i].triangles };
    }

    void OnDisable()
    {
        _jobs.CompleteAdding();
        _worker = null;
        if (_meshes != null) foreach (var m in _meshes) Kill(m);
        _meshes = null; _src = null;
        foreach (var site in _sites.Values) Kill(site.mesh);
        _sites.Clear();
    }

    struct SrcMesh { public Vector3[] v, n; public Color[] c; public int[] t; }
    SrcMesh[] _src;

    static void Kill(Mesh m) { if (m == null) return; if (Application.isPlaying) Destroy(m); else DestroyImmediate(m); }

    void Work()
    {
        try
        {
            foreach (var s in _jobs.GetConsumingEnumerable())
            {
                try { Build(s); Bake(s); } catch (Exception e) { Debug.LogException(e); }
                _done.Enqueue(s);
            }
        }
        catch (InvalidOperationException) { }
    }

    void Update()
    {
        while (_done.TryDequeue(out var s)) s.ready = true;
        if (_field == null || _net == null || viewer == null) return;
        if (Time.unscaledTime >= _nextScan)
        {
            _nextScan = Time.unscaledTime + 0.5f;
            Scan();
            if (terrainMaterial == null)
            {
                // the material the chunks render with (MCChunkManager's runtime copy), twice a second until there is one
                var mgr = MCChunkManager.Instance != null ? MCChunkManager.Instance : FindFirstObjectByType<MCChunkManager>();
                if (mgr != null) terrainMaterial = mgr.TerrainMaterial;
            }
        }
        if (terrainMaterial != null)
        {
            foreach (var s in _sites.Values)
            {
                if (!s.ready) continue;
                if (s.mesh == null && s.bakeV != null && s.bakeV.Count > 0) MakeMesh(s);
                if (s.mesh == null) continue;
                var rp = new RenderParams(terrainMaterial)
                {
                    worldBounds = s.bounds, shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.On, receiveShadows = true,
                };
                Graphics.RenderMesh(rp, s.mesh, 0, Matrix4x4.Translate(s.origin));
            }
            return;
        }
        if (material == null) return;
        foreach (var m in _mpb) { m.SetFloat(ID_Wetness, wetness); m.SetFloat(ID_CaveTexture, 1f); }
        foreach (var s in _sites.Values)
        {
            if (!s.ready) continue;
            for (int b = 0; b < kBuckets; b++)
            {
                var rp = new RenderParams(material)
                {
                    worldBounds = s.bounds, matProps = _mpb[b],
                    shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.On, receiveShadows = true,
                };
                for (int i = 0; i < kMeshes; i++) Draw(rp, _meshes[i], s.lists[b * kMeshes + i]);
            }
        }
    }

    static void MakeMesh(Site s)
    {
        var m = new Mesh { name = "Cave dripstones and rocks", hideFlags = HideFlags.DontSave, indexFormat = UnityEngine.Rendering.IndexFormat.UInt32 };
        m.SetVertices(s.bakeV);
        m.SetNormals(s.bakeN);
        m.SetColors(s.bakeC);
        m.SetTriangles(s.bakeI, 0);
        m.bounds = new Bounds(s.bounds.center - s.origin, s.bounds.size);
        s.mesh = m;
        s.bakeV = null; s.bakeN = null; s.bakeC = null; s.bakeI = null;
    }

    // Worker: every instance into one vertex list relative to the site's origin, in the terrain's vertex
    // format (MC_VertexColor / ChunkMesher): R erosion ridge 0, G cave darkness 1 - V (the instance's draw
    // bucket), B 0, A baked AO from the mesh's own cavity colour.
    void Bake(Site s)
    {
        s.origin = new Vector3(Mathf.Round(s.centre.x), Mathf.Round(s.centre.y), Mathf.Round(s.centre.z));
        var V = new List<Vector3>(); var N = new List<Vector3>(); var C = new List<Color>(); var I = new List<int>();
        for (int li = 0; li < s.lists.Length; li++)
        {
            var list = s.lists[li];
            if (list.Count == 0) continue;
            var src = _src[li % kMeshes];
            float dark = 1f - (li / kMeshes) / (kBuckets - 1f);
            foreach (var m in list)
            {
                Matrix4x4 nm = m.inverse.transpose;
                int b = V.Count;
                for (int k = 0; k < src.v.Length; k++)
                {
                    V.Add(m.MultiplyPoint3x4(src.v[k]) - s.origin);
                    N.Add(nm.MultiplyVector(src.n[k]).normalized);
                    float cav = src.c != null && src.c.Length == src.v.Length ? src.c[k].r : 1f;
                    C.Add(new Color(0f, dark, 0f, 0.35f + 0.65f * Mathf.Clamp01(cav)));
                }
                for (int k = 0; k < src.t.Length; k++) I.Add(b + src.t[k]);
            }
        }
        // the fused stalagmite clusters (already world-space triangles)
        int fb = V.Count;
        for (int k = 0; k < s.fusedV.Count; k++)
        {
            V.Add(s.fusedV[k] - s.origin);
            N.Add(s.fusedN[k]);
            C.Add(new Color(0f, s.fusedDark[k], 0f, 0.85f));
        }
        foreach (int i in s.fusedI) I.Add(fb + i);
        s.bakeV = V; s.bakeN = N; s.bakeC = C; s.bakeI = I;
    }

    void Draw(RenderParams rp, Mesh m, List<Matrix4x4> list)
    {
        for (int at = 0; at < list.Count; at += _batch.Length)
        {
            int n = Mathf.Min(_batch.Length, list.Count - at);
            list.CopyTo(at, _batch, 0, n);
            Graphics.RenderMeshInstanced(rp, m, 0, _batch, n);
        }
    }

    // ---- sites near the viewer (hashes only: no field sampling here) ----

    readonly List<CaveEdge> _edges = new List<CaveEdge>();
    readonly List<GreatCavern> _greats = new List<GreatCavern>();
    readonly List<long> _drop = new List<long>();
    readonly List<Vector3> _path = new List<Vector3>();

    void Scan()
    {
        Vector3 p = viewer.position;
        float cs = _net.CellSize;
        int r = Mathf.CeilToInt(radius / cs) + 1;
        var c0 = new Vector3Int(Mathf.FloorToInt(p.x / cs), 0, Mathf.FloorToInt(p.z / cs));
        int yMid = Mathf.RoundToInt(_net.ShellAltitude / cs);
        for (int z = c0.z - r; z <= c0.z + r; z++)
            for (int x = c0.x - r; x <= c0.x + r; x++)
                for (int y = yMid - 2; y <= yMid + 2; y++)
                {
                    var cell = new Vector3Int(x, y, z);
                    if (!_net.TryGetNode(cell, out var n)) continue;
                    if (n.cavern && !n.crystal && Near(n.pos, p)) Want(Key(0, cell, cell), new Site { kind = 0, node = n, centre = n.pos });
                    _edges.Clear();
                    _net.EdgesOf(cell, _edges);
                    foreach (var e in _edges)
                    {
                        if (!Less(cell, e.b.cell)) continue;   // each edge once
                        Vector3 mid = 0.5f * (e.a.pos + e.b.pos);
                        if (Near(mid, p, 0.5f * Vector3.Distance(e.a.pos, e.b.pos))) Want(Key(2, cell, e.b.cell), new Site { kind = 2, edge = e, centre = mid });
                    }
                }
        _greats.Clear();
        _net.GreatCavernsNear(new Vector2(p.x, p.z), radius + 160f, _greats);
        foreach (var g in _greats)
            Want(Key(1, new Vector3Int(g.region.x, 0, g.region.y), default), new Site { kind = 1, great = g, centre = g.centre });

        _drop.Clear();
        foreach (var kv in _sites)
            if (kv.Value.ready && (kv.Value.centre - p).magnitude > 1.5f * radius + 160f) _drop.Add(kv.Key);
        foreach (var k in _drop) { Kill(_sites[k].mesh); _sites.Remove(k); }
    }

    bool Near(Vector3 a, Vector3 p, float extra = 60f) => (a - p).magnitude < radius + extra;

    void Want(long key, Site s)
    {
        if (_sites.ContainsKey(key) || _jobs.IsAddingCompleted) return;
        s.key = key;
        _sites[key] = s;
        _jobs.Add(s);
    }

    static bool Less(Vector3Int a, Vector3Int b) => a.x != b.x ? a.x < b.x : (a.y != b.y ? a.y < b.y : a.z < b.z);

    static long Key(int kind, Vector3Int a, Vector3Int b)
    {
        unchecked
        {
            long h = kind;
            h = h * 1000003 + a.x; h = h * 1000003 + a.y; h = h * 1000003 + a.z;
            h = h * 1000003 + b.x; h = h * 1000003 + b.y; h = h * 1000003 + b.z;
            return h;
        }
    }

    // Test hook: the instances of one cavern node (built on the calling thread). down: stalactites, straws and
    // curtains (downV: each one's drawn sky visibility); up: stalagmites and columns.
    internal static void BuildCavernForTest(DensityField field, CaveNetwork net, CaveNode n, List<Matrix4x4> down, List<Matrix4x4> up, List<float> downV)
        => BuildCavernForTest(field, net, n, down, up, downV, null);

    // ... and the baked terrain-format vertex colours (colour-match path), when `baked` is given.
    internal static void BuildCavernForTest(DensityField field, CaveNetwork net, CaveNode n, List<Matrix4x4> down, List<Matrix4x4> up, List<float> downV, List<Color> baked)
    {
        var go = new GameObject("CaveDripstonesTest") { hideFlags = HideFlags.HideAndDontSave };
        try
        {
            var d = go.AddComponent<CaveDripstones>();
            d._field = field;
            d._net = net;
            var s = new Site { kind = 0, node = n, centre = n.pos, key = Key(0, n.cell, n.cell) };
            d.Build(s);
            if (baked != null) { d.EnsureMeshes(); d.Bake(s); baked.AddRange(s.bakeC); }
            for (int i = 0; i < s.lists.Length; i++)
            {
                int mesh = i % kMeshes;
                if (mesh < kMite0) { down.AddRange(s.lists[i]); for (int k = 0; k < s.lists[i].Count; k++) downV.Add((i / kMeshes) / (kBuckets - 1f)); }
                else up.AddRange(s.lists[i]);
            }
        }
        finally { DestroyImmediate(go); }
    }

    // ---- placement (worker thread) ----

    // Field samples per site (a great cavern's grid could take millions): past the budget a site stops placing.
    public int sampleBudget = 400000;
    int _samples, _count;
    Vector3 _lo, _hi;

    float F(Vector3 q) { _samples++; return _field.Sample(q, 0.5f); }

    readonly List<(Vector3 at, uint h, Vector3 along)> _gallery = new List<(Vector3, uint, Vector3)>();

    // A gallery site's cluster centres along the passage's centreline (warped space, as TunnelPath returns it;
    // Build unwarps each one), with each one's hash and the passage direction. None within
    // CaveNetwork.CrystalKeepOut of a crystal end node: the crystals have that chamber to themselves.
    internal static void GalleryCentres(CaveNetwork net, in CaveEdge e, uint seed, float clusterSpacing, float galleryDensity,
                                        List<Vector3> path, List<(Vector3 at, uint h, Vector3 along)> into)
    {
        net.TunnelPath(e, path, out float R, out _, out _);
        bool crystalEnd = e.a.crystal || e.b.crystal;
        float run = 0f;
        float step = Mathf.Max(2f, 0.6f * clusterSpacing);
        for (int i = 0; i + 1 < path.Count; i++)
        {
            Vector3 a = path[i], b = path[i + 1], d = b - a;
            float len = d.magnitude;
            if (len < 1e-3f) continue;
            Vector3 side = Vector3.Cross(Vector3.up, d / len).normalized;
            for (float t = 0f; t < len; t += step, run += step)
            {
                uint h = Hash(seed, (uint)(run * 4f), 7u);
                if (U(h, 1) >= galleryDensity) continue;
                Vector3 at = a + d * (t / len) + side * ((U(h, 2) - 0.5f) * R);
                if (crystalEnd && CaveNetwork.NearCrystalEnd(e, at)) continue;
                into.Add((at, h, d / len));
            }
        }
    }

    // The seed Build gives a gallery site of edge e (Scan keys it by its two cells, the lesser first).
    internal static uint GallerySeed(in CaveEdge e)
    {
        long key = Less(e.a.cell, e.b.cell) ? Key(2, e.a.cell, e.b.cell) : Key(2, e.b.cell, e.a.cell);
        return unchecked((uint)key ^ (uint)(key >> 32) ^ 0x9E3779B9u);
    }

    void Build(Site s)
    {
        uint seed = unchecked((uint)s.key ^ (uint)(s.key >> 32) ^ 0x9E3779B9u);
        _count = 0;
        _samples = 0;
        _lo = Vector3.one * float.MaxValue; _hi = -_lo;
        if (s.kind == 2)
        {
            // galleries: small clusters on the ceiling along the passage, no stalagmites
            _gallery.Clear();
            GalleryCentres(_net, s.edge, seed, clusterSpacing, galleryDensity, _path, _gallery);
            for (int i = 0; i < _gallery.Count && _samples < sampleBudget; i++)
                Cluster(s, _net.Unwarped(_gallery[i].at, 1f), _gallery[i].h, 0.5f, false, _gallery[i].along, true);
        }
        else
        {
            Vector3 c, e1, e2;
            float rx, rz, floorAlt, lakeR = 0f;
            bool lake;
            if (s.kind == 0)
            {
                _net.NodeBasis(s.node, out e1, out _, out e2);
                c = s.node.pos; rx = s.node.radii.x; rz = s.node.radii.z; floorAlt = s.node.floorAlt; lake = s.node.lake;
                if (lake) lakeR = 0.6f;
            }
            else
            {
                var g = s.great;
                e1 = Vector3.right; e2 = Vector3.forward;
                // (a terrace cavern: this grid covers its end hall; TerraceDecor does the staircase)
                c = g.hallCentre; rx = g.hallRadii.x; rz = g.hallRadii.z; floorAlt = g.floorAlt; lake = g.lakeRadii.x > 0f;
                if (lake) lakeR = g.lakeRadii.x / g.hallRadii.x;
            }
            // feedback C1: dripstone caverns - every great cavern and half the caverns grow big ones
            float scale = s.kind == 1 ? 3f : (U(Hash(seed, 3u, 5u), 1) < 0.5f ? 2.2f : 1.2f);
            float dens = density * (scale > 2f ? 1.4f : 1f);
            float step = Mathf.Max(2f, clusterSpacing);
            int nx = Mathf.CeilToInt(rx / step), nz = Mathf.CeilToInt(rz / step);
            for (int ix = -nx; ix < nx && _count < maxPerSite && _samples < sampleBudget; ix++)
                for (int iz = -nz; iz < nz && _count < maxPerSite && _samples < sampleBudget; iz++)
                {
                    uint h = Hash(seed, unchecked((uint)ix), unchecked((uint)iz));
                    float x = (ix + U(h, 1)) * step, z = (iz + U(h, 2)) * step;
                    float ex = x / rx, ez = z / rz, e = ex * ex + ez * ez;
                    if (e > 0.85f) continue;
                    // ceiling cracks: bands across e2 (as the SDF formations); clusters crowd onto them
                    float bx = z * 0.11111111f + 0.37f + 0.25f * Mathf.Sin(x * 0.05f + seed * 1e-6f);
                    float crack = 1f - Mathf.Clamp01(Mathf.Abs(bx - Mathf.Floor(bx) - 0.5f) * 4f);
                    if (U(h, 3) >= dens * (0.35f + 1.3f * crack)) continue;
                    bool floorOk = (s.kind == 1 || e > 0.3f) && (!lake || e > lakeR * lakeR * 1.3f);
                    Vector3 q = c + e1 * x + e2 * z;
                    q.y = floorAlt + 2f;
                    Cluster(s, q, h, scale, floorOk, e1, e < (s.kind == 1 ? 0.12f : 0.3f));
                }
            Rocks(s, seed, c, e1, e2, rx, rz, floorAlt, lake, lakeR);
            if (s.kind == 1 && s.great.style == 3) TerraceDecor(s, seed);
        }
        _count = Mathf.Max(_count, 0);
        s.bounds = _count > 0 ? new Bounds((_lo + _hi) * 0.5f, _hi - _lo + Vector3.one * 4f) : new Bounds(s.centre, Vector3.one);
    }

    // Feedback C9: a terrace cavern's staircase - big dripstones in every chamber (fused stalagmites off its pool)
    // and each pool's gour: a thin scalloped flowstone dam round the water, from 0.8 m under it to 0.2 m over it,
    // lowest at the lip where the water spills (a mesh: the density field holds the water).
    void TerraceDecor(Site s, uint seed)
    {
        var list = new List<CaveTerrace>();
        _net.TerracesNear(new Vector2(s.great.centre.x, s.great.centre.z), 5f, list);
        if (list.Count == 0) return;
        var t = list[0];
        // round 7: formations along the way, mostly on the floor - coalesced stalagmite masses, columns, flowstone
        // under curtains - in irregular groups round the path (2-4 per 6 m, 2-12 m off it), few stalactites, none
        // standing in a pool
        for (int k = 0; k < t.chambers.Length && _samples < sampleBudget; k++)
        {
            Vector3 f = t.chambers[k];
            uint hk0 = Hash(seed ^ 0x7F4A7C15u, (uint)k, 99u);
            int count = 2 + (int)(U(hk0, 1) * 3f);
            for (int i = 0; i < count; i++)
            {
                uint h = Hash(seed ^ 0x7F4A7C15u, (uint)k, (uint)i);
                float x = (U(h, 1) * 2f - 1f) * t.chamberRadii.x;
                float side = U(h, 2) < 0.5f ? -1f : 1f, off = Mathf.Lerp(2f, t.chamberRadii.y, U(h, 3) * U(h, 3));
                var q = new Vector3(f.x + x, f.y + 2.5f, f.z + side * off);
                bool dry = true;
                foreach (var pool in t.pools)
                {
                    float px = (q.x - pool.centre.x) / (pool.radii.x + 1f), pz = (q.z - pool.centre.z) / (pool.radii.y + 1f);
                    if (px * px + pz * pz < 1f) { dry = false; break; }
                }
                Cluster(s, q, h, Mathf.Lerp(1.8f, 3.2f, U(h, 4)), dry, Vector3.right, false, dry ? 0.15f : 0.3f, 1f);
            }
        }
        // the island: stalagmites on its peak, its shoulder and its second summit; stalactites over the water round it
        if (t.islandHalf.x > 0f)
        {
            float peakY = t.island.y + t.islandHalf.y;
            for (int i = 0; i < 6 && _samples < sampleBudget; i++)
            {
                uint h = Hash(seed ^ 0x2545F491u, 79u, (uint)i);
                float a = U(h, 1) * 6.2831853f, rr = U(h, 2) * 0.6f * t.islandHalf.x;
                var q = new Vector3(t.island.x + Mathf.Cos(a) * rr, peakY + 3f, t.island.z + Mathf.Sin(a) * rr);
                Cluster(s, q, h, 2.4f, true, Vector3.right, false);
            }
            for (int i = 0; i < 3 && _samples < sampleBudget; i++)
            {
                uint h = Hash(seed ^ 0x2545F491u, 78u, (uint)i);
                var q = new Vector3(t.summit2.x + (U(h, 1) - 0.5f) * 5f, t.summit2.y + 2.5f, t.summit2.z + (U(h, 2) - 0.5f) * 5f);
                Cluster(s, q, h, 2.2f, true, Vector3.right, false);
            }
            for (int i = 0; i < 8 && _samples < sampleBudget; i++)
            {
                uint h = Hash(seed ^ 0x2545F491u, 77u, (uint)i);
                float a = U(h, 1) * 6.2831853f, rr = t.islandHalf.x + 3f + U(h, 2) * 10f;
                var q = new Vector3(t.island.x + Mathf.Cos(a) * rr, t.endLake.lakeLevel + 3f, t.island.z + Mathf.Sin(a) * rr);
                Cluster(s, q, h, 2.6f, false, Vector3.right, false);
            }
        }
    }

    void Gour(Site s, CaveTerracePool pool, float dir, uint h)
    {
        float a = pool.radii.x * 0.92f, b = pool.radii.y * 0.92f, W = pool.level;
        float lipAng = dir > 0f ? 0f : Mathf.PI;   // the downhill side: +x or -x
        int lobes = 9 + (int)(h % 5u);
        float ph = U(h, 1) * 6.2831853f;
        System.Func<Vector3, float> sdf = q =>
        {
            float dx = q.x - pool.centre.x, dz = q.z - pool.centre.z;
            float ang = Mathf.Atan2(dz, dx);
            float sc = 1f + 0.05f * Mathf.Sin(lobes * ang + ph);   // scalloped outline
            float rr = Mathf.Sqrt((dx / (a * sc)) * (dx / (a * sc)) + (dz / (b * sc)) * (dz / (b * sc)));
            float de = (rr - 1f) * Mathf.Min(a, b);
            float lipDip = 0.15f * Mathf.Max(0f, Mathf.Cos(ang - lipAng));
            float top = W + 0.2f - lipDip;
            float ring = Mathf.Abs(de) - 0.12f;
            float vert = Mathf.Max(W - 0.8f - q.y, q.y - top);
            return Mathf.Max(ring, vert);
        };
        float cell = 0.07f;
        var lo = new Vector3(pool.centre.x - a * 1.06f - 0.3f, W - 0.9f, pool.centre.z - b * 1.06f - 0.3f);
        var n = new Vector3Int(Mathf.CeilToInt((2f * a * 1.06f + 0.6f) / cell), Mathf.CeilToInt(1.25f / cell), Mathf.CeilToInt((2f * b * 1.06f + 0.6f) / cell));
        int v0 = s.fusedV.Count;
        CaveFusedCluster.Polygonize(sdf, lo, n, cell, s.fusedV, s.fusedN, s.fusedI);
        int bucket = Bucket(pool.centre + Vector3.up * 1f);
        float dark = 1f - bucket / (kBuckets - 1f);
        for (int i = v0; i < s.fusedV.Count; i++) s.fusedDark.Add(dark);
        _lo = Vector3.Min(_lo, lo); _hi = Vector3.Max(_hi, lo + new Vector3(n.x, n.y, n.z) * cell);
        _count++;
    }

    // One cluster round the air point q: a big member at the centre (the drip point: a stalagmite under it, a
    // column where they would meet), 5-40 smaller ones round it within 1.5-4 m, sizes falling off with distance;
    // a third of the clusters are straw patches, some have a curtain along `along` (the crack band).
    // hang: the share of the hanging pieces kept (round 7: the terrace descent wants its formations on the
    // floor); fusedP: the chance of the fused stalagmite mass under it
    void Cluster(Site s, Vector3 q, uint h, float scale, bool floorOk, Vector3 along, bool walkway, float hang = 1f, float fusedP = 0.7f)
    {
        // feedback: the 2.6 m headroom holds over the walkway only; elsewhere they reach to 0.6 m off the floor
        float headroom = walkway ? kHeadroom : 0.6f;
        if (F(q) >= 0f) { q.y += 2.5f; if (F(q) >= 0f) return; }
        if (!Surface(q, 1f, 80f, out float ceil)) return;
        if (!Surface(q, -1f, 14f, out float floor))
        {
            // round 4: over a fault rift's chasm there is no floor in reach - hang them from the leaning wall
            // (stalactites and draperies under the overhang), nothing below
            if (s.kind != 1 || s.great.style != 1) return;
            floor = q.y - 14f;
            floorOk = false;
        }
        float H = ceil - floor;
        if (H < 3.2f) return;
        bool straws = U(h, 4) < 0.3f;
        int n = scale > 2f ? 10 + (int)(45f * U(h, 5)) : 5 + (int)(35f * U(h, 5) * U(h, 6));
        float spread = (1.5f + 2.5f * U(h, 7)) * Mathf.Max(1f, 0.6f * scale);   // big caverns: wider clusters
        // the big one: x scale (1.2 caverns, 2.2 dripstone caverns, 3 great caverns): 1-5 m typical up to 10-24 m
        // with the tail where the ceiling is high (lengths are capped by headroom)
        float big = scale * (1.5f + 4.5f * U(h, 8) + (U(h, 9) < 0.2f ? 8f * U(h, 10) : 0f));
        if (straws) big = 0.6f + 0.6f * U(h, 8);
        bool column = false;
        for (int k = 0; k <= n && _count < maxPerSite; k++)
        {
            uint hk = Hash(h, (uint)k, 0x51u);
            if (k > 0 && U(hk, 7) >= hang) continue;
            float a = 6.2831853f * U(hk, 1), r = k == 0 ? 0f : spread * Mathf.Sqrt(U(hk, 2));
            Vector3 p = q + new Vector3(Mathf.Cos(a) * r, 0f, Mathf.Sin(a) * r);
            float ck;
            if (k == 0) ck = ceil;
            else if (!Surface(new Vector3(p.x, ceil - 1.2f, p.z), 1f, 3f, out ck)) continue;
            if (F(new Vector3(p.x, ck - 0.35f, p.z)) >= 0f) continue;   // on a wall, not a ceiling
            float fall = 1f - 0.75f * (r / Mathf.Max(spread, 1e-3f));
            float L = straws ? (0.25f + 0.5f * U(hk, 3)) * (k == 0 ? 1.5f : 1f) : big * fall * (k == 0 ? 1f : 0.25f + 0.6f * U(hk, 3));
            float room = ck - floor - headroom;
            if (k == 0 && floorOk && !straws && (L > 0.6f * H || (hang < 0.5f && U(hk, 8) < 0.35f)))
            {
                // the drip point meets its stalagmite: a column, fat at both ends
                float rc = Mathf.Clamp(0.12f * H, 0.5f, 2.2f);
                Add(s, kColumn, new Vector3(p.x, floor - 0.3f, p.z), U(hk, 4), new Vector3(rc, H + 0.6f, rc));
                column = true;
                continue;
            }
            // round 8: a floor-biased cluster (the terrace descent) drops its big drip-point stalactite; a few small
            // ones stay
            if (hang < 0.5f && (k == 0 || L > 1.5f)) continue;
            L = Mathf.Min(L, room);
            if (L < 0.2f) continue;
            float rb = straws ? 0.03f + 0.02f * U(hk, 5) : Mathf.Clamp(0.08f + 0.16f * L, 0.15f, 2.6f) * (0.8f + 0.4f * U(hk, 5));
            int mesh = straws ? 2 : (U(hk, 6) < 0.6f ? 0 : 1);
            Add(s, mesh, new Vector3(p.x, ck + 0.15f, p.z), U(hk, 4), new Vector3(rb, L + 0.15f, rb));
        }
        // a curtain along the band from the cluster's edge
        if (!straws && U(h, 11) < 0.35f * Mathf.Min(1f, 2f * hang))
        {
            float w = 2f + 4f * U(h, 12), L = Mathf.Min((0.6f + 2.2f * U(h, 13)) * Mathf.Max(1f, 0.7f * scale), H - headroom);
            Vector3 p = q + along.normalized * (spread + 0.5f * w);
            if (L > 0.3f && Surface(new Vector3(p.x, ceil - 1.5f, p.z), 1f, 4f, out float ck) && F(new Vector3(p.x, ck - 0.35f, p.z)) < 0f)
            {
                float yaw = Mathf.Atan2(along.x, along.z) * Mathf.Rad2Deg;
                Add(s, kCurtain, new Vector3(p.x, ck + 0.15f, p.z), yaw / 360f, new Vector3(w, L + 0.15f, 1f));
            }
        }
        // the stalagmites under the drip point (feedback C5): ONE fused rock - a flowstone mound with a slender
        // big stalagmite (height : base radius 5-7) and 4-13 thinner ones (8-14) growing out of it, close enough
        // that their bases coalesce; polygonized from the cluster's own SDF (CaveFusedCluster)
        if (floorOk && !column && !straws && U(h, 14) < fusedP && s.fused < maxFusedPerSite)
        {
            float lakeLevel = s.kind == 1 ? s.great.lakeLevel : (s.kind == 0 && s.node.lake ? s.node.floorAlt - 0.4f : float.MinValue);
            float Lm = Mathf.Min(scale * (1.0f + 5f * U(h, 15) * U(h, 16)), 0.45f * H);
            if (floor > lakeLevel + 0.1f && Lm > 0.6f)
                FusedMites(s, new Vector3(q.x, floor, q.z), Lm, h, lakeLevel);
        }
    }

    [Tooltip("Feedback C5: fused stalagmite clusters per site (each is a small marching-cubes mesh built on the worker).")]
    public int maxFusedPerSite = 40;

    void FusedMites(Site s, Vector3 c, float Lm, uint h, float lakeLevel)
    {
        var spikes = new List<CaveFusedCluster.Spike>();
        float rbBig = Mathf.Max(0.18f, Lm / Mathf.Lerp(5f, 7f, U(h, 18)));
        spikes.Add(new CaveFusedCluster.Spike { basePos = c + Vector3.down * 0.3f, height = Lm + 0.3f, radius = rbBig });
        int sats = 4 + (int)(9f * U(h, 19));
        float reach = rbBig;
        for (int k = 0; k < sats; k++)
        {
            uint hk = Hash(h, (uint)k, 0x77u);
            float Ls = Lm * Mathf.Lerp(0.7f, 0.15f, Mathf.Sqrt(U(hk, 3)));
            float rs = Mathf.Max(0.12f, Ls / Mathf.Lerp(8f, 14f, U(hk, 4)));
            // close: the bases touch or overlap the big one's or a neighbour's
            float a = 6.2831853f * U(hk, 1), r = rbBig * 0.6f + rs + (0.2f + 1.4f * U(hk, 2)) * rbBig;
            var p = new Vector3(c.x + Mathf.Cos(a) * r, c.y + 1.2f, c.z + Mathf.Sin(a) * r);
            if (F(p) >= 0f || !Surface(p, -1f, 3f, out float fy) || fy < lakeLevel + 0.1f) continue;
            if (Ls < 0.3f) continue;
            spikes.Add(new CaveFusedCluster.Spike { basePos = new Vector3(p.x, fy - 0.3f, p.z), height = Ls + 0.3f, radius = rs });
            reach = Mathf.Max(reach, r + rs);
        }
        float moundR = reach + 0.4f, moundH = Mathf.Clamp(0.25f * rbBig + 0.25f, 0.3f, 1.2f);
        var mc = c + Vector3.down * (0.35f * moundH);
        float blend = Mathf.Clamp(0.6f * rbBig, 0.15f, 0.6f);
        float minR = 0.12f;
        foreach (var sp in spikes) minR = Mathf.Min(minR, sp.radius);
        float cell = Mathf.Clamp(0.9f * minR, 0.08f, 0.2f);
        float top = Lm + 0.5f;
        Vector3 lo = new Vector3(c.x - moundR - 0.5f, c.y - 0.6f, c.z - moundR - 0.5f);
        var n = new Vector3Int(Mathf.CeilToInt((2f * moundR + 1f) / cell), Mathf.CeilToInt((top + 0.6f) / cell), Mathf.CeilToInt((2f * moundR + 1f) / cell));
        if ((long)n.x * n.y * n.z > 1500000L) { cell *= Mathf.Pow((long)n.x * n.y * n.z / 1500000f, 1f / 3f); n = new Vector3Int(Mathf.CeilToInt((2f * moundR + 1f) / cell), Mathf.CeilToInt((top + 0.6f) / cell), Mathf.CeilToInt((2f * moundR + 1f) / cell)); }
        int v0 = s.fusedV.Count;
        CaveFusedCluster.Polygonize(q => CaveFusedCluster.Sdf(q, spikes, mc, moundR, moundH, blend), lo, n, cell, s.fusedV, s.fusedN, s.fusedI);
        // its darkness (the terrain's vertex G) from the cluster's sky visibility
        int b = Bucket(c + Vector3.up * 1f);
        float dark = 1f - b / (kBuckets - 1f);
        for (int i = v0; i < s.fusedV.Count; i++) s.fusedDark.Add(dark);
        s.fused++;
        _count += spikes.Count;
        _lo = Vector3.Min(_lo, lo); _hi = Vector3.Max(_hi, lo + new Vector3(n.x, n.y, n.z) * cell);
    }

    // Feedback C4: loose breakdown rocks on a cavern's floor, 0.25-2 m (most small), crowding toward the walls;
    // the big ones (> 0.8 m) only off the walkway through the middle, none in the lake. Sunk a quarter of
    // their height into the floor.
    void Rocks(Site s, uint seed, Vector3 c, Vector3 e1, Vector3 e2, float rx, float rz, float floorAlt, bool lake, float lakeR)
    {
        float step = 3f;
        int nx = Mathf.CeilToInt(rx / step), nz = Mathf.CeilToInt(rz / step);
        float lakeLevel = s.kind == 1 ? s.great.lakeLevel : (s.kind == 0 && s.node.lake ? s.node.floorAlt - 0.4f : float.MinValue);
        for (int ix = -nx; ix < nx && _count < maxPerSite && _samples < sampleBudget; ix++)
            for (int iz = -nz; iz < nz && _count < maxPerSite && _samples < sampleBudget; iz++)
            {
                uint h = Hash(seed ^ 0xB5297A4Du, unchecked((uint)ix), unchecked((uint)iz));
                float x = (ix + U(h, 1)) * step, z = (iz + U(h, 2)) * step;
                float ex = x / rx, ez = z / rz, e = ex * ex + ez * ez;
                if (e > 0.9f) continue;
                if (U(h, 3) >= rockDensity * step * step * (0.4f + 1.2f * e)) continue;
                float r = 0.25f + 1.75f * Mathf.Pow(U(h, 4), 3f);
                if (r > 0.8f && e < 0.3f && s.kind != 1) r = 0.8f;
                Vector3 q = c + e1 * x + e2 * z;
                q.y = floorAlt + 2.5f;
                if (F(q) >= 0f) continue;
                if (!Surface(q, -1f, 12f, out float floor)) continue;
                if (floor < lakeLevel + 0.2f) continue;
                // the mesh: unit radius, pivot at its base centre; sunk a quarter of its radius
                float hgt = r * (0.6f + 0.3f * U(h, 5));
                var m = Matrix4x4.TRS(new Vector3(q.x, floor - 0.25f * r, q.z), Quaternion.Euler(0f, 360f * U(h, 6), 0f), new Vector3(r, hgt, r * (0.7f + 0.3f * U(h, 7))));
                int mesh = kRock0 + (int)(h % (uint)kRocks);
                s.lists[Bucket(new Vector3(q.x, floor + hgt + 0.3f, q.z)) * kMeshes + mesh].Add(m);
                _count++;
                _lo = Vector3.Min(_lo, new Vector3(q.x - r, floor - r, q.z - r)); _hi = Vector3.Max(_hi, new Vector3(q.x + r, floor + 2f * r, q.z + r));
            }
    }

    void Add(Site s, int mesh, Vector3 pos, float yaw01, Vector3 size)
    {
        var m = Matrix4x4.TRS(pos, Quaternion.Euler(0f, 360f * yaw01, 0f), size);
        bool down = mesh < kMite0;
        Vector3 probe = pos + Vector3.up * (down ? -0.4f : 0.6f);
        s.lists[Bucket(probe) * kMeshes + mesh].Add(m);
        _count++;
        Vector3 ext = new Vector3(size.x, 0f, size.x);
        Vector3 a = pos - ext, b = pos + ext + Vector3.up * (down ? -size.y : size.y);
        _lo = Vector3.Min(_lo, Vector3.Min(a, b)); _hi = Vector3.Max(_hi, Vector3.Max(a, b));
    }

    // The sky visibility at p (CaveLight, from one field sample), as a draw bucket.
    int Bucket(Vector3 p)
    {
        CaveLight.Begin();
        F(p);
        return Mathf.Clamp(Mathf.RoundToInt(CaveLight.Visibility() * (kBuckets - 1)), 0, kBuckets - 1);
    }

    // The first solid along +y (dir 1) or -y (dir -1) within `max` m, bisected to ~3 cm.
    bool Surface(Vector3 q, float dir, float max, out float y)
    {
        float air = q.y;
        for (float t = 1f; t <= max; t += 1f)
        {
            float yy = q.y + dir * t;
            if (F(new Vector3(q.x, yy, q.z)) >= 0f)
            {
                float a = air, b = yy;
                for (int i = 0; i < 5; i++)
                {
                    float m = 0.5f * (a + b);
                    if (F(new Vector3(q.x, m, q.z)) >= 0f) b = m; else a = m;
                }
                y = 0.5f * (a + b);
                return true;
            }
            air = yy;
        }
        y = 0f;
        return false;
    }

    static uint Hash(uint s, uint a, uint b) => TerrainNoise.Hash(TerrainNoise.Hash(a, b, s), 0x27D4EB2Fu, s);
    static float U(uint h, uint k) => (TerrainNoise.Hash(h, k, 0x165667B1u) >> 8) * (1f / 16777216f);

    // ---- meshes (unit size: base radius 1 at y = 0, tip at y = -1 (down) or +1) ----
    // vertex colour as Rock.shader reads it: R cavity (0 deep), G edge wear, B top-facing, A height above the base

    // Lathe a profile r(t), t = 0 base .. 1 tip, with lumps and a slight bend.
    static Mesh Lathe(string name, uint seed, bool down, int rings, Func<float, float> profile)
    {
        const int sides = 9;
        var verts = new List<Vector3>();
        var cols = new List<Color>();
        var tris = new List<int>();
        float bendX = (U(seed, 1) - 0.5f) * 0.2f, bendZ = (U(seed, 2) - 0.5f) * 0.2f;
        for (int j = 0; j <= rings; j++)
        {
            float t = j / (float)rings;
            float r = j == rings ? 0.02f : profile(t);
            float y = down ? -t : t;
            for (int i = 0; i < sides; i++)
            {
                float a = (i + 0.5f * (j & 1)) * Mathf.PI * 2f / sides;
                float lump = 1f + 0.16f * (U(seed, (uint)(j * 31 + i + 3)) - 0.5f);
                verts.Add(new Vector3(Mathf.Cos(a) * r * lump + bendX * t * t, y, Mathf.Sin(a) * r * lump + bendZ * t * t));
                cols.Add(new Color(Mathf.Clamp01(0.6f + 2f * (lump - 1f)), 0.15f + 0.3f * t, down ? 0f : 0.6f, t));
            }
        }
        for (int j = 0; j < rings; j++)
            for (int i = 0; i < sides; i++)
            {
                int a = j * sides + i, b = j * sides + (i + 1) % sides, c = a + sides, d = b + sides;
                if (down) { tris.Add(a); tris.Add(b); tris.Add(c); tris.Add(b); tris.Add(d); tris.Add(c); }
                else { tris.Add(a); tris.Add(c); tris.Add(b); tris.Add(b); tris.Add(c); tris.Add(d); }
            }
        var m = new Mesh { name = name, hideFlags = HideFlags.DontSave };
        m.SetVertices(verts);
        m.SetColors(cols);
        m.SetTriangles(tris, 0);
        m.RecalculateNormals();
        m.RecalculateBounds();
        return m;
    }

    // kind 0: a ringed taper (drip rings: bulges every ~1/6 of the length); 1: bulbous (a double cone, fat a third
    // down, then a long drip tip); 2: slender (straws and needles).
    internal static Mesh BuildSpike(uint seed, bool down, int kind)
    {
        if (kind == 1)
            return Lathe(down ? "Stalactite bulbous" : "Stalagmite bulbous", seed, down, 14,
                t => (t < 0.3f ? 0.75f + 0.8f * t : 1f * Mathf.Pow((1f - t) / 0.7f, 1.6f)) * (1f + 0.08f * Mathf.Sin(t * 37f)) + 0.04f);
        if (kind == 2)
            return Lathe("Straw", seed, down, 6, t => 1f - 0.4f * t);
        return Lathe(down ? "Stalactite" : "Stalagmite", seed, down, 16,
            t => Mathf.Pow(1f - t, down ? 1.5f : 0.9f) * (1f + 0.14f * Mathf.Max(0f, Mathf.Sin(t * 37.7f + seed % 5))) + 0.05f);
    }

    // A column: fat at both ends (stalactite above, stalagmite below), a waist where they joined; 0..1 tall.
    internal static Mesh BuildColumn(uint seed)
        => Lathe("Column", seed, false, 18, t =>
        {
            float u = Mathf.Abs(t - 0.55f) / 0.55f;
            return 0.35f + 0.65f * u * u + 0.1f * Mathf.Max(0f, Mathf.Sin(t * 41f));
        });

    // A curtain (drapery): a thin wavy sheet hanging from y = 0 to -1, x in [-0.5, 0.5], folds along x, a ragged
    // lower edge; double-sided (two windings).
    internal static Mesh BuildCurtain(uint seed)
    {
        const int cols = 24, rows = 8;
        var verts = new List<Vector3>();
        var colors = new List<Color>();
        var tris = new List<int>();
        for (int side = 0; side < 2; side++)
            for (int j = 0; j <= rows; j++)
                for (int i = 0; i <= cols; i++)
                {
                    float u = i / (float)cols, t = j / (float)rows;
                    float edge = 0.75f + 0.25f * Mathf.Sin(u * 21f + seed) * Mathf.Sin(u * 7f);
                    float y = -t * edge;
                    float fold = 0.09f * Mathf.Sin(u * 31.4f) * (0.4f + t);
                    float thick = (side == 0 ? 1f : -1f) * 0.025f * (1f - 0.7f * t);
                    verts.Add(new Vector3(u - 0.5f, y, fold + thick));
                    colors.Add(new Color(0.8f, 0.2f + 0.4f * t, 0f, t));
                }
        int per = (cols + 1) * (rows + 1);
        for (int side = 0; side < 2; side++)
            for (int j = 0; j < rows; j++)
                for (int i = 0; i < cols; i++)
                {
                    int a = side * per + j * (cols + 1) + i, b = a + 1, c = a + cols + 1, d = c + 1;
                    if (side == 0) { tris.Add(a); tris.Add(c); tris.Add(b); tris.Add(b); tris.Add(c); tris.Add(d); }
                    else { tris.Add(a); tris.Add(b); tris.Add(c); tris.Add(b); tris.Add(d); tris.Add(c); }
                }
        var m = new Mesh { name = "Curtain", hideFlags = HideFlags.DontSave };
        m.SetVertices(verts);
        m.SetColors(colors);
        m.SetTriangles(tris, 0);
        m.RecalculateNormals();
        m.RecalculateBounds();
        return m;
    }
}

using System;
using System.Collections.Generic;
using UnityEngine;
using Object = UnityEngine.Object;

// GpuFloraLab's south side (the plan: GpuFloraLayout.Shore.cs): behind the start view the lawn runs down a beach into a sea
// one can swim and dive in (LabSwimmer), with the water plants (WaterPlantSystem), boulders, a small pond, and the reeds and
// kept places along the waterline. The land is an island: the sea goes all round it. Sea and pond are one GemsWater, whose map of
// still water has the pond's own level in it; the surface, its waves, the fog, the view from below and the light net on the
// ground are all its own, with the values of GemsWaterLab. SeaLight gives the plants and the bed the same light and lets the
// water move the plants (SeaSurge). Far from the shore nothing of the plants is dispatched.
//   X next sea view (beach, waterline, pond, then each stand), Shift+X water plants on / off
//   in the water: WASD swim where you look, Space / E up, Q down, Shift faster; walk out where it is shallow; F flies
public partial class GpuFloraLab
{
    [Header("Sea and pond (X)")]
    public bool waterPlantsEnabled = true;
    [Tooltip("Config/WaterPlants/WaterPlants.asset, found in the Editor. R rebuilds the plants after an edit.")]
    public WaterPlantSettings waterPlants;
    [Tooltip("The waves of the sea, as in GemsWaterLab.")]
    public GemsWaveSettings seaWaves = new();
    [Tooltip("GemsWater's shaders (Shaders/Water/Gems), found in the Editor.")]
    public Shader gemsSurface, gemsNormals, gemsFoam, gemsCaustics, gemsUnder, gemsSplash;
    public Shader seaBedShader;
    public Texture2D sandTexture, sandNormal, mudTexture, mudNormal, dryGrassTexture, dryGrassNormal, stoneTexture, stoneNormal;
    [Tooltip("Metres: the reeds' stem length over the meadow straws' (the straw layer's own reed is knee-high).")]
    public float reedHeight = 2.3f;

    struct SeaLabel { public string text, key, details; public Vector2 at; public float ground, level, maxDist; }

    readonly List<Mesh> _seaMeshes = new();
    readonly List<Run> _reeds = new();
    readonly List<SeaLabel> _seaLabels = new();
    GameObject _seaRoot;
    Material _bedMat, _bedEdgeMat, _stoneMat;
    WaterPlantSystem _water;
    GemsWater _gems;
    GrassBender _swimBender;      // the swimmer in the wind field's trample map: the plants give way
    bool _gustsHidden;
    SeaLight _seaLight;
    LabSwimmer _swimmer;

    // The ground's heights on the coast's 0.5 m grid: the coast meshes and the GPU scatter read the same points.
    const float kCoastCell = 0.5f, kCoastTile = 16f, kHeightsZMax = -36f;
    WaterPlantSystem.Ground _coast;

    void FillSeaDefaults()
    {
#if UNITY_EDITOR
        const string root = "Assets/TerrainGen/";
        T Load<T>(T cur, string path) where T : Object => cur != null ? cur : UnityEditor.AssetDatabase.LoadAssetAtPath<T>(root + path);
        waterPlants = Load(waterPlants, "Config/WaterPlants/WaterPlants.asset");
        gemsSurface = Load(gemsSurface, "Shaders/Water/Gems/GemsWater.shader");
        gemsNormals = Load(gemsNormals, "Shaders/Water/Gems/GemsWaterNormals.shader");
        gemsFoam = Load(gemsFoam, "Shaders/Water/Gems/GemsFoam.shader");
        gemsCaustics = Load(gemsCaustics, "Shaders/Water/Gems/GemsCaustics.shader");
        gemsUnder = Load(gemsUnder, "Shaders/Water/Gems/GemsUnder.shader");
        gemsSplash = Load(gemsSplash, "Shaders/Water/Gems/GemsSplash.shader");
        seaBedShader = Load(seaBedShader, "Shaders/SeaBed.shader");
        sandTexture = Load(sandTexture, "Textures/SandAlbedo.png");
        sandNormal = Load(sandNormal, "Textures/SandNormal.png");
        mudTexture = Load(mudTexture, "Textures/Ground/Ground_Soil_Albedo.jpg");
        mudNormal = Load(mudNormal, "Textures/Ground/Ground_Soil_Normal.jpg");
        dryGrassTexture = Load(dryGrassTexture, "Textures/Ground/Ground_DryGrass_Albedo.jpg");
        dryGrassNormal = Load(dryGrassNormal, "Textures/Ground/Ground_DryGrass_Normal.jpg");
        stoneTexture = Load(stoneTexture, "Textures/RockAlbedo.png");
        stoneNormal = Load(stoneNormal, "Textures/RockNormal.png");
#endif
    }

    // ---- ground ----

    Material BedMaterial(string name, bool stone, bool edge)
    {
        var sh = seaBedShader != null ? seaBedShader : Shader.Find("MarchingCubes/SeaBed");
        if (sh == null)
        {
            var plain = new Material(LitShader()) { name = name, color = stone ? new Color(0.36f, 0.35f, 0.33f) : new Color(0.66f, 0.60f, 0.48f) };
            plain.SetFloat("_Smoothness", 0.05f);
            return plain;
        }
        var m = new Material(sh) { name = name };
        void Tex(string p, Texture t) { if (t != null) m.SetTexture(p, t); }
        Tex("_SandTex", sandTexture); Tex("_SandNormal", sandNormal); Tex("_MudTex", mudTexture); Tex("_MudNormal", mudNormal);
        Tex("_DryTex", dryGrassTexture); Tex("_DryNormal", dryGrassNormal); Tex("_StoneTex", stoneTexture); Tex("_StoneNormal", stoneNormal);
        m.SetFloat("_Stone", stone ? 1f : 0f);
        if (edge)
        {
            // over the garden's own ground: the last of the opaque draws, so the water's see-through picture has it too
            m.SetFloat("_Edge", 1f);
            m.SetFloat("_SrcBlend", (float)UnityEngine.Rendering.BlendMode.SrcAlpha);
            m.SetFloat("_DstBlend", (float)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
            m.SetFloat("_ZWrite", 0f);
            m.SetFloat("_Offset", -1f);
            m.renderQueue = 2490;
            foreach (var p in new[] { "DepthOnly", "DepthNormals", "ShadowCaster" }) m.SetShaderPassEnabled(p, false);
        }
        return m;
    }

    void EnsureBedMaterials()
    {
        if (_bedMat != null) return;
        _bedMat = BedMaterial("GpuFloraSeaBed", false, false);
        _bedEdgeMat = BedMaterial("GpuFloraSeaBedEdge", false, true);
        _stoneMat = BedMaterial("GpuFloraSeaStone", true, false);
    }

    // Vertex colour for SeaBed: r mud, g dry grass, a how much beach or mud there is.
    static Vector4 BedColor(float x, float z)
    {
        float s = GpuFloraLayout.Sand(x, z), m = GpuFloraLayout.Mud(x, z), a = Mathf.Max(s, m);
        return new Vector4(m > s ? 1f : m / Mathf.Max(1e-3f, m + s), 1f - a, 0f, a);
    }

    // The beach and the pond's mud on one of the garden's tiles. Triangles that are all beach go into the opaque mesh (and
    // not into the tile's own ground: BuildGround leaves them out); partly covered ones get the soft-edged layer on top.
    void AddBedLayer(Transform tile, Vert[] verts, List<uint> full, List<uint> part, Bounds bounds)
    {
        if (full.Count == 0 && part.Count == 0) return;
        EnsureBedMaterials();
        var v = (Vert[])verts.Clone();
        for (int i = 0; i < v.Length; i++) v[i].color = BedColor(tile.position.x + v[i].pos.x, tile.position.z + v[i].pos.z);
        if (full.Count > 0) Child(tile, "Shore", MakeMesh("GpuFloraShore", v, full, bounds, _meshes), _bedMat);
        if (part.Count > 0)
        {
            var soft = (Vert[])v.Clone();
            for (int i = 0; i < soft.Length; i++) soft[i].color.y = 0f;      // the lawn shows through instead
            var go = Child(tile, "Shore edge", MakeMesh("GpuFloraShoreEdge", soft, part, bounds, _meshes), _bedEdgeMat);
            go.GetComponent<MeshRenderer>().shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        }
    }

    static GameObject Child(Transform parent, string name, Mesh mesh, Material mat)
    {
        var go = new GameObject(name);
        go.transform.SetParent(parent, false);
        go.AddComponent<MeshFilter>().sharedMesh = mesh;
        go.AddComponent<MeshRenderer>().sharedMaterial = mat;
        return go;
    }

    void BuildCoast()
    {
        const float x0 = -GpuFloraLayout.CoastX, z0 = GpuFloraLayout.CoastZMin;
        int w = Mathf.RoundToInt(2f * GpuFloraLayout.CoastX / kCoastCell) + 1, h = Mathf.RoundToInt((kHeightsZMax - z0) / kCoastCell) + 1;
        _coast = new WaterPlantSystem.Ground { min = new Vector2(x0, z0), spacing = kCoastCell, width = w, height = h, y = new float[w * h] };
        for (int z = 0; z < h; z++)
            for (int x = 0; x < w; x++) _coast.y[z * w + x] = GroundHeight(x0 + x * kCoastCell, z0 + z * kCoastCell);

        int n = Mathf.RoundToInt(kCoastTile / kCoastCell);
        var verts = new Vert[(n + 1) * (n + 1)];
        var idx = new List<uint>(n * n * 6);
        for (int z = 0; z < n; z++)
            for (int x = 0; x < n; x++)
            {
                uint a = (uint)(z * (n + 1) + x), b = a + 1, c = a + (uint)(n + 1), d = c + 1;
                idx.Add(a); idx.Add(c); idx.Add(b); idx.Add(b); idx.Add(c); idx.Add(d);
            }
        float half = FieldHalfExtent;
        for (float tz = z0; tz < GpuFloraLayout.CoastZMax - 0.01f; tz += kCoastTile)
            for (float tx = x0; tx < GpuFloraLayout.CoastX - 0.01f; tx += kCoastTile)
            {
                if (tz >= -half - 0.01f && tx >= -half - 0.01f && tx + kCoastTile <= half + 0.01f) continue;   // the garden has it
                int gx = Mathf.RoundToInt((tx - x0) / kCoastCell), gz = Mathf.RoundToInt((tz - z0) / kCoastCell);
                float lo = float.MaxValue, hi = float.MinValue;
                for (int z = 0; z <= n; z++)
                    for (int x = 0; x <= n; x++)
                    {
                        float wx = tx + x * kCoastCell, wz = tz + z * kCoastCell, y = _coast.y[(gz + z) * w + gx + x];
                        verts[z * (n + 1) + x] = new Vert { pos = new Vector3(x * kCoastCell, y, z * kCoastCell), normal = GroundNormal(wx, wz), color = BedColor(wx, wz) };
                        lo = Mathf.Min(lo, y); hi = Mathf.Max(hi, y);
                    }
                var bounds = new Bounds(new Vector3(kCoastTile * 0.5f, (lo + hi) * 0.5f, kCoastTile * 0.5f), new Vector3(kCoastTile, hi - lo + 0.01f, kCoastTile));
                var go = Child(_seaRoot.transform, "Coast", MakeMesh("GpuFloraCoast", verts, idx, bounds, _seaMeshes), _bedMat);
                go.transform.position = new Vector3(tx, 0f, tz);
                go.GetComponent<MeshRenderer>().shadowCastingMode = hi > GpuFloraLayout.SeaLevel + 0.5f ? UnityEngine.Rendering.ShadowCastingMode.On : UnityEngine.Rendering.ShadowCastingMode.Off;
            }
    }

    // The rest of the island's rim, round the garden and the coast, down to water too deep to see into: coarser, drawn once.
    // One cell of it goes on under the finer tiles, a little lower, so that no gap shows between them.
    void BuildRim()
    {
        const float cell = 2f, x0 = -152f, z0 = -176f;
        const int nx = 152, nz = 168;
        float half = FieldHalfExtent, north = half + tilesNorth * tileSize;
        // metres inside the ground that is there already (below 0: outside)
        float Inside(float x, float z) => Mathf.Max(Mathf.Min(half - Mathf.Abs(x), Mathf.Min(z + half, north - z)),
            Mathf.Min(GpuFloraLayout.CoastX - Mathf.Abs(x), Mathf.Min(z - GpuFloraLayout.CoastZMin, GpuFloraLayout.CoastZMax - z)));
        var verts = new Vert[(nx + 1) * (nz + 1)];
        var idx = new List<uint>();
        float lo = float.MaxValue, hi = float.MinValue;
        for (int z = 0; z <= nz; z++)
            for (int x = 0; x <= nx; x++)
            {
                float wx = x0 + x * cell, wz = z0 + z * cell, inside = Inside(wx, wz), y = GroundHeight(wx, wz) - (inside < -0.01f ? 0f : inside < 0.01f ? 0.03f : 0.25f);
                verts[z * (nx + 1) + x] = new Vert { pos = new Vector3(wx, y, wz), normal = GroundNormal(wx, wz), color = BedColor(wx, wz) };
                lo = Mathf.Min(lo, y); hi = Mathf.Max(hi, y);
                if (x == nx || z == nz || Inside(wx + 0.5f * cell, wz + 0.5f * cell) > cell) continue;
                uint a = (uint)(z * (nx + 1) + x), b = a + 1, c = a + (uint)(nx + 1), d = c + 1;
                idx.Add(a); idx.Add(c); idx.Add(b); idx.Add(b); idx.Add(c); idx.Add(d);
            }
        var bounds = new Bounds(new Vector3(x0 + 0.5f * nx * cell, 0.5f * (lo + hi), z0 + 0.5f * nz * cell), new Vector3(nx * cell, hi - lo + 0.01f, nz * cell));
        Child(_seaRoot.transform, "Rim", MakeMesh("GpuFloraRim", verts, idx, bounds, _seaMeshes), _bedMat).GetComponent<MeshRenderer>().shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
    }

    Vector3 RockCentre(in GpuFloraLayout.SeaRock r) => new(r.pos.x, GpuFloraLayout.RockCentreY(r, GroundHeight), r.pos.y);

    void BuildRocks()
    {
        var pos = new List<Vector3>(); var nrm = new List<Vector3>(); var tris = new List<uint>();
        foreach (var r in _plan.rocks)
        {
            pos.Clear(); nrm.Clear(); tris.Clear();
            SeaRockShape.Build(r, 14, pos, nrm, tris);
            var v = new Vert[pos.Count];
            var b = new Bounds(pos[0], Vector3.zero);
            for (int i = 0; i < v.Length; i++) { v[i] = new Vert { pos = pos[i], normal = nrm[i], color = new Vector4(0f, 0f, 0f, 1f) }; b.Encapsulate(pos[i]); }
            Child(_seaRoot.transform, "Boulder", MakeMesh("GpuFloraBoulder", v, tris, b, _seaMeshes), _stoneMat).transform.position = RockCentre(r);
        }
    }

    // What one walks on: the ground, swelling softly over the boulders (their real sides are too steep to follow with the eye).
    float WalkGround(float x, float z)
    {
        float g = GroundHeight(x, z);
        if (_plan == null || z > -60f) return g;
        foreach (var r in _plan.rocks)
        {
            float dx = x - r.pos.x, dz = z - r.pos.y, far = 1.3f * Mathf.Max(r.half.x, r.half.z), q = 1f - (dx * dx + dz * dz) / (far * far);
            if (q > 0f) g += 1.2f * r.half.y * q * q * (3f - 2f * q);
        }
        return g;
    }

    // A swimmer's eye is kept out of the boulders: it slides along them.
    Vector3 KeepOutOfRocks(Vector3 p)
    {
        if (_plan == null || p.z > -60f) return p;
        foreach (var r in _plan.rocks)
        {
            float dx = p.x - r.pos.x, dz = p.z - r.pos.y, far = Mathf.Max(r.half.x, r.half.z) + 0.4f;
            if (dx * dx + dz * dz > far * far) continue;
            Vector3 c = RockCentre(r);
            float a = r.yawDeg * Mathf.Deg2Rad, ca = Mathf.Cos(a), sa = Mathf.Sin(a);
            var l = new Vector3((dx * ca - dz * sa) / (r.half.x + 0.35f), (p.y - c.y) / (r.half.y + 0.35f), (dx * sa + dz * ca) / (r.half.z + 0.35f));
            float m = l.magnitude;
            if (m >= 1f || m < 1e-3f) continue;
            p = c + (p - c) / m;
        }
        return p;
    }

    // ---- water ----

    // Sea and pond as one GemsWater, set up as GemsWaterLab does it. Its square is a little smaller than the lab's, so its maps
    // are too; it has all of the island in it, so past its edge there is only open sea.
    void BuildWater()
    {
        if (gemsSurface != null && gemsNormals != null && gemsFoam != null && gemsCaustics != null && gemsUnder != null && gemsSplash != null)
        {
            var go = new GameObject("Water");
            go.transform.SetParent(_seaRoot.transform, false);
            _gems = go.AddComponent<GemsWater>();
            _gems.surface = gemsSurface; _gems.normals = gemsNormals; _gems.foamMaps = gemsFoam; _gems.causticMap = gemsCaustics; _gems.under = gemsUnder; _gems.splash = gemsSplash;
            _gems.waves = seaWaves;
            _gems.seaLevel = GpuFloraLayout.SeaLevel;
            _gems.middle = GpuFloraLayout.WaterMiddle;
            _gems.foamArea = new Vector3(0f, -70f, 200f);
            Vector2 pond = GpuFloraLayout.PondCentre;
            _gems.pools = new[] { new Vector4(pond.x, GpuFloraLayout.PondLevel + 1f, pond.y, 14f) };
            var plan = _plan;
            // read on several threads: only plain numbers in them
            _gems.Build(p => GroundHeight(p.x, p.y), p => Mathf.Max(GroundHeight(p.x, p.y), GpuFloraLayout.RockTop(plan, p.x, p.y, GroundHeight)),
                p => new GemsStill { level = GpuFloraLayout.StillLevel(p.x, p.y), upper = -100f, pond = GpuFloraLayout.StillLevel(p.x, p.y) > GpuFloraLayout.SeaLevel + 0.01f },
                GpuFloraLayout.WaterSize, 0.4f, 16f, 20000f, new Vector3(0f, GpuFloraLayout.SeaLevel + 1.5f, -74f));
        }
        else Debug.LogWarning("GpuFloraLab: no water (GemsWater's shaders are missing, Shaders/Water/Gems)");
        _seaLight = GetComponent<SeaLight>();
        if (_seaLight == null) _seaLight = gameObject.AddComponent<SeaLight>();
        _seaLight.enabled = false;
        _seaLight.water = _gems; _seaLight.cam = _cam; _seaLight.settings = waterPlants;
        _seaLight.enabled = true;     // publishes now
    }

    // ---- plants ----

    void BuildSea()
    {
        FillSeaDefaults();
        EnsureBedMaterials();
        _seaRoot = new GameObject("GpuFloraSea");
        _seaRoot.transform.SetParent(transform, false);
        BuildCoast();
        BuildRim();
        BuildRocks();
        BuildWater();
        BuildWaterPlants();
        BuildSeaLabels();
        BuildSwimmer();
    }

    void BuildSwimmer()
    {
        if (_cam == null || _ctl == null) return;
        _swimmer = _cam.GetComponent<LabSwimmer>();
        if (_swimmer == null) _swimmer = _cam.gameObject.AddComponent<LabSwimmer>();
        _swimmer.Init(_ctl, WalkGround, WalkGround, GpuFloraLayout.FlatWater, KeepOutOfRocks, GpuFloraLayout.KeepIn, Swell);
        _swimmer.Paused = () => NoteBoxOpen;
        _swimmer.enabled = true;
        if (_swimBender != null) return;
        var body = new GameObject("Swimmer's push");      // a child: one bender per object, and the camera has the walker's
        body.SetActive(false);
        body.transform.SetParent(_cam.transform, false);
        _swimBender = body.AddComponent<GrassBender>();
        _swimBender.radius = 1.3f;
        _swimBender.heightAboveGroundFade = 0f;           // also far over the bottom; how high it reaches: SeaPush in WaterPlantCommon.hlsl
    }

    void BuildWaterPlants()
    {
        _water?.Dispose(); _water = null;
        if (!WaterPlantSystem.Supported(waterPlants)) { Debug.LogWarning("GpuFloraLab: no water plants (Config/WaterPlants/WaterPlants.asset, its shader or compute is missing)"); return; }
        _coast.buffer = null;
        _water = new WaterPlantSystem(waterPlants, _coast) { occlusionEnabled = _occlusion };
        for (int s = 0; s < _plan.water.Count; s++)
        {
            var w = _plan.water[s];
            float level = w.pond ? GpuFloraLayout.PondLevel : GpuFloraLayout.SeaLevel;
            if (w.onRocks && w.kinds[0] >= GpuFloraLayout.WaterKind.BullKelp) { PlaceLarge(s, w, level); continue; }
            if (w.onRocks) { PlaceOnRocks(s, w, level); continue; }
            if (w.kinds[0] == GpuFloraLayout.WaterKind.GiantPad) { PlaceGiantPads(w, level); continue; }
            if (w.kinds[0] == GpuFloraLayout.WaterKind.LilyPad) { PlaceLilies(w, level); continue; }
            foreach (var k in w.kinds)
                for (int v = 0; v < WaterPlantMeshes.Variants(k); v++) _water.AddScatter(w, k, level, 1000 + 37 * s + (int)k, v);
        }
    }

    // Sponges and corals of a metre and more, a few to a boulder; the kind's meshes take turns.
    void PlaceLarge(int stand, in GpuFloraLayout.WaterStand w, float level)
    {
        foreach (var kind in w.kinds)
        {
            var look = waterPlants.Of(kind);
            var lists = new List<WaterPlantSystem.Plant>[WaterPlantMeshes.Variants(kind)];
            for (int v = 0; v < lists.Length; v++) lists[v] = new List<WaterPlantSystem.Plant>();
            int n = 0;
            foreach (var g in GpuFloraLayout.LargeOnRocks(_plan, stand, kind, look.size, look.perM2, look.lean, GroundHeight))
                lists[n++ % lists.Length].Add(WaterPlantSystem.Make(g.pos, g.up, g.yaw01, g.size, 0f, RandBits(g.id)));
            for (int v = 0; v < lists.Length; v++) _water.AddPlaced(w.name, kind, lists[v], level, v);
        }
    }

    // The great pads with their stalks down to the mud, and a few of the lily's flowers, larger, close beside them.
    void PlaceGiantPads(in GpuFloraLayout.WaterStand w, float level)
    {
        var pads = new List<WaterPlantSystem.Plant>();
        var flowers = new List<WaterPlantSystem.Plant>();
        var all = GpuFloraLayout.GiantPads(_plan, waterPlants.Of(GpuFloraLayout.WaterKind.GiantPad).size, 9, GroundHeight);
        foreach (var g in all) pads.Add(WaterPlantSystem.Make(g.pos, g.up, g.yaw01, g.size, g.depth, RandBits(g.id)));
        foreach (var g in GpuFloraLayout.GiantFlowers(_plan, all, 4, GroundHeight)) flowers.Add(WaterPlantSystem.Make(g.pos, g.up, g.yaw01, g.size, g.depth, RandBits(g.id)));
        _water.AddPlaced(w.name, GpuFloraLayout.WaterKind.GiantPad, pads, level);
        _water.AddPlaced(w.name, GpuFloraLayout.WaterKind.LilyFlower, flowers, level);
    }

    // Spread over each boulder's upper side, set into the stone's own surface; the stand's kinds share the rock.
    void PlaceOnRocks(int stand, in GpuFloraLayout.WaterStand w, float level)
    {
        var lists = new List<WaterPlantSystem.Plant>[w.kinds.Length];
        for (int k = 0; k < lists.Length; k++) lists[k] = new List<WaterPlantSystem.Plant>();
        var taken = new List<Vector4>();
        foreach (var r in _plan.rocks)
        {
            if (r.stand != stand) continue;
            taken.Clear();
            Vector3 c = RockCentre(r);
            float area = 4f * (r.half.x * r.half.z + 0.5f * r.half.y * (r.half.x + r.half.z));
            for (int k = 0; k < w.kinds.Length; k++)
            {
                var look = waterPlants.Of(w.kinds[k]);
                bool fan = w.kinds[k] == GpuFloraLayout.WaterKind.SeaFan;
                int want = Mathf.Max(1, Mathf.RoundToInt(area * look.perM2));
                for (int t = 0, put = 0; t < want * 6 && put < want; t++)
                {
                    int id = 100000 * k + 1000 * r.seed + t;
                    float up = Mathf.Lerp(fan ? 0.3f : 0.12f, 1f, Rand(id, 1)), a = Rand(id, 2) * 6.2831853f, flat = Mathf.Sqrt(1f - up * up);
                    var d = new Vector3(Mathf.Cos(a) * flat, up, Mathf.Sin(a) * flat);
                    // they sit together: thick on one side of a rock, thin on the other
                    if (Rand(id, 3) > Mathf.Lerp(0.15f, 1f, Mathf.SmoothStep(0f, 1f, (GpuFloraLayout.Noise(d.x * 1.6f + 9f + 5f * k, d.z * 1.6f + 9f, r.seed) - 0.3f) / 0.35f))) continue;
                    Vector3 p = c + SeaRockShape.Point(r, d);
                    float deep = level - p.y;
                    float ground = GroundHeight(p.x, p.z);
                    if (deep < GpuFloraLayout.LeastCover(level - ground) || p.y < ground + 0.05f) continue;
                    float size = Mathf.Lerp(look.size.x, look.size.y, Mathf.Pow(Rand(id, 4), 1.4f)), gap = Mathf.Max(0.5f * look.spacing, look.spacing * size / Mathf.Max(0.01f, look.size.y));
                    if (!fan && size > deep + 0.15f && w.kinds[k] != GpuFloraLayout.WaterKind.BladderWrack) continue;
                    bool free = true;
                    foreach (var q in taken) if ((new Vector3(q.x, q.y, q.z) - p).sqrMagnitude < 0.25f * (q.w + gap) * (q.w + gap)) { free = false; break; }
                    if (!free) continue;
                    taken.Add(new Vector4(p.x, p.y, p.z, gap));
                    Vector3 n = SeaRockShape.Normal(r, d), axis = Vector3.Lerp(Vector3.up, n, look.lean).normalized;
                    // a sea fan stands across the current, which runs in along z
                    float yaw = fan ? Mathf.Repeat((Rand(id, 5) < 0.5f ? 0f : 0.5f) + 0.07f * (Rand(id, 6) - 0.5f), 1f) : Rand(id, 5);
                    lists[k].Add(WaterPlantSystem.Make(p - n * (0.02f * size), axis, yaw, size, 0f, RandBits(id)));
                    put++;
                }
            }
        }
        for (int k = 0; k < lists.Length; k++) _water.AddPlaced(w.name, w.kinds[k], lists[k], level);
    }

    // Pads side by side on the still water, their stalks down to the mud, a flower between them here and there.
    void PlaceLilies(in GpuFloraLayout.WaterStand w, float level)
    {
        var pads = new List<WaterPlantSystem.Plant>();
        var flowers = new List<WaterPlantSystem.Plant>();
        var taken = new List<Vector3>();
        var look = waterPlants.Of(GpuFloraLayout.WaterKind.LilyPad);
        var bloom = waterPlants.Of(GpuFloraLayout.WaterKind.LilyFlower);
        for (int t = 0; t < 900 && pads.Count < 170; t++)
        {
            float a = Rand(t, 31) * 6.2831853f, d = Mathf.Sqrt(Rand(t, 32)), x = w.centre.x + w.halfX * d * Mathf.Cos(a), z = w.centre.y + w.halfZ * d * Mathf.Sin(a);
            float deep = level - GroundHeight(x, z);
            if (deep < w.depthMin || deep > w.depthMax) continue;
            if (Rand(t, 33) > Mathf.SmoothStep(0f, 1f, (GpuFloraLayout.Noise(x * 0.9f, z * 0.9f, 77) + 0.35f * (1f - d) - 0.3f) / 0.3f)) continue;
            float r = Mathf.Lerp(look.size.x, look.size.y, Rand(t, 34));
            bool free = true;
            foreach (var q in taken) { float dx = q.x - x, dz = q.y - z, near = 0.86f * (q.z + r); if (dx * dx + dz * dz < near * near) { free = false; break; } }
            if (!free) continue;
            taken.Add(new Vector3(x, z, r));
            var lean = new Vector3(0.05f * (Rand(t, 35) - 0.5f), 1f, 0.05f * (Rand(t, 36) - 0.5f)).normalized;
            pads.Add(WaterPlantSystem.Make(new Vector3(x, level + 0.018f + 0.010f * Rand(t, 37), z), lean, Rand(t, 38), r, deep, RandBits(t)));
            if (Rand(t, 39) < 0.13f)
            {
                float b = Rand(t, 40) * 6.2831853f, fx = x + Mathf.Cos(b) * r * 1.05f, fz = z + Mathf.Sin(b) * r * 1.05f;
                flowers.Add(WaterPlantSystem.Make(new Vector3(fx, level + 0.035f, fz), Vector3.up, Rand(t, 41), Mathf.Lerp(bloom.size.x, bloom.size.y, Rand(t, 42)), Mathf.Max(0.3f, level - GroundHeight(fx, fz)), RandBits(t + 5000)));
            }
        }
        _water.AddPlaced(w.name, GpuFloraLayout.WaterKind.LilyPad, pads, level);
        _water.AddPlaced(w.name, GpuFloraLayout.WaterKind.LilyFlower, flowers, level);
    }

    static uint RandBits(int i, int k = 9) { uint x = unchecked((uint)i * 747796405u + (uint)k * 2891336453u + 5u); x ^= x >> 16; x *= 0x7feb352du; x ^= x >> 15; x *= 0x846ca68bu; x ^= x >> 16; return x; }
    static float Rand(int i, int k) => (RandBits(i, k) & 0xFFFFFFu) / 16777216f;

    // Reeds at the waterline: the straw layer's dry reed and the reed plume, taller, on their own piece of the ground.
    void BuildReeds()
    {
        if (settings == null) return;
        const float cs = 0.25f;
        foreach (var p in _plan.places)
        {
            if (!p.reeds) continue;
            float x0 = p.centre.x - p.halfX, z0 = p.centre.y - p.halfZ;
            int nx = Mathf.CeilToInt(2f * p.halfX / cs), nz = Mathf.CeilToInt(2f * p.halfZ / cs);
            var verts = new Vert[(nx + 1) * (nz + 1)];
            float lo = float.MaxValue, hi = float.MinValue;
            for (int z = 0; z <= nz; z++)
                for (int x = 0; x <= nx; x++)
                {
                    float wx = x0 + x * cs, wz = z0 + z * cs, y = GroundHeight(wx, wz);
                    verts[z * (nx + 1) + x] = new Vert { pos = new Vector3(x * cs, y, z * cs), normal = GroundNormal(wx, wz), color = new Vector4(0f, 0f, 0f, 1f) };
                    lo = Mathf.Min(lo, y); hi = Mathf.Max(hi, y);
                }
            var idx = new List<uint>();
            for (int z = 0; z < nz; z++)
                for (int x = 0; x < nx; x++)
                {
                    float cx = x0 + (x + 0.5f) * cs, cz = z0 + (z + 0.5f) * cs, ex = (cx - p.centre.x) / p.halfX, ez = (cz - p.centre.y) / p.halfZ;
                    if (ex * ex + ez * ez > 0.65f + 0.7f * (GpuFloraLayout.Noise(cx * 0.8f, cz * 0.8f, 21) - 0.25f)) continue;   // a ragged edge
                    uint a = (uint)(z * (nx + 1) + x), b = a + 1, c = a + (uint)(nx + 1), d = c + 1;
                    idx.Add(a); idx.Add(c); idx.Add(b); idx.Add(b); idx.Add(c); idx.Add(d);
                }
            if (idx.Count == 0) continue;
            var bounds = new Bounds(new Vector3(nx * cs * 0.5f, (lo + hi) * 0.5f, nz * cs * 0.5f), new Vector3(nx * cs, hi - lo + 0.01f, nz * cs));
            var mesh = MakeMesh("GpuFloraReeds", verts, idx, bounds, _bedMeshes);
            var origin = new Vector3(x0, 0f, z0);
            for (int l = 0; l < 2; l++)
            {
                var layer = l == 0 ? GpuFloraLayout.Layer.Straw : GpuFloraLayout.Layer.StrawHead;
                var src = LayerAsset(layer);
                if (src == null || src.compute == null || src.material == null || src.TypeCount < 2) continue;
                var fill = FillFor(layer);
                fill.cell = l == 0 ? 0.5f : 0.9f;
                fill.rMin = 0.2f; fill.rMax = 0.4f;
                fill.stemsMin = l == 0 ? 9 : 3; fill.stemsMax = l == 0 ? 18 : 8;
                fill.capacity = 4096;
                var copy = BedCopy(src, 1, fill, bedFadeEnd);       // kind 1 of both layers: dry reed, reed plume
                copy.bladeHeight *= reedHeight;
                copy.bladeWidth *= 1.5f;
                copy.clusterGreenColor = l == 0 ? new Color(0.40f, 0.52f, 0.24f) : copy.clusterGreenColor;
                copy.clusterBleachColor = l == 0 ? new Color(0.72f, 0.68f, 0.44f) : copy.clusterBleachColor;
                var b = bounds;
                b.center += origin;
                b.Expand(new Vector3(0.5f, 2f * GrassSystem.MaxBladeHeight(copy), 0.5f));
                _reeds.Add(new Run
                {
                    label = p.name, group = "Waterline", layer = layer, copy = copy, scatter = mesh, toWorld = Matrix4x4.Translate(origin), bounds = b,
                    noteKey = "Waterline: " + p.name, noteDetails = $"reeds, settings {src.name} kind 1, {reedHeight:F1} x the height",
                    labelPos = new Vector3(p.centre.x, GroundHeight(p.centre.x, p.centre.y) + 2.6f, p.centre.y),
                });
            }
        }
    }

    // ---- labels and notes ----

    void BuildSeaLabels()
    {
        _seaLabels.Clear();
        foreach (var w in _plan.water)
            for (int k = 0; k < w.kinds.Length; k++)
            {
                string name = waterPlants != null ? waterPlants.Of(w.kinds[k]).name : w.kinds[k].ToString();
                var at = w.centre + new Vector2(w.kinds.Length > 1 ? (k - 0.5f) * Mathf.Min(4f, w.halfX) : 0f, 0f);
                _seaLabels.Add(new SeaLabel
                {
                    text = name, key = "Water plants: " + name + " (" + w.name + ")", at = at, ground = GroundHeight(at.x, at.y), level = w.pond ? GpuFloraLayout.PondLevel : GpuFloraLayout.SeaLevel,
                    details = $"water plant, kind {w.kinds[k]}, stand {w.name}, settings {(waterPlants != null ? waterPlants.name : "none")}", maxDist = 45f,
                });
            }
        foreach (var p in _plan.places)
            _seaLabels.Add(new SeaLabel
            {
                text = p.name, key = "Waterline: " + p.name, at = p.centre, ground = GroundHeight(p.centre.x, p.centre.y), level = -1000f,
                details = p.reeds ? "reeds at the waterline" : "a kept place at the waterline, nothing planted yet", maxDist = 45f,
            });
    }

    // Over the plants; from above the water it floats on the surface to show where to dive, below it stays in view height.
    Vector3 SeaLabelPos(in SeaLabel s)
    {
        float y = s.ground + 2.4f, eye = _cam != null ? _cam.transform.position.y : 0f;
        if (s.level > -999f) y = eye > s.level ? s.level + 0.7f : Mathf.Clamp(eye + 0.6f, s.ground + 1.3f, Mathf.Max(s.ground + 1.3f, s.level - 0.4f));
        return new Vector3(s.at.x, y, s.at.y);
    }

    void CollectSeaNoteTargets()
    {
        foreach (var s in _seaLabels) _noteTargets.Add(new NoteTarget { key = s.key, details = s.details, anchor = SeaLabelPos(s), maxDist = s.maxDist });
    }

    void DrawSeaLabels()
    {
        foreach (var s in _seaLabels) Label(SeaLabelPos(s), s.text + NoteSuffix(s.key), s.maxDist, _labelStyle, _shadowStyle);
    }

    // ---- per frame ----

    float GustGround(float x, float z) => Mathf.Max(GroundHeight(x, z), GpuFloraLayout.FlatWater(x, z));

    // How far the waves lift the water over its still level (m): a floating swimmer rides on them.
    float Swell(float x, float z)
    {
        float flat = GpuFloraLayout.FlatWater(x, z);
        return flat > -999f && _gems != null && _gems.WaterAt(new Vector3(x, flat, z), out float height, out float level, out _) ? height - level : 0f;
    }

    bool EyeUnderWater
    {
        get
        {
            if (_cam == null) return false;
            if (_gems != null) return _gems.EyeDepth > 0f;
            Vector3 p = _cam.transform.position;
            return p.y < GpuFloraLayout.FlatWater(p.x, p.z);
        }
    }

    void UpdateSea(in GrassSystem.BiomeParams biome, Vector3 eye)
    {
        foreach (var r in _reeds) DrawRun(r, biome, eye, true);
        // no blown leaves under water; G still means what it meant when one comes up
        if (_gusts != null)
        {
            bool under = EyeUnderWater;
            if (under && !_gustsHidden && _gusts.enabled) { _gustsHidden = true; _gusts.enabled = false; }
            else if (!under && _gustsHidden) { _gustsHidden = false; _gusts.enabled = true; }
        }
        if (_gems != null)
        {
            _gems.Disturb(this, eye + Vector3.down * 1.6f, 0.3f, 1.7f);
            _gems.FillGround(_bedMat); _gems.FillGround(_bedEdgeMat); _gems.FillGround(_stoneMat);
        }
        if (_swimBender != null)
        {
            bool swims = _swimmer != null && _swimmer.Swimming;
            if (_swimBender.gameObject.activeSelf != swims) _swimBender.gameObject.SetActive(swims);
        }
        if (_seaLight != null) { _seaLight.plants = _water; _seaLight.settings = waterPlants; _seaLight.drawn = waterPlantsEnabled; }
        if (_water == null) return;
        _water.occlusionEnabled = _occlusion;
        _water.countDrawn = showStats;
        if (waterPlantsEnabled) _water.Render(_cam);
    }

    void UpdateSeaKeys()
    {
        if (!KeyDown(KeyCode.X)) return;
        if (Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift)) { waterPlantsEnabled = !waterPlantsEnabled; return; }
        int first = GpuFloraLayout.FirstShoreGroup, many = _plan.groups.Count - first, at = _view - 1 - first;
        if (many > 0) JumpTo(first + 1 + (at >= 0 && at < many ? (at + 1) % many : 0));
    }

    // JumpTo's last step: a view under deep water starts swimming, any other flying as before.
    void PlaceCamera(Vector3 pos, float yaw, float pitch)
    {
        if (_swimmer != null) _swimmer.End();
        float level = GpuFloraLayout.FlatWater(pos.x, pos.z);
        _ctl.Teleport(pos, yaw, pitch, true);
        if (_swimmer != null && _swimmer.isActiveAndEnabled && pos.y < level && level - WalkGround(pos.x, pos.z) >= _swimmer.settings.startDepth) _swimmer.Begin(pos, yaw, pitch);
    }

    string SeaLine()
    {
        if (_water == null) return "\nX Water plants: none (settings, shader or compute missing)";
        var sb = new System.Text.StringBuilder();
        sb.Append($"\nX Water plants {(waterPlantsEnabled ? "on" : "off")} (Shift+X){(_swimmer != null && _swimmer.Swimming ? ", swimming" : "")}:");
        int beds = 0, sum = 0;
        for (int i = 0; i < _water.Beds.Count; i++)
        {
            var b = _water.Beds[i];
            if (!b.visible || !waterPlantsEnabled) continue;
            beds++; sum += b.drawn;
            // the variants of one kind in one stand follow each other: one number
            int all = b.drawn;
            for (; i + 1 < _water.Beds.Count && _water.Beds[i + 1].kind == b.kind && _water.Beds[i + 1].label == b.label; i++)
                if (_water.Beds[i + 1].visible) { beds++; sum += _water.Beds[i + 1].drawn; all += _water.Beds[i + 1].drawn; }
            sb.Append($" {b.look.name.ToLowerInvariant()} {all:N0},");
        }
        sb.Append($" in all {sum:N0} plants, {beds}/{_water.Beds.Count} stands dispatched");
        return sb.ToString();
    }

    void DestroySea()
    {
        if (_swimmer != null) { _swimmer.End(); _swimmer.enabled = false; }
        if (_seaLight != null) _seaLight.enabled = false;
        _water?.Dispose(); _water = null;
        DisposeRuns(_reeds);
        if (_swimBender != null) Destroy(_swimBender.gameObject);
        _swimBender = null;
        _gems = null;        // under _seaRoot: it goes with it, and gives back its maps itself
        if (_gustsHidden && _gusts != null) _gusts.enabled = true;
        _gustsHidden = false;
        if (_seaRoot != null) Destroy(_seaRoot);
        _seaRoot = null;
        foreach (var m in _seaMeshes) if (m != null) Destroy(m);
        _seaMeshes.Clear();
        foreach (var m in new[] { _bedMat, _bedEdgeMat, _stoneMat }) if (m != null) Destroy(m);
        _bedMat = _bedEdgeMat = _stoneMat = null;
        _coast = null;
    }
}

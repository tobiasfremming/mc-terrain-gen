using System.Collections.Generic;
using System.Threading;
using UnityEngine;

// The trees and shrubs are built as you come near them, nearest first, on a few threads, while the lab runs: all kinds at once took
// over a minute at Play and more memory than there was. A kind (a species with the seeds that stand here) goes through:
//   waiting   you have not been near
//   standing  a ShrubSystem draws its plants. Its finest bark, the largest thing on the graphics card, is there only while you are near one
//   asleep    all its plants are far-off pictures (PlantPictures): the system is gone, the pictures stand, until you come back
// Each build is maths on a thread, then one mesh step a frame on the main thread. The same seed gives the same plant every time.
public partial class GpuFloraLab
{
    [Header("Building the trees and shrubs")]
    [Tooltip("Metres: a tree kind is built the first time you are this near to one of them (x), a bush kind (y).")]
    public Vector2 growDistance = new Vector2(150f, 90f);
    [Tooltip("Kinds built at the same time. More is faster and takes more memory while it lasts.")]
    [Range(1, 8)] public int growThreads = 3;
    [Tooltip("Kinds that are only pictures from here are taken off the graphics card, and built again when you come back.")]
    public bool farKindsSleep = true;

    sealed class Kind
    {
        public int species, meshed;
        public readonly List<GpuFloraLayout.Tree> trees = new();
        public ShrubSpecies wears;
        public readonly List<(TreeRun run, Quaternion rot, int job)> runs = new();
        public readonly List<ShrubBuild.BuildJob> jobs = new();
        public int[] variantOf;      // job -> variant of the system
        public bool standing, asleep, failed, busy;
        public bool near, onlyBark;  // its finest bark is there; this build is for that alone
        public float at, pictureFrom;        // metres from you to the nearest of them; from where the last of them is a picture
        public ShrubData[] built;
        public System.Exception[] errors;
        public volatile bool done, stop;

        // The thread: maths only, no Unity objects
        public void Build()
        {
            for (int j = 0; j < jobs.Count && !stop; j++)
                try { built[j] = ShrubBuild.BuildMaths(jobs[j]); }
                catch (System.Exception e) { errors[j] = e; }
            done = true;
        }
    }
    readonly List<Kind> _kinds = new();
    bool _growRenderers, _growSystem;
    float _growWind;
    int _busy;
    // one batch: from the first kind that starts until none is wanted
    readonly System.Diagnostics.Stopwatch _growWatch = new();
    int _grownTrees; double _growWorst; ShrubBuildTimes _growTimes;

    int CountKinds(System.Predicate<Kind> of) { int n = 0; foreach (var k in _kinds) if (of(k)) n++; return n; }

    void SpawnTrees()
    {
        _growRenderers = shrubCompute != null && treeBarkMaterial != null && treeLeafMaterial != null;
        _growSystem = shrubSystemCompute != null && treeBarkInstancedMaterial != null && treeLeafInstancedMaterial != null;
        if (!_growRenderers && !_growSystem) { Debug.LogWarning("GpuFloraLab: trees need TreeBark/TreeLeaf(.Instanced).mat (not found).", this); return; }
        _treeRoot = new GameObject("GpuFloraTrees");
        _treeRoot.transform.SetParent(transform, false);
        _growWind = GroveWindAzimuth();
        _pictures ??= _growSystem ? PlantPictures.Make(_cam) : null;
        var of = new Dictionary<int, Kind>();
        foreach (var t in _plan.trees)
        {
            if (!of.TryGetValue(t.species, out var k)) { of[t.species] = k = new Kind { species = t.species }; _kinds.Add(k); }
            k.trees.Add(t);
        }
    }

    bool Pictured => _pictures != null && _pictures.on && SystemPath;
    // Within this many metres of a plant its finest bark may be drawn (ShrubSystemSettings.barkLodDistances.x and its fade)
    float NearBark(Kind k) { var sys = _treeSystems[k.species]; var set = sys != null ? sys.Settings : treeSystemSettings; return sys != null ? set.barkLodDistances.x + set.barkLodFade : 30f; }

    // Every frame: a step of a kind that is ready, then the next kind to build, and who may go
    void UpdateGrove()
    {
        if (_treeRoot == null || _cam == null) return;
        double at = Time.realtimeSinceStartupAsDouble; bool stepped = false;
        Vector3 e = _cam.transform.position; var eye = new Vector2(e.x, e.z);
        foreach (var k in _kinds) { k.at = float.MaxValue; foreach (var t in k.trees) k.at = Mathf.Min(k.at, (t.pos - eye).magnitude); }
        foreach (var k in _kinds)
        {
            if (!k.busy || !k.done) continue;
            stepped = true;
            if (k.meshed < k.built.Length) MeshOne(k); else { k.busy = false; _busy--; if (k.onlyBark) k.near = true; else Plant(k); k.built = null; }
            break;
        }
        if (stepped) _growWorst = System.Math.Max(_growWorst, Time.realtimeSinceStartupAsDouble - at);
        while (_busy < Mathf.Max(1, growThreads))
        {
            var next = NextKind();
            if (next == null) break;
            if (!_growWatch.IsRunning) { _growWatch.Restart(); _grownTrees = 0; _growWorst = 0; _growTimes = default; }
            StartKind(next);
        }
        LetGo();
        int waiting = CountKinds(k => !k.standing && !k.asleep && !k.failed);
        if (_busy > 0) { float left = _noteStatusUntil - Time.unscaledTime; if (left <= 0f || left < 3.5f && _noteStatus.StartsWith("Growing")) NoteStatus($"Growing the plants near you: {_busy} kinds now, {waiting} not yet"); }
        else if (_growWatch.IsRunning)
        {
            _growWatch.Stop();
            Debug.Log($"GpuFloraLab: {_grownTrees} trees and shrubs built in {_growWatch.Elapsed.TotalSeconds:F1} s in the background on {growThreads} threads, longest step on the main thread {1000 * _growWorst:F0} ms; {KindsText()}. Scripts use {UnityEngine.Profiling.Profiler.GetMonoUsedSizeLong() / 1048576} MB, graphics {UnityEngine.Profiling.Profiler.GetAllocatedMemoryForGraphicsDriver() / 1048576} MB. Stages, summed: {_growTimes}", this);
        }
    }

    string KindsText() => $"{CountKinds(k => k.standing)} kinds stand ({CountKinds(k => k.standing && k.near)} with their finest bark), {CountKinds(k => k.asleep)} are only pictures, {CountKinds(k => !k.standing && !k.asleep && !k.failed)} wait until you are nearer";

    // The nearest kind that something is missing of
    Kind NextKind()
    {
        Kind best = null; bool queue = Pictured && _pictures.Waiting >= 6;      // plants that will only be pictures wait until the last ones are taken
        foreach (var k in _kinds)
        {
            if (k.busy || k.failed || best != null && k.at >= best.at) continue;
            bool want;
            if (k.standing) want = !k.near && _growSystem && k.at < NearBark(k) + 15f;
            else if (k.asleep) want = k.at < (Pictured ? k.pictureFrom + 10f : GpuFloraLayout.IsBush(k.species) ? growDistance.y : growDistance.x);
            else want = k.at <= (GpuFloraLayout.IsBush(k.species) ? growDistance.y : growDistance.x) && !(queue && k.at > (GpuFloraLayout.IsBush(k.species) ? 55f : 130f));
            if (want) best = k;
        }
        return best;
    }

    void LetGo()
    {
        foreach (var k in _kinds)
        {
            if (k.asleep) { _pictures?.Show(k, shrubsEnabled && TreeDrawn(k.species)); continue; }
            if (!k.standing || k.busy) continue;
            var sys = _treeSystems[k.species]; if (sys == null) continue;
            if (_cutRun != null && _cutRun.tree.species == k.species) continue;      // cut: its pieces are this system's
            if (k.near && k.at > NearBark(k) + 25f)
            {
                foreach (int v in k.variantOf) if (v >= 0) sys.SetNearBark(v, null);
                k.near = false;
            }
            if (!farKindsSleep || !Pictured || k.at < k.pictureFrom + 20f || !_pictures.AllAway(sys)) continue;
            bool alone = false; foreach (var (run, _, _) in k.runs) alone |= run.sr != null; if (alone) continue;      // F3 has been here: renderers borrow its build
            _pictures.Sleep(sys, k); sys.Dispose(); _treeSystems[k.species] = null;
            foreach (var (run, _, _) in k.runs) { run.inst = run.variant = -1; run.data = run.data?.NumbersOnly(); }
            k.standing = k.near = false; k.asleep = true;
        }
    }

    // The first time: where its plants stand, and a build job for each seed (main thread: ground, assets). Then its thread
    void StartKind(Kind k)
    {
        if (k.wears == null && !Prepare(k)) { k.failed = true; return; }
        k.onlyBark = k.standing; k.done = false; k.meshed = 0;
        k.built = new ShrubData[k.jobs.Count]; k.errors = new System.Exception[k.jobs.Count];
        k.busy = true; _busy++;
        // a dedicated thread (never Task.Run, see ShrubBuild.BuildMany), its stack as deep as the main thread's
        new Thread(k.Build, 16 * 1024 * 1024) { IsBackground = true, Name = "Plants: " + k.wears.name, Priority = System.Threading.ThreadPriority.BelowNormal }.Start();
    }

    bool Prepare(Kind k)
    {
        var sp = TreeSpecies(k.species);
        if (sp == null || sp.grammar == null) return false;
        k.wears = sp;
        var seeds = sp.variantSeeds != null && sp.variantSeeds.Length > 0 ? sp.variantSeeds : new[] { 23u };
        var jobOf = new Dictionary<uint, int>();
        foreach (var t in k.trees)
        {
            uint seed = seeds[t.variant % seeds.Length];
            // seated on the lowest ground under the trunk (no lip floating on the downhill side)
            float y = GroundHeight(t.pos.x, t.pos.y), rr = 0.8f * t.scale;
            for (int i = 0; i < 8; i++)
            {
                float a = i * (Mathf.PI / 4f);
                y = Mathf.Min(y, GroundHeight(t.pos.x + rr * Mathf.Cos(a), t.pos.y + rr * Mathf.Sin(a)));
            }
            bool windswept = sp.build != null && sp.build.windBias > 0f;
            Quaternion rot = windswept ? GpuFloraLayout.WindsweptRotation(_growWind, sp.build.windDirDeg) : Quaternion.AngleAxis(t.yawDeg, Vector3.up);
            if (!jobOf.TryGetValue(seed, out int j))
            {
                j = -1;
                try { k.jobs.Add(ShrubBuild.Job(sp, seed)); j = k.jobs.Count - 1; }
                catch (System.Exception e) { Debug.LogException(e, this); }
                jobOf[seed] = j;
            }
            k.runs.Add((new TreeRun { tree = t, species = sp, seed = seed, pos = new Vector3(t.pos.x, y, t.pos.y), rot = rot }, rot, j));
        }
        return true;
    }

    void MeshOne(Kind k)
    {
        int j = k.meshed++; var d = k.built[j];
        if (k.errors[j] != null) { Debug.LogException(k.errors[j], this); k.built[j] = null; return; }
        if (d == null) return;
        try
        {
            if (k.onlyBark)
            {
                var bark = ShrubBuild.CreateBarkMesh(d.BarkGeometry); bark.name = "ShrubBark " + k.jobs[j].name + " #" + d.Seed; bark.UploadMeshData(true);
                if (_treeSystems[k.species] != null && k.variantOf[j] >= 0) _treeSystems[k.species].SetNearBark(k.variantOf[j], bark); else DestroyGroveMesh(bark);
            }
            else
            {
                if (j == 0) k.near = !_growSystem || !SystemPath || k.at < 1.25f * Mathf.Clamp(1.5f * d.Height, 8f, 24f) + 15f;      // all its trees with the finest bark, or none (= NextKind's, ShrubSystemSettings.ForSize)
                ShrubBuild.CreateMeshes(d, k.jobs[j].name, k.near); d.LetGoOfBark(); _grownTrees++;
            }
            _growTimes.Add(d.Times);
        }
        catch (System.Exception e) { Debug.LogException(e, this); if (!k.onlyBark) DropMeshes(d); k.built[j] = null; }
    }

    // The variants (the system owns them), the plants, and on the old path a renderer for each
    void Plant(Kind k)
    {
        int si = k.species; bool back = k.asleep; k.asleep = false; k.standing = true;
        k.variantOf = new int[k.built.Length];
        for (int j = 0; j < k.built.Length; j++)
        {
            k.variantOf[j] = -1; var d = k.built[j];
            if (d == null) continue;
            if (_growSystem)
            {
                ref var sys = ref _treeSystems[si];
                sys ??= new ShrubSystem(k.wears, shrubSystemCompute, treeBarkInstancedMaterial, treeLeafInstancedMaterial, shrubTubeMaterial, SettingsFor(si, k.built, k.trees.Count))
                {
                    CutBarkTemplate = treeBarkCutMaterial,
                    partMaterial = shrubPartInstancedMaterial,   // flowers and berries; nothing where a plant has none
                    statsCamera = _cam, debugView = _shrubDebug, occlusionCulling = _occlusion,
                };
                k.variantOf[j] = sys.AddVariant(d);
            }
            if (k.variantOf[j] < 0) _groveBuilds.Add(d);   // no system took it: the lab destroys its meshes
        }
        var ids = new List<int>();
        foreach (var (run, rot, j) in k.runs)
        {
            ShrubData d = j >= 0 ? k.built[j] : null;
            if (d == null) { if (!back) Debug.LogWarning($"GpuFloraLab: {GpuFloraLayout.TreeName(si)} seed {run.seed} not placed (its build failed, see the exception above)", this); continue; }
            run.data = d;
            if (k.variantOf[j] >= 0)
            {
                run.variant = k.variantOf[j];
                run.inst = _treeSystems[si].AddInstance(run.variant, run.pos, rot, run.tree.scale);
                if (run.inst >= 0) { if (back) ids.Add(run.inst); else _pictures?.Stand(_treeSystems[si], run.inst, run.variant, run.pos, rot, run.tree.scale); }
            }
            k.pictureFrom = Mathf.Max(k.pictureFrom, PlantPictures.From(d.Height * run.tree.scale));
            if (_growRenderers && !SystemPath) StandAlone(run);
            if (!back) _trees.Add(run);
        }
        if (back) _pictures?.Wake(k, _treeSystems[si], ids);
        ApplyShrubPath();
    }

    // Threads end after the tree they are at; nobody asks for what they made
    void StopGrowing()
    {
        foreach (var k in _kinds)
        {
            if (!k.busy) continue;
            k.stop = true;
            if (!k.onlyBark) for (int j = 0; j < k.meshed; j++) DropMeshes(k.built[j]);
        }
        _kinds.Clear(); _busy = 0; _growWatch.Reset();
    }

    static void DropMeshes(ShrubData d)
    {
        if (d == null) return;
        DestroyGroveMesh(d.Bark);
        if (d.BarkLods != null) foreach (var m in d.BarkLods) DestroyGroveMesh(m);
    }

    // ---- the tropics' floor: fallen leaves on dark soil, drawn once at Play -------------------------------------------
    Material _litterMat; Texture2D _litter;
    const float LitterMetres = 3.2f;   // one picture; a tile of 16 m holds five

    Material LitterMaterial()
    {
        if (_litterMat != null) return _litterMat;
        _litter = Litter(1024, 3000);
        _litterMat = new Material(LitShader()) { name = "GpuFloraLitter", mainTexture = _litter };
        _litterMat.SetFloat("_Smoothness", 0.12f);
        return _litterMat;
    }

    Mesh LitterMesh(Vert[] verts, List<uint> idx, Bounds bounds)
    {
        var at = new Vector3[verts.Length]; var n = new Vector3[verts.Length]; var uv = new Vector2[verts.Length]; var tri = new int[idx.Count];
        for (int i = 0; i < verts.Length; i++) { at[i] = verts[i].pos; n[i] = verts[i].normal; uv[i] = new Vector2(at[i].x, at[i].z) / LitterMetres; }
        for (int i = 0; i < tri.Length; i++) tri[i] = (int)idx[i];
        var mesh = new Mesh { name = "GpuFloraForestFloor", indexFormat = UnityEngine.Rendering.IndexFormat.UInt32, vertices = at, normals = n, uv = uv };
        mesh.SetTriangles(tri, 0); mesh.bounds = bounds; _meshes.Add(mesh);
        return mesh;
    }

    static readonly Color[] kFallen = { new(0.30f, 0.19f, 0.10f), new(0.38f, 0.25f, 0.13f), new(0.23f, 0.14f, 0.08f), new(0.45f, 0.33f, 0.17f), new(0.33f, 0.17f, 0.08f), new(0.28f, 0.27f, 0.12f) };

    static Color[] LitterPixels(int size, int leaves)
    {
        var px = new Color[size * size]; var rnd = new System.Random(5); float R() => (float)rnd.NextDouble();
        for (int i = 0; i < px.Length; i++) px[i] = new Color(0.115f, 0.08f, 0.052f) * (0.75f + 0.5f * R());
        for (int q = 0; q < leaves; q++)
        {
            float half = size * Mathf.Lerp(0.016f, 0.046f, R() * R()), wide = half * Mathf.Lerp(0.28f, 0.5f, R()), turn = 6.2832f * R(), c = Mathf.Cos(turn), s = Mathf.Sin(turn), bow = 0.35f * (R() - 0.5f);
            int cx = rnd.Next(size), cy = rnd.Next(size), r = Mathf.CeilToInt(half) + 2;
            Color tone = kFallen[rnd.Next(kFallen.Length)] * Mathf.Lerp(0.55f, 1.05f, q / (float)leaves) * (0.85f + 0.3f * R());   // those on top are the light ones
            for (int y = -r; y <= r; y++)
                for (int x = -r; x <= r; x++)
                {
                    float u = (c * x + s * y) / half, v = (-s * x + c * y) / wide + bow * (1f - u * u) * half / wide;
                    if (u <= -1f || u >= 1f) continue;
                    float edge = Mathf.Pow(1f - u * u, 0.8f) * (1f - 0.25f * u), a = Mathf.Abs(v);
                    int i = ((cy + y) % size + size) % size * size + ((cx + x) % size + size) % size;
                    if (a > edge) { if (a < edge + 1.6f / wide * 1.5f) px[i] *= 0.72f; continue; }      // its shadow on the ones below
                    float rib = a * wide < 0.9f ? 1.25f : 1f, vein = 0.93f + 0.07f * Mathf.Cos(26f * (u - 0.35f * a));
                    px[i] = tone * (rib * vein * (0.88f + 0.12f * (v > 0f ? 1f : 0f)));
                }
        }
        for (int i = 0; i < px.Length; i++) px[i].a = 1f;
        return px;
    }

    static Texture2D Litter(int size, int leaves)
    {
        var px = LitterPixels(size, leaves);
        var t = new Texture2D(size, size, TextureFormat.RGBA32, true) { name = "Fallen leaves", wrapMode = TextureWrapMode.Repeat, filterMode = FilterMode.Trilinear, anisoLevel = 8, hideFlags = HideFlags.DontSave };
        t.SetPixels(px); t.Apply(true, false); t.Compress(true); t.Apply(false, true);
        return t;
    }

    void DestroyLitter()
    {
        if (_litterMat != null) Destroy(_litterMat); if (_litter != null) Destroy(_litter);
        _litterMat = null; _litter = null;
    }
}

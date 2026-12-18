using System.Collections;
using System.Collections.Generic;
using UnityEngine;

// The flowing water of a baked HydrologyAsset (water Task 13): one ribbon mesh per river at its water surface
// (bed + 0.75 depth), drawn with MarchingCubes/WaterStream, a mist particle system at the foot of every waterfall.
// The channels the ribbons lie in are carved by the cave pipeline from the same asset (CaveSettings.hydrology), so
// the two always agree. World-generic in the data (up = +Y in the lab).
//
// Per vertex: uv.x across (0..1), uv.y along the flow (m); color.r flow speed (m/s, faster on steep sections),
// color.g foam (rapids, falls), color.a the fade where a river starts from nothing or runs into a lake.
public class WaterRivers : MonoBehaviour
{
    public HydrologyAsset hydrology;
    public Shader streamShader;
    public Shader fallShader;
    [Tooltip("Rock style of the river boulders (water-rounded stones); none = no river rocks.")]
    public RockStyle rockStyle;
    public Material rockMaterial;
    [Range(1, 12)] public int rockVariants = 6;
    [Tooltip("Look of the river water (absorption, scatter, turbidity). None: the shader defaults.")]
    public WaterPreset preset;
    [Tooltip("Mist particles per second per metre of fall drop and width.")]
    public float mistRate = 1.2f;
    [Tooltip("At most this many mist particles alive per waterfall.")]
    public int mistMaxParticles = 300;

    [Tooltip("Underground: no sky light (the water shaders' _CaveDark), and the unlit spray and mist dimmed.")]
    public bool cave;

    // Unlit particles would glow in a dark cave: dimmed there (they still show in the lantern's light as grey).
    Color Tint(Color c) => cave && !_mistLit ? new Color(c.r * 0.22f, c.g * 0.22f, c.b * 0.22f, c.a * 0.7f) : c;   // lit particles need no dimming
    bool _mistLit;
    readonly List<WaterImpacts.Impact> _impacts = new List<WaterImpacts.Impact>();

    // Rivers from another source (the cave streams): stored as an in-memory hydrology, then built like any other.
    // Conformed in place (the caller's in-memory asset).
    public void BuildFrom(HydrologyAsset h)
    {
        StartCoroutine(BuildRoutine(h, true));
    }

    [Tooltip("Lay the ribbons on the terrain's density at runtime (a worker thread): bed per point, banks per side, " +
             "falls on a ballistic line (WaterRiverConform). Off: the baked path as it is.")]
    public bool conformToTerrain = true;

    HydrologyAsset _source, _conformedCopy;
    readonly List<int> _poolIds = new List<int>();
    [Tooltip("The preset of the pools that streams with no lake to run into end in (default: `preset`).")]
    public WaterPreset poolPreset;
    bool _conforming;

    // Conform (on a worker) then build. The baked asset is never changed: a runtime copy is conformed unless inPlace.
    IEnumerator BuildRoutine(HydrologyAsset src, bool inPlace)
    {
        if (src == null) yield break;
        _conforming = true;
        _source = src;
        DensityField field = null;
        if (conformToTerrain)
            for (int i = 0; i < 240 && (field = FieldNow()) == null; i++) yield return null;
        var h = src;
        if (field != null)
        {
            if (!inPlace) { h = Instantiate(src); h.hideFlags = HideFlags.DontSave; }
            var settings = cave ? WaterRiverConform.Settings.Cave : WaterRiverConform.Settings.Surface;
            settings.bodies = new List<WaterBodyDesc>();
            if (WaterSystem.Instance != null) WaterSystem.Instance.CopyBodies(settings.bodies);
            settings.seed = (uint)(src.version * 7919 + (cave ? 1 : 0));
            bool done = false; System.Exception err = null;
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var th = new System.Threading.Thread(() =>
            {
                try { WaterRiverConform.Conform(field, h, settings); } catch (System.Exception e) { err = e; }
                done = true;
            }) { IsBackground = true, Name = "WaterRivers conform" };
            th.Start();
            while (!done) yield return null;
            if (err != null) { Debug.LogException(err); h = src; }
            else Debug.Log($"[WaterRivers] Conformed {h.rivers.Count} rivers and {h.falls.Count} falls to the terrain in {watch.ElapsedMilliseconds} ms (worker).");
        }
        if (h != src) { if (_conformedCopy != null) Destroy(_conformedCopy); _conformedCopy = h; }
        hydrology = h;
        Build();
        if (logMeshFit) StartCoroutine(MeasureMeshFit());
        // the pools at the ends of streams that reached no water (WaterRiverConform.Terminate)
        if (h.terminalPools != null && h.terminalPools.Count > 0)
        {
            var ws = WaterSystem.GetOrCreate();
            _registering = true;
            foreach (var d in h.terminalPools)
            {
                var desc = d; desc.preset = poolPreset != null ? poolPreset : preset;
                if (cave) desc.darkness = 1f;
                _poolIds.Add(ws.Register(desc));
            }
            _registering = false;
        }
        _builtVersion = src.version;
        _conforming = false;
    }

    // Whether any river point lies in b.
    public bool PassesThrough(Bounds b)
    {
        if (hydrology == null) return false;
        foreach (var r in hydrology.rivers)
            if (r.points != null) foreach (var p in r.points) if (b.Contains(new Vector3(p.x, Mathf.Clamp(p.y, b.min.y, b.max.y), p.z))) return true;
        return false;
    }

    // Conform again (after a terrain edit). Baked rivers start over from their bake; in-memory ones (cave streams,
    // conformed in place) are left as they are.
    public void Reconform()
    {
        if (_conforming || _source == null || _conformedCopy == null) return;
        StartCoroutine(BuildRoutine(_source, false));
    }

    static DensityField FieldNow()
    {
        var m = MCChunkManager.Instance != null ? MCChunkManager.Instance : FindFirstObjectByType<MCChunkManager>();
        return m != null ? m.PhysicsField : null;
    }

    public struct FallView { public Vector3 top, foot; public float drop, width; }

    public readonly List<Vector3> RiverMidpoints = new List<Vector3>();
    public readonly List<FallView> Falls = new List<FallView>();
    public int RockInstanceCount { get; private set; }

    readonly List<GameObject> _made = new List<GameObject>();
    Material _mat, _mistMat, _fallMat, _riverRockMat;
    Mesh[] _rockMeshes;
    List<Matrix4x4>[] _rockMatrices;
    Matrix4x4[] _rockBatch = new Matrix4x4[1023];
    Vector3[] _fallFeet = new Vector3[0];
    float _nextSplashRipple;
    int _builtVersion = -1;

    void Start() { if (!_conforming && hydrology != null && _builtVersion < 0) StartCoroutine(BuildRoutine(hydrology, false)); }

    float _reconformAt = -1f;
    void OnEnable() => WaterSystem.BodiesChanged += OnBodiesChanged;
    bool _registering;
    void OnBodiesChanged() { if (!cave && !_registering) _reconformAt = Time.time + 2f; }   // lakes poured after us: conform to them (W13)

    [Tooltip("Log, a few seconds after each build, how far the ribbons sit above the rendered terrain (raycasts against the chunk colliders near the camera) and above the density's ground the conform used.")]
    public bool logMeshFit = true;

    // W12 diagnosis: ribbon surface minus the rendered mesh (colliders) and minus the density's ground, per river, near
    // the camera. A big mesh gap with a small density gap = the GPU mesh differs from the CPU density.
    System.Collections.IEnumerator MeasureMeshFit()
    {
        yield return new WaitForSeconds(4f);
        var cam = Camera.main;
        var field = FieldNow();
        if (cam == null || hydrology == null) yield break;
        var sb = new System.Text.StringBuilder();
        int mask = ~0;
        for (int r = 0; r < hydrology.rivers.Count; r++)
        {
            var rv = hydrology.rivers[r];
            int n = 0; float sumMesh = 0f, maxMesh = float.MinValue, sumField = 0f, maxEdge = float.MinValue;
            for (int i = 0; i < rv.points.Length; i += 2)
            {
                Vector3 p = rv.points[i]; float surf = rv.surface[i];
                if ((new Vector3(p.x, surf, p.z) - cam.transform.position).sqrMagnitude > 150f * 150f) continue;
                if (!Physics.Raycast(new Vector3(p.x, surf + 4f, p.z), Vector3.down, out var hit, 30f, mask, QueryTriggerInteraction.Ignore)) continue;
                float dm = surf - hit.point.y;
                n++; sumMesh += dm; maxMesh = Mathf.Max(maxMesh, dm);
                if (field != null) { float g = WaterRiverConform.BedBelow(field, p.x, surf + 0.5f, p.z, 2f, 30f); if (!float.IsNaN(g)) sumField += surf - g; }
                Vector3 t = rv.points[Mathf.Min(rv.points.Length - 1, i + 1)] - rv.points[Mathf.Max(0, i - 1)]; t.y = 0f;
                Vector3 side = Vector3.Cross(Vector3.up, t.sqrMagnitude > 1e-6f ? t.normalized : Vector3.forward);
                foreach (int sgn in new[] { -1, 1 })
                {
                    Vector3 e = p + side * (sgn * 0.5f * rv.width[i]);
                    if (Physics.Raycast(new Vector3(e.x, surf + 4f, e.z), Vector3.down, out var he, 30f, mask, QueryTriggerInteraction.Ignore))
                        maxEdge = Mathf.Max(maxEdge, surf - he.point.y);
                }
            }
            if (n > 0) sb.Append($"\n  river {r}: {n} points near the camera, surface - mesh mean {sumMesh / n:F2} max {maxMesh:F2} (edges max {maxEdge:F2}), surface - density ground mean {sumField / n:F2}");
        }
        if (sb.Length > 0) Debug.Log($"[WaterRivers] Ribbon fit ({name}, {(cave ? "cave" : "surface")}): positive = above the ground{sb}");
        else Debug.Log($"[WaterRivers] Ribbon fit ({name}): no ribbon points within 150 m of the camera with a collider under them.");
    }

    void OnDisable() { Clear(); WaterSystem.BodiesChanged -= OnBodiesChanged; }

    void OnDestroy()
    {
        if (_mat != null) Destroy(_mat);
        if (_mistMat != null) Destroy(_mistMat);
        if (_strandMat != null) Destroy(_strandMat);
        if (_cascadeMat != null) Destroy(_cascadeMat);
        if (_fallMat != null) Destroy(_fallMat);
        if (_riverRockMat != null) Destroy(_riverRockMat);
        if (_rockMeshes != null) foreach (var m in _rockMeshes) if (m != null) Destroy(m);
    }

    readonly List<Texture2D> _wakeTextures = new List<Texture2D>();
    readonly List<Mesh> _ribbons = new List<Mesh>();

    // Hides the ribbon where it runs under a lake's water (the lake surface draws the water there): vertices inside a
    // body's footprint and below its level + 0.1 m get alpha 0. Call once the lakes are registered.
    public void ClipUnder(IList<WaterBodyDesc> bodies)
    {
        if (bodies == null || bodies.Count == 0) return;
        int hidden = 0;
        foreach (var m in _ribbons)
        {
            if (m == null) continue;
            var v = m.vertices;
            var c = m.colors;
            bool changed = false;
            for (int i = 0; i < v.Length; i++)
                foreach (var b in bodies)
                {
                    if (b.footprint == null || Vector3.Dot(b.up, v[i]) > b.level + 0.1f || !b.footprint.Contains(v[i])) continue;
                    if (c[i].a > 0f) { c[i].a = 0f; changed = true; hidden++; }
                    break;
                }
            if (changed) m.colors = c;
        }
        if (hidden > 0) Debug.Log($"[WaterRivers] {hidden} ribbon vertices under lakes hidden.");
    }

    // A calm (lowland) river point not under any lake: the middle of the longest run of a river with a bed slope under
    // 0.02, outside every body. False if the river has none.
    public bool TryLowlandPoint(int index, IList<WaterBodyDesc> bodies, out Vector3 point, out Vector3 flow, out float width)
    {
        point = flow = default; width = 0f;
        if (hydrology == null || index < 0 || index >= hydrology.rivers.Count) return false;
        var r = hydrology.rivers[index];
        int n = r.points.Length, bestStart = -1, bestLen = 0, start = -1;
        for (int i = 1; i <= n; i++)
        {
            bool ok = i < n;
            if (ok)
            {
                Vector3 a = r.points[i - 1], b = r.points[i];
                float run = new Vector2(b.x - a.x, b.z - a.z).magnitude;
                ok = run > 1e-4f && (a.y - b.y) / run < 0.02f;
                Vector3 s = b; s.y = r.surface[i];
                if (ok && bodies != null)
                    foreach (var body in bodies)
                        if (body.footprint != null && Vector3.Dot(body.up, s) <= body.level + 0.5f && body.footprint.Contains(s)) { ok = false; break; }
            }
            if (ok) { if (start < 0) start = i; }
            else if (start >= 0) { if (i - start > bestLen) { bestLen = i - start; bestStart = start; } start = -1; }
        }
        if (bestStart < 0 || bestLen < 6) return false;
        int mid = bestStart + bestLen / 2;
        point = r.points[mid]; point.y = r.surface[mid];
        flow = r.points[Mathf.Min(n - 1, mid + 1)] - r.points[Mathf.Max(0, mid - 1)]; flow.y = 0f; flow.Normalize();
        width = r.width[mid];
        return true;
    }

    void Clear()
    {
        foreach (var t in _wakeTextures) if (t != null) Destroy(t);
        _wakeTextures.Clear();
        foreach (var m in _ribbons) if (m != null) Destroy(m);
        _ribbons.Clear();
        foreach (var g in _made) if (g != null) Destroy(g);
        _made.Clear();
        RiverMidpoints.Clear();
        Falls.Clear();
        _impacts.Clear();
        WaterImpacts.Clear(this);
        _builtVersion = -1;
        if (WaterSystem.Instance != null) foreach (int id in _poolIds) WaterSystem.Instance.Unregister(id);
        _poolIds.Clear();
    }

    public void Build()
    {
        Clear();
        if (hydrology == null) return;
        var sh = streamShader != null ? streamShader : Shader.Find("MarchingCubes/WaterStream");
        if (sh == null) { Debug.LogWarning("[WaterRivers] Shader MarchingCubes/WaterStream not found: no river water."); return; }
        if (_mat == null)
        {
            _mat = new Material(sh) { name = "WaterStream (runtime)", hideFlags = HideFlags.DontSave };
            var ws = WaterSystem.Instance != null ? WaterSystem.Instance : FindFirstObjectByType<WaterSystem>();
            if (ws != null) _mat.SetTexture("_WaterDetailNormal", ws.DetailNormal);
            if (preset != null)
            {
                _mat.SetVector("_Absorption", preset.absorption);
                _mat.SetVector("_ScatterColor", (Vector4)preset.scatterColor);
                _mat.SetVector("_Turbidity", new Vector4(preset.turbidityColor.r, preset.turbidityColor.g, preset.turbidityColor.b, preset.turbidity));
                _mat.SetVector("_LanternScatter", (Vector4)preset.scatterColor);
            }
            var flowAtlas = WaterParticles.FlowAtlas;
            if (flowAtlas != null) { _mat.SetTexture("_FlowAtlas", flowAtlas); _mat.SetFloat("_UseFlowAtlas", 1f); }
            _mat.SetFloat("_CaveDark", cave ? 1f : 0f);
            // caves: streams narrower than 3.5 m fade out from 34 to 44 m (the terrain's LOD0 box is 48 m; beyond it
            // the gour rims and grooves holding them are not resolved and the ribbons read as floating strips)
            if (cave) _mat.SetVector("_NearFade", new Vector4(34f, 44f, 3.5f, 0f));
        }
        for (int r = 0; r < hydrology.rivers.Count; r++)
        {
            var river = hydrology.rivers[r];
            if (river.points == null || river.points.Length < 2) continue;
            var go = new GameObject("River " + r);
            go.transform.SetParent(transform, false);
            var ribbon = BuildRibbon(river, hydrology, r);
            _ribbons.Add(ribbon);
            go.AddComponent<MeshFilter>().sharedMesh = ribbon;
            var mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterial = _mat;
            var flow = BakeFlow(river, r, out float ribbonLength);
            _wakeTextures.Add(flow);
            var mpb = new MaterialPropertyBlock();
            mpb.SetTexture("_FlowTex", flow);
            mpb.SetFloat("_RibbonLength", ribbonLength);
            mpb.SetFloat("_HasFlow", 1f);
            mr.SetPropertyBlock(mpb);
            mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            mr.receiveShadows = false;
            _made.Add(go);
            var mid = river.points[river.points.Length / 2];
            RiverMidpoints.Add(new Vector3(mid.x, river.surface[river.points.Length / 2], mid.z));
        }
        MistMaterial();   // first: whether the particles are lit decides their tint
        foreach (var f in hydrology.falls)
        {
            if (f.river < 0 || f.river >= hydrology.rivers.Count) continue;
            var river = hydrology.rivers[f.river];
            float w = river.width[Mathf.Clamp(f.to, 0, river.width.Length - 1)];
            Falls.Add(new FallView { top = f.top, foot = f.foot, drop = f.drop, width = w });
            _impacts.Add(new WaterImpacts.Impact
            {
                position = f.foot, radius = Mathf.Clamp(1.3f * w + 0.08f * f.drop, 2f, 10f), strength = Mathf.Clamp(f.drop * w / 30f, 0.4f, 1.5f),
            });
            _made.Add(MakeMist(f, w));
            var hm = MakeHighMist(f, w);
            if (hm != null) _made.Add(hm);
            _made.Add(MakeSplash(f, w));
            var sheet = MakeFallSheet(f, river, w);
            if (sheet != null) _made.Add(sheet);
            var lip = MakeLip(f, river, w);
            if (lip != null) _made.Add(lip);
        }
        // tumbling whitewater strands over the steep runs (not the falls): runs >= 4 m where the bed falls >= 0.3
        if (StrandMaterial() != null)
            for (int r = 0; r < hydrology.rivers.Count; r++)
            {
                var river = hydrology.rivers[r];
                int n = river.points == null ? 0 : river.points.Length;
                int i0 = -1;
                for (int i = 1; i <= n; i++)
                {
                    bool steep = i < n - 1 && !InFall(r, i) && SlopeAt(river, i) >= 0.3f;
                    if (steep && i0 < 0) i0 = i;
                    if (!steep && i0 >= 0)
                    {
                        int i1 = i - 1;
                        var run = new List<Vector3>();
                        float len = 0f;
                        for (int k = i0; k <= i1; k++)
                        {
                            Vector3 q = river.points[k]; q.y = river.surface[k] + 0.06f;
                            if (run.Count > 0) len += Vector3.Distance(run[run.Count - 1], q);
                            run.Add(q);
                        }
                        if (len >= 4f && run.Count >= 2 && run[0].y - run[run.Count - 1].y > 0.5f)
                        {
                            Vector3 dir = run[run.Count - 1] - run[0]; dir.y = 0f;
                            float w = river.width[(i0 + i1) / 2];
                            var cgo = new GameObject("Cascade strands");
                            cgo.transform.SetParent(transform, false);
                            cgo.AddComponent<MeshFilter>().sharedMesh = BuildStrandMesh(run, dir.sqrMagnitude > 1e-6f ? dir.normalized : Vector3.forward, 0.8f * w, 1.5f, (uint)(r * 977 + i0), true);
                            var cmr = cgo.AddComponent<MeshRenderer>();
                            cmr.sharedMaterial = CascadeMaterial();
                            cmr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                            cmr.receiveShadows = false;
                            _made.Add(cgo);
                        }
                        i0 = -1;
                    }
                }
            }

        // spray along cascades: one bounded system per ~20 m of steep river (at most kMaxSpray)
        int sprays = 0;
        for (int r = 0; r < hydrology.rivers.Count && sprays < kMaxSpray; r++)
        {
            var river = hydrology.rivers[r];
            float steepRun = 0f;
            for (int i = 1; i < river.points.Length && sprays < kMaxSpray; i++)
            {
                Vector3 a = river.points[i - 1], b = river.points[i];
                float run = new Vector2(b.x - a.x, b.z - a.z).magnitude;
                if (run < 1e-4f || (a.y - b.y) / run < 0.35f) { steepRun = 0f; continue; }
                steepRun += run;
                if (steepRun < 20f) continue;
                steepRun = 0f;
                _made.Add(MakeCascadeSpray(new Vector3(b.x, river.surface[i], b.z), river.width[i]));
                sprays++;
            }
        }
        _fallFeet = new Vector3[Falls.Count];
        for (int i = 0; i < Falls.Count; i++) _fallFeet[i] = Falls[i].foot;
        BuildRocks();
        WaterImpacts.Set(this, _impacts);
        _builtVersion = hydrology.version;
        Debug.Log($"[WaterRivers] {hydrology.rivers.Count} river ribbons, {Falls.Count} waterfalls (hydrology bake {hydrology.version}).");
    }

    void Update()
    {
        var camI = Camera.main;
        if (camI != null) WaterImpacts.Publish(camI.transform.position);
        if (_reconformAt > 0f && Time.time >= _reconformAt && !_conforming) { _reconformAt = -1f; Reconform(); }
        var src = _source != null ? _source : hydrology;
        if (!_conforming && src != null && _builtVersion >= 0 && src.version != _builtVersion) StartCoroutine(BuildRoutine(src, false));   // rebaked while playing
        // foam rings spreading on the plunge pools near the camera
        var cam = Camera.main;
        if (cam != null && Time.time >= _nextSplashRipple)
        {
            _nextSplashRipple = Time.time + 0.3f;
            Vector3 c = cam.transform.position;
            for (int i = 0; i < _fallFeet.Length; i++)
                if ((_fallFeet[i] - c).sqrMagnitude < 150f * 150f) WaterRipples.Emit(_fallFeet[i], 0.8f);
        }
        DrawRocks();
    }

    // The foam wakes of a river's rocks in ribbon space (u across 0..1 at 16 texels, v = arc metres at up to 2 per m):
    // white trailing downstream of each rock (widening, fading over ~5 rock sizes) and a pillow just upstream.
    // Null when the river has no rocks.
    // The flow at (xm across from the centre, ym along) of a ribbon `width` wide with rocks (along, across, size):
    // relative to the ribbon's speed (1 = mid-stream, open water), and the foam source. Pure (tests).
    public static void FlowSample(float xm, float ym, float width, IList<(float along, float across, float size)> rocks, out float vx, out float vy, out float foam)
    {
        float e = Mathf.Clamp01(Mathf.Abs(2f * xm / Mathf.Max(0.1f, width)));
        float bank = 0.15f + 0.85f * (1f - e * e * e);
        vx = 0f; vy = bank; foam = 0f;
        foreach (var (along, acrossR, size) in rocks)
        {
            float a = 0.5f * size;
            float X = ym - along, Y = xm - acrossR;
            if (X < -3f * a || X > 9f * a || Mathf.Abs(Y) > 4f * a) continue;
            float r2 = X * X + Y * Y, a2 = a * a;
            if (r2 < a2) { vx = 0f; vy = 0f; foam = 1f; return; }
            float r4 = r2 * r2;
            // potential flow around a cylinder (flow along +X): the perturbation, scaled by the local speed
            vy += bank * (-a2 * (X * X - Y * Y) / r4);
            vx += bank * (-2f * a2 * X * Y / r4);
            // pillow: the water piling up just upstream
            if (X < 0f) foam = Mathf.Max(foam, Mathf.Exp(-(Mathf.Sqrt(r2) - a) / (0.35f * a)) * 0.8f);
            if (X > 0f)
            {
                float w = Mathf.Exp(-X / (3f * a));
                float g = Mathf.Clamp01(1f - (Y / (1.3f * a)) * (Y / (1.3f * a)));
                vy -= bank * 1.5f * w * g;                   // the eddy: flow reversing in the lee
                vx -= bank * 0.35f * (Y / a) * w * g;         // drawn in towards the wake's axis
                float sh = (Mathf.Abs(Y) - a) / (0.35f * a);
                foam = Mathf.Max(foam, Mathf.Exp(-sh * sh) * Mathf.Exp(-X / (5f * a)) * 0.9f);
            }
        }
        float sp = Mathf.Sqrt(vx * vx + vy * vy);
        foam = Mathf.Max(foam, Mathf.Clamp01((sp - 1.12f) * 2.5f));   // converging, speeding up around obstacles
    }

    // The ribbon's flow field (spike piece 4), in ribbon space at 0.5 m along x 16 across: velocity relative to the
    // ribbon's speed - slow at the banks (0.15 at the edge: no-slip), split around each rock (potential flow around a
    // cylinder), an eddy behind it (the flow reversing in the rock's lee and recovering over ~3 radii) - and a foam
    // source: pillows upstream of rocks, the shear lines of their wakes, and where the flow converges and speeds up.
    // RGBA8: R across velocity (+-2, 0.5 = 0), G along velocity (-1..2), B foam, A 1.
    Texture2D BakeFlow(HydrologyAsset.RiverData river, int index, out float length)
    {
        int n = river.points.Length;
        var arc = new float[n];
        for (int i = 1; i < n; i++)
        {
            Vector3 a = river.points[i - 1]; a.y = river.surface[i - 1];
            Vector3 b = river.points[i]; b.y = river.surface[i];
            arc[i] = arc[i - 1] + Vector3.Distance(a, b);
        }
        length = Mathf.Max(1f, arc[n - 1]);
        var mine = new List<(float along, float across, float size)>();
        if (hydrology.rocks != null)
            foreach (var k in hydrology.rocks)
            {
                if (k.river != index) continue;
                int best = 0; float bestD = float.MaxValue;
                for (int i = 0; i < n; i++)
                {
                    float d = new Vector2(river.points[i].x - k.position.x, river.points[i].z - k.position.z).sqrMagnitude;
                    if (d < bestD) { bestD = d; best = i; }
                }
                Vector3 p = river.points[best], nx = river.points[Mathf.Min(n - 1, best + 1)], pv = river.points[Mathf.Max(0, best - 1)];
                Vector2 dir = new Vector2(nx.x - pv.x, nx.z - pv.z);
                dir = dir.sqrMagnitude > 1e-8f ? dir.normalized : Vector2.up;
                Vector2 side = new Vector2(dir.y, -dir.x);   // matches BuildRibbon's across = up x flow
                Vector2 rel = new Vector2(k.position.x - p.x, k.position.z - p.z);
                float across = Vector2.Dot(rel, side);   // + towards uv.x = 1
                if (Mathf.Abs(across) > 0.5f * river.width[best] + k.size) continue;   // on the bank, out of the water
                mine.Add((arc[best] + Vector2.Dot(rel, dir), across, k.size));
            }
        const int wTex = 16;
        float ppm = Mathf.Min(2f, 4096f / length);
        int hTex = Mathf.Clamp(Mathf.CeilToInt(length * ppm) + 1, 2, 4096);
        var px = new byte[4 * wTex * hTex];
        var tex = new Texture2D(wTex, hTex, TextureFormat.RGBA32, false, true) { name = "River flow " + index, wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear, hideFlags = HideFlags.DontSave };
        int seg = 0;
        for (int y = 0; y < hTex; y++)
        {
            float ym = y / ppm;
            while (seg < n - 2 && arc[seg + 1] < ym) seg++;
            float width = Mathf.Max(1f, Mathf.Lerp(river.width[seg], river.width[Mathf.Min(n - 1, seg + 1)], Mathf.InverseLerp(arc[seg], arc[Mathf.Min(n - 1, seg + 1)], ym)));
            for (int x = 0; x < wTex; x++)
            {
                float u = (x + 0.5f) / wTex;
                FlowSample((u - 0.5f) * width, ym, width, mine, out float vx, out float vy, out float foam);
                int idx = 4 * (y * wTex + x);
                px[idx] = (byte)Mathf.RoundToInt(Mathf.Clamp01(vx / 4f + 0.5f) * 255f);
                px[idx + 1] = (byte)Mathf.RoundToInt(Mathf.Clamp01((vy + 1f) / 3f) * 255f);
                px[idx + 2] = (byte)Mathf.RoundToInt(Mathf.Clamp01(foam) * 255f);
                px[idx + 3] = 255;
            }
        }
        tex.SetPixelData(px, 0);
        tex.Apply(false, true);
        return tex;
    }


    bool InFall(int river, int i)
    {
        foreach (var f in hydrology.falls) if (f.river == river && i >= f.from - 1 && i <= f.to + 1) return true;
        return false;
    }

    static float SlopeAt(HydrologyAsset.RiverData r, int i)
    {
        int n = r.points.Length;
        Vector3 a = r.points[Mathf.Max(0, i - 1)], b = r.points[Mathf.Min(n - 1, i + 1)];
        float run = new Vector2(b.x - a.x, b.z - a.z).magnitude;
        return run > 1e-4f ? Mathf.Max(0f, r.surface[Mathf.Max(0, i - 1)] - r.surface[Mathf.Min(n - 1, i + 1)]) / run : 0f;
    }

    // ---- waterfalls: the lip - the river bending over the edge (spike piece 2) ----

    // The river's arc length (uv.y of its ribbon, m) at point i: the same sum BuildRibbon makes.
    static float ArcAt(HydrologyAsset.RiverData r, int i)
    {
        float arc = 0f;
        for (int k = 1; k <= i && k < r.points.Length; k++)
        {
            Vector3 a = r.points[k - 1], b = r.points[k];
            a.y = r.surface[k - 1]; b.y = r.surface[k];
            arc += Vector3.Distance(a, b);
        }
        return arc;
    }

    // The stream's own surface carried on over the lip along the fall line for its first ~3 m of fall: same material,
    // uv.y continuing the ribbon's metres, speed rising as the water accelerates (v = sqrt(v0^2 + 2 g s): the stream
    // shader's flow stretches with it), whitewater coming in, fading out as the fall's sheets take over. Without it
    // the river stopped at the edge and a separate sheet started.
    GameObject MakeLip(HydrologyAsset.FallData f, HydrologyAsset.RiverData river, float width)
    {
        if (_mat == null) return null;
        int from = Mathf.Clamp(f.from, 0, river.points.Length - 1);
        var line = new List<Vector3>();
        if (f.spine != null && f.spine.Length >= 2) line.AddRange(f.spine);
        else { line.Add(f.top); line.Add(f.foot); }
        float drop = Mathf.Max(0.5f, line[0].y - line[line.Count - 1].y);
        float lipFall = Mathf.Min(3f, 0.45f * drop);
        // rows: the last ribbon metre before the lip (flat), then down the fall line by fall height
        var rows = new List<Vector3>();
        var fallAt = new List<float>();
        Vector3 back = from > 0 ? new Vector3(river.points[from - 1].x, river.surface[from - 1], river.points[from - 1].z) : line[0] - (line[1] - line[0]).normalized;
        rows.Add(Vector3.Lerp(back, line[0], 0.5f)); fallAt.Add(-1f);
        float[] steps = { 0f, 0.08f, 0.2f, 0.4f, 0.7f, 1.1f, 1.6f, 2.2f, 3f };
        foreach (float st in steps)
        {
            float sf = st / 3f * lipFall;
            rows.Add(SpineAt(line, sf)); fallAt.Add(sf);
        }
        int n = rows.Count;
        var verts = new Vector3[2 * n]; var norms = new Vector3[2 * n]; var tans = new Vector4[2 * n];
        var uvs = new Vector2[2 * n]; var cols = new Color[2 * n];
        var tris = new int[6 * (n - 1)];
        float arc = ArcAt(river, from) - Vector3.Distance(rows[0], line[0]);
        Vector3 flowDir = line[line.Count - 1] - line[0]; flowDir.y = 0f;
        if (flowDir.sqrMagnitude < 1e-4f) flowDir = line[0] - back; flowDir.y = 0f;
        Vector3 across = Vector3.Cross(Vector3.up, flowDir.normalized).normalized;
        for (int i = 0; i < n; i++)
        {
            if (i > 0) arc += Vector3.Distance(rows[i - 1], rows[i]);
            Vector3 along = rows[Mathf.Min(n - 1, i + 1)] - rows[Mathf.Max(0, i - 1)];
            Vector3 nrm = Vector3.Cross(along, across).normalized;
            if (Vector3.Dot(nrm, Vector3.up) + Vector3.Dot(nrm, flowDir.normalized) < 0f) nrm = -nrm;   // up and out
            float sf = Mathf.Max(0f, fallAt[i]);
            float speed = Mathf.Clamp(Mathf.Sqrt(1.8f * 1.8f + 19.62f * sf), 1.8f, 7f);
            float foam = Mathf.Clamp01(0.35f + sf / Mathf.Max(0.3f, lipFall));
            float fade = fallAt[i] < 0f ? 1f : 1f - Mathf.SmoothStep(0f, 1f, sf / lipFall);
            float hw = 0.5f * width * (1f - 0.12f * sf / lipFall);
            for (int side = 0; side < 2; side++)
            {
                int v = 2 * i + side;
                verts[v] = rows[i] + across * (side == 0 ? -hw : hw);
                norms[v] = nrm;
                tans[v] = new Vector4(along.normalized.x, along.normalized.y, along.normalized.z, 1f);
                uvs[v] = new Vector2(side, arc);
                cols[v] = new Color(speed, foam, width, fade);
            }
            if (i < n - 1)
            {
                int t = 6 * i, v0 = 2 * i;
                tris[t] = v0; tris[t + 1] = v0 + 2; tris[t + 2] = v0 + 1;
                tris[t + 3] = v0 + 1; tris[t + 4] = v0 + 2; tris[t + 5] = v0 + 3;
            }
        }
        var m = new Mesh { name = "Waterfall lip" };
        m.vertices = verts; m.normals = norms; m.tangents = tans; m.uv = uvs; m.colors = cols; m.triangles = tris;
        m.RecalculateBounds();
        _ribbons.Add(m);
        var go = new GameObject("Waterfall lip");
        go.transform.SetParent(transform, false);
        go.AddComponent<MeshFilter>().sharedMesh = m;
        var mr = go.AddComponent<MeshRenderer>();
        mr.sharedMaterial = _mat;
        mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        mr.receiveShadows = false;
        return go;
    }

    // ---- waterfalls: layered sheets (a core and two breakup strands in front), each on a ballistic arc ----

    GameObject MakeFallSheet(HydrologyAsset.FallData f, HydrologyAsset.RiverData river, float width)
    {
        var sh = fallShader != null ? fallShader : Shader.Find("MarchingCubes/WaterFall");
        if (sh == null) return null;
        if (_fallMat == null)
        {
            _fallMat = new Material(sh) { name = "WaterFall (runtime)", hideFlags = HideFlags.DontSave };
            _fallMat.SetFloat("_CaveDark", cave ? 1f : 0f);
            var atlas = WaterParticles.FallAtlas;
            if (atlas != null) { _fallMat.SetTexture("_Atlas", atlas); _fallMat.SetFloat("_UseAtlas", 1f); }
        }
        int from = Mathf.Clamp(f.from, 0, river.points.Length - 1), to = Mathf.Clamp(f.to, 0, river.points.Length - 1);
        Vector3 top = river.points[from]; top.y = river.surface[from];
        Vector3 foot = river.points[to]; foot.y = Mathf.Min(river.surface[to], top.y - 0.5f);
        Vector3 lipDir = river.points[Mathf.Min(from + 1, river.points.Length - 1)] - river.points[Mathf.Max(from - 1, 0)];
        lipDir.y = 0f;
        lipDir = lipDir.sqrMagnitude > 1e-6f ? lipDir.normalized : Vector3.forward;
        float drop = top.y - foot.y;
        float v0 = 1.8f;
        var go = new GameObject("Waterfall");
        go.transform.SetParent(transform, false);
        // the spine: the river's water surface from the lip to the foot (the sheets hug the real fall line)
        var spine = new List<Vector3>();
        for (int i = from; i <= to; i++) { var q = river.points[i]; q.y = river.surface[i]; spine.Add(q); }
        bool ballistic = f.spine != null && f.spine.Length >= 2;
        if (ballistic)
        {
            // conformed: the water leaves the lip and falls (WaterRiverConform.BallisticSpine)
            spine.Clear(); spine.AddRange(f.spine);
            Vector3 d = f.spine[f.spine.Length - 1] - f.spine[0]; d.y = 0f;
            if (d.sqrMagnitude > 1e-4f) lipDir = d.normalized;
        }
        else if (spine.Count < 2 || spine[0].y - spine[spine.Count - 1].y < 1f)
        {
            // the path does not carry the drop (a cave fall: knee to node): a straight spine from the top to the foot
            spine.Clear(); spine.Add(f.top); spine.Add(f.foot);
        }
        go.AddComponent<MeshFilter>().sharedMesh = BuildFallMesh(spine, lipDir, width, v0, (uint)(f.river * 131 + f.from), ballistic);
        var mr = go.AddComponent<MeshRenderer>();
        mr.sharedMaterial = _fallMat;
        mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        if (width <= narrowFallWidth && StrandMaterial() != null)
        {
            // a narrow fall: falling strands near the camera, the ribbon body only beyond strandRange (LOD)
            var sgo = new GameObject("Waterfall strands");
            sgo.transform.SetParent(go.transform, false);
            sgo.AddComponent<MeshFilter>().sharedMesh = BuildStrandMesh(spine, lipDir, width, v0, (uint)(f.river * 131 + f.from));
            var smr = sgo.AddComponent<MeshRenderer>();
            smr.sharedMaterial = _strandMat;
            smr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            smr.receiveShadows = false;
            var lod = go.AddComponent<WaterFallLod>();
            lod.near = smr; lod.far = mr; lod.range = strandRange;
            lod.centre = SpineAt(spine, 0.5f * (spine[0].y - spine[spine.Count - 1].y));
        }
        // spray shed along the whole drop, thickening towards the foot
        var sprayGo = new GameObject("Waterfall spray");
        sprayGo.transform.SetParent(go.transform, false);
        sprayGo.AddComponent<WaterFallSpray>().Set(spine, lipDir, width, v0, MistScale(f.drop, width), MistMaterial(), Tint(new Color(0.92f, 0.96f, 1f, 1f)));
        return go;
    }

    // Three layers: (width factor, opacity, lateral offset in widths, distance in front in m).
    // Spike piece 3: two layers, both dithered opaque (no translucent stack): (width scale, opacity, across offset,
    // outward) - the dark refracting core, and the lit whitewater shell a little wider and in front of it (its silhouette
    // is roughened in the shader). uv1.y tells them apart (0 core, 1 shell).
    static readonly Vector4[] kFallLayers = { new Vector4(1f, 1f, 0f, 0f), new Vector4(1.15f, 1f, 0f, 0.18f) };

    // The point of the spine `fallen` metres below its top (by water height), interpolated.
    static Vector3 SpineAt(List<Vector3> spine, float fallen)
    {
        float y = spine[0].y - fallen;
        for (int i = 0; i + 1 < spine.Count; i++)
            if (spine[i + 1].y <= y)
            {
                float t = Mathf.InverseLerp(spine[i].y, spine[i + 1].y, y);
                return Vector3.Lerp(spine[i], spine[i + 1], t);
            }
        return spine[spine.Count - 1];
    }

    // Sheets down the spine (top to foot by water height), each row pushed out from the face by the ballistic
    // distance of water leaving the lip at v0 (largest just below the lip, back onto the face by the foot), so the
    // curtain arcs out and still lands in the pool. One row per ~1.2 m of fall (at least 18).
    [Tooltip("Falls this wide or narrower are drawn as falling strands near the camera (wider: the bowed body).")]
    public float narrowFallWidth = 4f;
    [Tooltip("Strands within this distance; the simple body beyond (LOD).")]
    public float strandRange = 120f;
    Material _strandMat;

    Material _cascadeMat;

    // Cascades' strands: the falls' material; in caves fading out before the terrain's LOD0 edge like the small
    // ribbons they lie on.
    Material CascadeMaterial()
    {
        if (_cascadeMat != null) return _cascadeMat;
        if (StrandMaterial() == null) return null;
        _cascadeMat = new Material(_strandMat) { name = "WaterFall cascade strands (runtime)", hideFlags = HideFlags.DontSave };
        if (cave) _cascadeMat.SetVector("_NearFade", new Vector4(34f, 44f, 0f, 0f));
        return _cascadeMat;
    }

    Material StrandMaterial()
    {
        if (_strandMat != null) return _strandMat;
        var sh = Shader.Find("MarchingCubes/WaterFallStrands");
        var atlas = WaterParticles.FallAtlas;
        if (sh == null || atlas == null) return null;
        _strandMat = new Material(sh) { name = "WaterFall strands (runtime)", hideFlags = HideFlags.DontSave };
        _strandMat.SetTexture("_Atlas", atlas);
        _strandMat.SetFloat("_CaveDark", cave ? 1f : 0f);
        return _strandMat;
    }

    // A narrow fall as strands: each a trail (two vertices per row, every ~1 m of fall; the shader turns it to the
    // camera) following the fall line, offset across by its launch position plus a sideways drift, and along by its own
    // launch speed (+-20 %), both growing with the time of flight - the fall widens and frays; strands widen as they
    // fall and break up. Two dark core strands give coherence near the lip. count ~ 6 per m of width (6..24).
    // cascade: strands of whitewater tumbling over a steep run (3 per m of width, no core, a third of the spread,
    // ending at the run's end).
    public static Mesh BuildStrandMesh(List<Vector3> spine, Vector3 lipDir, float width, float v0, uint seed, bool cascade = false)
    {
        float drop = Mathf.Max(0.5f, spine[0].y - spine[spine.Count - 1].y);
        int rows = Mathf.Clamp(Mathf.CeilToInt(drop / 1.0f) + 1, 12, 120);
        int strands = cascade ? Mathf.Clamp(Mathf.RoundToInt(width * 3f), 3, 16) : Mathf.Clamp(Mathf.RoundToInt(width * 6f), 6, 24);
        int cores = cascade ? 0 : 2;
        float spreadK = cascade ? 0.3f : 1f;
        float under = cascade ? 0f : 0.4f;   // a fall's strands run on 0.4 m below the landing (into the pool / lake, or the ground)
        Vector3 across = Vector3.Cross(Vector3.up, lipDir).normalized;
        var verts = new List<Vector3>(); var norms = new List<Vector3>(); var uv0 = new List<Vector2>(); var uv1 = new List<Vector2>();
        var cols = new List<Color>(); var tris = new List<int>();
        uint h = seed * 2654435761u + 17u;
        float R() { h ^= h << 13; h ^= h >> 17; h ^= h << 5; return (h & 0xFFFFFF) / 16777215f; }
        for (int k = 0; k < strands + cores; k++)
        {
            bool core = k >= strands;
            float off = core ? (R() - 0.5f) * 0.3f * width : (R() - 0.5f) * width;
            float vScale = core ? 1f : 0.8f + 0.4f * R();
            float drift = ((R() - 0.5f) * 0.9f + off / Mathf.Max(0.5f, width) * 0.6f) * spreadK;   // m/s sideways, outward-biased
            float w0 = core ? 0.45f * width : Mathf.Lerp(0.2f, 0.55f, R()) * Mathf.Max(0.6f, width / 2.2f);
            float sSeed = R();
            float opacity = core ? 1f : 0.4f + 0.5f * R();
            int b = verts.Count;
            Vector3 prev = Vector3.zero;
            for (int r = 0; r < rows; r++)
            {
                float t01 = r / (rows - 1f);
                float sFall = (drop + under) * t01;
                float tau = (Mathf.Sqrt(v0 * v0 + 19.62f * sFall) - v0) / 9.81f;
                Vector3 c = SpineAt(spine, Mathf.Min(sFall, drop)) + Vector3.down * Mathf.Max(0f, sFall - drop) + across * (off * (1f + 0.6f * spreadK * t01) + drift * tau) + lipDir * ((vScale - 1f) * v0 * tau * spreadK);
                Vector3 nxt = SpineAt(spine, Mathf.Min(drop, sFall + 1f));
                Vector3 dir = r == 0 ? (nxt - c) : (c - prev);
                if (dir.sqrMagnitude < 1e-6f) dir = Vector3.down;
                prev = c;
                float w = w0 * (1f + 1.5f * t01);
                for (int side = 0; side < 2; side++)
                {
                    verts.Add(c); norms.Add(dir.normalized);
                    uv0.Add(new Vector2(side, sFall)); uv1.Add(new Vector2(sSeed, w));
                    cols.Add(new Color(core ? 1f : 0f, v0, drop, opacity));
                }
                if (r < rows - 1)
                {
                    int i0 = b + 2 * r;
                    tris.Add(i0); tris.Add(i0 + 2); tris.Add(i0 + 1);
                    tris.Add(i0 + 1); tris.Add(i0 + 2); tris.Add(i0 + 3);
                }
            }
        }
        var m = new Mesh { name = "Waterfall strands" };
        if (verts.Count > 65000) m.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
        m.SetVertices(verts); m.SetNormals(norms); m.SetUVs(0, uv0); m.SetUVs(1, uv1); m.SetColors(cols); m.SetTriangles(tris, 0);
        m.RecalculateBounds();
        var bb = m.bounds; bb.Expand(2f * width + 2f); m.bounds = bb;   // the trails are widened in the shader
        return m;
    }

    // `ballistic`: the spine already is the fall line (no extra push out from the face).
    public static Mesh BuildFallMesh(List<Vector3> spine, Vector3 lipDir, float width, float v0, uint seed, bool ballistic = false)
    {
        float drop = Mathf.Max(0.5f, spine[0].y - spine[spine.Count - 1].y);
        int rows = Mathf.Clamp(Mathf.CeilToInt(drop / 1.0f) + 1, 18, 140), cols = 9;
        int nl = kFallLayers.Length;
        var verts = new List<Vector3>(nl * rows * cols);
        var norms = new List<Vector3>(); var uvs = new List<Vector2>(); var uv1 = new List<Vector2>(); var cols4 = new List<Color>();
        var tris = new List<int>();
        Vector3 across = Vector3.Cross(Vector3.up, lipDir).normalized;
        for (int l = 0; l < nl; l++)
        {
            Vector4 L = kFallLayers[l];
            float layerSeed = ((seed * 2654435761u + (uint)l * 40503u) & 0xFFFF) / 65535f;
            int b = verts.Count;
            for (int r = 0; r < rows; r++)
            {
                float t = r / (rows - 1f);
                float sFall = drop * t;
                float tau = (Mathf.Sqrt(v0 * v0 + 19.62f * sFall) - v0) / 9.81f;
                float outward = ballistic ? 0f : Mathf.Min(v0 * tau, 0.35f * drop + 0.5f) * (1f - t * t);
                Vector3 centre = SpineAt(spine, sFall) + lipDir * (outward + L.w) + across * (L.z * width);
                float w = width * L.x * (1f + Mathf.Min(1.6f, 0.025f * drop) * t);   // a fall spreads as it loses coherence (x2.6 over 80 m)
                for (int c = 0; c < cols; c++)
                {
                    float u = c / (cols - 1f);
                    float xm = (u - 0.5f) * w;
                    float bow = 0.12f * w * (1f - (2f * u - 1f) * (2f * u - 1f));   // a bowed curtain, not a flat plane
                    verts.Add(centre + across * xm + lipDir * bow);
                    norms.Add(lipDir);
                    uvs.Add(new Vector2(u, sFall));
                    uv1.Add(new Vector2(xm + 37f * l, l));
                    cols4.Add(new Color(layerSeed, L.y, drop, v0));
                }
            }
            for (int r = 0; r < rows - 1; r++)
                for (int c = 0; c < cols - 1; c++)
                {
                    int i0 = b + r * cols + c;
                    tris.Add(i0); tris.Add(i0 + cols); tris.Add(i0 + 1);
                    tris.Add(i0 + 1); tris.Add(i0 + cols); tris.Add(i0 + cols + 1);
                }
        }
        var m = new Mesh { name = "Waterfall sheets" };
        if (verts.Count > 65000) m.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
        m.SetVertices(verts); m.SetNormals(norms); m.SetUVs(0, uvs); m.SetUVs(1, uv1); m.SetColors(cols4); m.SetTriangles(tris, 0);
        m.RecalculateBounds();
        return m;
    }

    const int kMaxSpray = 40;

    // Spray over a cascade: low, short-lived white droplets blowing off the whitewater.
    GameObject MakeCascadeSpray(Vector3 at, float width)
    {
        var go = new GameObject("Cascade spray");
        go.transform.SetParent(transform, false);
        go.transform.SetPositionAndRotation(at, Quaternion.FromToRotation(Vector3.forward, Vector3.up));
        var ps = go.AddComponent<ParticleSystem>();
        ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
        var main = ps.main;
        main.loop = true;
        main.startLifetime = new ParticleSystem.MinMaxCurve(0.5f, 1.4f);
        main.startSpeed = new ParticleSystem.MinMaxCurve(0.8f, 2.5f);
        main.startSize = new ParticleSystem.MinMaxCurve(0.3f, 1.0f);
        main.startColor = Tint(new Color(1f, 1f, 1f, 0.35f));
        main.gravityModifier = 0.6f;
        main.maxParticles = 120;
        main.simulationSpace = ParticleSystemSimulationSpace.World;
        var em = ps.emission;
        em.rateOverTime = Mathf.Clamp(4f * width, 10f, 60f);
        var shape = ps.shape;
        shape.shapeType = ParticleSystemShapeType.Cone;
        shape.angle = 50f;
        shape.radius = Mathf.Max(0.5f, 0.4f * width);
        var r = go.GetComponent<ParticleSystemRenderer>();
        r.sharedMaterial = MistMaterial();
        r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        ps.Play();
        return go;
    }

    // The aerated white water at the foot: short-lived, fast, bright spray (with the mist).
    GameObject MakeSplash(HydrologyAsset.FallData f, float width)
    {
        var go = new GameObject("Waterfall splash");
        go.transform.SetParent(transform, false);
        go.transform.position = f.foot + Vector3.up * 0.2f;
        go.transform.rotation = Quaternion.FromToRotation(Vector3.forward, Vector3.up);
        var ps = go.AddComponent<ParticleSystem>();
        ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
        var main = ps.main;
        main.loop = true;
        main.startLifetime = new ParticleSystem.MinMaxCurve(0.4f, 1.1f);
        main.startSpeed = new ParticleSystem.MinMaxCurve(2f, 5f + 0.3f * f.drop);
        main.startSize = new ParticleSystem.MinMaxCurve(0.3f, 1.2f);
        main.startColor = Tint(new Color(1f, 1f, 1f, 0.35f));
        main.gravityModifier = 1f;
        main.maxParticles = Mathf.Max(8, mistMaxParticles);
        main.simulationSpace = ParticleSystemSimulationSpace.World;
        var em = ps.emission;
        em.rateOverTime = Mathf.Clamp(6f * f.drop * width, 20f, 300f);
        var shape = ps.shape;
        shape.shapeType = ParticleSystemShapeType.Cone;
        shape.angle = 35f;
        shape.radius = Mathf.Max(0.5f, 0.45f * width);
        var col = ps.colorOverLifetime;
        col.enabled = true;
        var grad = new Gradient();
        grad.SetKeys(new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
                     new[] { new GradientAlphaKey(0.9f, 0f), new GradientAlphaKey(0f, 1f) });
        col.color = grad;
        var r = go.GetComponent<ParticleSystemRenderer>();
        r.sharedMaterial = MistMaterial();
        r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        ps.Play();
        return go;
    }

    // ---- river rocks: the baked boulders, drawn instanced with the rock meshes ----

    void BuildRocks()
    {
        if (_rockMatrices != null) foreach (var l in _rockMatrices) l.Clear();
        RockInstanceCount = 0;
        if (hydrology.rocks != null) foreach (var k in hydrology.rocks) AddRock(k.position, k.size, k.seed);
        foreach (var e in _extraRocks) AddRock(e.Key, e.Key.w, e.Value);   // the rocks from elsewhere stay
    }

    float[] _rockExt, _rockMinY, _rockHeight;

    // The rock meshes (built once; false without a style and material - in the Editor the lab defaults are loaded).
    bool EnsureRockMeshes()
    {
        if (_rockMeshes != null) return true;
#if UNITY_EDITOR
        if (rockStyle == null) rockStyle = UnityEditor.AssetDatabase.LoadAssetAtPath<RockStyle>("Assets/TerrainGen/Config/Rocks/Styles/WindRounded.asset");
        if (rockMaterial == null) rockMaterial = UnityEditor.AssetDatabase.LoadAssetAtPath<Material>(RockPrototypeSet.RockMaterialPath);
#endif
        if (rockStyle == null || rockMaterial == null) return false;
        // river stones: grey-brown and washed (low saturation), not blended into the grass around them
        if (_riverRockMat == null)
        {
            _riverRockMat = new Material(rockMaterial) { name = "River rock (runtime)", hideFlags = HideFlags.DontSave };
            // dark, wet river stone with a varied tint (water darkens rock; washed of the biome's saturation)
            _riverRockMat.SetVector("_SatRange", new Vector4(0.1f, 0.45f, 0f, 0f));
            _riverRockMat.SetVector("_ValueRange", new Vector4(0.32f, 0.62f, 0f, 0f));
            _riverRockMat.SetFloat("_HueJitter", 0.08f);
            _riverRockMat.SetFloat("_GroundBlendHeight", 0f);
            _riverRockMat.enableInstancing = true;
        }
        int nv = Mathf.Max(1, rockVariants);
        _rockMeshes = new Mesh[nv];
        _rockMatrices = new List<Matrix4x4>[nv];
        _rockExt = new float[nv]; _rockMinY = new float[nv]; _rockHeight = new float[nv];
        for (int v = 0; v < nv; v++)
        {
            _rockMeshes[v] = RockMeshBuilder.BuildMesh(rockStyle, RockPrototypeSet.VariantSeed(77u, v), 1, RockSizeClass.Boulder);
            _rockMatrices[v] = new List<Matrix4x4>();
            var bb = _rockMeshes[v].bounds;
            var e = bb.extents;
            _rockExt[v] = Mathf.Max(0.01f, Mathf.Max(e.x, Mathf.Max(e.y, e.z)));
            _rockMinY[v] = bb.min.y; _rockHeight[v] = Mathf.Max(0.01f, bb.size.y);
        }
        return true;
    }

    void AddRock(Vector3 position, float size, uint seed)
    {
        if (!EnsureRockMeshes()) return;
        int nv = _rockMeshes.Length;
        int v = (int)(seed % (uint)nv);
        float sc = size / (2f * _rockExt[v]);
        var rot = Quaternion.Euler(((seed >> 8) & 15) - 7.5f, (seed >> 13) % 360u, ((seed >> 22) & 15) - 7.5f);   // tilted +-7.5 deg: less of an edge lifted off the bed
        RockInstanceCount++;
        // RockData's convention: position.y = the bed + 0.4 size. Seat the mesh's own bottom (its bounds, not a guessed
        // half-height: the rock meshes are flatter than wide, which floated them) a quarter of its height into the bed.
        float sy = sc * 0.8f;
        float bed = position.y - 0.4f * size;
        float pivotY = bed - _rockMinY[v] * sy - 0.25f * _rockHeight[v] * sy;
        _rockMatrices[v].Add(Matrix4x4.TRS(new Vector3(position.x, pivotY, position.z), rot, new Vector3(sc, sy, sc)));
    }

    // Rocks from elsewhere (cave lakes, pools): xyz = position (as RockData: the bed + 0.4 size), w = size.
    public void AddRocks(IList<Vector4> rocks, uint seed)
    {
        if (rocks == null) return;
        for (int i = 0; i < rocks.Count; i++)
        {
            uint h = TerrainNoise.Hash(seed, (uint)i, 0x40C5u);
            _extraRocks.Add(new KeyValuePair<Vector4, uint>(rocks[i], h));
            AddRock(rocks[i], rocks[i].w, h);
        }
    }

    readonly List<KeyValuePair<Vector4, uint>> _extraRocks = new List<KeyValuePair<Vector4, uint>>();

    void DrawRocks()
    {
        if (_rockMeshes == null) return;
        var rp = new RenderParams(_riverRockMat != null ? _riverRockMat : rockMaterial) { shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.On, receiveShadows = true };
        for (int v = 0; v < _rockMeshes.Length; v++)
        {
            var list = _rockMatrices[v];
            for (int start = 0; start < list.Count; start += _rockBatch.Length)
            {
                int n = Mathf.Min(_rockBatch.Length, list.Count - start);
                list.CopyTo(start, _rockBatch, 0, n);
                Graphics.RenderMeshInstanced(rp, _rockMeshes[v], 0, _rockBatch, n);
            }
        }
    }

    // The ribbon: two vertices per point at the water surface, across = up x flow.
    public static Mesh BuildRibbon(HydrologyAsset.RiverData river, HydrologyAsset h, int index)
    {
        int n = river.points.Length;
        var verts = new Vector3[2 * n];
        var norms = new Vector3[2 * n];
        var tans = new Vector4[2 * n];
        var uvs = new Vector2[2 * n];
        var cols = new Color[2 * n];
        var tris = new int[6 * (n - 1)];
        float arc = 0f;
        for (int i = 0; i < n; i++)
        {
            Vector3 c = river.points[i];
            c.y = river.surface[i];
            Vector3 prev = river.points[Mathf.Max(0, i - 1)], next = river.points[Mathf.Min(n - 1, i + 1)];
            Vector3 flat = next - prev; flat.y = 0f;
            Vector3 dir = flat.sqrMagnitude > 1e-8f ? flat.normalized : Vector3.forward;
            Vector3 across = Vector3.Cross(Vector3.up, dir).normalized;
            if (i > 0)
            {
                Vector3 pc = river.points[i - 1]; pc.y = river.surface[i - 1];
                arc += Vector3.Distance(pc, c);
            }
            // the bed's slope here: speed and foam
            float run = new Vector2(next.x - prev.x, next.z - prev.z).magnitude;
            float slope = run > 1e-4f ? Mathf.Max(0f, prev.y - next.y) / run : 0f;
            float speed = Mathf.Clamp(0.8f + 6f * slope, 0.5f, 7f);
            float foam = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((slope - 0.08f) / 0.37f));   // whitewater: ~full by 0.45 (24 deg)
            float fadeFall = 1f;
            if (h != null)
                foreach (var f in h.falls)
                    if (f.river == index && i >= f.from - 1 && i <= f.to + 2)
                    {
                        foam = 1f; speed = Mathf.Max(speed, 5f);
                        if (i > f.from && i < f.to) fadeFall = 0f;   // the fall's sheets draw it
                    }
            // fade in from a natural source and out into a lake or the region edge
            float fade = fadeFall;
            if (river.fromLake < 0) fade = Mathf.Min(fade, Mathf.Clamp01(arc / 6f));
            float rest = 0f;
            for (int k = i; k < n - 1 && rest < 6f; k++) rest += Vector3.Distance(river.points[k], river.points[k + 1]);
            if (river.toLake >= 0 || river.leavesRegion) fade = Mathf.Min(fade, Mathf.Clamp01(rest / 6f + 0.2f));
            float hw = 0.5f * river.width[i];
            Vector3 along3 = (new Vector3(next.x, river.surface[Mathf.Min(n - 1, i + 1)], next.z) - new Vector3(prev.x, river.surface[Mathf.Max(0, i - 1)], prev.z));
            Vector3 nrm = Vector3.Cross(along3, across).normalized;
            if (nrm.y < 0f) nrm = -nrm;
            if (nrm.sqrMagnitude < 0.5f) nrm = Vector3.up;
            Vector4 tan = new Vector4(along3.normalized.x, along3.normalized.y, along3.normalized.z, 1f);
            for (int side = 0; side < 2; side++)
            {
                int v = 2 * i + side;
                verts[v] = c + across * (side == 0 ? -hw : hw);
                norms[v] = nrm;
                tans[v] = tan;
                uvs[v] = new Vector2(side, arc);
                cols[v] = new Color(speed, foam, river.width[i], fade);
            }
            if (i < n - 1)
            {
                int t = 6 * i, v0 = 2 * i;
                tris[t] = v0; tris[t + 1] = v0 + 2; tris[t + 2] = v0 + 1;
                tris[t + 3] = v0 + 1; tris[t + 4] = v0 + 2; tris[t + 5] = v0 + 3;
            }
        }
        // speed and whitewater smoothed along the path (no segment-aligned brightness steps)
        for (int pass = 0; pass < 3; pass++)
            for (int i = 1; i < n - 1; i++)
                for (int side = 0; side < 2; side++)
                {
                    Color a = cols[2 * (i - 1) + side], b = cols[2 * i + side], c = cols[2 * (i + 1) + side];
                    b.r = 0.25f * a.r + 0.5f * b.r + 0.25f * c.r;
                    b.g = 0.25f * a.g + 0.5f * b.g + 0.25f * c.g;
                    cols[2 * i + side] = b;
                }
        var m = new Mesh { name = "River ribbon " + index };
        if (verts.Length > 65000) m.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
        m.vertices = verts; m.normals = norms; m.tangents = tans; m.uv = uvs; m.colors = cols; m.triangles = tris;
        m.RecalculateBounds();
        return m;
    }

    // How much mist a fall makes: sqrt(drop x width) (the falling water's energy goes as drop x flow, and the mist's
    // volume about its square root: a 3 m x 2 m cascade 0.19 - a wisp; 40 m x 4 m 1.0 - a billowing cloud), clamped
    // to 0.08..1.6.
    public static float MistScale(float drop, float width) => Mathf.Clamp(Mathf.Sqrt(Mathf.Max(0f, drop) * Mathf.Max(0.3f, width)) / 12.65f, 0.08f, 1.6f);

    // Spray and mist at a waterfall's foot: one particle system, scaled by MistScale, bounded.
    GameObject MakeMist(HydrologyAsset.FallData f, float width)
    {
        var go = new GameObject("Waterfall mist");
        go.transform.SetParent(transform, false);
        go.transform.position = f.foot + Vector3.up * 0.3f;
        var ps = go.AddComponent<ParticleSystem>();
        ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
        var main = ps.main;
        main.loop = true;
        float k = MistScale(f.drop, width);
        main.startLifetime = new ParticleSystem.MinMaxCurve(1.2f + 1.5f * k, 2.5f + 3f * k);
        main.startSpeed = new ParticleSystem.MinMaxCurve(0.3f + 0.4f * k, 1f + 2.5f * k);
        main.startSize = new ParticleSystem.MinMaxCurve(0.5f + 1.2f * k, 1.2f + 3.5f * k);
        main.startColor = Tint(new Color(0.9f, 0.95f, 1f, Mathf.Clamp(0.03f + 0.05f * k, 0.03f, 0.1f)));   // faint puffs: mist builds up from many
        main.gravityModifier = -0.02f;
        main.maxParticles = Mathf.Clamp(Mathf.RoundToInt(30f + 270f * k), 20, Mathf.Max(20, mistMaxParticles));
        main.simulationSpace = ParticleSystemSimulationSpace.World;
        var em = ps.emission;
        em.rateOverTime = Mathf.Clamp(mistRate * 60f * k, 3f, 160f);
        var shape = ps.shape;
        shape.shapeType = ParticleSystemShapeType.Hemisphere;
        shape.radius = Mathf.Max(0.5f, 0.5f * width + 1.5f * k);
        var col = ps.colorOverLifetime;
        col.enabled = true;
        var grad = new Gradient();
        grad.SetKeys(new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
                     new[] { new GradientAlphaKey(0f, 0f), new GradientAlphaKey(1f, 0.2f), new GradientAlphaKey(0f, 1f) });
        col.color = grad;
        var size = ps.sizeOverLifetime;
        size.enabled = true;
        size.size = new ParticleSystem.MinMaxCurve(1f, AnimationCurve.Linear(0f, 0.6f, 1f, 1.8f));
        var r = go.GetComponent<ParticleSystemRenderer>();
        r.sharedMaterial = MistMaterial();
        r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        ps.Play();
        return go;
    }

    Material MistMaterial()
    {
        if (_mistMat != null) return _mistMat;
        _mistMat = WaterParticles.LitSoftMaterial("Waterfall mist", cave, out _mistLit);
        return _mistMat;
    }

    // The upper mist: a thin, slow cloud drifting up the lower part of a fall and away (large, faint, long-lived).
    GameObject MakeHighMist(HydrologyAsset.FallData f, float width)
    {
        float k = MistScale(f.drop, width);
        if (k < 0.3f) return null;   // a cascade has no cloud
        MistMaterial();
        var go = new GameObject("Waterfall high mist");
        go.transform.SetParent(transform, false);
        go.transform.position = f.foot + Vector3.up * Mathf.Clamp(0.25f * f.drop, 1f, 12f);
        var ps = go.AddComponent<ParticleSystem>();
        ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
        var main = ps.main;
        main.loop = true;
        main.startLifetime = new ParticleSystem.MinMaxCurve(4f + 3f * k, 7f + 6f * k);
        main.startSpeed = new ParticleSystem.MinMaxCurve(0.2f, 0.4f + 0.6f * k);
        main.startSize = new ParticleSystem.MinMaxCurve(2f + 3f * k, 4f + 7f * k);
        main.startColor = Tint(new Color(0.9f, 0.95f, 1f, Mathf.Clamp(0.015f + 0.03f * k, 0.015f, 0.06f)));
        main.gravityModifier = -0.012f;   // the cloud rises
        main.maxParticles = Mathf.Clamp(Mathf.RoundToInt(20f + 90f * k), 20, 160);
        main.simulationSpace = ParticleSystemSimulationSpace.World;
        var em = ps.emission;
        em.rateOverTime = Mathf.Clamp(16f * k, 1f, 28f);
        var noise = ps.noise;   // and drifts
        noise.enabled = true;
        noise.strength = 0.25f + 0.35f * k;
        noise.frequency = 0.15f;
        noise.scrollSpeed = 0.1f;
        var shape = ps.shape;
        shape.shapeType = ParticleSystemShapeType.Box;
        shape.scale = new Vector3(Mathf.Max(1f, width * 1.5f), Mathf.Clamp(0.4f * f.drop, 1f, 20f), Mathf.Max(1f, width));
        var col = ps.colorOverLifetime;
        col.enabled = true;
        var grad = new Gradient();
        grad.SetKeys(new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
                     new[] { new GradientAlphaKey(0f, 0f), new GradientAlphaKey(1f, 0.3f), new GradientAlphaKey(0f, 1f) });
        col.color = grad;
        var r = go.GetComponent<ParticleSystemRenderer>();
        r.sharedMaterial = MistMaterial();
        r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        ps.Play();
        return go;
    }
}

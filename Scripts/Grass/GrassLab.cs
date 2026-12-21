using System.Collections.Generic;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.Rendering;

// Grass test bench (Assets/Scenes/GrassLab.unity). Builds a field of rolling
// ground tiles with the exact vertex layout a MarchingChunk mesh has, feeds
// them to a GrassSystem, walks or flies the camera, and prints what the GPU is doing.
// No terrain, no streaming: only the grass is being measured.
//
//   WASD move, Shift run, Space jump, F fly (E up / Q down), mouse look
//   (click to lock the cursor, Esc frees it), G gust particles, R re-scatter, F1 stats,
//   O occluder wall (placed in front of the camera), H Hi-Z occlusion culling on/off (for measuring it)
public class GrassLab : MonoBehaviour
{
    public GrassSettings settings;

    [Header("Ground")]
    [Tooltip("Tiles per side; each tile is one mesh and one grass slot, like a chunk.")]
    public int tilesPerSide = 9;
    public float tileSize = 16f;
    public int cellsPerTile = 16;
    public float hillHeight = 2.5f;
    public float hillScale = 45f;
    [Tooltip("Empty: GrassSettings.groundMaterial (GrassLabGround: soil near, the grass colour painted in far away), then plain URP Lit.")]
    public Material groundMaterial;
    public Color groundColor = new Color(0.14f, 0.19f, 0.09f);

    [Header("Grass")]
    public float density = 60f;
    public Color grassBase = new Color(0.13f, 0.30f, 0.06f);
    public Color grassTip = new Color(0.58f, 0.74f, 0.27f);

    [Header("Wind")]
    [Tooltip("Leaves, grass bits and streaks the gusts carry (G toggles). Empty: added on Start.")]
    public WindGustParticles gustParticles;

    [Header("Camera")]
    public bool showStats = true;

    [Header("Occlusion test (O)")]
    [Tooltip("The occluder wall O drops in front of the camera: width, height, thickness (m).")]
    public Vector3 occluderSize = new Vector3(40f, 7f, 1.5f);
    [Tooltip("How far in front of the camera the wall stands (m).")]
    public float occluderDistance = 10f;

    // Same layout as ChunkMeshJob.PackedVertex / MarchingChunk.kVertexLayout.
    [StructLayout(LayoutKind.Sequential)]
    struct Vert { public Vector3 pos; public Vector3 normal; public Vector4 color; }

    static readonly VertexAttributeDescriptor[] kLayout =
    {
        new(VertexAttribute.Position, VertexAttributeFormat.Float32, 3),
        new(VertexAttribute.Normal,   VertexAttributeFormat.Float32, 3),
        new(VertexAttribute.Color,    VertexAttributeFormat.Float32, 4),
    };

    static readonly string[] kSharedFloats = { "_TipYellow", "_ColorTile" };

    readonly List<Mesh> _meshes = new();
    readonly List<Transform> _tiles = new();
    readonly List<GrassSystem.Slot> _slots = new();
    GrassSystem _sys;
    Material _runtimeGround;
    Camera _cam;
    GrassLabController _ctl;
    GameObject _occluder;
    Material _occluderMat;
    // Median of the last 120 frames: immune to the one huge frame an Editor
    // stall or a domain reload leaves behind, unlike a running average.
    readonly float[] _frameMs = new float[120];
    int _frameCursor;
    bool _needScatter = true;
    int _settingsVersion = int.MinValue;   // GrassSettings.version last scattered with

    public float MedianMs
    {
        get
        {
            var tmp = (float[])_frameMs.Clone();
            System.Array.Sort(tmp);
            return tmp[tmp.Length / 2];
        }
    }

    void Start()
    {
        _cam = Camera.main;
        BuildGround();
        if (_cam != null)
        {
            var ctl = _cam.GetComponent<GrassLabController>();
            if (ctl == null) ctl = _cam.gameObject.AddComponent<GrassLabController>();
            ctl.Init(GroundHeight, FieldHalfExtent);
            _ctl = ctl;
        }
        if (gustParticles == null) gustParticles = GetComponent<WindGustParticles>();
        if (gustParticles == null) gustParticles = gameObject.AddComponent<WindGustParticles>();
        if (settings != null) EnsureWind();
    }

    void OnDisable()
    {
        _sys?.Dispose(); _sys = null;
        _slots.Clear();
        foreach (var m in _meshes) if (m != null) Destroy(m);
        _meshes.Clear();
        foreach (var t in _tiles) if (t != null) Destroy(t.gameObject);
        _tiles.Clear();
        if (_runtimeGround != null) Destroy(_runtimeGround);
        if (_occluder != null) Destroy(_occluder);
        if (_occluderMat != null) Destroy(_occluderMat);
    }

    // O: a wall across the view, sunk into the ground, so the grass behind it is hidden and the Hi-Z cull can be
    // measured (H turns the culling off for the A/B). Pressing O again removes it.
    void ToggleOccluder()
    {
        if (_occluder != null) { Destroy(_occluder); _occluder = null; return; }
        if (_cam == null) return;
        Vector3 fwd = _cam.transform.forward;
        fwd.y = 0f;
        fwd = fwd.sqrMagnitude > 1e-6f ? fwd.normalized : Vector3.forward;
        Vector3 p = _cam.transform.position + fwd * occluderDistance;
        float ground = GroundHeight(p.x, p.z);
        float sink = hillHeight;   // the ground under a 40 m wall varies; sink it so no gap shows underneath
        _occluder = GameObject.CreatePrimitive(PrimitiveType.Cube);
        _occluder.name = "GrassLabOccluder";
        var col = _occluder.GetComponent<Collider>();
        if (col != null) Destroy(col);
        _occluder.transform.SetPositionAndRotation(new Vector3(p.x, ground + 0.5f * (occluderSize.y - sink), p.z), Quaternion.LookRotation(fwd, Vector3.up));
        _occluder.transform.localScale = new Vector3(occluderSize.x, occluderSize.y + sink, occluderSize.z);
        if (_occluderMat == null)
        {
            var sh = Shader.Find("Universal Render Pipeline/Lit");
            if (sh != null) { _occluderMat = new Material(sh) { color = new Color(0.45f, 0.43f, 0.40f) }; _occluderMat.SetFloat("_Smoothness", 0.1f); }
        }
        if (_occluderMat != null) _occluder.GetComponent<MeshRenderer>().sharedMaterial = _occluderMat;
    }

    public float FieldHalfExtent => tilesPerSide * tileSize * 0.5f;

    public float GroundHeight(float x, float z)
    {
        float s = 1f / Mathf.Max(1f, hillScale);
        float h = Mathf.PerlinNoise(x * s + 11.3f, z * s + 7.1f) * 2f - 1f;
        h += (Mathf.PerlinNoise(x * s * 2.7f + 3.3f, z * s * 2.7f + 1.9f) * 2f - 1f) * 0.35f;
        return h * hillHeight;
    }

    void BuildGround()
    {
        Material mat = groundMaterial;
        if (mat == null && settings != null && settings.groundMaterial != null)
        {
            // A per-run copy: the soil colour comes from this lab, the colour map, tile and tip yellow from the Grass material
            // so the painted ground and the blades' far colour read the same inputs.
            _runtimeGround = new Material(settings.groundMaterial);
            _runtimeGround.SetColor("_SoilColor", groundColor);
            var gm = settings.material;
            if (gm != null)
            {
                foreach (var f in kSharedFloats) if (gm.HasProperty(f) && _runtimeGround.HasProperty(f)) _runtimeGround.SetFloat(f, gm.GetFloat(f));
                if (gm.HasProperty("_GrassColorTex")) _runtimeGround.SetTexture("_GrassColorTex", gm.GetTexture("_GrassColorTex"));
            }
            mat = _runtimeGround;
        }
        if (mat == null)
        {
            var sh = Shader.Find("Universal Render Pipeline/Lit");
            if (sh == null) sh = Shader.Find("Standard");
            _runtimeGround = new Material(sh) { color = groundColor };
            _runtimeGround.SetFloat("_Smoothness", 0.05f);
            mat = _runtimeGround;
        }

        int n = Mathf.Max(1, cellsPerTile);
        float half = tilesPerSide * tileSize * 0.5f;
        var verts = new Vert[(n + 1) * (n + 1)];
        var idx = new uint[n * n * 6];
        float eps = 0.25f;

        for (int tz = 0; tz < tilesPerSide; tz++)
            for (int tx = 0; tx < tilesPerSide; tx++)
            {
                var origin = new Vector3(tx * tileSize - half, 0f, tz * tileSize - half);
                float minY = float.MaxValue, maxY = float.MinValue;
                for (int z = 0; z <= n; z++)
                    for (int x = 0; x <= n; x++)
                    {
                        float lx = x * tileSize / n, lz = z * tileSize / n;
                        float wx = origin.x + lx, wz = origin.z + lz;
                        float y = GroundHeight(wx, wz);
                        // Analytic-ish normal from central differences.
                        float dx = GroundHeight(wx + eps, wz) - GroundHeight(wx - eps, wz);
                        float dz = GroundHeight(wx, wz + eps) - GroundHeight(wx, wz - eps);
                        var nrm = new Vector3(-dx, 2f * eps, -dz).normalized;
                        verts[z * (n + 1) + x] = new Vert
                        {
                            pos = new Vector3(lx, y, lz),
                            normal = nrm,
                            color = new Vector4(0f, 0f, 0f, 1f), // channel 0, no AO
                        };
                        minY = Mathf.Min(minY, y); maxY = Mathf.Max(maxY, y);
                    }
                int k = 0;
                for (int z = 0; z < n; z++)
                    for (int x = 0; x < n; x++)
                    {
                        uint a = (uint)(z * (n + 1) + x), b = a + 1, c = a + (uint)(n + 1), d = c + 1;
                        idx[k++] = a; idx[k++] = c; idx[k++] = b;
                        idx[k++] = b; idx[k++] = c; idx[k++] = d;
                    }

                var mesh = new Mesh { name = "GrassLabTile", indexFormat = IndexFormat.UInt32 };
                mesh.vertexBufferTarget |= GraphicsBuffer.Target.Raw;
                mesh.indexBufferTarget |= GraphicsBuffer.Target.Raw;
                mesh.SetVertexBufferParams(verts.Length, kLayout);
                mesh.SetVertexBufferData(verts, 0, 0, verts.Length);
                mesh.SetIndexBufferParams(idx.Length, IndexFormat.UInt32);
                mesh.SetIndexBufferData(idx, 0, 0, idx.Length);
                mesh.subMeshCount = 1;
                var bounds = new Bounds(new Vector3(tileSize * 0.5f, (minY + maxY) * 0.5f, tileSize * 0.5f),
                                        new Vector3(tileSize, maxY - minY + 0.01f, tileSize));
                mesh.SetSubMesh(0, new SubMeshDescriptor(0, idx.Length) { bounds = bounds, vertexCount = verts.Length });
                mesh.bounds = bounds;
                _meshes.Add(mesh);

                var go = new GameObject($"Tile_{tx}_{tz}");
                go.transform.SetParent(transform, false);
                go.transform.position = origin;
                go.AddComponent<MeshFilter>().sharedMesh = mesh;
                var mr = go.AddComponent<MeshRenderer>();
                mr.sharedMaterial = mat;
                _tiles.Add(go.transform);
            }
        _needScatter = true;
    }

    void Update()
    {
        if (settings == null || settings.compute == null || settings.material == null || _cam == null) return;
        if (_sys != null && !_sys.MatchesBudget(settings)) { _sys.Dispose(); _sys = null; _slots.Clear(); _needScatter = true; }
        _sys ??= new GrassSystem(settings);

        if (Input.GetKeyDown(KeyCode.R)) _needScatter = true;
        // The scatter bakes height/width/facing/tilt into the blades: an inspector edit of the settings rescatters.
        if (settings.version != _settingsVersion) { _settingsVersion = settings.version; _needScatter = true; }
        if (Input.GetKeyDown(KeyCode.F1)) showStats = !showStats;
        if (Input.GetKeyDown(KeyCode.G) && gustParticles != null) gustParticles.enabled = !gustParticles.enabled;
        if (Input.GetKeyDown(KeyCode.O)) ToggleOccluder();
        if (Input.GetKeyDown(KeyCode.H)) _sys.occlusionEnabled = !_sys.occlusionEnabled;

        var biome = GrassSystem.BiomeParams.Uniform(density, grassBase, grassTip);
        if (_needScatter)
        {
            _needScatter = false;
            while (_slots.Count < _meshes.Count)
            {
                var s = _sys.Acquire();
                if (s == null) break;
                _slots.Add(s);
            }
            for (int i = 0; i < _slots.Count; i++)
            {
                var slot = _slots[i];
                var t = _tiles[i];
                var b = _meshes[i].bounds;
                b.center += t.position;
                slot.bounds = b;
                slot.visible = true;
                _sys.Scatter(slot, _meshes[i], t.localToWorldMatrix, 0, biome, Vector4.zero);
                slot.version = 1;
            }
        }

        EnsureWind();
        PublishFarColor();
        Vector3 eye = _cam.transform.position;
        _sys.Render(_cam, eye, Vector4.zero, biome, _slots);

        _frameMs[_frameCursor++ % _frameMs.Length] = Time.unscaledDeltaTime * 1000f;
    }

    // What GrassLabGround.shader paints into the far ground: the biome's sRGB base/tip (the same ones the blades carry),
    // the thinning range and the scatter's grass map (for the dryness). Vectors, not colours: the shader decodes sRGB itself.
    void PublishFarColor()
    {
        Shader.SetGlobalVector("_GrassFarBase", new Vector4(grassBase.r, grassBase.g, grassBase.b, 1f));
        Shader.SetGlobalVector("_GrassFarTip", new Vector4(grassTip.r, grassTip.g, grassTip.b, 1f));
        Shader.SetGlobalVector("_GrassFarRange", new Vector4(settings.thinStart, settings.fadeEnd, 0f, 0f));
        Shader.SetGlobalTexture("_GrassFarMap", settings.grassMap != null ? settings.grassMap : GrassSystem.NeutralGrassMap);
        Shader.SetGlobalVector("_GrassFarMapParams", new Vector4(1f / Mathf.Max(0.01f, settings.grassMapTile), 0f, 0f, 0f));
    }

    // The scene's wind (WindSettings via GrassSettings.wind): centred on the camera, trampling at the feet.
    void EnsureWind()
    {
        var wf = WindField.Ensure(settings.wind);
        if (wf.target == null && _cam != null) wf.target = _cam.transform;
        float eye = _ctl != null ? _ctl.settings.eyeHeight : 1.6f;
        wf.eyeHeight = eye;
        // No trample from the air: it fades out over the first 0.75 m above standing height (jumping, flying).
        float trample = settings.trampleRadius;
        if (_cam != null)
        {
            Vector3 p = _cam.transform.position;
            float above = p.y - eye - GroundHeight(p.x, p.z);
            trample *= Mathf.Clamp01(1f - above / 0.75f);
        }
        wf.trampleRadius = trample;

        if (gustParticles != null)
        {
            if (gustParticles.settings == null) gustParticles.settings = settings.wind;
            if (gustParticles.target == null && _cam != null) gustParticles.target = _cam.transform;
            gustParticles.eyeHeight = eye;
            gustParticles.groundHeight ??= GroundHeight;
            gustParticles.grassBase = grassBase;
            gustParticles.grassTip = grassTip;
        }
    }

    void OnGUI()
    {
        if (!showStats || _sys == null) return;
        int vis = 0;
        for (int l = 0; l < GrassSystem.LodCount; l++) vis += _sys.VisibleCounts[l];
        float ms = MedianMs;
        string s =
            $"GrassLab  {ms:F2} ms/frame median ({(1000f / Mathf.Max(0.01f, ms)):F0} fps)\n" +
            $"tiles {_slots.Count}  dispatched slots {_sys.DispatchedSlots}  cull threads {_sys.CulledThreads / 1000}k\n" +
            $"visible blades {vis:N0}   (7-seg {_sys.VisibleCounts[0]:N0} / 3-seg {_sys.VisibleCounts[1]:N0}, short blades count twice)\n" +
            $"pool {_sys.PoolBytes / (1024 * 1024)} MB, {settings.slotCapacity:N0} blades/slot, density {density}/m^2\n" +
            $"gust particles {(gustParticles != null && gustParticles.enabled ? "on" : "off")}\n" +
            $"occlusion {(!settings.occlusionCulling ? "off (settings)" : !_sys.occlusionEnabled ? "off (H)" : _sys.HiZActive ? "on" : "on, no Hi-Z yet (GrassHiZFeature on the renderer?)")}" +
            $"   culled by occlusion {_sys.OccludedCount:N0}   occluder wall {(_occluder != null ? "up" : "none")} (O)\n" +
            "WASD move, Shift run, Space jump, F fly (E up / Q down), mouse look, Esc free cursor, G gust particles, O occluder, H occlusion, R rescatter, F1 stats";
        GUI.Box(new Rect(8, 8, 860, 128), "");
        GUI.Label(new Rect(16, 12, 850, 122), s);
    }
}

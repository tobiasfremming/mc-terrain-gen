using UnityEngine;
using UnityEngine.Rendering;

// GemsWater, the upper of two waters over each other (GemsStorey): its own small maps and its own piece of surface, drawn with the same shader.
public sealed partial class GemsWater
{
    GemsStorey _storey; int _storeyIs; Material _overMat, _overFallMat; Texture2D _overG, _overL, _overF, _overOwn; Vector2[] _overGround, _overLevel; ushort[] _overRun; volatile bool _overFresh; Mesh _overMesh; MeshRenderer _overAt; GemsFalls _overEdge; Material[] _mats = System.Array.Empty<Material>();

    // On the water's own thread.
    void StepStorey(float dt) { if (_storey == null) return; _storey.Step(dt); if (_storey.Moving) foreach (int k in _storey.SeamBlocks) _show[k] = 20; }
    void ShowStorey()
    {
        if (_storey == null || !_storey.Any || _overFresh) return;
        _storey.Draw(_overGround, _overLevel, _overRun, _hurry > 0f ? 0.35f : 0.25f); _overFresh = true;
    }
    void LookStorey() { if (_storey != null && _storey.Any) _storey.Look(_overEdge); }

    void OpenStorey()
    {
        const int n = GemsStorey.N; CloseStorey(); _overGround = new Vector2[n * n]; _overLevel = new Vector2[n * n]; _overRun = new ushort[n * n * 4]; System.Array.Fill(_overGround, new Vector2(1e3f, 1e3f)); System.Array.Fill(_overLevel, new Vector2(-1e3f, 0f));
        _overG = Texture(n, TextureFormat.RGFloat, _overGround, false); _overL = Texture(n, TextureFormat.RGFloat, _overLevel, false); _overF = Texture(n, TextureFormat.RGBAHalf, _overRun, false); _overOwn = Texture(n, TextureFormat.RG16, new byte[n * n * 2], false);
        _overMat = Made(surface); _overMat.SetFloat(Id("_GemsOver"), 1f); _overMat.renderQueue = (int)RenderQueue.Transparent - 9; _overFallMat = Made(surface); _overFallMat.renderQueue = _fallMat.renderQueue; _overFallMat.SetFloat(Id("_GemsCull"), 0f); _overFallMat.SetShaderPassEnabled("SRPDefaultUnlit", false); _overFallMat.SetShaderPassEnabled(kUnderPass, false); _overMat.SetShaderPassEnabled(kUnderPass, _close);
        var go = new GameObject("Water over water") { layer = WaterLayer, hideFlags = HideFlags.DontSave }; go.transform.SetParent(transform, false); _overMesh = new Mesh { name = "Water over water", indexFormat = IndexFormat.UInt32, hideFlags = HideFlags.HideAndDontSave };
        go.AddComponent<MeshFilter>().sharedMesh = _overMesh; _overAt = go.AddComponent<MeshRenderer>(); _overAt.sharedMaterial = _overMat; _overAt.shadowCastingMode = ShadowCastingMode.Off; _overAt.lightProbeUsage = LightProbeUsage.Off;
        _overEdge = new GemsFalls(_storey.flow, new Vector2(_groundRect.x + _storey.x0 * _cell, _groundRect.y + _storey.z0 * _cell)); _mats = new[] { _mat, _patchMat, _nearMat, _overMat }; _storeyIs = -1; FillStorey(_overMat); FillStorey(_overFallMat);
    }
    void CloseStorey()
    {
        for (int i = _falls.Count - 1; i >= 0; i--) if (_falls[i].over) { Kill(_falls[i].gameObject); _falls.RemoveAt(i); }
        TellBelow(false); if (_overAt != null) Kill(_overAt.gameObject); Kill(_overMesh); Kill(_overMat); Kill(_overFallMat); Kill(_overG); Kill(_overL); Kill(_overF); Kill(_overOwn); _overAt = null; _overMesh = null; _overMat = _overFallMat = null; _overG = _overL = _overF = _overOwn = null; _overEdge = null; _overFresh = false; _mats = new[] { _mat, _patchMat, _nearMat };
    }

    // The big map's surface has to know where the upper water is (Cut in GemsWater.shader).
    void TellBelow(bool there)
    {
        foreach (var m in new[] { _mat, _patchMat, _nearMat }) if (m != null) Above(m, there);
    }
    static readonly int kAbove = Id("_GemsAbove"), kAboveL = Id("_GemsAboveLevels"), kAboveG = Id("_GemsAboveGround"), kAboveOwn = Id("_GemsAboveOwn"), kAboveF = Id("_GemsAboveFlow");
    void Above(Material m, bool there)   // the ground too: the upper water makes it wet and throws its light on it (GemsUnderAbove in GemsStill.hlsl)
    {
        m.SetVector(kAbove, there ? new Vector4(_groundRect.x + _storey.x0 * _cell, _groundRect.y + _storey.z0 * _cell, 1f / (GemsStorey.N * _cell), 1f) : Vector4.zero);
        m.SetTexture(kAboveL, there ? _overL : null); m.SetTexture(kAboveG, there ? _overG : null); m.SetTexture(kAboveOwn, there ? _overOwn : null); m.SetTexture(kAboveF, there ? _overF : null);
    }

    // Every frame, while the thread rests.
    void UploadStorey()
    {
        if (_storey == null || !_overFresh) return; _overFresh = false;
        _overG.SetPixelData(_overGround, 0); _overG.Apply(false); _overL.SetPixelData(_overLevel, 0); _overL.Apply(false); _overF.SetPixelData(_overRun, 0); _overF.Apply(false);
        if (_storeyIs == _storey.Version) return; _storeyIs = _storey.Version; TellBelow(_storey.Any);
        const int n = GemsStorey.N; var v = new System.Collections.Generic.List<Vector3>(); var uv = new System.Collections.Generic.List<Vector2>(); var t = new System.Collections.Generic.List<int>(); var at = new System.Collections.Generic.Dictionary<int, int>(); var own = _storey.own;
        var is_ = new byte[n * n * 2]; _storey.Shares(is_); _overOwn.SetPixelData(is_, 0); _overOwn.Apply(false);   // between the cells above 0 just where the mesh below has a square
        int Vertex(int w) { if (at.TryGetValue(w, out int k)) return k; at.Add(w, k = v.Count); var m = Middle(_storey.x0 + w % n, _storey.z0 + w / n); v.Add(new Vector3(m.x, _overGround[w].x < 900f ? _overGround[w].x : _overLevel[w].x, m.y)); uv.Add(new Vector2(_cell, 0f)); return k; }
        for (int z = Mathf.Max(_storey.own0z - 1, 0); z <= _storey.own1z; z++)
            for (int x = Mathf.Max(_storey.own0x - 1, 0); x <= _storey.own1x; x++)
            {
                int w = z * n + x; if (!own[w] && !own[w + 1] && !own[w + n] && !own[w + n + 1]) continue; int a = Vertex(w), b = Vertex(w + 1), c = Vertex(w + n), d = Vertex(w + n + 1);
                t.Add(a); t.Add(c); t.Add(b); t.Add(b); t.Add(c); t.Add(d);
            }
        _overMesh.Clear(); _overMesh.SetVertices(v); _overMesh.SetUVs(0, uv); _overMesh.SetTriangles(t, 0); var box = _overMesh.bounds; box.Expand(new Vector3(2f, 8f, 2f)); _overMesh.bounds = box; _overAt.enabled = _storey.Any;
    }

    // After whatever sets the big map's textures on a material: these take their place.
    void FillStorey(Material m)
    {
        if (m == null || _storey == null) return; float side = GemsStorey.N * _cell; m.SetFloat(kStill, 1f); m.SetTexture(kGround, _overG); m.SetTexture(kLevels, _overL); m.SetTexture(kFlow, _overF); m.SetTexture(kFoam, Texture2D.blackTexture); m.SetTexture(Id("_GemsAboveOwn"), _overOwn);
        m.SetVector(kRect, new Vector4(_groundRect.x + _storey.x0 * _cell, _groundRect.y + _storey.z0 * _cell, 1f / side, 0f)); m.SetVector(kNear, new Vector4(1e6f, 1e6f, 0f, 0f));   // the fine square round the camera has only the big map's water
    }

    // The upper water at a place, if it is the one that `at` is in or over.
    bool OverAt(Vector3 at, out float level, out Vector2 flow)
    {
        level = 0f; flow = Vector2.zero; if (_storey == null || !_storey.Any) return false;
        CellOf(new Vector2(at.x, at.z), out float x, out float z); int i = Mathf.RoundToInt(x), j = Mathf.RoundToInt(z); if (i < 0 || j < 0 || i >= _n || j >= _n) return false;
        int w = _storey.Cell(j * _n + i); if (w < 0 || at.y < _overGround[w].x - 0.6f || _overLevel[w].x <= _overGround[w].x) return false;
        const int n = GemsStorey.N; x -= _storey.x0; z -= _storey.z0; int a = Mathf.Clamp((int)x, 0, n - 2), b = Mathf.Clamp((int)z, 0, n - 2), q = b * n + a; x = Mathf.Clamp01(x - a); z = Mathf.Clamp01(z - b);
        level = Mathf.Lerp(Mathf.Lerp(_overLevel[q].x, _overLevel[q + 1].x, x), Mathf.Lerp(_overLevel[q + n].x, _overLevel[q + n + 1].x, x), z); flow = new Vector2(Mathf.HalfToFloat(_overRun[w * 4]), Mathf.HalfToFloat(_overRun[w * 4 + 1])); return true;
    }
}

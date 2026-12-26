using System;
using System.Collections.Generic;
using UnityEngine;

// Everything to make a campfire by hand, put into a lab at Play: stones, sticks, dry grass, a big rock, a hollow between boulders, a flint in the bag. ITEMS.md.
// FlameLab adds it and sets `ground`; alone (Marching Cubes / Labs / Build CampLab) it makes its own land and uses the stand-in fire with sliders for wind and rain.
[DefaultExecutionOrder(-140)]
public sealed class CampLab : MonoBehaviour, IWindShapes
{
    [NonSerialized] public Func<float, float, float> ground; [NonSerialized] public ICampFire fire;
    public Material material; public uint seed = 7;
    [Tooltip("Where the camp things are; the player starts about here.")] public Vector3 middle;
    [Range(0, 80)] public int stones = 34; [Range(0, 20)] public int logs = 5; [Range(0, 40)] public int sticks = 14; [Range(0, 20)] public int twigs = 6, grass = 8;
    [Range(0.08f, 0.9f)] public float water = 0.14f;
    public bool ownLand;

    PracticeFire _stand; ItemWorld _world; float _wind = 3f, _from; readonly List<(Vector3 at, float r)> _boulders = new List<(Vector3, float)>(); readonly List<Mesh> _meshes = new List<Mesh>(); Rect _panel = new Rect(10f, 10f, 330f, 108f);
    public Hands Hands { get; private set; }

    static float OwnLand(float x, float z) => 0.7f * Mathf.Sin(x * 0.11f) * Mathf.Cos(z * 0.09f) + 0.12f * Mathf.Sin(x * 0.6f + 1f) * Mathf.Sin(z * 0.5f);

    void Start()
    {
        var cam = Camera.main; if (cam == null) { Debug.LogWarning("CampLab: no main camera."); enabled = false; return; }
        ground ??= ownLand ? OwnLand : (x, z) => middle.y; _world = ItemWorld.Ensure(material); if (fire == null) fire = _world.fire ?? (_stand = new PracticeFire { wet = 0f }); _world.fire = fire;
        if (ownLand && cam.TryGetComponent(out GrassLabController c)) { Vector3 e = middle + new Vector3(0f, 0f, -4f); c.Init(ground, 60f); c.Teleport(new Vector3(e.x, ground(e.x, e.z) + 1.6f, e.z), 0f, 12f, false); }
        Land(!ownLand); Boulders(); WindShapes.Add(this);
        LooseItems.Stones(_world, ground, middle, 1.8f, 7f, stones, seed); LooseItems.Wood(_world, ground, middle, 2.2f, 7f, logs, sticks, twigs, grass, water, seed + 50u);
        Hands = Hands.Ensure(cam); Hands.bag.Take(Item.Flintstone(seed)); StoneCamp.Strew(_world, ground, middle, seed); StoneWork.Ensure(Hands); GrassLabController.PanelAt += OnPanel;
    }
    void OnDestroy() { WindShapes.Remove(this); GrassLabController.PanelAt -= OnPanel; foreach (var m in _meshes) Destroy(m); }

    // Things need something to lie on: labs draw their ground without a collider.
    void Land(bool onlyIfMissing)
    {
        Vector3 top = new Vector3(middle.x, ground(middle.x, middle.z) + 1f, middle.z); if (onlyIfMissing && Physics.Raycast(top, Vector3.down, 1.5f, ~0, QueryTriggerInteraction.Ignore)) return;
        const int n = 97; const float half = 24f; var v = new Vector3[n * n]; var c = new Color32[n * n]; var t = new int[(n - 1) * (n - 1) * 6]; int k = 0;
        for (int z = 0; z < n; z++) for (int x = 0; x < n; x++) { float px = middle.x + (x / (n - 1f) * 2f - 1f) * half, pz = middle.z + (z / (n - 1f) * 2f - 1f) * half; v[z * n + x] = new Vector3(px, ground(px, pz), pz); float h = 0.8f + 0.3f * ItemMath.Hash01((uint)(z * n + x), 3u); c[z * n + x] = new Color(0.051f * h, 0.060f * h, 0.018f * h); }
        for (int z = 0; z < n - 1; z++) for (int x = 0; x < n - 1; x++) { int i = z * n + x; t[k++] = i; t[k++] = i + n; t[k++] = i + 1; t[k++] = i + 1; t[k++] = i + n; t[k++] = i + n + 1; }
        var m = new Mesh { name = "Camp land", vertices = v, triangles = t, colors32 = c }; m.RecalculateNormals(); _meshes.Add(m); var go = new GameObject("Camp ground"); go.transform.SetParent(transform, false); go.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity); go.AddComponent<MeshCollider>().sharedMesh = m;
        if (ownLand) { go.AddComponent<MeshFilter>().sharedMesh = m; go.AddComponent<MeshRenderer>().sharedMaterial = _world.Material; }
    }

    // One big rock, and a hollow: a horseshoe of boulders, open towards the middle.
    void Boulders()
    {
        Boulder(middle + new Vector3(7f, 0f, 3f), new Vector3(1.7f, 1.35f, 1.3f), 20f, 1u); Vector3 h = middle + new Vector3(-7f, 0f, 4f);
        for (uint i = 0; i < 6; i++) { float a = (-130f + 52f * i + Mathf.Atan2(h.x - middle.x, h.z - middle.z) * Mathf.Rad2Deg) * Mathf.Deg2Rad, s = 0.75f + 0.3f * ItemMath.Hash01(seed, i); Boulder(h + new Vector3(Mathf.Sin(a), 0f, Mathf.Cos(a)) * 1.9f, new Vector3(0.95f, 0.8f, 0.8f) * s, a * Mathf.Rad2Deg, 10u + i); }
    }
    void Boulder(Vector3 at, Vector3 half, float yaw, uint s)
    {
        at.y = ground(at.x, at.z) + 0.72f * half.y; Quaternion q = ItemMath.Turn(Vector3.up, yaw); var m = ItemMeshes.Rock(half, seed * 13u + s, false, 0); _meshes.Add(m); var go = new GameObject("Boulder"); go.transform.SetParent(transform, false); go.transform.SetPositionAndRotation(at, q);
        go.AddComponent<MeshFilter>().sharedMesh = m; go.AddComponent<MeshRenderer>().sharedMaterial = _world.Material; go.AddComponent<MeshCollider>().sharedMesh = m; _boulders.Add((at, 0.5f * (half.x + half.z))); _world.AddBig(at, half, q);
        if (_stand != null) _stand.PutStone(-(int)s, at, half, q);
    }
    void IWindShapes.AddWindShapes(List<WindShape> to, Vector2 centre, float half, WindFluidSettings s) { foreach (var b in _boulders) if (Mathf.Abs(b.at.x - centre.x) < half + b.r && Mathf.Abs(b.at.z - centre.y) < half + b.r) to.Add(WindShape.Solid(new Vector2(b.at.x, b.at.z), 0.9f * b.r)); }

    // ---- only with the stand-in fire ----------------------------------------------------------------------------------------
    bool OnPanel(Vector2 p) => _stand != null && _panel.Contains(p);
    void Update() { if (_stand != null) _stand.wind = ItemMath.Ahead(_from) * _wind; }
    void OnGUI()
    {
        if (_stand == null) return; GUI.Box(_panel, GUIContent.none); float x = _panel.x + 8f, y = _panel.y + 6f; GUI.Label(new Rect(x, y, 310f, 22f), "Stand-in fire (no flames are drawn). Esc frees the mouse.");
        _wind = Row(x, y + 24f, "wind m/s", _wind, 0f, 20f); _from = Row(x, y + 48f, "blows to deg", _from, 0f, 360f); _stand.rain = Row(x, y + 72f, "rain", _stand.rain, 0f, 1f);
    }
    static float Row(float x, float y, string name, float v, float lo, float hi) { GUI.Label(new Rect(x, y, 90f, 22f), name); v = GUI.HorizontalSlider(new Rect(x + 92f, y + 6f, 160f, 18f), v, lo, hi); GUI.Label(new Rect(x + 260f, y, 50f, 22f), v.ToString("0.#")); return v; }
}

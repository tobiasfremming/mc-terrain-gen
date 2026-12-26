using System.Collections.Generic;
using UnityEngine;

// Metal to hit, in a corner of SmashLab: an iron bar on two stones, a post, a pipe and a fence in the ground, a sheet leaned on a frame, a barrel, pans, and a cast iron pot that cracks instead.
// Hold J: the place one looks at gets as hot as in a big fire; iron glows and sags after a while. Comes by itself when a scene with a SmashLab is played; Backspace puts it back with the rest. Tools, thrown stones, charges and H work on it as on everything else.
[DefaultExecutionOrder(70)]
public sealed class MetalCorner : MonoBehaviour
{
    public static bool byItself = true; public Vector3 place = new Vector3(9f, 0f, -5f); public KeyCode back = KeyCode.Backspace, hammer = KeyCode.H, forge = KeyCode.J;
    SmashLab _lab; readonly List<GameObject> _mine = new List<GameObject>(); readonly List<BreakThing> _stones = new List<BreakThing>(); BreakMaterial _stone, _cast; float _bar = -1f; bool _again; Vector3 _hot; float _hotUntil;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void Begin() { var lab = FindFirstObjectByType<SmashLab>(); if (byItself && lab != null && FindFirstObjectByType<MetalCorner>() == null) new GameObject("Metal corner").AddComponent<MetalCorner>()._lab = lab; }
    void Start() { _stone = BreakMaterial.Make("Granite"); _cast = BreakMaterial.Make("Iron"); _cast.name = "Cast iron"; ref var s = ref _cast.stuff; s.pull = 180f; s.press = 700f; s.shear = 150f; s.tough = 3000f; s.stiff = 110f; s.density = 7200f; s.cell = 0.1f; s.lasts = 1.5f; s.bends = 0f; _cast.tint = new Color(0.13f, 0.13f, 0.14f); Build(); }
    void OnEnable() => FireHeat.Others.Add(Hot);
    void OnDisable() => FireHeat.Others.Remove(Hot);
    // As in the middle of a big fire, a hand and a half round the place one looks at.
    float Hot(Vector3 p) => Time.time > _hotUntil ? 0f : 60e3f * Mathf.Clamp01(1.6f - (p - _hot).magnitude / 0.25f);
    void OnDestroy() { Clear(); if (_stone != null) Destroy(_stone); if (_cast != null) Destroy(_cast); }

    Vector3 P(float x, float y, float z) => place + new Vector3(x, y, z);
    void Keep(MetalThing t) => _mine.Add(t.gameObject);
    BreakThing Block(string name, BreakPartDef d, Vector3 at, bool stands) { var t = BreakWorld.Ensure().Make(name, () => new List<BreakPartDef> { d }, at, Quaternion.identity, stands ? (x, z) => 0f : (System.Func<float, float, float>)null); _mine.Add(t.gameObject); return t; }
    void Build()
    {
        Quaternion up = ItemMath.Turn(Vector3.forward, 90f), flat = Quaternion.identity; MetalStuff iron = MetalStuff.WroughtIron, steel = MetalStuff.Steel;
        _stones.Clear(); for (int i = -1; i <= 1; i += 2) _stones.Add(Block("block", new BreakPartDef { name = "block", material = _stone, at = new Vector3(0f, 0.2f, 0f), size = new Vector3(0.24f, 0.4f, 0.36f), seed = (uint)(5 + i) }, P(0.55f * i, 0f, 0f), true)); _bar = 0f;      // the bar comes when they are there
        Keep(MetalThing.Bar("post", iron, 1.6f, 0.036f, 0.036f, false, 0f, P(1.8f, 0.5f, 0.3f), up, transform, x => x < 0.19f)); Keep(MetalThing.Bar("pipe", steel, 1.7f, 0.048f, 0.048f, true, 0.003f, P(2.5f, 0.55f, 0.3f), up, transform, x => x < 0.18f));
        // a fence: two rails between two thick posts, thin rods held by the rails
        const float w = 1.8f; for (int i = 0; i < 2; i++) { Keep(MetalThing.Bar("fence post", iron, 1.6f, 0.05f, 0.05f, false, 0f, P(3.6f + i * w, 0.5f, 0.3f), up, transform, x => x < 0.19f)); Keep(MetalThing.Bar("rail", iron, w - 0.05f, 0.03f, 0.012f, false, 0f, P(3.6f + 0.5f * w, 0.25f + 0.85f * i, 0.3f), flat, transform, x => x < 0.02f || x > 0.98f)); }
        for (int i = 1; i < 12; i++) Keep(MetalThing.Bar("rod", iron, 1.2f, 0.014f, 0.014f, true, 0f, P(3.6f + w * i / 12f, 0.66f, 0.314f), up, transform, x => Mathf.Abs(x * 1.2f - 0.19f) < 0.02f || Mathf.Abs(x * 1.2f - 1.04f) < 0.02f));
        // a frame of three bars, the sheet leans on it
        for (int i = -1; i <= 1; i += 2) Keep(MetalThing.Bar("frame", steel, 1.35f, 0.04f, 0.04f, false, 0.003f, P(-2f + 0.55f * i, 0.475f, 0.4f), up, transform, x => x < 0.16f)); Keep(MetalThing.Bar("frame", steel, 1.14f, 0.04f, 0.04f, false, 0.003f, P(-2f, 1.17f, 0.4f), flat, transform, x => x < 0.03f || x > 0.97f));
        // it touches the top bar's front (z 0.38) at 1.17 m
        const float lean = 15f; float s = Mathf.Sin(lean * Mathf.Deg2Rad), c = Mathf.Cos(lean * Mathf.Deg2Rad), foot = 0.374f - 1.17f * s / c; Keep(MetalThing.Sheet("sheet", steel.Painted(new Color(0.10f, 0.17f, 0.13f)), new MetalShapes().Sheet(1.2f, 1.4f, 0.0015f, 0.05f), 0.0015f, 19.8f, new Vector3Int(3, 3, 1), 0.3f, P(-2f, 0.7f * c + 0.005f, foot + 0.7f * s), ItemMath.Turn(Vector3.right, lean), transform));
        Keep(MetalThing.Sheet("barrel", steel.Painted(new Color(0.05f, 0.13f, 0.26f)), new MetalShapes().Barrel(), 0.0011f, 17f, new Vector3Int(2, 3, 2), 0.16f, P(-3.6f, 0.004f, 0f), flat, transform));
        Keep(MetalThing.Sheet("pan", steel, new MetalShapes().Pan(0.14f, 0.045f, 0.0022f, 0.2f), 0.0022f, 1.6f, new Vector3Int(3, 1, 2), 0.05f, P(-0.6f, 0.004f, -1f), flat, transform)); Keep(MetalThing.Sheet("copper pot", MetalStuff.Copper, new MetalShapes().Pan(0.13f, 0.15f, 0.0015f, 0f), 0.0015f, 1.5f, new Vector3Int(2, 1, 2), 0.09f, P(0.1f, 0.004f, -1f), flat, transform));
        var pot = new BreakSets((d, n) => d.material = _cast).Pot("pot"); pot.size.z = 0.006f; Block("cast iron pot", pot, P(0.8f, 0.01f, -1f), false);
    }
    void Clear() { foreach (var g in _mine) if (g != null) { if (g.TryGetComponent(out BreakThing b)) b.dead = true; Destroy(g); } _mine.Clear(); _bar = -1f; Rest(transform); if (MetalWorld.Instance != null) Rest(MetalWorld.Instance.transform); }
    // What tore off.
    static void Rest(Transform of) { for (int i = 0; i < of.childCount; i++) if (of.GetChild(i).TryGetComponent(out MetalThing t)) Destroy(t.gameObject); }
    void Update() { if (Input.GetKeyDown(back)) _again = true; if (Input.GetKeyDown(hammer)) Hammer(); if (Input.GetKey(forge)) { var c = Camera.main; if (c != null && Physics.Raycast(c.transform.position, c.transform.forward, out var h, 8f)) { _hot = h.point; _hotUntil = Time.time + 0.3f; } } }
    // SmashLab gives the push.
    void Hammer()
    {
        var c = Camera.main; if (c == null || !Physics.Raycast(c.transform.position, c.transform.forward, out var h, 6f)) return; var t = MetalThing.Of(h.collider); if (t == null) return; float m = _lab != null ? _lab.hammerMass : 6f, v = 11f * (_lab != null ? _lab.force : 1f); t.Hit(h.point, c.transform.forward, 0.5f * m * v * v, 0.03f, m);
    }
    void LateUpdate()
    {
        if (_again) { _again = false; Clear(); Build(); return; } if (_bar < 0f) return; foreach (var s in _stones) if (s == null || s.shown.Count == 0) return; if ((_bar += Time.deltaTime) < 0.1f) return; _bar = -1f;
        Keep(MetalThing.Bar("iron bar", MetalStuff.WroughtIron, 1.4f, 0.025f, 0.025f, false, 0f, P(0f, 0.4145f, 0f), Quaternion.identity, transform));
    }
}

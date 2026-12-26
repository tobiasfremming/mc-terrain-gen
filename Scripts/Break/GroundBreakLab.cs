using System.Collections.Generic;
using UnityEngine;

// Scenes/GroundBreakLab.unity: charges on and in five kinds of ground side by side. The mouse looks, WASD walks, F flies.
// On the soil stand an oak and a pine, and two felled trunks lie beside their stumps (WoodStage): blasts shake, wound and undermine them. All made on Play.
[RequireComponent(typeof(GroundPatch))] [DefaultExecutionOrder(-50)]      // before the patch makes its ground
public sealed class GroundBreakLab : MonoBehaviour
{
    float _sticks = 5f, _log, _deep = 0f, _drop = 3f; bool _slow, _all; string _last = "click a spot, then B"; GroundPatch _patch; bool _begun; Vector3 _aim; bool _hit; Transform _mark;
    static readonly Rect kPanel = new Rect(10f, 10f, 350f, 634f);
    [Tooltip("Empty: found by name, in the Editor only.")] public ShrubSpecies oak, pine; public bool trees = true;
    WoodStage _wood; BreakTrees _hurt; GroundHeights _heights; readonly List<Object> _made = new List<Object>();

    void OnEnable() { GrassLabController.PanelAt += OnPanel; GroundBreak.Cratered += OnHole; GroundMoved.Dug += Dug; }
    void OnDisable() { GrassLabController.PanelAt -= OnPanel; GroundBreak.Cratered -= OnHole; GroundMoved.Dug -= Dug; Time.timeScale = 1f; _back = false; StopAllCoroutines(); NoWoods(); }
    void Dug(Bounds b) => _heights?.Forget(b);       // before WoodStage hears of it (Settled)
    static bool OnPanel(Vector2 p) => kPanel.Contains(p);
    void OnHole(GroundCrater c) => _last = $"{c.stuff.name}: hole {2f * c.radius:F1} m wide, {c.depth:F1} m deep\n{c.volumeOut:F2} m3 out, {c.volumeLying + c.volumeClods:F2} m3 lies round it, {c.staying} lumps\nworker {c.msPlan:F0} + {c.msWrite:F0} ms, {c.voxels} voxels";

    void Awake() { var p = GetComponent<GroundPatch>(); p.stripe = Mathf.Max(p.stripe, 32f); p.chunksLong = Mathf.Max(p.chunksLong, 8); }      // room for a thousand sticks
    void Start() { _patch = GetComponent<GroundPatch>(); }

    void Update()
    {
        var cam = Camera.main; if (cam == null || _patch == null || _patch.Stripes == null) return;
        if (!_begun) { _begun = true; var g = cam.GetComponent<GrassLabController>(); if (g == null) g = cam.gameObject.AddComponent<GrassLabController>(); g.Init(_patch.Height, 60f); float x = _patch.Stripes.Middle(0); g.Teleport(new Vector3(x, _patch.Height(x, -13f) + 1.7f, -13f), 20f, 14f, false); StartCoroutine(Woods()); }
        var ray = new Ray(cam.transform.position, cam.transform.forward); _hit = March(ray, out _aim); Mark();
        if (Input.GetKeyDown(KeyCode.B) && _hit && !_back) { if (_all) for (int i = 0; i < GroundStripes.Kinds.Length; i++) Blast(new Vector3(_patch.Stripes.Middle(i), 0f, _aim.z)); else Blast(_aim); }
        if (Input.GetKeyDown(KeyCode.G) && _hit && !_back) { float m = 4f / 3f * Mathf.PI * 0.216f * 2600f; GroundBreak.Hit(_aim, m * 9.81f * _drop, 1.2f); _last = $"a boulder of {m / 1000f:F1} t from {_drop:F0} m"; }
        if (Input.GetKeyDown(KeyCode.N)) _slow = !_slow; Time.timeScale = _slow ? 0.2f : 1f; if (Input.GetKeyDown(KeyCode.Backspace)) Again();
    }
    void Blast(Vector3 p) { p.y = _patch.Height(p.x, p.z) - 0.05f - _deep + (_deep <= 0f ? 0.1f : 0f); Explosion.At(p, _sticks * Explosion.Stick); }
    // Piece by piece: the old ground stays until the new one is built; in the frame it shows, the dirt goes; then one tree or log a frame
    bool _back;
    void Again()
    {
        if (_back || _patch == null || _patch.Stripes == null) return; _back = true; if (GroundBreak.Instance != null) GroundBreak.Instance.Abandon(_patch);
        _patch.Whole(() => { if (GroundBreak.Instance != null) GroundBreak.Instance.Clear(); BlastWind.Clear(); StartCoroutine(Woods()); });
    }

    // Trees and logs as new. The ground must be there: they stand on it, and WoodWorld asks for its height all the time (GroundHeights).
    System.Collections.IEnumerator Woods() { _back = true; var all = Plants(); while (all.MoveNext()) yield return null; _back = false; }
    System.Collections.IEnumerator Plants()
    {
        var g = _patch.Stripes; _heights = new GroundHeights(_patch.Solid, g.origin, g.Wide, g.length); if (!trees) { if (_wood != null) { _wood.Clear(); _hurt.Clear(); } System.Array.Fill(_stand, -1); yield break; } if (_wood != null) yield return null;
#if UNITY_EDITOR
        if (oak == null) oak = WoodStage.Find("OakTree"); if (pine == null) pine = WoodStage.Find("PineFormalUpright");
#endif
        if (oak == null && pine == null) yield break;
        if (_wood == null)
        {
            var o = new GameObject("Trees") { hideFlags = HideFlags.DontSave }; o.SetActive(false); o.transform.SetParent(transform, false); _wood = o.AddComponent<WoodStage>(); _wood.ground = (x, z) => _heights.At(x, z); o.SetActive(true); if (_wood.world == null) { NoWoods(); yield break; }
            _hurt = new BreakTrees(_wood.world); BreakTrees.Torn = (w, t, from, way, over) => w.Blast(t, from, way, over);
        }
        // the logs, then the two that stand, in sight of where one begins and clear of each other
        // all four begin to grow now, on a thread; each is waited for when its turn comes
        float m = g.Middle(0); for (int i = 0; i < 4; i++) if (Of(i, out var ahead, out var its)) _wood.Grown(ahead, Seed(ahead), its);
        for (int i = 0; i < 4; i++)
        {
            bool isOak = i % 2 == 0; if (!Of(i, out var s, out var kind)) continue; if (!_wood.Grown(s, Seed(s), kind)) { string said = _last; _last = kGrows; while (!_wood.Grown(s, Seed(s), kind)) yield return null; if (_last == kGrows) _last = said; }
            if (!Stand(i, s, kind, i == 0 ? new Vector2(m - 4.5f, -6.5f) : i == 1 ? new Vector2(m + 7f, -3.5f) : i == 2 ? new Vector2(m - 8.5f, 4f) : new Vector2(m + 8.5f, 6f))) continue;
            if (i < 2) { bool lies = false; foreach (bool done in GroundLogs.Laying(_wood.world, _stand[i], isOak ? Vector3.right : Vector3.left, 15f)) { lies = done; if (!done) yield return null; } if (!lies) Debug.LogWarning("GroundBreakLab: a trunk did not fall.", this); }
            yield return null;       // the fire on trees must see that the old one is gone before its number is given away again
        }
    }
    const string kGrows = "the trees are growing, one moment"; static uint Seed(ShrubSpecies s) => s.variantSeeds != null && s.variantSeeds.Length > 0 ? s.variantSeeds[0] : 1u;
    // Which tree is the i-th: 0, 1 the logs, 2, 3 those that stand
    bool Of(int i, out ShrubSpecies s, out WoodKind kind) { bool isOak = i % 2 == 0; kind = isOak ? WoodKind.Oak : WoodKind.Pine; s = isOak ? oak : pine; if (s == null) return false; if (i < 2) s = Trunk(s, isOak ? 6.5f : 7.5f, isOak ? 0.2f : 0.15f); return true; }
    readonly int[] _stand = { -1, -1, -1, -1 };      // their numbers in WoodWorld
    // The new one first, then the old one goes: so its shape and mesh are used again, and making it costs next to nothing
    // False: it could not be planted, which is logged; the others still come
    bool Stand(int i, ShrubSpecies s, WoodKind kind, Vector2 at)
    {
        int old = _stand[i], id; if (old >= 0 && _wood.Species(old) != s) old = -1; try { id = _wood.Plant(s, Seed(s), new Vector3(at.x, _heights.At(at.x, at.y) - 0.05f, at.y), kind); } catch (System.Exception e) { Debug.LogException(e, this); return false; } _stand[i] = id;
        if (old >= 0) _wood.Remove(old); _hurt.Clear(); foreach (int one in _stand) if (one >= 0) _hurt.Add(one); return true;
    }
    // The tree's bark on a bare trunk
    ShrubSpecies Trunk(ShrubSpecies of, float length, float radius)
    {
        var s = _made.Find(x => x is ShrubSpecies && x.name == of.name) as ShrubSpecies;
        if (s == null) { var g = ScriptableObject.CreateInstance<LSystems.LSystemGrammarAsset>(); g.source = GroundLogs.Trunk(length, radius); g.Invalidate(); s = Instantiate(of); s.name = of.name; s.grammar = g; s.iterationsOverride = 0; s.build = new ShrubBuildSettings { heightRange = new Vector2(length, length) }; _made.Add(g); _made.Add(s); }
        return s;
    }
    void NoWoods() { System.Array.Fill(_stand, -1); _hurt?.Close(); if (_hurt != null) BreakTrees.Torn = null; _hurt = null; if (_wood != null) Destroy(_wood.gameObject); _wood = null; foreach (var o in _made) if (o != null) Destroy(o); _made.Clear(); }

    bool March(Ray r, out Vector3 at) { at = r.origin; for (float t = 0.5f; t < 90f; t += Mathf.Max(0.1f, 0.02f * t)) { at = r.origin + r.direction * t; if (_patch.Covers(at) && _patch.Solid.Sample(at) > 0f) return true; } return false; }
    void Mark()
    {
        if (_mark == null) { var o = GameObject.CreatePrimitive(PrimitiveType.Cylinder); Destroy(o.GetComponent<Collider>()); o.name = "Charge"; o.transform.SetParent(transform, false); _mark = o.transform; o.GetComponent<Renderer>().material.color = new Color(0.75f, 0.12f, 0.08f); }
        _mark.gameObject.SetActive(_hit); float s = Mathf.Pow(_sticks, 1f / 3f); _mark.position = _aim + Vector3.up * (0.1f * s); _mark.localScale = new Vector3(0.05f * s, 0.1f * s, 0.05f * s);
    }

    void OnGUI()
    {
        GUI.Box(kPanel, "Ground: blasts"); GUILayout.BeginArea(new Rect(kPanel.x + 10f, kPanel.y + 24f, kPanel.width - 20f, kPanel.height - 30f));
        _log = Mathf.Log10(_sticks); Slider(_sticks < 10f ? $"sticks of dynamite: {_sticks:F1}" : $"sticks of dynamite: {_sticks:F0}", ref _log, -1f, 3f); _sticks = Mathf.Pow(10f, _log); GUILayout.BeginHorizontal(); foreach (float n in new[] { 0.1f, 1f, 10f, 100f, 1000f }) if (GUILayout.Button(n.ToString())) _sticks = n; GUILayout.EndHorizontal(); Slider($"slow charge (powder): {GroundBreak.Heave:F1}", ref GroundBreak.Heave, 0f, 1f); Slider($"buried: {_deep:F1} m", ref _deep, 0f, 2f); Slider($"holes bigger than life: {GroundBreak.Bigger:F1} x", ref GroundBreak.Bigger, 1f, 5f); Slider($"boulder falls from: {_drop:F0} m", ref _drop, 1f, 20f);
        _all = GUILayout.Toggle(_all, " all five grounds at once"); bool was = trees; trees = GUILayout.Toggle(trees, " trees and logs on the soil"); if (_back) trees = was; else if (trees != was && _begun) StartCoroutine(Woods()); if (GUILayout.Button("put all back: level ground, new trees (Backspace)")) Again();
        GUILayout.Label("B blast   G boulder   N slow   F fly   Esc mouse\nfrom the left: soil, clay, gravel, sand, rock"); GUILayout.Label(_last + (_patch != null ? $"\nremeshed after {_patch.LastRemesh:F0} ms" : "")); GUILayout.Label(Main()); GUILayout.EndArea();
    }
    // The longest each step has taken on the main thread
    static string Main() { var s = "main thread, worst ms:"; for (int i = 0; i < GroundBreak.Worst.Length; i++) s += (i % 2 == 0 ? "\n" : "   ") + GroundBreak.StepNames[i] + $" {GroundBreak.Worst[i]:F2}"; return s + $"\nlab ground: upload {GroundPatch.WorstUpload:F2}  show {GroundPatch.WorstShow:F2}  colliders {GroundPatch.WorstBind:F2}"; }
    static void Slider(string name, ref float v, float a, float b) { GUILayout.Label(name); v = GUILayout.HorizontalSlider(v, a, b); }
}

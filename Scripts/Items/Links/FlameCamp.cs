using System.Collections.Generic;
using UnityEngine;

// The campfire place in FlameLab: beside the three show fires stand two trees to break (one green, one long dead and dry), loose stones, a big rock and a hollow.
// Comes by itself when a scene with a FlameLab is played. H hits the tree you stand at, V fells it away from you.
[DefaultExecutionOrder(60)]
public sealed class FlameCamp : MonoBehaviour
{
    public static bool byItself = true;                     // false: FlameLab without a camp
    public Vector3 middle = new Vector3(13f, 0f, -5f);
    [Tooltip("Empty: found in the Editor.")] public ShrubSpecies tree; public uint seed = 25; [Range(0, 8)] public int bottles = 4;
    public KeyCode hit = KeyCode.H, fell = KeyCode.V;

    FlameLab _lab; WoodStage _stage; WoodLink _link; FireSiteLink _fire; HeldFire _held; readonly List<(int id, Vector3 foot)> _trees = new List<(int, Vector3)>();

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void Begin() { var lab = FindFirstObjectByType<FlameLab>(); if (byItself && lab != null && FindFirstObjectByType<FlameCamp>() == null && FindFirstObjectByType<CampLab>() == null) lab.gameObject.AddComponent<FlameCamp>(); }

    void Start()
    {
        _lab = GetComponent<FlameLab>(); if (_lab == null) _lab = FindFirstObjectByType<FlameLab>(); if (_lab == null) { enabled = false; return; } var items = ItemWorld.Ensure();
        _fire = new FireSiteLink { windAt = p => Wind() * 0.55f, rainAt = () => _lab.rain, made = s => { s.fluidShader = _lab.fluid; s.marchShader = _lab.march; s.compositeShader = _lab.composite; s.quality = _lab.quality; } }; items.fire = _fire; items.held = _held = new HeldFire(items, _fire.made); BottleFires.Ensure(items, _fire.made).wind = Wind;
        // off, so that ground and fire are set before it wakes
        var go = new GameObject("Camp"); go.SetActive(false); go.transform.SetParent(transform, false); var camp = go.AddComponent<CampLab>(); camp.ground = FlameLab.Ground; camp.fire = _fire; camp.middle = middle; go.SetActive(true);
        for (int i = 0; i < bottles; i++) { float a = 0.9f + 0.55f * i; Vector3 p = middle + new Vector3(1.5f * Mathf.Sin(a), 0f, 1.5f * Mathf.Cos(a)); p.y = FlameLab.Ground(p.x, p.z) + 0.5f * Bottle.Height + 0.003f; items.Spawn(Item.GlassBottle((uint)i + 1u), p, ItemMath.Turn(Vector3.up, 70f * i)); }
        _stage = new GameObject("Trees to break").AddComponent<WoodStage>(); _stage.transform.SetParent(transform, false); _stage.ground = FlameLab.Ground; _stage.wind = p => Wind() * Mathf.Clamp01(0.35f + 0.1f * p.y); if (_stage.world == null) return; _link = new WoodLink(_stage.world, items);
#if UNITY_EDITOR
        if (tree == null) tree = WoodStage.Find("OakTree");
#endif
        if (tree == null) { Debug.LogWarning("FlameCamp: no tree species (Config/Shrub/OakTree.asset); only the loose wood is there."); return; }
        Plant(middle + new Vector3(4f, 0f, -11f), default); Plant(middle + new Vector3(-6f, 0f, -10f), new WoodCondition { dry = 1f, dead = 1f });
    }
    // It stands there when a thread has grown it, a second or so after the start. Gone with the camp before that: the stage forgets it.
    void Plant(Vector3 at, WoodCondition c) => _stage.PlantSoon(tree, seed, at, WoodKind.Oak, c, 0f, id => { if (this != null) _trees.Add((id, at)); });
    Vector3 Wind() { float a = (_lab.windFrom + 180f) * Mathf.Deg2Rad; return new Vector3(Mathf.Sin(a), 0f, Mathf.Cos(a)) * _lab.wind; }

    void OnDestroy() => _link?.Close();
    // The panel "Trees and fire" (TreeFireStage draws it): a click there is no wish to look round, and the bag stays beside it.
    TreeFireStage _burning; void OnEnable() => GrassLabController.PanelAt += OnPanel; void OnDisable() => GrassLabController.PanelAt -= OnPanel;
    bool OnPanel(Vector2 p) { if (_burning == null && _stage != null) _burning = _stage.GetComponent<TreeFireStage>(); return _burning != null && _burning.panel && new Rect(Screen.width - 248f, Screen.height - 158f, 236f, 146f).Contains(p); }

    void Update()
    {
        for (int i = 0; i < _fire.Mine.Count; i++) { var s = _fire.Mine[i]; if (s != null) { s.wind = Wind(); s.rain = _lab.rain; } }
        if (_held.Site != null) { _held.Site.wind = Wind(); _held.Site.rain = _lab.rain; }
        if (_link == null) return; _link.Step(); bool h = Input.GetKeyDown(hit), v = Input.GetKeyDown(fell); if (!h && !v || Cursor.lockState != CursorLockMode.Locked) return;
        var cam = Camera.main.transform; Vector3 ahead = cam.forward; int best = -1; float near = 3.5f; foreach (var t in _trees) { Vector3 d = t.foot - cam.position; d.y = 0f; if (d.magnitude < near && Vector3.Dot(d, ahead) > 0f) { near = d.magnitude; best = t.id; } } if (best < 0) return;
        if (v) _stage.world.Fell(best, ahead); else _stage.world.Strike(best, cam.position + ahead * near, ahead * 220f);
    }
}

using System.Collections.Generic;
using UnityEngine;

// The tree generator's lab (Scenes/TreeLab.unity): a row of trees grown from one recipe, each with its own seed, built in the
// background while the game runs. The Tree Generator window sends it recipes; the old trees stand until the new are ready.
public class TreeLab : MonoBehaviour
{
    [Tooltip("Gives the bark, leaves, colours and build settings. Copied, never changed.")]
    public ShrubSpecies template;
    public Material barkMaterial, leafMaterial;
    public ComputeShader windCompute;
    public GrassSettings settings;
    public TreeRecipe recipe = TreePresets.Get("Oak");
    public uint seed = 1u;
    [Range(1, 5)] public int trees = 3;
    [Tooltip("Stand the template's own tree at the end of the row, to compare.")] public bool showTemplate = true;

    public static TreeLab Instance { get; private set; }
    public string Status { get; private set; } = "";

    sealed class Batch
    {
        public ShrubSpecies species;
        public readonly List<TreeBuildTask> tasks = new List<TreeBuildTask>();
        public readonly List<ShrubData> data = new List<ShrubData>();
        public readonly List<GameObject> objects = new List<GameObject>();
        public float started, step;
        public bool Done { get { foreach (var t in tasks) if (!t.Done) return false; return true; } }
    }

    Batch _shown, _building, _template;
    string _wanted;
    Material _ground;

    void OnEnable() => Instance = this;
    void OnDisable() { if (Instance == this) Instance = null; }

    void Start()
    {
        var floor = GameObject.CreatePrimitive(PrimitiveType.Plane);
        floor.name = "Ground";
        floor.transform.SetParent(transform, false);
        floor.transform.localScale = Vector3.one * 30f;
        _ground = new Material(Shader.Find("Universal Render Pipeline/Lit")) { color = new Color(0.20f, 0.22f, 0.13f) };
        _ground.SetFloat("_Smoothness", 0.05f);
        floor.GetComponent<MeshRenderer>().sharedMaterial = _ground;

        Camera cam = Camera.main;
        if (cam != null)
        {
            if (!cam.TryGetComponent(out GrassLabController walk)) walk = cam.gameObject.AddComponent<GrassLabController>();
            walk.Init((x, z) => 0f, 140f);
        }
        if (settings != null)
        {
            WindField wind = WindField.Ensure(settings.wind);
            if (wind.target == null && cam != null) wind.target = cam.transform;
            wind.eyeHeight = 1.6f;
        }
        if (template != null && showTemplate)
        {
            _template = new Batch { started = Time.realtimeSinceStartup };
            uint own = template.variantSeeds != null && template.variantSeeds.Length > 0 ? template.variantSeeds[0] : 13u;
            _template.tasks.Add(TreeBuildTask.Start(template, own));
        }
    }

    // Takes a copy. Dragging a slider calls this many times: only the newest recipe is built once the running build is done.
    public void Show(TreeRecipe r, uint firstSeed)
    {
        recipe = r.Copy();
        seed = firstSeed;
    }

    void Update()
    {
        if (template == null || barkMaterial == null || leafMaterial == null || windCompute == null) { Status = "TreeLab: a reference is missing"; return; }
        string now = JsonUtility.ToJson(recipe) + seed + "/" + trees;
        if (_building == null && now != _wanted)
        {
            _wanted = now;
            _building = new Batch { started = Time.realtimeSinceStartup, step = 2f * recipe.spread * recipe.Grown().height + 5f };
            _building.species = TreeGenerator.CreateSpecies(template, recipe, "Tree lab");
            for (int i = 0; i < trees; i++) _building.tasks.Add(TreeBuildTask.Start(_building.species, seed + (uint)i));
            Status = "Growing...";
        }
        if (_building != null && _building.Done)
        {
            float seconds = Time.realtimeSinceStartup - _building.started;
            Batch old = _shown;
            _shown = _building;
            _building = null;
            int n = _shown.tasks.Count;
            Plant(_shown, _shown.species, i => (i - (n - 1) * 0.5f) * _shown.step);
            Release(old);
            PlaceTemplate();
            Status = _shown.data.Count + " trees grown in " + seconds.ToString("F1") + " s";
        }
        if (_template != null && _template.tasks.Count > 0 && _template.Done)
        {
            Plant(_template, template, i => 0f);
            _template.tasks.Clear();
            PlaceTemplate();
        }
    }

    void PlaceTemplate()
    {
        if (_template == null || _shown == null) return;
        foreach (var go in _template.objects)
            go.transform.position = new Vector3((_shown.tasks.Count - 1) * 0.5f * _shown.step + Mathf.Max(_shown.step, 16f), 0f, 0f);
    }

    void Plant(Batch b, ShrubSpecies species, System.Func<int, float> x)
    {
        for (int i = 0; i < b.tasks.Count; i++)
        {
            ShrubData d;
            try { d = b.tasks[i].Take(); }
            catch (System.Exception e) { Debug.LogException(e, this); continue; }
            b.data.Add(d);
            var go = new GameObject(species.name + " " + d.Seed);
            go.SetActive(false);   // fields first: OnEnable takes the finished build
            go.transform.SetParent(transform, false);
            go.transform.position = new Vector3(x(i), 0f, 0f);
            var r = go.AddComponent<ShrubRenderer>();
            r.species = species;
            r.seed = d.Seed;
            r.SetShared(species, d);
            r.windCompute = windCompute;
            r.barkMaterial = barkMaterial;
            r.leafMaterial = leafMaterial;
            r.ApplySettings(ShrubSystemSettings.TreeScale());
            go.SetActive(true);
            b.objects.Add(go);
        }
    }

    static void Release(Batch b)
    {
        if (b == null) return;
        foreach (var go in b.objects) if (go != null) { go.SetActive(false); Destroy(go); }
        foreach (var d in b.data)
        {
            if (d.Bark != null) Destroy(d.Bark);
            if (d.BarkLods != null) foreach (var m in d.BarkLods) if (m != null) Destroy(m);
        }
        TreeGenerator.Release(b.species);   // null for the template: it is an asset
    }

    void OnDestroy()
    {
        Release(_shown);
        Release(_building);   // its threads finish on their own data and are dropped
        Release(_template);
        if (_ground != null) Destroy(_ground);
    }
}

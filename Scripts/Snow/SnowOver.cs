using System.Collections.Generic;
using UnityEngine;

// The snow on the generated terrain: its chunks drawn once more, after themselves, with Shaders/Snow/SnowTerrain.shader. Only while snow lies.
sealed class SnowOver
{
    readonly Material _pulled, _meshed;

    public SnowOver(Shader shader)
    {
        if (shader == null) return;
        _pulled = new Material(shader) { name = "Snow on terrain, pulled", hideFlags = HideFlags.HideAndDontSave }; _pulled.EnableKeyword("MC_TERRAIN_PULLED");
        _meshed = new Material(shader) { name = "Snow on terrain", hideFlags = HideFlags.HideAndDontSave };
        TerrainDrawList.Over = _pulled; TerrainOver.Snow = _meshed;      // chunks from the shared arena; chunks with a mesh of their own
    }

    public void Dispose()
    {
        if (_pulled == null) return;
        if (TerrainDrawList.Over == _pulled) TerrainDrawList.Over = null;
        if (TerrainOver.Snow == _meshed) TerrainOver.Snow = null;
        Object.Destroy(_pulled); Object.Destroy(_meshed);
    }
}

// What is drawn once more over the terrain's chunks that have a mesh of their own: further materials on their renderers, so Unity draws them where it draws the chunk and nothing
// is done from frame to frame. MCChunkManager sets a chunk's own material through here, so a new chunk has them from its first frame. Snow: on all; sand prints: on those with some.
static class TerrainOver
{
    struct One { public MeshRenderer r; public Bounds b; public bool sand; }
    static readonly List<One> s_all = new List<One>(2048);                  // kept only while there is sand to be drawn
    static readonly Dictionary<MeshRenderer, int> s_at = new Dictionary<MeshRenderer, int>(2048);
    static readonly List<int> s_new = new List<int>();
    static readonly List<Material> s_has = new List<Material>(4), s_want = new List<Material>(4);
    static Material s_snow, s_sand, s_map;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void Fresh() { s_snow = s_sand = s_map = null; s_all.Clear(); s_at.Clear(); s_new.Clear(); }

    public static Material Snow { get => s_snow; set { if (ReferenceEquals(s_snow, value)) return; s_snow = value; All(); } }
    public static Material Map { get => s_map; set { if (ReferenceEquals(s_map, value)) return; s_map = value; All(); } }       // the Ground Lab's, on all
    static void All() { foreach (var c in MarchingChunk.Active) if (c != null && c.TryGetComponent(out MeshRenderer r)) Set(r, null); }
    public static Material Sand
    {
        get => s_sand;
        set
        {
            if (ReferenceEquals(s_sand, value)) return; s_sand = value;
            if (value == null) { foreach (var o in s_all) if (o.sand && o.r != null) Set(o.r, null); s_all.Clear(); s_at.Clear(); s_new.Clear(); return; }
            if (s_all.Count == 0) foreach (var c in MarchingChunk.Active) if (c != null && c.TryGetComponent(out MeshRenderer r)) Know(r);
        }
    }

    // A chunk has been built, or its material is another one
    public static void Ground(MeshRenderer r, Material ground) { if (s_sand != null) Know(r); Set(r, ground); }
    static void Know(MeshRenderer r)
    {
        if (!s_at.TryGetValue(r, out int i)) { s_at[r] = i = s_all.Count; s_all.Add(new One { r = r }); }
        var o = s_all[i]; o.b = r.bounds; s_all[i] = o; s_new.Add(i);
    }

    // Which chunks have prints. all: ask for every one again, else only for those that have been built since
    public static void Pick(System.Func<Bounds, bool> which, bool all)
    {
        if (all) for (int i = s_all.Count - 1; i >= 0; i--) Pick(i, which); else foreach (int i in s_new) Pick(i, which);
        s_new.Clear();
    }
    static void Pick(int i, System.Func<Bounds, bool> which)
    {
        var o = s_all[i]; bool sand = which(o.b); if (sand == o.sand) return;
        o.sand = sand; s_all[i] = o; if (o.r != null) Set(o.r, null);
    }

    static void Set(MeshRenderer r, Material ground)
    {
        r.GetSharedMaterials(s_has); if (ground == null) ground = s_has.Count > 0 ? s_has[0] : null; if (ground == null) return;
        s_want.Clear(); s_want.Add(ground); if (s_snow != null) s_want.Add(s_snow); if (s_sand != null && s_at.TryGetValue(r, out int i) && s_all[i].sand) s_want.Add(s_sand); if (s_map != null) s_want.Add(s_map);
        bool same = s_has.Count == s_want.Count; for (int k = 0; same && k < s_want.Count; k++) same = ReferenceEquals(s_has[k], s_want[k]);
        if (!same) r.SetSharedMaterials(s_want);
    }
}

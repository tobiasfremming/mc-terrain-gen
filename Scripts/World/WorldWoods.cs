using System;
using System.Threading;
using UnityEngine;

// The woods beyond the last trees of the World scene: two pictures from above of how much of the land is under crowns, and their colour. WorldGround.shader lays them on where the trees
// fade out. By the rules that plant the trees (PlantSolver.Woods), but not tree by tree. Worked out on a thread when you come near the edge of one
public sealed class WorldWoods : IDisposable
{
    public const int Pixels = 256, Count = 2; public static readonly float[] Wide = { 16384f, 65536f };       // m across
    static class Id { public static readonly int[] Map = { Shader.PropertyToID("_Woods"), Shader.PropertyToID("_WoodsWide") }, Rect = { Shader.PropertyToID("_WoodsRect"), Shader.PropertyToID("_WoodsWideRect") }; public static readonly int From = Shader.PropertyToID("_WoodsFrom"); }
    sealed class Done { public int of; public Vector2 middle; public Color32[] picture; }
    readonly WorldGround _g; readonly PlantSolver _s; readonly Color[] _colours; readonly Texture2D[] _tex = new Texture2D[Count]; readonly Vector4[] _rect = new Vector4[Count]; readonly Vector2[] _middle = new Vector2[Count]; readonly bool[] _there = new bool[Count]; Thread _work; volatile Done _done; volatile string _wrong; volatile bool _over;
    public string Wrong => _wrong; public bool Ready => _there[0] && _there[1];

    public WorldWoods(WorldGround g, PlantSolver s, string[] names) { _g = g; _s = s; _colours = Array.ConvertAll(names, Of); }
    // A wood from above, linear: what the pictures of the trees look like together, against turf beside them (Mild wood, 2026-12-25)
    public static Color Of(string kind) => kind == "Pine" ? new Color(0.031f, 0.041f, 0.013f) : kind == "Olive" ? new Color(0.060f, 0.075f, 0.034f) : new Color(0.056f, 0.074f, 0.019f);

    // from: metres to where the last trees stand; 0: do not show them
    public void Update(Vector2 you, float from, params Material[] mats)
    {
        var d = _done; if (d != null)
        {
            _done = null; _work = null; int k = d.of; if (_tex[k] == null) _tex[k] = new Texture2D(Pixels, Pixels, TextureFormat.RGBA32, true, false) { name = "World woods " + k, wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Trilinear, hideFlags = HideFlags.HideAndDontSave };
            _tex[k].SetPixels32(d.picture); _tex[k].Apply(true, false); _middle[k] = d.middle; _there[k] = true; _rect[k] = new Vector4(d.middle.x - 0.5f * Wide[k], d.middle.y - 0.5f * Wide[k], 1f / Wide[k], 1f);
        }
        foreach (var m in mats) { if (m == null) continue; m.SetFloat(Id.From, from); for (int k = 0; k < Count; k++) if (_there[k]) { m.SetTexture(Id.Map[k], _tex[k]); m.SetVector(Id.Rect[k], _rect[k]); } }
        if (_work != null || _wrong != null) return;
        for (int k = 0; k < Count; k++)
        {
            float snap = Wide[k] / 16f; var m = new Vector2(Mathf.Round(you.x / snap) * snap, Mathf.Round(you.y / snap) * snap); if (_there[k] && Mathf.Max(Mathf.Abs(m.x - _middle[k].x), Mathf.Abs(m.y - _middle[k].y)) < 3f * snap) continue;
            int of = k; _work = new Thread(() => { try { var p = Paint(_s, _g.sites, _colours, _g.x + m.x, _g.z + m.y, Wide[of], Pixels, () => _over); if (!_over) _done = new Done { of = of, middle = m, picture = p }; } catch (Exception e) { _wrong = e.GetType().Name + ": " + e.Message; Debug.LogException(e); } }) { IsBackground = true, Name = "World woods", Priority = System.Threading.ThreadPriority.BelowNormal }; _work.Start(); return;
        }
    }

    // rgb: the crowns; alpha: how much of the land they cover. Middle in metres of the world; north up is a row further on
    public static Color32[] Paint(PlantSolver s, SiteModel sites, Color[] colours, double mx, double mz, float wide, int pixels, Func<bool> over = null)
    {
        var o = new Color32[pixels * pixels]; double step = wide / pixels, x0 = mx - 0.5 * wide, z0 = mz - 0.5 * wide; bool near = step < 100.0;
        SvabergPatch.Rows(pixels, j =>
        {
            if (over != null && over()) return; var share = new float[colours.Length]; for (int i = 0; i < pixels; i++)
            {
                double x = x0 + (i + 0.5) * step, z = z0 + (j + 0.5) * step; Color32 c = new Color32(66, 76, 38, 0); if (x > 0 && z > 0 && x < sites.world.SizeX && z < sites.world.SizeZ)
                {
                    float cover = s.Woods(x, z, sites.At(x, z), near, share); if (cover > 0f) { var sum = Color.clear; for (int k = 0; k < share.Length; k++) sum += colours[k] * share[k]; c = new Color32(B(sum.r), B(sum.g), B(sum.b), (byte)(255f * cover + 0.5f)); }
                }
                o[j * pixels + i] = c;
            }
        });
        return o;
    }
    static byte B(float v) => (byte)(255f * (v < 0.0031308f ? 12.92f * v : 1.055f * Mathf.Pow(v, 1f / 2.4f) - 0.055f) + 0.5f);

    public void Dispose() { _over = true; foreach (var t in _tex) if (t != null) UnityEngine.Object.Destroy(t); }
}

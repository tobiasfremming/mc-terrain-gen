using System;
using System.Threading;
using UnityEngine;

// The colours of the World scene's ground: five pictures of it from above around you, each four times as wide and as coarse as the one before. Worked out on a thread of its own when you
// come near the edge of one. WorldGround.shader lays them over the land
public sealed class WorldGroundPaint : IDisposable
{
    public const int Pixels = 1024; static readonly float[] kWide = { 256f, 1024f, 4096f, 16384f, 65536f }, kSite = { 4f, 16f, 64f, 128f, 512f };      // m across; m between the places looked at
    static readonly int[] kMap = { Shader.PropertyToID("_Near"), Shader.PropertyToID("_Mid"), Shader.PropertyToID("_Far"), Shader.PropertyToID("_Wide"), Shader.PropertyToID("_Vast") }, kRect = { Shader.PropertyToID("_NearRect"), Shader.PropertyToID("_MidRect"), Shader.PropertyToID("_FarRect"), Shader.PropertyToID("_WideRect"), Shader.PropertyToID("_VastRect") };

    sealed class Done { public bool rough; public int of; public Vector2 middle; public Color32[] picture; }
    readonly WorldGround _ground; readonly Color32[] _colours; readonly Material[] _mats; const int Count = 5; readonly Vector4[] _rect = new Vector4[Count]; readonly Texture2D[] _tex = new Texture2D[Count]; readonly Vector2[] _middle = new Vector2[Count]; readonly bool[] _there = new bool[Count], _fine = new bool[Count]; Thread _work; volatile Done _done; volatile string _wrong; volatile bool _over;
    public string Wrong => _wrong; public bool Ready => _fine[0] && _fine[1] && _fine[2] && _fine[3] && _fine[4];

    public WorldGroundPaint(WorldGround ground, Color32[] colours, params Material[] mats) { _ground = ground; _colours = colours; _mats = mats; foreach (var m in mats) for (int i = 0; i < Count; i++) m.SetVector(kRect[i], Vector4.zero); }

    // used: what the chunks are drawn with. The terrain makes a copy of the material it is given, now and then a new one
    public void Update(Vector2 you, Material used)
    {
        var d = _done; if (d != null)
        {
            _done = null; _work = null; int k = d.of, side = d.rough ? Pixels / 4 : Pixels; if (_tex[k] != null && _tex[k].width != side) { UnityEngine.Object.Destroy(_tex[k]); _tex[k] = null; } if (_tex[k] == null) _tex[k] = new Texture2D(side, side, TextureFormat.RGBA32, true, false) { name = "World ground " + k, wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Trilinear, anisoLevel = 4, hideFlags = HideFlags.HideAndDontSave };
            _tex[k].SetPixels32(d.picture); _tex[k].Apply(true, false); _middle[k] = d.middle; _there[k] = true; _fine[k] = !d.rough; _rect[k] = new Vector4(d.middle.x - 0.5f * kWide[k], d.middle.y - 0.5f * kWide[k], 1f / kWide[k], 1f);
        }
        foreach (var m in _mats) Show(m); if (used != null && Array.IndexOf(_mats, used) < 0) Show(used); if (_work != null || _wrong != null) return;
        bool rough = !(_there[0] && _there[1] && _there[2] && _there[3] && _there[4]); foreach (int k in new[] { 2, 0, 3, 4, 1 })      // first all of them roughly
        {
            if (rough && _there[k]) continue; float snap = kWide[k] / 16f; var m = new Vector2(Mathf.Round(you.x / snap) * snap, Mathf.Round(you.y / snap) * snap); if (_fine[k] && Mathf.Max(Mathf.Abs(m.x - _middle[k].x), Mathf.Abs(m.y - _middle[k].y)) < 3f * snap) continue;
            _work = new Thread(() => { try { var p = Paint(_ground, _colours, m, kWide[k], rough ? 4f * kSite[k] : kSite[k], rough ? Pixels / 4 : Pixels, () => _over); if (!_over) _done = new Done { rough = rough, of = k, middle = m, picture = p }; } catch (Exception e) { _wrong = e.GetType().Name + ": " + e.Message; Debug.LogException(e); } }) { IsBackground = true, Name = "World ground paint", Priority = System.Threading.ThreadPriority.BelowNormal }; _work.Start(); return;
        }
    }

    void Show(Material m) { for (int k = 0; k < Count; k++) if (_there[k]) { m.SetTexture(kMap[k], _tex[k]); m.SetVector(kRect[k], _rect[k]); } }

    // alpha: how deep under the sea, 0 land .. 1 at 64 m and more, its square root (WorldWater.shader)
    public static byte Deep(float height) => (byte)(255f * Mathf.Sqrt(Mathf.Clamp01(-height / 64f)) + 0.5f);
    // north up is a row further on, as textures lie
    public Color32[] Paint(int k, Vector2 middle) => Paint(_ground, _colours, middle, kWide[k], kSite[k], Pixels);
    public static Color32[] Paint(WorldGround g, Color32[] colours, Vector2 middle, float wide, float site, int pixels, Func<bool> stop = null)
    {
        float cell = Mathf.Max(wide / pixels, 0.5f); double ox = g.x, oz = g.z; float Land(double x, double z) => g.sites.world.Height(x, z, 7, cell); Color32 Of(SiteConditions s) => s.Colour(colours);
        var patch = new SvabergPatch(g.sites, Land, Of, ox + middle.x - 0.5 * wide, oz + middle.y - 0.5 * wide, wide, cell, site); var o = patch.Picture(pixels); float step = wide / pixels; var near = new System.Collections.Generic.List<RockForm>(); g.forms?.Within(ox + middle.x - 0.5 * wide, oz + middle.y - 0.5 * wide, ox + middle.x + 0.5 * wide, oz + middle.y + 0.5 * wide, near); bool rocks = near.Count > 0 || g.forms?.shores != null && g.forms.shores.Any(ox + middle.x - 0.5 * wide, oz + middle.y - 0.5 * wide, ox + middle.x + 0.5 * wide, oz + middle.y + 0.5 * wide) || g.forms?.mountains != null && g.forms.mountains.Any(ox + middle.x - 0.5 * wide, oz + middle.y - 0.5 * wide, ox + middle.x + 0.5 * wide, oz + middle.y + 0.5 * wide);
        if (rocks && step >= 4f) g.Raise(middle.x - 0.5f * wide, middle.y - 0.5f * wide, middle.x + 0.5f * wide, middle.y + 0.5f * wide, 16f, stop);
        int next = -1; Exception wrong = null; void Go() { try { int j; while ((j = Interlocked.Increment(ref next)) < pixels && (stop == null || !stop())) Row(j); } catch (Exception e) { wrong = e; } }
        var more = new Thread[Mathf.Clamp(Environment.ProcessorCount / 4, 0, 3)]; for (int t = 0; t < more.Length; t++) { more[t] = new Thread(Go) { IsBackground = true, Name = "World ground paint", Priority = System.Threading.ThreadPriority.BelowNormal }; more[t].Start(); } Go(); foreach (var t in more) t.Join(); if (wrong != null) throw new Exception("ground paint: " + wrong.Message, wrong); return o;
        void Row(int j) { for (int i = 0, k = j * pixels; i < pixels; i++, k++) { double x = patch.x + (i + 0.5f) * step, z = patch.z + (j + 0.5f) * step; if (g.villages != null && step < 5f) { float t = g.villages.Trodden(x, z); if (t > 0f) o[k] = Color32.Lerp(o[k], colours[(int)SiteGround.Soil], 0.75f * t); } float beyond = g.Beyond(x, z); o[k].a = beyond <= 0f ? Deep(patch.Height(x, z)) : (byte)Mathf.Max(Deep(patch.Height(x, z)), 255f * Mathf.Sqrt(beyond)); if (rocks) Rock(g, x, z, step, patch.Height(x, z), ref o[k]); } }
    }

    static float Gamma(float x) => x <= 0.0031308f ? 12.92f * Mathf.Max(0f, x) : 1.055f * Mathf.Pow(x, 1f / 2.4f) - 0.055f;
    // Where a landform stands: its own ground, and from far off the top of its rock, which has no colour of its own there
    static void Rock(WorldGround g, double x, double z, float step, float land, ref Color32 o)
    {
        var f = g.forms.At(x, z, out float lx, out float lz, step); if (f == null) return; float level = f.Level(lx, lz), under = f.Ground(lx, lz, land - level); float pond = f.Pond(lx, lz); byte deep = Deep(level + under - (float.IsNaN(pond) ? 0f : pond)); var c = f.Paint(lx, lz, under, land - level); if (step >= 4f) { float top = g.Height((float)(x - g.x), (float)(z - g.z), 16f) - level - under; if (top > 4f) { float a = Mathf.Clamp01((top - 4f) / 6f), w = 1f + 0.5f * TerrainNoise.Fbm(lx / 40f, lz / 40f, 3, 83u); var r = RockForms.Above(f) * w; c = Color.Lerp(c.a > 0f ? c : new Color(r.r, r.g, r.b, 0f), new Color(r.r, r.g, r.b, 1f), a); if (level + under + top > 0f) deep = 0; } }
        if (c.a > 0f) o = Color32.Lerp(o, new Color(Gamma(c.r), Gamma(c.g), Gamma(c.b), 1f), c.a); o.a = deep;
    }

    public void Dispose() { _over = true; foreach (var t in _tex) if (t != null) UnityEngine.Object.Destroy(t); }
}

using UnityEngine;

// The land coloured by ground or by hardness, laid over the terrain's chunks (Shaders/Ground/LandMap.shader). The shader only looks up a texture that is filled here from LandType.Shares:
// across, how level the ground is (-1 .. 1), upwards its height. So the map cannot say something else than the footprints do.
public sealed class LandMap
{
    public enum Kind { Off, Ground, Hardness }
    public const int W = 256, H = 128;
    static readonly Color kSoft = new Color(0.15f, 0.35f, 0.95f), kMiddle = new Color(0.95f, 0.9f, 0.55f), kHard = new Color(0.85f, 0.15f, 0.1f);

    readonly Material _pulled, _meshed; readonly Texture2D _tex; Kind _kind;

    public LandMap(Shader shader)
    {
        if (shader == null) return;
        _tex = new Texture2D(W, H, TextureFormat.RGBAHalf, false, true) { name = "Land map", wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.HideAndDontSave };
        _pulled = new Material(shader) { name = "Land map, pulled", hideFlags = HideFlags.HideAndDontSave }; _pulled.EnableKeyword("MC_TERRAIN_PULLED"); _meshed = new Material(shader) { name = "Land map", hideFlags = HideFlags.HideAndDontSave };
        foreach (var m in new[] { _pulled, _meshed }) m.SetTexture("_LandMap", _tex);
    }

    public void Show(LandType l, Kind kind)
    {
        if (_tex == null) return; _kind = kind; bool on = kind != Kind.Off && l != null && l.Whole; TerrainDrawList.Map = on ? _pulled : null; TerrainOver.Map = on ? _meshed : null; if (!on) return;
        Heights(l, out float lo, out float hi); var px = Pixels(l, kind, lo, hi); for (int i = 0; i < px.Length; i++) px[i] = px[i].linear; _tex.SetPixels(px); _tex.Apply(false); var where = new Vector4(lo, 1f / (hi - lo), 0f, 0f); _pulled.SetVector("_LandMapAt", where); _meshed.SetVector("_LandMapAt", where);
    }
    public Kind Shown => _kind;

    public void Dispose()
    {
        if (_tex == null) return; if (TerrainDrawList.Map == _pulled) TerrainDrawList.Map = null; if (TerrainOver.Map == _meshed) TerrainOver.Map = null;
        Object.Destroy(_pulled); Object.Destroy(_meshed); Object.Destroy(_tex);
    }

    public static void Heights(LandType l, out float lo, out float hi) { var f = l.world != null ? l.world.defaultDensity : null; if (f == null || !f.TryGetHeightBounds(out lo, out hi)) { lo = -200f; hi = 400f; } hi = Mathf.Max(hi, lo + 1f); }

    public static Color[] Pixels(LandType l, Kind kind, float lo, float hi)
    {
        var px = new Color[W * H]; for (int j = 0; j < H; j++) for (int i = 0; i < W; i++) px[j * W + i] = Colour(l, -1f + 2f * (i + 0.5f) / W, lo + (hi - lo) * (j + 0.5f) / H, kind); return px;
    }

    public static Color Colour(LandType l, float upness, float height, Kind kind)
    {
        var s = l.Shares(upness, height); if (kind == Kind.Ground) return s.steep * l.steep.mapColour + s.middle * l.middle.mapColour + s.flat * l.flat.mapColour;
        float h = s.steep * l.steep.hardness + s.middle * l.middle.hardness + s.flat * l.flat.hardness; return h < 0.5f ? Color.Lerp(kSoft, kMiddle, 2f * h) : Color.Lerp(kMiddle, kHard, 2f * h - 1f);
    }
}

using System;
using System.IO;
using UnityEngine;

// The saved world (Config/WorldLab/World.bytes, written by docs/terrain-research/erosion-proto/export_world.py): land at 75 m with its rain, warmth, rock and water.
// Map metres: x east, z north, from the south-west corner; heights in m above the sea.
public sealed class WorldData : IDisposable
{
    public int width, depth; public float cell, low, high;
    public Texture2D height, a, b;      // a: rain, temperature, volcanism, sand; b: water, canyon, dolomite, river flow
    ushort[] _h; byte[] _water, _layers;
    public float valleys = 1f, bumps = 1f;
    public Islands islands { get; private set; }        // not in the file and not in WorldHeight.hlsl: World Lab does not show them yet
    public Shores shores { get; private set; }          // the same
    public Rivers rivers { get; private set; }          // the same: their beds
    public WorldData With(Rivers on) { var d = (WorldData)MemberwiseClone(); d.rivers = on; return d; }
    public WorldData With(Shores on) { var d = (WorldData)MemberwiseClone(); d.shores = on; return d; }
    public WorldData With(Islands on) { var d = (WorldData)MemberwiseClone(); d.islands = on; return d; }

    public float SizeX => width * cell;
    public float SizeZ => depth * cell;

    public static WorldData Load(TextAsset file) => Load(file != null ? file.bytes : null);
    // forSites: no textures (any thread), but Layer can be asked
    public static WorldData Load(byte[] bytes, bool forSites = false)
    {
        if (bytes == null || bytes.Length < 32 || bytes[0] != 'W' || bytes[1] != 'L' || bytes[2] != 'D' || bytes[3] != '1') return null;
        using var r = new BinaryReader(new MemoryStream(bytes)); r.ReadInt32();
        var d = new WorldData { width = r.ReadInt32(), depth = r.ReadInt32(), cell = r.ReadSingle(), low = r.ReadSingle(), high = r.ReadSingle() }; r.ReadSingle();
        int n = d.width * d.depth; if (n <= 0 || bytes.Length != 28L + n * 10L) return null;
        int at = 28; d._h = new ushort[n]; Buffer.BlockCopy(bytes, at, d._h, 0, 2 * n);
        d._water = new byte[n]; for (int i = 0; i < n; i++) d._water[i] = bytes[28 + 6 * n + 4 * i];
        if (forSites) { d._layers = bytes; return d; }
        d.height = Make(d, TextureFormat.R16); d.height.SetPixelData(d._h, 0); d.height.Apply(false, true); at += 2 * n;
        d.a = Make(d, TextureFormat.RGBA32); d.a.SetPixelData(bytes, 0, at); d.a.Apply(false, true); at += 4 * n;
        d.b = Make(d, TextureFormat.RGBA32); d.b.SetPixelData(bytes, 0, at); d.b.Apply(false, true);
        return d;
    }
    static Texture2D Make(WorldData d, TextureFormat f) => new Texture2D(d.width, d.depth, f, false, true) { wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear, hideFlags = HideFlags.HideAndDontSave };

    public void Dispose() { foreach (var t in new[] { height, a, b }) if (t != null) UnityEngine.Object.Destroy(t); }

    // WorldBase of WorldHeight.hlsl
    public Vector3 Base(double mx, double mz)
    {
        double tx = mx / cell - 0.5, tz = mz / cell - 0.5; int ix = (int)Math.Floor(tx), iz = (int)Math.Floor(tz); float fx = (float)(tx - ix), fz = (float)(tz - iz);
        Weights(fx, out var wx, out var dx); Weights(fz, out var wz, out var dz); float h = 0f, sx = 0f, sz = 0f;
        for (int j = 0; j < 4; j++)
            for (int i = 0; i < 4; i++)
            {
                float v = _h[Mathf.Clamp(iz + j - 1, 0, depth - 1) * width + Mathf.Clamp(ix + i - 1, 0, width - 1)] / 65535f;
                h += v * wx[i] * wz[j]; sx += v * dx[i] * wz[j]; sz += v * wx[i] * dz[j];
            }
        float k = high - low; return new Vector3(low + h * k, sx * k / cell, sz * k / cell);
    }
    static void Weights(float f, out Vector4 w, out Vector4 d)
    {
        float g = 1f - f, f2 = f * f, f3 = f2 * f;
        w = new Vector4(g * g * g / 6f, (3f * f3 - 6f * f2 + 4f) / 6f, (-3f * f3 + 3f * f2 + 3f * f + 1f) / 6f, f3 / 6f); d = new Vector4(-0.5f * g * g, 1.5f * f2 - 2f * f, -1.5f * f2 + f + 0.5f, 0.5f * f2);
    }
    // The file's layers, 0..1, for a world loaded for sites
    public enum Kind { Rain, Temperature, Volcanism, Sand, Water, Canyon, Dolomite, Flow }
    public float Layer(Kind kind, double mx, double mz)
    {
        float x = Mathf.Clamp((float)(mx / cell - 0.5), 0f, width - 1.001f), z = Mathf.Clamp((float)(mz / cell - 0.5), 0f, depth - 1.001f); int i = (int)x, j = (int)z, n = width * depth, k = 28 + 2 * n + 4 * (j * width + i) + (int)kind % 4 + ((int)kind > 3 ? 4 * n : 0), up = 4 * width; x -= i; z -= j;
        return Mathf.Lerp(Mathf.Lerp(_layers[k], _layers[k + 4], x), Mathf.Lerp(_layers[k + up], _layers[k + up + 4], x), z) / 255f;
    }
    // The saved height of a cell, m
    public float CellHeight(int c) => low + _h[c] / 65535f * (high - low);
    float Water(double mx, double mz)
    {
        float x = Mathf.Clamp((float)(mx / cell - 0.5), 0f, width - 1.001f), z = Mathf.Clamp((float)(mz / cell - 0.5), 0f, depth - 1.001f); int i = (int)x, j = (int)z, k = j * width + i; x -= i; z -= j;
        return Mathf.Lerp(Mathf.Lerp(_water[k], _water[k + 1], x), Mathf.Lerp(_water[k + width], _water[k + width + 1], x), z) / 255f;
    }

    static readonly ErosionParams kValleys = new ErosionParams
    {
        scale = 320f, strength = 0.13f, gullyWeight = 0.5f, detail = 1.5f, rounding = new Vector4(0.1f, 0f, 0.1f, 2f), onset = new Vector4(1.25f, 1.25f, 2.8f, 1.5f),
        assumedSlope = new Vector2(0.7f, 0.6f), cellScale = 0.7f, octaves = 7, gain = 0.5f, lacunarity = 2f, normalization = 0.5f,
    };
    static float Smooth(float a, float b, float x) { x = Mathf.Clamp01((x - a) / (b - a)); return x * x * (3f - 2f * x); }

    // What the shore here is made of; nothing (on 0) away from the coasts
    public Shores.Shape ShoreAt(double mx, double mz) => shores == null ? default : shores.At(mx, mz, Plain(mx, mz, 4));

    // spacing: m between the points asked for; what is finer fades out (TerrainNoise.DetailFade). 0: all of it
    public float Height(double mx, double mz, int octaves = 7, float spacing = 0f)
    {
        float h = Plain(mx, mz, octaves, spacing); if (shores != null) h = shores.At(mx, mz, h).height; if (islands != null) h = islands.On(mx, mz, h); h -= Mathf.Clamp01(-h); if (rivers == null) return h; var r = rivers.At(mx, mz); return r.near ? Rivers.Ground(r, h) : h;
    }

    // WorldHeight of WorldHeight.hlsl, as the finest ring has it: change both
    static readonly bool s_fades = TerrainNoise.DetailFade(1e6f, 1f) < 1f;      // whether noise fades with the spacing at all: TerrainNoise.kBandLimit
    // The land as it would be without shores, islands and rivers
    public float Inland(double mx, double mz) => Plain(mx, mz, 4);
    float Plain(double mx, double mz, int octaves, float spacing = 0f)
    {
        var b = Base(mx, mz); float h = b.x, steep = Mathf.Sqrt(b.y * b.y + b.z * b.z), dry = Smooth(1f, 15f, b.x) * (1f - Mathf.Clamp01(2f * Water(mx, mz)));
        if (dry > 0f)
        {
            var p = kValleys; p.octaves = octaves; float k = dry * Smooth(0.03f, 0.35f, steep);
            h += (ErosionFast.On ? ErosionFast.Height((float)mx, (float)mz, b.x, b.y, b.z, 0f, ref p, 7u, s_fades ? spacing : 0f) : ErosionNoise.Filter((float)mx, (float)mz, b, 0f, p, 7u, spacing, out _).x) * k * valleys
                + TerrainNoise.Fbm((float)mx / 60f, (float)mz / 60f, Mathf.Max(octaves - 1, 1), 11u, spacing / 60f) * dry * (0.8f + 2.5f * Smooth(0.1f, 0.5f, steep)) * bumps * Mathf.Clamp01(octaves - 2f);
        }
        return h;
    }

    // A small picture of the whole world, north up
    public Texture2D Picture(int w)
    {
        int h = Mathf.RoundToInt((float)w * depth / width); var t = new Texture2D(w, h, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave }; var c = new Color[w * h];
        float At(int i, int j) => low + _h[Mathf.Clamp(j * depth / h, 0, depth - 1) * width + Mathf.Clamp(i * width / w, 0, width - 1)] / 65535f * (high - low);
        for (int j = 0; j < h; j++)
            for (int i = 0; i < w; i++)
            {
                float e = At(i, j), shade = Mathf.Clamp(1f + (At(i + 1, j) - At(i - 1, j) - At(i, j + 1) + At(i, j - 1)) * -0.0012f, 0.55f, 1.4f), lat = Mathf.Abs(2f * j / h - 1f);
                var land = Color.Lerp(Color.Lerp(new Color(0.42f, 0.55f, 0.27f), new Color(0.72f, 0.62f, 0.42f), e / 500f), new Color(0.55f, 0.50f, 0.47f), (e - 500f) / 1500f) * shade;
                if (lat > 0.84f) land = Color.white * 0.92f * shade;
                c[j * w + i] = e > 0f ? land : Color.Lerp(new Color(0.20f, 0.42f, 0.58f), new Color(0.05f, 0.12f, 0.24f), -e / 500f); c[j * w + i].a = 1f;
            }
        t.SetPixels(c); t.Apply(false, true); return t;
    }
}

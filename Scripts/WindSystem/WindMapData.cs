using System;
using System.IO;
using UnityEngine;

// The World Domain channels the wind needs, as plain arrays (any thread). Made once from the settled World Domain maps and saved as a
// .bytes file (WindMapBaker), so wind and forests are the same on every machine and nothing waits for the simulation.
public sealed class WindMapData
{
    const int kMagic = 0x57444D31;   // "WDM1"

    public int width, height;
    public float seaLevel, worldScale, maxCoastDistance;
    public int settingsHash;         // of the WorldDomainSettings it came from: a mismatch means stale
    public float[] elevation;        // World Domain height 0..~1 (sea below seaLevel)
    public float[] coast;            // 0..1 of maxCoastDistance, either side
    public float[] pressure;         // smoothed, 0..1
    public float[] temperature, precipitation, vapour;

    public float Aspect => (float)width / height;

    public static WindMapData FromMaps(WorldDomainMaps m, WorldDomainSettings s)
    {
        int n = m.width * m.height;
        var d = new WindMapData
        {
            width = m.width, height = m.height, seaLevel = s.seaLevel, worldScale = Mathf.Max(0.01f, s.worldScale),
            maxCoastDistance = s.maxCoastDistance, settingsHash = HashOf(s),
            elevation = new float[n], coast = new float[n], pressure = new float[n],
            temperature = new float[n], precipitation = new float[n], vapour = new float[n],
        };
        for (int i = 0; i < n; i++)
        {
            d.elevation[i] = m.world[i].x;
            d.coast[i] = m.terrain[i].z;
            d.pressure[i] = m.terrain[i].w;
            d.temperature[i] = m.climate[i].x;
            d.precipitation[i] = m.climate[i].y;
            d.vapour[i] = m.climate[i].z;
        }
        return d;
    }

    // FNV-1a over every field that changes the maps (string.GetHashCode differs between runs).
    public static int HashOf(WorldDomainSettings s)
    {
        unchecked
        {
            uint h = 2166136261u;
            void I(int v) { h = (h ^ (uint)v) * 16777619u; }
            void F(float v) => I(BitConverter.ToInt32(BitConverter.GetBytes(v), 0));
            var r = s.ClampedResolution;
            I(r.x); I(r.y); I(s.frames); F(s.seaLevel); F(s.worldScale); F(s.terrainOffset.x); F(s.terrainOffset.y);
            F(s.maxCoastDistance); F(s.pressureRadius); F(s.gradientRadius); F(s.coriolisStrength); F(s.pressureForce);
            F(s.transportStep); F(s.transportBlend); F(s.upliftStrength); F(s.rainVisualScale);
            return (int)h;
        }
    }

    public byte[] ToBytes()
    {
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        w.Write(kMagic); w.Write(width); w.Write(height); w.Write(seaLevel); w.Write(worldScale);
        w.Write(maxCoastDistance); w.Write(settingsHash);
        foreach (float v in elevation) w.Write(v);   // full precision: 16 bits would step the ground by decimetres
        foreach (var a in new[] { coast, pressure, temperature, precipitation, vapour })
            foreach (float v in a) w.Write((ushort)(Mathf.Clamp01(v) * 65535f + 0.5f));
        w.Flush();
        return ms.ToArray();
    }

    public static WindMapData FromBytes(byte[] bytes)
    {
        if (bytes == null || bytes.Length < 28) return null;
        using var r = new BinaryReader(new MemoryStream(bytes));
        if (r.ReadInt32() != kMagic) return null;
        var d = new WindMapData { width = r.ReadInt32(), height = r.ReadInt32() };
        if (d.width < 2 || d.height < 2 || bytes.Length != 28L + (long)d.width * d.height * 14L) return null;
        d.seaLevel = r.ReadSingle(); d.worldScale = r.ReadSingle(); d.maxCoastDistance = r.ReadSingle(); d.settingsHash = r.ReadInt32();
        int n = d.width * d.height;
        d.elevation = new float[n];
        for (int i = 0; i < n; i++) d.elevation[i] = r.ReadSingle();
        float[] Read() { var a = new float[n]; for (int i = 0; i < n; i++) a[i] = r.ReadUInt16() / 65535f; return a; }
        d.coast = Read(); d.pressure = Read(); d.temperature = Read(); d.precipitation = Read(); d.vapour = Read();
        return d;
    }

    public float Bilinear(float[] a, Vector2 uv) => Bilinear(a, width, height, uv);

    public static float Bilinear(float[] a, int w, int h, Vector2 uv)
    {
        float x = Mathf.Clamp(uv.x * w - 0.5f, 0f, w - 1), y = Mathf.Clamp(uv.y * h - 0.5f, 0f, h - 1);
        int x0 = Math.Min((int)x, w - 2), y0 = Math.Min((int)y, h - 2);
        float fx = x - x0, fy = y - y0;
        int i = y0 * w + x0;
        return (a[i] * (1f - fx) + a[i + 1] * fx) * (1f - fy) + (a[i + w] * (1f - fx) + a[i + w + 1] * fx) * fy;
    }

    // World Domain height at u, v (0..1, doubles: a texel is hundreds of metres): cubic B-spline, no facets between texels.
    public float HeightAt(double u, double v)
    {
        double x = Math.Min(1.0, Math.Max(0.0, u)) * width - 0.5, y = Math.Min(1.0, Math.Max(0.0, v)) * height - 0.5;
        int x0 = (int)Math.Floor(x), y0 = (int)Math.Floor(y);
        float fx = (float)(x - x0), fy = (float)(y - y0);
        Weights(fx, out float a0, out float a1, out float a2, out float a3);
        Weights(fy, out float b0, out float b1, out float b2, out float b3);
        float Row(int j)
        {
            int r = Math.Min(height - 1, Math.Max(0, j)) * width;
            return a0 * elevation[r + Cx(x0 - 1)] + a1 * elevation[r + Cx(x0)] + a2 * elevation[r + Cx(x0 + 1)] + a3 * elevation[r + Cx(x0 + 2)];
        }
        return b0 * Row(y0 - 1) + b1 * Row(y0) + b2 * Row(y0 + 1) + b3 * Row(y0 + 2);
    }

    int Cx(int i) => Math.Min(width - 1, Math.Max(0, i));

    static void Weights(float t, out float a, out float b, out float c, out float d)
    {
        float s = 1f - t;
        a = s * s * s / 6f;
        b = (4f - 6f * t * t + 3f * t * t * t) / 6f;
        c = (4f - 6f * s * s + 3f * s * s * s) / 6f;
        d = t * t * t / 6f;
    }
}

using System;
using System.IO;
using System.Text;

namespace WorldBuild
{
    // The files of Config/WorldLab. Their layout is described in Scripts/WorldLab/WORLD_LAB.md; Land.bytes in Tools~/WorldBuildHarness/export_land.py.
    public static class WorldFiles
    {
        const float kLow = -1500f, kHigh = 4200f;       // m the saved heights reach; further, by 500 m at a time, in a world that needs it
        static void Range(World w, out float low, out float high) { low = kLow; high = kHigh; foreach (float h in w.height) { while (h < low) low -= 500f; while (h > high) high += 500f; } }

        public static Land ReadLand(string path, out string problem)
        {
            problem = null; byte[] b;
            try { if (!File.Exists(path)) { problem = "There is no land file " + path + ". Tools~/WorldBuildHarness/export_land.py makes it."; return null; } b = File.ReadAllBytes(path); }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { problem = "Cannot read " + path + ": " + e.Message; return null; }
            if (b.Length < 16 || b[0] != 'W' || b[1] != 'L' || b[2] != 'I' || b[3] != '1') { problem = path + " is not a land file (WLI1)."; return null; }
            int w = BitConverter.ToInt32(b, 4), h = BitConverter.ToInt32(b, 8); float cell = BitConverter.ToSingle(b, 12);
            if (w < 2 || h < 2 || !(cell > 0f) || b.Length != 16 + 28L * w * h) { problem = path + $" is cut short or damaged: {b.Length} bytes for {w} x {h} points."; return null; }
            var l = new Land { size = new Size(w, h), cell = cell }; int at = 16; float[] Next() { var a = new float[w * h]; Buffer.BlockCopy(b, at, a, 0, 4 * a.Length); at += 4 * a.Length; return a; }
            l.height = Next(); l.rain = Next(); l.temperature = Next(); l.volcanism = Next(); l.noiseHeat = Next(); l.noiseRain = Next(); l.noisePressure = Next(); return l;
        }

        static float C01(float v) => v > 0f ? v < 1f ? v : 1f : 0f;
        static byte B(float v) => (byte)(C01(v) * 255f + 0.5f);
        static void U16(byte[] b, int at, float share) { int v = (int)(C01(share) * 65535f + 0.5f); b[at] = (byte)v; b[at + 1] = (byte)(v >> 8); }
        static void Put(byte[] b, int at, float v) => BitConverter.GetBytes(v).CopyTo(b, at);
        static void Put(byte[] b, int at, int v) => BitConverter.GetBytes(v).CopyTo(b, at);
        static float Share(float m, float low, float high) => (m - low) / (high - low);

        public static void WriteWorld(string path, World w, WaterMap m, Land land)
        {
            int n = w.size.N, W = w.size.W, H = w.size.H; var b = new byte[28 + 10 * n]; Encoding.ASCII.GetBytes("WLD1").CopyTo(b, 0); Put(b, 4, W); Put(b, 8, H); Put(b, 12, w.cell); Range(w, out float low, out float high); Put(b, 16, low); Put(b, 20, high);
            // painted water: rivers a little wider than they are, or they would vanish between the points
            var wet = new float[n];
            for (int i = 0; i < n; i++)
            {
                if (m.kind[i] == 3 || m.kind[i] == 5) wet[i] = 1f; float q = w.outlet[i] ? 0f : w.flow[i]; if (q <= 1.2e7f || w.height[i] <= 0f) continue;
                int r = (int)Math.Round((q > 3e8f ? 2 : q > 3e7f ? 1 : 0) * 75f / w.cell), x = i % W, z = i / W; for (int c = Math.Max(z - r, 0); c <= Math.Min(z + r, H - 1); c++) for (int a = Math.Max(x - r, 0); a <= Math.Min(x + r, W - 1); a++) if (Math.Abs(a - x) + Math.Abs(c - z) <= r) wet[c * W + a] = 1f;
            }
            wet = Grid.Blur(wet, w.size, 0.55f); var volcanic = Grid.Resample(land.volcanism, land.size, land.cell, w.size, w.cell, false);
            for (int i = 0; i < n; i++)
            {
                float h = w.channel[i] ? 0.4f : m.kind[i] == 3 ? m.level[i] : w.height[i]; U16(b, 28 + 2 * i, Share(h, low, high)); int a = 28 + 2 * n + 4 * i, c = a + 4 * n; bool sea = m.kind[i] == 1 || m.kind[i] == 2;
                b[a] = B(w.rain[i]); b[a + 1] = B(w.temperature[i]); b[a + 2] = B(volcanic[i]); b[a + 3] = B(w.sand[i]); b[c] = sea ? (byte)0 : B(wet[i] * 1.5f); b[c + 1] = B(w.canyon[i]); b[c + 2] = B(w.dolomite[i]); b[c + 3] = B((float)Math.Log10(Math.Max(w.outlet[i] ? 0f : w.flow[i], 1e4f)) / 4f - 1f);
            }
            File.WriteAllBytes(path, b);
        }

        public static void WriteWater(string path, World w, WaterMap m)
        {
            int n = w.size.N; var b = new byte[24 + 9 * n]; Encoding.ASCII.GetBytes("WWT1").CopyTo(b, 0); Put(b, 4, w.size.W); Put(b, 8, w.size.H); Put(b, 12, w.cell); Range(w, out float low, out float high); Put(b, 16, low); Put(b, 20, high); int at = 24;
            for (int i = 0; i < n; i++)
            {
                b[at + i] = m.kind[i]; U16(b, at + n + 2 * i, Share(m.level[i], low, high)); U16(b, at + 3 * n + 2 * i, Share(m.bed[i], low, high)); b[at + 5 * n + i] = (byte)(sbyte)Math.Round(m.flowX[i] * 127f); b[at + 6 * n + i] = (byte)(sbyte)Math.Round(m.flowZ[i] * 127f);
                b[at + 7 * n + i] = (byte)Math.Min(m.width[i] + 0.5f, 255f); b[at + 8 * n + i] = (byte)Math.Min(m.shore[i] + 0.5f, 255f);
            }
            File.WriteAllBytes(path, b);
        }

        // WindMapData's file (WDM1). settingsHash: WindMapData.HashOf of the World Domain settings, or the wind would make its own, old map
        public static void WriteWeather(string path, ClimateMaps c, int settingsHash)
        {
            int n = c.size.N; var b = new byte[28 + 14 * n]; Put(b, 0, 0x57444D31); Put(b, 4, c.size.W); Put(b, 8, c.size.H); Put(b, 12, 0.67f); Put(b, 16, 1.75f * c.size.H / 450f); Put(b, 20, 0.35f); Put(b, 24, settingsHash); int at = 28;
            for (int i = 0; i < n; i++) Put(b, at + 4 * i, 0.67f + c.height[i] / 10000f); at += 4 * n;
            foreach (var a in new[] { c.coast, c.pressure, c.weatherTemperature, c.rain, c.vapour }) { for (int i = 0; i < n; i++) U16(b, at + 2 * i, a[i]); at += 2 * n; }
            File.WriteAllBytes(path, b);
        }
    }
}

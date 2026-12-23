using System;
using System.IO;
using System.Linq;
using WorldBuild;

static class FilesTests
{
    static double Correlation(float[] a, float[] b) { double ma = a.Average(v => (double)v), mb = b.Average(v => (double)v), ab = 0, aa = 0, bb = 0; for (int i = 0; i < a.Length; i++) { ab += (a[i] - ma) * (b[i] - mb); aa += (a[i] - ma) * (a[i] - ma); bb += (b[i] - mb) * (b[i] - mb); } return ab / Math.Sqrt(aa * bb); }
    public static void ClimateMatches()
    {
        var h = Check.Golden("c_height", out var s); var land = new Land { size = s, cell = 6 * 149333f / 672f, noiseHeat = Check.Golden("c_heat", out _), noiseRain = Check.Golden("c_wet", out _), noisePressure = Check.Golden("c_press", out _) }; var c = Climate.FromHeight(h, land);
        foreach (var (name, got) in new[] { ("c_pressure", c.pressure), ("c_rain", c.rain), ("c_vapour", c.vapour), ("c_temperature", c.temperature), ("c_wind_x", c.windX), ("c_coast", c.coast) }) { double r = Correlation(Check.Golden(name, out _), got); Check.True(r >= 0.995, $"{name}: correlation {r:0.0000}"); }
    }
    static string Temp(string n) => Path.Combine(Path.GetTempPath(), "world_build_" + n);
    public static void WorldFileReadsBack()
    {
        var w = ShapeTests.Shaped(); var m = Water.Make(w, ErosionTests.Coarse()); var p = Temp("World.bytes"); WorldFiles.WriteWorld(p, w, m, ErosionTests.Crop()); var b = File.ReadAllBytes(p); int n = w.size.N;
        Check.Equal(28 + 10 * n, b.Length, "length"); Check.Equal("WLD1", System.Text.Encoding.ASCII.GetString(b, 0, 4), "mark"); Check.Equal(w.size.W, BitConverter.ToInt32(b, 4), "width"); Check.Equal(300f, BitConverter.ToSingle(b, 12), "cell"); Check.Equal(0, BitConverter.ToInt32(b, 24), "unused");
        float lo = BitConverter.ToSingle(b, 16), hi = BitConverter.ToSingle(b, 20); for (int i = 0; i < n; i++) if (m.kind[i] == 0 && w.height[i] > 0 && w.height[i] < hi) Check.True(Math.Abs(lo + BitConverter.ToUInt16(b, 28 + 2 * i) / 65535f * (hi - lo) - w.height[i]) <= (hi - lo) / 65535f, "height at " + i);
        Check.True(Enumerable.Range(0, n).Where(i => m.kind[i] == 5).All(i => b[28 + 6 * n + 4 * i] > 60), "channels are painted as water"); File.Delete(p);
    }
    public static void PeaksAreNotCutOff()
    {
        var c = WorldTests.Chosen(); var w = Erosion.Run(ErosionTests.Crop(), ErosionTests.Coarse(), null, default); int top = Array.IndexOf(w.height, w.height.Max()), low = Array.IndexOf(w.height, w.height.Min()); w.height[top] = 5216f; w.height[low] = -1830f; var m = Water.Make(w, new WorldSettings()); string p = Path.GetTempFileName(), q = Path.GetTempFileName();
        try
        {
            WorldFiles.WriteWorld(p, w, m, ErosionTests.Crop()); WorldFiles.WriteWater(q, w, m); var b = File.ReadAllBytes(p); var d = File.ReadAllBytes(q); float a = BitConverter.ToSingle(b, 16), e = BitConverter.ToSingle(b, 20); float At(int i) => a + (e - a) * BitConverter.ToUInt16(b, 28 + 2 * i) / 65535f;
            Check.True(Math.Abs(At(top) - 5216f) < 0.1f, "peak saved as " + At(top)); Check.True(Math.Abs(At(low) + 1830f) < 0.1f, "deep saved as " + At(low)); Check.True(BitConverter.ToSingle(d, 16) == a && BitConverter.ToSingle(d, 20) == e, "the two files differ in range");
        }
        finally { File.Delete(p); File.Delete(q); }
    }
    public static void WaterFileReadsBack()
    {
        var w = ShapeTests.Shaped(); var m = Water.Make(w, ErosionTests.Coarse()); var p = Temp("Water.bytes"); WorldFiles.WriteWater(p, w, m); var b = File.ReadAllBytes(p); int n = w.size.N; Check.Equal(24 + 9 * n, b.Length, "length"); float lo = BitConverter.ToSingle(b, 16), hi = BitConverter.ToSingle(b, 20);
        for (int i = 0; i < n; i++) { Check.Equal(m.kind[i], b[24 + i], "kind"); Check.True(Math.Abs(lo + BitConverter.ToUInt16(b, 24 + n + 2 * i) / 65535f * (hi - lo) - m.level[i]) <= (hi - lo) / 65535f, "level"); Check.True(Math.Abs((sbyte)b[24 + 5 * n + i] / 127f - m.flowX[i]) <= 0.005f, "flow"); } File.Delete(p);
    }
    public static void WeatherFileHasTheRightShape()
    {
        var h = Check.Golden("c_height", out var s); var land = new Land { size = s, cell = 6 * 149333f / 672f, noiseHeat = Check.Golden("c_heat", out _), noiseRain = Check.Golden("c_wet", out _), noisePressure = Check.Golden("c_press", out _) }; var p = Temp("Weather.bytes"); WorldFiles.WriteWeather(p, Climate.FromHeight(h, land), 1234); var b = File.ReadAllBytes(p);
        Check.Equal(28 + 14 * s.N, b.Length, "length"); Check.Equal(0x57444D31, BitConverter.ToInt32(b, 0), "mark"); Check.Equal(1234, BitConverter.ToInt32(b, 24), "hash"); Check.True(Math.Abs(BitConverter.ToSingle(b, 28) - (0.67f + h[0] / 10000f)) < 1e-5f, "elevation"); File.Delete(p);
    }
    public static void LandFileReadsBack() { var p = Path.Combine(Check.Folder, "..", "Land.bytes"); if (!File.Exists(p)) throw new Failed("run export_land.py Land.bytes first"); var l = WorldFiles.ReadLand(p, out var problem); Check.Equal(null, problem, "problem"); Check.Equal(1200, l.size.W, "width"); Check.True(l.height.Max() > 2400f && l.volcanism.Max() > 0.4f && l.noisePressure.Length == l.size.N, "content"); }
    public static void ABrokenLandFileIsExplained()
    {
        void Bad(string p) { var l = WorldFiles.ReadLand(p, out var problem); Check.True(l == null && problem != null && problem.Contains(p), $"{p}: {problem}"); }
        Bad(Temp("missing.bytes")); var f = Temp("bad.bytes"); var whole = new byte[16 + 28 * 4]; System.Text.Encoding.ASCII.GetBytes("WLI1").CopyTo(whole, 0); BitConverter.GetBytes(2).CopyTo(whole, 4); BitConverter.GetBytes(2).CopyTo(whole, 8); BitConverter.GetBytes(100f).CopyTo(whole, 12);
        File.WriteAllBytes(f, whole); Check.True(WorldFiles.ReadLand(f, out _) != null, "a whole small file is fine"); File.WriteAllBytes(f, whole.Take(60).ToArray()); Bad(f); File.WriteAllBytes(f, new byte[3]); Bad(f); whole[2] = (byte)'D'; File.WriteAllBytes(f, whole); Bad(f); File.Delete(f);
    }
}

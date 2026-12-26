using System;
using System.IO;
using System.Linq;
using WorldBuild;

static class WorldTests
{
    static Land _l; public static Land Chosen() { if (_l != null) return _l; _l = WorldFiles.ReadLand(Path.Combine(Check.Folder, "..", "Land.bytes"), out var p); if (_l == null) throw new Failed(p); return _l; }
    public static WorldSettings Quick() => new WorldSettings { cell = 300f, steps = new[] { 20, 8 } };
    static void Sound(BuildResult r) { Check.True(r.world.height.All(v => !float.IsNaN(v) && !float.IsInfinity(v)), "heights"); Check.True(r.problems.Count == 0, r.problems.Count + " problems: " + r.problems.FirstOrDefault()); Check.True(Math.Abs(r.plains + r.hills + r.mountains - 1) < 1e-3, "the mix adds up"); }

    public static void HalfTheSizeIsTheSameWorldWithHalfTheWay()
    {
        var full = WorldBuilder.Build(Chosen(), Quick(), null, default); var s = Quick(); s.cell = 150f; s.worldSize = 0.5f; var land = WorldBuilder.MakeLand(s, Chosen(), null, null, default); var half = WorldBuilder.Build(land, s, null, default); Sound(half);
        Check.True(half.world.size.W == full.world.size.W && half.world.size.H == full.world.size.H, "half as wide: as many points at half the cell"); int n = half.world.height.Length, same = 0; for (int i = 0; i < n; i++) if (half.world.outlet[i] == full.world.outlet[i]) same++;
        Check.True(same > 0.97 * n, $"the same coasts: {same / (double)n:P1}"); float a = half.world.height.Max(), b = full.world.height.Max(); Check.True(a > 0.55f * b && a < 0.9f * b, $"mountains about 0.7 as high: {a} of {b}"); Check.True(Math.Abs(half.mountains - full.mountains) < 0.2f, $"as mountainous: {half.mountains} and {full.mountains}");
        double rain = 0; for (int i = 0; i < half.climate.rain.Length; i++) rain += Math.Abs(half.climate.rain[i] - full.climate.rain[i]) / half.climate.rain.Length; Check.True(rain < 0.03, $"rain in the same places: {rain}");
    }
    public static void AQuickWorldIsSound() { var r = WorldBuilder.Build(Chosen(), Quick(), null, default); Sound(r); Check.True(r.world.height.Max() > 2000f && r.climate.rain.Length == Chosen().size.N, "mountains and a climate"); }
    public static void NoRainAtAll() { var c = Chosen(); var l = new Land { size = c.size, cell = c.cell, height = c.height, rain = new float[c.size.N], temperature = c.temperature, volcanism = c.volcanism, noiseHeat = c.noiseHeat, noiseRain = c.noiseRain, noisePressure = c.noisePressure }; Sound(WorldBuilder.Build(l, Quick(), null, default)); }
    public static void TheGentlestSlopes() { var s = Quick(); s.plainSlope = s.hillSlope = s.mountainSlope = 0.01f; var r = WorldBuilder.Build(Chosen(), s, null, default); Sound(r); }
    public static void ProgressRunsFromZeroToOne() { float last = -1f; WorldBuilder.Build(ErosionTests.Crop(), ErosionTests.Coarse(), (f, t) => { Check.True(f >= last && f <= 1f && !string.IsNullOrEmpty(t), $"{f} after {last}"); last = f; }, default); Check.True(last > 0.9f, "ends at " + last); }
}

// dotnet run -c Release -- world <cell> <folder> [name=value ...]: the whole world, its files and a picture in the folder. "name=value" sets a WorldSettings field.
static class Whole
{
    public static int Run(string[] a)
    {
        var s = new WorldSettings { cell = float.Parse(a[1]) }; string dir = a[2]; Directory.CreateDirectory(dir); foreach (var kv in a.Skip(3)) { var p = kv.Split('='); var f = typeof(WorldSettings).GetField(p[0]); f.SetValue(s, f.FieldType == typeof(int[]) ? p[1].Split(',').Select(int.Parse).ToArray() : Convert.ChangeType(p[1], f.FieldType)); }
        string stage = ""; var w = System.Diagnostics.Stopwatch.StartNew(); double at = 0; void Tell(string next) { if (stage != "") Console.WriteLine($"{w.Elapsed.TotalSeconds - at,7:0.0} s  {stage}"); at = w.Elapsed.TotalSeconds; stage = next; }
        void Say(float f, string t) { t = t.Split(',')[0]; if (t != stage) Tell(t); } var land = WorldBuilder.MakeLand(s, s.seed == 0 ? WorldTests.Chosen() : null, new PlateSettings(), Say, default);
        var r = WorldBuilder.Build(land, s, (f, t) => { t = t.Split(',')[0]; if (t != stage) Tell(t); }, default); Tell("");
        var z = r.world.height; double top = z.Max(), dry = z.Count(v => v > 0) / (double)z.Length; Console.WriteLine($"{r.world.size.W} x {r.world.size.H}, {r.seconds:0.0} s, {System.Diagnostics.Process.GetCurrentProcess().PeakWorkingSet64 >> 20} MB; land {dry:P1}, plains {r.plains:P0}, hills {r.hills:P0}, mountains {r.mountains:P0}, highest {top:0} m, lakes {r.water.kind.Count(k => k == 3) * s.cell * s.cell / 1e6:0} km2, problems {r.problems.Count} {r.problems.FirstOrDefault()}");
        WorldFiles.WriteWorld(Path.Combine(dir, "World.bytes"), r.world, r.water, land); WorldFiles.WriteWater(Path.Combine(dir, "Water.bytes"), r.world, r.water); WorldFiles.WriteWeather(Path.Combine(dir, "Weather.bytes"), r.climate, 0); return r.problems.Count > 0 ? 1 : 0;
    }
}

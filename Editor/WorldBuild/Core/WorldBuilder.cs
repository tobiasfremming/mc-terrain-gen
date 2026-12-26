using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;

namespace WorldBuild
{
    // plains, hills, mountains: shares of the land. problems: what is wrong with its water, in words.
    public sealed class BuildResult { public World world; public WaterMap water; public ClimateMaps climate; public float plains, hills, mountains; public List<string> problems; public double seconds; }

    public static class WorldBuilder
    {
        public const float kLandCell = 149333f / 672f;      // m: the world map's own spacing

        // Seed 0: the saved land of the chosen world. Any other seed: new plates, continents and climate, as large as the saved one.
        public static Land MakeLand(WorldSettings s, Land saved, PlateSettings p, Action<float, string> progress, CancellationToken stop)
        {
            if (s.seed == 0) return Sized(saved ?? throw new ArgumentException("The saved land of the chosen world is missing (Config/WorldLab/Land.bytes)."), s.worldSize);
            return Sized(Continents.Make(s.seed, saved?.size ?? new Size(1200, 672), saved?.cell ?? kLandCell, p, progress, stop), s.worldSize);
        }

        // The same land with all distances k times as long. Heights follow by the root of it: half the size has mountains 0.7 as high, a little steeper.
        public static Land Sized(Land l, float k)
        {
            if (k == 1f) return l; float up = (float)Math.Sqrt(k); var h = (float[])l.height.Clone(); for (int i = 0; i < h.Length; i++) h[i] *= up;
            return new Land { size = l.size, cell = l.cell * k, scale = l.scale * k, tall = l.tall * up, height = h, rain = l.rain, temperature = l.temperature, volcanism = l.volcanism, noiseHeat = l.noiseHeat, noiseRain = l.noiseRain, noisePressure = l.noisePressure, plate = l.plate };
        }

        // Everything from the land on. Runs on the calling thread and its row threads; touches nothing but its arguments.
        public static BuildResult Build(Land land, WorldSettings s, Action<float, string> progress, CancellationToken stop)
        {
            var clock = Stopwatch.StartNew(); void Tell(float f, string t) { stop.ThrowIfCancellationRequested(); progress?.Invoke(f, t); }
            var w = Erosion.Run(land, s, (f, t) => progress?.Invoke(0.8f * f, t), stop);
            Tell(0.80f, "Rivers wander"); Meanders.Carve(w, s); Tell(0.81f, "Valley floors"); Shape.Floors(w, s);
            if (s.ice > 0f || s.lakes > 0) { Tell(0.82f, "Glaciers and lakes"); Ice.Carve(w, s); Lakes.Carve(w, s); }
            Tell(0.86f, "Deltas and sand"); Shape.Deltas(w, s);
            Tell(0.90f, "Water map"); var r = new BuildResult { world = w, water = Water.Make(w, s) }; r.problems = Water.Check(w, r.water);
            Tell(0.94f, "Climate"); r.climate = Climate.Run(land, w);
            Tell(0.98f, "Measuring"); Mix(w, r); r.seconds = clock.Elapsed.TotalSeconds; return r;
        }

        // By the height range within about 1 km: under 40 m plains, to 150 m hills, above mountains (flat.py)
        static void Mix(World w, BuildResult r)
        {
            int n = w.size.N, window = Math.Max(3, (int)(1050f / w.cell) | 1); var low = new float[n]; for (int i = 0; i < n; i++) low[i] = -Math.Max(w.height[i], 0f); low = Grid.MaxFilter(low, w.size, window); var hi = Grid.MaxFilter(w.height, w.size, window);
            long land = 0, plain = 0, hill = 0; for (int i = 0; i < n; i++) if (w.height[i] > 0f) { land++; float d = hi[i] + low[i]; if (d < 40f) plain++; else if (d < 150f) hill++; }
            if (land == 0) { r.plains = 1f; return; } r.plains = (float)plain / land; r.hills = (float)hill / land; r.mountains = 1f - r.plains - r.hills;
        }
    }
}

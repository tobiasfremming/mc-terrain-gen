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
        // Everything from the land on. Runs on the calling thread and its row threads; touches nothing but its arguments.
        public static BuildResult Build(Land land, WorldSettings s, Action<float, string> progress, CancellationToken stop)
        {
            var clock = Stopwatch.StartNew(); void Tell(float f, string t) { stop.ThrowIfCancellationRequested(); progress?.Invoke(f, t); }
            var w = Erosion.Run(land, s, (f, t) => progress?.Invoke(0.8f * f, t), stop);
            Tell(0.80f, "Valley floors"); Shape.Floors(w, s);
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

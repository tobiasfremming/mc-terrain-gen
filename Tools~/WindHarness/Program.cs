using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;

public static class Program
{
    public static int Main(string[] a)
    {
        string cmd = a.Length > 0 ? a[0] : "test";
        double D(int i, double v) => a.Length > i ? double.Parse(a[i], System.Globalization.CultureInfo.InvariantCulture) : v;
        return cmd switch
        {
            "maps" => Maps(a.Length > 1 ? a[1] : "out"),
            "climate" => Climate.Check(a[1], a[2], (int)D(3, 3), (int)D(4, 48)),
            "weather" => Climate.Pictures(a[1], a[2], (int)D(3, 1), D(4, 12.0), D(5, 3), (int)D(6, 8)),
            "speed" => Climate.Speed(a[1]),
            _ => Tests(a.Skip(1).ToArray()),
        };
    }

    static int Tests(string[] filter)
    {
        int fail = 0, pass = 0;
        var all = (from t in typeof(Program).Assembly.GetTypes() where t.Name.EndsWith("Tests")
                   from m in t.GetMethods() where m.GetCustomAttribute<TestAttribute>() != null
                   where filter.Length == 0 || filter.Any(f => (t.Name + "." + m.Name).Contains(f)) select (t, m)).ToArray();
        // every test makes its own model: they run side by side, on at most six cores
        System.Threading.Tasks.Parallel.ForEach(all, new System.Threading.Tasks.ParallelOptions { MaxDegreeOfParallelism = Math.Min(6, Environment.ProcessorCount) }, q =>
        {
            var sw = Stopwatch.StartNew(); string line;
            try { q.m.Invoke(Activator.CreateInstance(q.t), null); System.Threading.Interlocked.Increment(ref pass); line = $"PASS {q.m.Name} ({sw.ElapsedMilliseconds} ms)"; }
            catch (TargetInvocationException e) { System.Threading.Interlocked.Increment(ref fail); line = $"FAIL {q.m.Name}: {e.InnerException.GetType().Name} {e.InnerException.Message}\n{(e.InnerException is AssertionException ? "" : e.InnerException.StackTrace)}"; }
            Console.WriteLine(line);
        });
        Console.WriteLine($"{pass} passed, {fail} failed");
        return fail;
    }

    sealed class Hills : IWindTerrain
    {
        public float Height(double x, double z, float f)
        {
            double r = 0, a = 180, s = 1900;
            for (int o = 0; o < 4; o++) { double v = Math.Sin(x / s * 6.28 + 1.7 * Math.Sin(z / s * 4.1 + o)) * Math.Cos(z / s * 6.28 + 1.3 * Math.Sin(x / s * 5.3 - o)); r += a * (1 - Math.Abs(v) * 2); a *= 0.45; s *= 0.47; }
            return (float)r + 100f;
        }
    }

    // Raw float dumps + timings; wind_harness.py draws them.
    static int Maps(string dir)
    {
        Directory.CreateDirectory(dir);
        var sw = Stopwatch.StartNew();
        double Ms() { double v = sw.Elapsed.TotalMilliseconds; sw.Restart(); return v; }
        var map = DomainPort.Make();
        Console.WriteLine($"stand-in World Domain {Ms():F0} ms");
        var p = new WindParams();
        var m = new WindModel(map, p, new Hills());
        Console.WriteLine($"model (world solve) {Ms():F0} ms");
        var s = m.NewState();
        double t0 = p.DaySeconds * (12 + 14.0 / 24);
        for (int k = 0; k < 20; k++) m.world.Evaluate(t0 + k, s);
        Console.WriteLine($"world evaluate {Ms() / 20:F2} ms");
        // a mountainous land spot at mid latitude
        double bx = 0, bz = 0; float best = 0;
        for (int j = 0; j < 60; j++) for (int i = 0; i < 100; i++)
        {
            double x = (0.1 + 0.8 * i / 100.0) * m.frame.WidthM, z = (0.6 + 0.25 * j / 60.0) * m.frame.HeightM;
            float e = m.MapElevation(x, z), d = Mathf.Abs(m.CoastDistance(x, z));
            float score = e > 100 && e < 1200 && d < 20000 ? Mathf.Abs(m.MapElevation(x + 4000, z) - m.MapElevation(x - 4000, z)) : 0;
            if (score > best) { best = score; bx = x; bz = z; }
        }
        Console.WriteLine($"spot {bx / 1000:F0}, {bz / 1000:F0} km, elevation {m.MapElevation(bx, bz):F0} m");
        for (int k = 0; k < 6; k++) { m.world.Evaluate(t0 + k * 600, s); Dump(dir, $"world{k}", m, s, WindLayer.Region, 0, 0, m.frame.WidthM / 320, 320, 180, true); }
        Console.WriteLine($"6 world maps {Ms():F0} ms");
        m.world.Evaluate(t0, s);
        Ms(); m.Sample(s, bx, bz, 2f, true, WindTerms.All, WindLayer.Region); Console.WriteLine($"4 region tiles {Ms():F0} ms");
        m.Sample(s, bx, bz, 2f); Console.WriteLine($"4 local tiles {Ms():F0} ms");
        m.LongTermWind(bx, bz); Console.WriteLine($"4 local exposures {Ms():F0} ms");
        Dump(dir, "region", m, s, WindLayer.Region, bx - 16000, bz - 16000, 200, 160, 160);
        Ms(); var g = new WindSample[128 * 128]; 
        var grid = new WindGrid(m, WindLayer.Local, bx - 2048, bz - 2048, 32, 128, 128); Console.WriteLine($"local grid, window moved {Ms():F0} ms");
        for (int k = 0; k < 10; k++) grid.Compose(s, 2f, g);
        Console.WriteLine($"local grid 128 x 128 {Ms() / 10:F1} ms");
        Dump(dir, "local", m, s, WindLayer.Local, bx - 2000, bz - 2000, 20, 200, 200);

        // speed near the ground over land and time, for calibration
        var v = new System.Collections.Generic.List<float>();
        for (int k = 0; k < 24; k++)
        {
            m.world.Evaluate(k * 3137.0, s);
            for (int j = 0; j < 40; j++) for (int i = 0; i < 70; i++)
            {
                double x = (i + 0.5) / 70 * m.frame.WidthM, z = (j + 0.5) / 40 * m.frame.HeightM;
                if (m.MapElevation(x, z) < 20) continue;
                v.Add(m.Sample(s, x, z, 2f, false, WindTerms.All, WindLayer.Region).Speed);
            }
        }
        v.Sort();
        Console.WriteLine("land wind at 2 m before local terrain, percentiles 5/25/50/75/95/99/max: " + string.Join(" / ", new[] { .05, .25, .5, .75, .95, .99, 1 }.Select(q => v[(int)(q * (v.Count - 1))].ToString("F1"))));
        return 0;
    }

    static void Dump(string dir, string name, WindModel m, WindWorldState s, WindLayer deep, double x0, double z0, double cell, int nx, int nz, bool worldOnly = false)
    {
        using var w = new BinaryWriter(File.Create(Path.Combine(dir, name + ".bin")));
        w.Write(nx); w.Write(nz);
        for (int j = 0; j < nz; j++)
            for (int i = 0; i < nx; i++)
            {
                double x = x0 + (i + 0.5) * cell, z = z0 + (j + 0.5) * cell;
                var q = m.Sample(s, x, z, 2f, !worldOnly, WindTerms.All, deep);
                var v = worldOnly ? q.world : q.Horizontal;
                float ground = deep == WindLayer.Local ? m.Ground(x, z, 0f) : m.MapElevation(x, z);
                Vector2 e = deep == WindLayer.Local ? m.LongTermWind(x, z) : default;
                foreach (float f in new[] { v.x, v.y, q.pressure, q.storm, ground, q.shelter, q.valley.magnitude, q.velocity.y, q.turbulence, q.roughness, e.x, e.y }) w.Write(f);
            }
    }
}

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using UnityEngine;

// The weather's climate check and maps, on the project's own world map where there is one.
public static class Climate
{
    public static WindMapData Map(string root)
    {
        string f = Path.Combine(root, "Config", "WindSystem", "WorldMap.bytes");
        var m = File.Exists(f) ? WindMapData.FromBytes(File.ReadAllBytes(f)) : null;
        Console.WriteLine(m != null ? "world: Config/WindSystem/WorldMap.bytes" : "world: the stand-in");
        return m ?? DomainPort.Make();
    }

    static readonly string[] zones = { "sea", "desert", "dry land", "temperate", "wet coast", "wet tropics", "cold land", "mountains" };
    static int Zone(in WeatherClimate.Cell k, float lat, float coastKm)
    {
        if (k.land < 0.5f) return 0;
        float t = k.warm - 0.0065f * k.height;
        if (k.height > 1800f) return 7;
        if (k.rainfall < 0.17f && t > 0f) return 1;
        if (t < 0f) return 6;
        if (k.rainfall > 0.5f && lat < 0.3f) return 5;
        if (k.rainfall > 0.5f && coastKm < 25f) return 4;
        return k.rainfall < 0.28f ? 2 : 3;
    }

    // args: seeds, days
    public static int Check(string root, string dir, int seeds, int days)
    {
        Directory.CreateDirectory(dir); var map = Map(root);
        var rows = new List<double[]>[zones.Length]; for (int z = 0; z < rows.Length; z++) rows[z] = new List<double[]>();
        double[] rainBy = null, target = null; bool[] landBy = null; int W = 0, H = 0; double sumU = 0, sumU2 = 0; long nU = 0; var hourly = new double[24]; var gate = new object();
        var dustT = new List<double[]>[4]; for (int z = 0; z < 4; z++) dustT[z] = new List<double[]>(); double[] wetHours = null, thunderHours = null, clearHours = null; float[] coastBy = null; bool[] warmBy = null;
        System.Threading.Tasks.Parallel.For(1, seeds + 1, seed =>
        {
            var p = new WindParams { seed = seed }; var m = new WindModel(map, p); var sim = new WeatherSim(m); int w = m.world.w, h = m.world.h, n = w * h;
            var o = new WeatherMap(w, h); double su = 0, su2 = 0; long nu = 0; var clim = m.weather; var uc = new double[n]; var us = new double[n];
            if (seed == 1)
            {
                double[] first = new double[6]; int land = clim.cells.Count(q => q.land > 0.5f);
                for (int s = 0; s < 32; s++)
                {
                    sim.Start(p.DaySeconds * (3.4 + s * 7.37), o);
                    for (int c = 0; c < n; c++) if (clim.cells[c].land > 0.5f) first[(int)WeatherRules.Kind(o.cover[c], o.rain[c], WeatherRules.SnowShare(o.temperature[c] - 0.0065f * clim.cells[c].height), o.thunder[c], o.fog[c])] += 1.0 / land / 32;
                }
                Console.WriteLine("land right after a start (32 starts), clear cloudy rain thunder snow fog: " + string.Join(" ", first.Select(x => x.ToString("P1"))));
            }
            sim.Start(p.DaySeconds * 100, o); var du = new double[n, 6]; var inDust = new bool[n]; var speeds = new List<float>(); var st0 = m.NewState();
            sim.unrest = (c, u) => { uc[c] += u; us[c] += u * u; if (clim.cells[c].land > 0.5f) { su += u; su2 += u * u; nu++; } };
            int steps = (int)(days * p.DaySeconds / sim.step); double hours = sim.step / p.DaySeconds * 24.0;
            var kinds = new int[n, 6]; var mm = new double[n]; var spell = new int[n]; var dry = new int[n]; var wetMost = new int[n]; var dryMost = new int[n]; var wetN = new int[n]; var wetSum = new int[n];
            var aft = new int[n]; var run = new int[n]; var lastKind = new int[n]; var seen = new int[n]; var win = new int[n]; var good = new int[n]; var seen6 = new int[n]; var win6 = 0; var good6 = new int[n]; var hr = new double[24]; var inHour = new int[24]; var rainy = new int[n]; var snowMost = new float[n]; var thunderToday = new bool[n]; var thunderDays = new int[n]; int today = -1;
            int window = (int)(4 * p.DaySeconds / sim.step), window6 = (int)(6 * p.DaySeconds / sim.step);
            for (int s = 0; s < steps; s++)
            {
                while (!sim.Work(o)) { }
                double hour = o.time / p.DaySeconds * 24.0 % 24.0; bool noon = hour >= 12 && hour < 20; inHour[(int)hour]++; int day = (int)Math.Floor(o.time / p.DaySeconds - 0.25);     // from six to six
                if (day != today) { today = day; Array.Clear(thunderToday, 0, n); }
                for (int c = 0; c < n; c++)
                {
                    if (clim.cells[c].dusty > 0.3f)
                    {
                        float d = o.dust[c]; if (d > 0.1f) du[c, 0]++; if (d > 0.5f) du[c, 1]++;
                        if (!inDust[c] && d > 0.3f) { inDust[c] = true; if (o.gust[c] > 0.15f) du[c, 3]++; else du[c, 2]++; } else if (d < 0.15f) inDust[c] = false;
                        if (inDust[c]) du[c, 4]++; du[c, 5] = Math.Max(du[c, 5], d);
                    }
                    float share = WeatherRules.SnowShare(o.temperature[c] - 0.0065f * clim.cells[c].height), r = o.rain[c];
                    int k = (int)WeatherRules.Kind(o.cover[c], r, share, o.thunder[c], o.fog[c]);
                    kinds[c, k]++; mm[c] += WeatherRules.Millimetres(r) * hours; if (r > 0.08f) rainy[c]++;
                    if (r > 0.08f) { spell[c]++; if (dry[c] > 0) { dryMost[c] = Math.Max(dryMost[c], dry[c]); dry[c] = 0; } }
                    else { dry[c]++; if (spell[c] > 0) { wetMost[c] = Math.Max(wetMost[c], spell[c]); wetSum[c] += spell[c]; wetN[c]++; spell[c] = 0; } }
                    if (o.thunder[c] > 0.25f) { if (!thunderToday[c]) { thunderToday[c] = true; thunderDays[c]++; } if (noon) aft[c]++; if (clim.cells[c].land > 0.5f) hr[(int)hour]++; }
                    run[c] = k == lastKind[c] ? run[c] + 1 : 1; lastKind[c] = k; if (run[c] == 2) { seen[c] |= 1 << k; seen6[c] |= 1 << k; }
                    snowMost[c] = Math.Max(snowMost[c], o.snow[c]);
                }
                if ((s + 1) % window6 == 0) { win6++; for (int c = 0; c < n; c++) { if (System.Numerics.BitOperations.PopCount((uint)seen6[c]) >= 3) good6[c]++; seen6[c] = 0; } }
                if ((s + 1) % window == 0) for (int c = 0; c < n; c++) { win[c]++; if (System.Numerics.BitOperations.PopCount((uint)seen[c]) >= 3) good[c]++; seen[c] = 0; }
            }
            var lc = Enumerable.Range(0, n).Where(c => clim.cells[c].land > 0.5f).ToArray(); var means = lc.Select(c => uc[c] / steps).ToArray();
            var quarter = lc.Select(c => us[c] / steps - uc[c] / steps * uc[c] / steps).ToArray();
            lock (gate)
            {
                for (int c = 0; c < n; c++)
                {
                    float q = clim.cells[c].dusty; if (q <= 0.3f) continue; bool frozen = clim.cells[c].warm - 0.0065f * clim.cells[c].height < 0f; double years = days / 48.0, ev = du[c, 2] + du[c, 3];
                    dustT[frozen ? 3 : q > 0.95f ? 0 : q > 0.6f ? 1 : 2].Add(new[] { du[c, 0] / steps, du[c, 1] / steps, du[c, 2] / years, du[c, 3] / years, ev > 0 ? du[c, 4] / ev * hours : 0, du[c, 5], thunderDays[c] / years });
                }
                Console.WriteLine($"seed {seed}: unrest per place: mean spreads {Math.Sqrt(means.Average(x => x * x) - Math.Pow(means.Average(), 2)):F2} from place to place, {Math.Sqrt(quarter.Average()):F2} in time");
                W = w; H = h; rainBy ??= new double[n]; target ??= new double[n]; landBy ??= new bool[n]; wetHours ??= new double[n]; thunderHours ??= new double[n]; clearHours ??= new double[n]; coastBy ??= new float[n]; warmBy ??= new bool[n];
                sumU += su; sumU2 += su2; nU += nu; for (int i = 0; i < 24; i++) hourly[i] += hr[i] / Math.Max(1, inHour[i]);     // some hours have three steps, some two
                for (int c = 0; c < n; c++)
                {
                    ref readonly var k = ref clim.cells[c]; float lat = Mathf.Abs(((c / w) + 0.5f) / h * 2f - 1f), coast = Mathf.Abs(m.CoastDistance((c % w + 0.5) / w * m.frame.WidthM, (c / w + 0.5) / h * m.frame.HeightM)) * 0.001f;
                    double st = steps, thunder = kinds[c, 3]; coastBy[c] = k.land > 0.5f ? coast : -coast; warmBy[c] = k.warm > 14f && k.rainfall > 0.3f;
                    rainBy[c] += mm[c] / seeds; target[c] = k.rainfall; landBy[c] = k.land > 0.5f; wetHours[c] += rainy[c] / st / seeds; thunderHours[c] += thunder / st / seeds; clearHours[c] += kinds[c, 0] / st / seeds;
                    rows[Zone(k, lat, coast)].Add(new[] { kinds[c, 0] / st, kinds[c, 1] / st, kinds[c, 2] / st, thunder / st, kinds[c, 4] / st, kinds[c, 5] / st, mm[c] * 48.0 / days,
                        Math.Max(wetMost[c], spell[c]) * hours, wetN[c] == 0 ? 0 : wetSum[c] * hours / wetN[c], Math.Max(dryMost[c], dry[c]) * hours / 24, aft[c], thunder, win[c] == 0 ? 0 : good[c] / (double)win[c], snowMost[c], wetN[c] / (double)days, win6 == 0 ? 0 : good6[c] / (double)win6, thunderDays[c] / (double)days });
                }
            }
        });
        double mean = sumU / nU, sd = Math.Sqrt(sumU2 / nU - mean * mean);
        Console.WriteLine($"{seeds} seeds x {days} days. Unrest over land: mean {mean:F3}, spread {sd:F3} (should be 0 and 1)");
        Console.WriteLine("| | share of the map | clear | cloudy | rain | thunder | snow | fog | rain a year, mm | longest rain, h (95 %) | a rain lasts, h | rains a day | longest dry, days (median) | thunder 12-20 h | 3 kinds within 4 days | within 6 | deepest snow, cm | days with thunder |");
        Console.WriteLine("|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|");
        double all = rows.Sum(r => r.Count);
        for (int z = 0; z < zones.Length; z++)
        {
            var r = rows[z]; if (r.Count == 0) continue;
            double A(int i) => r.Average(q => q[i]); double Q(int i, double f) { var v = r.Select(q => q[i]).OrderBy(x => x).ToArray(); return v[(int)(f * (v.Length - 1))]; }
            double th = r.Sum(q => q[11]);
            Console.WriteLine($"| {zones[z]} | {r.Count / all:P0} | {A(0):P0} | {A(1):P0} | {A(2):P1} | {A(3):P1} | {A(4):P1} | {A(5):P1} | {A(6):F0} | {Q(7, 0.95):F0} | {A(8):F1} | {A(14):F2} | {Q(9, 0.5):F1} | {(th > 0 ? r.Sum(q => q[10]) / th : 0):P0} | {A(12):P0} | {A(15):P0} | {Q(13, 0.5):F0} | {A(16):P0} |");
        }
        var land = Enumerable.Range(0, W * H).Where(c => landBy[c]).ToArray();
        Console.WriteLine($"land, yearly rain against World Domain's precipitation: correlation {Corr(land.Select(c => rainBy[c]).ToArray(), land.Select(c => target[c]).ToArray()):F2}; hours of rain against the odds: correlation {Corr(land.Select(c => wetHours[c]).ToArray(), land.Select(c => (double)WeatherClimate.WetShare((float)target[c])).ToArray()):F2}, mean {land.Average(c => wetHours[c]):P1} for {land.Average(c => WeatherClimate.WetShare((float)target[c])):P1}");
        var lr = rows.Skip(1).SelectMany(x => x).ToArray(); Console.WriteLine("land over the year, the same: " + string.Join(" ", Enumerable.Range(0, 6).Select(i => lr.Average(q => q[i]).ToString("P1"))));
        foreach (var (lo, hi) in new[] { (0.0, .15), (.15, .25), (.25, .35), (.35, .5), (.5, .65), (.65, 1.0) })
        {
            var q = land.Where(c => target[c] >= lo && target[c] < hi).ToArray(); if (q.Length == 0) continue;
            Console.WriteLine($"  P {lo:F2}-{hi:F2}: rain hours {q.Average(c => wetHours[c]):P1} (odds {q.Average(c => WeatherClimate.WetShare((float)target[c])):P1}), clear {q.Average(c => clearHours[c]):P0} (odds {q.Average(c => WeatherClimate.ClearShare((float)target[c])):P0}), {q.Average(c => rainBy[c]):F0} mm, spread {Math.Sqrt(q.Average(c => rainBy[c] * rainBy[c]) - Math.Pow(q.Average(c => rainBy[c]), 2)):F0}");
        }
        var km = Enumerable.Range(0, W * H).Select(c => coastBy[c]).ToArray();
        Console.WriteLine("thunder, share of hours, by km from the coast (sea < 0), warm places only: " + string.Join("  ", new[] { (-99, -40), (-40, -20), (-20, -10), (-10, -5), (-5, 0), (0, 5), (5, 10), (10, 20), (20, 40), (40, 99) }.Select(b =>
        { var q = Enumerable.Range(0, W * H).Where(c => warmBy[c] && km[c] >= b.Item1 && km[c] < b.Item2).ToArray(); return $"{b.Item1}..{b.Item2}: {(q.Length == 0 ? 0 : q.Average(c => thunderHours[c])):P1}"; })));
        Console.WriteLine("| dust | places | hours with haze | hours in a storm | wide blows a game year | haboobs a game year | a storm lasts, h | worst | days with thunder a year |");
        for (int z = 0; z < 4; z++) if (dustT[z].Count > 0) Console.WriteLine($"| {new[] { "bare", "half bare", "its edge", "frozen" }[z]} | {dustT[z].Count / seeds} | " + string.Join(" | ", Enumerable.Range(0, 7).Select(i => dustT[z].Average(q => q[i]).ToString(i < 2 ? "P1" : "F2"))) + $" | haboobs in the places with most (5 %): {dustT[z].Select(q => q[3]).OrderBy(q => q).ElementAt((int)(0.95 * (dustT[z].Count - 1))):F1}");
        double ht = hourly.Sum(); Console.WriteLine("thunder over land by hour, %: " + string.Join(" ", hourly.Select(x => (100 * x / ht).ToString("F0"))));
        using var f = new BinaryWriter(File.Create(Path.Combine(dir, "climate.bin"))); f.Write(W); f.Write(H); f.Write(5);
        foreach (var a in new[] { target, rainBy, wetHours, clearHours, thunderHours }) foreach (double v in a) f.Write((float)v);
        return 0;
    }

    static double Corr(double[] a, double[] b)
    {
        double ma = a.Average(), mb = b.Average(), ab = 0, aa = 0, bb = 0;
        for (int i = 0; i < a.Length; i++) { ab += (a[i] - ma) * (b[i] - mb); aa += (a[i] - ma) * (a[i] - ma); bb += (b[i] - mb) * (b[i] - mb); }
        return ab / Math.Sqrt(aa * bb);
    }

    // Maps every 'every' hours from a day of the year, all fields, for the pictures. One line of a temperate place over eight days as well.
    public static int Pictures(string root, string dir, int seed, double day, double every, int count)
    {
        Directory.CreateDirectory(dir); var map = Map(root); var p = new WindParams { seed = seed }; var m = new WindModel(map, p); var run = new WeatherRun(m); var s = m.NewState();
        int w = m.world.w, h = m.world.h; var o = new WeatherMap(w, h); double hourS = p.DaySeconds / 24.0;
        using (var f = new BinaryWriter(File.Create(Path.Combine(dir, "weather.bin"))))
        {
            f.Write(w); f.Write(h); f.Write(count); f.Write(14);
            for (int k = 0; k < count; k++)
            {
                double t = day * p.DaySeconds + k * every * hourS; run.Advance(t, o); m.world.Evaluate(t, s); f.Write((float)(t / hourS % 24.0));
                foreach (var a in new[] { o.temperature, o.humidity, o.moisture, o.cover, o.rain, o.thunder, o.fog, o.snow, o.wet, o.front, o.instability, s.pressure }) foreach (float v in a) f.Write(v);
                foreach (var v in s.wind) f.Write(v.x); foreach (var v in s.wind) f.Write(v.y);
            }
            foreach (var c in m.weather.cells) f.Write(c.land); foreach (var c in m.weather.cells) f.Write(c.height);
        }
        // places through eight days
        var places = new List<(string, int)>();
        foreach (int zone in new[] { 1, 3, 4, 5, 6 })
            for (int tries = 0, best = -1; tries < 20000 && best < 0; tries++)
            {
                int c = (int)(WindWorldLayer.Hash(77, tries, zone, 0) * w * h); float lat = Mathf.Abs(((c / w) + 0.5f) / h * 2f - 1f), coast = Mathf.Abs(m.CoastDistance((c % w + 0.5) / w * m.frame.WidthM, (c / w + 0.5) / h * m.frame.HeightM)) * 0.001f;
                if (m.weather.cells[c].land > 0.95f && Zone(m.weather.cells[c], lat, coast) == zone) { best = c; places.Add((zones[zone], c)); }
            }
        var sim = new WeatherSim(m); sim.Start(day * p.DaySeconds, o);
        using var g = new StreamWriter(Path.Combine(dir, "places.csv")); g.WriteLine("place,day,temp,humidity,cover,rain,thunder,fog,snow,wet,pressure");
        for (int k = 0; k < 8 * 24 * 60 * 60 / (sim.step / hourS * 3600); k++)
        {
            while (!sim.Work(o)) { }
            foreach (var (name, c) in places) g.WriteLine(FormattableString.Invariant($"{name},{o.time / p.DaySeconds:F3},{o.temperature[c] - 0.0065f * m.weather.cells[c].height:F2},{o.humidity[c]:F3},{o.cover[c]:F3},{o.rain[c]:F3},{o.thunder[c]:F3},{o.fog[c]:F3},{o.snow[c]:F1},{o.wet[c]:F2},0"));
        }
        return 0;
    }

    // ms of the thread per update of a 1 s tick, and of a start.
    public static int Speed(string root)
    {
        var map = Map(root); var p = new WindParams(); var sw = Stopwatch.StartNew(); var m = new WindModel(map, p); _ = m.weather; m.SeasonWind(0); Console.WriteLine($"model and climate {sw.Elapsed.TotalMilliseconds:F0} ms");
        var sim = new WeatherSim(m); var o = new WeatherMap(m.world.w, m.world.h); sim.Start(1e5, o);
        var part = new double[WeatherSim.Pieces]; for (int k = 0; k < 100; k++) for (int q = 0; q < part.Length; q++) { sw.Restart(); sim.Work(o); part[q] += sw.Elapsed.TotalMilliseconds / 100; }
        Console.WriteLine("pieces of a step, ms: " + string.Join(" ", part.Select(x => x.ToString("F2"))));
        var run = new WeatherRun(m); sw.Restart(); run.Advance(1e5, o); Console.WriteLine($"first weather after a jump {sw.Elapsed.TotalMilliseconds:F0} ms");
        foreach (double speed in new[] { 1.0, 8.0 })
        {
            var ms = new List<double>(); for (int k = 1; k <= 400; k++) { sw.Restart(); run.Advance(1e5 + (speed > 1 ? 400 : 0) + k * speed, o); ms.Add(sw.Elapsed.TotalMilliseconds); }
            ms.Sort(); Console.WriteLine($"clock x{speed}: median {ms[200]:F2}, 95 % {ms[380]:F2}, worst {ms[399]:F2} ms an update");
        }
        var s = m.NewState(); sw.Restart(); for (int k = 0; k < 50; k++) m.world.Evaluate(1e5 + k, s); Console.WriteLine($"world wind {sw.Elapsed.TotalMilliseconds / 50:F2} ms");
        sw.Restart(); for (int k = 0; k < 50; k++) m.world.Evaluate(1e5 + k, s, WindTerms.All & ~WindTerms.Weather); Console.WriteLine($"  without its moving systems {sw.Elapsed.TotalMilliseconds / 50:F2} ms");
        return 0;
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using WorldBuild;

static class ShapeTests
{
    static World _w; public static World Shaped() { if (_w == null) { _w = Erosion.Run(ErosionTests.Crop(), ErosionTests.Coarse(), null, default); Shape.Floors(_w, ErosionTests.Coarse()); Shape.Deltas(_w, ErosionTests.Coarse()); } return _w; }

    public static void FloorsMatch()
    {
        var z = Check.Golden("e_z", out var s); var o = Check.Golden("e_outlet", out _).Select(v => v > 0.5f).ToArray(); var w = new World { size = s, cell = 300f, height = z, flow = Check.Golden("e_flow", out _), canyon = Check.Golden("e_can", out _), dolomite = Check.Golden("e_dol", out _), outlet = o };
        Shape.Floors(w, ErosionTests.Coarse()); var g = Check.Golden("e_floors", out _); for (int i = 0; i < s.N; i++) Check.True(Math.Abs(g[i] - w.height[i]) <= 0.5f, $"at {i}: want {g[i]}, got {w.height[i]}");
    }
    public static void AsManyDeltasOfTheSameSize()
    {
        var info = Check.Golden("e_deltas", out var s); double want = Enumerable.Range(0, s.H).Sum(k => (double)info[k * 3 + 2]), got = Shaped().delta.Count(d => d) * 0.09; Check.True(Math.Abs(got - want) <= 0.1 * want + 1, $"{s.H} deltas, want {want:0.0} km2, got {got:0.0}");
    }
    public static void ChannelsReachOpenWater() => Reach(Shaped());
    static void Reach(World w)
    {
        Check.True(w.channel.Any(c => c), "no channel at all"); var seen = new bool[w.size.N]; var stack = new Stack<int>(); int W = w.size.W, H = w.size.H;
        for (int i = 0; i < w.size.N; i++) if (w.height[i] <= 0f && !w.channel[i]) { seen[i] = true; stack.Push(i); }
        while (stack.Count > 0) { int i = stack.Pop(), x = i % W, y = i / W; for (int b = Math.Max(y - 1, 0); b <= Math.Min(y + 1, H - 1); b++) for (int a = Math.Max(x - 1, 0); a <= Math.Min(x + 1, W - 1); a++) { int j = b * W + a; if (w.channel[j] && !seen[j]) { seen[j] = true; stack.Push(j); } } }
        for (int i = 0; i < w.size.N; i++) if (w.channel[i]) { Check.True(seen[i], $"channel {i} is cut off from the sea"); Check.True(w.height[i] < -1f && w.height[i] >= -1.51f, "a channel lies at -1.5 m"); }
    }
    public static void SandIsAShare() { Check.True(Shaped().sand.All(v => v >= 0f && v <= 1f) && Shaped().sand.Any(v => v > 0.9f), "sand 0..1, some of it full"); }
    public static void DeltaAtTheMapEdge() => Reach(Plain(72));
    // a plain that falls to the east; its one big river ends at the column `coast` of 80
    public static World Plain(int coast)
    {
        var s = new Size(80, 60); var w = new World { size = s, cell = 300f, height = new float[s.N], flow = new float[s.N], sediment = new float[s.N], canyon = new float[s.N], dolomite = new float[s.N], sand = new float[s.N], seaBed = new float[s.N], filled = new float[s.N], receiver = new int[s.N], order = new int[s.N], outlet = new bool[s.N], delta = new bool[s.N], channel = new bool[s.N] };
        for (int i = 0; i < s.N; i++) { int x = i % 80, y = i / 80; bool o = x >= coast || x == 0 || y == 0 || y == 59; w.outlet[i] = o; w.seaBed[i] = o ? -20f : 50f; w.height[i] = o ? 0f : 81 - x; w.receiver[i] = o ? -1 : i + 1; w.flow[i] = y == 2 && !o ? 9e7f : 1e5f; w.sediment[i] = w.flow[i]; }
        Shape.Floors(w, ErosionTests.Coarse()); Shape.Deltas(w, ErosionTests.Coarse()); return w;
    }
}

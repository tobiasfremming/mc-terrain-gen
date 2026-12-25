using System; using System.Diagnostics; using System.IO; using System.Linq; using LSystems; using UnityEngine;
// Every preset (or argv[1], comma separated) through the real pipeline: compose, parse, 8 seeds rewritten (leftovers, NaN),
// argv[2] seeds built twice (same tree?), timed and dumped for plot.py. See run_treegen.py
static class P {
  static int Main(string[] a) {
    int bad = 0; string[] names = a[1] == "all" ? TreePresets.Names : a[1].Split(','); uint[] seeds = a[2].Split(',').Select(uint.Parse).ToArray();
    float wild = a.Length > 3 ? float.Parse(a[3], System.Globalization.CultureInfo.InvariantCulture) : -1f; float age = a.Length > 4 ? float.Parse(a[4], System.Globalization.CultureInfo.InvariantCulture) : -1f;
    int mixes = 0;   // every part with every other, at both ends of the character sliders
    foreach (TreeTrunk t in Enum.GetValues(typeof(TreeTrunk))) foreach (TreeLayout l in Enum.GetValues(typeof(TreeLayout))) foreach (TreeTwigs w in Enum.GetValues(typeof(TreeTwigs))) foreach (float x in new[] { 0f, 1f }) {
      var r = new TreeRecipe { trunk = t, layout = l, twigs = w, wildness = x, irregularity = x, age = 0.2f + 1.8f * x }; var rw = new LSystemRewriter(); mixes++;
      if (!LSystemParser.TryParse(TreeGrammar.Compose(r), out var g, out var errs)) { bad++; Console.WriteLine($"MIX {t} {l} {w} {x}: {errs[0]}"); continue; }
      var word = rw.Rewrite(g, g.DefaultIterations, 7u, 0u); int leftover = Enumerable.Range(0, word.Count).Count(i => char.IsLetter(word[i].Symbol) && word[i].Symbol != 'F' && word[i].Symbol != 'V');
      if (leftover > 0 || rw.Truncated) { bad++; Console.WriteLine($"MIX {t} {l} {w} {x}: {leftover} leftover, truncated {rw.Truncated}"); } }
    Console.WriteLine(mixes + " mixes of parts checked");
    foreach (string n in names) {
      bool today = n == "Today";   // the --species asset's own grammar and settings, to compare with
      TreeRecipe r = TreePresets.Get(n); if (wild >= 0) r.wildness = wild; if (age >= 0) r.age = age;
      string text = today ? File.ReadAllText(a[5]) : TreeGrammar.Compose(r); File.WriteAllText(Path.Combine(a[0], n + ".txt"), text);
      if (!LSystemParser.TryParse(text, out var g, out var errs)) { bad++; foreach (var e in errs) Console.WriteLine(n + " ERR " + e); continue; }
      int F = 0, V = 0; string left = ""; bool nan = false, cut = false;
      for (uint s = 1; s <= 8; s++) { var rw = new LSystemRewriter(); var w = rw.Rewrite(g, g.DefaultIterations, s, 0u); cut |= rw.Truncated; F = V = 0;
        for (int i = 0; i < w.Count; i++) { char c = w[i].Symbol; if (c == 'F') F++; else if (c == 'V') V++; else if (char.IsLetter(c) && left.IndexOf(c) < 0) left += c;
          for (int k = 0; k < w[i].ParamCount; k++) nan |= !float.IsFinite(w.GetParam(i, k)); } }
      if (left != "" || nan || cut) bad++;
      Console.WriteLine($"{n}: segments {F} foliage {V} left '{left}' nan {nan} truncated {cut}");
      var set = Species.Build(); if (!today) TreeGenerator.Tune(set, r);
      foreach (uint s in seeds) {
        var job = new ShrubBuild.BuildJob { grammar = g, iterations = g.DefaultIterations, settings = set, leafShape = Species.LeafShape, seed = s, name = n };
        var sw = Stopwatch.StartNew(); var d = ShrubBuild.BuildMaths(job); double ms = sw.Elapsed.TotalMilliseconds;
        bool same = s != seeds[0] || Sum(d) == Sum(ShrubBuild.BuildMaths(job)); if (!same) bad++;
        float minY = d.Leaves.Min(l => (d.Volumes[l.Volume].AttachPoint + l.localPos).y); if (minY < 0) bad++;
        Console.WriteLine($"  seed {s} H {d.Height:F1} W {d.Width:F1} leaves {d.Leaves.Length} cards {d.Cards.Length} bark tris {d.BarkGeometry.Indices.Length / 3} lowest leaf {minY:F1} same {same} build {ms:F0} ms");
        var b = new System.Text.StringBuilder();
        foreach (var x in d.Segments) { var p = x.Pivot; var q = x.End; b.AppendLine(FormattableString.Invariant($"S {p.x} {p.y} {p.z} {q.x} {q.y} {q.z} {x.axisRadius0.w} {x.level}")); }
        foreach (var l in d.Leaves) { var p = d.Volumes[l.Volume].AttachPoint + l.localPos; b.AppendLine(FormattableString.Invariant($"L {p.x} {p.y} {p.z}")); }
        foreach (var l in d.Cards) { var p = d.Volumes[l.Volume].AttachPoint + l.localPos; b.AppendLine(FormattableString.Invariant($"C {p.x} {p.y} {p.z}")); }
        using (var w = new BinaryWriter(File.Create(Path.Combine(a[0], "mesh_" + n + s + ".bin")))) {   // render.py
          var g3 = d.BarkGeometry; w.Write(g3.Positions.Length); w.Write(g3.Indices.Length); w.Write(d.Leaves.Length);
          void V3(Vector3 v) { w.Write(v.x); w.Write(v.y); w.Write(v.z); }
          foreach (var p in g3.Positions) V3(p); foreach (var p in g3.Normals) V3(p); foreach (var p in g3.Uv0) { w.Write(p.x); w.Write(p.y); } foreach (int i in g3.Indices) w.Write(i);
          foreach (var l in d.Leaves) { Vector3 t = ShrubPack.OctDecode(l.tipOct); var vol = d.Volumes[l.Volume]; V3(vol.AttachPoint + l.localPos); V3(t); V3(ShrubPack.DecodeNormal(t, (l.rollHash & 0xFFFFu) * 2f * Mathf.PI / 65535f)); V3(vol.Centre); w.Write(l.BladeLength); w.Write(set.leafCrownShade > 0f ? ShrubLeafShade.Read(l.rollHash) : 0.8f); } }
        File.WriteAllText(Path.Combine(a[0], "dump_" + n + s + ".txt"), b.ToString()); } }
    Console.WriteLine(bad == 0 ? "PASS" : "FAIL " + bad); return bad == 0 ? 0 : 1; }
  static double Sum(ShrubData d) { double h = 0; int i = 1; foreach (var p in d.BarkGeometry.Positions) h += (p.x + 3 * p.y + 7 * p.z) * (1 + i++ % 97); foreach (var l in d.Leaves) h += (l.localPos.x + 5 * l.localPos.y + 11 * l.localPos.z) * (1 + i++ % 89); return h; } }

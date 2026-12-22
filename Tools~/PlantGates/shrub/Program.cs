using System; using System.Collections.Generic; using System.Linq; using LSystems; using UnityEngine;
public static class Program {
  static int Main(string[] args) {
    string text = System.IO.File.ReadAllText(args[0]);
    if (!LSystemParser.TryParse(text, out var g, out var errs)) { foreach (var e in errs) Console.WriteLine("ERR " + e); return 1; }
    var s = Species.Build();
    uint[] vseeds = Species.VariantSeeds();
    var seeds = new List<uint>(); for (uint i = 1; i <= 8; i++) seeds.Add(i); foreach (uint v in vseeds) if (!seeds.Contains(v)) seeds.Add(v);
    Console.WriteLine("seed  rawH  fit  H    W    stems gSeg tSeg vols leaves bVerts bTris maxLvl maxDepth stray lean minY trunc  leafVolMin/Max");
    foreach (uint seed in seeds) {
      var rw = new LSystemRewriter(); var word = rw.Rewrite(g, Species.Iterations(g), seed, 0u);
      var skel = TurtleInterpreter.Build(word, ShrubBuild.Turtle);
      int stray = skel.Markers.Count(m => m.Symbol != 'V');
      float rawH = skel.Nodes.Max(n => n.Position.y);
      var d = ShrubBuild.BuildFromSkeleton(skel, s, seed, false);
      int stems = d.Segments.Count(x => x.parent < 0);
      var bg = d.BarkGeometry;
      Vector3 vc = Vector3.zero; foreach (var v in d.Volumes) vc += v.Centre; vc /= Math.Max(1, d.Volumes.Length);
      float lean = Mathf.Atan2(vc.z, vc.x) * Mathf.Rad2Deg; float leanM = new Vector2(vc.x, vc.z).magnitude;
      float minY = bg.Positions.Min(p => p.y);
      int lmin = d.Volumes.Min(v => v.leafCount), lmax = d.Volumes.Max(v => v.leafCount);
      Console.WriteLine($"{seed,4} {rawH,5:F2} {d.FitScale,4:F2} {d.Height,4:F2} {d.Width,4:F2} {stems,5} {d.GrammarSegmentCount,4} {d.Segments.Length,4} {d.Volumes.Length,4} {d.Leaves.Length,6} {bg.Positions.Length,6} {bg.Indices.Length/3,5} {d.MaxLevel,6} {d.DepthStart.Length-2,8} {stray,5} {lean,4:F0}/{leanM:F2} {minY,5:F2} {rw.Truncated} {lmin}/{lmax}  iters {rw.CompletedIterations}");
      Check(d, s, skel, seed);
      { var rw2 = new LSystemRewriter(); var sk2 = TurtleInterpreter.Build(rw2.Rewrite(g, Species.Iterations(g), seed, 0u), ShrubBuild.Turtle);
        var d2 = ShrubBuild.BuildFromSkeleton(sk2, s, seed, false);
        bool same = d.Segments.SequenceEqual(d2.Segments) && d.Leaves.SequenceEqual(d2.Leaves) && d.Parts.SequenceEqual(d2.Parts) && d.Volumes.SequenceEqual(d2.Volumes) && d.BarkGeometry.Positions.SequenceEqual(d2.BarkGeometry.Positions) && d.BarkGeometry.Indices.SequenceEqual(d2.BarkGeometry.Indices);
        Console.WriteLine("     deterministic " + same + "  bytes seg " + d.Segments.Length*80 + " leaves " + d.Leaves.Length*32 + " vols " + d.Volumes.Length*80 + " leafSize " + System.Runtime.InteropServices.Marshal.SizeOf<ShrubLeaf>() + "/" + System.Runtime.InteropServices.Marshal.SizeOf<ShrubSegment>() + "/" + System.Runtime.InteropServices.Marshal.SizeOf<ShrubLeafVolume>()); }
      Console.WriteLine("     digest " + Digest(d).ToString("X16"));
      TubeVerts(d);
      Habit(d);
      if (d.Parts.Length > 0) Parts(d, s);
      if (seed == vseeds[0]) TubeChecks(d, s);
      if (args.Length > 1) Dump(d, args[1] + "/dump_" + seed + ".txt");
    }
    return 0;
  }
  // Task 6: modelled bark vertices per pass, tubes (ShrubTubeCpu.PickBin at a 1080p, 60 deg camera, drops excluded; the
  // whole template counted, as the GPU runs it) vs the LOD mesh ShrubSystem would draw at that distance (10 / 24 m bands).
  static void TubeVerts(ShrubData d) {
    float pa = ShrubTubeCpu.PixelAngle(60f, 1080f);
    var sb = new System.Text.StringBuilder("     tVerts");
    foreach (float D in new[] { 5f, 15f, 30f }) {
      int verts = 0, used = 0, drop = 0; var bins = new int[3];
      for (int ti = 0; ti < d.Tubes.Length; ti++) { var tb = d.Tubes[ti];
        float r0 = d.Segments[tb.Segment(0)].axisRadius0.w;
        int bin = ShrubTubeCpu.PickBin(D, r0, pa, tb.Level, ShrubTubeCpu.PartHash(0u, ti), out bool dr);
        if (dr) { drop++; continue; }
        bins[bin]++; verts += ShrubTubeCpu.VerticesPerInstance(bin); used += ShrubTubeCpu.UsedVertices(bin, tb.Count); }
      var mg = D < 10f ? d.BarkGeometry : D < 24f ? d.BarkLodGeometry[0] : d.BarkLodGeometry[1];
      sb.Append($" | {D,2:F0} m tube {verts,6} (used {used,6}; bins {bins[0]}/{bins[1]}/{bins[2]} drop {drop}) mesh {mg.Positions.Length,6}");
    }
    int c1 = 0, c2 = 0, c3 = 0, c4 = 0; foreach (var tb in d.Tubes) { if (tb.Count == 1) c1++; else if (tb.Count == 2) c2++; else if (tb.Count == 3) c3++; else c4++; }
    int lod0All = 0; foreach (var tb in d.Tubes) lod0All += ShrubTubeCpu.VerticesPerInstance(ShrubTubeCpu.MinBin(tb.Level));
    sb.Append($" | strands {d.Tubes.Length} (count 1/2/3/4: {c1}/{c2}/{c3}/{c4}) all-near {lod0All} vs mesh LOD0 {d.BarkGeometry.Positions.Length} = x{lod0All / (float)Math.Max(1, d.BarkGeometry.Positions.Length):F2}");
    Console.WriteLine(sb.ToString());
  }

  // Task 6: the three ShrubTubeTests checks on the harness build settings (not the species asset): rings vs the LOD0
  // mesh, joints bit-equal at rest and after 1 s of 20 m/s, leaf bases on the centreline.
  static void TubeChecks(ShrubData d, ShrubBuildSettings s) {
    var g = d.BarkGeometry; int n = g.Positions.Length, rings = 0, sunk = 0; float wc = 0, wr = 0; string at = "";
    for (int i = 0; i < n;) {
      if (g.Uv0[i].z == 0f) { i++; continue; }
      int j = i + 1; while (j < n && g.Uv1[j] == g.Uv1[i] && g.Uv0[j].y == g.Uv0[i].y && g.Uv0[j].z != 0f) j++;
      int sides = j - i - 1; Vector3 mean = Vector3.zero; for (int k = 0; k < sides; k++) mean += g.Positions[i + k]; mean /= sides;
      float rm = 0; for (int k = 0; k < sides; k++) rm += (g.Positions[i + k] - mean).magnitude; rm /= sides;
      int seg = (int)(g.Uv1[i].x + 0.5f); float t = g.Uv1[i].y; var sg = d.Segments[seg];
      bool isSunk = g.Uv0[i].y < sg.wind.y + t * sg.Length - 1e-5f; Vector3 c; float r;
      if (isSunk) { ShrubTubeCpu.StartRingAt(d, s, seg, null, out c, out _, out r); sunk++; } else ShrubTubeCpu.RingAt(d, s, seg, t, null, out c, out _, out r);
      float ec = (c - mean).magnitude, er = Math.Abs(r - rm); if (ec > wc || er > wr) at = $"seg {seg} t {t:F3} sunk {isSunk} sides {sides}";
      wc = Math.Max(wc, ec); wr = Math.Max(wr, er); rings++; i = j; }
    var st = ShrubWindModel.CreateState(d); float dt = 1f / 60f;
    ShrubWindModel.Step(d, st, p => Vector4.zero, dt, 0f, true);
    for (int k = 0; k < 60; k++) ShrubWindModel.Step(d, st, p => new Vector4(20f, 0f, 0f, 0.5f), dt, k * dt, false);
    int joints = 0, bad = 0, order = 0; float moved = 0;
    for (int ti = 1; ti < d.Tubes.Length; ti++) { var tb = d.Tubes[ti]; if (tb.FirstOfAxis) continue; var b4 = d.Tubes[ti - 1];
      if (b4.axisStart != tb.axisStart || b4.Segment(b4.Count - 1) != tb.Prev) order++;
      for (int bin = 0; bin < 3; bin++) { int R = ShrubTubeCpu.BinRingsPerSegment[bin], S = ShrubTubeCpu.BinSides[bin];
        for (int side = 0; side <= S; side++) foreach (var state in new[] { null, st }) {
          Vector3 a = ShrubTubeCpu.RingPoint(d, s, ti, 0, side, bin, state), b = ShrubTubeCpu.RingPoint(d, s, ti - 1, b4.Count * R, side, bin, state);
          if (!(a.x == b.x && a.y == b.y && a.z == b.z)) bad++;
          if (state != null) moved = Math.Max(moved, (a - ShrubTubeCpu.RingPoint(d, s, ti, 0, side, bin, null)).magnitude); } }
      joints++; }
    float wl = 0; foreach (var l in d.Leaves) { var bb = ShrubWindModel.LeafBase(d, ShrubWindModel.CreateState(d), l);
      ShrubTubeCpu.RingAt(d, s, l.Segment, l.T, null, out Vector3 c, out _, out _); wl = Math.Max(wl, (bb - c).magnitude); }
    int nanT = 0; for (int ti = 0; ti < d.Tubes.Length; ti++) { var tb = d.Tubes[ti]; for (int bin = 0; bin < 3; bin++) {
      int R = ShrubTubeCpu.BinRingsPerSegment[bin]; for (int ring = 0; ring <= tb.Count * R; ring++) { var p = ShrubTubeCpu.RingPoint(d, s, ti, ring, 1, bin, st); if (float.IsNaN(p.x + p.y + p.z)) nanT++; } } }
    // CSTubeCull's box: the moved end points + maxRadius must hold every ring point, at rest, after the 20 m/s run and
    // after 3 s of a gusting 30 m/s (WindProg's stress wind)
    var st2 = ShrubWindModel.CreateState(d); ShrubWindModel.Step(d, st2, p => Vector4.zero, dt, 0f, true);
    for (int k = 0; k < 180; k++) { float tt = k * dt; ShrubWindModel.Step(d, st2, p => new Vector4(30f * (0.7f + 0.3f * Mathf.Sin(tt * 3f + p.x)), 0, 9f * Mathf.Cos(tt * 2.3f), 1f), dt, tt, false); }
    int outBox = 0; float worstOut = 0f, minSlack = 1e9f;
    // ground-aware tips: also 6 poses of a gusting 30 m/s with a downdraft under the ground clamp (flat ground grid, lift
    // 0.5 x tipClearance), 0.5 .. 3 s, since the clamp turns segments further than the springs do
    var states = new List<ShrubWindModel.State> { null, st, st2 };
    float clampBend = 0f;
    if (Species.TipClearance > 0f) {
      ShrubGround.Footprint(d, 0.5f, out Vector2 fmin, out Vector2 fmax); var gflat = ShrubGround.Grid.Build(null, fmin, fmax); float lift = 0.5f * Species.TipClearance;
      for (int nst = 30; nst <= 180; nst += 30) { var sc = ShrubWindModel.CreateState(d); ShrubWindModel.Step(d, sc, p => Vector4.zero, dt, 0f, true, null, gflat, lift);
        for (int k = 0; k < nst; k++) { float tt = k * dt; ShrubWindModel.Step(d, sc, p => new Vector4(30f * (0.7f + 0.3f * Mathf.Sin(tt * 3f + p.x)), -4.5f, 9f * Mathf.Cos(tt * 2.3f), 1f), dt, tt, false, null, gflat, lift);
          foreach (var f in sc.frames) clampBend = Math.Max(clampBend, ShrubWindModel.QAngle(ShrubWindModel.QMul(new Vector4(-f.q0.x, -f.q0.y, -f.q0.z, f.q0.w), f.q1))); }
        states.Add(sc); } }
    foreach (var state in states)
      for (int ti = 0; ti < d.Tubes.Length; ti++) { var tb = d.Tubes[ti];
        Vector3 lo = new Vector3(1e9f, 1e9f, 1e9f), hi = -lo;
        for (int k = 0; k < tb.Count; k++) { int sg = tb.Segment(k); var seg = d.Segments[sg];
          Vector3 pv = state == null ? seg.Pivot : state.frames[sg].pivot; lo = Vector3.Min(lo, pv); hi = Vector3.Max(hi, pv);
          if (k + 1 == tb.Count) { Vector3 e = state == null ? seg.End : ShrubWindModel.MovePoint(state.frames[sg], seg, 1f, seg.End); lo = Vector3.Min(lo, e); hi = Vector3.Max(hi, e); } }
        lo -= Vector3.one * tb.maxRadius; hi += Vector3.one * tb.maxRadius;
        for (int bin = 0; bin < 2; bin++) { int R = ShrubTubeCpu.BinRingsPerSegment[bin], S = ShrubTubeCpu.BinSides[bin];
          for (int ring = 0; ring <= tb.Count * R; ring++) for (int side = 0; side < S; side++) {
            var p = ShrubTubeCpu.RingPoint(d, s, ti, ring, side, bin, state);
            float o = Math.Max(Math.Max(Math.Max(lo.x - p.x, p.x - hi.x), Math.Max(lo.y - p.y, p.y - hi.y)), Math.Max(lo.z - p.z, p.z - hi.z));
            if (o > 0f) { outBox++; worstOut = Math.Max(worstOut, o); } else minSlack = Math.Min(minSlack, -o); } } }
    Console.WriteLine($"     TUBEBOX outside {outBox} worst {worstOut * 1000f:F3} mm (rest, 20 m/s, 30 m/s gusts{(Species.TipClearance > 0f ? $", 6 ground-clamped 30 m/s poses, max bend {clampBend:F2} rad" : "")}; bins 0-1)");
    Console.WriteLine($"     TUBETEST rings {rings} (sunk {sunk}) worst centre {wc * 1000f:F4} mm radius {wr * 1000f:F4} mm at {at} | joints {joints} bad {bad} order {order} (wind moved them up to {moved * 100f:F1} cm) | leaf base {wl * 1000f:F3} mm | NaN {nanT}");
  }

  // Bramble (2026-12-22) habit stats, printed for every species: canes and rooted tips (tip end height: the species'
  // -tipBuryDepth, or +tipClearance with ground-aware tips, Task 2; the harness build has flat ground y = 0), the lowest point of everything that is NOT a rooted cane (side shoots, volume twigs, leaf
  // bases: should stay above ground), prickles (thorn tip vertices) and compound leaves (distinct petiole bases).
  static void Habit(ShrubData d) {
    var bg = d.BarkGeometry; var rootedAxis = new HashSet<int>(); var tipY = new List<float>();
    foreach (int gt in d.GroundedTips) { rootedAxis.Add(d.Segments[gt].axisStart); tipY.Add(d.Segments[gt].End.y); }
    float lowOther = 1e9f; for (int i = 0; i < d.Segments.Length; i++) { var x = d.Segments[i]; if (x.parent < 0 || (x.level == 0 && rootedAxis.Contains(x.axisStart))) continue; lowOther = Math.Min(lowOther, Math.Min(x.Pivot.y, x.End.y) - x.axisRadius0.w); }
    int thorns = 0; for (int i = 0; i < bg.Positions.Length; i++) if (bg.Uv0[i].z == 0f && bg.Uv1[i].z == 3f && d.Segments[(int)(bg.Uv1[i].x + 0.5f)].level <= 1) thorns++;
    var bases = new HashSet<(uint, Vector3)>(); float lowLeaf = 1e9f;
    foreach (var L in d.Leaves) { bases.Add((L.segmentT, L.localPos)); lowLeaf = Math.Min(lowLeaf, (d.Volumes[L.Volume].AttachPoint + L.localPos).y); }
    float lowVol = 1e9f; foreach (var v in d.Volumes) lowVol = Math.Min(lowVol, v.Centre.y - v.radii.y);
    Console.WriteLine($"     habit: canes {d.CaneCount} rooted {d.GroundedTips.Length}" + (tipY.Count > 0 ? $" (tip y {tipY.Min():F3}..{tipY.Max():F3}{(Species.TipClearance > 0f ? $", ends {Species.TipClearance:F3} above flat ground" : ", buried")})" : "") + $" | lowest non-rooted axis {lowOther:F3} leaf base {lowLeaf:F3} volume bottom {lowVol:F3} | thorns {thorns} | leaves {d.Leaves.Length} on {bases.Count} petiole bases ({d.Leaves.Length / (float)Math.Max(1, bases.Count):F2} per base)");
  }

  // FNV-1a over every record and bark stream (LOD0 + LODs + tubes): compare two builds bit for bit (identity checks).
  static ulong Digest(ShrubData d) {
    ulong h = 1469598103934665603UL;
    void B(byte[] b) { foreach (byte x in b) { h ^= x; h *= 1099511628211UL; } }
    void Arr<T>(T[] a) where T : struct { if (a == null) return; int n = System.Runtime.InteropServices.Marshal.SizeOf<T>(); var buf = new byte[n * a.Length];
      var hd = System.Runtime.InteropServices.GCHandle.Alloc(a, System.Runtime.InteropServices.GCHandleType.Pinned);
      try { System.Runtime.InteropServices.Marshal.Copy(hd.AddrOfPinnedObject(), buf, 0, buf.Length); } finally { hd.Free(); } B(buf); }
    void G(ShrubBarkGeometry g) { Arr(g.Positions); Arr(g.Normals); Arr(g.Tangents); Arr(g.Uv0); Arr(g.Uv1); Arr(g.Indices); }
    Arr(d.Segments); Arr(d.DepthStart); Arr(d.Volumes); Arr(d.Leaves); Arr(d.Tubes); Arr(d.Parts); G(d.BarkGeometry); foreach (var g in d.BarkLodGeometry) G(g);
    return h;
  }

  // Berries and flowers (bramble plan 2026-12-22 Task 3): counts, ripeness mix, clusters, structural checks (stalk base
  // on its segment line, on a side shoot, nothing near the flat ground, budgets) and the modelled vertex cost against the
  // leaves (a part card = 13 vertices: 9 body + 4 stalk; a near leaf 18).
  static void Parts(ShrubData d, ShrubBuildSettings s) {
    int g = 0, r = 0, b = 0, fl = 0, bad = 0, low = 0, nan = 0; var clusters = new HashSet<int>(); float lowY = 1e9f; string first = "";
    foreach (var p in d.Parts) {
      var sg = d.Segments[p.Segment];
      if (p.Kind == ShrubPart.KindFlower) fl++; else if (p.Ripeness < 0.3f) g++; else if (p.Ripeness < 0.75f) r++; else b++;
      clusters.Add(sg.axisStart);
      if (sg.level < 1 || sg.level > Math.Max(1, Math.Min(2, s.berryMaxLevel))) { bad++; if (first == "") first = "not on a side shoot / spur: seg " + p.Segment + " level " + sg.level; }
      if (p.Segment < 0 || p.Segment >= d.Segments.Length || p.Volume >= d.Volumes.Length) { bad++; if (first == "") first = "id out of range"; }
      if (Math.Abs(p.Stalk.magnitude - p.StalkLength) > 1e-4f) { bad++; if (first == "") first = "stalk length " + p.Stalk.magnitude + " vs " + p.StalkLength; }
      Vector3 c = p.Kind == ShrubPart.KindBerry ? ShrubWindModel.BerryCentre(d, null, p) : ShrubWindModel.PartCalyx(d, null, p);
      if (float.IsNaN(c.x + c.y + c.z)) nan++;
      float bodyLow = c.y - (p.Kind == ShrubPart.KindBerry ? 1.2f : 1f) * p.Radius;
      lowY = Math.Min(lowY, Math.Min(bodyLow, ShrubWindModel.PartBase(d, null, p).y));
      if (bodyLow < s.partGroundClearance - 1e-3f) low++;
      // the cull sphere (stalk + reach around the base) holds the drawn body (CSLeafCull's r at grow 1)
      float need = (c - ShrubWindModel.PartBase(d, null, p)).magnitude + (p.Kind == ShrubPart.KindBerry ? 1.34f : 1.09f) * p.Radius;
      if (need > p.StalkLength + p.Reach + 1e-4f) { bad++; if (first == "") first = "reach " + need + " > " + (p.StalkLength + p.Reach); }
    }
    int over = (d.BerryCount > s.maxBerries ? 1 : 0) + (d.FlowerCount > s.maxFlowers ? 1 : 0);
    int nb = g + r + b; int leafVerts = d.Leaves.Length * 18, partVerts = d.Parts.Length * 13;
    Console.WriteLine($"     parts: berries {d.BerryCount} (green {g} red {r} black {b}) flowers {d.FlowerCount} on {clusters.Count} shoots | bad {bad} {first} | near-ground {low} lowest {lowY:F3} | NaN {nan} | overBudget {over} | cost {partVerts} verts (13 a card) vs leaves {leafVerts} (18 near) = x{partVerts / (float)Math.Max(1, leafVerts):F2}");
  }

  static void Dump(ShrubData d, string path) {
    var sb = new System.Text.StringBuilder();
    foreach (var x in d.Segments) { var a = x.Pivot; var b = x.End; sb.AppendLine($"S {a.x} {a.y} {a.z} {b.x} {b.y} {b.z} {x.axisRadius0.w} {x.level}"); }
    foreach (var v in d.Volumes) { var c = v.Centre; var r = v.Radii; var q = v.Rotation; var fx = q*Vector3.right; var fy = q*Vector3.up; var fz = q*Vector3.forward;
      sb.AppendLine($"V {c.x} {c.y} {c.z} {r.x} {r.y} {r.z} {fx.x} {fx.y} {fx.z} {fy.x} {fy.y} {fy.z} {fz.x} {fz.y} {fz.z}"); }
    foreach (var L in d.Leaves) { var v = d.Volumes[L.Volume]; var p = v.AttachPoint + L.localPos; var t = L.Tip; var n = L.Normal;
      sb.AppendLine($"L {p.x} {p.y} {p.z} {t.x} {t.y} {t.z} {n.x} {n.y} {n.z} {L.BladeLength} {L.PetioleLength}"); }
    foreach (var p in d.Parts) { var b0 = ShrubWindModel.PartBase(d, null, p); var c = p.Kind == ShrubPart.KindBerry ? ShrubWindModel.BerryCentre(d, null, p) : ShrubWindModel.PartCalyx(d, null, p);
      sb.AppendLine($"P {b0.x} {b0.y} {b0.z} {c.x} {c.y} {c.z} {p.Radius} {p.Kind} {p.Ripeness}"); }
    System.IO.File.WriteAllText(path, sb.ToString());
  }
  static void Check(ShrubData d, ShrubBuildSettings s, LSkeleton skel, uint seed) {
    var fails = new List<string>();
    for (int i = 0; i < d.Segments.Length; i++) { var x = d.Segments[i]; if (x.parent >= i) fails.Add("parent order " + i);
      if (x.parent >= 0 && d.Segments[x.parent].chainDepth + 1 != x.chainDepth) fails.Add("depth " + i);
      if (x.parent >= 0 && d.Segments[x.parent].level > x.level) fails.Add("level " + i); }
    for (int v = 0; v < d.Volumes.Length; v++) { var vol = d.Volumes[v]; var sg = d.Segments[vol.attachSegment];
      Vector3 a = sg.Pivot, b = sg.End, p = vol.AttachPoint; Vector3 ab = b - a; float t = Mathf.Clamp01(Vector3.Dot(p - a, ab) / Math.Max(1e-12f, ab.sqrMagnitude));
      float dist = (a + ab * t - p).magnitude; if (dist > 1e-4f) fails.Add("attach off seg " + v + " " + dist);
      if ((vol.Centre - p).magnitude > vol.centreRadius.w * 1.001f) fails.Add("centre reach " + v);
      if (vol.leafCount <= 0) fails.Add("empty vol " + v); }
    // leaves: on their segment, inside volume-ish, normal perpendicular to tip
    int outside = 0; float worstQ = 0;
    for (int i = 0; i < d.Leaves.Length; i++) { var L = d.Leaves[i]; var vol = d.Volumes[L.Volume]; var sg = d.Segments[L.Segment];
      Vector3 basePos = vol.AttachPoint + L.localPos; Vector3 onSeg = sg.PointAt(L.T);
      if ((basePos - onSeg).magnitude > 0.002f) fails.Add("leaf off twig " + i + " " + (basePos - onSeg).magnitude);
      if (sg.level < 3) fails.Add("leaf on non volume twig " + i);
      if (Mathf.Abs(Vector3.Dot(L.Normal, L.Tip)) > 0.02f) fails.Add("normal not perp " + i);
      Quaternion q = vol.Rotation; Quaternion inv = new Quaternion(-q.x,-q.y,-q.z,q.w);
      Vector3 c = basePos + L.Tip * (L.PetioleLength + L.BladeLength * 0.5f); Vector3 l = inv * (c - vol.Centre); Vector3 r = vol.Radii;
      float qn = new Vector3(l.x/r.x, l.y/r.y, l.z/r.z).magnitude; worstQ = Math.Max(worstQ, qn); if (qn > 1.25f) outside++; }
    var bg = d.BarkGeometry; int nan = 0;
    foreach (var p in bg.Positions) if (float.IsNaN(p.x+p.y+p.z) || float.IsInfinity(p.x+p.y+p.z)) nan++;
    foreach (var p in bg.Normals) if (float.IsNaN(p.x+p.y+p.z)) nan++;
    foreach (var p in bg.Uv0) if (float.IsNaN(p.x+p.y+p.z)) nan++;
    // texel density per triangle
    var thin = new List<float>(); var thick = new List<float>(); var stretch = new List<float>();
    for (int t = 0; t < bg.Indices.Length; t += 3) { int i0 = bg.Indices[t], i1 = bg.Indices[t+1], i2 = bg.Indices[t+2];
      if (bg.Uv0[i0].z == 0 || bg.Uv0[i1].z == 0 || bg.Uv0[i2].z == 0) continue;
      Vector3 e1 = bg.Positions[i1] - bg.Positions[i0], e2 = bg.Positions[i2] - bg.Positions[i0];
      Vector2 u1 = (Vector2)(bg.Uv0[i1] - bg.Uv0[i0]), u2 = (Vector2)(bg.Uv0[i2] - bg.Uv0[i0]);
      float a3 = Vector3.Cross(e1, e2).magnitude * 0.5f, a2 = Mathf.Abs(u1.x*u2.y - u1.y*u2.x) * 0.5f; if (a3 < 1e-10f) continue;
      float k = Mathf.Sqrt(a2 / a3); float rad = bg.Uv0[i0].z / (2*Mathf.PI);
      if (rad > 0.008f) thick.Add(k); else if (rad < 0.003f) thin.Add(k); }
    thin.Sort(); thick.Sort();
    float mt = thin.Count > 0 ? thin[thin.Count/2] : -1, mk = thick.Count > 0 ? thick[thick.Count/2] : -1;
    int tooMany = d.Leaves.Length > s.maxLeaves ? 1 : 0;
    // backface: fraction of bark triangles whose geometric normal agrees with vertex normal
    int agree = 0, tot = 0; for (int t = 0; t < bg.Indices.Length; t += 3) { int i0 = bg.Indices[t], i1 = bg.Indices[t+1], i2 = bg.Indices[t+2];
      Vector3 gn = Vector3.Cross(bg.Positions[i1]-bg.Positions[i0], bg.Positions[i2]-bg.Positions[i0]); if (gn.sqrMagnitude < 1e-16f) continue; tot++;
      if (Vector3.Dot(gn, bg.Normals[i0]+bg.Normals[i1]+bg.Normals[i2]) > 0) agree++; }
    Console.WriteLine($"     checks: fails {fails.Count} {(fails.Count>0?fails[0]:"")} | NaN {nan} | uv density thin {mt:F3} thick {mk:F3} (n {thin.Count}/{thick.Count}) | leaves outside {outside} worstQ {worstQ:F2} | overBudget {tooMany} | front-facing {agree*100f/Math.Max(1,tot):F1}%");
  }
}
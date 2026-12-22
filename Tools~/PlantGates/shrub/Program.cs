using System; using System.Collections.Generic; using System.Linq; using LSystems; using UnityEngine;
public static class Program {
  static int Main(string[] args) {
    string text = System.IO.File.ReadAllText(args[0]);
    if (!LSystemParser.TryParse(text, out var g, out var errs)) { foreach (var e in errs) Console.WriteLine("ERR " + e); return 1; }
    var s = new ShrubBuildSettings();
    // quick sanity of the patched turtle: F then +(90) F should go left
    var seeds = new List<uint>(); for (uint i = 1; i <= 8; i++) seeds.Add(i); seeds.AddRange(new uint[]{11,23,37,41,59,73});
    Console.WriteLine("seed  rawH  fit  H    W    stems gSeg tSeg vols leaves bVerts bTris maxLvl maxDepth stray lean minY trunc  leafVolMin/Max");
    foreach (uint seed in seeds) {
      var rw = new LSystemRewriter(); var word = rw.Rewrite(g, g.DefaultIterations, seed, 0u);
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
      { var rw2 = new LSystemRewriter(); var sk2 = TurtleInterpreter.Build(rw2.Rewrite(g, g.DefaultIterations, seed, 0u), ShrubBuild.Turtle);
        var d2 = ShrubBuild.BuildFromSkeleton(sk2, s, seed, false);
        bool same = d.Segments.SequenceEqual(d2.Segments) && d.Leaves.SequenceEqual(d2.Leaves) && d.Volumes.SequenceEqual(d2.Volumes) && d.BarkGeometry.Positions.SequenceEqual(d2.BarkGeometry.Positions) && d.BarkGeometry.Indices.SequenceEqual(d2.BarkGeometry.Indices);
        Console.WriteLine("     deterministic " + same + "  bytes seg " + d.Segments.Length*80 + " leaves " + d.Leaves.Length*32 + " vols " + d.Volumes.Length*80 + " leafSize " + System.Runtime.InteropServices.Marshal.SizeOf<ShrubLeaf>() + "/" + System.Runtime.InteropServices.Marshal.SizeOf<ShrubSegment>() + "/" + System.Runtime.InteropServices.Marshal.SizeOf<ShrubLeafVolume>()); }
      if (args.Length > 1) Dump(d, args[1] + "/dump_" + seed + ".txt");
    }
    return 0;
  }
  static void Dump(ShrubData d, string path) {
    var sb = new System.Text.StringBuilder();
    foreach (var x in d.Segments) { var a = x.Pivot; var b = x.End; sb.AppendLine($"S {a.x} {a.y} {a.z} {b.x} {b.y} {b.z} {x.axisRadius0.w} {x.level}"); }
    foreach (var v in d.Volumes) { var c = v.Centre; var r = v.Radii; var q = v.Rotation; var fx = q*Vector3.right; var fy = q*Vector3.up; var fz = q*Vector3.forward;
      sb.AppendLine($"V {c.x} {c.y} {c.z} {r.x} {r.y} {r.z} {fx.x} {fx.y} {fx.z} {fy.x} {fy.y} {fy.z} {fz.x} {fz.y} {fz.z}"); }
    foreach (var L in d.Leaves) { var v = d.Volumes[L.Volume]; var p = v.AttachPoint + L.localPos; var t = L.Tip; var n = L.Normal;
      sb.AppendLine($"L {p.x} {p.y} {p.z} {t.x} {t.y} {t.z} {n.x} {n.y} {n.z} {L.BladeLength} {L.PetioleLength}"); }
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
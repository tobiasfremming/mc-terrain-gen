using System; using System.Collections.Generic; using System.Linq; using LSystems; using UnityEngine;
public static class WindProg {
  static int Main(string[] args) {
    string text = System.IO.File.ReadAllText(args[0]);
    if (!LSystemParser.TryParse(text, out var g, out var errs)) { foreach (var e in errs) Console.WriteLine("ERR " + e); return 1; }
    var s = Species.Build();
    uint[] vs = Species.VariantSeeds();
    var seeds = new List<uint>(vs); foreach (uint x in new uint[] { 1, 4 }) if (!seeds.Contains(x)) seeds.Add(x);
    foreach (uint seed in seeds) {
      var rw = new LSystemRewriter(); var word = rw.Rewrite(g, Species.Iterations(g), seed, 0u);
      var skel = TurtleInterpreter.Build(word, ShrubBuild.Turtle);
      var d = ShrubBuild.BuildFromSkeleton(skel, s, seed, false, null, Species.LeafShape);
      int t0 = d.BarkGeometry.Indices.Length/3, t1 = d.BarkLodGeometry[0].Indices.Length/3, t2 = d.BarkLodGeometry[1].Indices.Length/3;
      int v0 = d.BarkGeometry.Positions.Length, v1 = d.BarkLodGeometry[0].Positions.Length, v2 = d.BarkLodGeometry[1].Positions.Length;
      bool idsOk = d.BarkLodGeometry.All(G => G.Uv1.All(u => u.x >= 0 && u.x < d.Segments.Length && Math.Abs(u.x - Math.Round(u.x)) < 1e-4));
      var ids0 = new HashSet<int>(d.BarkGeometry.Uv1.Select(u => (int)Math.Round(u.x)));
      bool sub = d.BarkLodGeometry.All(G => G.Uv1.All(u => ids0.Contains((int)Math.Round(u.x))));
      bool stems = d.BarkLodGeometry.All(G => { var ids = new HashSet<int>(G.Uv1.Select(u => (int)Math.Round(u.x))); return d.Segments.Select((x,i)=> (x,i)).Where(p=>p.x.level==0).All(p=>ids.Contains(p.i)); });
      Console.WriteLine($"seed {seed}: tris {t0} / {t1} ({t1*1f/t0:F2}) / {t2} ({t2*1f/t0:F2})  verts {v0}/{v1}/{v2} ids {idsOk} subset {sub} stems {stems}  segs {d.Segments.Length} leaves {d.Leaves.Length}");
      if (Array.IndexOf(vs, seed) >= 0 && Array.IndexOf(vs, seed) < 3) Wind(d); if (seed == vs[0]) { LeafRun(d); if (s.tipClearance > 0f) Console.WriteLine("   TIPLIFT: tips end tipClearance above the ground (not buried): see TIPREST / TIPGROUND"); else TipLift(d); if (s.rootCaneTips && s.tipClearance > 0f) GroundTips(skel, s, seed); WindEq(d); WindResp(d, s); if (d.Parts.Length > 0) PartRun(d, s); if (d.Cores.Length > 0) CoreRun(d, s); PadRun(d); }
    }
    return 0;
  }
  // Task 7d: the pad pre-cull's spheres hold the leaves in the wind - after 3 s of a gusting 30 m/s, every leaf's (and
  // card's) moved twig point stays within PadBounds.x of its pad's moved attach point (CSPadCull's sphere centre)
  static void PadRun(ShrubData d) {
    var st = ShrubWindModel.CreateState(d); float dt = 1f / 60f;
    ShrubWindModel.Step(d, st, p => Vector4.zero, dt, 0f, true);
    var pl = ShrubLeafLod.PadBounds(d, false); var pc = ShrubLeafLod.PadBounds(d, true);
    float worst = -1e9f, slack = 1e9f; bool nan = false;
    for (int k = 0; k < 180; k++) {
      float tt = k * dt;
      ShrubWindModel.Step(d, st, p => new Vector4(30f * (0.7f + 0.3f * Mathf.Sin(tt * 3f + p.x)), 0, 9f * Mathf.Cos(tt * 2.3f), 1f), dt, tt, false);
      if (k % 20 != 19) continue;
      void Check(ShrubLeaf[] list, Vector2[] pb) {
        foreach (var l in list) {
          var vol = d.Volumes[l.Volume]; int a = vol.attachSegment;
          Vector3 at = ShrubWindModel.MovePoint(st.frames[a], d.Segments[a], vol.radii.w, d.Segments[a].PointAt(vol.radii.w));
          Vector3 tw = ShrubWindModel.MovePoint(st.frames[l.Segment], d.Segments[l.Segment], l.T, d.Segments[l.Segment].PointAt(l.T));
          float over = (tw - at).magnitude - pb[l.Volume].x;
          if (float.IsNaN(over)) nan = true;
          worst = Math.Max(worst, over); slack = Math.Min(slack, -over);
        } }
      Check(d.Leaves, pl); Check(d.Cards, pc);
    }
    Console.WriteLine($"   PADWIND: twig points past their pad's reach in a 30 m/s gust: worst {worst:F3} m (<= 0 holds), bad {worst > 0f}, nan {nan}");
  }
  public static void LeafRun(ShrubData d){ var st=ShrubWindModel.CreateState(d); float dt=1f/50; ShrubWindModel.Step(d,st,p=>Vector4.zero,dt,0f,true);
    for(int k=0;k<250;k++){float t=k*dt, g=0.5f+0.5f*Mathf.Sin(2.1f*t); ShrubWindModel.Step(d,st,p=>new Vector4(12f+8f*g,0,4f*Mathf.Sin(0.7f*t+p.x),g),dt,t,false);}
    float wb=0,wc=0; foreach(var l in d.Leaves){int si=l.Segment; var sg=d.Segments[si]; var b=ShrubWindModel.LeafBase(d,st,l); var bark=ShrubWindModel.MovePoint(st.frames[si],sg,l.T,d.Volumes[l.Volume].AttachPoint+l.localPos); wb=Math.Max(wb,(b-bark).magnitude);
      float best=float.MaxValue; var prev=ShrubWindModel.LinePoint(d,st,si,0f); for(int q=1;q<=32;q++){var cur=ShrubWindModel.LinePoint(d,st,si,q/32f); var ab=cur-prev; float tt=Mathf.Clamp01(Vector3.Dot(b-prev,ab)/Math.Max(1e-12f,ab.sqrMagnitude)); best=Math.Min(best,(prev+ab*tt-b).magnitude); prev=cur;} wc=Math.Max(wc,best);}
    Console.WriteLine($"   LEAFTEST(seed11 20m/s): bark {wb*1000:F3} mm curve {wc*1000:F3} mm"); }
  // Berries and flowers (bramble plan 2026-12-22 Task 3) in 3 s of a gusting 30 m/s (WindProg's stress wind, with the
  // ground clamp on a flat grid when the species has tipClearance): every step, every part's moved stalk base must sit
  // inside its shoot's drawn bark (the tube ring at its t: distance to the moved centreline <= the ring radius), its
  // calyx exactly a stalk length away, a berry's centre 1.2 r beyond; the worst over time.
  static void PartRun(ShrubData d, ShrubBuildSettings s) {
    var st = ShrubWindModel.CreateState(d); float dt = 1f / 60f;
    ShrubGround.Grid gf = null; float lift = 0f;
    if (s.rootCaneTips && s.tipClearance > 0f) { ShrubGround.Footprint(d, 0.5f, out Vector2 a, out Vector2 b); gf = ShrubGround.Grid.Build(null, a, b); lift = 0.5f * s.tipClearance; }
    ShrubWindModel.Step(d, st, p => Vector4.zero, dt, 0f, true, null, gf, lift);
    float worstIn = -1e9f, worstStalk = 0f, worstBody = 0f, moved = 0f; int nan = 0;
    var rest = d.Parts.Select(p => ShrubWindModel.PartCalyx(d, null, p)).ToArray();
    for (int k = 0; k < 180; k++) {
      float tt = k * dt;
      ShrubWindModel.Step(d, st, p => new Vector4(30f * (0.7f + 0.3f * Mathf.Sin(tt * 3f + p.x)), 0, 9f * Mathf.Cos(tt * 2.3f), 1f), dt, tt, false, null, gf, lift);
      for (int i = 0; i < d.Parts.Length; i++) { var p = d.Parts[i];
        Vector3 b = ShrubWindModel.PartBase(d, st, p), c = ShrubWindModel.PartCalyx(d, st, p);
        ShrubTubeCpu.RingAt(d, s, p.Segment, p.T, st, out Vector3 rc, out _, out float rr);
        worstIn = Math.Max(worstIn, (b - rc).magnitude - rr);
        worstStalk = Math.Max(worstStalk, Math.Abs((c - b).magnitude - p.StalkLength));
        if (p.Kind == ShrubPart.KindBerry) worstBody = Math.Max(worstBody, Math.Abs((ShrubWindModel.BerryCentre(d, st, p) - c).magnitude - ShrubPart.BerryElongation * p.Radius));
        if (float.IsNaN(b.x + b.y + b.z + c.x + c.y + c.z)) nan++;
        moved = Math.Max(moved, (c - rest[i]).magnitude); } }
    Console.WriteLine($"   PARTTEST(seed {d.Seed} 30 m/s gusts, 3 s): {d.Parts.Length} parts | stalk base vs the shoot's bark: worst {worstIn * 1000f:F3} mm {(worstIn <= 1e-5f ? "inside" : "OUTSIDE")} | stalk length error {worstStalk * 1000f:F4} mm | berry centre error {worstBody * 1000f:F4} mm | wind moved them up to {moved * 100f:F1} cm | NaN {nan}");
  }
  // Leaf shell + volume core (shrub shell-core plan 2026-12-22) in 3 s of a gusting 30 m/s (WindProg's stress wind, the
  // ground clamp on a flat grid with tipClearance), every step: every core vertex moved as Shrub.shader _SHRUB_CORE moves
  // it (its bound pin's segment frames at t), every shell leaf's base and blade middle (rest tip turned by the frame at t).
  // ride: a core vertex vs the leaf it is pinned with: (x' - b') must equal the frame at t x (x - b), i.e. it turns rigidly
  // with that leaf (shared deformation, exact up to float). inside: a core vertex is "out" when it lies farther from the
  // moved core's centroid than the nearest moved blade middle of its volume; the share at rest and the worst step.
  static void CoreRun(ShrubData d, ShrubBuildSettings s) {
    var st = ShrubWindModel.CreateState(d); float dt = 1f / 60f;
    ShrubGround.Grid gf = null; float lift = 0f;
    if (s.rootCaneTips && s.tipClearance > 0f) { ShrubGround.Footprint(d, 0.5f, out Vector2 a, out Vector2 b); gf = ShrubGround.Grid.Build(null, a, b); lift = 0.5f * s.tipClearance; }
    ShrubWindModel.Step(d, st, p => Vector4.zero, dt, 0f, true, null, gf, lift);
    int nc = d.Cores.Length, V = ShrubCore.Vertices;
    var rest = new Vector3[nc * V];
    for (int c = 0; c < nc; c++) { var cr = d.Cores[c]; var vol = d.Volumes[cr.Volume];
      for (int vid = 0; vid < V; vid++) rest[c * V + vid] = ShrubCore.RestVertex(vol, vid, ShrubCore.Scale(cr), ShrubCore.LumpAmount(cr)); }
    float rideErr = 0f, moved = 0f, restOut = 0f, worstOut = 0f, edgeMax = 0f; int nan = 0, pairs = 0, outPairs = 0;
    ushort[] tri = ShrubCore.Indices();
    var x = new Vector3[V];
    for (int k = -1; k < 180; k++) {
      float tt = Math.Max(0, k) * dt;
      if (k >= 0) ShrubWindModel.Step(d, st, p => new Vector4(30f * (0.7f + 0.3f * Mathf.Sin(tt * 3f + p.x)), 0, 9f * Mathf.Cos(tt * 2.3f), 1f), dt, tt, false, null, gf, lift);
      int outV = 0, allV = 0;
      for (int c = 0; c < nc; c++) { var cr = d.Cores[c]; var vol = d.Volumes[cr.Volume];
        Vector3 cc = Vector3.zero;
        for (int vid = 0; vid < V; vid++) { uint w = d.CoreBind[c * V + vid]; int sg = ShrubCore.BindSegment(w); float t = ShrubCore.BindT(w); var f = st.frames[sg];
          x[vid] = ShrubWindModel.MovePoint(f, d.Segments[sg], t, rest[c * V + vid]); cc += x[vid];
          if (float.IsNaN(x[vid].x + x[vid].y + x[vid].z)) nan++;
          moved = Math.Max(moved, (x[vid] - rest[c * V + vid]).magnitude);
          // the pin: the segment line point at t (what a leaf with this segmentT is moved from)
          Vector3 b0 = d.Segments[sg].PointAt(t), b1 = ShrubWindModel.MovePoint(f, d.Segments[sg], t, b0);
          Vector3 want = ShrubWindModel.QRotate(ShrubWindModel.QNlerp(f.q0, f.q1, t), rest[c * V + vid] - b0);
          rideErr = Math.Max(rideErr, ((x[vid] - b1) - want).magnitude); }
        cc /= V;
        // the near mesh's edges: the largest stretch (moved / rest length) of any edge this step
        for (int e = 0; e < ShrubCore.NearIndexCount; e += 3) for (int q = 0; q < 3; q++) { int ia = tri[e + q], ib = tri[e + (q + 1) % 3];
          float r0 = (rest[c * V + ia] - rest[c * V + ib]).magnitude; if (r0 > 1e-5f) edgeMax = Math.Max(edgeMax, (x[ia] - x[ib]).magnitude / r0); }
        var mids = new List<Vector3>();
        for (int li = vol.firstLeaf; li < vol.firstLeaf + vol.leafCount; li++) { var L = d.Leaves[li]; var f = st.frames[L.Segment];
          Vector3 b = ShrubWindModel.LeafBase(d, st, L); mids.Add(b + ShrubWindModel.QRotate(ShrubWindModel.QNlerp(f.q0, f.q1, L.T), L.Tip * (L.PetioleLength + 0.5f * L.BladeLength))); }
        bool anyOut = false;
        for (int vid = 0; vid < V; vid++) { float bd = 1e9f; Vector3 nm = mids[0]; foreach (var m in mids) { float dd = (m - x[vid]).sqrMagnitude; if (dd < bd) { bd = dd; nm = m; } }
          allV++; if ((x[vid] - cc).magnitude > (nm - cc).magnitude) { outV++; anyOut = true; } }
        if (k >= 0) { pairs++; if (anyOut) outPairs++; } }
      float share = outV / (float)Math.Max(1, allV);
      if (k < 0) restOut = share; else worstOut = Math.Max(worstOut, share); }
    Console.WriteLine($"   CORETEST(seed {d.Seed} 30 m/s gusts, 3 s): {nc} cores | ride: core vertex vs its pinned leaf frame {rideErr * 1000f:F4} mm (shared deformation; cores moved up to {moved * 100f:F1} cm) | inside: core vertices farther out than their nearest blade middle {restOut * 100f:F1} % at rest, worst step {worstOut * 100f:F1} % ({outPairs} of {pairs} core-steps with any) | max edge stretch {edgeMax:F2} x | NaN {nan}");
  }
  // Rooted cane tips (bramble): each grounded tip ends -tipBuryDepth below the ground; the wind may move the cane but the
  // tip must stay in the soil (moved end y < 0) and the point where the cane enters the ground (rest y = 0) should move
  // little. 9 m/s steady, 20 m/s gusting, 30 m/s gusting (WindProg's stress wind), 6 s each at 60 Hz; worst over time.
  static void TipLift(ShrubData d) {
    if (d.GroundedTips.Length == 0) { Console.WriteLine("   TIPLIFT: no rooted tips"); return; }
    foreach (float U in new[] { 9f, 20f, 30f }) {
      var st = ShrubWindModel.CreateState(d); float dt = 1f / 60f; ShrubWindModel.Step(d, st, p => Vector4.zero, dt, 0f, true);
      float worstTipY = -1e9f, worstEntry = 0f, worstEntryUp = 0f;
      for (int k = 0; k < 360; k++) { float t = k * dt;
        ShrubWindModel.Step(d, st, p => U < 10f ? new Vector4(U, 0, 0, 0.3f) : new Vector4(U * (0.7f + 0.3f * Mathf.Sin(t * 3f + p.x)), 0, 0.3f * U * Mathf.Cos(t * 2.3f), 1f), dt, t, false);
        foreach (int gi in d.GroundedTips) { var sg = d.Segments[gi]; var f = st.frames[gi];
          Vector3 end = ShrubWindModel.MovePoint(f, sg, 1f, sg.End); worstTipY = Math.Max(worstTipY, end.y);
          ShrubGround.EntryPoint(d, gi, out int es, out float tc); var esg = d.Segments[es];
          Vector3 rest = esg.PointAt(tc), moved = ShrubWindModel.MovePoint(st.frames[es], esg, tc, rest);
          worstEntry = Math.Max(worstEntry, (moved - rest).magnitude); worstEntryUp = Math.Max(worstEntryUp, moved.y - rest.y); } }
      Console.WriteLine($"   TIPLIFT {U,2:F0} m/s: rooted {d.GroundedTips.Length} highest tip end y {worstTipY * 100f:F1} cm (must be < 0) | ground entry moved {worstEntry * 100f:F1} cm (up {worstEntryUp * 100f:F1} cm)");
    }
  }
  // Ground-aware tips (tipClearance > 0; bramble plan 2026-12-22 Task 2). One seed (the first variant seed).
  // CURVED test ground (world): a 0.18 slope + bumps of 10 cm amplitude, curvature ~0.12 /m^2 (3-4x the lab's hills);
  // the instance is seated as GrassLab does (FitPlane r 1.3 + TiltTo), built for that ground (ObjectGround -> groundAt)
  // and clamped in the wind against its 4 x 4 grid at lift = 0.5 x tipClearance. Prints the rest gaps (TIPREST: each
  // rooted tip's centreline end above the TRUE ground, world vertical, must be within [0, 2 c]), the grid's error, and per
  // wind (TIPGROUND 9 / 20 / 30 m/s, 6 s at 60 Hz) the lowest segment end above the true ground over all steps (must be
  // >= 0) with and without the clamp, ends below the ground, the largest per-step jump of a tip (pops) and whether the
  // rest pose clamps anything. LABGROUND: the same plane / grid errors on a managed stand-in of GrassLab.GroundHeight
  // (Perlin 2D at the lab's 45 m / 2.5 m; Unity's Mathf.PerlinNoise is native, so the numbers are an estimate).
  static float TestGround(float x, float z) => 0.35f + 0.18f * x - 0.07f * z + 0.10f * Mathf.Sin(1.1f * x + 0.3f) * Mathf.Cos(0.8f * z - 0.5f);
  static void GroundTips(LSkeleton skel, ShrubBuildSettings s, uint seed) {
    float c = s.tipClearance, lift = 0.5f * c;
    Func<float, float, float> world = TestGround;
    var cx = 0.4f; var cz = -0.3f;
    ShrubGround.FitPlane(world, cx, cz, 1.3f, 8, out float y0, out Vector3 nrm);
    var pos = new Vector3(cx, y0, cz); Quaternion rot = ShrubGround.TiltTo(nrm);
    var gObj = ShrubGround.ObjectGround(world, pos, rot, 1f);
    var d = ShrubBuild.BuildFromSkeleton(skel, s, seed, false, gObj, Species.LeafShape);
    ShrubGround.TipGaps(d, world, pos, rot, 1f, out float lo, out float hi);
    var grid = ShrubGround.InstanceGrid(d, world, pos, rot, 1f);
    ShrubGround.Footprint(d, 0.5f, out Vector2 fmin, out Vector2 fmax);
    float gErr = 0f; for (int j = 0; j <= 30; j++) for (int i = 0; i <= 30; i++) { float x = Mathf.Lerp(fmin.x, fmax.x, i / 30f), z = Mathf.Lerp(fmin.y, fmax.y, j / 30f); gErr = Math.Max(gErr, Math.Abs(grid.At(x, z) - gObj(x, z))); }
    Console.WriteLine($"   TIPREST seed {seed} curved ground (slope 0.18, bumps 10 cm): canes {d.CaneCount} tips {d.GroundedTips.Length} gap {lo * 100f:F2}..{hi * 100f:F2} cm (must be in [0, {2f * c * 100f:F1}]) | grid 4x4 over {fmax.x - fmin.x:F2} x {fmax.y - fmin.y:F2} m, worst error {gErr * 100f:F2} cm (lift {lift * 100f:F1} cm)");
    // rest: the clamp must not move anything
    { var st = ShrubWindModel.CreateState(d); ShrubWindModel.Step(d, st, p => Vector4.zero, 1f / 60f, 0f, true, null, grid, lift);
      ShrubWindModel.Step(d, st, p => Vector4.zero, 1f / 60f, 0f, false, null, grid, lift);
      int moved = 0; for (int i = 0; i < d.Segments.Length; i++) if (Math.Abs(ShrubWindModel.QAngle(st.frames[i].q1)) > 1e-5f) moved++;
      Console.WriteLine($"   TIPREST rest pose with the clamp: segments turned {moved} (must be 0)"); }
    foreach (float U in new[] { 9f, 20f, 30f }) {
      var on = RunWind(d, world, pos, rot, grid, lift, U, 1f / 60f, 360);
      var off = RunWind(d, world, pos, rot, null, 0f, U, 1f / 60f, 360);
      Console.WriteLine($"   TIPGROUND {U,2:F0} m/s (centreline t .25/.5/.75/1; {on.above} of {on.samples} samples rest above ground): clamp: lowest {on.lowEnd * 100f:F2} cm (bark surface {on.lowSurf * 100f:F2} cm, {on.surfBelow} under) tip {on.lowTip * 100f:F2} cm, below {on.below}, rest-under sink {on.sink * 100f:F2} cm, max bend {on.maxBend:F2} rad | no clamp: lowest {off.lowEnd * 100f:F2} cm (surface {off.lowSurf * 100f:F2} cm) tip {off.lowTip * 100f:F2} cm, below {off.below}, max bend {off.maxBend:F2} rad" + (U >= 30f ? " (clamp: lowest must be >= 0, below 0)" : ""));
    }
    // continuity: the largest per-step tip move must scale with dt (a pop would not shrink at a finer step)
    { var a60 = RunWind(d, world, pos, rot, grid, lift, 30f, 1f / 60f, 360); var a240 = RunWind(d, world, pos, rot, grid, lift, 30f, 1f / 240f, 1440);
      var n60 = RunWind(d, world, pos, rot, null, 0f, 30f, 1f / 60f, 360); var n240 = RunWind(d, world, pos, rot, null, 0f, 30f, 1f / 240f, 1440);
      var a960 = RunWind(d, world, pos, rot, grid, lift, 30f, 1f / 960f, 5760);
      Console.WriteLine($"   SEGPOP 30 m/s every segment, largest per-step frame turn / end move: clamp {a60.segTurn:F3} rad {a60.segMove * 100f:F2} cm at 60 Hz, {a240.segTurn:F3} / {a240.segMove * 100f:F2} at 240 Hz, {a960.segTurn:F4} / {a960.segMove * 100f:F3} at 960 Hz (x{a60.segTurn / Math.Max(1e-9f, a240.segTurn):F1}, x{a240.segTurn / Math.Max(1e-9f, a960.segTurn):F1}) | no clamp {n60.segTurn:F3} / {n240.segTurn:F3} rad (x{n60.segTurn / Math.Max(1e-9f, n240.segTurn):F1}); ~x4 = continuous, a pop stays the same size");
      Console.WriteLine($"   TIPPOP 30 m/s largest tip move per step: clamp {a60.jump * 100f:F2} cm at 60 Hz, {a240.jump * 100f:F2} cm at 240 Hz (x{a60.jump / Math.Max(1e-9f, a240.jump):F1}), {a960.jump * 100f:F3} cm at 960 Hz (x{a240.jump / Math.Max(1e-9f, a960.jump):F1}) | no clamp {n60.jump * 100f:F2} / {n240.jump * 100f:F2} cm (x{n60.jump / Math.Max(1e-9f, n240.jump):F1}); ~x4 = continuous"); }
    // the lab: plane fit vs the 4 x 4 grid on the stand-in ground, over this bramble's footprint, at 300 spots
    { float worstPlane = 0f, worstGrid = 0f, worstX = 0f, worstZ = 0f; var rng = new System.Random(7);
      int spots = 0;
      for (int k = 0; k < 2000 && spots < 300; k++) { float x = (float)(rng.NextDouble() * 160 - 80), z = (float)(rng.NextDouble() * 160 - 80);
        float gx = LabGround(x + 1f, z) - LabGround(x - 1f, z), gz = LabGround(x, z + 1f) - LabGround(x, z - 1f);
        if (Mathf.Sqrt(gx * gx + gz * gz) * 0.5f > 0.22f) continue; spots++;
        ShrubGround.FitPlane(LabGround, x, z, 1.3f, 8, out float ly0, out Vector3 ln); var lp = new Vector3(x, ly0, z); var lq = ShrubGround.TiltTo(ln);
        var lo2 = ShrubGround.ObjectGround(LabGround, lp, lq, 1f); var lg = ShrubGround.Grid.Build(lo2, fmin, fmax);
        float spotPlane = 0f;
        for (int j = 0; j <= 12; j++) for (int i = 0; i <= 12; i++) { float ox = Mathf.Lerp(fmin.x, fmax.x, i / 12f), oz = Mathf.Lerp(fmin.y, fmax.y, j / 12f);
          if (ox * ox + oz * oz > 1.5f * 1.5f + 0.25f) continue;
          float tg = lo2(ox, oz); spotPlane = Math.Max(spotPlane, Math.Abs(tg)); worstGrid = Math.Max(worstGrid, Math.Abs(lg.At(ox, oz) - tg)); }
        if (spotPlane > worstPlane) { worstPlane = spotPlane; worstX = x; worstZ = z; } }
      Console.WriteLine($"   LABGROUND stand-in (Perlin 45 m / 2.5 m + 0.35 x 2.7x), {spots} spots with slope <= 0.22, reach <= 1.5 m: plane-fit error {worstPlane * 100f:F2} cm, 4x4 grid error {worstGrid * 100f:F2} cm (lift {lift * 100f:F1} cm, clearance {c * 100f:F1} cm)");
      // the bramble built and clamped on the least planar of those spots
      ShrubGround.FitPlane(LabGround, worstX, worstZ, 1.3f, 8, out float wy0, out Vector3 wn); var wp = new Vector3(worstX, wy0, worstZ); var wq = ShrubGround.TiltTo(wn);
      var wd = ShrubBuild.BuildFromSkeleton(skel, s, seed, false, ShrubGround.ObjectGround(LabGround, wp, wq, 1f), Species.LeafShape);
      ShrubGround.TipGaps(wd, LabGround, wp, wq, 1f, out float wlo, out float whi); var wg = ShrubGround.InstanceGrid(wd, LabGround, wp, wq, 1f);
      var r30 = RunWind(wd, LabGround, wp, wq, wg, lift, 30f, 1f / 60f, 360); var r20 = RunWind(wd, LabGround, wp, wq, wg, lift, 20f, 1f / 60f, 360);
      var l240 = RunWind(wd, LabGround, wp, wq, wg, lift, 20f, 1f / 240f, 1440); var l960 = RunWind(wd, LabGround, wp, wq, wg, lift, 20f, 1f / 960f, 5760);
      var ln60 = RunWind(wd, LabGround, wp, wq, null, 0f, 20f, 1f / 60f, 360);
      Console.WriteLine($"   LABPOP 20 m/s every segment, largest per-step frame turn: clamp {r20.segTurn:F3} rad at 60 Hz, {l240.segTurn:F3} at 240 Hz, {l960.segTurn:F4} at 960 Hz (x{r20.segTurn / Math.Max(1e-9f, l240.segTurn):F1}, x{l240.segTurn / Math.Max(1e-9f, l960.segTurn):F1}); end move {r20.segMove * 100f:F2} / {l240.segMove * 100f:F2} / {l960.segMove * 100f:F3} cm | no clamp {ln60.segTurn:F3} rad");
      Console.WriteLine($"   LABGROUND least planar spot ({worstX:F1}, {worstZ:F1}): rest tip gap {wlo * 100f:F2}..{whi * 100f:F2} cm | clamp lowest centreline 20 m/s {r20.lowEnd * 100f:F2} cm, 30 m/s {r30.lowEnd * 100f:F2} cm (bark surface {Math.Min(r20.lowSurf, r30.lowSurf) * 100f:F2} cm), seg turn/step {Math.Max(r20.segTurn, r30.segTurn):F3} rad, below {r20.below + r30.below}, sink {Math.Min(r20.sink, r30.sink) * 100f:F2} cm"); }
  }
  // wind (world: U along x, gusting, with a downdraft at U >= 10) for steps x dt; with grid null = no clamp. The drawn
  // centreline is sampled at t = 0.25, 0.5, 0.75, 1 of every segment: lowEnd = the lowest gap above the TRUE world ground
  // of the samples whose rest position is above the ground (count `above` of `samples`); sink = how far the others (rest
  // under the ground: the crown's root ring) went below their rest gap; tips' lowest gap and largest per-step move;
  // maxBend = the largest angle between a segment's q0 and q1 (tube box reach: 0.2 len ~ 0.75 rad for the hazel, 0.45
  // len ~ 1.8 rad with tipClearance); segTurn / segMove = the largest per-step change of any segment's frame q1 (rad) and
  // move of any segment end (all segments: pops anywhere, not just tips); lowSurf = the lowest bark SURFACE gap
  // (centreline gap - the ring radius there) of samples whose rest surface is above the ground.
  struct WindRun { public float lowEnd, lowTip, jump, sink, maxBend, segTurn, segMove, lowSurf; public int below, above, samples, surfBelow; }
  static readonly float[] Ts = { 0.25f, 0.5f, 0.75f, 1f };
  static WindRun RunWind(ShrubData d, Func<float, float, float> world, Vector3 pos, Quaternion rot, ShrubGround.Grid grid, float lift, float U, float dt, int steps) {
    var inv = new Quaternion(-rot.x, -rot.y, -rot.z, rot.w);
    var r = new WindRun { lowEnd = 1e9f, lowTip = 1e9f, lowSurf = 1e9f };
    int n = d.Segments.Length; var restGap = new float[n * 4];
    float Rad(int i, float t) => Mathf.Lerp(d.Segments[i].axisRadius0.w, d.Segments[i].sideRadius1.w, t);
    for (int i = 0; i < n; i++) for (int k = 0; k < 4; k++) { Vector3 w = pos + ShrubGround.Rotate(rot, d.Segments[i].PointAt(Ts[k])); restGap[4 * i + k] = w.y - world(w.x, w.z); if (restGap[4 * i + k] >= 0f) r.above++; }
    var prevQ = new Vector4[n]; var prevE = new Vector3[n];
    r.samples = 4 * n;
    var st = ShrubWindModel.CreateState(d); ShrubWindModel.Step(d, st, p => Vector4.zero, dt, 0f, true, null, grid, lift);
    var last = new Vector3[d.GroundedTips.Length];
    for (int k = 0; k < steps; k++) { float t = k * dt;
      ShrubWindModel.Step(d, st, p => { var w = U < 10f ? new Vector3(U, 0, 0) : new Vector3(U * (0.7f + 0.3f * Mathf.Sin(t * 3f + p.x)), -0.15f * U, 0.3f * U * Mathf.Cos(t * 2.3f));
          var o = ShrubGround.Rotate(inv, w); return new Vector4(o.x, o.y, o.z, U < 10f ? 0.3f : 1f); }, dt, t, false, null, grid, lift);
      for (int i = 0; i < n; i++) { var sg = d.Segments[i]; var f = st.frames[i];
        r.maxBend = Math.Max(r.maxBend, ShrubWindModel.QAngle(ShrubWindModel.QMul(new Vector4(-f.q0.x, -f.q0.y, -f.q0.z, f.q0.w), f.q1)));
        Vector3 endNow = ShrubWindModel.MovePoint(f, sg, 1f, sg.End);
        if (k > 0) { float tu = ShrubWindModel.QAngle(ShrubWindModel.QMul(new Vector4(-prevQ[i].x, -prevQ[i].y, -prevQ[i].z, prevQ[i].w), f.q1));
          r.segTurn = Math.Max(r.segTurn, tu); r.segMove = Math.Max(r.segMove, (endNow - prevE[i]).magnitude); }
        prevQ[i] = f.q1; prevE[i] = endNow;
        for (int q = 0; q < 4; q++) {
          Vector3 ew = pos + ShrubGround.Rotate(rot, ShrubWindModel.MovePoint(f, sg, Ts[q], sg.PointAt(Ts[q]))); float gap = ew.y - world(ew.x, ew.z), rg = restGap[4 * i + q];
          if (rg >= 0f) { r.lowEnd = Math.Min(r.lowEnd, gap); if (gap < 0f) r.below++; } else r.sink = Math.Min(r.sink, gap - rg);
          float rr = Rad(i, Ts[q]); if (rg - rr >= 0f) { r.lowSurf = Math.Min(r.lowSurf, gap - rr); if (gap - rr < 0f) r.surfBelow++; } } }
      for (int q = 0; q < d.GroundedTips.Length; q++) { int gi = d.GroundedTips[q]; var sg = d.Segments[gi];
        Vector3 ew = pos + ShrubGround.Rotate(rot, ShrubWindModel.MovePoint(st.frames[gi], sg, 1f, sg.End)); r.lowTip = Math.Min(r.lowTip, ew.y - world(ew.x, ew.z));
        if (k > 0) r.jump = Math.Max(r.jump, (ew - last[q]).magnitude); last[q] = ew; } }
    return r;
  }
  // GrassLab.GroundHeight with a managed Perlin (improved noise, 2D) in place of Mathf.PerlinNoise.
  static readonly int[] Perm = BuildPerm();
  static int[] BuildPerm() { var p = new int[512]; var r = new System.Random(1); var a = Enumerable.Range(0, 256).ToArray(); for (int i = 255; i > 0; i--) { int j = r.Next(i + 1); (a[i], a[j]) = (a[j], a[i]); } for (int i = 0; i < 512; i++) p[i] = a[i & 255]; return p; }
  static float Fade(float t) => t * t * t * (t * (t * 6 - 15) + 10);
  static float Grad(int h, float x, float y) { switch (h & 7) { case 0: return x + y; case 1: return -x + y; case 2: return x - y; case 3: return -x - y; case 4: return x; case 5: return -x; case 6: return y; default: return -y; } }
  static float Perlin01(float x, float y) { int xi = (int)Math.Floor(x), yi = (int)Math.Floor(y); float xf = x - xi, yf = y - yi; xi &= 255; yi &= 255;
    float u = Fade(xf), v = Fade(yf); int aa = Perm[Perm[xi] + yi], ab = Perm[Perm[xi] + yi + 1], ba = Perm[Perm[xi + 1] + yi], bb = Perm[Perm[xi + 1] + yi + 1];
    float n = Mathf.Lerp(Mathf.Lerp(Grad(aa, xf, yf), Grad(ba, xf - 1, yf), u), Mathf.Lerp(Grad(ab, xf, yf - 1), Grad(bb, xf - 1, yf - 1), u), v);
    return 0.5f + 0.5f * n; }
  static float LabGround(float x, float z) { float s = 1f / 45f; float h = Perlin01(x * s + 11.3f, z * s + 7.1f) * 2f - 1f; h += (Perlin01(x * s * 2.7f + 3.3f, z * s * 2.7f + 1.9f) * 2f - 1f) * 0.35f; return h * 2.5f; }
  // Wind response (bramble wind pass 2026-12-22): how much the axes and leaves move at 5 / 10 / 20 / 30 m/s, gusting (gust
  // 0..1 at 0.27 Hz, the speed x 0.75..1, a cross wind 0.25 U), 8 s at 60 Hz after 2 s of settling, with the ground clamp
  // on a flat grid when the species has tipClearance. Classes: cane = level 0 axis tips, shoot = level 1-2 axis tips,
  // leaf = blade tips (every 4th leaf). bend = the angle between the axis's first frame (q0) and its tip frame (q1): the
  // axis's own bend, its parents' excluded; disp = the tip's move from rest (cm, everything included); sway = the rms
  // deviation of the tip from its own mean position (cm: the visible swing, the steady lean removed); speed = rms tip
  // speed (cm/s). typical = rms over tips and time, max = the largest.
  public static void WindResp(ShrubData d, ShrubBuildSettings s) {
    int n = d.Segments.Length; var isTip = new bool[n]; for (int i = 0; i < n; i++) isTip[i] = true;
    foreach (var x in d.Segments) if (x.parent >= 0 && x.wind.w >= 1f && d.Segments[x.parent].level == x.level) isTip[x.parent] = false;
    var first = new int[n]; for (int i = 0; i < n; i++) { int j = i; while (d.Segments[j].parent >= 0 && d.Segments[j].wind.w >= 1f && d.Segments[d.Segments[j].parent].level == d.Segments[j].level) j = d.Segments[j].parent; first[i] = j; }
    var canes = new List<int>(); var shoots = new List<int>();
    for (int i = 0; i < n; i++) if (isTip[i]) { if (d.Segments[i].level == 0) canes.Add(i); else if (d.Segments[i].level <= 2) shoots.Add(i); }
    var leaves = new List<int>(); for (int i = 0; i < d.Leaves.Length; i += 4) leaves.Add(i);
    ShrubGround.Grid gf = null; float lift = 0f;
    if (s.rootCaneTips && s.tipClearance > 0f) { ShrubGround.Footprint(d, 0.5f, out Vector2 a, out Vector2 b); gf = ShrubGround.Grid.Build(null, a, b); lift = 0.5f * s.tipClearance; }
    Vector3 LeafTip(ShrubWindModel.State st, int li) { var L = d.Leaves[li]; var f = st.frames[L.Segment]; return ShrubWindModel.LeafBase(d, st, L) + ShrubWindModel.QRotate(ShrubWindModel.QNlerp(f.q0, f.q1, L.T), L.Tip * (L.PetioleLength + L.BladeLength)); }
    var rs = ShrubWindModel.CreateState(d); ShrubWindModel.Step(d, rs, p => Vector4.zero, 1f / 60f, 0f, true, null, gf, lift);
    var restLeaf = leaves.Select(li => LeafTip(rs, li)).ToArray();
    var sb = new System.Text.StringBuilder($"   WINDRESP seed {d.Seed} ({canes.Count} canes, {shoots.Count} shoots, {leaves.Count} leaves) typical/max: bend rad | disp cm | sway cm | speed cm/s");
    float worstBend = 0f; int nan = 0;
    foreach (float U in new[] { 5f, 10f, 20f, 30f }) {
      var st = ShrubWindModel.CreateState(d); float dt = 1f / 60f; ShrubWindModel.Step(d, st, p => Vector4.zero, dt, 0f, true, null, gf, lift);
      int cls = 3; var sumB = new double[cls]; var maxB = new float[cls]; var sumD = new double[cls]; var maxD = new float[cls]; var sumV = new double[cls]; var cnt = new int[cls];
      var lists = new[] { canes, shoots, leaves }; var prev = lists.Select(l => new Vector3[l.Count]).ToArray();
      var mean = lists.Select(l => new Vector3[l.Count]).ToArray(); var sq = lists.Select(l => new double[l.Count]).ToArray(); int samples = 0;
      for (int k = 0; k < 600; k++) { float t = k * dt;
        ShrubWindModel.Step(d, st, p => { float g = 0.5f + 0.5f * Mathf.Sin(1.7f * t + 0.5f * p.x); return new Vector4(U * (0.75f + 0.25f * Mathf.Sin(1.3f * t + 0.4f * p.x)), 0f, 0.25f * U * Mathf.Cos(0.9f * t + 0.3f * p.z), g); }, dt, t, false, null, gf, lift);
        if (k < 120) { for (int c = 0; c < cls; c++) for (int q = 0; q < lists[c].Count; q++) prev[c][q] = c < 2 ? ShrubWindModel.MovePoint(st.frames[lists[c][q]], d.Segments[lists[c][q]], 1f, d.Segments[lists[c][q]].End) : LeafTip(st, lists[c][q]); continue; }
        samples++;
        for (int c = 0; c < cls; c++) for (int q = 0; q < lists[c].Count; q++) { int id = lists[c][q];
          Vector3 pos, rest; float bend = 0f;
          if (c < 2) { var sg = d.Segments[id]; var f = st.frames[id]; pos = ShrubWindModel.MovePoint(f, sg, 1f, sg.End); rest = sg.End;
            var q0 = st.frames[first[id]].q0; bend = ShrubWindModel.QAngle(ShrubWindModel.QMul(new Vector4(-q0.x, -q0.y, -q0.z, q0.w), f.q1)); }
          else { pos = LeafTip(st, id); rest = restLeaf[q]; }
          if (float.IsNaN(pos.x + pos.y + pos.z + bend)) { nan++; continue; }
          float disp = (pos - rest).magnitude, v = (pos - prev[c][q]).magnitude / dt; prev[c][q] = pos;
          sumB[c] += bend * bend; maxB[c] = Math.Max(maxB[c], bend); sumD[c] += disp * disp; maxD[c] = Math.Max(maxD[c], disp); sumV[c] += v * v; cnt[c]++;
          mean[c][q] += pos; sq[c][q] += pos.sqrMagnitude; worstBend = Math.Max(worstBend, bend); } }
      sb.Append($" || {U:F0} m/s");
      string[] names = { "cane", "shoot", "leaf" };
      for (int c = 0; c < cls; c++) { if (cnt[c] == 0) continue; double sw = 0, swMax = 0;
        for (int q = 0; q < lists[c].Count; q++) { Vector3 m = mean[c][q] / samples; double var = Math.Max(0, sq[c][q] / samples - m.sqrMagnitude); sw += var; swMax = Math.Max(swMax, Math.Sqrt(var)); }
        sw = Math.Sqrt(sw / Math.Max(1, lists[c].Count));
        sb.Append($" | {names[c]}" + (c < 2 ? $" {Math.Sqrt(sumB[c] / cnt[c]):F2}/{maxB[c]:F2}" : "") + $" {100 * Math.Sqrt(sumD[c] / cnt[c]):F1}/{100 * maxD[c]:F1} sway {100 * sw:F1}/{100 * swMax:F1} v {100 * Math.Sqrt(sumV[c] / cnt[c]):F0}"); } }
    Console.WriteLine(sb.ToString() + $" | max axis bend {worstBend:F2} rad | NaN {nan} | response bend {d.Wind.bendByLevel} Hz {d.Wind.frequencyByLevel} damping {d.Wind.damping} buffeting {d.Wind.turbulenceByLevel} leaf {d.Wind.leafGain}");
  }
  // Flag off = the wind model unchanged: a step with a ground grid but lift 0 must equal the plain step bit for bit.
  static void WindEq(ShrubData d) {
    var a = ShrubWindModel.CreateState(d); var b = ShrubWindModel.CreateState(d); var g = ShrubGround.Grid.Build((x, z) => 0.3f * x + 5f, new Vector2(-2, -2), new Vector2(2, 2));
    float dt = 1f / 60f; ShrubWindModel.Step(d, a, p => Vector4.zero, dt, 0f, true); ShrubWindModel.Step(d, b, p => Vector4.zero, dt, 0f, true, null, g, 0f);
    bool same = true;
    for (int k = 0; k < 120; k++) { float t = k * dt; Func<Vector3, Vector4> w = p => new Vector4(20f * (0.7f + 0.3f * Mathf.Sin(t * 3f + p.x)), 0, 6f * Mathf.Cos(t * 2.3f), 1f);
      ShrubWindModel.Step(d, a, w, dt, t, false); ShrubWindModel.Step(d, b, w, dt, t, false, null, g, 0f);
      for (int i = 0; i < d.Segments.Length; i++) if (!a.frames[i].q1.Equals(b.frames[i].q1) || !a.frames[i].pivot.Equals(b.frames[i].pivot) || !a.frames[i].q0Prev.Equals(b.frames[i].q0Prev) || !a.rot[i].Equals(b.rot[i])) same = false; }
    Console.WriteLine($"   WINDEQ lift 0 (flag off) == no ground: {same}");
  }
  static Vector3 Rotv(Vector4 q) { float a = ShrubWindModel.QAngle(q); return new Vector3(a,0,0); }
  static void Wind(ShrubData d) {
    // stability 30 m/s gust 1 at several dt, plus a synthetic tiny segment
    foreach (float dt in new[]{1f/240, 1f/30, 0.2f}) {
      var st = ShrubWindModel.CreateState(d);
      ShrubWindModel.Step(d, st, p => Vector4.zero, dt, 0f, true);
      float maxA = 0; bool bad = false; float maxQ = 0;
      for (int k = 0; k < 600; k++) {
        float t = k * dt;
        ShrubWindModel.Step(d, st, p => new Vector4(30f * (0.7f + 0.3f*Mathf.Sin(t*3f + p.x)), 0, 30f*0.3f*Mathf.Cos(t*2.3f), 1f), dt, t % 256f, false);
      }
      for (int i = 0; i < d.Segments.Length; i++) { maxA = Math.Max(maxA, st.rot[i].magnitude); var f = st.frames[i];
        if (float.IsNaN(f.q1.x+f.q1.y+f.q1.z+f.q1.w+f.pivot.x+f.pivot.y+f.pivot.z) || Math.Abs(f.q1.magnitude-1f) > 1e-3f) bad = true;
        maxQ = Math.Max(maxQ, ShrubWindModel.QAngle(f.q1)); }
      Console.WriteLine($"   stable dt {dt:F4}: max local {maxA:F3} composed {maxQ:F3} bad {bad}");
      if (dt < 0.01f) { var ml = new float[5]; var mc = new float[5]; var mv=0f; for (int i=0;i<d.Segments.Length;i++){int lv=d.Segments[i].level; ml[lv]=Math.Max(ml[lv],st.rot[i].magnitude); mc[lv]=Math.Max(mc[lv],ShrubWindModel.QAngle(st.frames[i].q1));}
        foreach (var v in st.volRot) mv=Math.Max(mv,v.magnitude);
        Console.WriteLine("     per level max local " + string.Join(",", ml.Select(x=>x.ToString("F3"))) + " composed " + string.Join(",", mc.Select(x=>x.ToString("F3"))) + " vol " + mv.ToString("F3")); }
    }
    // hierarchy: gusty 7 m/s, 12 s at 60 Hz; RMS deviation of composed angle of axis tips per class
    {
      var st = ShrubWindModel.CreateState(d); float dt = 1f/60;
      ShrubWindModel.Step(d, st, p => Vector4.zero, dt, 0f, true);
      var tip = new bool[d.Segments.Length]; for (int i=0;i<tip.Length;i++) tip[i]=true;
      foreach (var x in d.Segments) if (x.parent>=0 && x.wind.w>=1f && d.Segments[x.parent].level==x.level) tip[x.parent]=false;
      double[] sum = new double[3]; int[] cnt = new int[3]; double[] dsum = new double[3];
      var lastPos = new Vector3[tip.Length];
      for (int k = 0; k < 720; k++) {
        float t = k*dt; float gust = 0.5f+0.5f*Mathf.Sin(t*1.7f);
        ShrubWindModel.Step(d, st, p => new Vector4(4f+5f*gust, 0, 1.5f*Mathf.Sin(t*0.9f), gust), dt, t, false);
        if (k < 120) continue;
        for (int i=0;i<tip.Length;i++){ if(!tip[i]) continue; int lv=d.Segments[i].level; int c = lv==0?0: lv==1?1: lv>=3?2:-1; if(c<0) continue;
          float a = ShrubWindModel.QAngle(st.frames[i].q1); sum[c]+=a*a; cnt[c]++; }
      }
      Console.WriteLine($"   hierarchy rms angle stem {Math.Sqrt(sum[0]/cnt[0]):F3} branch {Math.Sqrt(sum[1]/Math.Max(1,cnt[1])):F3} twig {Math.Sqrt(sum[2]/Math.Max(1,cnt[2])):F3}");
      // leaf follows twig: base vs chord of composed segment
      float worst = 0, worstRel = 0;
      foreach (var l in d.Leaves) { var b = ShrubWindModel.LeafBase(d, st, l); var sg = d.Segments[l.Segment]; var f = st.frames[l.Segment];
        Vector3 a0 = f.pivot, a1 = ShrubWindModel.MovePoint(f, sg, 1f, sg.End); Vector3 ab=a1-a0; float tt=Mathf.Clamp01(Vector3.Dot(b-a0,ab)/Math.Max(1e-12f,ab.sqrMagnitude));
        float dd=(a0+ab*tt-b).magnitude; worst=Math.Max(worst,dd); worstRel=Math.Max(worstRel, dd/Math.Max(1e-4f,sg.Length)); }
      Console.WriteLine($"   leaf off chord worst {worst*1000:F2} mm rel {worstRel:F3}");
      float wb=0, wc=0, wj=0;
      foreach (var l in d.Leaves) { int si=l.Segment; var sg=d.Segments[si]; var b=ShrubWindModel.LeafBase(d,st,l);
        var bark=ShrubWindModel.MovePoint(st.frames[si], sg, l.T, d.Volumes[l.Volume].AttachPoint + l.localPos); wb=Math.Max(wb,(b-bark).magnitude);
        float best=float.MaxValue; var prev=ShrubWindModel.LinePoint(d,st,si,0f); for(int q=1;q<=32;q++){var cur=ShrubWindModel.LinePoint(d,st,si,q/32f); var ab=cur-prev; float tt=Mathf.Clamp01(Vector3.Dot(b-prev,ab)/Math.Max(1e-12f,ab.sqrMagnitude)); best=Math.Min(best,(prev+ab*tt-b).magnitude); prev=cur;}
        wc=Math.Max(wc,best); if(sg.parent>=0){ wj=Math.Max(wj,(ShrubWindModel.LinePoint(d,st,si,0f)-ShrubWindModel.LinePoint(d,st,sg.parent,sg.wind.w)).magnitude);} }
      Console.WriteLine($"   leaf test: bark {wb*1000:F3} mm curve {wc*1000:F3} mm joint {wj*1000:F4} mm");
      { var tiny = new ShrubSegment { pivotLength = new Vector4(0,1,0,1e-4f), axisRadius0 = new Vector4(0,1,0,1e-5f), sideRadius1=new Vector4(1,0,0,1e-5f), wind=new Vector4(0,1,0.5f,1), parent=-1, level=4 };
        Vector3 r=Vector3.zero, v=Vector3.zero; for(int k=0;k<400;k++){ var tg=ShrubWindModel.SegmentTarget(tiny,new Vector3(30,0,0),1f,k*0.2f,Vector3.zero); ShrubWindModel.SpringStep(ref r, ref v, tg, ShrubWindModel.SegmentHz(4,0.5f), ShrubWindModel.Zeta[4], 0.2f, ShrubWindModel.MaxLocal);} Console.WriteLine($"   tiny {r.magnitude:E2} nan {float.IsNaN(r.x)}"); }
    }
  }
}

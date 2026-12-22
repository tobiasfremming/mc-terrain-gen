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
      var d = ShrubBuild.BuildFromSkeleton(skel, s, seed, false);
      int t0 = d.BarkGeometry.Indices.Length/3, t1 = d.BarkLodGeometry[0].Indices.Length/3, t2 = d.BarkLodGeometry[1].Indices.Length/3;
      int v0 = d.BarkGeometry.Positions.Length, v1 = d.BarkLodGeometry[0].Positions.Length, v2 = d.BarkLodGeometry[1].Positions.Length;
      bool idsOk = d.BarkLodGeometry.All(G => G.Uv1.All(u => u.x >= 0 && u.x < d.Segments.Length && Math.Abs(u.x - Math.Round(u.x)) < 1e-4));
      var ids0 = new HashSet<int>(d.BarkGeometry.Uv1.Select(u => (int)Math.Round(u.x)));
      bool sub = d.BarkLodGeometry.All(G => G.Uv1.All(u => ids0.Contains((int)Math.Round(u.x))));
      bool stems = d.BarkLodGeometry.All(G => { var ids = new HashSet<int>(G.Uv1.Select(u => (int)Math.Round(u.x))); return d.Segments.Select((x,i)=> (x,i)).Where(p=>p.x.level==0).All(p=>ids.Contains(p.i)); });
      Console.WriteLine($"seed {seed}: tris {t0} / {t1} ({t1*1f/t0:F2}) / {t2} ({t2*1f/t0:F2})  verts {v0}/{v1}/{v2} ids {idsOk} subset {sub} stems {stems}  segs {d.Segments.Length} leaves {d.Leaves.Length}");
      if (Array.IndexOf(vs, seed) >= 0 && Array.IndexOf(vs, seed) < 3) Wind(d); if (seed == vs[0]) { LeafRun(d); if (s.tipClearance > 0f) Console.WriteLine("   TIPLIFT: tips end tipClearance above the ground (not buried): see TIPREST / TIPGROUND"); else TipLift(d); if (s.rootCaneTips && s.tipClearance > 0f) GroundTips(skel, s, seed); WindEq(d); if (d.Parts.Length > 0) PartRun(d, s); }
    }
    return 0;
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
    var d = ShrubBuild.BuildFromSkeleton(skel, s, seed, false, gObj);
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
      var wd = ShrubBuild.BuildFromSkeleton(skel, s, seed, false, ShrubGround.ObjectGround(LabGround, wp, wq, 1f));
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

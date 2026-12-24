using System; using System.Collections.Generic; using System.Linq; using LSystems; using UnityEngine;
public static class Program {
  static int Main(string[] args) {
    // Task 7i A/B: SHRUB_WOOD7I=0 builds with every Task 7i build knob off (forces, adaptive rings, pruned knots, joint band, collision)
    if (Environment.GetEnvironmentVariable("SHRUB_WOOD7I") == "0") { ShrubBuild.ForcesEnabled = false; ShrubBuild.RingOptEnabled = false; }
    string text = System.IO.File.ReadAllText(args[0]);
    if (!LSystemParser.TryParse(text, out var g, out var errs)) { foreach (var e in errs) Console.WriteLine("ERR " + e); return 1; }
    var s = Species.Build();
    if (Environment.GetEnvironmentVariable("SHRUB_WOOD7I") == "0") { s.prunedKnotChance = 0f; s.jointBarkBand = 0f; s.collisionAvoid = 0f; }
    if (Environment.GetEnvironmentVariable("SHRUB_COLLIDE") == "1") s.collisionAvoid = 1f;   // Task 7i: collision avoidance on (opt-in A/B)
    // the build harness checks the shell + core build (key 7 on, the comparison) as its main build; digest(off) = the
    // default build (ShrubBuild.ShellCoreEnabled false since 2026-12-22). WindProg runs the default build.
    ShrubBuild.ShellCoreEnabled = true;
    uint[] vseeds = Species.VariantSeeds();
    // Task 7m: SHRUB_DUMPONLY=1,2,3 (with a dump folder) builds and dumps only those seeds, printing the TREECOST7D row: the
    // fast loop of the trace tuning (Tools~/TreeTrace); no checks, no determinism, no digests
    if (Environment.GetEnvironmentVariable("SHRUB_DUMPONLY") is string dumpOnly && dumpOnly.Length > 0 && args.Length > 1) {
      foreach (string t in dumpOnly.Split(',')) { uint seed = uint.Parse(t);
        var skel = TurtleInterpreter.Build(new LSystemRewriter().Rewrite(g, Species.Iterations(g), seed, 0u), ShrubBuild.Turtle);
        var d = ShrubBuild.BuildFromSkeleton(skel, s, seed, false, null, Species.LeafShape);
        Console.WriteLine($"seed {seed} H {d.Height:F2} W {d.Width:F2} cards {d.Cards.Length} leaves {d.Leaves.Length}"); TreeCost7d(d, s);
        Dump(d, args[1] + "/dump_" + seed + ".txt"); }
      return 0;
    }
    var seeds = new List<uint>(); for (uint i = 1; i <= 8; i++) seeds.Add(i); foreach (uint v in vseeds) if (!seeds.Contains(v)) seeds.Add(v);
    ulong firstDigest = 0;
    Console.WriteLine("seed  rawH  fit  H    W    stems gSeg tSeg vols leaves bVerts bTris maxLvl maxDepth stray lean minY trunc  leafVolMin/Max");
    foreach (uint seed in seeds) {
      var rw = new LSystemRewriter(); var word = rw.Rewrite(g, Species.Iterations(g), seed, 0u);
      var skel = TurtleInterpreter.Build(word, ShrubBuild.Turtle);
      int stray = skel.Markers.Count(m => m.Symbol != 'V' && m.Symbol != ShrubDamage.SnagSymbol);   // J = the ancient's snag (Task 7c)
      float rawH = skel.Nodes.Max(n => n.Position.y);
      ShrubRingOpt.Last = default;
      var d = ShrubBuild.BuildFromSkeleton(skel, s, seed, false, null, Species.LeafShape);
      var wf = ShrubForces.Last; var wr = ShrubRingOpt.Last; var lreach = ShrubBuild.CrownLeafReachLast;
      int stems = d.Segments.Count(x => x.parent < 0);
      var bg = d.BarkGeometry;
      Vector3 vc = Vector3.zero; foreach (var v in d.Volumes) vc += v.Centre; vc /= Math.Max(1, d.Volumes.Length);
      float lean = Mathf.Atan2(vc.z, vc.x) * Mathf.Rad2Deg; float leanM = new Vector2(vc.x, vc.z).magnitude;
      float minY = bg.Positions.Min(p => p.y);
      int lmin = d.Volumes.Min(v => v.leafCount), lmax = d.Volumes.Max(v => v.leafCount);
      Console.WriteLine($"{seed,4} {rawH,5:F2} {d.FitScale,4:F2} {d.Height,4:F2} {d.Width,4:F2} {stems,5} {d.GrammarSegmentCount,4} {d.Segments.Length,4} {d.Volumes.Length,4} {d.Leaves.Length,6} {bg.Positions.Length,6} {bg.Indices.Length/3,5} {d.MaxLevel,6} {d.DepthStart.Length-2,8} {stray,5} {lean,4:F0}/{leanM:F2} {minY,5:F2} {rw.Truncated} {lmin}/{lmax}  iters {rw.CompletedIterations}");
      Check(d, s, skel, seed);
      { var rw2 = new LSystemRewriter(); var sk2 = TurtleInterpreter.Build(rw2.Rewrite(g, Species.Iterations(g), seed, 0u), ShrubBuild.Turtle);
        var d2 = ShrubBuild.BuildFromSkeleton(sk2, s, seed, false, null, Species.LeafShape);
        bool same = d.Segments.SequenceEqual(d2.Segments) && d.Leaves.SequenceEqual(d2.Leaves) && d.Parts.SequenceEqual(d2.Parts) && d.Cards.SequenceEqual(d2.Cards) && d.Volumes.SequenceEqual(d2.Volumes) && d.BarkGeometry.Positions.SequenceEqual(d2.BarkGeometry.Positions) && d.BarkGeometry.Indices.SequenceEqual(d2.BarkGeometry.Indices);
        Console.WriteLine("     deterministic " + same + "  bytes seg " + d.Segments.Length*80 + " leaves " + d.Leaves.Length*32 + " vols " + d.Volumes.Length*80 + " leafSize " + System.Runtime.InteropServices.Marshal.SizeOf<ShrubLeaf>() + "/" + System.Runtime.InteropServices.Marshal.SizeOf<ShrubSegment>() + "/" + System.Runtime.InteropServices.Marshal.SizeOf<ShrubLeafVolume>()); }
      Console.WriteLine("     digest " + Digest(d).ToString("X16"));
      // Task 7l: loose leaves beyond their reach (base farther from its twig point than blade + the species' longest
      // petiole, and + CrownLeafReachSlack), their count and area (sum of blade^2), and crownLeafReach's pulls / drops
      { int beyond = 0, beyondSlack = 0; double area = 0;
        foreach (var L in d.Leaves) { float dist = (d.Volumes[L.Volume].AttachPoint + L.localPos - d.Segments[L.Segment].PointAt(L.T)).magnitude;
          float r = L.BladeLength + s.petioleLength.y; if (dist > r) beyond++; if (dist > r + ShrubBuild.CrownLeafReachSlack) beyondSlack++; area += (double)L.BladeLength * L.BladeLength; }
        Console.WriteLine($"     LEAFREACH loose leaves {d.Leaves.Length} area(sum L^2) {area:F1} m^2 | beyond blade + petiole {beyond} ({100.0 * beyond / Math.Max(1, d.Leaves.Length):F1} %), beyond + {ShrubBuild.CrownLeafReachSlack} m slack {beyondSlack} | crownLeafReach {s.crownLeafReach} pulled {lreach.pulled} dropped {lreach.dropped}"); }
      // Task 7i: geometry forces / collision and adaptive rings of this build (0 when off)
      Console.WriteLine($"     WOOD7I forces turned {wf.turned} cut {wf.cut} collide {wf.collisions} stopped {wf.stopped} lobes {wf.lobes} max turn {wf.maxTurnDeg:F1} deg | rings LOD0+1 {wr.rings} candidates {wr.candidates} removed {wr.removed} | ends touching another limb {NearEnds(d)}");
      if (Environment.GetEnvironmentVariable("SHRUB_MESHDUMP") is string md && md.Length > 0 && seed == vseeds[0]) MeshDump(d, s, skel, seed, md);
      TubeVerts(d);
      TreeCost(d);
      TreeCost7d(d, s);
      Habit(d);
      Trunk(d, s);
      Gnarl(d, s, skel, seed);
      Damage(d, s, skel, seed);
      if (d.Parts.Length > 0) Parts(d, s);
      if (d.Cards.Length > 0) Clumps(d, s);
      if (s.shellInner > 0f) CoreModel(d, s, skel, seed);
      if (seed == vseeds[0]) TubeChecks(d, s);
      if (seed == vseeds[0]) Fillet(s, skel, seed);
      if (seed == vseeds[0]) Driven(d, seed);
      if (seed == vseeds[0]) CutHoles(d, seed);
      if (seed == (Array.IndexOf(vseeds, 25u) >= 0 ? 25u : vseeds[0])) Bridges(d, seed);
      if (args.Length > 1) Dump(d, args[1] + "/dump_" + seed + ".txt");
      if (seed == vseeds[0]) firstDigest = Digest(d);
    }
    Threaded(g, s, vseeds[0], firstDigest);
    return 0;
  }
  // Task 7e (GPU trees plan): ShrubBuild.BuildMany on worker threads == BuildMaths on this thread == the loop's
  // BuildFromSkeleton build, for one seed (two jobs of it on two threads: light), and the stage times of that build.
  static void Threaded(LSystemGrammar g, ShrubBuildSettings s, uint seed, ulong loopDigest) {
    var job = new ShrubBuild.BuildJob { grammar = g, iterations = Species.Iterations(g), settings = s, leafShape = Species.LeafShape, seed = seed };
    var sync = ShrubBuild.BuildMaths(job);
    ulong ds = Digest(sync);
    var many = ShrubBuild.BuildMany(new[] { job, job }, 2, out var errs);
    bool ok = errs.All(e => e == null) && many.All(m => m != null && Digest(m) == ds);
    foreach (var e in errs) if (e != null) Console.WriteLine("threaded ERR " + e);
    Console.WriteLine($"threaded seed {seed}: BuildMany x2 on 2 threads == BuildMaths {ok}, == loop build {ds == loopDigest}");
    Console.WriteLine($"stages seed {seed}: " + sync.Times);
  }
  // Task 10 (GPU trees plan 2026-12-23): vertices one tree submits to the camera at 15 / 50 / 100 m with
  // ShrubSystemSettings.TreeScale()'s distances (ShrubTreeScale, the shared consts in ShrubTubeCpu.cs). Eye 1.7 m up at
  // that horizontal distance; whole tree in the frustum, no Hi-Z, no shadow pass. Bark: the LOD mesh(es) the instance cull
  // lists by the distance to the rest-box centre (both in a cross-fade band: both draw). Leaves: CSLeafCull per leaf
  // (distance to its volume centre, kept if rank < ShrubKeepFraction, near 18 / far 10 vertices past lodDistance; the
  // +-1.5 m dither taken as its expected share). Memory: the variant's packed records + 3 bark meshes (72 B a vertex).
  const float TsThinStart = ShrubTreeScale.ThinStart, TsThinEnd = ShrubTreeScale.ThinEnd, TsKeepFar = ShrubTreeScale.KeepFar,
    TsLod = ShrubTreeScale.LodDistance, TsBark1 = ShrubTreeScale.BarkLod1, TsBark2 = ShrubTreeScale.BarkLod2, TsBarkFade = ShrubTreeScale.BarkLodFade;
  const float OldOakLod0 = 27000f;
  static void TreeCost(ShrubData d) {
    Vector3 mn = Vector3.one * 1e9f, mx = -mn;
    foreach (var p in d.BarkGeometry.Positions) { mn = Vector3.Min(mn, p); mx = Vector3.Max(mx, p); }
    foreach (var v in d.Volumes) { mn = Vector3.Min(mn, v.Centre); mx = Vector3.Max(mx, v.Centre); }
    Vector3 c = 0.5f * (mn + mx);
    ShrubBarkGeometry[] lods = { d.BarkGeometry, d.BarkLodGeometry[0], d.BarkLodGeometry[1] };
    var total = new float[3]; var leafV = new float[3]; var cardV = new float[3]; var detail = new System.Text.StringBuilder("     TREECOST detail");
    float[] Ds = { 15f, 50f, 100f };
    for (int k = 0; k < 3; k++) {
      Vector3 eye = new Vector3(Ds[k], 1.7f, 0f);
      float db = Vector3.Distance(eye, c), half = 0.5f * TsBarkFade;
      int a = db < TsBark1 ? 0 : db < TsBark2 ? 1 : 2, b = -1;
      if (Math.Abs(db - TsBark1) < half) { a = 0; b = 1; } else if (Math.Abs(db - TsBark2) < half) { a = 1; b = 2; }
      float bark = lods[a].Positions.Length + (b >= 0 ? lods[b].Positions.Length : 0);
      // clump cards (Task 7b): the loose leaves on their own curve, the cards on theirs (both 18 / 10 vertices)
      bool clumps = d.Cards.Length > 0;
      float t0 = clumps ? ShrubTreeScale.LooseThinStart : TsThinStart, t1 = clumps ? ShrubTreeScale.LooseThinEnd : TsThinEnd, kf = clumps ? ShrubTreeScale.LooseKeepFar : TsKeepFar;
      void Count(ShrubLeaf[] list, float s0, float s1, float kfar, out float nr, out float fr) {
        nr = 0f; fr = 0f;
        foreach (var l in list) {
          float dl = Vector3.Distance(eye, d.Volumes[l.Volume].Centre);
          float keep = Mathf.Lerp(1f, kfar, Smooth(s0, Math.Max(s1, s0 + 1e-3f), dl));
          if (l.Rank >= keep) continue;
          float fFar = Mathf.Clamp01((dl - (TsLod - 1.5f)) / 3f);
          nr += 1f - fFar; fr += fFar;
        } }
      Count(d.Leaves, t0, t1, kf, out float near, out float far);
      Count(d.Cards, ShrubTreeScale.CardThinStart, ShrubTreeScale.CardThinEnd, ShrubTreeScale.CardKeepFar, out float cNear, out float cFar);
      leafV[k] = 18f * near + 10f * far; cardV[k] = 18f * cNear + 10f * cFar;
      total[k] = bark + leafV[k] + cardV[k];
      detail.Append($" | {Ds[k]:F0} m bark LOD{a}{(b >= 0 ? "+" + b : "")} {bark:F0} leaves near {near:F0} far {far:F0} of {d.Leaves.Length}" + (clumps ? $" cards near {cNear:F0} far {cFar:F0} of {d.Cards.Length}" : ""));
    }
    long mem = d.Segments.Length * 80L + d.Leaves.Length * 32L + d.Volumes.Length * 80L + d.Parts.Length * 32L + d.Cards.Length * 32L;
    long barkMem = 0; foreach (var g in lods) barkMem += g.Positions.Length * 72L + g.Indices.Length * (g.Positions.Length > 65000 ? 4L : 2L);
    detail.Append($" | memory records {mem / 1024f:F0} KiB + bark meshes {barkMem / 1024f:F0} KiB");
    Console.WriteLine($"     TREECOST verts at 15 / 50 / 100 m: {total[0]:F0} / {total[1]:F0} / {total[2]:F0} (bark LOD + near/far leaves x keep), old oak LOD0 27000 -> x{total[1] / OldOakLod0:F2} / x{total[2] / OldOakLod0:F2}");
    Console.WriteLine(detail.ToString());
    Console.WriteLine($"     TREECOST split at 15 / 50 / 100 m: loose leaves {leafV[0]:F0} / {leafV[1]:F0} / {leafV[2]:F0} | cards {cardV[0]:F0} / {cardV[1]:F0} / {cardV[2]:F0} | leaf geometry {leafV[0] + cardV[0]:F0} / {leafV[1] + cardV[1]:F0} / {leafV[2] + cardV[2]:F0}");
  }

  // Task 7d (GPU trees plan 2026-12-23): the same views drawn the fast way (ShrubLeafLod, = CSLeafCullTree): a kept leaf /
  // card draws near 18 / mid 6 / far 4 vertices by its blade's pixels (1080p, 60 deg; L x grow / distance x focal, the
  // per-leaf dither with instance hash 0), so TREECOST7D's leaf verts replace TREECOST's 18 / 10 by distance. SHADOWCOST:
  // the leaf shadow casters' vertices within the URP shadow distance (50 m; loose leaves only within 20 m when there are
  // cards): old = every camera-kept caster x 10 (the far strip), new = loose leaves of rank < keep x ShadowKeep x 4 and the
  // cards x 4. Pads: the volumes' pre-cull spheres (PadBounds x + y x grow) against the leaves' own (the cull's work).
  const float UrpShadowDistance = 50f;
  // Task 7f (GPU trees plan): the driven trees hook's CPU half (ShrubDriven.cs) - record sizes, PackRange, the book
  // (pin never steals, cut pool full, piece limit, removal frees everything) and the cut on one tree: the biggest level-1
  // limb cut at 0.35 of its first segment; the standing instance (0, b) / descendants hidden keeps exactly the leaves and
  // cards whose t is inside (independent count), the piece's inverse range keeps exactly the complement.
  static void Driven(ShrubData d, uint seed) {
    var fails = new List<string>();
    void Ok(bool c, string m) { if (!c) fails.Add(m); }
    Ok(System.Runtime.InteropServices.Marshal.SizeOf<ShrubSegFrame>() == 96 && ShrubSegFrame.Stride == 96, "ShrubSegFrame size");
    Ok(System.Runtime.InteropServices.Marshal.SizeOf<ShrubVolState>() == 96 && ShrubVolState.Stride == 96, "ShrubVolState size");
    Ok((int)System.Runtime.InteropServices.Marshal.OffsetOf<ShrubSegFrame>("pivot") == 32 && (int)System.Runtime.InteropServices.Marshal.OffsetOf<ShrubSegFrame>("q0Prev") == 48
       && (int)System.Runtime.InteropServices.Marshal.OffsetOf<ShrubSegFrame>("pivotPrev") == 80, "ShrubSegFrame layout");
    Ok((int)System.Runtime.InteropServices.Marshal.OffsetOf<ShrubVolState>("attach") == 32 && (int)System.Runtime.InteropServices.Marshal.OffsetOf<ShrubVolState>("wind") == 64
       && (int)System.Runtime.InteropServices.Marshal.OffsetOf<ShrubVolState>("windPrev") == 80, "ShrubVolState layout");
    Ok(System.Runtime.InteropServices.Marshal.SizeOf<ShrubLeaf>() == 32 && System.Runtime.InteropServices.Marshal.SizeOf<ShrubSegment>() == 80
       && System.Runtime.InteropServices.Marshal.SizeOf<ShrubTube>() == 32, "records unchanged");
    // PackRange (fix round 2): from bits 0-11 | to bits 12-23 | run bits 24-31; q 0..4094 = q / 4096, 4095 = 1. Every word
    // round-trips exactly (all from x to x run); floats go to the nearest 1/4096; the run never moves from / to.
    Ok(ShrubCut.PackRange(0f, 1f) == ShrubCut.Whole && ShrubCut.Whole == 0x00FFF000u && ShrubCut.PackRange(0f, 1f, 0) == ShrubCut.Whole, "PackRange(0, 1) = 0x00FFF000");
    Ok(ShrubCut.PackRange(0.5f, 1f, 3) == (2048u | 4095u << 12 | 3u << 24) && ShrubCut.PackRange(0f, 0.25f, 255) == (1024u << 12 | 255u << 24)
       && ShrubCut.PackRange(0f, 1f, 999) >> 24 == 255u && ShrubCut.PackRange(0f, 1f, -2) >> 24 == 0u, "bit layout");
    int packBad = 0;
    for (uint qf = 0; qf <= 4095u; qf++)
      for (uint qt = 0; qt <= 4095u; qt += 7u)
        foreach (int run in new[] { 0, 1, 2, 77, 255 }) {
          uint w = qf | qt << 12 | (uint)run << 24;
          ShrubCut.UnpackRange(w, out float s0, out float e0);
          if (ShrubCut.PackRange(s0, e0, ShrubCut.RunOf(w)) != w || ShrubCut.RunOf(w) != run) packBad++;
          if (ShrubCut.Keeps(w, 0.3f) != ShrubCut.Keeps(w & 0xFFFFFFu, 0.3f)) packBad++;   // the run plays no part in the keep test
        }
    for (int k = 0; k <= 1000; k++) {
      float a = k / 1000f; ShrubCut.UnpackRange(ShrubCut.PackRange(a, 1f - a, k & 255), out float s0, out float e0);
      if (Math.Abs(s0 - a) > 1f / 8192f + 1e-7f || Math.Abs(e0 - (1f - a)) > 1f / 8192f + 1e-7f) packBad++;
    }
    Ok(packBad == 0, "PackRange round trip (all words, runs) x" + packBad);
    Ok(!ShrubCut.Keeps(ShrubCut.PackRange(0.4f, 0.4f), 0.4f) && !ShrubCut.Keeps(ShrubCut.Hidden, 0f) && ShrubCut.Keeps(ShrubCut.Whole, 1f), "hidden / whole");
    // the book: pool of 2 slots, 6 instances
    var book = new ShrubDrivenBook(ShrubDrivenBook.CutPool + 2, 2, d.Segments.Length);
    var slotOf = new int[ShrubDrivenBook.CutPool + 2]; for (int i = 0; i < slotOf.Length; i++) slotOf[i] = -1;
    var inst = new[] { -1, 5 }; slotOf[5] = 1;   // the wind holds slot 1 for instance 5
    var pos = new List<Vector3>(); for (int i = 0; i < slotOf.Length; i++) pos.Add(new Vector3(i, 0f, 0f));
    Ok(book.Pin(0, slotOf, inst, pos, Vector3.zero, out int ev0) == 0 && ev0 < 0, "pin a free slot");
    Ok(book.Pin(5, slotOf, inst, pos, Vector3.zero, out int ev5) == 1 && ev5 < 0 && book.PinnedCount == 2, "pin its own slot");
    // fix round 1 (review B): a full pool gives up the farthest unpinned slot; false only when every slot is pinned
    {
      var b3 = new ShrubDrivenBook(16, 3, 4);
      var so = new int[16]; for (int i = 0; i < 16; i++) so[i] = -1;
      var io = new[] { 0, 7, 4 }; so[0] = 0; so[7] = 1; so[4] = 2;
      b3.Pin(0, so, io, pos, Vector3.zero, out _);
      Ok(b3.Pin(9, so, io, pos, Vector3.zero, out int e1) == 1 && e1 == 7 && so[7] == -1 && so[9] == 1, "steals the farthest (7 m)");
      Ok(b3.Pin(10, so, io, pos, Vector3.zero, out int e2) == 2 && e2 == 4 && so[4] == -1, "then the next farthest");
      Ok(b3.Pin(11, so, io, pos, Vector3.zero, out int e3) == -1 && e3 < 0 && so[11] == -1 && io[0] == 0 && io[1] == 9 && io[2] == 10, "every slot pinned: false, nothing moved");
    }
    Ok(book.Unpin(0, slotOf) == 0 && !book.Pinned(0) && slotOf[0] == 0, "unpin keeps the slot");
    Ok(!book.SetRanges(3, new uint[1], 1, out _), "SetRanges without a record: false");
    for (int i = 0; i < ShrubDrivenBook.CutPool; i++) Ok(book.ReserveCut(i, out _), "reserve " + i);
    Ok(!book.ReserveCut(ShrubDrivenBook.CutPool, out _) && !book.SetRanges(ShrubDrivenBook.CutPool, new uint[1], 1, out _), "cut pool full: false");
    for (int i = 0; i < ShrubDrivenBook.CutPool; i++) book.ClearCut(i);
    Ok(book.CutsUsed == 0, "cuts cleared");
    // pieces of source 0: at most two; removing one (ShrubSystem.RemoveInstance: Unpin + Forget) frees its slot pin and record
    int src = 0, p1 = 10, p2 = 11;
    Ok(book.CanAddPiece(src), "piece 1 allowed"); book.AddPiece(src, p1); book.ReserveCut(p1, out _);
    Ok(book.CanAddPiece(src), "piece 2 allowed"); book.AddPiece(src, p2); book.ReserveCut(p2, out _);
    Ok(!book.CanAddPiece(src) && book.PieceCount(src) == 2, "a third piece: refused");
    book.Unpin(5, slotOf); inst[1] = p1; slotOf[p1] = 1; slotOf[5] = -1;
    Ok(book.Pin(p1, slotOf, inst, pos, Vector3.zero, out _) == 1, "piece driven");
    book.Unpin(p1, slotOf); book.Forget(p1);
    Ok(book.PinnedCount == 0 && book.CutOf(p1) < 0 && book.SourceOf(p1) < 0 && book.CutsUsed == 1 && book.PieceCount(src) == 1 && book.CanAddPiece(src), "RemovePiece frees slot pin, record, link");
    book.Forget(src);
    Ok(book.SourceOf(p2) < 0, "a removed source orphans its pieces");
    // fix round 1: an orphan is still a piece (RemovePiece frees it: ShrubSystem tests IsPiece)
    Ok(book.IsPiece(p2) && book.CutOf(p2) >= 0, "an orphan stays a piece");
    book.Forget(p2);
    Ok(!book.IsPiece(p2) && book.CutOf(p2) < 0 && book.CutsUsed == 0, "removing an orphan frees its record");

    // the cut on this tree
    var segs = d.Segments; int n = segs.Length, limb = -1, most = 0;
    var under = new int[n];
    for (int j = n - 1; j >= 0; j--) { under[j] += 1; if (segs[j].parent >= 0) under[segs[j].parent] += under[j]; }
    for (int j = 0; j < n; j++) if (segs[j].level == 1 && segs[j].axisStart == j && under[j] > most) { most = under[j]; limb = j; }
    int leafKept = 0, cardKept = 0, mismatch = 0, notComplement = 0, onLimb = 0;
    float b = 0.35f;
    if (limb >= 0) {
      var inLimb = new bool[n];
      for (int j = 0; j < n; j++) inLimb[j] = j == limb || (segs[j].parent >= 0 && inLimb[segs[j].parent]);
      var stand = new uint[n]; var fall = new uint[n];
      for (int j = 0; j < n; j++) {
        stand[j] = j == limb ? ShrubCut.PackRange(0f, b) : inLimb[j] ? ShrubCut.Hidden : ShrubCut.Whole;
        fall[j] = j == limb ? ShrubCut.PackRange(b, 1f) : inLimb[j] ? ShrubCut.Whole : ShrubCut.Hidden;
      }
      var cb = new ShrubDrivenBook(2, 1, n);
      cb.ReserveCut(0, out int r0); cb.SetRanges(0, stand, n, out _);
      cb.ReserveCut(1, out int r1); cb.SetRanges(1, fall, n, out _);
      float bh = ShrubCut.Dequantize(ShrubCut.Quantize(b));
      void Test(ShrubLeaf[] ls, ref int kept) {
        if (ls == null) return;
        foreach (var l in ls) {
          int sg = (int)(l.segmentT & 0xFFFFFu); float t = (l.segmentT >> 20) * (1f / 4095f);
          bool ks = ShrubCut.Keeps(cb.Ranges[r0 * n + sg], t), kf = ShrubCut.Keeps(cb.Ranges[r1 * n + sg], t);
          bool expect = sg == limb ? t < bh : !inLimb[sg];   // independent of the packing: the limb's own rule
          if (sg == limb) onLimb++;
          if (ks != expect) mismatch++;
          if (ks == kf) notComplement++;
          if (ks) kept++;
        }
      }
      Test(d.Leaves, ref leafKept);
      Test(d.Cards, ref cardKept);
    }
    else fails.Add("no level-1 limb");
    // a partial range where the leaves are: the segment holding the most leaves + cards, (0, 0.5) on one instance and
    // (0.5, 1) on the other (the limb's first segment above is often bare)
    int pSeg = -1, pOn = 0, pKept = 0, pMis = 0, pNotC = 0;
    {
      var cnt = new int[n];
      foreach (var l in d.Leaves ?? new ShrubLeaf[0]) cnt[l.segmentT & 0xFFFFFu]++;
      foreach (var l in d.Cards ?? new ShrubLeaf[0]) cnt[l.segmentT & 0xFFFFFu]++;
      for (int j = 0; j < n; j++) if (pSeg < 0 || cnt[j] > cnt[pSeg]) pSeg = j;
      var lo = new uint[n]; var hi = new uint[n];
      for (int j = 0; j < n; j++) { lo[j] = j == pSeg ? ShrubCut.PackRange(0f, 0.5f) : ShrubCut.Whole; hi[j] = j == pSeg ? ShrubCut.PackRange(0.5f, 1f) : ShrubCut.Hidden; }
      foreach (var ls in new[] { d.Leaves, d.Cards }) {
        if (ls == null) continue;
        foreach (var l in ls) {
          int sg = (int)(l.segmentT & 0xFFFFFu); float t = (l.segmentT >> 20) * (1f / 4095f);
          bool kl = ShrubCut.Keeps(lo[sg], t), kh = ShrubCut.Keeps(hi[sg], t);
          bool expect = sg != pSeg || t < 0.5f;
          if (sg == pSeg) { pOn++; if (kl) pKept++; }
          if (kl != expect) pMis++;
          if (kl == kh) pNotC++;
        }
      }
    }
    Console.WriteLine($"CUT seed {seed}: partial on seg {pSeg} (0, 0.5): {pKept}/{pOn} of its leaves + cards kept | mismatches {pMis} | complement {pNotC == 0}");
    Ok(pMis == 0 && pNotC == 0 && pOn > 0 && pKept > 0 && pKept < pOn, "partial range");
    Ok(mismatch == 0, "cut keeps the wrong leaves x" + mismatch);
    // fix round 1: the bark skirt at the lab's cut (limb's first segment at 0.35, both sides): every clamped vertex of
    // that segment (rings, collar, fillet / skirt / buried) on the cut plane and within the ring radius there
    // (ShrubCut.CutBarkPoint = Shrub.shader); "before" = the round-0 slide (radial kept)
    if (limb >= 0 && d.BarkGeometry != null && d.BarkGeometry.Uv1 != null) {
      var bg = d.BarkGeometry; var sl = segs[limb];
      int clamped = 0, fillet = 0; float worstOld = 0f, worstNew = 0f, worstPlane = 0f;
      var nextAx = ShrubCut.NextOnAxis(segs);
      var one = new uint[n];
      foreach (uint rng in new[] { ShrubCut.PackRange(0f, b), ShrubCut.PackRange(b, 1f) })
        for (int vi = 0; vi < bg.Positions.Length; vi++) {
          if ((int)(bg.Uv1[vi].x + 0.5f) != limb) continue;
          float t = bg.Uv1[vi].y;
          for (int j = 0; j < n; j++) one[j] = ShrubCut.Whole;
          one[limb] = rng;
          if (!ShrubCut.BarkVertex(segs, nextAx, one, 0, bg.Positions[vi], bg.Uv0[vi], limb, t, out _, out float tc, out Vector3 pn)) continue;
          if (tc == t) continue;
          clamped++;
          if (bg.Uv2 != null && bg.Uv2[vi].z > 0f) fillet++;
          float ring = sl.axisRadius0.w + (sl.sideRadius1.w - sl.axisRadius0.w) * tc;
          Vector3 c = sl.PointAt(tc), ax = sl.Axis;
          Vector3 dOld = bg.Positions[vi] - sl.PointAt(t);
          worstOld = Math.Max(worstOld, (dOld - ax * Vector3.Dot(dOld, ax)).magnitude / ring);
          Vector3 dn = pn - c;
          worstNew = Math.Max(worstNew, (dn - ax * Vector3.Dot(dn, ax)).magnitude / ring);
          worstPlane = Math.Max(worstPlane, Math.Abs(Vector3.Dot(dn, ax)));
        }
      Console.WriteLine($"CUT seed {seed}: skirt at seg {limb} t {b:F2}: {clamped} clamped bark vertices ({fillet} fillet) | radial / ring radius at tc: before {worstOld:F3}, now {worstNew:F4} | off the cut plane {worstPlane * 1000f:F3} mm");
      Ok(clamped > 0 && worstNew <= 1.0001f && worstPlane < 1e-4f, "bark skirt past the cross-section");
    }
    Ok(notComplement == 0, "inverse range not the complement x" + notComplement);
    Console.WriteLine($"CUT seed {seed}: limb seg {limb} ({most} segs) at {b:F2} | leaves kept {leafKept}/{(d.Leaves != null ? d.Leaves.Length : 0)}, cards kept {cardKept}/{(d.Cards != null ? d.Cards.Length : 0)}, on the cut segment {onLimb} | mismatches {mismatch} | complement {notComplement == 0} | book+pack {(fails.Count == 0 ? "ok" : "FAIL")}");
    foreach (var f in fails) Console.WriteLine("     CUT FAIL " + f);
  }

  // Task 7f fix round 1 (the consumer's review A): bark kept across a cut, per LOD. For sampled segments k of wood
  // > 2 cm radius that continue an axis: the piece side (k (0.05, 1), its subtree whole, the rest hidden) and the stub
  // side (k (0, 0.95), its subtree hidden, the rest whole). A triangle is kept when its three vertices are (the
  // ShrubCut.BarkVertex rule = Shrub.shader); each kept triangle touching k covers [min, max] of its vertices' t on k
  // (the next segment on the axis = 1, the previous = 0). Hole = the part of k's range no kept triangle covers (cm).
  // "before" = round 0 (a hidden segment's vertex is NaN, no neighbour walk, caps kept).
  static void CutHoles(ShrubData d, uint seed) {
    var segs = d.Segments; int n = segs.Length;
    var next = ShrubCut.NextOnAxis(segs);
    var cand = new List<int>();
    for (int k = 0; k < n; k++) { int p = segs[k].parent; if (p >= 0 && segs[p].axisStart == segs[k].axisStart && segs[k].axisRadius0.w > 0.02f) cand.Add(k); }
    int step = Math.Max(1, cand.Count / 120);
    var samples = new List<int>(); for (int i = 0; i < cand.Count; i += step) samples.Add(cand[i]);
    var geos = new List<ShrubBarkGeometry> { d.BarkGeometry }; if (d.BarkLodGeometry != null) geos.AddRange(d.BarkLodGeometry);
    var ranges = new uint[n]; var inSub = new bool[n];
    bool allOk = true;
    for (int lod = 0; lod < geos.Count && lod < 3; lod++) {
      var g = geos[lod];
      // triangles per segment (any vertex's)
      var triOf = new List<int>[n]; for (int j = 0; j < n; j++) triOf[j] = new List<int>();
      for (int tri = 0; tri < g.Indices.Length / 3; tri++) {
        int a0 = (int)(g.Uv1[g.Indices[3 * tri]].x + 0.5f), a1 = (int)(g.Uv1[g.Indices[3 * tri + 1]].x + 0.5f), a2 = (int)(g.Uv1[g.Indices[3 * tri + 2]].x + 0.5f);
        triOf[a0].Add(tri); if (a1 != a0) triOf[a1].Add(tri); if (a2 != a0 && a2 != a1) triOf[a2].Add(tri);
      }
      foreach (bool piece in new[] { true, false }) {
        var holesNew = new List<float>(); var holesOld = new List<float>(); int goneNew = 0, goneOld = 0;
        foreach (int k in samples) {
          for (int j = 0; j < n; j++) inSub[j] = j == k || (segs[j].parent >= 0 && inSub[segs[j].parent]);
          for (int j = 0; j < n; j++) ranges[j] = j == k ? (piece ? ShrubCut.PackRange(0.05f, 1f) : ShrubCut.PackRange(0f, 0.95f))
                                                        : piece ? (inSub[j] ? ShrubCut.Whole : ShrubCut.Hidden) : (inSub[j] ? ShrubCut.Hidden : ShrubCut.Whole);
          ShrubCut.UnpackRange(ranges[k], out float lo, out float hi);
          int prev = segs[k].parent; uint nx = next[k];
          // the window: k and up to 5 segments each way on its axis
          var win = new HashSet<int> { k };
          { int j = k; for (int st = 0; st < 5; st++) { uint q = next[j]; if (q == ShrubCut.NoSegment) break; j = (int)q; win.Add(j); } }
          { int j = k; for (int st = 0; st < 5; st++) { int q = segs[j].parent; if (q < 0 || segs[q].axisStart != segs[k].axisStart) break; j = q; win.Add(j); } }
          var tris = new HashSet<int>(); foreach (int j in win) foreach (int tri in triOf[j]) tris.Add(tri);
          for (int pass = 0; pass < 2; pass++) {
            bool newRule = pass == 0;
            var iv = new List<(float, float)>();
            foreach (int tri in tris) {
              float mn = 2f, mx = -1f; bool ok = true, touches = false;
              for (int c = 0; c < 3 && ok; c++) {
                int vi = (int)g.Indices[3 * tri + c];
                int sg = (int)(g.Uv1[vi].x + 0.5f); float t = g.Uv1[vi].y;
                int so; float to;
                if (newRule) { if (!ShrubCut.BarkVertex(segs, next, ranges, 0, g.Positions[vi], g.Uv0[vi], sg, t, out so, out to, out _)) { ok = false; break; } }
                else { if (!ShrubCut.ClampT(ranges[sg], t, out to)) { ok = false; break; } so = sg; }
                float u;
                if (so == k) { u = to; touches = true; } else if (nx != ShrubCut.NoSegment && so == (int)nx) u = 1f; else if (so == prev) u = 0f; else { ok = false; break; }
                mn = Math.Min(mn, u); mx = Math.Max(mx, u);
              }
              if (ok && touches && mx > mn) iv.Add((mn, mx));
            }
            iv.Sort();
            float covered = 0f, cur = lo;
            foreach (var (a, bb) in iv) { float a2 = Math.Max(a, cur), b2 = Math.Min(bb, hi); if (b2 > a2) { covered += b2 - a2; cur = b2; } }
            float hole = (hi - lo - covered) * segs[k].Length * 100f;
            if (newRule) { holesNew.Add(hole); if (covered <= 1e-6f) goneNew++; } else { holesOld.Add(hole); if (covered <= 1e-6f) goneOld++; }
          }
        }
        string Q(List<float> h) { if (h.Count == 0) return "-"; h.Sort(); return $"{h[h.Count / 2]:F1}/{h[(int)(0.9f * (h.Count - 1))]:F1}/{h[h.Count - 1]:F1}"; }
        float worstNew = holesNew.Count > 0 ? holesNew.Max() : 0f;
        Console.WriteLine($"CUTHOLE seed {seed} LOD{lod} {(piece ? "piece (0.05,1)" : "stub (0,0.95)")}: {samples.Count} cuts | hole cm median/90%/max before {Q(holesOld)} ({goneOld} gone), now {Q(holesNew)} ({goneNew} gone)");
        if (worstNew > 0.05f || goneNew > 0) allOk = false;
      }
    }
    Console.WriteLine("CUTHOLE seed " + seed + ": " + (allOk ? "no hole" : "HOLE"));
  }

  // Task 7f fix round 2 (the consumer's test of aa3aecfd): one instance showing both sides of a gap. Per sampled axis
  // (>= 8 segments, > 2 cm): a crack (seg m (0, 0.45) run 0 | m+1 (0.3, 1) run 1), a splinter (m hidden between run 0
  // and run 1) and alternating pieces (pieces 1 and 3 of four: runs 1 and 2); side branches follow their attach point
  // (whole, run 0 = their own axis, or hidden). Each bark vertex goes through ShrubCut.BarkVertex (= the _SHRUB_CUT
  // vertex); a triangle with all three vertices finite is drawn, then ShrubCut.BridgeClipped (= ShrubCutClip) at its
  // centroid and six inside points (down to 1 % from a corner). Bridge = one axis, two runs: drawn before (aa3aecfd), must be clipped now. Joint
  // triangles (two axes, two runs) are counted apart and must be kept.
  static List<(float, float)> Merge(List<(float, float)> l) {
    var r = new List<(float, float)>(); var s = new List<(float, float)>(l); s.Sort();
    foreach (var (a, b) in s) { if (r.Count > 0 && a <= r[r.Count - 1].Item2) r[r.Count - 1] = (r[r.Count - 1].Item1, Math.Max(r[r.Count - 1].Item2, b)); else r.Add((a, b)); }
    return r;
  }
  static List<(float, float)> Inter2(List<(float, float)> a, List<(float, float)> b) {
    var r = new List<(float, float)>();
    foreach (var x in a) foreach (var y in b) { float lo = Math.Max(x.Item1, y.Item1), hi = Math.Min(x.Item2, y.Item2); if (hi > lo) r.Add((lo, hi)); }
    return Merge(r);
  }
  static float Inter(List<(float, float)> a, List<(float, float)> b) { float t = 0f; foreach (var x in Inter2(a, b)) t += x.Item2 - x.Item1; return t; }

  static void Bridges(ShrubData d, uint seed) {
    var segs = d.Segments; int n = segs.Length;
    var next = ShrubCut.NextOnAxis(segs);
    var chains = new List<List<int>>();
    for (int a = 0; a < n; a++) {
      if (segs[a].axisStart != a || segs[a].axisRadius0.w <= 0.02f) continue;
      var c = new List<int> { a }; int j = a;
      while (next[j] != ShrubCut.NoSegment) { j = (int)next[j]; c.Add(j); }
      if (c.Count >= 8) chains.Add(c);
    }
    int stepC = Math.Max(1, chains.Count / 24);
    var geos = new List<ShrubBarkGeometry> { d.BarkGeometry }; if (d.BarkLodGeometry != null) geos.AddRange(d.BarkLodGeometry);
    var ranges = new uint[n]; var wholeRanges = new uint[n]; for (int j = 0; j < n; j++) wholeRanges[j] = ShrubCut.Whole; var chainPos = new int[n]; var attachSeg = new int[n]; var attachT = new float[n];
    string[] names = { "crack (0,0.45)|(0.3,1)", "splinter (seg hidden)", "pieces 1+3 of 4",
                       "one-ring k, hidden before | crack (0,0.15)|(0.05,1)", "two cracks around one-ring k (0,0.6)|(0.2,0.35)|(0.05,1)" };
    // inside points (every vertex weighted): on the edge joining two vertices of the provoking run the run does not vary
    // (that edge is the sliver's base: the clip leaves a strip within 2.5e-4 of a run step of it)
    var bc = new[] { new Vector3(1f / 3f, 1f / 3f, 1f / 3f), new Vector3(0.6f, 0.2f, 0.2f), new Vector3(0.2f, 0.6f, 0.2f), new Vector3(0.2f, 0.2f, 0.6f),
                     new Vector3(0.98f, 0.01f, 0.01f), new Vector3(0.01f, 0.98f, 0.01f), new Vector3(0.01f, 0.01f, 0.98f) };
    bool allOk = true, covOk = true;
    for (int lod = 0; lod < geos.Count && lod < 3; lod++) {
      var g = geos[lod]; int nv = g.Positions.Length, nt = g.Indices.Length / 3;
      var ok = new bool[nv]; var run = new int[nv]; var ax = new int[nv]; var pos = new Vector3[nv]; var so = new int[nv]; var to = new float[nv];
      var rings = ShrubCut.RingSpans(g, n);
      for (int cs = 0; cs < 5; cs++) {
        int found = 0, jOne = 0; float bound = 0f; float vMin0 = 1e9f, vMax0 = 0f, vMinB = 1e9f, vMaxB = 0f, vMinN = 1e9f, vMaxN = 0f;
        long kept = 0, bridges = 0, bridgesKept = 0, joint = 0, jointClipped = 0; float longest = 0f; int axes = 0;
        var miss = new float[2]; var missRel = new float[2]; var worstAt = new string[] { "", "" }; var lost = new int[2]; float maxSlide = 0f; int segsMeasured = 0;
        for (int ci = 0; ci < chains.Count; ci += stepC) {
          var c = chains[ci]; int L = c.Count; axes++;
          for (int j = 0; j < n; j++) chainPos[j] = -1;
          for (int k = 0; k < L; k++) chainPos[c[k]] = k;
          // per segment: the chain segment it hangs from (-1 none) and the t there
          for (int j = 0; j < n; j++) {
            attachSeg[j] = -1;
            if (chainPos[j] >= 0) continue;
            int p = segs[j].parent;
            if (p < 0) continue;
            if (chainPos[p] >= 0 && segs[j].axisStart == j) { attachSeg[j] = p; attachT[j] = segs[j].wind.w; }
            else if (attachSeg[p] >= 0) { attachSeg[j] = attachSeg[p]; attachT[j] = attachT[p]; }
          }
          int m = L / 2, q1 = L / 4, q2 = L / 2, q3 = 3 * L / 4;
          if (cs >= 3) {   // fix round 4: k = a segment with its end ring only at this LOD (rings y < 0), nearest the middle
            m = -1;
            for (int dd = 0; dd < L && m < 0; dd++) foreach (int cand in new[] { L / 2 + dd, L / 2 - dd - 1 })
              if (m < 0 && cand >= 2 && cand < L - 2 && rings[c[cand]].y < 0f) m = cand;
            if (m < 0) continue;
            found++;
            if (rings[c[m + 1]].y < 0f) {   // j has its end ring only too: no slide possible (CrackJoint 3 / 4), the
              jOne++;                       // smaller side is lost: the bound = min of k's and j's kept lengths
              float rk = 0.15f, rj = 0.95f;   // kept: (0,0.15) or (0.2,0.35) on k, (0.05,1) on j
              bound = Math.Max(bound, Math.Min(rk * segs[c[m]].pivotLength.w, rj * segs[c[m + 1]].pivotLength.w));
            }
          }
          for (int k = 0; k < L; k++) {
            uint r;
            if (cs == 0) r = k < m ? ShrubCut.Whole : k == m ? ShrubCut.PackRange(0f, 0.45f, 0) : k == m + 1 ? ShrubCut.PackRange(0.3f, 1f, 1) : ShrubCut.PackRange(0f, 1f, 1);
            else if (cs == 1) r = k < m ? ShrubCut.Whole : k == m ? ShrubCut.Hidden : ShrubCut.PackRange(0f, 1f, 1);
            else if (cs == 3) r = k < m - 1 ? ShrubCut.Whole : k == m - 1 ? ShrubCut.Hidden : k == m ? ShrubCut.PackRange(0f, 0.15f, 1)
                                : k == m + 1 ? ShrubCut.PackRange(0.05f, 1f, 2) : ShrubCut.PackRange(0f, 1f, 2);
            else if (cs == 4) r = k < m - 1 ? ShrubCut.Whole : k == m - 1 ? ShrubCut.PackRange(0f, 0.6f, 0) : k == m ? ShrubCut.PackRange(0.2f, 0.35f, 1)
                                : k == m + 1 ? ShrubCut.PackRange(0.05f, 1f, 2) : ShrubCut.PackRange(0f, 1f, 2);
            else r = k < q1 ? ShrubCut.Hidden : k == q1 ? ShrubCut.PackRange(0.5f, 1f, 1) : k < q2 ? ShrubCut.PackRange(0f, 1f, 1)
                   : k == q2 ? ShrubCut.PackRange(0f, 0.5f, 1) : k < q3 ? ShrubCut.Hidden : k == q3 ? ShrubCut.PackRange(0.5f, 1f, 2) : ShrubCut.PackRange(0f, 1f, 2);
            ranges[c[k]] = r;
          }
          for (int j = 0; j < n; j++) if (chainPos[j] < 0)
            ranges[j] = attachSeg[j] < 0 || ShrubCut.Keeps(ranges[attachSeg[j]], attachT[j]) ? ShrubCut.Whole : ShrubCut.Hidden;
          // -1 = the uncut tree (the control: what this measure sees drawn without a cut), 0 = fix round 2 (no
          // crack-joint rule), 1 = now. Missing = the part of the kept range the control draws that the cut does not.
          var covW = new List<(float, float)>[L];
          for (int pass = -1; pass < 2; pass++) {
          bool now = pass == 1;
          var rgs = pass < 0 ? wholeRanges : ranges;
          for (int vi = 0; vi < nv; vi++) {
            int sg = (int)(g.Uv1[vi].x + 0.5f);
            ok[vi] = ShrubCut.BarkVertex(segs, next, rgs, 0, now ? rings : null, g.Positions[vi], g.Uv0[vi], sg, g.Uv1[vi].y, out so[vi], out to[vi], out pos[vi], out run[vi]);
            ax[vi] = segs[so[vi]].axisStart;
            if (now && ok[vi] && so[vi] == sg && pass >= 0) {   // a ring slid along its own segment beyond the plain clamp
              ShrubCut.UnpackRange(ranges[sg], out float rs0, out float re0); float tcl = Math.Clamp(g.Uv1[vi].y, rs0, re0);
              maxSlide = Math.Max(maxSlide, Math.Abs(to[vi] - tcl) * segs[sg].pivotLength.w);
            }
          }
          // COVERAGE: per kept chain segment, the part of its range drawn (union over drawn, unclipped triangles of the
          // chain; a vertex past / before the segment counts as its t 1 / 0)
          var cov = new List<(float, float)>[L]; for (int k = 0; k < L; k++) cov[k] = new List<(float, float)>();
          for (int tri = 0; tri < nt; tri++) {
            int i0 = (int)g.Indices[3 * tri], i1 = (int)g.Indices[3 * tri + 1], i2 = (int)g.Indices[3 * tri + 2];
            if (!ok[i0] || !ok[i1] || !ok[i2]) continue;
            // off the chain: before it (-1) - only for the axis start, whose base joins the parent's bark (the fillet
            // triangles go to the parent axis' segments); elsewhere a side branch's skirt, not this axis' wood
            int c0 = chainPos[so[i0]], c1 = chainPos[so[i1]], c2 = chainPos[so[i2]];
            if ((c0 < 0 || c1 < 0 || c2 < 0) && Math.Max(c0, Math.Max(c1, c2)) != 0) continue;
            if (ShrubCut.BridgeClipped(new Vector3(run[i0], run[i1], run[i2]), new Vector3(ax[i0], ax[i1], ax[i2]), bc[0])) continue;
            // bark V scale (fix round 4): |dV| / along-stem distance on chain edges touching a moved vertex (the uncut
            // control: every edge); before = V unchanged (fix round 3), now = V + ShrubCut.BarkAlongShift
            foreach (var (ea, eb) in new[] { (i0, i1), (i1, i2), (i2, i0) }) {
              if (chainPos[so[ea]] < 0 || chainPos[so[eb]] < 0) continue;
              bool moved(int vi) => so[vi] != (int)(g.Uv1[vi].x + 0.5f) || to[vi] != g.Uv1[vi].y;
              if (pass >= 0 && !moved(ea) && !moved(eb)) continue;
              float A(int vi) => segs[so[vi]].wind.y + to[vi] * segs[so[vi]].pivotLength.w;
              float dA = Math.Abs(A(ea) - A(eb)); if (dA < 0.01f) continue;
              float dV0 = Math.Abs(g.Uv0[ea].y - g.Uv0[eb].y) / dA;
              float S(int vi) => ShrubCut.BarkAlongShift(segs, (int)(g.Uv1[vi].x + 0.5f), g.Uv1[vi].y, so[vi], to[vi]);
              float dV1 = Math.Abs(g.Uv0[ea].y + S(ea) - g.Uv0[eb].y - S(eb)) / dA;
              if (pass < 0) { vMin0 = Math.Min(vMin0, dV0); vMax0 = Math.Max(vMax0, dV0); }
              else if (now) { vMinB = Math.Min(vMinB, dV0); vMaxB = Math.Max(vMaxB, dV0); vMinN = Math.Min(vMinN, dV1); vMaxN = Math.Max(vMaxN, dV1); }
            }
            int lo = Math.Min(c0, Math.Min(c1, c2)), hi = Math.Max(c0, Math.Max(c1, c2));
            for (int k = Math.Max(lo, 0); k <= hi; k++) {
              float U(int ck, int vi) => ck > k ? 1f : ck < k ? 0f : to[vi];
              float u0 = U(c0, i0), u1 = U(c1, i1), u2 = U(c2, i2);
              float mn = Math.Min(u0, Math.Min(u1, u2)), mx = Math.Max(u0, Math.Max(u1, u2));
              if (mx > mn) cov[k].Add((mn, mx));
            }
          }
          if (pass < 0) { for (int k = 0; k < L; k++) covW[k] = Merge(cov[k]); continue; }
          for (int k = 0; k < L; k++) {
            ShrubCut.UnpackRange(ranges[c[k]], out float rs1, out float re1);
            if (!(rs1 < re1)) continue;
            if (now) segsMeasured++;
            var cm = Merge(cov[k]);
            float want = Inter(covW[k], new List<(float, float)> { (rs1, re1) });
            float covered = Inter(Inter2(cm, covW[k]), new List<(float, float)> { (rs1, re1) });
            float lenK = segs[c[k]].pivotLength.w, missing = Math.Max(0f, want - covered) * lenK;
            // relative to the ring spacing there (this LOD: the segment's longest ring interval, as t)
            float spacing = Math.Max(1f - Math.Max(rings[c[k]].y, 0f), rings[c[k]].x) * lenK;
            if (missing > miss[pass]) worstAt[pass] = $" at axis pos {k}/{L} ({ShrubCut.RunOf(ranges[c[k]])}: {rs1:F3}..{re1:F3}, drawn {covered:F3}, rings {rings[c[k]].x:F3}/{rings[c[k]].y:F3})";
            miss[pass] = Math.Max(miss[pass], missing);
            if (spacing > 1e-6f) missRel[pass] = Math.Max(missRel[pass], missing / spacing);
            if (covered <= 1e-6f) lost[pass]++;
          }
          if (!now) continue;
          for (int tri = 0; tri < nt; tri++) {
            int i0 = (int)g.Indices[3 * tri], i1 = (int)g.Indices[3 * tri + 1], i2 = (int)g.Indices[3 * tri + 2];
            if (!ok[i0] || !ok[i1] || !ok[i2]) continue;
            kept++;
            if (run[i0] == run[i1] && run[i1] == run[i2]) continue;
            var rv = new Vector3(run[i0], run[i1], run[i2]); var av = new Vector3(ax[i0], ax[i1], ax[i2]);
            bool anyDrawn = false, allDrawn = true;
            foreach (var b in bc) { bool clipped = ShrubCut.BridgeClipped(rv, av, b); anyDrawn |= !clipped; allDrawn &= !clipped; }
            if (ax[i0] == ax[i1] && ax[i1] == ax[i2]) {
              bridges++; if (anyDrawn) bridgesKept++;
              longest = Math.Max(longest, Math.Max((pos[i0] - pos[i1]).magnitude, Math.Max((pos[i1] - pos[i2]).magnitude, (pos[i2] - pos[i0]).magnitude)));
            } else { joint++; if (!allDrawn) jointClipped++; }
          }
          }
        }
        if (cs >= 3) Console.WriteLine($"ONERING seed {seed} LOD{lod} {names[cs]}: k found on {found} of {axes} axes (next segment one-ring too: {jOne}{(jOne > 0 ? $", bound {bound * 100f:F1} cm = the smaller side's kept length" : "")})");
        if (vMinN < 1e8f) Console.WriteLine($"BARKV seed {seed} LOD{lod} {names[cs]}: |dV| / along on edges at moved rings: uncut {vMin0:F2}..{vMax0:F2} | before {vMinB:F2}..{vMaxB:F2} -> now {vMinN:F2}..{vMaxN:F2}");
        Console.WriteLine($"BRIDGE seed {seed} LOD{lod} {names[cs]}: {axes} axes | drawn tris {kept} | bridges before {bridges} (longest edge {longest:F2} m at rest) -> drawn now {bridgesKept} | joint tris across runs {joint} (clipped {jointClipped})");
        Console.WriteLine($"COVERAGE seed {seed} LOD{lod}{(lod > 1 ? " (not drawn for cut instances: LOD1 at the coarsest)" : "")} {names[cs]}: {segsMeasured} kept segments | worst missing before {miss[0] * 100f:F1} cm ({missRel[0]:F2} ring spacings, {lost[0]} segments lost{worstAt[0]}) -> now {miss[1] * 100f:F1} cm ({missRel[1]:F2}, {lost[1]} lost{worstAt[1]}) | max ring slide {maxSlide * 100f:F1} cm");
        if (bridgesKept > 0 || jointClipped > 0) allOk = false;
        if (miss[1] > 0.005f + bound && lod <= 1) covOk = false;   // cut instances draw LOD0 / LOD1 only (CSInstanceCull)
      }
    }
    Console.WriteLine("BRIDGE seed " + seed + ": " + (allOk ? "no bridge" : "BRIDGE LEFT"));
    Console.WriteLine("COVERAGE seed " + seed + ": " + (covOk ? "no kept wood missing (> 5 mm, beyond the ONERING bound where both sides of a crack have one ring) at the LODs a cut instance draws (0, 1)" : "WOOD MISSING"));
  }

  static void TreeCost7d(ShrubData d, ShrubBuildSettings s) {
    float focal = ShrubLeafLod.FocalPixels(60f, 1080);
    var px = ShrubLeafLod.CardLodPixels(new Vector2(ShrubLeafLod.NearPixels, ShrubLeafLod.MidPixels), s, d.CardKind);
    float[] Ds = { 15f, 50f, 100f };
    bool clumps = d.Cards.Length > 0;
    var tot = new float[3]; var oldS = new float[3]; var newS = new float[3];
    var det = new System.Text.StringBuilder("     TREECOST7D detail");
    Vector3 mn = Vector3.one * 1e9f, mx = -mn;
    foreach (var p in d.BarkGeometry.Positions) { mn = Vector3.Min(mn, p); mx = Vector3.Max(mx, p); }
    foreach (var v in d.Volumes) { mn = Vector3.Min(mn, v.Centre); mx = Vector3.Max(mx, v.Centre); }
    Vector3 c = 0.5f * (mn + mx);
    ShrubBarkGeometry[] lods = { d.BarkGeometry, d.BarkLodGeometry[0], d.BarkLodGeometry[1] };
    for (int k = 0; k < 3; k++) {
      Vector3 eye = new Vector3(Ds[k], 1.7f, 0f);
      float db = Vector3.Distance(eye, c), half = 0.5f * TsBarkFade;
      int a = db < TsBark1 ? 0 : db < TsBark2 ? 1 : 2, b = -1;
      if (Math.Abs(db - TsBark1) < half) { a = 0; b = 1; } else if (Math.Abs(db - TsBark2) < half) { a = 1; b = 2; }
      float bark = lods[a].Positions.Length + (b >= 0 ? lods[b].Positions.Length : 0);
      var n = new int[3];   // near, far, mid
      float verts = 0f;
      void Count(ShrubLeaf[] list, float s0, float s1, float kfar, bool cards) {
        for (int i = 0; i < list.Length; i++) {
          var l = list[i];
          float dl = Vector3.Distance(eye, d.Volumes[l.Volume].Centre);
          float keep = Mathf.Lerp(1f, kfar, Smooth(s0, Math.Max(s1, s0 + 1e-3f), dl));
          if (l.Rank >= keep) continue;
          float g = ShrubLeafLod.Grow(keep);
          int lod = ShrubLeafLod.Pick(l.BladeLength, g, 1f, dl, focal, ShrubLook.DryHue((uint)i * 0x2C1B3C6Du + 0x297A2D39u), px);
          n[lod]++; verts += ShrubLeafLod.Vertices(lod);
          // shadows (all in the sun's frustum)
          bool casts = dl < UrpShadowDistance && (cards || !clumps || dl < ShrubTreeScale.LooseShadowDistance);
          if (!casts) continue;
          oldS[k] += ShrubLeafLod.OldFarVertices;
          if (cards || l.Rank < keep * ShrubLeafLod.ShadowKeep) newS[k] += ShrubLeafLod.QuadVertices;
        } }
      float t0 = clumps ? ShrubTreeScale.LooseThinStart : TsThinStart, t1 = clumps ? ShrubTreeScale.LooseThinEnd : TsThinEnd, kf = clumps ? ShrubTreeScale.LooseKeepFar : TsKeepFar;
      Count(d.Leaves, t0, t1, kf, false);
      int ln = n[0], lf = n[1], lm = n[2]; n[0] = n[1] = n[2] = 0;
      Count(d.Cards, ShrubTreeScale.CardThinStart, ShrubTreeScale.CardThinEnd, ShrubTreeScale.CardKeepFar, true);
      tot[k] = bark + verts;
      det.Append($" | {Ds[k]:F0} m leaves near/mid/far {ln}/{lm}/{lf} cards {n[0]}/{n[2]}/{n[1]}");
    }
    Console.WriteLine($"     TREECOST7D verts at 15 / 50 / 100 m: {tot[0]:F0} / {tot[1]:F0} / {tot[2]:F0} (bark LOD + leaf LOD 18 / 6 / 4 by pixels), old oak LOD0 27000 -> x{tot[1] / OldOakLod0:F2} / x{tot[2] / OldOakLod0:F2}");
    Console.WriteLine(det.ToString());
    Console.WriteLine($"     SHADOWCOST leaf caster verts at 15 / 50 / 100 m: old {oldS[0]:F0} / {oldS[1]:F0} / {oldS[2]:F0} -> new {newS[0]:F0} / {newS[1]:F0} / {newS[2]:F0}");
    // the pads: every leaf's sphere centre (its twig point at rest) inside its pad's sphere, radius included
    var pb = ShrubLeafLod.PadBounds(d, false);
    float worst = 0f, meanR = 0f; int bad = 0;
    for (int i = 0; i < d.Leaves.Length; i++) {
      var l = d.Leaves[i]; var vol = d.Volumes[l.Volume];
      Vector3 at = d.Segments[vol.attachSegment].PointAt(vol.radii.w), tw = d.Segments[l.Segment].PointAt(l.T);
      float need = (tw - at).magnitude + l.BladeLength + l.PetioleLength, have = pb[l.Volume].x + pb[l.Volume].y;
      worst = Math.Max(worst, need - have); if (need > have + 1e-4f) bad++;
    }
    foreach (var v in pb) meanR += v.x + v.y;
    Console.WriteLine($"     PADS {d.Volumes.Length} pads, mean radius {meanR / Math.Max(1, pb.Length):F2} m, rest leaves outside {bad} (worst {worst:F3} m)");
    // the pad pre-cull's saving (fix round 1, item 8): a 1080p 16:9 60 deg camera at the eye looking level at the
    // tree's box centre height (so the crown top leaves the frame up close); camera test only (frustum + the thinning's
    // keep 0; no Hi-Z; the shadow casters' sweep can keep a pad alive within the shadow distance)
    var pk = ShrubLeafLod.PadBounds(d, true);
    var padSb = new System.Text.StringBuilder("     PADCOST camera");
    foreach (float D in new[] { 15f, 50f }) {
      Vector3 eye = new Vector3(D, c.y, 0f), fwd = (new Vector3(c.x, c.y, c.z) - eye).normalized;
      float tv = Mathf.Tan(30f * Mathf.Deg2Rad), th = tv * 16f / 9f;
      Vector3 right = Vector3.Cross(Vector3.up, fwd).normalized, up = Vector3.Cross(fwd, right);
      bool InFrustum(Vector3 p, float r) {
        Vector3 v = p - eye; float z = Vector3.Dot(v, fwd), x = Vector3.Dot(v, right), y = Vector3.Dot(v, up);
        if (z < -r) return false;
        float nx = 1f / Mathf.Sqrt(1f + th * th), ny = 1f / Mathf.Sqrt(1f + tv * tv);
        return (Mathf.Abs(x) - th * z) * nx <= r && (Mathf.Abs(y) - tv * z) * ny <= r;
      }
      void Run(ShrubLeaf[] list, Vector2[] bounds, float s0, float s1, float kfar, string name) {
        var culled = new bool[d.Volumes.Length]; int pads = 0;
        for (int v = 0; v < d.Volumes.Length; v++) {
          var vol = d.Volumes[v];
          float dv = Vector3.Distance(eye, vol.Centre);
          float keep = Mathf.Lerp(1f, kfar, Smooth(s0, Math.Max(s1, s0 + 1e-3f), dv));
          Vector3 at = d.Segments[vol.attachSegment].PointAt(vol.radii.w);
          culled[v] = keep <= 0f || !InFrustum(at, bounds[v].x + bounds[v].y * ShrubLeafLod.Grow(keep) + 0.02f);
          if (culled[v]) pads++;
        }
        int skipped = 0, keptSkipped = 0;
        foreach (var l in list) {
          if (!culled[l.Volume]) continue;
          skipped++;
          float dv = Vector3.Distance(eye, d.Volumes[l.Volume].Centre);
          if (l.Rank < Mathf.Lerp(1f, kfar, Smooth(s0, Math.Max(s1, s0 + 1e-3f), dv))) keptSkipped++;
        }
        padSb.Append($" | {D:F0} m {name}: pads culled {pads}/{d.Volumes.Length}, threads exit at the flag {skipped}/{list.Length} (of them past the rank test, whose sphere + frustum work the pad saves: {keptSkipped})");
      }
      bool cl = d.Cards.Length > 0;
      Run(d.Leaves, pb, cl ? ShrubTreeScale.LooseThinStart : TsThinStart, cl ? ShrubTreeScale.LooseThinEnd : TsThinEnd, cl ? ShrubTreeScale.LooseKeepFar : TsKeepFar, "leaves");
      if (cl) Run(d.Cards, pk, ShrubTreeScale.CardThinStart, ShrubTreeScale.CardThinEnd, ShrubTreeScale.CardKeepFar, "cards");
    }
    Console.WriteLine(padSb.ToString());
  }

  // GPU trees Task 7b (2026-12-23): clump cards - ShrubClumps.Check (= TreeTests Clump_*): pad cover, the cull sphere,
  // on its own volume's twigs, far cover; and the cards' size / bend / count ranges.
  static void Clumps(ShrubData d, ShrubBuildSettings s) {
    string fail = ShrubClumps.Check(d, s, out var st);
    float hMin = 1e9f, hMax = 0f, bMax = 0f, reach = 0f; var cells = new int[8];
    bool frond = ShrubCardKinds.FrondLike(d.CardKind);   // Task 7c: "side" = a frond's length
    foreach (var c in d.Cards) { float h = frond ? 0.5f * ShrubClumps.FrondLength(d, c) : ShrubClumps.HalfSize(d, c); hMin = Math.Min(hMin, h); hMax = Math.Max(hMax, h); bMax = Math.Max(bMax, c.PetioleLength); reach = Math.Max(reach, c.BladeLength); cells[c.Hash16 & 7]++; }
    Console.WriteLine($"     CLUMPS {(fail == null ? "ok" : "FAIL " + fail)} | {st} | {(frond ? "length" : "side")} {2f * hMin:F2}-{2f * hMax:F2} m {(frond ? "extra" : "bend")} <= {bMax:F3} m reach <= {reach:F2} m | cells {string.Join("/", cells)} | loose leaves {d.Leaves.Length}");
    if (frond && d.Cards.Length > 0)
    {
      // Task 7c fix 1: each frond's rest TIP angle (spine A, sag droop: tip - base = L (A - droop up)), degrees above level
      var deg = new List<float>(); int up0 = 0, up10 = 0;
      foreach (var c in d.Cards)
      {
        Vector3 A = c.Tip; float rise = A.y - ShrubLeafShapes.FrondDroop(c.Hash16);
        float a = Mathf.Atan2(rise, new Vector2(A.x, A.z).magnitude) * Mathf.Rad2Deg;
        deg.Add(a); if (a > 0.5f) up0++; if (a > 10f) up10++;
      }
      deg.Sort();
      Console.WriteLine($"     FRONDTIP grown {d.FrondGrown:F2} | tip angle median {deg[deg.Count / 2]:F1} deg (p5 {deg[(int)(0.05f * (deg.Count - 1))]:F1}, p95 {deg[(int)(0.95f * (deg.Count - 1))]:F1}) | up > 0.5 deg {100f * up0 / deg.Count:F1} % | up > 10 deg {100f * up10 / deg.Count:F1} %");
    }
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
      if (!ShrubBarkGeometry.IsRingVertex(g.Uv0[i])) { i++; continue; }
      int j = i + 1; while (j < n && g.Uv1[j].x == g.Uv1[i].x && g.Uv1[j].y == g.Uv1[i].y && g.Uv1[j].z == g.Uv1[i].z && g.Uv0[j].y == g.Uv0[i].y && ShrubBarkGeometry.IsRingVertex(g.Uv0[j])) j++;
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
      ShrubTubeCpu.RingAt(d, s, l.Segment, l.T, null, out Vector3 c, out _, out _);
      // Task 7c: a merged-crown leaf sits its rest offset (turned, so same length) away from the line: measure the rest
      float offLen = d.LeafOffsets ? (d.Volumes[l.Volume].AttachPoint + l.localPos - d.Segments[l.Segment].PointAt(l.T)).magnitude : 0f;
      wl = Math.Max(wl, Math.Abs((bb - c).magnitude - offLen)); }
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

  // GPU trees Task 3e (2026-12-23): joint fillets (ShrubJoint.Check + ShrubJoint.Gates = TreeTests Fillet_*) on the first variant seed: the
  // build with fillets, without the offset (rings + streams only) and with ShrubJoint off; LOD0 / LOD1 triangle deltas.
  static void Fillet(ShrubBuildSettings s, LSkeleton skel, uint seed) {
    if (!ShrubJoint.Active(s)) { Console.WriteLine("     fillet: off"); return; }
    bool sc = ShrubBuild.ShellCoreEnabled; ShrubBuild.ShellCoreEnabled = false;   // the default build
    string fail;
    ShrubJoint.Stats st;
    try { fail = ShrubJoint.Check(() => ShrubBuild.BuildFromSkeleton(skel, s, seed, false, null, Species.LeafShape), out st); }
    finally { ShrubBuild.ShellCoreEnabled = sc; }
    string gates = ShrubJoint.FailedGates(st);   // = TreeTests Fillet_* (ShrubJoint.Gates, the same Check(build) path)
    Console.WriteLine($"     FILLET {(fail == null ? "ok" : "FAIL " + fail)} | gates {(gates.Length == 0 ? "ok" : "FAIL " + gates)} | {st}");
  }

  // GPU trees Task 2 (2026-12-23): trunk sections on the first stem (segment 0's axis): its level-0 ring sides per bark LOD,
  // max/min radius about the centroid of its LOD0 ring nearest 1.3 m up, and the buttress ratio = the max radius of its
  // lowest ring above the stem base over that of its ring nearest buttressHeightRadii x base radius up (1.00-ish: round).
  static void Trunk(ShrubData d, ShrubBuildSettings s) {
    var rings = new List<(int sides, Vector3 c, float mx, float mn)>[3];
    var geos = new[] { d.BarkGeometry, d.BarkLodGeometry[0], d.BarkLodGeometry[1] };
    for (int l = 0; l < 3; l++) { var g = geos[l]; var list = new List<(int, Vector3, float, float)>(); int n = g.Positions.Length;
      for (int i = 0; i < n;) {
        if (!ShrubBarkGeometry.IsRingVertex(g.Uv0[i])) { i++; continue; }
        int j = i + 1; while (j < n && g.Uv1[j].x == g.Uv1[i].x && g.Uv1[j].y == g.Uv1[i].y && g.Uv1[j].z == g.Uv1[i].z && g.Uv0[j].y == g.Uv0[i].y && ShrubBarkGeometry.IsRingVertex(g.Uv0[j])) j++;
        int sides = j - i - 1, sg = (int)(g.Uv1[i].x + 0.5f);
        if (sides >= 3 && g.Uv1[i].z == 0f && d.Segments[sg].axisStart == 0) {
          Vector3 c = Vector3.zero; for (int k = 0; k < sides; k++) c += g.Positions[i + k]; c /= sides;
          float mx = 0f, mn = 1e9f; for (int k = 0; k < sides; k++) { float r = (g.Positions[i + k] - c).magnitude; mx = Math.Max(mx, r); mn = Math.Min(mn, r); }
          list.Add((sides, c, mx, mn)); }
        i = j; }
      rings[l] = list; }
    float y0 = d.Segments[0].Pivot.y, r0 = d.Segments[0].axisRadius0.w;
    (int sides, Vector3 c, float mx, float mn) Near(List<(int, Vector3, float, float)> L, float y) { var best = L[0]; foreach (var x in L) if (Math.Abs(x.Item2.y - y) < Math.Abs(best.Item2.y - y)) best = x; return best; }
    var at13 = Near(rings[0], y0 + 1.3f); var up = Near(rings[0], y0 + s.buttressHeightRadii * r0);
    var low = up; bool have = false; foreach (var x in rings[0]) if (x.c.y > y0 + 1e-4f && (!have || x.c.y < low.c.y)) { low = x; have = true; }
    Console.WriteLine($"     trunk: sides L0 {rings[0][0].sides} L1 {rings[1][0].sides} L2 {rings[2][0].sides} | ring max/min at 1.3 m {at13.mx / Math.Max(1e-9f, at13.mn):F2} | buttress ratio {low.mx / Math.Max(1e-9f, up.mx):F2}");
  }

  // GPU trees Task 4 (2026-12-23): bark damage (ShrubDamage). Off species: "damage: off". On: strips on this seed, the
  // share of LOD0 bark vertices with dry wood (UV1.w >= 0.5) and with a callus lip (0.15 .. 0.5), the same dry share at
  // LOD1 / LOD2, and any UV1.w outside [0, 1] or NaN (bad).
  // Task 5: + broken limbs / jins (dead stubs, the dead apex), leaf volumes kept against the build with
  // ShrubBuild.DamageEnabled false, leaves (and parts) past a break or on dead wood (want 0).
  static void Damage(ShrubData d, ShrubBuildSettings s, LSkeleton skel, uint seed) {
    bool breaks = ShrubDamage.BreaksActive(s);
    if (!ShrubDamage.Active(s) && !breaks) { Console.WriteLine("     damage: off"); return; }
    float Share(ShrubBarkGeometry g, float lo, float hi, ref int bad) { int c = 0; foreach (var w in g.Uv1) { if (!(w.w >= 0f && w.w <= 1f)) bad++; if (w.w >= lo && w.w < hi) c++; } return 100f * c / Math.Max(1, g.Uv1.Length); }
    int bad = 0; float dry = Share(d.BarkGeometry, 0.5f, 2f, ref bad), lip = Share(d.BarkGeometry, 0.15f, 0.5f, ref bad);
    float d1 = Share(d.BarkLodGeometry[0], 0.5f, 2f, ref bad), d2 = Share(d.BarkLodGeometry[1], 0.5f, 2f, ref bad);
    string line = $"     damage: shari {d.ShariStrips} dry verts {dry:F1} % | lip {lip:F1} % | LOD1 dry {d1:F1} % LOD2 dry {d2:F1} % | bad {bad}";
    if (breaks) {
      ShrubBuild.DamageEnabled = false; var off = ShrubBuild.BuildFromSkeleton(skel, s, seed, false, null, Species.LeafShape); ShrubBuild.DamageEnabled = true;
      int n = d.Segments.Length; var past = new bool[n]; var dead = new bool[n];
      for (int i = 0; i < n; i++) { int p = d.Segments[i].parent;
        past[i] = Array.IndexOf(d.BrokenTips, i) >= 0 || (p >= 0 && past[p]);
        dead[i] = Array.IndexOf(d.JinAxes, i) >= 0 || i == d.DeadApex || (p >= 0 && dead[p]); }
      int lPast = 0, lJin = 0;
      foreach (var lf in d.Leaves) { int si = (int)(lf.segmentT & 0xFFFFFu); if (past[si]) lPast++; if (dead[si]) lJin++; }
      foreach (var pt in d.Parts) { int si = (int)(pt.segmentT & 0xFFFFFu); if (past[si]) lPast++; if (dead[si]) lJin++; }
      float kept = 100f * d.Volumes.Length / Math.Max(1, off.Volumes.Length);
      line += $" | broken {d.BrokenBranches} jin {d.JinBranches} (stubs {d.DeadStubs}, apex {(d.DeadApex >= 0 ? "yes" : "no")}) | volumes kept {kept:F0} % | leaves past break {lPast} | jin leaves {lJin}";
    }
    Console.WriteLine(line);
    if (ShrubDamage.HasSnag(skel)) Snag(d);
  }

  // Task 7c fix round 1 (ancient): the trunk (level 0, the root's axis) as a polyline: its length, the fork's height
  // share; the snag = the thick broken level >= 1 tip: its kept length / the trunk's, its dry share (LOD0 ring vertices,
  // min over its segments), leaves / pads on it; the sweep: horizontal offset of the trunk from its base, the lower
  // half's peak (in trunk lengths), how far back toward the base the top comes (share of that peak, along its direction).
  static void Snag(ShrubData d) {
    int n = d.Segments.Length, ax0 = d.Segments[0].axisStart;
    var trunk = new List<int>(); for (int i = 0; i < n; i++) if (d.Segments[i].level == 0 && d.Segments[i].axisStart == ax0) trunk.Add(i);
    float L = 0f; var arc = new List<float>(); var pts = new List<Vector3>();
    pts.Add(d.Segments[trunk[0]].Pivot); arc.Add(0f);
    foreach (int i in trunk) { L += (d.Segments[i].End - d.Segments[i].Pivot).magnitude; arc.Add(L); pts.Add(d.Segments[i].End); }
    float r0 = d.Segments[0].axisRadius0.w; int snag = -1;
    foreach (int tip in d.BrokenTips) if (d.Segments[tip].level == 1 && d.Segments[d.Segments[tip].axisStart].axisRadius0.w >= 0.12f * r0 && (snag < 0 || d.Segments[d.Segments[tip].axisStart].axisRadius0.w > d.Segments[d.Segments[snag].axisStart].axisRadius0.w)) snag = tip;
    string s = "     SNAG ";
    if (snag < 0) s += "none";
    else {
      int sax = d.Segments[snag].axisStart; float sl = 0f, dmin = 1f; int ns = 0;
      float[] dry = ShrubBuild.SegmentDryShare(d.BarkGeometry, n);
      for (int i = 0; i < n; i++) if (d.Segments[i].axisStart == sax) { sl += (d.Segments[i].End - d.Segments[i].Pivot).magnitude; dmin = Math.Min(dmin, dry[i]); ns++; }
      int par = d.Segments[sax].parent; float fh = 0f;
      for (int k = 0; k < trunk.Count; k++) if (trunk[k] == par) fh = arc[k + 1] / L;
      int lf = 0; foreach (var l in d.Leaves) if (d.Segments[l.Segment].axisStart == sax) lf++;
      int pd = 0; foreach (var v in d.Volumes) if (d.Segments[v.attachSegment].axisStart == sax) pd++;
      int cd = 0; foreach (var c in d.Cards) if (d.Segments[c.Segment].axisStart == sax) cd++;
      s += $"fork at {fh:F2} of the trunk | kept length {sl:F2} m = {sl / L:F2} trunk ({ns} segs, r {d.Segments[sax].axisRadius0.w / r0:F2} r0) | dry min {dmin:F2} | leaves {lf} pads {pd} cards {cd}";
    }
    // sweep
    Vector3 b0 = pts[0]; float peak = 0f; Vector3 pdir = Vector3.zero; float hPeak = 0f;
    for (int k = 0; k < pts.Count; k++) { if (arc[k] / L > 0.5f) break; var o = pts[k] - b0; o.y = 0f; if (o.magnitude > peak) { peak = o.magnitude; pdir = o.normalized; hPeak = arc[k] / L; } }
    var oTop = pts[pts.Count - 1] - b0; oTop.y = 0f; float back = peak > 1e-4f ? 1f - Vector3.Dot(oTop, pdir) / peak : 0f;
    float maxAll = 0f; foreach (var p in pts) { var o = p - b0; o.y = 0f; maxAll = Math.Max(maxAll, o.magnitude); }
    s += $" | SWEEP trunk {L:F2} m, low peak {peak / L:F2} L at h {hPeak:F2}, top comes back {back:F2} of it ({(back > 0.3f ? "reverses" : "NO REVERSAL")}), max offset {maxAll / L:F2} L";
    Console.WriteLine(s);
  }

  // GPU trees Task 3 (2026-12-23): gnarl deformers (ShrubGnarl). Off species: "gnarl: off". On: the push (after the clamp)
  // over LOD0 rest ring vertices of deformed segments, in local radii (segment base radius at t): max |push| and mean |push|;
  // bounds growth = the largest per-axis move of a ShrubData.Bounds face against the build with ShrubBuild.GnarlEnabled
  // false; LOD1 worst = every 7th LOD1 ring vertex on a deformed segment, distance to the LOD0 triangles of its segment
  // id / (girth / 2 pi), the gnarl build's worst (and the rest build's worst: thin curved twigs miss by ~0.15 r anyway).
  // Joint fillets (Task 3e fix round 1): LOD1 vertices inside the other tube of their joint or on a skirt (UV2 weight
  // > 0.5) are skipped - hidden in the parent, and the clip leaves LOD0 no triangles there to measure against.
  static void Gnarl(ShrubData d, ShrubBuildSettings s, LSkeleton skel, uint seed) {
    if (!ShrubGnarl.Active(s)) { Console.WriteLine("     gnarl: off"); return; }
    ShrubBuild.GnarlEnabled = false; var off = ShrubBuild.BuildFromSkeleton(skel, s, seed, false, null, Species.LeafShape); ShrubBuild.GnarlEnabled = true;
    int n = off.Segments.Length; var cont = new int[n]; for (int i = 0; i < n; i++) cont[i] = -1;
    for (int i = 0; i < n; i++) { int p = off.Segments[i].parent; if (p >= 0 && off.Segments[i].axisStart == off.Segments[p].axisStart) cont[p] = i; }
    var f = ShrubGnarl.Prepare(off.Segments, cont, s, seed); var rb = off.BarkGeometry; float mx = 0f, sum = 0f; int cnt = 0;
    for (int i = 0; i < rb.Positions.Length; i++) { int si = (int)(rb.Uv1[i].x + 0.5f); if (!f.on[si] || !ShrubBarkGeometry.IsRingVertex(rb.Uv0[i])) continue; var sg = off.Segments[si];
      float r = Mathf.Lerp(sg.axisRadius0.w, sg.sideRadius1.w, Mathf.Clamp01(rb.Uv1[i].y)); float pu = Math.Abs(ShrubGnarl.PushAt(f, off.Segments, si, rb.Uv1[i].y, rb.Positions[i])) / Math.Max(1e-6f, r);
      mx = Math.Max(mx, pu); sum += pu; cnt++; }
    Vector3 dMin = d.Bounds.min - off.Bounds.min, dMax = d.Bounds.max - off.Bounds.max;
    float grow = Math.Max(Math.Max(Math.Max(-dMin.x, -dMin.y), -dMin.z), Math.Max(Math.Max(dMax.x, dMax.y), dMax.z));
    float LodWorst(ShrubData x) { var g0 = x.BarkGeometry; var g1 = x.BarkLodGeometry[0]; var bySeg = new Dictionary<int, List<int>>();
      for (int k = 0; k + 2 < g0.Indices.Length; k += 3) for (int c = 0; c < 3; c++) { int si = (int)(g0.Uv1[g0.Indices[k + c]].x + 0.5f);
        if (!bySeg.TryGetValue(si, out var list)) bySeg[si] = list = new List<int>(); if (list.Count == 0 || list[list.Count - 1] != k) list.Add(k); }
      float worst = 0f; int seen = 0;
      for (int i = 0; i < g1.Positions.Length; i++) { if (!ShrubBarkGeometry.IsRingVertex(g1.Uv0[i])) continue; int si = (int)(g1.Uv1[i].x + 0.5f); if (!f.on[si] || (g1.Uv2 != null && (g1.Uv2[i].z > 0.5f || ShrubJoint.IsSkirt(g1, i) || ShrubJoint.IsSunk(g1, i))) || seen++ % 7 != 0) continue;
        float best = float.MaxValue; if (bySeg.TryGetValue(si, out var tris)) foreach (int k in tris) best = Math.Min(best, PointTri(g1.Positions[i], g0.Positions[g0.Indices[k]], g0.Positions[g0.Indices[k + 1]], g0.Positions[g0.Indices[k + 2]]));
        worst = Math.Max(worst, best / (g1.Uv0[i].z / (2f * Mathf.PI))); }
      return worst; }
    float tq0 = RingTurn(d, d.BarkGeometry, f, s, out float td0), tq1 = RingTurn(d, d.BarkLodGeometry[0], f, s, out float td1);
    Console.WriteLine($"     gnarl: max push {mx:F2} r, mean {sum / Math.Max(1, cnt):F3} r | bounds growth {grow:F2} m | LOD1 worst {LodWorst(d):F2} r (rest build {LodWorst(off):F2} r) | {f.feats.Length} knots / cords (pruned open {f.feats.Count(q => q.kind == 4)} healed {f.feats.Count(q => q.kind == 5)} burls {f.feats.Count(q => q.kind == 6)}), max push bound {ShrubGnarl.MaxPush(f, off.Segments):F3} m | turn per ring / half lobe period LOD0 {tq0:F2} ({td0:F0} deg) LOD1 {tq1:F2} ({td1:F0} deg){(tq0 > 1f || tq1 > 1f ? " ALIAS" : "")}{(tq0 > ShrubGnarl.NearTwistTurn + 0.02f ? " BAND" : "")}");
  }
  // worst twist turn between consecutive rings of an axis / half its lobe period (Lobes), over one bark LOD; > 1 = the
  // lobes alias (a ridge joins its neighbour on the next ring). Also the worst turn in degrees. Rings inside a stem's
  // split span (Task 3b) count the strands twice (ShrubGnarl.Lobes split).
  static float RingTurn(ShrubData d, ShrubBarkGeometry g, ShrubGnarl.Field f, ShrubBuildSettings s, out float worstDeg) {
    worstDeg = 0f; float worst = 0f; int n = g.Positions.Length; int pi = -1, pAx = -1, pSides = 0; float pTh = 0f;
    var axLen = new Dictionary<int, float>(); foreach (var x in d.Segments) axLen[x.axisStart] = (axLen.TryGetValue(x.axisStart, out float l0) ? l0 : 0f) + x.Length;
    bool InSplit(int ax, float y) { if (s.splitDepth <= 0f || d.Segments[ax].level != 0) return false; float L = axLen[ax], o = y - d.Segments[ax].wind.y;
      return o > Math.Min(s.splitStart, s.splitEnd) * L && o < Math.Max(s.splitStart, s.splitEnd) * L; }
    for (int i = 0; i < n;) { if (!ShrubBarkGeometry.IsRingVertex(g.Uv0[i])) { i++; continue; } int j = i + 1;
      while (j < n && ShrubBarkGeometry.IsRingVertex(g.Uv0[j]) && g.Uv0[j].y == g.Uv0[i].y && g.Uv1[j].x == g.Uv1[i].x && g.Uv1[j].y == g.Uv1[i].y) j++;
      int sd = j - i - 1, si = (int)(g.Uv1[i].x + 0.5f); var sg = d.Segments[si];
      if (sd >= 3 && f.on[si]) { float th = ShrubGnarl.TwistAt(f, d.Segments, si, g.Uv1[i].y, 0f); int ax = sg.axisStart;
        if (ax == pAx && sd == pSides && pi + pSides + 1 == i) { int L = ShrubGnarl.Lobes(s, sg.level, d.Segments[ax].parent < 0, sd, InSplit(ax, g.Uv0[i].y));
          float dt = Math.Abs(th - pTh); worstDeg = Math.Max(worstDeg, dt * Mathf.Rad2Deg); if (L > 0) worst = Math.Max(worst, dt / (Mathf.PI / L)); }
        pi = i; pAx = ax; pSides = sd; pTh = th; } else pAx = -1;
      i = j; }
    return worst; }
  static float PointTri(Vector3 p, Vector3 a, Vector3 b, Vector3 c) {
    Vector3 ab = b - a, ac = c - a, ap = p - a; float d1 = Vector3.Dot(ab, ap), d2 = Vector3.Dot(ac, ap); if (d1 <= 0f && d2 <= 0f) return (p - a).magnitude;
    Vector3 bp = p - b; float d3 = Vector3.Dot(ab, bp), d4 = Vector3.Dot(ac, bp); if (d3 >= 0f && d4 <= d3) return (p - b).magnitude;
    float vc = d1 * d4 - d3 * d2; if (vc <= 0f && d1 >= 0f && d3 <= 0f) return (p - (a + ab * (d1 / (d1 - d3)))).magnitude;
    Vector3 cp = p - c; float d5 = Vector3.Dot(ab, cp), d6 = Vector3.Dot(ac, cp); if (d6 >= 0f && d5 <= d6) return (p - c).magnitude;
    float vb = d5 * d2 - d1 * d6; if (vb <= 0f && d2 >= 0f && d6 <= 0f) return (p - (a + ac * (d2 / (d2 - d6)))).magnitude;
    float va = d3 * d6 - d5 * d4; if (va <= 0f && d4 - d3 >= 0f && d5 - d6 >= 0f) return (p - (b + (c - b) * ((d4 - d3) / ((d4 - d3) + (d5 - d6))))).magnitude;
    float den = 1f / (va + vb + vc); return (p - (a + ab * (vb * den) + ac * (vc * den))).magnitude; }

  // Bramble (2026-12-22) habit stats, printed for every species: canes and rooted tips (tip end height: the species'
  // -tipBuryDepth, or +tipClearance with ground-aware tips, Task 2; the harness build has flat ground y = 0), the lowest point of everything that is NOT a rooted cane (side shoots, volume twigs, leaf
  // bases: should stay above ground), prickles (thorn tip vertices) and compound leaves (distinct petiole bases).
  static void Habit(ShrubData d) {
    var bg = d.BarkGeometry; var rootedAxis = new HashSet<int>(); var tipY = new List<float>();
    foreach (int gt in d.GroundedTips) { rootedAxis.Add(d.Segments[gt].axisStart); tipY.Add(d.Segments[gt].End.y); }
    float lowOther = 1e9f; for (int i = 0; i < d.Segments.Length; i++) { var x = d.Segments[i]; if (x.parent < 0 || (x.level == 0 && rootedAxis.Contains(x.axisStart))) continue; lowOther = Math.Min(lowOther, Math.Min(x.Pivot.y, x.End.y) - x.axisRadius0.w); }
    int thorns = 0; for (int i = 0; i < bg.Positions.Length; i++) if (!ShrubBarkGeometry.IsRingVertex(bg.Uv0[i]) && bg.Uv1[i].z == 3f && d.Segments[(int)(bg.Uv1[i].x + 0.5f)].level <= 1) thorns++;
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
    void G(ShrubBarkGeometry g) { Arr(g.Positions); Arr(g.Normals); Arr(g.Tangents); Arr(g.Uv0); Arr(g.Uv1); Arr(g.Indices); Arr(g.Uv2); Arr(g.Uv3); }   // Uv2 / Uv3: joint fillets only (null otherwise: older digests stand)
    Arr(d.Segments); Arr(d.DepthStart); Arr(d.Volumes); Arr(d.Leaves); Arr(d.Tubes); Arr(d.Parts); G(d.BarkGeometry); foreach (var g in d.BarkLodGeometry) G(g);
    if (d.Cores.Length > 0) { Arr(d.Cores); Arr(d.CoreBind); }   // shell + core (2026-12-22): only when built, so older digests stand
    if (d.Cards.Length > 0) Arr(d.Cards);   // clump cards (GPU trees Task 7b): likewise
    if (d.VolumeLobes != null) Arr(d.VolumeLobes);   // Task 7h crown-normal centres: only when built (crown normals on)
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


  // ---- leaf shell + volume core (shrub shell-core plan 2026-12-22) ----------------------------------------------------
  // The build's core checks, the toggle-off build (ShrubBuild.ShellCoreEnabled false: must equal the pre-plan digest),
  // and the modelled cost + a rough fullness at 5 / 20 / 60 / 80 m for the plain build (the renderers' default thinning
  // 12 / 45 m keep 0.35, LOD 14 m) against shell + core (the species' coreThinning, coreTakeover, coreShadowThin).
  static readonly float[] ModelD = { 5f, 20f, 60f, 80f };
  static void CoreModel(ShrubData d, ShrubBuildSettings s, LSkeleton skel, uint seed) {
    ShrubBuild.ShellCoreEnabled = false;
    var off = ShrubBuild.BuildFromSkeleton(skel, s, seed, false, null, Species.LeafShape);
    ShrubBuild.ShellCoreEnabled = true;
    Console.WriteLine("     digest(off) " + Digest(off).ToString("X16") + $"  (key 7 off: leaves {off.Leaves.Length}, cores {off.Cores.Length})");
    // checks: one core per shell volume, the leaves' blade middles in the band, the core inside it, the reach holds the
    // core at its far scale, every binding on a volume twig / the attach segment of its volume
    int bad = 0; string first = ""; float coreMax = 0f; var leafQ = new List<float>(); int inBand = 0, shellLeaves = 0;
    var coreVol = new HashSet<int>(); foreach (var c in d.Cores) coreVol.Add(c.Volume);
    ShrubWindModel.SegmentVolumes(d, out int[] segVol, out _);
    for (int ci = 0; ci < d.Cores.Length; ci++) { var c = d.Cores[ci]; var v = d.Volumes[c.Volume]; Quaternion q = v.Rotation, inv = new Quaternion(-q.x, -q.y, -q.z, q.w);
      Vector3 at = d.Segments[c.Segment].PointAt(c.T);
      if ((at - v.AttachPoint).magnitude > 1e-3f) { bad++; if (first == "") first = "core " + ci + " not at its attach point"; }
      for (int vid = 0; vid < ShrubCore.Vertices; vid++) {
        Vector3 x = ShrubCore.RestVertex(v, vid, ShrubCore.Scale(c), ShrubCore.LumpAmount(c)); Vector3 l = inv * (x - v.Centre); Vector3 r = v.Radii;
        coreMax = Math.Max(coreMax, new Vector3(l.x / r.x, l.y / r.y, l.z / r.z).magnitude);
        Vector3 xf = ShrubCore.RestVertex(v, vid, Math.Max(ShrubCore.Scale(c), s.coreFarScale), ShrubCore.LumpAmount(c));
        if ((xf - at).magnitude > ShrubCore.Reach(c) + 1e-4f) { bad++; if (first == "") first = $"core {ci} vertex {vid} {(xf - at).magnitude:F3} > reach {ShrubCore.Reach(c):F3}"; }
        uint w = d.CoreBind[ci * ShrubCore.Vertices + vid]; int bs = ShrubCore.BindSegment(w);
        if (bs < 0 || bs >= d.Segments.Length || !(bs == v.attachSegment || (d.Segments[bs].level >= 3 && segVol[bs] == c.Volume))) { bad++; if (first == "") first = $"core {ci} vertex {vid} bound to seg {bs}"; } } }
    foreach (var L in d.Leaves) { if (!coreVol.Contains(L.Volume)) continue; shellLeaves++; var v = d.Volumes[L.Volume]; Quaternion q = v.Rotation, inv = new Quaternion(-q.x, -q.y, -q.z, q.w);
      Vector3 m = v.AttachPoint + L.localPos + L.Tip * (L.PetioleLength + 0.5f * L.BladeLength); Vector3 l = inv * (m - v.Centre); Vector3 r = v.Radii;
      float qn = new Vector3(l.x / r.x, l.y / r.y, l.z / r.z).magnitude; leafQ.Add(qn); if (qn >= s.shellInner) inBand++; }
    leafQ.Sort(); float p10 = leafQ.Count > 0 ? leafQ[leafQ.Count / 10] : 0f, p50 = leafQ.Count > 0 ? leafQ[leafQ.Count / 2] : 0f;
    var offQ = new List<float>(); foreach (var L in off.Leaves) { var v = off.Volumes[L.Volume]; if (!coreVol.Contains(L.Volume)) continue; Quaternion q = v.Rotation, inv = new Quaternion(-q.x, -q.y, -q.z, q.w);
      Vector3 m = v.AttachPoint + L.localPos + L.Tip * (L.PetioleLength + 0.5f * L.BladeLength); Vector3 l = inv * (m - v.Centre); Vector3 r = v.Radii; offQ.Add(new Vector3(l.x / r.x, l.y / r.y, l.z / r.z).magnitude); }
    offQ.Sort(); float o50 = offQ.Count > 0 ? offQ[offQ.Count / 2] : 0f;
    Console.WriteLine($"     core: {d.Cores.Length} cores of {d.Volumes.Length} volumes | leaves {d.Leaves.Length} (key 7 off {off.Leaves.Length}: {100f * (d.Leaves.Length - off.Leaves.Length) / Math.Max(1, off.Leaves.Length):F0} %) | shell leaves' blade middles: {100f * inBand / Math.Max(1, shellLeaves):F0} % in the band (>= {s.shellInner:F2}), p10 {p10:F2} median {p50:F2} (off median {o50:F2}) | core max norm {coreMax:F2} (shellInner {s.shellInner:F2}) | bad {bad} {first}");
    // monotone LOD bands: the kept share keep(D) x handover(D) never rises with distance (fine steps)
    float last = 2f; int nonMono = 0; for (float D = 0f; D <= 120f; D += 0.25f) { float k = Keep(D, true, s); if (k > last + 1e-6f) nonMono++; last = k; }
    // fix round 1: leaves per core volume, the share of each core's projected rest area its own leaves cover (side views,
    // 4 mm pixels; p10 / median over cores), berry / flower centres inside a core (rest, its near scale, mean lump)
    var perCore = new List<int>(); var shareL = new List<float>(); var shareV = new List<float>();
    foreach (var c in d.Cores) { var v = d.Volumes[c.Volume]; perCore.Add(v.leafCount); shareL.Add(CoreCover(d, c, Species.WidthRatio)); shareV.Add(CoreCover(d, c, Species.WidthRatio, 1f)); }
    perCore.Sort(); shareL.Sort(); shareV.Sort();
    int partsIn = 0; foreach (var pt in d.Parts) { Vector3 pc = pt.Kind == ShrubPart.KindBerry ? ShrubWindModel.BerryCentre(d, null, pt) : ShrubWindModel.PartCalyx(d, null, pt);
      foreach (var c in d.Cores) { var v = d.Volumes[c.Volume]; if (Norm(v, pc) < ShrubCore.Scale(c) * (1f - 0.5f * ShrubCore.LumpAmount(c))) { partsIn++; break; } } }
    int coreless = 0; foreach (var v in d.Volumes) if (v.attachPoint.w < 0f) coreless++;
    Console.WriteLine($"     COREFIX: cores {d.Cores.Length} (volumes without a core {coreless}, exempt from the takeover) | leaves per core volume min {(perCore.Count > 0 ? perCore[0] : 0)} median {(perCore.Count > 0 ? perCore[perCore.Count / 2] : 0)} | core area covered by its own leaves p10 {(shareL.Count > 0 ? shareL[shareL.Count / 10] : 0f):F2} median {(shareL.Count > 0 ? shareL[shareL.Count / 2] : 0f):F2} (the whole volume's silhouette: median {(shareV.Count > 0 ? shareV[shareV.Count / 2] : 0f):F2}) | berries / flowers inside a core {partsIn} of {d.Parts.Length}");
    var sb = new System.Text.StringBuilder($"     MODEL (verts camera / shadow casters; cover = side-view cover of the volumes' silhouette, leaf-only / leaves + cores; monotone {nonMono == 0})");
    foreach (float D in ModelD) {
      Cost(off, D, false, s, out int vA, out int shA); Cost(d, D, true, s, out int vB, out int shB);
      var fA = Fullness(off, D, false, s); var fB = Fullness(d, D, true, s);
      sb.Append($" | {D,2:F0} m {vA,6}/{shA,6} -> {vB,6}/{shB,6} cover {fA.total:F2} -> leaves {fB.leaves:F2} total {fB.total:F2}"); }
    Console.WriteLine(sb.ToString());
  }

  static float Norm(in ShrubLeafVolume v, Vector3 p) { Quaternion q = v.Rotation; Vector3 l = new Quaternion(-q.x, -q.y, -q.z, q.w) * (p - v.Centre), r = v.Radii; return new Vector3(l.x / r.x, l.y / r.y, l.z / r.z).magnitude; }

  // the share of the core's projected rest silhouette (near scale, mean lump) covered by its own volume's leaves, mean of
  // the views along z and x, 4 mm pixels
  static float CoreCover(ShrubData d, ShrubLeaf c, float width, float scaleOverride = -1f) {
    var v = d.Volumes[c.Volume]; float sc = scaleOverride > 0f ? scaleOverride : ShrubCore.Scale(c) * (1f - 0.5f * ShrubCore.LumpAmount(c)); const float px = 0.004f; float acc = 0f;
    foreach (int axis in new[] { 2, 0 }) {
      Vector3 w = axis == 2 ? Vector3.forward : Vector3.right, U = axis == 2 ? Vector3.right : Vector3.forward;
      float R = v.centreRadius.w * 1.6f; float cu0 = Vector3.Dot(v.Centre, U) - R, cv0 = v.Centre.y - R; int N = (int)(2f * R / px) + 1;
      var core = new bool[N * N]; var cov = new bool[N * N];
      Vector3 rr = v.Radii * sc; Quaternion q = v.Rotation, inv = new Quaternion(-q.x, -q.y, -q.z, q.w); Vector3 wl = inv * w; Vector3 mw = new Vector3(wl.x / rr.x, wl.y / rr.y, wl.z / rr.z); float a = Vector3.Dot(mw, mw);
      for (int j = 0; j < N; j++) for (int i = 0; i < N; i++) { Vector3 p = U * (cu0 + (i + 0.5f) * px) + Vector3.up * (cv0 + (j + 0.5f) * px) + w * Vector3.Dot(v.Centre, w);
        Vector3 l = inv * (p - v.Centre); Vector3 ml = new Vector3(l.x / rr.x, l.y / rr.y, l.z / rr.z); float b = Vector3.Dot(mw, ml); core[j * N + i] = Vector3.Dot(ml, ml) - b * b / a <= 1f; }
      for (int li = v.firstLeaf; li < v.firstLeaf + v.leafCount; li++) { var L = d.Leaves[li];
        Vector3 bs = v.AttachPoint + L.localPos, T = L.Tip, X = Vector3.Cross(L.Normal, T); float len = L.BladeLength;
        Vector3 cc = bs + T * (L.PetioleLength + 0.5f * len), A = T * (0.5f * len), B = X * (0.42f * width * len);
        float ax = Vector3.Dot(A, U), ay = A.y, bx = Vector3.Dot(B, U), by = B.y, det = ax * by - ay * bx; if (Math.Abs(det) < 1e-10f) continue;
        float cu = Vector3.Dot(cc, U), cvv = cc.y, RL = 0.5f * len + 0.42f * width * len;
        int i0 = Math.Max(0, (int)((cu - RL - cu0) / px)), i1 = Math.Min(N - 1, (int)((cu + RL - cu0) / px)), j0 = Math.Max(0, (int)((cvv - RL - cv0) / px)), j1 = Math.Min(N - 1, (int)((cvv + RL - cv0) / px));
        for (int j = j0; j <= j1; j++) for (int i = i0; i <= i1; i++) { float qx = cu0 + (i + 0.5f) * px - cu, qy = cv0 + (j + 0.5f) * px - cvv;
          float al = (qx * by - qy * bx) / det, be = (ax * qy - ay * qx) / det; if (al * al + be * be <= 1f) cov[j * N + i] = true; } }
      int nc = 0, ncov = 0; for (int i = 0; i < core.Length; i++) if (core[i]) { nc++; if (cov[i]) ncov++; }
      acc += 0.5f * ncov / Math.Max(1f, nc); }
    return acc;
  }

  // the plain build's thinning = ShrubRenderer / ShrubSystemSettings defaults; shell: the species' coreThinning + takeover
  static float Smooth(float a, float b, float x) { float t = Mathf.Clamp01((x - a) / Math.Max(b - a, 1e-3f)); return t * t * (3f - 2f * t); }
  static float KeepFrac(float D, bool shell, ShrubBuildSettings s) => shell ? Mathf.Lerp(1f, Math.Max(0.05f, s.coreThinning.z), Smooth(s.coreThinning.x, s.coreThinning.y, D)) : Mathf.Lerp(1f, 0.35f, Smooth(12f, 45f, D));
  static float Keep(float D, bool shell, ShrubBuildSettings s) => KeepFrac(D, shell, s) * (shell ? 1f - Smooth(s.coreTakeover.x, s.coreTakeover.y, D) : 1f);
  const float LodD = 14f;
  // a volume without a core (attachPoint.w < 0) is exempt from the takeover and the shadow thinning (= both CSLeafCulls)
  static bool Coreless(ShrubData d, ShrubLeaf L) => d.Volumes[L.Volume].attachPoint.w < 0f;
  static void Cost(ShrubData d, float D, bool shell, ShrubBuildSettings s, out int verts, out int shadow) {
    float k = Keep(D, shell, s), kf = KeepFrac(D, shell, s); int kept = 0, cast = 0;
    foreach (var L in d.Leaves) { bool cl = !shell || Coreless(d, L); if (L.Rank >= (cl ? kf : k)) continue; kept++; if (cl || L.Rank < kf * (1f - s.coreShadowThin)) cast++; }
    verts = kept * (D < LodD ? 18 : 10) + d.Cores.Length * (D < LodD ? ShrubCore.Vertices : 26);
    shadow = cast * 10 + d.Cores.Length * 26; }

  // Rough fullness: orthographic side views along +z and +x at the pixel size of a 1080 px, 60 deg camera at D; pixel
  // centres inside a drawn leaf (an ellipse: L/2 along, 0.42 x width ratio x L across, distance-grown and billboarded as
  // the shader does) or a core (its ellipsoid at the distance's scale, mean lump) count; the share of the pixels inside
  // the union of the volume ellipsoids (the same in both builds).
  static (float total, float leaves) Fullness(ShrubData d, float D, bool shell, ShrubBuildSettings s) {
    float px = D * 2f * Mathf.Tan(30f * Mathf.Deg2Rad) / 1080f, k = Keep(D, shell, s), kf = KeepFrac(D, shell, s);
    float grow = Math.Min(1f / Mathf.Sqrt(Math.Max(kf, 0.05f)), 1.7f), bb = 0.75f * Smooth(8f, 35f, D);
    float width = Species.WidthRatio;
    float cover = 0f, coverL = 0f;
    foreach (int axis in new[] { 2, 0 }) {
      Vector3 w = axis == 2 ? Vector3.forward : Vector3.right;   // view direction (from the camera into the shrub)
      Vector3 U = axis == 2 ? Vector3.right : Vector3.forward;   // screen x
      Vector3 Vv = Vector3.up;
      Vector3 lo = d.Bounds.min - Vector3.one * 0.4f, hi = d.Bounds.max + Vector3.one * 0.4f;
      float u0 = Vector3.Dot(lo, U), u1 = Vector3.Dot(hi, U), v0 = lo.y, v1 = hi.y;
      int W = Math.Max(1, (int)((u1 - u0) / px)), H = Math.Max(1, (int)((v1 - v0) / px));
      var sil = new bool[W * H]; var cov = new bool[W * H]; var covL = new bool[W * H];
      void Ellipsoid(bool[] m, Vector3 c, Vector3 r, Quaternion q) {
        Quaternion inv = new Quaternion(-q.x, -q.y, -q.z, q.w); Vector3 wl = inv * w; Vector3 mw = new Vector3(wl.x / r.x, wl.y / r.y, wl.z / r.z); float a = Vector3.Dot(mw, mw);
        float R = Math.Max(r.x, Math.Max(r.y, r.z)); float cu = Vector3.Dot(c, U), cv = c.y;
        int i0 = Math.Max(0, (int)((cu - R - u0) / px)), i1 = Math.Min(W - 1, (int)((cu + R - u0) / px)), j0 = Math.Max(0, (int)((cv - R - v0) / px)), j1 = Math.Min(H - 1, (int)((cv + R - v0) / px));
        for (int j = j0; j <= j1; j++) for (int i = i0; i <= i1; i++) {
          Vector3 p = U * (u0 + (i + 0.5f) * px) + Vv * (v0 + (j + 0.5f) * px) + w * Vector3.Dot(c, w);
          Vector3 l = inv * (p - c); Vector3 ml = new Vector3(l.x / r.x, l.y / r.y, l.z / r.z); float b = Vector3.Dot(mw, ml);
          if (Vector3.Dot(ml, ml) - b * b / a <= 1f) m[j * W + i] = true; } }
      foreach (var v in d.Volumes) Ellipsoid(sil, v.Centre, v.Radii, v.Rotation);
      foreach (var c in d.Cores) { var v = d.Volumes[c.Volume]; float sc = Mathf.Lerp(ShrubCore.Scale(c), s.coreFarScale, Smooth(s.coreTakeover.x, s.coreTakeover.y, D)) * (1f - 0.5f * ShrubCore.LumpAmount(c));
        Ellipsoid(cov, v.Centre, v.Radii * sc, v.Rotation); }
      Vector3 toEye = -w;
      foreach (var L in d.Leaves) {
        if (L.Rank >= (!shell || Coreless(d, L) ? kf : k)) continue;
        Vector3 b = d.Volumes[L.Volume].AttachPoint + L.localPos, T = L.Tip, N = L.Normal;
        float nv = Vector3.Dot(N, toEye); N = (N + toEye * (2f * bb * Mathf.Clamp(nv * 4f, -1f, 1f))).normalized;
        T = (T - N * Vector3.Dot(T, N)).normalized; Vector3 X = Vector3.Cross(N, T);
        float len = L.BladeLength * grow, pet = L.PetioleLength * Mathf.Lerp(1f, grow, 0.5f);
        Vector3 c = b + T * (pet + 0.5f * len), A = T * (0.5f * len), B = X * (0.42f * width * len);
        float ax = Vector3.Dot(A, U), ay = A.y, bx = Vector3.Dot(B, U), by = B.y, det = ax * by - ay * bx;
        if (Math.Abs(det) < 1e-9f) continue;
        float cu = Vector3.Dot(c, U), cvv = c.y, R = 0.5f * len + 0.42f * width * len;
        int i0 = Math.Max(0, (int)((cu - R - u0) / px)), i1 = Math.Min(W - 1, (int)((cu + R - u0) / px)), j0 = Math.Max(0, (int)((cvv - R - v0) / px)), j1 = Math.Min(H - 1, (int)((cvv + R - v0) / px));
        for (int j = j0; j <= j1; j++) for (int i = i0; i <= i1; i++) {
          float qx = u0 + (i + 0.5f) * px - cu, qy = v0 + (j + 0.5f) * px - cvv;
          float al = (qx * by - qy * bx) / det, be = (ax * qy - ay * qx) / det;
          if (al * al + be * be <= 1f) { cov[j * W + i] = true; covL[j * W + i] = true; } } }
      int ns = 0, nc = 0, nl = 0; for (int i = 0; i < sil.Length; i++) if (sil[i]) { ns++; if (cov[i]) nc++; if (covL[i]) nl++; }
      cover += nc / (float)Math.Max(1, ns) * 0.5f; coverL += nl / (float)Math.Max(1, ns) * 0.5f; }
    return (cover, coverL);
  }
  // Task 7i plots: the LOD0 bark (positions, normals, UV0, UV1, UV3, indices) and the volumes of this build ("on") and of
  // the same skeleton with every Task 7i build knob neutral ("off"), binary float32 / int32, for Tools~ plot scripts.
  static void MeshDump(ShrubData d, ShrubBuildSettings s, LSkeleton skel, uint seed, string dir) {
    var off = (ShrubBuildSettings)typeof(object).GetMethod("MemberwiseClone", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).Invoke(s, null);
    off.jointBarkBand = 0f; off.prunedKnotChance = 0f; off.forceAttract = 0f; off.ringOptimizeAngle = 0f; off.collisionAvoid = 0f;
    var d0 = ShrubBuild.BuildFromSkeleton(skel, off, seed, false, null, Species.LeafShape);
    void W(ShrubData x, string name) {
      var b = x.BarkGeometry; int n = b.Positions.Length;
      using var f = new System.IO.BinaryWriter(System.IO.File.Create(System.IO.Path.Combine(dir, "mesh_" + name + ".bin")));
      f.Write(n); f.Write(b.Indices.Length); f.Write(x.Volumes.Length);
      foreach (var p in b.Positions) { f.Write(p.x); f.Write(p.y); f.Write(p.z); }
      foreach (var p in b.Normals) { f.Write(p.x); f.Write(p.y); f.Write(p.z); }
      foreach (var p in b.Uv0) { f.Write(p.x); f.Write(p.y); f.Write(p.z); f.Write(p.w); }
      foreach (var p in b.Uv1) { f.Write(p.x); f.Write(p.y); f.Write(p.z); f.Write(p.w); }
      for (int i = 0; i < n; i++) { var p = b.Uv3 != null && b.Uv3.Length == n ? b.Uv3[i] : Vector4.zero; f.Write(p.x); f.Write(p.y); f.Write(p.z); f.Write(p.w); }
      foreach (int i in b.Indices) f.Write(i);
      foreach (var v in x.Volumes) { var c = v.Centre; f.Write(c.x); f.Write(c.y); f.Write(c.z); f.Write(v.centreRadius.w); }
    }
    W(d, "on"); W(d0, "off");
    Console.WriteLine("     MESHDUMP seed " + seed + " -> " + dir + " (on " + d.BarkGeometry.Positions.Length + " verts, off " + d0.BarkGeometry.Positions.Length + ")");
  }
  // = TreeTests.NearEnds: segment ends (level >= 1) within the two radii of another axis' segment (not its parent / child axis)
  static int NearEnds(ShrubData d) {
    var sg = d.Segments; int cnt = 0;
    for (int a = 0; a < sg.Length; a++) { if (sg[a].level < 1) continue; Vector3 e = sg[a].End; float ra = sg[a].sideRadius1.w;
      int pa = sg[sg[a].axisStart].parent, paAx = pa >= 0 ? sg[pa].axisStart : -1;
      for (int b = 0; b < sg.Length; b++) { if (sg[b].axisStart == sg[a].axisStart || sg[b].axisStart == paAx || sg[b].level < 1) continue;
        int pb = sg[sg[b].axisStart].parent; if (pb >= 0 && sg[pb].axisStart == sg[a].axisStart) continue;
        Vector3 p0 = sg[b].Pivot, p1 = sg[b].End, ab = p1 - p0; float tt = Mathf.Clamp01(Vector3.Dot(e - p0, ab) / Mathf.Max(1e-9f, ab.sqrMagnitude));
        if ((p0 + ab * tt - e).magnitude < ra + Mathf.Lerp(sg[b].axisRadius0.w, sg[b].sideRadius1.w, tt)) { cnt++; break; } } }
    return cnt; }
  static void Dump(ShrubData d, string path) {
    var sb = new System.Text.StringBuilder();
    foreach (var x in d.Segments) { var a = x.Pivot; var b = x.End; sb.AppendLine($"S {a.x} {a.y} {a.z} {b.x} {b.y} {b.z} {x.axisRadius0.w} {x.level}"); }
    foreach (var v in d.Volumes) { var c = v.Centre; var r = v.Radii; var q = v.Rotation; var fx = q*Vector3.right; var fy = q*Vector3.up; var fz = q*Vector3.forward;
      sb.AppendLine($"V {c.x} {c.y} {c.z} {r.x} {r.y} {r.z} {fx.x} {fx.y} {fx.z} {fy.x} {fy.y} {fy.z} {fz.x} {fz.y} {fz.z}"); }
    foreach (var L in d.Leaves) { var v = d.Volumes[L.Volume]; var p = v.AttachPoint + L.localPos; var t = L.Tip; var n = L.Normal;
      sb.AppendLine($"L {p.x} {p.y} {p.z} {t.x} {t.y} {t.z} {n.x} {n.y} {n.z} {L.BladeLength} {L.PetioleLength}"); }
    foreach (var c in d.Cores) { var v = d.Volumes[c.Volume]; sb.Append("C");   // shell + core: the rest core vertices
      for (int vid = 0; vid < ShrubCore.Vertices; vid++) { var x = ShrubCore.RestVertex(v, vid, ShrubCore.Scale(c), ShrubCore.LumpAmount(c)); sb.Append($" {x.x} {x.y} {x.z}"); }
      sb.AppendLine(); }
    foreach (var p in d.Parts) { var b0 = ShrubWindModel.PartBase(d, null, p); var c = p.Kind == ShrubPart.KindBerry ? ShrubWindModel.BerryCentre(d, null, p) : ShrubWindModel.PartCalyx(d, null, p);
      sb.AppendLine($"P {b0.x} {b0.y} {b0.z} {c.x} {c.y} {c.z} {p.Radius} {p.Kind} {p.Ripeness}"); }
    // clump cards: rest centre, up, normal, half-size, bend, hash (atlas cell = hash & 7, mirror bit 3), rank, volume
    foreach (var c in d.Cards) { var o = ShrubClumps.RestCentre(d, c); var u = c.Tip; var n = c.Normal;
      sb.AppendLine($"K {o.x} {o.y} {o.z} {u.x} {u.y} {u.z} {n.x} {n.y} {n.z} {ShrubClumps.HalfSize(d, c)} {c.PetioleLength} {c.Hash16} {c.Rank} {c.Volume}");
      // Task 7h: frond / twig cards as drawn: base, spine, normal, length, droop (frond lengths), kind (2 frond, 4 twig)
      if (ShrubCardKinds.FrondLike(d.CardKind))
        sb.AppendLine($"F {o.x} {o.y} {o.z} {u.x} {u.y} {u.z} {n.x} {n.y} {n.z} {ShrubClumps.FrondLength(d, c)} {ShrubLeafShapes.FrondDroop(c.Hash16)} {(int)d.CardKind} {c.Hash16} {c.Volume}"); }
    // Task 7h: the crown-normal centre per volume
    if (d.VolumeLobes != null) foreach (var q in d.VolumeLobes) sb.AppendLine($"O {q.x} {q.y} {q.z} {q.w}");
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
      // Task 7c merged crown (LeafOffsets): the base rides a rest offset from its twig point, inside its petiole slot
      if (d.LeafOffsets ? (basePos - onSeg).magnitude > L.PetioleLength + 1e-3f : (basePos - onSeg).magnitude > 0.002f) fails.Add("leaf off twig " + i + " " + (basePos - onSeg).magnitude);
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
      if (!ShrubBarkGeometry.IsRingVertex(bg.Uv0[i0]) || !ShrubBarkGeometry.IsRingVertex(bg.Uv0[i1]) || !ShrubBarkGeometry.IsRingVertex(bg.Uv0[i2])) continue;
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
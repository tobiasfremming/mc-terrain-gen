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
      if (Array.IndexOf(vs, seed) >= 0 && Array.IndexOf(vs, seed) < 3) Wind(d); if (seed == vs[0]) { LeafRun(d); TipLift(d); }
    }
    return 0;
  }
  public static void LeafRun(ShrubData d){ var st=ShrubWindModel.CreateState(d); float dt=1f/50; ShrubWindModel.Step(d,st,p=>Vector4.zero,dt,0f,true);
    for(int k=0;k<250;k++){float t=k*dt, g=0.5f+0.5f*Mathf.Sin(2.1f*t); ShrubWindModel.Step(d,st,p=>new Vector4(12f+8f*g,0,4f*Mathf.Sin(0.7f*t+p.x),g),dt,t,false);}
    float wb=0,wc=0; foreach(var l in d.Leaves){int si=l.Segment; var sg=d.Segments[si]; var b=ShrubWindModel.LeafBase(d,st,l); var bark=ShrubWindModel.MovePoint(st.frames[si],sg,l.T,d.Volumes[l.Volume].AttachPoint+l.localPos); wb=Math.Max(wb,(b-bark).magnitude);
      float best=float.MaxValue; var prev=ShrubWindModel.LinePoint(d,st,si,0f); for(int q=1;q<=32;q++){var cur=ShrubWindModel.LinePoint(d,st,si,q/32f); var ab=cur-prev; float tt=Mathf.Clamp01(Vector3.Dot(b-prev,ab)/Math.Max(1e-12f,ab.sqrMagnitude)); best=Math.Min(best,(prev+ab*tt-b).magnitude); prev=cur;} wc=Math.Max(wc,best);}
    Console.WriteLine($"   LEAFTEST(seed11 20m/s): bark {wb*1000:F3} mm curve {wc*1000:F3} mm"); }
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

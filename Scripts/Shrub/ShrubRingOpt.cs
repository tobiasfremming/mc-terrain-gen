using System.Collections.Generic;
using UnityEngine;

// Adaptive rings (GPU trees plan 2026-12-24, Task 7i item 5; SpeedTree Modeler branch generator, Segments > Length >
// Optimization: "adaptively removes length segments based on the branch's curvature"). Ours is error-driven on the
// FINISHED ring mesh of LOD0 and LOD1 (after the gnarl deform and the joint fillets, before the break caps), so it sees
// every shape the rings carry - the centreline's bends, taper, lumps, ridges and their twist, gnarl noise, knots, burls,
// damage marks - not only the curvature:
//   candidates  an interior ring of a segment (0 < t < 1; never a sunk start ring, a segment's end ring t = 1, the axis'
//               first / last ring) whose 4 x sides triangles join exactly its two neighbours in the axis' ring list
//               (the plain Stitch layout), with no fillet data on it or its neighbours (UV2 / UV3) and outside every
//               joint densify window of its axis: the Task 3e rings, skirts and buried clips stay as they are.
//   test        greedy along each axis: a run of candidates between two kept rings A and C goes when every ring R of it
//               is interpolated by A and C at its along: each slot's position within ringOptimizeTolerance x r, its normal
//               within ringOptimizeAngle, its U within tolerance x girth (twisted bark), its damage mark within 0.08; the
//               gap C - A at most ringOptimizeMaxGapRadii x r; and with a gnarl twist the wood between A and C turns by at
//               most NearTwistTurn (LOD0) / 0.85 (LOD1) of half a lobe period - the same rule TwistRings sweeps with, so
//               the LOD1 twist bound and the LOD0 band bound still hold (harness "turn per ring").
//   rebuild     the removed rings' vertices and triangles go; A and C are stitched as ShrubBuild.Stitch would; the
//               vertex arrays are compacted (old -> new returned, the break caps follow).
// 7f cuts read the rings from the mesh (ShrubCut.RingSpans at pack time), so they see the kept rings. The far LOD (one
// ring a segment) and the tube path are untouched. Off (ringOptimizeAngle 0): never called, bit for bit as before.
internal static class ShrubRingOpt
{
    internal const float Lod1Turn = 0.85f;
    internal const float MarkTol = 0.08f;

    internal static bool Active(ShrubBuildSettings s) => s != null && s.ringOptimizeAngle > 0f;

    // diagnostics of the last builds on this thread (LOD0 + LOD1 summed; the harness RINGOPT row)
    internal struct Counts { public int rings, candidates, removed; }
    [System.ThreadStatic] internal static Counts Last;

    internal static int[] Apply(ShrubBarkGeometry g, ShrubSegment[] segs, ShrubBuildSettings s, ShrubGnarl.Field gf,
                                ShrubJoint.Plan joints, bool lod1)
    {
        if (!Active(s) || g == null || g.Positions == null || g.Positions.Length == 0) return null;
        int n = g.Positions.Length;
        Dictionary<int, List<ShrubJoint.RingGeo>> byAxis = ShrubJoint.Rings(g, segs);
        var rings = new List<ShrubJoint.RingGeo>();
        var axisPos = new List<int>();   // position in its axis list
        var keys = new List<int>(byAxis.Keys);
        keys.Sort();
        var ringOf = new int[n];
        for (int i = 0; i < n; i++) ringOf[i] = -1;
        var listIds = new Dictionary<int, int[]>();
        foreach (int ax in keys)
        {
            var l = byAxis[ax];
            var ids = new int[l.Count];
            for (int q = 0; q < l.Count; q++)
            {
                int id = rings.Count;
                ids[q] = id;
                rings.Add(l[q]); axisPos.Add(q);
                for (int k = 0; k <= l[q].sides; k++) ringOf[l[q].start + k] = id;
            }
            listIds[ax] = ids;
        }
        int nr = rings.Count;
        // axis lengths for the split-trunk lobe count (the harness gnarl row's InSplit, = TwistRings' split flag)
        var axLen = new Dictionary<int, float>();
        foreach (var x in segs) axLen[x.axisStart] = (axLen.TryGetValue(x.axisStart, out float l0) ? l0 : 0f) + x.Length;
        bool InSplit(int ax, float y)
        {
            if (s.splitDepth <= 0f || segs[ax].level != 0) return false;
            float L = axLen[ax], o = y - segs[ax].wind.y;
            return o > Mathf.Min(s.splitStart, s.splitEnd) * L && o < Mathf.Max(s.splitStart, s.splitEnd) * L;
        }
        Last.rings += nr;
        if (nr == 0) return null;

        // triangle adjacency per ring: count, the other rings it touches (two at most), foreign = a non-ring vertex
        var triCount = new int[nr];
        var nb0 = new int[nr]; var nb1 = new int[nr];
        var bad = new bool[nr];
        for (int r = 0; r < nr; r++) { nb0[r] = -1; nb1[r] = -1; }
        int[] idx = g.Indices;
        for (int t = 0; t + 2 < idx.Length; t += 3)
        {
            int r0 = ringOf[idx[t]], r1 = ringOf[idx[t + 1]], r2 = ringOf[idx[t + 2]];
            Touch(r0, r1, r2); if (r1 != r0) Touch(r1, r0, r2); if (r2 != r0 && r2 != r1) Touch(r2, r0, r1);
        }
        void Touch(int r, int o1, int o2)
        {
            if (r < 0) return;
            triCount[r]++;
            if (o1 < 0 || o2 < 0) { bad[r] = true; return; }
            AddNb(r, o1); AddNb(r, o2);
        }
        void AddNb(int r, int o)
        {
            if (o == r) return;
            if (nb0[r] == o || nb1[r] == o) return;
            if (nb0[r] < 0) nb0[r] = o; else if (nb1[r] < 0) nb1[r] = o; else bad[r] = true;
        }

        bool fillet = g.Uv2 != null && g.Uv3 != null && g.Uv2.Length == n && g.Uv3.Length == n;
        bool Fillet(int r)
        {
            if (!fillet) return false;
            var R = rings[r];
            for (int k = 0; k <= R.sides; k++) { int v = R.start + k; if (g.Uv2[v].z > 0f || g.Uv3[v].z != 0f) return true; }
            return false;
        }
        var cand = new bool[nr];
        foreach (int ax in keys)
        {
            int[] ids = listIds[ax];
            List<Vector3> wins = null;
            joints?.windows.TryGetValue(ax, out wins);
            for (int q = 1; q + 1 < ids.Length; q++)
            {
                int r = ids[q], a = ids[q - 1], c = ids[q + 1];
                var R = rings[r];
                if (R.sunk || !(R.t > 1e-4f) || !(R.t < 0.9999f) || bad[r]) continue;
                if (rings[a].sides != R.sides || rings[c].sides != R.sides || rings[c].seg != R.seg) continue;
                if (triCount[r] != 4 * R.sides) continue;
                if (!((nb0[r] == a && nb1[r] == c) || (nb0[r] == c && nb1[r] == a))) continue;
                if (Fillet(r) || Fillet(a) || Fillet(c)) continue;
                bool inWin = false;
                if (wins != null)
                    foreach (Vector3 w in wins)
                        if (R.along >= w.x - w.z && R.along <= w.y + w.z) { inWin = true; break; }
                if (inWin) continue;
                cand[r] = true;
                Last.candidates++;
            }
        }

        float cosTol = Mathf.Cos(Mathf.Clamp(s.ringOptimizeAngle, 0f, 60f) * Mathf.Deg2Rad);
        float tol = Mathf.Max(1e-4f, s.ringOptimizeTolerance);
        float maxGap = Mathf.Max(0.1f, s.ringOptimizeMaxGapRadii);
        float turnBound = lod1 ? Lod1Turn : ShrubGnarl.NearTwistTurn;
        var removed = new bool[nr];
        var stitches = new List<Vector2Int>();
        var group = new List<int>();
        foreach (int ax in keys)
        {
            int[] ids = listIds[ax];
            int A = ids[0];
            group.Clear();
            for (int q = 1; q < ids.Length; q++)
            {
                int r = ids[q];
                if (!cand[r])
                {
                    if (group.Count > 0) stitches.Add(new Vector2Int(A, r));
                    group.Clear();
                    A = r;
                    continue;
                }
                int C = ids[q + 1];   // a candidate always has a next ring
                group.Add(r);
                bool ok = true;
                foreach (int x in group) if (!Fits(x, A, C)) { ok = false; break; }
                if (ok) continue;
                group.RemoveAt(group.Count - 1);
                if (group.Count > 0) stitches.Add(new Vector2Int(A, r));
                group.Clear();
                A = r;
            }
        }
        foreach (Vector2Int st in stitches)
        {
            int a = st.x, c = st.y;
            int pa = axisPos[a], pc = axisPos[c];
            int[] ids = listIds[rings[a].axis];
            for (int q = pa + 1; q < pc; q++) removed[ids[q]] = true;
        }
        int nRem = 0;
        for (int r = 0; r < nr; r++) if (removed[r]) nRem++;
        if (nRem == 0) return null;
        Last.removed += nRem;

        // rebuild: triangles of removed rings go, A-C stitched, vertices compacted
        var drop = new bool[n];
        for (int r = 0; r < nr; r++)
            if (removed[r]) for (int k = 0; k <= rings[r].sides; k++) drop[rings[r].start + k] = true;
        var remap = new int[n];
        int m = 0;
        for (int i = 0; i < n; i++) remap[i] = drop[i] ? -1 : m++;
        var ni = new List<int>(idx.Length);
        for (int t = 0; t + 2 < idx.Length; t += 3)
        {
            int a = remap[idx[t]], b = remap[idx[t + 1]], c = remap[idx[t + 2]];
            if (a < 0 || b < 0 || c < 0) continue;
            ni.Add(a); ni.Add(b); ni.Add(c);
        }
        foreach (Vector2Int st in stitches)
        {
            int a = remap[rings[st.x].start], b = remap[rings[st.y].start], sides = rings[st.x].sides;
            for (int k = 0; k < sides; k++)
            {
                int a0 = a + k, a1 = a + k + 1, b0 = b + k, b1 = b + k + 1;
                ni.Add(a0); ni.Add(b1); ni.Add(b0);
                ni.Add(a0); ni.Add(a1); ni.Add(b1);
            }
        }
        T[] Keep<T>(T[] arr)
        {
            if (arr == null) return null;
            var o = new T[m];
            for (int i = 0; i < n; i++) if (remap[i] >= 0) o[remap[i]] = arr[i];
            return o;
        }
        g.Positions = Keep(g.Positions); g.Normals = Keep(g.Normals); g.Tangents = Keep(g.Tangents);
        g.Uv0 = Keep(g.Uv0); g.Uv1 = Keep(g.Uv1); g.Uv2 = Keep(g.Uv2); g.Uv3 = Keep(g.Uv3);
        g.Indices = ni.ToArray();
        return remap;

        bool Fits(int x, int a, int c)
        {
            var R = rings[x]; var RA = rings[a]; var RC = rings[c];
            float span = RC.along - RA.along;
            if (!(span > 1e-6f)) return false;
            float rr = Mathf.Max(1e-5f, Mathf.Min(R.girth, Mathf.Min(RA.girth, RC.girth)) / (2f * Mathf.PI));
            if (span > maxGap * rr) return false;
            float lam = (R.along - RA.along) / span;
            for (int k = 0; k <= R.sides; k++)
            {
                int vr = R.start + k, va = RA.start + k, vc = RC.start + k;
                Vector3 pred = Vector3.LerpUnclamped(g.Positions[va], g.Positions[vc], lam);
                if ((g.Positions[vr] - pred).magnitude > tol * rr) return false;
                Vector3 np = Vector3.LerpUnclamped(g.Normals[va], g.Normals[vc], lam);
                float nm = np.magnitude;
                if (nm < 1e-6f || Vector3.Dot(g.Normals[vr], np / nm) < cosTol) return false;
                if (Mathf.Abs(g.Uv0[vr].x - Mathf.LerpUnclamped(g.Uv0[va].x, g.Uv0[vc].x, lam)) > tol * R.girth) return false;
                if (Mathf.Abs(g.Uv1[vr].w - Mathf.LerpUnclamped(g.Uv1[va].w, g.Uv1[vc].w, lam)) > MarkTol) return false;
            }
            if (gf.active && gf.on != null && R.seg < gf.on.Length && gf.on[R.seg])
            {
                ShrubSegment sg = segs[R.seg];
                int L = Mathf.Max(ShrubGnarl.Lobes(s, sg.level, segs[sg.axisStart].parent < 0, R.sides, InSplit(sg.axisStart, g.Uv0[RA.start].y)),
                                  ShrubGnarl.Lobes(s, sg.level, segs[sg.axisStart].parent < 0, R.sides, InSplit(sg.axisStart, g.Uv0[RC.start].y)));
                if (L > 0)
                {
                    float tA = ShrubGnarl.TwistAt(in gf, segs, RA.seg, RA.t, 0f), tC = ShrubGnarl.TwistAt(in gf, segs, RC.seg, RC.t, 0f);
                    if (Mathf.Abs(tC - tA) / (Mathf.PI / L) > turnBound) return false;
                }
            }
            return true;
        }
    }
}

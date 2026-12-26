using System;
using UnityEngine;

// What all trees of one build (ShrubData) share: which segments are rods, what each carries, and what it bears at rest. Made once, about a millisecond. Object space, scale 1.
public sealed class WoodShape
{
    public readonly ShrubSegment[] segments;
    public readonly ShrubLeafVolume[] volumes;
    public readonly WoodKind kind;
    public readonly int count;            // rods
    public readonly WoodRod[] rods;       // rod i's parent < i
    public readonly int[] segmentOf;      // rod -> segment
    public readonly int[] rodOf;          // segment -> the rod it is or rides on
    public readonly bool[] deadRod;       // dry limbs of the build (jins, dead stubs)
    public readonly bool[] fork;          // starts a new branch
    public readonly int[] next;           // the rod that carries the same branch on, -1: its tip
    public readonly WoodState[] still;    // the pose at rest
    public readonly int[] order;
    public readonly int[] twigs;          // segments where a thin outer twig starts: too small to be rods
    public readonly float mass, height;
    public readonly float[] reach;        // m of wood whose bending each joint stands for: half the rod on either side
    public readonly float[] rests;        // Pa, the stress of the tree's own weight at each joint
    public const float StormAt = 45f; public readonly float[] bears;        // Pa, the worst stress of the gusts of a wind of StormAt m/s, without the weight

    public readonly float turns, leans;   // N m at the foot of the stem: the same gusts, worst way; its own weight

    public WoodShape(ShrubData d, WoodKind kind, WoodSettings settings) : this(d.Segments, d.Volumes, DeadSegments(d), kind, settings) { }

    static bool[] DeadSegments(ShrubData d)
    {
        var dead = new bool[d.Segments.Length];
        foreach (int a in d.JinAxes) if (a >= 0) dead[a] = true;
        if (d.DeadApex >= 0) dead[d.DeadApex] = true;
        if (d.BrokenTips.Length > 0)
        {   // a limb the build broke off that carries no leaves any more is dead wood: a snag
            var green = new bool[dead.Length]; foreach (var v in d.Volumes) for (int i = v.attachSegment; i >= 0 && !green[i]; i = d.Segments[i].parent) green[i] = true;
            foreach (int tip in d.BrokenTips) { if (tip < 0) continue; int a = d.Segments[tip].axisStart; if (d.Segments[tip].level > 0 && !green[a]) dead[a] = true; }
        }
        for (int i = 0; i < dead.Length; i++) { int p = d.Segments[i].parent; if (p >= 0 && dead[p]) dead[i] = true; }
        return dead;
    }

    public WoodShape(ShrubSegment[] segs, ShrubLeafVolume[] vols, bool[] dead, WoodKind kind, WoodSettings set)
    {
        segments = segs; volumes = vols ?? Array.Empty<ShrubLeafVolume>(); this.kind = kind; int n = segs.Length;
        rodOf = new int[n]; var of = new int[n]; int c = 0;
        for (int i = 0; i < n; i++)
        {
            ref ShrubSegment s = ref segs[i]; bool rod = s.parent < 0 || (s.level <= 2 && s.axisRadius0.w >= set.thinnest && segmentIsRod(s.parent));
            if (rod) { of[c] = i; rodOf[i] = c++; } else rodOf[i] = rodOf[s.parent];
        }
        bool segmentIsRod(int p) => of[rodOf[p]] == p;
        count = c; segmentOf = new int[c]; Array.Copy(of, segmentOf, c); rods = new WoodRod[c]; still = new WoodState[c]; order = new int[c]; deadRod = new bool[c]; fork = new bool[c];

        var m1 = new Vector3[c]; var sq = new Vector3[c]; var pr = new Vector3[c]; var da = new Vector4[c]; var pad = new float[c]; reach = new float[c];   // first and second moments about the pivot, drag x place, its size
        for (int i = 0; i < n; i++)
        {
            ref ShrubSegment s = ref segs[i]; int r = rodOf[i]; float a = s.axisRadius0.w, b = s.sideRadius1.w, L = s.Length; Vector3 at = s.PointAt(0.5f) - segs[of[r]].Pivot; if (of[r] == i) at = s.Axis * (L * 0.5f);
            float m = kind.density * Mathf.PI * L * (a * a + a * b + b * b) / 3f; Weigh(r, at, m); AlongAxis(r, s.Axis, L * L / 12f * m, 0.25f * m * a * b);
            float area = 1.0f * (a + b) * L * (of[r] == i ? 1f : 0.6f); Drag(r, at, area);
            void AlongAxis(int k, Vector3 x, float len, float round) { sq[k] += new Vector3(x.x * x.x, x.y * x.y, x.z * x.z) * len + Vector3.one * round; pr[k] += new Vector3(x.x * x.y, x.x * x.z, x.y * x.z) * len; }
        }
        float outline = 0f; Vector3 lo = Vector3.one * 1e9f, hi = -lo;
        foreach (var v in volumes) { outline += Mathf.PI * v.centreRadius.w * v.centreRadius.w; lo = Vector3.Min(lo, v.Centre - Vector3.one * v.centreRadius.w); hi = Vector3.Max(hi, v.Centre + Vector3.one * v.centreRadius.w); }
        float crown = volumes.Length == 0 ? 0f : 0.7f * (hi.y - lo.y) * 0.5f * (hi.x - lo.x + hi.z - lo.z), shelter = outline > 0f ? Mathf.Min(1f, crown / outline) : 1f;   // the outer clusters shelter the inner
        foreach (var v in volumes)
        {
            int r = rodOf[v.attachSegment]; float R = v.centreRadius.w, area = Mathf.PI * R * R; Vector3 at = v.Centre - segs[of[r]].Pivot;
            float m = kind.leafWeight * area; Weigh(r, at, m); sq[r] += Vector3.one * (0.1f * m * R * R); Drag(r, at, set.leafDrag * area * shelter); pad[r] = Mathf.Max(pad[r], 0.75f * R);
        }
        void Weigh(int k, Vector3 at, float m) { rods[k].mass += m; m1[k] += at * m; sq[k] += new Vector3(at.x * at.x, at.y * at.y, at.z * at.z) * m; pr[k] += new Vector3(at.x * at.y, at.x * at.z, at.y * at.z) * m; }
        void Drag(int k, Vector3 at, float area) { da[k] += new Vector4(at.x * area, at.y * area, at.z * area, area); }

        for (int k = 0; k < c; k++)
        {
            ref WoodRod r = ref rods[k]; ref ShrubSegment s = ref segs[of[k]]; order[k] = k; int p = s.parent;
            r.parent = p < 0 ? -1 : rodOf[p]; r.offset = p < 0 ? Vector3.zero : s.Pivot - segs[p].Pivot; r.axis = s.Axis; r.end = s.Axis * s.Length; r.radius = s.axisRadius0.w; r.tipRadius = s.sideRadius1.w;
            fork[k] = p >= 0 && s.axisStart == of[k]; deadRod[k] = dead != null && dead[of[k]];
            r.com = m1[k] / r.mass; Vector3 q = sq[k] - new Vector3(r.com.x * r.com.x, r.com.y * r.com.y, r.com.z * r.com.z) * r.mass, o = pr[k] - new Vector3(r.com.x * r.com.y, r.com.x * r.com.z, r.com.y * r.com.z) * r.mass;
            r.inertia = new Vector3(q.y + q.z, q.x + q.z, q.x + q.y); r.inertiaOff = -o;
            r.drag = 0.6f * da[k].w; r.dragAt = da[k].w > 0f ? new Vector3(da[k].x, da[k].y, da[k].z) / da[k].w : r.com; r.pad = pad[k];
            r.rest = Quaternion.identity; reach[k] = 0.5f * (s.Length + (p >= 0 && !fork[k] ? segs[p].Length : 0f)); Stiffen(ref r, kind.stiffness, reach[k]); mass += r.mass; height = Mathf.Max(height, s.End.y);
            still[k] = new WoodState { turn = Quaternion.identity, at = s.Pivot, ground = new Vector4(0f, 1f, 0f, -1e6f) };
        }
        var size = new int[n]; int thin = 0; for (int i = n - 1; i >= 0; i--) { size[i]++; if (segs[i].parent >= 0) size[segs[i].parent] += size[i]; }
        bool Twig(int i) => of[rodOf[i]] != i && segs[i].axisStart == i && segs[i].axisRadius0.w < 0.01f && size[i] <= 12;
        for (int i = 0; i < n; i++) if (Twig(i)) thin++; twigs = new int[thin]; for (int i = n - 1; i >= 0; i--) if (Twig(i)) twigs[--thin] = i;
        next = new int[c]; for (int k = 0; k < c; k++) next[k] = -1; for (int k = c - 1; k > 0; k--) if (!fork[k] && rods[k].parent >= 0) next[rods[k].parent] = k;
        bears = new float[c]; var one = new float[c]; var here = new float[c]; for (int k = 0; k < c; k++) one[k] = 1f; var blow = new Vector3[c]; var mm = new Vector3[c]; var ff = new Vector3[c]; var g = new Vector3(0f, -9.81f, 0f);
        rests = new float[c]; WoodFast.Check(rods, still, order, c, one, blow, g, 0f, rests, mm, ff); leans = new Vector2(mm[0].x, mm[0].z).magnitude;
        for (int w = 0; w < 4; w++)
        {
            Vector3 u = new Vector3(w == 0 ? 1f : w == 1 ? -1f : 0f, 0f, w == 2 ? 1f : w == 3 ? -1f : 0f) * StormAt; for (int k = 0; k < c; k++) blow[k] = u * Mathf.Clamp01(0.4f + 0.6f * still[k].at.y / Mathf.Max(height, 1f));
            WoodFast.Check(rods, still, order, c, one, blow, Vector3.zero, 2.5f, here, mm, ff); for (int k = 0; k < c; k++) bears[k] = Mathf.Max(bears[k], here[k]); turns = Mathf.Max(turns, new Vector2(mm[0].x, mm[0].z).magnitude);
        }
    }

    WoodLimbs _limbs; public WoodLimbs Limbs => _limbs ??= new WoodLimbs(this);     // for snow

    // How much each rod bends of a lean of the whole tree (WoodTree.Lean): the more, the longer and thinner it is, nothing at the foot. In such measure that a lean of 1 moves the leaves by the tree's height, on average.
    float[] _limber;
    public float[] Limber
    {
        get
        {
            if (_limber != null) return _limber; var l = new float[count]; var turn = new float[count]; var off = new Vector3[count]; float sum = 0f, all = 0f;
            for (int i = 0; i < count; i++)
            {
                int p = rods[i].parent; l[i] = i == 0 ? 0f : rods[i].end.magnitude / Mathf.Pow(rods[i].radius + 0.03f, 0.8f); turn[i] = l[i]; if (p >= 0) { turn[i] += turn[p]; off[i] = off[p] + Vector3.Cross(Vector3.back * turn[p], still[i].at - still[p].at); }
                Vector3 tip = off[i] + Vector3.Cross(Vector3.back * turn[i], still[i].turn * rods[i].end); float w = rods[i].pad * rods[i].pad + 1e-4f; sum += w * tip.magnitude; all += w;
            }
            float k = sum > 0f ? height * all / sum : 0f; for (int i = 0; i < count; i++) l[i] *= k; return _limber = l;
        }
    }

    // Leaves a twig and all it carries out of what is drawn.
    public void Drop(int twig, float[] start) { start[twig] = 2f; for (int j = twig + 1; j < segments.Length; j++) { int p = segments[j].parent; while (p > twig) p = segments[p].parent; if (p == twig) start[j] = 2f; } }

    // The joint stands for the bending of length metres of wood: E I / L, and twist at a seventh of it (wood is soft in shear).
    public static void Stiffen(ref WoodRod r, float stiffness, float length)
    {
        float i = 0.25f * Mathf.PI * r.radius * r.radius * r.radius * r.radius, k = stiffness * i / Mathf.Max(length, 0.05f); r.bend = k; r.twist = 0.15f * k; r.damping = Mathf.Lerp(0.12f, 0.03f, (r.radius - 0.018f) / 0.007f); /* a clump of needles on a thin twig swings slowly: its joint needs more, or it goes on for ten seconds */
    }
}

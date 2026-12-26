using System;
using UnityEngine;

// Plain meshes for the lab and the pictures, and the torn ends for everyone. Built in the tree's own space at rest; every point rides on a segment (id, t) like the real bark, so the pose moves it.
public sealed class WoodSkin
{
    public Vector3[] arm = new Vector3[256];       // from the centreline to the point
    public Vector3[] normal = new Vector3[256];
    public Vector2[] ride = new Vector2[256];      // x segment (from segments.Length on: second halves), y t (may lie outside 0 .. 1)
    public Color32[] color = new Color32[256];     // linear
    public Vector4[] skin = new Vector4[256];      // bark, metres: x round, y along from the root, z 1 (0: bare wood, the colour alone), w the girth here
    public int[] tri = new int[768];
    public Vector3[] at = new Vector3[256], dir = new Vector3[256];   // posed, the tree's space
    public int points, corners;

    // One with room for so many.
    public static WoodSkin Of(int points, int corners) => new WoodSkin { arm = new Vector3[points], normal = new Vector3[points], ride = new Vector2[points], color = new Color32[points], skin = new Vector4[points], at = new Vector3[points], dir = new Vector3[points], tri = new int[corners], _rides = new Vector3[points] };
    public void Clear() { points = corners = 0; leaves = pads = int.MaxValue; }
    public int Point(Vector3 a, Vector3 n, float seg, float t, Color c)
    {
        if (points == arm.Length) { int m = 2 * points; Array.Resize(ref arm, m); Array.Resize(ref normal, m); Array.Resize(ref ride, m); Array.Resize(ref color, m); Array.Resize(ref skin, m); Array.Resize(ref at, m); Array.Resize(ref dir, m); }
        arm[points] = a; normal[points] = n; ride[points] = new Vector2(seg, t); color[points] = c; skin[points] = default; return points++;
    }
    public void Tri(int a, int b, int c) { if (corners + 3 > tri.Length) Array.Resize(ref tri, 2 * tri.Length); tri[corners++] = a; tri[corners++] = b; tri[corners++] = c; }
    public void Quad(int a, int b, int c, int d) { Tri(a, b, c); Tri(a, c, d); }

    // ride, and a leaf's number (0 .. 1, by chance; 0: not a leaf) in z.
    public Vector3[] Rides() { if (_rides.Length < points) _rides = new Vector3[arm.Length]; for (int i = 0; i < points; i++) _rides[i] = new Vector3(ride[i].x, ride[i].y, i >= pads ? -PadOwn((i - pads) / WoodMeshes.PadPoints) : i >= leaves ? Mathf.Max(0.001f, WoodMath.Hash01((uint)((i - leaves) / 4), 8u)) : 0f); return _rides; }
    Vector3[] _rides = Array.Empty<Vector3>(); public int pads = int.MaxValue; public static float PadOwn(int k) => 0.02f + 0.98f * WoodMath.Hash01((uint)k, 12u); public int leaves = int.MaxValue;   // pads: the first point of the snow cushions; the first point that belongs to a leaf

    // As posed now, ready to draw. Main thread only.
    public Mesh ToMesh()
    {
        var m = new Mesh { name = "Wood", hideFlags = HideFlags.HideAndDontSave, indexFormat = points > 65000 ? UnityEngine.Rendering.IndexFormat.UInt32 : UnityEngine.Rendering.IndexFormat.UInt16 };
        m.SetVertices(at, 0, points); m.SetNormals(dir, 0, points); m.SetColors(color, 0, points); m.SetUVs(1, skin, 0, points); m.SetTriangles(tri, 0, corners, 0); return m;
    }

    // Moves every point with its segment, as Wood.shader's mode 1 does, change both: from 1 on a segment is hidden, every ring one point on its axis. start: WoodTree.start (null: whole).
    public void Pose(ShrubSegment[] segs, ShrubSegFrame[] poses, float[] start, WoodTree tree)
    {
        for (int i = 0; i < points; i++)
        {
            int s = (int)ride[i].x; float t = ride[i].y, thin = 1f; ShrubSegFrame f = poses[s]; bool gone = start != null && s < segs.Length && (start[s] >= 1f || i >= leaves && t < start[s]), cut = !gone && start != null && s < segs.Length && t < start[s]; if (cut) { t = start[s]; if (f.pivot.w > 0f && i < leaves) thin = Mathf.Lerp(1f, f.pivot.w, t) / Mathf.Lerp(1f, f.pivot.w, ride[i].y); }
            int r = s < segs.Length ? s : tree.shape.segmentOf[tree.twin[tree.shape.count + (s - segs.Length) % WoodTree.Spare]];
            float u = Mathf.Clamp01(t); Vector4 v = f.q0; float dot = Vector4.Dot(v, f.q1), sg = dot < 0f ? -1f : 1f; var q = WoodMath.Unit(new Quaternion(v.x + (f.q1.x * sg - v.x) * u, v.y + (f.q1.y * sg - v.y) * u, v.z + (f.q1.z * sg - v.z) * u, v.w + (f.q1.w * sg - v.w) * u));
            Vector3 a = arm[i] * (gone ? 0f : thin); if (cut) a -= segs[r].Axis * Vector3.Dot(a, segs[r].Axis);     // flat in the cut: at a bend rings lean, and would stand out of it as loops
            at[i] = (Vector3)f.pivot + q * (segs[r].Axis * (segs[r].Length * t) + a); dir[i] = q * normal[i];
        }
    }

    // The torn ends: ride.x is the share of the upper piece's motion, arm the place at rest.
    public void PoseTorn(ShrubSegment[] segs, ShrubSegFrame[] poses, int segment, int below = -2, int above = -1)
    {
        int p = segs[segment].parent; ShrubSegFrame f = poses[above >= 0 ? above : segment]; Quaternion q1 = new Quaternion(f.q1.x, f.q1.y, f.q1.z, f.q1.w), q0 = Quaternion.identity; Vector3 a1 = segs[segment].Pivot, a0 = Vector3.zero, m1 = f.pivot, m0 = poses.Length >= segs.Length + WoodTree.Spare ? (Vector3)poses[segs.Length + WoodTree.Spare - 1].pivot : Vector3.zero;
        if (p >= 0) { ShrubSegFrame g = poses[below >= 0 ? below : p]; q0 = new Quaternion(g.q1.x, g.q1.y, g.q1.z, g.q1.w); a0 = segs[p].Pivot; m0 = g.pivot; }
        for (int i = 0; i < points; i++) { float u = ride[i].x; at[i] = Vector3.LerpUnclamped(m0 + q0 * (arm[i] - a0), m1 + q1 * (arm[i] - a1), u); dir[i] = Vector3.LerpUnclamped(q0 * normal[i], q1 * normal[i], u); }
    }
}

public static partial class WoodMeshes
{
    static Color Dark(Color c, float k) => new Color(c.r * k, c.g * k, c.b * k, 1f);
    static Color Bark(in WoodKind k, int level) => Color.Lerp(k.bark, k.young, (level - 1) * 0.6f);   // as Shrub.shader

    // The round of a branch at one place: tube and torn end both take their points from here, so the bark of one lies on the other.
    struct Round
    {
        public Vector3 at, x, y; public float r, along; public float[] rim;     // rim: a trunk that is no circle (Rim), null: one
        public Round(in ShrubSegment s, Vector3 before, Vector3 after, float t)
        {
            Vector3 a = s.Axis, e1 = (Vector3)s.sideRadius1; a = Vector3.Lerp((before + a).normalized, (a + after).normalized, t).normalized; e1 = e1.sqrMagnitude > 0.5f ? e1 : WoodMath.Side(s.Axis);
            rim = null; at = s.Pivot + s.Axis * (t * s.Length); x = (e1 - a * Vector3.Dot(e1, a)).normalized; y = Vector3.Cross(a, x); r = Mathf.Lerp(s.axisRadius0.w, s.sideRadius1.w, t); along = s.wind.y + t * s.Length;
        }
        public Vector3 Way(float w) => x * Mathf.Cos(w) + y * Mathf.Sin(w);
        public float Out(float w) { if (rim == null) return r * Uneven(w); float q = Mathf.Repeat(w / (2f * Mathf.PI), 1f) * rim.Length; int i = (int)q % rim.Length; return r * Mathf.Lerp(rim[i], rim[(i + 1) % rim.Length], q - Mathf.Floor(q)); }
        float Uneven(float w) => (1f + 0.016f * Mathf.Sin(5f * w + 2f * along) + 0.014f * Mathf.Sin(3f * w + 1.3f * along));       // not quite round
        public float Angle(Vector3 d) => Mathf.Atan2(Vector3.Dot(d, y), Vector3.Dot(d, x));
        public Vector4 Skin(float w, float scale) => new Vector4(w * r * scale, along * scale, 1f, 2f * Mathf.PI * r * scale);
    }

    // The species' own bark for Wood.shader.
    public static void Dress(MaterialPropertyBlock m, ShrubSpecies s)
    {
        if (s == null || s.barkAlbedo == null || s.barkNormal == null || s.barkMask == null) return; m.SetTexture("_BarkAlbedo", s.barkAlbedo); m.SetTexture("_BarkNormal", s.barkNormal); m.SetTexture("_BarkMask", s.barkMask); m.SetFloat("_BarkTile", Mathf.Max(0.01f, s.barkTileMetres)); m.SetFloat("_WoodBark", 1f);
    }

    // Bark tubes of all segments thicker than thinnest.
    // How thick the snow stands at a place, 0 .. 1, in the bark's alpha: by the place, so that it runs on from limb to limb. Below about 0.13 there is none (Wood.shader, Bank).
    public static float Ridge(Vector3 p) => Mathf.Clamp01((0.82f + 0.36f * Mathf.Sin(p.x * 5.1f + p.z * 4.3f + 1.5f * p.y) + 0.30f * Mathf.Sin(p.x * -2.3f + p.z * 3.1f + p.y + 2f) + 0.2f * Mathf.Sin(p.x * 11.3f - p.z * 9.7f + 4f * p.y)) / 1.68f);
    public static void Bark(WoodSkin m, WoodShape sh, float thinnest, Predicate<int> only = null)
    {
        m.Clear(); var segs = sh.segments; int n = segs.Length; var next = new int[n]; for (int i = 0; i < n; i++) next[i] = -1; for (int i = 0; i < n; i++) if (segs[i].parent >= 0 && segs[i].axisStart != i) next[segs[i].parent] = i;
        for (int i = 0; i < n; i++)
        {
            ref ShrubSegment s = ref segs[i]; if (s.axisRadius0.w < thinnest || (only != null && !only(i))) continue; int sides = s.axisRadius0.w > 0.15f ? 30 : s.axisRadius0.w > 0.04f ? 14 : s.axisRadius0.w > 0.015f ? 7 : 4;
            Vector3 before = s.parent >= 0 && s.axisStart != i ? segs[s.parent].Axis : s.Axis, after = next[i] >= 0 ? segs[next[i]].Axis : s.Axis; int rings = s.Length > 0.6f ? 4 : 2, first = m.points; Color c = Bark(sh.kind, s.level);
            for (int k = 0; k <= rings; k++)
            {
                float t = k / (float)rings, thin = k == rings && next[i] < 0 ? 0.3f : 1f; var o = new Round(s, before, after, t); c.a = Ridge(s.PointAt(t));
                for (int j = 0; j <= sides; j++) { float w = j * 2f * Mathf.PI / sides; Vector3 d = o.Way(w); int p = m.Point(d * (o.Out(w) * thin), d, i, t, c); m.skin[p] = o.Skin(w, 1f); }
            }
            for (int k = 0; k < rings; k++) for (int j = 0; j < sides; j++) { int a = first + k * (sides + 1) + j, b = a + sides + 1; m.Quad(a, b, b + 1, a + 1); }
        }
    }

    // Lumps of snow on the clumps of leaves, where it falls: on the highest leaf over each place, and on those well below it, smaller. They ride on the leaf's segment; skin.xyz is their middle.
    // Rounded and closed. The shader lets them grow (LumpGrow, change both): x how wide, y how high, m. One after the other they appear, small; the height is the depth of the snow, a few big ones more, and wide enough neighbours become one pillow.
    public const int PadPoints = 26;
    public static Vector2 LumpGrow(float load, float own) { float over = load - 9f * own, a = Mathf.Clamp01(over / 3f), w = Mathf.Clamp01(over / 16f); a = a * a * (3f - 2f * a); return new Vector2(a * (0.4f + 0.6f * w * (2f - w)), a * Mathf.Min(load + 1f, 30f) / 95f * (0.6f + 0.8f * (own * 17f - Mathf.Floor(own * 17f)))); }
    // y again for a lump r m wide each way: never higher than 0.8 of that, a thin tuft carries no ball; the rest has slid off.
    public static float LumpHigh(Vector2 grow, float r) { float most = 0.8f * r * grow.x; return most > 1e-5f ? most * (1f - Mathf.Exp(-grow.y / most)) : 0f; }
    public static void Pads(WoodSkin m, WoodShape sh, ShrubData d, int most = 1400)
    {
        m.pads = m.points; if (d.Leaves == null || d.Leaves.Length == 0) return; bool pine = sh.kind.density < 900f; float cell = pine ? 0.22f : 0.27f, size = pine ? 0.21f : 0.18f; int n = d.Leaves.Length; var high = new float[n]; var by = new int[n]; var at = new Vector3[n];
        for (int i = 0; i < n; i++) { ref ShrubLeaf l = ref d.Leaves[i]; at[i] = sh.segments[l.Segment].PointAt(l.T) + l.Tip * (0.2f * l.BladeLength); high[i] = -at[i].y; by[i] = i; } Array.Sort(high, by);
        var last = new System.Collections.Generic.Dictionary<long, float>(); Color white = new Color(0.86f, 0.88f, 0.90f); var put = new System.Collections.Generic.List<(int leaf, Vector3 p, bool under)>();
        for (int q = 0; q < n && put.Count < most; q++)
        {
            int i = by[q]; ref ShrubLeaf l = ref d.Leaves[i]; if (sh.deadRod[sh.rodOf[l.Segment]]) continue; Vector3 p = at[i]; long key = ((long)Mathf.Floor(p.x / cell) << 32) ^ (uint)(int)Mathf.Floor(p.z / cell); bool under = last.TryGetValue(key, out float y); if (under && p.y > y - 1.1f) continue; last[key] = p.y;
            if (WoodMath.Hash01((uint)i, 60u) >= (pine ? 0.2f : 0.12f)) put.Add((i, p, under));   // some clumps have shed theirs: green shows between, however much there is
        }
        foreach (var (i, p, under) in put)
        {
            ref ShrubLeaf l = ref d.Leaves[i]; float R(uint k) => WoodMath.Hash01((uint)i, 40u + k); Vector3 near = Vector3.zero; float far = 0.95f; foreach (var o in put) { Vector3 to = o.p - p; float a = to.magnitude; if (a > 0.05f && a < far && Mathf.Abs(to.y) < 0.6f * a) { far = a; near = to; } }
            // a few big ones, many small: grown wide they run into each other. Drawn round: xz in metres at its widest, y 0 .. 1 of its height, which is the depth of the snow (LumpGrow)
            float r = Mathf.Min(size * Mathf.Lerp(0.6f, 1.7f, R(0u) * R(0u)), 1.1f * l.BladeLength * (pine ? 1f : 1.5f)) * (under ? 0.75f : 1f), flat = new Vector2(near.x, near.z).magnitude, turn = flat > 0.01f ? Mathf.Atan2(near.z, near.x) : 6.28f * R(2u), longer = flat > 0.01f ? Mathf.Clamp(0.7f * flat / r, 1f, 1.3f) : Mathf.Lerp(1f, 1.25f, R(3u)), leans = flat > 0.01f ? Mathf.Clamp(near.y / flat, -0.5f, 0.5f) : 0f; ref ShrubSegment s = ref sh.segments[l.Segment]; int on = l.Segment; float along = l.T; Vector3 mid = p - s.PointAt(along); int f = m.points;
            void Put(Vector3 o) { int k = m.Point(mid + o, Vector3.zero, on, along, white); m.skin[k] = new Vector4(mid.x, mid.y, mid.z, -r); }
            Put(Vector3.up); for (int ring = 0; ring < 3; ring++) for (int k = 0; k < 8; k++)
            {
                float a = (k + (ring == 1 ? 0.5f : 0f)) * 0.7854f, w = r * (ring == 0 ? 0.56f : ring == 1 ? 1f : 0.76f) * Mathf.Lerp(0.86f, 1.14f, R(5u + (uint)k)) * Mathf.Lerp(0.94f, 1.06f, R(21u + (uint)(ring * 8 + k))), x = Mathf.Cos(a) * longer, z = Mathf.Sin(a);
                Put(new Vector3((x * Mathf.Cos(turn) - z * Mathf.Sin(turn)) * w, (ring == 0 ? 0.80f : ring == 1 ? 0.22f : -0.28f) + 0.24f * (R(50u + (uint)(ring * 8 + k)) - 0.5f) + 2f * x * w * leans, (x * Mathf.Sin(turn) + z * Mathf.Cos(turn)) * w));
            }
            Put(Vector3.up * -0.12f); int c0 = m.corners;
            for (int k = 0; k < 8; k++)
            {
                int n1 = (k + 1) % 8, A = f + 1, B = f + 9, C = f + 17; m.Tri(f, A + n1, A + k);                              // the top
                m.Tri(A + k, A + n1, B + k); m.Tri(A + n1, B + n1, B + k); m.Tri(B + k, C + n1, C + k); m.Tri(B + k, B + n1, C + n1);      // its shoulder, and the bulge back in below it
                m.Tri(f + 25, C + k, C + n1);
            }
            for (int q = c0; q < m.corners; q += 3) { int a = m.tri[q], b2 = m.tri[q + 1], c2 = m.tri[q + 2]; Vector3 nn = Vector3.Cross(m.arm[b2] - m.arm[a], m.arm[c2] - m.arm[a]); m.normal[a] += nn; m.normal[b2] += nn; m.normal[c2] += nn; }
            for (int q = f; q < m.points; q++) m.normal[q] = m.normal[q].normalized;
        }
    }

    public const float kFanLow = 0.05f, kFanWide = 0.42f;      // half its width at the twig and at the tips, in lengths: Needles in Wood.shader
    // One quad per leaf, larger when only some of them are drawn.
    public static void Leaves(WoodSkin m, WoodShape sh, ShrubData d, int most)
    {
        m.leaves = m.points; if (most <= 0 || d.Leaves == null || d.Leaves.Length == 0) return; bool pine = sh.kind.density < 900f; float share = Mathf.Min(1f, most / (float)d.Leaves.Length), grow = Mathf.Min(1f / Mathf.Sqrt(share), 2.2f); Color tone = sh.kind.density > 900f ? new Color(0.13f, 0.22f, 0.05f) : new Color(0.07f, 0.15f, 0.06f);
        for (int i = 0; i < d.Leaves.Length; i++)
        {
            if (WoodMath.Hash01((uint)i, 5u) > share) continue; ref ShrubLeaf l = ref d.Leaves[i]; if (sh.deadRod[sh.rodOf[l.Segment]]) continue; ref ShrubSegment s = ref sh.segments[l.Segment]; Vector3 side = Vector3.Cross(l.Normal, l.Tip).normalized; float L = l.BladeLength * grow; Color c = Dark(tone, 0.75f + 0.5f * WoodMath.Hash01((uint)i, 9u)); int f = m.points; float low = L * (pine ? kFanLow : 0.18f), wide = L * (pine ? kFanWide : 0.24f);      // a pine's is a fan of needles, cut out by the shader
            m.Point(side * -low, l.Normal, l.Segment, l.T, c); m.Point(side * low, l.Normal, l.Segment, l.T, c); m.Point(l.Tip * L + side * wide, l.Normal, l.Segment, l.T, c); m.Point(l.Tip * L - side * wide, l.Normal, l.Segment, l.T, c); m.Quad(f, f + 1, f + 2, f + 3); for (int k = 0; k < 4; k++) m.skin[f + k] = new Vector4(l.Tip.x, l.Tip.y, l.Tip.z, L);      // where it points and how long it is: it hangs down under snow
        }
    }

    struct Link { public int segment; public float start; public Vector3 before, after; } static readonly Link[] s_links = new Link[16]; static readonly (Round o, float w)[] s_rows = new (Round, float)[9];   // kept: shaping an end allocates nothing

    static readonly Color DryWood = new Color(0.33f, 0.24f, 0.15f), DryHeart = new Color(0.25f, 0.17f, 0.10f);      // dead wood just torn: paler and duller than live, grey only outside, where the weather was

    // The torn ends of one break: for every fibre the piece that stayed below and the piece that went with the branch; whole fibres run through from one to the other.
    public static void Torn(WoodSkin m, WoodTree t, WoodBreak b)
    {
        var sh = t.shape; var segs = sh.segments; int over = b.rod, seg = over < sh.count ? sh.segmentOf[over] : -1; if (seg < 0 || b.side != Vector2.zero) return; float inv = 1f / t.scale, hand = Vector3.Dot(Vector3.Cross(b.e1, b.e2), b.axis) < 0f ? -1f : 1f; var rows = s_rows;
        int links = 0; float reached = 0f; for (int q = over, last = segs[seg].parent >= 0 && segs[seg].axisStart != seg ? segs[seg].parent : seg; q >= 0 && links < s_links.Length && reached * t.scale <= b.cut + b.half + b.radius; ) { int g = sh.segmentOf[q], f = t.Next(q); s_links[links++] = new Link { segment = g, start = reached, before = segs[last].Axis, after = f >= 0 ? segs[sh.segmentOf[f]].Axis : segs[g].Axis }; reached += segs[g].Length; last = g; q = f; }
        float low = b.parted ? b.Below - 0.2f * b.radius : Mathf.Min(0f, b.cut - b.half) - (sh.fork[over] ? 0f : 0.35f * b.radius), high = b.cut + b.half + (b.flat ? 0.6f : 0.2f) * b.radius; /* both ends reach into the sound wood */ float root = b.parted ? 0f : t.Rooted(seg) * segs[seg].Length * t.scale; if (root > 0f) low = Mathf.Min(root, 0.8f * Mathf.Max(0f, b.Below)); Color bark = Bark(sh.kind, segs[seg].level), wood = sh.kind.wood, heart = sh.kind.heart; float gray = Mathf.Max(t.condition.dead, sh.deadRod[over] ? 0.8f : 0f), burnt = t.burnt[over];
        if (!b.flat) { wood = Split(wood); heart = Split(heart); }     // what tore shows the same wood as a wound (WoodWound), trunk or limb
        if (gray > 0f) { wood = Color.Lerp(wood, b.flat ? new Color(0.50f, 0.44f, 0.36f) : DryWood, gray * 0.8f); heart = Color.Lerp(heart, b.flat ? new Color(0.36f, 0.29f, 0.22f) : DryHeart, gray * 0.8f); }
        if (burnt > 0f) { bark = Color.Lerp(bark, new Color(0.05f, 0.045f, 0.04f), Mathf.Clamp01(burnt * 5f)); }
        if (!b.flat) { if (root > 0f && !b.stubGone) { var o = LineAt(segs, links, low * inv, b.rim); Knob(m, o, o.at, segs[seg].Axis, 0f, 0f, wood, heart); } if (!b.stubGone) Rough(m, b, segs, links, low, high, true, bark, wood, heart, burnt, t.scale); if (!b.overGone) Rough(m, b, segs, links, low, high, false, bark, wood, heart, burnt, t.scale); }
        for (int k = 0; k < WoodBreak.Fibres; k++)
        {
            WoodBreak.Cell c = WoodBreak.Cells[k]; float z = b.cut + b.torn[k] * b.half; Color w = Color.Lerp(wood, heart, c.ring == 0 ? 0.8f : c.ring == 1 ? 0.35f : 0f); w = Dark(w, (b.flat ? 0.94f : 0.85f) + (b.flat ? 0.08f : 0.25f) * WoodMath.Hash01(b.seed, 200u + (uint)k));
            if ((b.alive >> k & 1u) != 0u) { Fibre(low, high); }   // each half rides on its own side: the bend is spread by Bridge
            else if (b.flat) { Fibre(low, Mathf.Max(z - 0.004f, b.Below + 0.003f), true, true); Fibre(high, Mathf.Min(z + 0.004f, b.cut + b.half - 0.003f), false, true); }   // a hair beyond where the ShrubSystem's bark ends: its folded rings lie in that plane

            // a slab of it from one height to another: a whole fibre, or a sawn end
            void Fibre(float from, float to, bool below = true, bool blunt = false)
            {
                if (blunt && (below ? b.stubGone : b.overGone) || !blunt && b.stubGone) return; int rings = blunt ? 3 : 8; float len = to - from, mid = c.mid.magnitude, am = (c.a0 + c.a1) * 0.5f, up = below ? 0f : 1f, turned = 99f, frayed = blunt ? 1f : 1f - Mathf.Clamp01((WoodBreak.Fibres - b.left) * 0.08f) * 0.35f;
                Vector3 outward = (b.e1 * c.mid.x + b.e2 * c.mid.y).normalized, across = Vector3.Cross(b.axis, outward);
                // The corner at angle a and share of the radius out, h metres up. Bark lies a little outside the tube it runs on over.
                (Round o, float w) Row(float h)
                {
                    Round o = LineAt(segs, links, h * inv, b.rim); float w0 = o.Angle(outward); if (turned > 90f) turned = w0 < 0f ? w0 + 2f * Mathf.PI : w0; return (o, w0 + 2f * Mathf.PI * Mathf.Round((turned - w0) / (2f * Mathf.PI)));
                }
                Vector3 At(in (Round o, float w) row, float a, float share, float wide, bool rough, out Vector3 way, out Vector4 skin)
                {
                    ref readonly Round o = ref row.o; float w = row.w + hand * (a - am) * wide; way = o.Way(w); skin = rough ? o.Skin(w, t.scale) : default;
                    return o.at + way * (o.Out(w) * (1f - burnt) * (mid + (share - mid) * wide) * (c.ring == 2 && share == 1f ? 1.009f : 1f));
                }
                for (int j = 0; j <= rings; j++) rows[j] = Row(from + len * j / rings);
                for (int face = 0; face < 4; face++)
                {
                    bool rough = face == 2 && c.ring == 2; int first = m.points, cols = rough ? 3 : 1, G = (face + 1) & 3; float a0 = face == 0 || face == 3 ? c.a0 : c.a1, a1 = G == 0 || G == 3 ? c.a0 : c.a1, r0 = face < 2 ? c.r0 : c.r1, r1 = G < 2 ? c.r0 : c.r1;
                    for (int j = 0; j <= rings; j++) for (int i = 0; i <= cols; i++)
                    {
                        float u = j / (float)rings, v = i / (float)cols, wide = Mathf.Lerp(1f, frayed, 4f * u * (1f - u)); Vector3 p = At(rows[j], Mathf.Lerp(a0, a1, v), Mathf.Lerp(r0, r1, v), wide, rough, out var way, out var skin), n = face == 2 ? way : face == 0 ? -way : across * (face == 1 ? 1f : -1f);
                        Color q = rough ? bark : Dark(w, face == 2 ? 1f : 0.92f - 0.25f * (1f - u)); if (burnt > 0f && c.ring == 2) q = Color.Lerp(q, bark, 0.7f); int at = m.Point(p, n, blunt ? up : u * u * (3f - 2f * u), 0f, q); m.skin[at] = skin;
                    }
                    for (int j = 0; j < rings; j++) for (int i = 0; i < cols; i++) { int a = first + j * (cols + 1) + i, d = a + cols + 1; if (len > 0f) m.Quad(a, a + 1, d + 1, d); else m.Quad(a, d, d + 1, a + 1); }
                }
                if (blunt)
                {   // the sawn face
                    int f = m.points, cols = c.ring == 2 ? 3 : c.ring == 1 ? 5 : 12; for (int j = 0; j < 2; j++) for (int i = 0; i <= cols; i++) m.Point(At(rows[rings], Mathf.Lerp(c.a0, c.a1, i / (float)cols), j == 0 ? c.r0 : c.r1, 1f, false, out _, out _), b.axis * Mathf.Sign(len), up, 0f, w);
                    for (int i = 0; i < cols; i++) m.Quad(f + i, f + i + 1, f + cols + i + 2, f + cols + i + 1);
                }
            }
        }
    }
}

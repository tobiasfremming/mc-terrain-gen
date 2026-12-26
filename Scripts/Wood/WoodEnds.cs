using System;
using UnityEngine;

// The ends of what broke right through, and the halves of a trunk split lengthwise. One closed face a side, drawn out into fibres: nothing in it can stand loose.
public static partial class WoodMeshes
{
    // The middle of the branch h m (object space) above the broken rod's old joint, at rest; s_links holds the segments it runs through.
    static Round LineAt(ShrubSegment[] segs, int links, float h, float[] rim)
    {
        int k = 0; while (k + 1 < links && h > s_links[k + 1].start) k++; ref Link l = ref s_links[k]; return new Round(segs[l.segment], l.before, l.after, (h - l.start) / segs[l.segment].Length) { rim = rim };
    }

    // An outline (a closed loop of points round 'at', in the plane of x and y) as the share of radius r it reaches at Rims even angles from x towards y: Round's rim. For a trunk that is no circle; WoodBreak.rim null is one.
    public const int Rims = 64;
    public static float[] Rim(System.Collections.Generic.List<Vector3> loop, Vector3 at, Vector3 x, Vector3 y, float r)
    {
        var rim = new float[Rims];
        for (int k = 0; k < Rims; k++)
        {
            float w = 2f * Mathf.PI * k / Rims, cx = Mathf.Cos(w), cy = Mathf.Sin(w), far = 0f;
            for (int i = 0; i < loop.Count; i++)
            {   // where the ray at this angle leaves the loop
                Vector3 a = loop[i] - at, b = loop[(i + 1) % loop.Count] - at; float ax = Vector3.Dot(a, x), ay = Vector3.Dot(a, y), bx = Vector3.Dot(b, x), by = Vector3.Dot(b, y), sa = ay * cx - ax * cy, sb = by * cx - bx * cy; if (sa > 0f == sb > 0f) continue;
                float u = sa / (sa - sb); far = Mathf.Max(far, (ax + u * (bx - ax)) * cx + (ay + u * (by - ay)) * cy);
            }
            rim[k] = far > 0f ? far / r : 1f;
        }
        return rim;
    }

    static int[] s_cell = Array.Empty<int>();
    // One side of a tear: bark up to a ragged edge, and inside it the torn wood, every few millimetres of it drawn out as far as its fibre held. What still holds is not here (Torn). Coarser while it is still tearing, for then it is made again and again.
    static void Rough(WoodSkin m, WoodBreak b, ShrubSegment[] segs, int links, float low, float high, bool below, Color bark, Color wood, Color heart, float burnt, float scale)
    {
        float inv = 1f / scale, r = b.radius, up = below ? 0f : 1f, sign = below ? 1f : -1f, from = below ? low : high, half = b.half, hand = Vector3.Dot(Vector3.Cross(b.e1, b.e2), b.axis) < 0f ? -1f : 1f; bool whole = b.left == 0 || b.done; uint seed = b.seed + (below ? 0u : 977u);
        int cols = Mathf.Clamp(Mathf.RoundToInt(2f * Mathf.PI * r / 0.009f), 10, 200) & ~1, rings = Mathf.Clamp(Mathf.RoundToInt(r / 0.035f), 2, 8); if (!whole) { cols = Mathf.Max(10, cols / 2 & ~1); rings = Mathf.Max(2, rings / 2); }
        float skin = Mathf.Clamp(0.07f * r, 0.0015f, 0.028f), inner = 1f - skin / r, s1 = 6.28f * WoodMath.Hash01(b.seed, 700u), s2 = 6.28f * WoodMath.Hash01(b.seed, 701u), s3 = 6.28f * WoodMath.Hash01(b.seed, 702u); int wide = rings + 1;
        if (s_open.Length < cols * wide || s_cell.Length < cols * wide) { int n = 200 * 9; if (s_open.Length < n) { s_open = new Vector3[n]; s_openN = new Vector3[n]; s_openH = new float[n]; s_openIn = new float[n]; } s_cell = new int[n]; }
        float turned = 99f; Vector3 On(float h, float w, float share, out Vector3 way, out Vector4 uv)
        {
            Round o = LineAt(segs, links, h * inv, b.rim); float a = o.Angle(b.e1); if (turned > 90f) turned = a; a += 2f * Mathf.PI * Mathf.Round((turned - a) / (2f * Mathf.PI)) + hand * w; way = o.Way(a); a = Mathf.Repeat(a, 2f * Mathf.PI); uv = o.Skin(a, scale); return o.at + way * (o.Out(a) * (1f - burnt) * share);
        }
        // Where the fibres tore, by angle and share of the radius: those of WoodBreak, their borders wavy and rounded off.
        float Tore(float w, float share, out int cell)
        {
            float a = w + 0.13f * Mathf.Sin(3f * w + s1 + 5f * share) + 0.07f * Mathf.Sin(8f * w + s2), q = share + 0.05f * Mathf.Sin(5f * w + s3); int ring = q < 0.34f ? 0 : q < 0.68f ? 1 : 2, n = ring == 0 ? 4 : ring == 1 ? 10 : 18, first = ring == 0 ? 0 : ring == 1 ? 4 : 14;
            float u = Mathf.Repeat(a / (2f * Mathf.PI) * n - 0.37f * ring * n / (2f * Mathf.PI), n); int j = Mathf.Min((int)u, n - 1); cell = first + j; int beside = first + (j + 1) % n; float f = Mathf.Clamp01((u - j - 0.5f) * 2f); f = f * f * (3f - 2f * f);
            return b.cut + 0.72f * half * Mathf.Lerp(Held(cell), Held(beside), f);
        }
        float Held(int k) => (b.alive >> k & 1u) != 0u ? 0f : b.torn[k];
        float Keep(float h) => below ? Mathf.Max(h, low + 0.08f * (high - low)) : Mathf.Min(h, high - 0.08f * (high - low));
        float Edge(int c) { float w = c * 2f * Mathf.PI / cols, h = Tore(w, 1f, out int k); return (b.alive >> k & 1u) != 0u ? b.cut : Keep(h - sign * half * (0.05f + 0.22f * WoodMath.Hash01(seed + (uint)(c % cols), 703u))); }

        // the wood: a few fibres long, most of them short
        for (int c = 0; c < cols; c++) for (int j = 0; j <= rings; j++)
        {
            float w = c * 2f * Mathf.PI / cols, share = inner * j / rings, h = Tore(w, share, out int k); uint own = seed + (uint)(j == 0 ? 0 : c * 16 + j); float R = WoodMath.Hash01(own, 704u), S = WoodMath.Hash01(own, 705u); bool holds = (b.alive >> k & 1u) != 0u; if (holds) h = b.cut; else { h = Keep(h + half * (0.16f * (S - 0.5f) + sign * ((c + j & 1) == 0 ? 0.10f + 0.62f * R * R * R * R : -0.10f * S))); h = below ? Mathf.Min(h, high) : Mathf.Max(h, low); }
            if (j == rings) { float e = Edge(c); h = below ? Mathf.Max(h, e) : Mathf.Min(h, e); }
            int i = c * wide + j; s_cell[i] = k; s_openH[i] = h; Vector3 p = On(h, w, share, out var way, out _); if (!holds && j > 0) p += way * (0.45f * b.bent[k] * share * R * Mathf.Max(0f, sign * (h - Edge(c))) * inv); s_open[i] = p;
        }
        Vector3 along = b.axis * sign; int f0 = m.points;
        for (int c = 0; c < cols; c++) for (int j = 0; j <= rings; j++)
        {
            int i = c * wide + j, l = (c + 1) % cols * wide + j, q = (c + cols - 1) % cols * wide + j, o = c * wide + Mathf.Min(j + 1, rings), n0 = c * wide + Mathf.Max(j - 1, 0); Vector3 n = Vector3.Cross(s_open[l] - s_open[q], s_open[o] - s_open[n0]); if (j == 0 || n.sqrMagnitude < 1e-16f) n = along; n = n.normalized; if (Vector3.Dot(n, along) < 0f) n = -n;
            float mean = 0.25f * (s_openH[l] + s_openH[q] + s_openH[o] + s_openH[n0]), stands = Mathf.Clamp(sign * (s_openH[i] - mean) / Mathf.Max(half, 0.001f), -0.6f, 0.6f), share = j / (float)rings;
            Color t = Dark(Color.Lerp(heart, wood, Mathf.Clamp01(1.5f * share - 0.2f)), Mathf.Clamp(0.86f + 0.9f * stands, 0.42f, 1.25f) * ((c + j & 1) == 0 ? 1.05f : 0.6f) * (0.72f + 0.5f * WoodMath.Hash01(b.seed + (uint)(c / 2 * 16 + j), 706u))); if (burnt > 0f) t = Color.Lerp(t, bark, 0.8f * Mathf.Clamp01(4f * burnt)); m.Point(s_open[i], n, up, 0f, t);
        }
        for (int c = 0; c < cols; c++) { int d = (c + 1) % cols; for (int j = 0; j < rings; j++) m.Quad(f0 + c * wide + j, f0 + d * wide + j, f0 + d * wide + j + 1, f0 + c * wide + j + 1); }

        // the bark, strip by strip, so that its picture runs on; under its edge the outside of the wood
        for (int c = 0; c < cols; c++)
        {
            int f = m.points; for (int d = 0; d < 2; d++)
            {
                int k = (c + d) % cols; float w = k * 2f * Mathf.PI / cols, edge = Edge(k);
                for (int j = 0; j <= kBarkRows; j++) { float v = 1f - j / (float)kBarkRows; v *= v; float h = Mathf.Lerp(edge, from, v); Vector3 p = On(h, w, 1.004f, out var way, out var uv); if (d == 1 && uv.x < m.skin[f + j].x - 0.5f * uv.w) uv.x += uv.w; else if (d == 1 && uv.x > m.skin[f + j].x + 0.5f * uv.w) uv.x -= uv.w; int at = m.Point(p, way, up, 0f, j == kBarkRows ? Dark(bark, 0.45f) : bark); m.skin[at] = uv; }
                Vector3 lip = On(edge, w, inner, out var side, out _); m.Point(m.arm[m.points - 1], along, up, 0f, Dark(bark, 0.35f)); m.Point(lip, along, up, 0f, Dark(bark, 0.3f)); m.Point(lip, side, up, 0f, Dark(m.color[f0 + k * wide + rings], 0.6f)); m.Point(s_open[k * wide + rings], side, up, 0f, m.color[f0 + k * wide + rings]);
            }
            int n = kBarkRows + 5; for (int j = 0; j < kBarkRows; j++) m.Quad(f + j, f + n + j, f + n + j + 1, f + j + 1); for (int j = kBarkRows + 1; j < n - 1; j += 2) m.Quad(f + j, f + n + j, f + n + j + 1, f + j + 1);
        }

        // a few long splinters, each with its root down in the wood
        int many = !whole ? 0 : Mathf.Clamp(Mathf.RoundToInt(60f * r), 2, 18); for (int k = 0; k < many; k++)
        {
            float R(uint q) => WoodMath.Hash01(seed + (uint)k * 31u, 720u + q); int c = (int)(R(0u) * cols) % cols, j = rings - (int)(R(1u) * R(1u) * rings * 0.99f), i = c * wide + j; if ((b.alive >> s_cell[i] & 1u) != 0u) continue; float w = c * 2f * Mathf.PI / cols; Vector3 root = s_open[i]; On(s_openH[i], w, 1f, out var way, out _); Vector3 side = Vector3.Cross(b.axis, way).normalized;
            float thick = Mathf.Lerp(0.004f, 0.012f, R(2u) * R(2u)) * Mathf.Clamp(r / 0.2f, 0.15f, 1.3f), len = half * Mathf.Lerp(0.3f, 0.95f, R(3u) * R(3u)), lift = 0.05f + 0.35f * R(4u) * R(4u), lean = (R(5u) - 0.5f) * 0.3f, deep = Mathf.Min(0.35f * half, Mathf.Abs(s_openH[i] - from) * 0.8f); Color q0 = Dark(wood, 0.8f + 0.4f * R(6u)); if (burnt > 0f) q0 = Color.Lerp(q0, bark, 0.8f * Mathf.Clamp01(4f * burnt)); int f = m.points;
            for (int a = 0; a < 4; a++) for (int e = 0; e < 3; e++) { float v = a / 3f, x = 2.0944f * e + 0.5f; Vector3 o = side * (1.3f * Mathf.Cos(x)) + way * (0.6f * Mathf.Sin(x)); m.Point(root + (along * (v * (len + deep) - deep) + way * (len * lift * v * v - thick) + side * (len * lean * v * v) + o * (thick * (1f - 0.93f * v))) * inv, o.normalized, up, 0f, Dark(q0, 0.7f + 0.4f * v)); }
            for (int a = 0; a < 3; a++) for (int e = 0; e < 3; e++) { int g = f + 3 * a + e, g1 = f + 3 * a + (e + 1) % 3; m.Quad(g, g1, g1 + 3, g + 3); }
        }
    }

    // Across the split of a tree's trunk, towards the half that came off, at rest.
    public static Vector3 Across(WoodTree t) { int low = t.twin[t.shape.count]; foreach (var b in t.breaks) if (b.rod == low && b.side != Vector2.zero) return -(b.e1 * b.side.x + b.e2 * b.side.y).normalized; return Vector3.right; }

    // One half of a trunk split lengthwise, ring by ring: half a bark tube and the face it tore along, the same for both halves.
    sealed class Slab
    {
        public struct Link { public int k, rod, seg, rings; public float along; public Vector3 a0, a1; public bool last; }
        const int Arc = 14; readonly WoodTree t; readonly WoodShape sh; readonly ShrubSegment[] segs; readonly Vector3 n; readonly uint seed; readonly bool second; readonly float side, R; readonly int flat; readonly Color wood, heart; public readonly System.Collections.Generic.List<Link> links = new System.Collections.Generic.List<Link>(); public int Row => Arc + flat + 2;
        public Slab(WoodTree t, int low, Vector3 n, bool second, uint seed)
        {
            this.t = t; sh = t.shape; segs = sh.segments; this.n = n; this.second = second; this.seed = seed; side = second ? 1f : -1f; float gray = t.condition.dead; wood = Color.Lerp(Split(sh.kind.wood), DryWood, 0.8f * gray); heart = Color.Lerp(Split(sh.kind.heart), DryHeart, 0.8f * gray);
            R = segs[sh.segmentOf[low]].axisRadius0.w; flat = Mathf.Clamp(Mathf.RoundToInt(2f * R / 0.018f), 10, 48); float along = 0f; int before = -1;
            for (int k = 0; k < t.count - sh.count; k++)
            {
                int i = t.twin[sh.count + k]; if (i < low) continue; if (k > 0 && t.twin[sh.count + k - 1] >= i) continue; int seg = sh.segmentOf[i], next = t.Next(i); ref ShrubSegment s = ref segs[seg];
                links.Add(new Link { k = k, rod = second ? sh.count + k : i, seg = seg, along = along, last = k == t.count - sh.count - 1, rings = Mathf.Max(2, Mathf.CeilToInt(s.Length / 0.10f)), a0 = before >= 0 ? segs[before].Axis : s.parent >= 0 && s.axisStart != seg ? segs[s.parent].Axis : s.Axis, a1 = next >= 0 ? segs[sh.segmentOf[next]].Axis : s.Axis }); along += s.Length; before = seg;
            }
        }
        // how far the face stands out towards the second half, share of the radius: long waves, then strands that run along the grain and end one by one
        float Face(int q, float h) { float w = 1f - 2f * q / flat, x = q * 0.018f / 0.07f + 1.2f * Wave(h / 0.9f, seed + 811u); return Mathf.Min(1f, 5f * (1f - Mathf.Abs(w))) * (0.42f * (Wave(x * 0.6f + 9f, seed + 812u) - 0.5f) + 0.16f * (Wave(h / 0.35f + 13f * (q / 3), seed + 813u) - 0.5f) + ((q & 1) == 1 ? 0.03f : -0.03f)); }
        // Ring j of a link; the points ride as told. from: what the arms are measured from, if not the axis. Returns its first point.
        public int Ring(WoodSkin m, in Link l, int j, float ride, float at, Vector3 from, float slim = 1f)
        {
            ref ShrubSegment s = ref segs[l.seg]; float u = j / (float)l.rings, h = l.along + u * s.Length, thin = l.last && second && j == l.rings ? 0.5f : slim; int first = m.points; var o = new Round(s, l.a0, l.a1, u); Vector3 a = Vector3.Lerp((l.a0 + s.Axis).normalized, (s.Axis + l.a1).normalized, u).normalized, y = (n - a * Vector3.Dot(n, a)).normalized, x = Vector3.Cross(y, a); float w0 = o.Angle(x), turn = Mathf.Sign(Vector3.Dot(o.y, y) * side), r = o.r * thin;
            for (int q = 0; q <= Arc; q++) { float w = Mathf.PI * q / Arc, v = w0 + turn * w; Vector3 d = x * Mathf.Cos(w) + y * (side * Mathf.Sin(w)); int p = m.Point(from + d * (o.Out(v) * thin), d, ride, at, sh.kind.bark); m.skin[p] = o.Skin(v, 1f); }
            for (int q = 0; q <= flat; q++)
            {
                float w = 1f - 2f * q / flat, z = Face(q, h), slope = (Face(Mathf.Min(q + 1, flat), h) - Face(Mathf.Max(q - 1, 0), h)) / (4f / flat), tone = (0.76f + 0.34f * Wave(h / 0.45f + 17f * (q / 2), seed + 814u)) * ((q & 1) == 1 ? 0.68f : 1f) * Mathf.Clamp(1f - side * 1.1f * z, 0.7f, 1.2f), edge = o.Out(w0 + (w < 0f ? turn * Mathf.PI : 0f)) * thin;
                m.Point(from + x * (w * edge) + y * (z * r), (y + x * slope).normalized * -side, ride, at, Dark(Color.Lerp(wood, heart, 1f - 1.3f * Mathf.Abs(w)), tone));
            }
            return first;
        }
        public void Join(WoodSkin m, int a, int b) { for (int q = 0; q < Row - 1; q++) if (q != Arc) m.Quad(a + q, b + q, b + q + 1, a + q + 1); }
        // Closes the ring that begins at point 'ring' with splintered wood; dir: +1 up along the link's axis, -1 down.
        public void Close(WoodSkin m, in Link l, int ring, float dir, float ride, float at)
        {
            // as Rough: a cell every few centimetres, most of them short, a few drawn out long; nothing that runs across in rows
            int f = m.points, rows = Mathf.Clamp(Mathf.RoundToInt(R / 0.04f), 5, 10), wide = rows + 1; Vector3 a = segs[l.seg].Axis * dir; var at3 = new Vector3[(flat + 1) * wide]; var high = new float[at3.Length]; uint own = seed + (uint)(l.k * 2048 + (dir > 0f ? 1024 : 0));
            for (int q = 0; q <= flat; q++)
            {
                float u = Arc - q / (float)flat * Arc; int i0 = ring + Mathf.Min((int)u, Arc - 1); Vector3 face = m.arm[ring + Arc + 1 + flat - q], round = Vector3.Lerp(m.arm[i0], m.arm[i0 + 1], u - Mathf.Min((int)u, Arc - 1)); float over = Mathf.Min(1f, 0.35f * Mathf.Min(q, flat - q));
                for (int j = 0; j <= rows; j++) { float S = WoodMath.Hash01(own + (uint)(q * 16 + j), 817u), edge = Mathf.Min(1f, 0.6f * Mathf.Min(j, rows - j)), tall = over * edge * R * (0.16f * Wave(q * 0.31f + 5f, own) * Wave(j * 0.5f + 3f, own + 1u) + ((q + j & 1) == 0 ? 0.03f + 0.34f * S * S * S * S : 0.02f * S)); high[q * wide + j] = tall; at3[q * wide + j] = Vector3.Lerp(face, round, j / (float)rows) + a * tall; }
            }
            for (int q = 0; q <= flat; q++) for (int j = 0; j <= rows; j++)
            {
                int i = q * wide + j, l0 = Mathf.Max(q - 1, 0) * wide + j, l1 = Mathf.Min(q + 1, flat) * wide + j, o0 = q * wide + Mathf.Max(j - 1, 0), o1 = q * wide + Mathf.Min(j + 1, rows); Vector3 n = Vector3.Cross(at3[l1] - at3[l0], at3[o1] - at3[o0]); n = n.sqrMagnitude < 1e-16f ? a : n.normalized; if (Vector3.Dot(n, a) < 0f) n = -n;
                float u = Arc - q / (float)flat * Arc; Vector3 lean = Vector3.Lerp(m.normal[ring + Arc + 1 + flat - q], m.normal[ring + Mathf.Min((int)u, Arc - 1)], j / (float)rows), dirOut = (n + 0.7f * lean).normalized;      // leaning to the side it is seen from: one straight up is lit from below for an eye that is lower
                float stands = Mathf.Clamp((high[i] - 0.25f * (high[l0] + high[l1] + high[o0] + high[o1])) / (0.12f * R), -0.6f, 0.6f), tone = Mathf.Clamp(0.86f + 0.7f * stands, 0.5f, 1.2f) * ((q + j & 1) == 0 ? 1.05f : 0.72f) * (0.75f + 0.45f * WoodMath.Hash01(own + (uint)(q / 2 * 16 + j), 818u));
                m.Point(at3[i], dirOut, ride, at, Dark(Color.Lerp(heart, wood, j / (float)rows), tone)); if (q > 0 && j > 0) { int c = f + i; m.Quad(c - wide - 1, c - wide, c, c - 1); }
            }
        }
        // A round of torn wood across the whole trunk at a segment's start (its round as the link's there) or its end.
        public void Disc(WoodSkin m, in Link l, bool top, Vector3 mid, float up, float ride, float at)
        {
            ref ShrubSegment s = ref segs[l.seg]; Vector3 a = top ? (s.Axis + l.a1).normalized : (l.a0 + s.Axis).normalized, y = (n - a * Vector3.Dot(n, a)).normalized, x = Vector3.Cross(y, a); var o = new Round(s, l.a0, l.a1, top ? 1f : 0f); float w0 = o.Angle(x), turn = Mathf.Sign(Vector3.Dot(o.y, y)); int f = m.points; const int many = 4 * Arc;
            for (int ring = 0; ring < 3; ring++) for (int q = 0; q <= many; q++)
            {
                float w = Mathf.PI * q / (2 * Arc), S = WoodMath.Hash01(seed + (uint)(ring * 64 + q % many), 815u); m.Point(mid + (x * Mathf.Cos(w) + y * Mathf.Sin(w)) * (o.Out(w0 + turn * w) * 0.495f * ring) + a * (ring == 1 ? up * S * 0.12f * R : 0f), a * up, ride, at, Dark(Color.Lerp(heart, wood, 0.5f * ring), 0.6f + 0.5f * S));
                if (ring > 0 && q > 0) { int c = f + ring * (many + 1) + q; m.Quad(c - 1, c, c - many - 1, c - many - 2); }
            }
        }
        // The end of a limb that the split laid bare: a knot in the wood, not an open tube.
        public void Knot(WoodSkin m, int j, float t) { ref ShrubSegment g = ref segs[j]; Knob(m, new Round(g, g.Axis, g.Axis, t), Vector3.zero, g.Axis, j, t + 0.002f, wood, heart); }
        public int Foot(in Link l) => Mathf.Clamp(Mathf.RoundToInt(0.7f * l.rings), 1, l.rings - 1);     // the rings below this one are HalfFoot's
        public Vector3 On(in Link l, int j) => segs[l.seg].PointAt(j / (float)l.rings);
    }

    // One half, from a little above its foot. second: the half that came off. Each has rows of its own in the pose (WoodTree.HalfRow).
    public static void Half(WoodSkin m, WoodTree t, int low, Vector3 n, bool second, uint seed) => new Halving(t, low, n, second, seed).Make(m);

    // A round of wood that closes a branch from below, one ring and its middle.
    static void Knob(WoodSkin m, in Round o, Vector3 from, Vector3 axis, float ride, float at, Color wood, Color heart)
    {
        const int many = 14; int mid = m.Point(from - axis * (0.25f * o.r), -axis, ride, at, Dark(heart, 0.7f)); for (int q = 0; q <= many; q++) { float w = 2f * Mathf.PI * q / many; Vector3 d = o.Way(w); m.Point(from + d * (0.995f * o.Out(w)), (d - axis).normalized, ride, at, Dark(wood, (q & 1) == 0 ? 0.6f : 0.85f)); if (q > 0) m.Tri(mid, mid + q + 1, mid + q); }
    }

    // Both halves, made on another thread: everything that changes in the tree is read here, Make only does sums.
    public sealed class Halves
    {
        readonly Halving _first, _second; public readonly WoodSkin[] skins; public volatile bool done; public Exception wrong;
        public Halves(WoodTree t, WoodSkin[] into = null) { int low = t.twin[t.shape.count]; Vector3 n = Across(t); skins = into ?? new[] { new WoodSkin(), new WoodSkin() }; _first = new Halving(t, low, n, false, t.seed); _second = new Halving(t, low, n, true, t.seed); }
        public void Make() { try { skins[0].Clear(); _first.Make(skins[0]); skins[1].Clear(); _second.Make(skins[1]); } catch (Exception e) { wrong = e; } done = true; }
    }
    sealed class Halving
    {
        readonly Slab s; readonly bool second; readonly int[] rides; readonly int above = -1; readonly System.Collections.Generic.List<(int seg, float at)> _knots = new System.Collections.Generic.List<(int, float)>();
        public Halving(WoodTree t, int low, Vector3 n, bool second, uint seed) { this.second = second; s = new Slab(t, low, n, second, seed); rides = new int[s.links.Count]; for (int i = 0; i < rides.Length; i++) { var l = s.links[i]; rides[i] = t.HalfRow(l.k, second); int next = l.last ? t.Next(l.rod < t.shape.count ? l.rod : t.twin[l.rod]) : -1; if (next >= 0) above = t.shape.segmentOf[next]; } if (!second) for (int j = 0; j < t.shape.segments.Length; j++) if (t.Rooted(j) is var at && at > 0f && t.shape.segments[j].axisRadius0.w > 0.01f) _knots.Add((j, at)); }
        public void Make(WoodSkin m) { foreach (var k in _knots) s.Knot(m, k.seg, k.at); for (int i = 0; i < s.links.Count; i++)
        {
            var l = s.links[i]; int ride = rides[i], last = -1; for (int j = i == 0 ? s.Foot(l) : 0; j <= l.rings; j++) { int ring = s.Ring(m, l, j, ride, j / (float)l.rings, Vector3.zero); if (last >= 0) s.Join(m, last, ring); last = ring; }
            if (l.last && second) s.Close(m, l, last, 1f, ride, 1f); else if (l.last && above >= 0) s.Disc(m, l, true, Vector3.zero, -1f, above, 0f);      // the trunk goes on whole above: closed from below
        } }
    }

    // Where the halves broke across, they are closed: only there, for the splinters would come through the split face where the wood runs on.
    public static void HalfEnds(WoodSkin m, WoodTree t, int low, Vector3 n, uint seed)
    {
        for (int h = 0; h < 2; h++)
        {
            var s = new Slab(t, low, n, h == 1, seed); for (int i = 1; i < s.links.Count; i++)
            {
                if (!Across(t, s.links[i].rod)) continue; for (int end = 0; end < 2; end++) { var l = s.links[i - end]; if (t.rods[l.rod].mass <= 0f) continue; int j = end == 0 ? 0 : l.rings, ride = t.HalfRow(l.k, h == 1); s.Close(m, l, s.Ring(m, l, j, ride, end, Vector3.zero), end == 0 ? -1f : 1f, ride, end); }
            }
        }
    }
    static bool Across(WoodTree t, int rod) { if (t.rods[rod].free != 0 || t.rods[rod].mass <= 0f) return true; foreach (var b in t.breaks) if (b.rod == rod && b.side == Vector2.zero && b.left < WoodBreak.Fibres / 2) return true; return false; }     // one that is only cracked still lies together
    // Changes when HalfEnds would.
    public static int HalfBreaks(WoodTree t) { int k = 0; for (int i = t.shape.count; i < t.count; i++) k += (Across(t, i) ? 1 : 0) + (Across(t, t.twin[i]) ? 1 : 0) + (t.rods[i].mass <= 0f ? 64 : 0) + (t.rods[t.twin[i]].mass <= 0f ? 64 : 0); return k; }

    // The foot of a half, a torn end as others are (ride.x: the share of the half's motion). As long as it holds on, its bark and its face run on into the trunk below, however it leans; come off, it is closed.
    static void HalfFoot(WoodSkin m, WoodTree t, WoodBreak b)
    {
        int low = t.twin[t.shape.count]; bool second = b.rod >= t.shape.count, off = b.done || b.left == 0; var s = new Slab(t, low, Across(t), second, t.seed); if (s.links.Count == 0) return; var l = s.links[0];
        if (!second && !b.stubGone) s.Disc(m, l, false, s.On(l, 0), 1f, 0f, 0f); if (b.overGone) return; int top = s.Foot(l), last = off ? -1 : s.Ring(m, l, 0, 0f, 0f, s.On(l, 0) - t.shape.segments[l.seg].Axis * 0.05f, 0.985f);     // a little way down inside the trunk: its rings have other corners, and between them one would see through
        for (int j = 0; j <= top; j++) { float u = off ? 1f : j / (float)top; int ring = s.Ring(m, l, j, u, 0f, s.On(l, j)); if (j == 0 && off) s.Close(m, l, ring, -1f, 1f, 0f); if (last >= 0) s.Join(m, last, ring); last = ring; }
        s.Join(m, last, s.Ring(m, l, top + 1, 1f, 0f, s.On(l, top + 1) + Across(t) * (second ? 0.003f : -0.003f), 0.99f));     // and on a little inside the half's own mesh: between the two one saw a hair of daylight all round
    }
}

// The code of a split runs once while the scene loads, on a small tree of its own: compiling it at the first stroke of lightning cost more than the stroke.
public static class WoodWarm
{
    static bool s_done; static volatile bool s_stop;
    // The rest, what only a scene can run (the stage, a ShrubSystem's trees, the fire): compiled one method after the other on a thread, while nobody waits.
    static void Compile(Type[] more)
    {
        var all = new System.Collections.Generic.Queue<Type>(new[] { typeof(WoodShrubs), typeof(WoodParts), typeof(WoodMeshes), typeof(WoodSkin), typeof(WoodTree), typeof(WoodBreak), typeof(WoodWorld), typeof(WoodChips), typeof(TreeStrikes), typeof(TreeFire), typeof(TreeFlames) }); foreach (var t in more) all.Enqueue(t);
        const System.Reflection.BindingFlags every = System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.DeclaredOnly;
        while (all.Count > 0) { var t = all.Dequeue(); if (t.ContainsGenericParameters) continue; foreach (var inner in t.GetNestedTypes(every)) all.Enqueue(inner); foreach (var m in t.GetMethods(every)) { if (s_stop) return; if (m.IsAbstract || m.ContainsGenericParameters) continue; try { m.MethodHandle.GetFunctionPointer(); } catch (Exception) { } } }     // asking where a method is compiles it
    }
    public static void Stop() => s_stop = true;
    public static void Run(WoodSettings settings, params Type[] more)
    {
        if (s_done) return; s_done = true;
#if !ENABLE_IL2CPP
        s_stop = false; new System.Threading.Thread(() => Compile(more)) { IsBackground = true, Priority = System.Threading.ThreadPriority.BelowNormal, Name = "WoodWarm" }.Start();
#endif
        var g = new ShrubSegment[12]; for (int i = 0; i < g.Length; i++)
        {
            bool limb = i >= 8; Vector3 p = Vector3.up * (limb ? 4f : i), a = limb ? new Vector3((i & 1) * 2 - 1, 0.6f, 0.1f * i).normalized : Vector3.up, e = WoodMath.Side(a); float r0 = limb ? 0.05f : 0.2f - 0.018f * i, r1 = limb ? 0.02f : r0 - 0.018f;
            g[i] = new ShrubSegment { pivotLength = new Vector4(p.x, p.y, p.z, 1f), axisRadius0 = new Vector4(a.x, a.y, a.z, r0), sideRadius1 = new Vector4(e.x, e.y, e.z, r1), parent = limb ? 3 : i - 1, level = limb ? 1 : 0, axisStart = limb ? i : 0, wind = new Vector4(0f, i, 0f, limb || i > 0 ? 1f : 0f) };
        }
        var sh = new WoodShape(g, null, null, WoodKind.Oak, settings); var w = new WoodWorld(settings); int id = w.Add(sh, Vector3.zero, Quaternion.identity, 1f, 1u); var t = w.Wake(id); w.Step(1 / 60f); if (t == null || !w.Split(id, Vector3.up * 5f)) return;
        var c = new WoodChips(); c.Lightning(t); var skin = new WoodSkin(); var poses = new ShrubSegFrame[WoodTree.Rows(sh)]; var clusters = new ShrubVolState[sh.volumes.Length];
        for (int k = 0; k < 3; k++) { w.Step(1 / 60f); c.Step(1 / 60f, (x, z) => 0f, p => default); t.FillPose(poses, clusters, 1 / 60f, k == 0); t.Taper(poses); t.Whiten(poses); }
        foreach (var b in t.breaks) { skin.Clear(); WoodMeshes.Open(skin, t, b); skin.Rides(); } new WoodMeshes.Halves(t).Make(); skin.Clear(); WoodMeshes.HalfEnds(skin, t, t.twin[sh.count], WoodMeshes.Across(t), t.seed);
    }
}

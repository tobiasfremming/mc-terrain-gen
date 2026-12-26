using System;
using System.Collections.Generic;
using UnityEngine;

// Stones whose outer side looks away from you are not drawn (WorldPick.compute, WorldMasonry.Level): the wall hides them. In a hut it does not quite: from the room you look between the stones of the wall's inner half, and there the outer half was missing and the sky came through.
// Here the few that show between the others are looked up once for a hut and marked, and those are always drawn. A small picture all round from some places in the room, and from before the door and the window of what is on the far side. Any thread
public static class StoneSight
{
    public const uint Through = 1u << 20;       // in StoneSet.Stone.what
    public const float Far = 9f;                // m: from further off the wall hides them well enough. Also in WorldPick.compute
    const float kTurned = 0.3f;                 // less than WorldMasonry.kBehind: a stone just in sight from here is left out from a step away
    const int N = 160; const float kNear = 0.02f, kCrack = 0.0005f;      // m2: a stone that shows no more than this from any of the places is behind a crack only

    // l: the stones of one hut. to: from the hut to where they are
    public static void Mark(List<StoneSet.Stone> l, StoneSet set, StoneHut hut, Func<Vector3, Vector3> to)
    {
        var look = set.At(1); int each = look.each; var p = new Vector3[l.Count * each]; var n = new int[l.Count]; for (int i = 0; i < l.Count; i++)
        {
            var s = l[i]; int shape = (int)(s.what & 1023u); float size = StoneSet.Sizes[s.what >> 18 & 3u]; var q = new Vector4(S(s.turnA), S(s.turnA >> 16), S(s.turnB), S(s.turnB >> 16)).normalized; var u = new Vector3(q.x, q.y, q.z);
            for (int k = 0; k < each; k += 3) { uint a = look.tris[shape * each + k], b = look.tris[shape * each + k + 1], c = look.tris[shape * each + k + 2]; if (a == b && b == c) break; for (int m = 0; m < 3; m++) { var v = size * look.corners[m == 0 ? a : m == 1 ? b : c].p; p[i * each + k + m] = s.at + v + 2f * Vector3.Cross(u, Vector3.Cross(u, v) + q.w * v); } n[i] = k + 3; }
        }
        var see = new Sight(); var shows = new float[l.Count]; void From(Vector3 eye, bool beyond)
        {
            var e = to(eye); var mid = to(new Vector3(0f, eye.y, 0f)); see.Clear(); for (int i = 0; i < l.Count; i++) for (int side = 0; side < 6; side++)
            {
                var c = Sight.Turn(l[i].at - e, side); float r = 1.45f * set.reach * StoneSet.Sizes[l[i].what >> 18 & 3u]; if (c.z < -r || Mathf.Abs(c.x) - c.z > r || Mathf.Abs(c.y) - c.z > r) continue; for (int k = 0; k < n[i]; k += 3) see.Add(p[i * each + k] - e, p[i * each + k + 1] - e, p[i * each + k + 2] - e, i, side);
            }
            Array.Clear(shows, 0, shows.Length); see.Shows(shows); for (int i = 0; i < shows.Length; i++) { if (shows[i] < kCrack || (l[i].what & Through) != 0u) continue; var s = l[i]; if (beyond && Vector3.Dot(s.at - mid, mid - e) < 0f) continue; var d = s.at - e; if (d.x * B(s.lean) + d.y * B(s.lean >> 8) + d.z * B(s.lean >> 16) > -kTurned * d.magnitude) continue; s.what |= Through; l[i] = s; }
        }
        From(new Vector3(0f, 1.6f, 0f), false); for (int k = 0; k < 4; k++) { float a = 1.5708f * k + 0.5f; From(new Vector3(0.55f * hut.room * Mathf.Sin(a), (k & 1) == 0 ? 1.1f : 1.8f, 0.55f * hut.room * Mathf.Cos(a)), false); }
        float outer = hut.room + hut.wall; From(new Vector3(0f, 1.6f, outer + 1f), true); From(new Vector3(0f, 1.6f, outer + 4f), true); if (hut.window > 0f) { float a = hut.windowAt * Mathf.Deg2Rad; From(new Vector3((outer + 0.6f) * Mathf.Sin(a), 1.6f, (outer + 0.6f) * Mathf.Cos(a)), true); }
    }
    static float B(uint v) => (sbyte)(byte)v / 127f;
    static float S(uint v) => Mathf.Max((short)(ushort)v / 32767f, -1f);

    // Which triangle is nearest, all round a point: the six sides of a cube, N x N each
    sealed class Sight
    {
        public readonly int[] who = new int[6 * N * N]; readonly float[] _near = new float[6 * N * N];      // 1 / depth
        public void Clear() { Array.Fill(who, -1); Array.Clear(_near, 0, _near.Length); }
        public void Add(Vector3 a, Vector3 b, Vector3 c, int i, int side) { if (Vector3.Dot(Vector3.Cross(b - a, c - a), a) >= 0f) return; Vector3 p = Turn(a, side), q = Turn(b, side), r = Turn(c, side); if (p.z > kNear && q.z > kNear && r.z > kNear) Fill(p, q, r, i, side * N * N); }
        // Square metres of each that show, as a sheet across the way you look
        public void Shows(float[] to) { for (int k = 0; k < who.Length; k++) { if (who[k] < 0) continue; float x = (k % N + 0.5f) * 2f / N - 1f, y = (k / N % N + 0.5f) * 2f / N - 1f; to[who[k]] += 4f / (N * N * _near[k] * _near[k] * Mathf.Sqrt(1f + x * x + y * y)); } }
        public static Vector3 Turn(Vector3 v, int side) => side switch { 0 => v, 1 => new Vector3(v.x, v.y, -v.z), 2 => new Vector3(v.z, v.y, v.x), 3 => new Vector3(v.z, v.y, -v.x), 4 => new Vector3(v.x, v.z, v.y), _ => new Vector3(v.x, v.z, -v.y) };
        void Fill(Vector3 a, Vector3 b, Vector3 c, int i, int at)
        {
            float wa = 1f / a.z, wb = 1f / b.z, wc = 1f / c.z; const float h = 0.5f * N; float ax = (a.x * wa + 1f) * h, ay = (a.y * wa + 1f) * h, bx = (b.x * wb + 1f) * h, by = (b.y * wb + 1f) * h, cx = (c.x * wc + 1f) * h, cy = (c.y * wc + 1f) * h;
            int x0 = Mathf.Max(0, Mathf.CeilToInt(Mathf.Min(ax, Mathf.Min(bx, cx)) - 0.5f)), x1 = Mathf.Min(N - 1, Mathf.FloorToInt(Mathf.Max(ax, Mathf.Max(bx, cx)) - 0.5f)), y0 = Mathf.Max(0, Mathf.CeilToInt(Mathf.Min(ay, Mathf.Min(by, cy)) - 0.5f)), y1 = Mathf.Min(N - 1, Mathf.FloorToInt(Mathf.Max(ay, Mathf.Max(by, cy)) - 0.5f)); if (x0 > x1 || y0 > y1) return;
            float all = (bx - ax) * (cy - ay) - (by - ay) * (cx - ax); if (Mathf.Abs(all) < 1e-9f) return; all = 1f / all;
            float ux = (by - cy) * all, uy = (cx - bx) * all, u0 = (bx * cy - by * cx) * all, vx = (cy - ay) * all, vy = (ax - cx) * all, v0 = (cx * ay - cy * ax) * all, zx = ux * (wa - wc) + vx * (wb - wc);
            for (int y = y0; y <= y1; y++)
            {
                float u = u0 + ux * (x0 + 0.5f) + uy * (y + 0.5f), v = v0 + vx * (x0 + 0.5f) + vy * (y + 0.5f), z = wc + u * (wa - wc) + v * (wb - wc); int k = at + y * N + x0;
                for (int x = x0; x <= x1; x++, k++, u += ux, v += vx, z += zx) if (u >= 0f && v >= 0f && u + v <= 1f && z > _near[k]) { _near[k] = z; who[k] = i; }
            }
        }
    }
}

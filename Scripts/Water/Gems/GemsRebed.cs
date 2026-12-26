using System;
using UnityEngine;

// The bed under a square of water where the rock has been dug: what is known of it before (on the main thread), and Read, which looks at the rock again (on any thread).
// Each column is read at the storey of the water nearest to it, or where the digging was if there is none near. Where a canal runs over a cave, or a cave is dug under a stream, both beds are found: floor is the lower one, upper the other (GemsStorey).
public sealed class GemsRebed
{
    const float kOver = 0.4f, kStep = 0.2f, kBelow = 6f;   // m: from where over the water; how a column is walked; how far under the hole a floor is looked for
    public int era;   // which of GemsWater's squares it belongs to
    public readonly int n, x0, z0, w, h; public readonly float[] floor, upper, roof; readonly float[] _water, _runs; readonly bool[] _wet; readonly Vector2 _first; readonly float _cell, _low, _high, _middle;

    public bool Both { get; private set; }   // upper: the bed over that one, NaN = none; roof: where the rock over floor begins, infinite = open sky

    // more: cells round the square in which water counts as near. first: the middle of cell 0, 0.
    public GemsRebed(float[] ground, float[] depth, int n, int x0, int z0, int w, int h, int more, Vector2 first, float cell, Bounds dug, GemsStorey over = null)
    {
        this.n = n; this.x0 = x0; this.z0 = z0; this.w = w; this.h = h; _first = first; _cell = cell; _low = dug.min.y; _high = dug.max.y; _middle = dug.center.y; floor = new float[w * h]; upper = new float[w * h]; roof = new float[w * h]; Array.Fill(upper, float.NaN); Array.Fill(roof, float.PositiveInfinity); _water = new float[w * h];
        int a = w + 2 * more, b = h + 2 * more, last = 0; var level = new float[a * b]; var way = new int[a * b]; var open = new int[a * b];
        for (int k = 0; k < level.Length; k++) { int q = (z0 - more + k / a) * n + x0 - more + k % a; level[k] = float.NaN; if (depth[q] > 0.03f) { level[k] = ground[q] + depth[q]; open[last++] = k; } }
        for (int at = 0; at < last; at++)   // outward from the water
        {
            int k = open[at], x = k % a, z = k / a; if (way[k] >= more) continue;
            void To(int o) { if (!float.IsNaN(level[o])) return; level[o] = level[k]; way[o] = way[k] + 1; open[last++] = o; }
            if (x > 0) To(k - 1); if (x < a - 1) To(k + 1); if (z > 0) To(k - a); if (z < b - 1) To(k + a);
        }
        _wet = new bool[w * h];
        for (int k = 0; k < floor.Length; k++) { _wet[k] = depth[(z0 + k / w) * n + x0 + k % w] > 0.03f; floor[k] = ground[(z0 + k / w) * n + x0 + k % w]; _water[k] = level[(k / w + more) * a + k % w + more]; }
        _runs = Reach(ground, depth, over);
    }

    // How high the water at the height of the hole stands that could run into it over the ground, NaN = there is none: a canal is dug ahead of its water, and may lead over the roof of a cave.
    float[] Reach(float[] ground, float[] depth, GemsStorey over)
    {
        float Ground(int q) { int c = over == null ? -1 : over.Cell(q); return c < 0 ? ground[q] : over.flow.ground[c]; }
        float Depth(int q) { int c = over == null ? -1 : over.Cell(q); return c < 0 ? depth[q] : over.flow.depth[c]; }
        const int far = 40; int xa = Mathf.Max(x0 - far, 0), za = Mathf.Max(z0 - far, 0), a = Mathf.Min(x0 + w + far, n) - xa, b = Mathf.Min(z0 + h + far, n) - za, last = 0; var level = new float[a * b]; var open = new int[a * b]; var into = new float[w * h];
        for (int k = 0; k < level.Length; k++) { int q = (za + k / a) * n + xa + k % a; float deep = Depth(q), top = Ground(q) + deep; level[k] = float.NaN; if (deep > 0.03f && top > _low && top < _high + 1f) { level[k] = top; open[last++] = k; } }
        for (int at = 0; at < last; at++)
        {
            int k = open[at], x = k % a, z = k / a; float l = level[k];
            void To(int ox, int oz)
            {
                int o = oz * a + ox, i = xa + ox - x0, j = za + oz - z0; if (ox < 0 || oz < 0 || ox >= a || oz >= b || !float.IsNaN(level[o])) return;
                float g = Ground((za + oz) * n + xa + ox); if ((i < 0 || j < 0 || i >= w || j >= h) && (g > l + 0.05f || g < _low - 1.5f)) return;   // over land it does not run; what lies far below is another storey
                level[o] = l; open[last++] = o;
            }
            To(x - 1, z); To(x + 1, z); To(x, z - 1); To(x, z + 1);
        }
        for (int k = 0; k < into.Length; k++) into[k] = level[(z0 - za + k / w) * a + x0 - xa + k % w]; return into;
    }

    // density: above 0 in rock.
    public void Read(Func<Vector3, float> density)
    {
        const int bank = 2; var top = new float[floor.Length]; var canal = new bool[floor.Length]; bool any = false;
        for (int k = 0; k < floor.Length; k++)
        {
            float x = _first.x + (x0 + k % w) * _cell, z = _first.y + (z0 + k / w) * _cell; floor[k] = Floor(density, x, z, float.IsNaN(_water[k]) ? _middle : _water[k] + kOver, floor[k]);
            // (wet or not: a canal may be dug first and its water let in afterwards)
            if (density(new Vector3(x, _high, z)) > 0f) top[k] = _high; else if (Open(density, x, z, out float y)) { top[k] = y; if (y > floor[k] + 1f) canal[k] = any = true; } else top[k] = float.NaN;
        }
        // the canal and its banks
        for (int k = 0; k < floor.Length; k++)
        {
            if (!any) break; if (!(top[k] > floor[k] + 1f)) continue; int i = k % w, j = k / w; bool near = false;
            for (int v = Mathf.Max(j - bank, 0); v <= Mathf.Min(j + bank, h - 1) && !near; v++) for (int u = Mathf.Max(i - bank, 0); u <= Mathf.Min(i + bank, w - 1); u++) if (canal[v * w + u]) { near = true; break; }
            if (near) { upper[k] = top[k]; Both = true; }
        }
        for (int k = 0; k < floor.Length; k++)
        {
            float x = _first.x + (x0 + k % w) * _cell, z = _first.y + (z0 + k / w) * _cell;
            if (float.IsNaN(upper[k]) && _wet[k] && Under(density, x, z, floor[k], out float y)) { upper[k] = floor[k]; floor[k] = y; Both = true; }
            for (float up = floor[k] + 0.3f, end = Mathf.Max(_high, floor[k]) + kBelow; up < end; up += kStep) if (density(new Vector3(x, up, z)) > 0f) { roof[k] = up - 0.5f * kStep; break; }
        }
    }
    // A hollow that has been dug under the bed of a stream: its floor.
    bool Under(Func<Vector3, float> density, float x, float z, float bed, out float y)
    {
        y = bed - 0.3f; float air = 0f; if (bed < _low) return false; while (density(new Vector3(x, y, z)) > 0f) { y -= kStep; if (y < _low - kStep) return false; }
        while (density(new Vector3(x, y, z)) <= 0f) { y -= kStep; air += kStep; if (y < _low - kBelow) break; }
        y += 0.5f * kStep; return air >= 0.5f && bed - y > 1f;
    }
    // Only one bed is wanted: the upper one where water can come to it.
    public void Flat() { for (int k = 0; k < floor.Length; k++) if (!float.IsNaN(upper[k])) { if (_wet[k] || upper[k] < _runs[k] + 0.05f) Flat(k); else upper[k] = float.NaN; } Both = false; }
    public void Flat(int k) { floor[k] = upper[k]; upper[k] = float.NaN; roof[k] = float.PositiveInfinity; }
    // The floor of the hole, seen from above. False: it has none (it goes through into a cave: then the water falls).
    bool Open(Func<Vector3, float> density, float x, float z, out float y)
    {
        y = _high; while (density(new Vector3(x, y - kStep, z)) <= 0f) { y -= kStep; if (y < _low - kStep) return false; }
        float inRock = y - kStep; for (int k = 0; k < 5; k++) { float mid = 0.5f * (inRock + y); if (density(new Vector3(x, mid, z)) > 0f) inRock = mid; else y = mid; } y = 0.5f * (inRock + y); return true;
    }
    float Floor(Func<Vector3, float> density, float x, float z, float from, float now)
    {
        bool Rock(float y) => density(new Vector3(x, y, z)) > 0f;
        float at = now < from && !Rock(now + 0.1f) ? now + 0.1f : from;   // (most of a deep bed is as it was)
        // The land here is higher than that water: a tunnel under it is the bed. Is there none, the land itself was dug or built up, as at the edge of a cliff with a pool below
        if (now >= from) { while (Rock(at) && at >= _low - kStep) at -= kStep; if (Rock(at)) at = now + 0.1f; }
        if (Rock(at))
        {
            for (at += kStep; at < _high + 2f * kStep; at += kStep) if (!Rock(at)) return at - 0.5f * kStep; return Mathf.Max(_high, now);   // built up
        }
          // a hole that lies under the water's level has rock over it: the water in it stands inside the rock, unseen
        float end = Mathf.Min(_low, at) - kBelow; while (!Rock(at - kStep)) { at -= kStep; if (at < end) return at; }
        float inRock = at - kStep, inAir = at; for (int k = 0; k < 5; k++) { float mid = 0.5f * (inRock + inAir); if (Rock(mid)) inRock = mid; else inAir = mid; } return 0.5f * (inRock + inAir);
    }
}

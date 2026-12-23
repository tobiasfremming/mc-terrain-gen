using System;
using System.Collections.Generic;
using UnityEngine;

// The bed and the water of the streams in a square of a cave, read out of the rock along their courses. Plain maths, no Unity objects: it may run on any thread.
// The map has one storey. Where one stream runs over another, the one nearer the middle's height is kept.
public sealed class GemsCourse
{
    public struct Run { public Vector3[] at; public float[] surface, width; }      // downhill; surface: height of the water at each point
    public struct Pool { public Vector3 at; public float radius; }                 // at.y: height of its water
    const float kOver = 0.4f, kWalk = 0.25f, kDeep = 3f, kUp = 3f, kAlong = 0.25f, kBeside = 2.5f, kBed = 1.6f;   // m: as in GemsBasin; how close the points along a course lie; how far beside the water the ground is read; deeper than kBed under a stream is no bed: there it runs out into the air, and falls

    public readonly int n; public readonly float step; public readonly Vector2 corner; public readonly float[] ground, level;   // level: NaN = no water near
    readonly Vector2[] _flow; readonly float[] _steep; readonly bool[] _pond; public int Wet { get; private set; }
    public struct Spring { public Vector2 at; public float radius, gives; } public readonly List<Spring> springs = new List<Spring>();   // where a course begins, or comes into the square (m3/s)
    public readonly List<Spring> drains = new List<Spring>();   // and where it ends or goes out: there the water leaves, or it would dam up

    struct Point { public Vector2 at, way; public float level, half, slope; }

    public GemsCourse(Func<Vector3, float> density, Vector3 middle, float size, IEnumerable<Run> runs, IEnumerable<Pool> pools, Action<int, Action<int>> Rows, float step = 0.3f)
    {
        this.step = step; n = Mathf.CeilToInt(size / step) + 1; corner = new Vector2(middle.x, middle.z) - Vector2.one * (0.5f * (n - 1) * step);
        ground = new float[n * n]; level = new float[n * n]; _flow = new Vector2[n * n]; _steep = new float[n * n]; _pond = new bool[n * n]; var far = new float[n * n]; Array.Fill(level, float.NaN); Array.Fill(far, float.MaxValue);
        var laid = new List<List<Point>>(); foreach (var r in runs) { var points = Resample(r); laid.Add(points); Lay(points, middle.y, far); }
        foreach (var p in pools) Fill(p, middle.y, far);
        float dry = float.MinValue; for (int q = 0; q < level.Length; q++) if (!float.IsNaN(level[q])) dry = Mathf.Max(dry, level[q] + kUp);
        Rows(n, j => { for (int i = 0; i < n; i++) { int q = j * n + i; ground[q] = float.IsNaN(level[q]) ? dry : Bed(density, corner.x + i * step, corner.y + j * step, level[q]); } });
        for (int q = 0; q < level.Length; q++) { if (far[q] > 0.6f || !_pond[q] && level[q] - ground[q] > kBed) level[q] = float.NaN; else if (level[q] > ground[q]) Wet++; }
        foreach (var points in laid) Ends(points);
    }

    static List<Point> Resample(in Run r)
    {
        var made = new List<Point>(); if (r.at == null || r.at.Length < 2) return made; float left = 0f, low = float.MaxValue;
        for (int k = 0; k + 1 < r.at.Length; k++)
        {
            Vector2 a = new Vector2(r.at[k].x, r.at[k].z), b = new Vector2(r.at[k + 1].x, r.at[k + 1].z); float len = Mathf.Max((b - a).magnitude, 1e-3f), t = left;
            for (; t < len; t += kAlong)
            {
                float u = t / len; low = Mathf.Min(low, Mathf.Lerp(r.surface[k], r.surface[k + 1], u));   // it never climbs
                made.Add(new Point { at = Vector2.Lerp(a, b, u), way = (b - a) / len, level = low, half = 0.5f * Mathf.Lerp(r.width[k], r.width[k + 1], u) });
            }
            left = t - len;
        }
        for (int k = 0; k < made.Count; k++)   // how steep, over a metre each way; the way it runs without corners
        {
            int a = Mathf.Max(k - 4, 0), b = Mathf.Min(k + 4, made.Count - 1); var p = made[k]; Vector2 d = made[b].at - made[a].at;
            p.slope = b > a ? (made[a].level - made[b].level) / ((b - a) * kAlong) : 0f; if (d.sqrMagnitude > 1e-4f) p.way = d.normalized; made[k] = p;
        }
        return made;
    }

    void Lay(List<Point> points, float height, float[] far)
    {
        foreach (var p in points)
        {
            float x = (p.at.x - corner.x) / step, z = (p.at.y - corner.y) / step, reach = p.half + kBeside; int s = Mathf.CeilToInt(reach / step), x0 = Mathf.RoundToInt(x), z0 = Mathf.RoundToInt(z);
            if (x0 < 0 || z0 < 0 || x0 >= n || z0 >= n) continue;
            float speed = Mathf.Clamp(0.45f + 3.4f * Mathf.Sqrt(Mathf.Max(p.slope, 0f)), 0.45f, 2.8f);
            for (int j = Mathf.Max(z0 - s, 0); j <= Mathf.Min(z0 + s, n - 1); j++)
                for (int i = Mathf.Max(x0 - s, 0); i <= Mathf.Min(x0 + s, n - 1); i++)
                {
                    float d = Mathf.Sqrt((i - x) * (i - x) + (j - z) * (j - z)) * step; if (d > reach) continue; int q = j * n + i; float out_ = d - p.half;
                    if (!Nearer(q, out_, p.level, height, far)) continue;
                    float c = Mathf.Min(d / p.half, 1f); far[q] = out_; level[q] = p.level; _pond[q] = false; _flow[q] = p.way * (speed * (1f - 0.55f * c * c)); _steep[q] = Mathf.Clamp01(p.slope * 3.2f - 0.25f);
                }
        }
    }

    // A course is seen while it is a little way inside the square and no other storey lies in its place. Each stretch that is seen gets a spring at its upper end, that
    // gives as much as fills its bed at its slope (Manning), and a drain at its lower end.
    void Ends(List<Point> points)
    {
        bool Seen(int k)
        {
            var p = points[k]; int i = Mathf.RoundToInt((p.at.x - corner.x) / step), j = Mathf.RoundToInt((p.at.y - corner.y) / step); return i > 3 && j > 3 && i < n - 4 && j < n - 4 && Mathf.Abs(level[j * n + i] - p.level) < 0.6f;
        }
        int from = -1; const int gap = 16;   // points (4 m): a fall, where the map cannot say which level is meant, does not end a stream; one that crosses over it is wider
        for (int k = 0; k <= points.Count; k++)
        {
            bool seen = k < points.Count && Seen(k); if (!seen && from >= 0) for (int o = k + 1; o < Mathf.Min(k + gap, points.Count) && !seen; o++) seen = Seen(o);
            if (seen && from < 0) from = k; if (seen || from < 0) continue;
            if (k - from > 12)
            {
                var deep = new List<float>(); var slope = new List<float>(); for (int o = from; o < k; o++) { deep.Add(points[o].level - Height(points[o].at)); slope.Add(points[o].slope); }
                deep.Sort(); slope.Sort(); float d = Mathf.Clamp(deep[deep.Count / 2], 0.05f, 0.6f), s = Mathf.Clamp(slope[slope.Count / 2], 0.002f, 0.2f); Point a = points[from], b = points[k - 1];
                springs.Add(new Spring { at = a.at, radius = Mathf.Max(a.half, 2f * step), gives = Mathf.Clamp(2f * a.half * 0.7f * Mathf.Pow(d, 5f / 3f) * Mathf.Sqrt(s) / Rough, 0.02f, 2f) });
                drains.Add(new Spring { at = b.at, radius = Mathf.Max(b.half + step, 2.5f * step) });
            }
            from = -1;
        }
    }
    public const float Rough = 0.05f;   // Manning's n of a bed of rock and stones
    public bool Near(Vector2 p) { int i = Mathf.RoundToInt((p.x - corner.x) / step), j = Mathf.RoundToInt((p.y - corner.y) / step); return i >= 0 && j >= 0 && i < n && j < n && !float.IsNaN(level[j * n + i]); }

    void Fill(in Pool p, float height, float[] far)
    {
        float x = (p.at.x - corner.x) / step, z = (p.at.z - corner.y) / step, reach = p.radius + kBeside; int s = Mathf.CeilToInt(reach / step), x0 = Mathf.RoundToInt(x), z0 = Mathf.RoundToInt(z);
        for (int j = Mathf.Max(z0 - s, 0); j <= Mathf.Min(z0 + s, n - 1); j++)
            for (int i = Mathf.Max(x0 - s, 0); i <= Mathf.Min(x0 + s, n - 1); i++)
            {
                var o = new Vector2(i - x, j - z) * step; float d = o.magnitude; int q = j * n + i; if (d > reach || !Nearer(q, d - p.radius - 0.5f, p.at.y, height, far)) continue;   // (a pool goes before the stream that runs through it)
                far[q] = d - p.radius; level[q] = p.at.y; _pond[q] = true; _steep[q] = 0f; _flow[q] = o / Mathf.Max(d, 0.3f) * (0.5f / (1f + 0.5f * d));
            }
    }

    // Of two waters that want a place the nearer one gets it; of two storeys the one at the height of the middle.
    bool Nearer(int q, float out_, float at, float height, float[] far)
    {
        if (float.IsNaN(level[q])) return true; if (Mathf.Abs(at - level[q]) > 6f) return Mathf.Abs(at - height) < Mathf.Abs(level[q] - height); return out_ < far[q];
    }

    static float Bed(Func<Vector3, float> density, float x, float z, float level)
    {
        float y = level + kOver; bool rock = density(new Vector3(x, y, z)) > 0f; float way = rock ? kWalk : -kWalk, end = rock ? level + kUp : level - kDeep;
        for (float at = y; rock ? at < end : at > end; at += way)
        {
            if (density(new Vector3(x, at + way, z)) > 0f == rock) continue; float inRock = rock ? at : at + way, inAir = rock ? at + way : at;
            for (int k = 0; k < 5; k++) { float mid = 0.5f * (inRock + inAir); if (density(new Vector3(x, mid, z)) > 0f) inRock = mid; else inAir = mid; }
            return 0.5f * (inRock + inAir);
        }
        return end;
    }

    public float Height(Vector2 p)
    {
        float x = Mathf.Clamp((p.x - corner.x) / step, 0f, n - 1.001f), z = Mathf.Clamp((p.y - corner.y) / step, 0f, n - 1.001f); int i = (int)x, j = (int)z, q = j * n + i; x -= i; z -= j;
        return Mathf.Lerp(Mathf.Lerp(ground[q], ground[q + 1], x), Mathf.Lerp(ground[q + n], ground[q + n + 1], x), z);
    }

    // Between the points of the map only those with water have a say, and none across an edge that it falls over.
    public GemsStill Still(Vector2 p)
    {
        float x = (p.x - corner.x) / step, z = (p.y - corner.y) / step; int i = Mathf.FloorToInt(x), j = Mathf.FloorToInt(z), best = -1; float most = 0f, sum = 0f, h = 0f, s = 0f; Vector2 f = Vector2.zero; x -= i; z -= j;
        for (int pass = 0; pass < 2; pass++)
            for (int k = 0; k < 4; k++)
            {
                int a = i + (k & 1), b = j + (k >> 1); if (a < 0 || b < 0 || a >= n || b >= n) continue; int q = b * n + a; if (float.IsNaN(level[q])) continue; float w = ((k & 1) == 0 ? 1f - x : x) * (k < 2 ? 1f - z : z);
                if (pass == 0) { if (w > most) { most = w; best = q; } continue; }
                if (best < 0 || Mathf.Abs(level[q] - level[best]) > 0.5f) continue; sum += w; h += w * level[q]; s += w * _steep[q]; f += w * _flow[q];
            }
        return best < 0 || sum <= 0f ? new GemsStill { level = -10000f, upper = -10000f } : new GemsStill { level = h / sum, upper = -10000f, steep = s / sum, flow = f / sum, pond = _pond[best] };
    }
}

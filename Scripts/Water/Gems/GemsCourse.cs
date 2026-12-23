using System;
using System.Collections.Generic;
using UnityEngine;

// The bed and the water of the streams in a square of a cave, read out of the rock along their courses. Plain maths, no Unity objects: it may run on any thread.
// The map has one storey. Where one stream runs over another, the one nearer the middle's height is kept.
public sealed class GemsCourse
{
    public struct Run { public Vector3[] at; public float[] surface, width, own; }      // downhill; surface: height of the water at each point; own (null: the same): without what it is dammed up by a lip further on
    public struct Pool { public Vector3 at; public float radius; }                 // at.y: height of its water
    const float kOver = 0.4f, kWalk = 0.25f, kDeep = 12f, kUp = 3f, kAlong = 0.25f, kBeside = 2.5f, kBed = 1.6f;   // m: as in GemsBasin; how close the points along a course lie; how far beside the water the ground is read; deeper than kBed under a stream is no bed: there it runs out into the air, and falls

    public readonly int n; public readonly float step; public readonly Vector2 corner; public readonly float[] ground, level;   // level: NaN = no water near
    readonly Vector2[] _flow; readonly float[] _steep; readonly bool[] _pond, _open; readonly float[] _own, _beside; readonly int[] _of; public int Wet { get; private set; }
    public struct Spring { public Vector2 at; public float radius, gives; } public readonly List<Spring> springs = new List<Spring>();   // where a course begins, or comes into the square (m3/s)
    public readonly List<Spring> drains = new List<Spring>();   // and where it ends or goes out: there the water leaves, or it would dam up

    struct Point { public Vector2 at, way; public float level, half, slope, own; }

    public GemsCourse(Func<Vector3, float> density, Vector3 middle, float size, IEnumerable<Run> runs, IEnumerable<Pool> pools, Action<int, Action<int>> Rows, float step = 0.3f)
    {
        this.step = step; n = Mathf.CeilToInt(size / step) + 1; corner = new Vector2(middle.x, middle.z) - Vector2.one * (0.5f * (n - 1) * step);
        ground = new float[n * n]; level = new float[n * n]; _flow = new Vector2[n * n]; _steep = new float[n * n]; _pond = new bool[n * n]; _open = new bool[n * n]; _own = new float[n * n]; _beside = new float[n * n]; Array.Fill(_beside, float.NaN); var far = new float[n * n]; Array.Fill(level, float.NaN); Array.Fill(far, float.MaxValue);
        var laid = new List<List<Point>>(); int from = 0; _of = new int[n * n]; Array.Fill(_of, -1); foreach (var r in runs) { var points = Resample(r); laid.Add(points); Lay(points, middle.y, far, from); from += points.Count; }
        foreach (var p in pools) Fill(p, middle.y, far);
        float dry = float.MinValue; for (int q = 0; q < level.Length; q++) if (!float.IsNaN(level[q])) dry = Mathf.Max(dry, level[q] + kUp);
        Rows(n, j => { for (int i = 0; i < n; i++) { int q = j * n + i; ground[q] = float.IsNaN(level[q]) ? dry : Bed(density, corner.x + i * step, corner.y + j * step, level[q]); } });
        Widen(density, far, Rows); Banks(laid, far); var full = Hollows(far); for (int q = 0; q < level.Length; q++) if (!float.IsNaN(level[q])) _beside[q] = level[q];
        for (int q = 0; q < level.Length; q++)
        {
            if (far[q] <= kSide && !_pond[q] && level[q] - ground[q] <= kBed && level[q] > _own[q] + 0.02f) level[q] = Mathf.Min(level[q], Mathf.Max(_own[q], full[q]));   // dammed up only as high as the rock holds it
            if (far[q] > kSide && level[q] > ground[q])   // beside the stream: water stands there as high as the rock round it holds it
            {
                if (full[q] > ground[q] + 0.02f) { level[q] = Mathf.Min(level[q], full[q]); _flow[q] *= 0.3f; _steep[q] = 0f; Wet++; } else if (_open[q]) level[q] = ground[q] + 0.01f; else level[q] = float.NaN; continue;
            }
            if (!_pond[q] && level[q] - ground[q] > kBed && full[q] > ground[q] + 0.3f) { level[q] = Mathf.Min(level[q], full[q]); _pond[q] = true; _flow[q] *= 0.3f; _steep[q] = 0f; }   // a hollow with rock all round: it stands full
            if (far[q] > kSide || !_pond[q] && level[q] - ground[q] > kBed) level[q] = float.NaN; else if (level[q] > ground[q]) Wet++;
        }
        foreach (var points in laid)
        {
            for (int k = 0; k < points.Count; k++) { var p = points[k]; int i = Mathf.RoundToInt((p.at.x - corner.x) / step), j = Mathf.RoundToInt((p.at.y - corner.y) / step); if (i < 0 || j < 0 || i >= n || j >= n) continue; float at = level[j * n + i]; if (at <= p.level && at > p.level - 1.5f) { p.level = at; points[k] = p; } }
            Ends(points);
        }
    }

    // The line a course gives lies where its channel was meant to be, and the rock is not always so high beside it: no stream stands higher than the lower of its two banks.
    const float kThin = 0.08f;   // m: so deep it runs at least
    void Banks(List<List<Point>> laid, float[] far)
    {
        var all = new List<float>();
        foreach (var points in laid)
        {
            var most = new float[points.Count]; var beds = new float[points.Count];
            for (int k = 0; k < points.Count; k++)
            {
                var p = points[k]; var side = new Vector2(-p.way.y, p.way.x); float bed = Height(p.at), left = bed, right = bed; for (float d = step; d <= p.half + kBeside; d += step) { left = Mathf.Max(left, Height(p.at + side * d)); right = Mathf.Max(right, Height(p.at - side * d)); }
                beds[k] = bed; most[k] = p.level - bed > kBed ? float.NaN : Mathf.Max(Mathf.Min(left, right) - 0.05f, bed + kThin);   // (NaN: there it falls, or stands in a pit)
            }
            var line = new float[points.Count]; float run = float.MaxValue, behind = float.MinValue;
            for (int k = 0; k < points.Count; k++)
            {
                float sum = 0f, low = float.MaxValue; int of = 0; for (int o = Mathf.Max(k - 4, 0); o <= Mathf.Min(k + 4, points.Count - 1); o++) if (!float.IsNaN(most[o])) { sum += most[o]; low = Mathf.Min(low, most[o]); of++; }
                run = Mathf.Min(run, float.IsNaN(most[k]) ? points[k].own : Mathf.Min(points[k].own, 0.5f * (sum / of + low)));
                line[k] = float.IsNaN(most[k]) ? run : Mathf.Max(run, beds[k] + kThin);   // it never climbs,
            }
            for (int k = points.Count - 1; k >= 0; k--) { behind = float.IsNaN(most[k]) ? float.MinValue : Mathf.Max(behind, line[k]); if (!float.IsNaN(most[k])) line[k] = behind; }   // and backs up behind a bed that does
            all.AddRange(line);   // over a metre each way, so that it does not jump
        }
        // and all that lies lower than that between the channel and its banks belongs to the stream
        var edge = new List<int>(); for (int q = 0; q < level.Length; q++) if (_of[q] >= 0 && !_pond[q]) { _own[q] = Mathf.Min(_own[q], all[_of[q]]); if (far[q] <= kSide) edge.Add(q); }
        for (int k = 0; k < edge.Count; k++)
        {
            int q = edge[k]; if (ground[q] > _own[q] - 0.02f || level[q] - ground[q] > kBed) continue;
            for (int s = 0; s < 4; s++) { int i = q % n + (s == 0 ? 1 : s == 1 ? -1 : 0), j = q / n + (s == 2 ? 1 : s == 3 ? -1 : 0), o = j * n + i; if (i < 0 || j < 0 || i >= n || j >= n || _of[o] < 0 || _pond[o] || far[o] <= kSide || ground[o] > _own[o] - 0.02f || level[o] - ground[o] > kBed) continue; far[o] = kSide; edge.Add(o); }
        }
    }

    // Beside a course the floor is read on for as long as it lies under the water, up to the rock (or kWide m far): where a passage is wider than its stream the water spreads over it.
    const float kSide = 0.6f, kWide = 12f;
    void Widen(Func<Vector3, float> density, float[] far, Action<int, Action<int>> Rows)
    {
        var edge = new List<int>(); var next = new List<int>(); bool Low(int q) => !float.IsNaN(level[q]) && ground[q] < level[q] + 0.02f && level[q] - ground[q] < kBed; for (int q = 0; q < level.Length; q++) if (Low(q)) edge.Add(q);
        for (int turn = 0; turn < Mathf.CeilToInt(kWide / step) && edge.Count > 0; turn++)
        {
            next.Clear(); foreach (int q in edge)
                for (int s = 0; s < 4; s++)
                {
                    int i = q % n + (s == 0 ? 1 : s == 1 ? -1 : 0), j = q / n + (s == 2 ? 1 : s == 3 ? -1 : 0); if (i < 0 || j < 0 || i >= n || j >= n) continue; int o = j * n + i; if (!float.IsNaN(level[o])) continue;
                    level[o] = level[q]; far[o] = Mathf.Max(far[q], kSide) + step; _flow[o] = Vector2.zero; next.Add(o);
                }
            var now = next.ToArray(); if (now.Length < 64) foreach (int o in now) ground[o] = Bed(density, corner.x + o % n * step, corner.y + o / n * step, level[o]); else Rows(now.Length, k => { int o = now[k]; ground[o] = Bed(density, corner.x + o % n * step, corner.y + o / n * step, level[o]); });
            edge.Clear(); foreach (int o in now) if (Low(o)) edge.Add(o);
        }
        foreach (int q in edge) _open[q] = true;   // the floor goes on: what gets this far runs away
        // and a few cells more, without water: its surface goes on that far under the ground, and must know how high that is
        var by = new Dictionary<int, float>(); edge.Clear(); for (int q = 0; q < level.Length; q++) if (!float.IsNaN(level[q])) edge.Add(q);
        for (int turn = 0; turn < 7; turn++)
        {
            next.Clear(); foreach (int q in edge)
                for (int s = 0; s < 4; s++)
                {
                    int i = q % n + (s == 0 ? 1 : s == 1 ? -1 : 0), j = q / n + (s == 2 ? 1 : s == 3 ? -1 : 0), o = j * n + i; if (i < 0 || j < 0 || i >= n || j >= n || !float.IsNaN(level[o])) continue;
                    float at = float.IsNaN(level[q]) ? by[q] : level[q]; if (!by.TryGetValue(o, out float had)) { by[o] = at; next.Add(o); } else if (at < had) by[o] = at;   // (of two levels the lower)
                }
            edge.Clear(); edge.AddRange(next);
        }
        var round = new int[by.Count]; by.Keys.CopyTo(round, 0); Rows(round.Length, k => { int o = round[k]; ground[o] = Bed(density, corner.x + o % n * step, corner.y + o / n * step, by[o]); _beside[o] = by[o]; });
    }

    // How high water would stand at each place if it could only leave over the edge of what has been read: the height of the lowest way out, where the stream itself is in the way with its surface. (Barnes' priority flood, in steps of 2 cm.)
    float[] Hollows(float[] far)
    {
        var full = new float[n * n]; Array.Fill(full, float.NaN); float low = float.MaxValue, high = float.MinValue; for (int q = 0; q < full.Length; q++) if (!float.IsNaN(level[q])) { low = Mathf.Min(low, ground[q]); high = Mathf.Max(high, Mathf.Max(ground[q], level[q])); }
        if (low > high) return full; const float fine = 0.02f; var todo = new List<int>[(int)((high - low) / fine) + 2]; void Add(int q, float h) { full[q] = h; int b = (int)((h - low) / fine); (todo[b] ??= new List<int>()).Add(q); }
        float Top(int q) => far[q] > kSide ? ground[q] : _pond[q] || level[q] - ground[q] <= kBed ? Mathf.Max(ground[q], _pond[q] ? level[q] : Mathf.Min(level[q], _own[q])) : ground[q];
        bool Read(int i, int j) => i >= 0 && j >= 0 && i < n && j < n && !float.IsNaN(level[j * n + i]);
        for (int j = 0; j < n; j++) for (int i = 0; i < n; i++) if (Read(i, j) && !(Read(i - 1, j) && Read(i + 1, j) && Read(i, j - 1) && Read(i, j + 1))) Add(j * n + i, Top(j * n + i));
        for (int b = 0; b < todo.Length; b++)
            for (int k = 0; todo[b] != null && k < todo[b].Count; k++)
            {
                int q = todo[b][k], i = q % n, j = q / n; for (int s = 0; s < 4; s++) { int x = i + (s == 0 ? 1 : s == 1 ? -1 : 0), z = j + (s == 2 ? 1 : s == 3 ? -1 : 0); if (Read(x, z) && float.IsNaN(full[z * n + x])) Add(z * n + x, Mathf.Max(full[q], Top(z * n + x))); }
            }
        return full;
    }

    // ---- a passage goes up and down, and water does not. What a course really carries: a hollow no deeper than kPass stands full and the stream runs on over its lip; from
    // a higher crest it runs down to both sides; in a deeper hollow the two meet, stand kSink deep and find their way out through the rock. Each run made goes downhill.
    const float kPass = 1f, kSink = 0.5f, kShort = 5f;
    public static void Downhill(in Run r, List<Run> into)
    {
        if (r.at == null || r.at.Length < 2) return; var s = (float[])r.surface.Clone(); Part(r, s, 0, s.Length - 1, into);
    }
    static void Part(in Run r, float[] s, int a, int b, List<Run> into)
    {
        if (b <= a) return; int n = b - a + 1; var full = new float[n]; float top = float.MinValue; for (int k = 0; k < n; k++) full[k] = top = Mathf.Max(top, s[a + k]); top = float.MinValue; for (int k = n - 1; k >= 0; k--) { top = Mathf.Max(top, s[a + k]); full[k] = Mathf.Min(full[k], top); }
        int deepest = 0; for (int k = 1; k < n; k++) if (full[k] - s[a + k] > full[deepest] - s[a + deepest]) deepest = k;
        if (full[deepest] - s[a + deepest] > kPass)
        {
            Part(r, s, a, a + deepest, into); Part(r, s, a + deepest, b, into); return;
        }
        int crest = 0; for (int k = 1; k < n; k++) if (full[k] > full[crest]) crest = k; Down(r, s, full, a, crest, 0, into); Down(r, s, full, a, crest, n - 1, into);
    }
    static void Down(in Run r, float[] s, float[] full, int a, int from, int to, List<Run> into)
    {
        int n = Mathf.Abs(to - from) + 1, way = to > from ? 1 : -1; if (n < 2) return; var o = new Run { at = new Vector3[n], surface = new float[n], width = new float[n], own = new float[n] }; float len = 0f, end = full[to] + (a + to > 0 && a + to < s.Length - 1 ? kSink : 0f);
        for (int i = 0; i < n; i++)
        {
            int k = from + i * way; float level = Mathf.Max(full[k], Mathf.Min(end, full[from])); o.at[i] = r.at[a + k]; o.surface[i] = o.at[i].y = level; o.own[i] = s[a + k]; o.width[i] = r.width[a + k] + 5f * Mathf.Clamp01((level - s[a + k]) / 0.25f);   // over its channel it stands on the floor of the passage
            if (i > 0) len += new Vector2(o.at[i].x - o.at[i - 1].x, o.at[i].z - o.at[i - 1].z).magnitude;
        }
        if (len >= kShort) into.Add(o);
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
                made.Add(new Point { at = Vector2.Lerp(a, b, u), way = (b - a) / len, level = low, half = 0.5f * Mathf.Lerp(r.width[k], r.width[k + 1], u), own = r.own == null ? low : Mathf.Min(low, Mathf.Lerp(r.own[k], r.own[k + 1], u)) });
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

    void Lay(List<Point> points, float height, float[] far, int from)
    {
        for (int k = 0; k < points.Count; k++)
        {
            var p = points[k];
            float x = (p.at.x - corner.x) / step, z = (p.at.y - corner.y) / step, reach = p.half + kBeside; int s = Mathf.CeilToInt(reach / step), x0 = Mathf.RoundToInt(x), z0 = Mathf.RoundToInt(z);
            if (x0 < 0 || z0 < 0 || x0 >= n || z0 >= n) continue;
            float speed = Mathf.Clamp(0.45f + 3.4f * Mathf.Sqrt(Mathf.Max(p.slope, 0f)), 0.45f, 2.8f);
            for (int j = Mathf.Max(z0 - s, 0); j <= Mathf.Min(z0 + s, n - 1); j++)
                for (int i = Mathf.Max(x0 - s, 0); i <= Mathf.Min(x0 + s, n - 1); i++)
                {
                    float d = Mathf.Sqrt((i - x) * (i - x) + (j - z) * (j - z)) * step; if (d > reach) continue; int q = j * n + i; float out_ = d - p.half;
                    if (!Nearer(q, out_, p.level, height, far)) continue;
                    float c = Mathf.Min(d / p.half, 1f); far[q] = out_; level[q] = p.level; _own[q] = p.own; _of[q] = from + k; _pond[q] = false; _flow[q] = p.way * (speed * (1f - 0.55f * c * c)); _steep[q] = Mathf.Clamp01(p.slope * 3.2f - 0.25f);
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
    // Where the surface goes on beside the water, unseen: level under a bank, and just under the floor where that lies lower. (From one point of the map to the next it
    // is drawn as a slope: far down here, it would hang from the water's edge like a curtain.) Below -9000: nothing is known here.
    public float Beside(Vector2 p) { int i = Mathf.RoundToInt((p.x - corner.x) / step), j = Mathf.RoundToInt((p.y - corner.y) / step), q = j * n + i; return i < 0 || j < 0 || i >= n || j >= n || float.IsNaN(_beside[q]) ? -10000f : Mathf.Min(_beside[q], ground[q] - 0.03f); }
    public bool Open(Vector2 p) { int i = Mathf.RoundToInt((p.x - corner.x) / step), j = Mathf.RoundToInt((p.y - corner.y) / step); return i >= 0 && j >= 0 && i < n && j < n && _open[j * n + i]; }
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

    // The height of the ground under the water of a column. A ledge that hangs over the water is no ground: it goes on under it.
    static float Bed(Func<Vector3, float> density, float x, float z, float level)
    {
        bool Rock(float at) => density(new Vector3(x, at, z)) > 0f; float y = level + kOver, top = float.NaN;
        if (Rock(y)) { float at = y; while (at < level + kUp && Rock(at + kWalk)) at += kWalk; top = at >= level + kUp ? level + kUp : Edge(at, at + kWalk); }
        else { float at = Down(y); if (at < level - 0.05f || at <= level - kDeep) return at; top = at; }
        for (float under = Mathf.Min(top - 0.15f, level + 0.25f); under > level - 1f; under -= 0.15f) if (!Rock(under)) return Down(under);
        return top;
        float Edge(float inRock, float inAir) { for (int k = 0; k < 5; k++) { float mid = 0.5f * (inRock + inAir); if (Rock(mid)) inRock = mid; else inAir = mid; } return 0.5f * (inRock + inAir); }
        float Down(float at) { for (; at > level - kDeep; at -= kWalk) if (Rock(at - kWalk)) return Edge(at - kWalk, at); return level - kDeep; }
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

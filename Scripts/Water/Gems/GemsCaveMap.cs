using System;
using System.Collections.Generic;
using UnityEngine;

// All the water in one square of a cave: lakes and the streams that run between them, as one bed and one map of still water. Plain maths: it may run on any thread.
public sealed class GemsCaveMap
{
    public struct Lake { public Vector3 seed; public float level, deep, size; }   // a place over it; m: its level, how deep it may go, the side of the square it lies in
    const float kStorey = 15f;   // m up or down that is still this storey

    public readonly Vector3 middle; public readonly float size; public readonly GemsCourse course; readonly List<GemsBasin> _basins = new List<GemsBasin>(); readonly float _dry;
    public int Lakes { get; private set; } public float Area { get; private set; }   // m2 of lake

    public GemsCaveMap(Func<Vector3, float> density, Vector3 middle, float size, IEnumerable<Lake> lakes, IEnumerable<GemsCourse.Run> runs, IEnumerable<GemsCourse.Pool> pools, Action<int, Action<int>> Rows)
    {
        this.middle = middle; this.size = size; float half = 0.5f * size; _dry = middle.y + kStorey + 10f;
        bool Here(Vector3 p, float more) => Mathf.Abs(p.x - middle.x) < half + more && Mathf.Abs(p.z - middle.z) < half + more && Mathf.Abs(p.y - middle.y) < kStorey;
        foreach (var l in lakes)
        {
            if (!Here(new Vector3(l.seed.x, l.level, l.seed.z), 0.5f * l.size) || l.size > 1.5f * size) continue;   // (a hall larger than this square has one of its own)
            var b = new GemsBasin(density, l.seed, l.level, l.deep, l.size, Rows); if (b.Wet == 0) continue; _basins.Add(b); Lakes++; Area += b.Wet * b.step * b.step;
        }
        var near = new List<GemsCourse.Run>(); foreach (var r in runs) if (r.at != null && Array.Exists(r.at, p => Here(p, 0f))) near.Add(r);
        var round = new List<GemsCourse.Pool>(); foreach (var p in pools) if (Here(p.at, 0f)) round.Add(p);
        if (near.Count > 0) course = new GemsCourse(density, middle, size, near, round, Rows);
        if (course == null) return;
        // a stream that falls into a lake does not end at the edge: its water goes on into the lake, and the lake gives away what is too much
        foreach (var d in course.drains) if (!OverLake(d.at, d.radius + 1.5f, course.Still(d.at).level)) _drains.Add(d);
        foreach (var b in _basins) if (b.Middle(out Vector2 at)) _drains.Add(new GemsCourse.Spring { at = at, radius = 1f });
    }
    readonly List<GemsCourse.Spring> _drains = new List<GemsCourse.Spring>();
    bool OverLake(Vector2 p, float reach, float level)
    {
        for (int k = 0; k < 16; k++) { var o = p + new Vector2(Mathf.Cos(k * 0.3927f), Mathf.Sin(k * 0.3927f)) * reach; var lake = Lake_(o, out var still); if (lake != null && still.level > lake.Height(o) && still.level < level - 0.3f && !course.Near(o)) return true; } return false;
    }
    public bool Empty => _basins.Count == 0 && (course == null || course.Wet == 0);

    // The lake whose water stands here, or whose shore this is.
    GemsBasin Lake_(Vector2 p, out GemsStill still)
    {
        still = default; foreach (var b in _basins) { still = b.Still(p); if (still.pond) return b; } return null;
    }
    // Which of the two has this place: the higher water where both have some, so that a stream runs into a lake and not under it.
    bool Runs(Vector2 p, GemsBasin lake, in GemsStill still, out GemsStill run)
    {
        run = default; if (course == null || !course.Near(p)) return false; run = course.Still(p); return lake == null || run.level > course.Height(p) && run.level > still.level + 0.03f;
    }
    public float Height(Vector2 p) { var lake = Lake_(p, out var still); return Runs(p, lake, still, out _) ? course.Height(p) : lake != null ? lake.Height(p) : course != null ? course.Height(p) : _dry; }   // (beside a stream the floor has been read on where it is dry)
    public GemsStill Still(Vector2 p) { var lake = Lake_(p, out var still); return Runs(p, lake, still, out var run) ? run : lake != null ? still : new GemsStill { level = course != null ? Mathf.Max(course.Beside(p), middle.y - 1000f) : middle.y - 1000f, upper = middle.y - 1000f }; }
    public bool Leaves(Vector2 p) { if (course != null && course.Open(p) && Lake_(p, out _) == null) return true; foreach (var d in _drains) if ((p - d.at).sqrMagnitude < d.radius * d.radius) return true; return false; }
}

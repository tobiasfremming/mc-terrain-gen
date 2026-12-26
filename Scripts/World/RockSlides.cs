using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using UnityEngine;

// Where rock has come down: from a steep side along the way water would take, to where it gets flat; there it lies in a heap. The same wherever you come from. Any thread.
// The heap is a shape only (Deep); RockTiles fills it with rocks that lie on each other.
public sealed class RockSlides
{
    public sealed class Slide { public double x, z; public Vector2[] line; public float[] wide, deep, y; public float reach, size; public uint seed; public SiteGround rock; }      // line: m from x, z, downhill; deep: m of rock in the middle; size: m, of its rocks
    public const float Cell = 170f, Step = 5f; const int kMost = 90;
    readonly WorldGround _g; readonly SiteModel _s; readonly ConcurrentDictionary<(int, int), Lazy<Slide>> _at = new ConcurrentDictionary<(int, int), Lazy<Slide>>(); public Func<double, double, bool> cleared;
    public RockSlides(WorldGround g) { _g = g; _s = g.sites; }
    static float U(uint a, uint b) => (TerrainNoise.Hash(a, b, 61u) >> 8) * (1f / 16777216f);

    public Slide Of(int i, int j) => _at.GetOrAdd((i, j), k => new Lazy<Slide>(() => Find(k.Item1, k.Item2))).Value;
    // Those that may touch a circle; m of the world
    public void Near(double x, double z, float r, List<Slide> into) { r += kMost * Step; int i0 = (int)Math.Floor((x - r) / Cell), i1 = (int)Math.Floor((x + r) / Cell), j0 = (int)Math.Floor((z - r) / Cell), j1 = (int)Math.Floor((z + r) / Cell); r -= kMost * Step; for (int j = j0; j <= j1; j++) for (int i = i0; i <= i1; i++) { var s = Of(i, j); if (s == null) continue; double dx = s.x - x, dz = s.z - z, far = r + s.reach; if (dx * dx + dz * dz < far * far) into.Add(s); } }

    Slide Find(int i, int j)
    {
        uint id = TerrainNoise.Hash(unchecked((uint)i), unchecked((uint)j), 4711u); if (U(id, 0) > 0.75f) return null; float H(Vector2 p) => _g.Height(p.x, p.y, 4f); Vector2 Down(Vector2 p) => new Vector2(H(p - new Vector2(4f, 0f)) - H(p + new Vector2(4f, 0f)), H(p - new Vector2(0f, 4f)) - H(p + new Vector2(0f, 4f))) / 8f;
        // it breaks loose at the steepest of some places
        Vector2 at = default; float most = 0f; for (uint k = 0; k < 7; k++) { var p = new Vector2((float)((i + U(id, 10 + k)) * Cell - _g.x), (float)((j + U(id, 30 + k)) * Cell - _g.z)); float s = Down(p).magnitude; if (s > most) { most = s; at = p; } } if (most < 0.72f || H(at) < 12f) return null;
        // and runs down, a little straight on where the ground turns, until friction has stopped it
        var line = new List<Vector2> { at }; var slope = new List<float> { most }; var way = Down(at).normalized; float fast = 0f, top = H(at), y = top; while (line.Count < kMost) { var d = Down(at); way = (way * 1.1f + d * 1.6f).normalized; at += way * Step; float h = H(at), fall = (y - h) / Step; y = h; fast += (fall - 0.42f) * Step; if (h < 0.5f) break; line.Add(at); slope.Add(fall); if (fast < 0f && line.Count > 6) break; }
        float drop = top - y; if (drop < 28f || line.Count < 10) return null;
        // the last of the way, where it slowed down, is where it lies
        int from = line.Count - 1; float left = 0f; while (from > 1 && (slope[from] < 0.5f || left < 14f) && left < 75f) { from--; left += Step; } int n = line.Count - from; var c = _s.At(_g.x + line[from].x, _g.z + line[from].y); if (c.grounds[SiteGround.Sand] > 0.5f || c.summer < 1f) return null; float much = Mathf.Clamp(0.028f * drop, 0.9f, 3.2f) * Mathf.Lerp(0.7f, 1.2f, U(id, 1)), broad = Mathf.Clamp(0.10f * drop, 4.5f, 14f) * Mathf.Lerp(0.8f, 1.3f, U(id, 2));
        var o = new Slide { seed = id, x = Math.Round(_g.x + line[from + n / 2].x), z = Math.Round(_g.z + line[from + n / 2].y), line = new Vector2[n], wide = new float[n], deep = new float[n], y = new float[n], size = Mathf.Lerp(1.0f, 1.6f, U(id, 3)) };
        for (int k = 0; k < n; k++) { float t = k / (float)(n - 1); o.line[k] = line[from + k] + new Vector2((float)(_g.x - o.x), (float)(_g.z - o.z)); o.y[k] = H(line[from + k]); o.wide[k] = broad * Mathf.Lerp(0.45f, 1f, SiteRules.Smooth(0f, 0.7f, t)); o.deep[k] = much * Mathf.Lerp(0.3f, 1f, SiteRules.Smooth(0f, 0.75f, t)); o.reach = Mathf.Max(o.reach, o.line[k].magnitude + o.wide[k] * 1.4f + 3f); if (cleared != null && (cleared(o.x + o.line[k].x, o.z + o.line[k].y))) return null; if (_s.world.rivers != null && _s.world.rivers.At(o.x + o.line[k].x, o.z + o.line[k].y) is var r && r.near && r.edge < 2f) return null; }
        // of the bedrock above it
        var up = _s.At(_g.x + line[0].x, _g.z + line[0].y); o.rock = SiteGround.Granite; float hard = 0.05f; for (var k = SiteGround.Sandstone; k <= SiteGround.DesertRock; k++) if (up.grounds[k] > hard) { hard = up.grounds[k]; o.rock = k; } return o;
    }

    // m of rock on the ground at a place, x and z from the slide's own; below 0 outside, about m to it. `off`: how far out from the middle, 1 at the edge
    public static float Deep(Slide s, float x, float z, float ground, out float off)
    {
        off = 9f; if (x * x + z * z > s.reach * s.reach) return -3f; var p = new Vector2(x, z); float best = 1e9f, w = 1f, d = 0f, y = 0f; int last = s.line.Length - 1; for (int k = 0; k < last; k++) { var a = s.line[k]; var e = s.line[k + 1] - a; float t = Mathf.Clamp01(Vector2.Dot(p - a, e) / e.sqrMagnitude), wide = Mathf.Lerp(s.wide[k], s.wide[k + 1], t), o = (p - a - e * t).magnitude / wide; if (o < best) { best = o; w = wide; d = Mathf.Lerp(s.deep[k], s.deep[k + 1], t); y = Mathf.Lerp(s.y[k], s.y[k + 1], t); } }
        off = best; float rag = 0.42f * TerrainNoise.Fbm(x / 7f, z / 7f, 3, s.seed % 9973u), e1 = best + rag; if (e1 >= 1f) return (1f - e1) * w * 0.5f;
        float heap = Mathf.Sqrt(1f - e1), rims = 0.35f * SiteRules.Smooth(0.45f, 0.72f, e1) * SiteRules.Smooth(1f, 0.8f, e1); float lies = d * (heap * 0.85f + rims + 0.45f * TerrainNoise.Fbm(x / 4.3f, z / 4.3f, 3, s.seed % 7919u) * heap);
        return Mathf.Min(lies - 0.7f * (ground - y), 1.7f * d);      // it fills a hollow level instead of lying up its sides
    }

    // m under the top of the heap; p from the slide's own place, y the scene's
    public float Under(Slide s, Vector3 p) { float g = _g.Height((float)(s.x - _g.x) + p.x, (float)(s.z - _g.z) + p.z, 0.5f); return Mathf.Max(0f, Deep(s, p.x, p.z, g, out _)) + g - p.y; }

    // Big blocks with small ones between, sharp and thrown any way
    public static RockTileParams Heap(Slide s, bool big) { var p = RockTileParams.Of(StoneForm.Scree, s.seed % 99991u + 1u, s.size * (big ? 1.8f : 1f)); p.perCell = big ? new Vector2Int(1, 2) : new Vector2Int(1, 4); return p; }
    // The rocks of a square of it, x0, z0 its corner from the slide's own place. y as the scene's
    public List<RockTiles.Rock> Rocks(Slide s, float x0, float z0, float size, int detail, bool big)
    {
        float ox = (float)(s.x - _g.x), oz = (float)(s.z - _g.z), low = 1e9f, high = -1e9f; for (int b = 0; b <= 6; b++) for (int a = 0; a <= 6; a++) { float x = x0 + a * size / 6f, z = z0 + b * size / 6f, g = _g.Height(ox + x, oz + z, 0.5f), d = Deep(s, x, z, g, out _); if (d < -1f) continue; low = Mathf.Min(low, g); high = Mathf.Max(high, g + Mathf.Max(d, 0f)); } if (high < low) return new List<RockTiles.Rock>();
        var o = new RockTiles(Heap(s, big)).Fill(p => { float g = _g.Height(ox + p.x, oz + p.z, 0.5f), d = Deep(s, p.x, p.z, g, out _); if (d <= 0f) return Mathf.Min(d, -0.01f); float y = p.y - g; return Mathf.Min(0.85f * (d - y), y + 0.45f * s.size); }, new Bounds(new Vector3(x0 + 0.5f * size, 0.5f * (low + high), z0 + 0.5f * size), new Vector3(size, high - low + 2f, size)), detail, 0.42f, 0.55f * s.size * (big ? 1.8f : 1f));      // what is buried deeper nobody sees
        float edge = 0f; o.RemoveAll(r => r.at.x < x0 - edge || r.at.x >= x0 + size || r.at.z < z0 || r.at.z >= z0 + size); return o;      // each rock belongs to one square
    }
}

using System;
using System.Collections.Generic;
using UnityEngine;

// Where loose rocks lie on the land, and which: from the slope, the ground, the rock below, rivers and the sea. A pure function of the place in the world: the same wherever you come from. Any thread, one each
public sealed class RockScatter
{
    public struct Stone { public Vector3 at; public Quaternion turn; public float size; public StoneForm kind; public SiteGround rock; public uint id; }       // at: from the scene's origin, its middle; size: m, its length
    public const int Classes = 5, Cells = 16;       // by size, each twice the one before; cells of a tile, each way
    public static float Largest(int c) => 0.36f * (1 << c); public static float Cell(int c) => 1.15f * Largest(c); public static float Tile(int c) => Cell(c) * Cells;
    readonly WorldGround _g; readonly SiteModel _s; readonly double _x, _z; readonly Dictionary<(int, int), Lie> _lies = new Dictionary<(int, int), Lie>(); const float kStep = 8f;
    public Func<double, double, bool> cleared;      // no rocks here
    public RockSlides slides;                       // where rock has come down: blocks on the heap, stones round it
    readonly List<RockSlides.Slide> _near = new List<RockSlides.Slide>(); static readonly float[] kSlide = { 0.55f, 0.50f, 0.34f, 0.20f, 0.08f };
    public RockScatter(WorldGround g) { _g = g; _s = g.sites; _x = g.x; _z = g.z; }

    // How much of the ground the rocks of each origin cover, 0..1
    struct Lie { public float scree, foot, till, bare, shore; public SiteGround rock; }
    static float U(uint a, uint b, uint c) => (TerrainNoise.Hash(a, b, c) >> 8) * (1f / 16777216f);
    static float S(float a, float b, float v) => SiteRules.Smooth(a, b, v);

    Lie Look(int i, int j)
    {
        if (_lies.TryGetValue((i, j), out var o)) return o; double mx = i * (double)kStep, mz = j * (double)kStep; float px = (float)(mx - _x), pz = (float)(mz - _z); var c = _s.At(mx, mz); float here = _g.Height(px, pz, 4f);
        o.rock = SiteGround.Granite; float most = 0.01f, hard = 0f; for (var k = SiteGround.Sandstone; k <= SiteGround.DesertRock; k++) { hard += c.grounds[k]; if (c.grounds[k] > most) { most = c.grounds[k]; o.rock = k; } } if (most <= 0.01f) o.rock = _s.world.Layer(WorldData.Kind.Dolomite, mx, mz) > 0.5f ? SiteGround.Dolomite : _s.world.Layer(WorldData.Kind.Canyon, mx, mz) > 0.5f ? SiteGround.Sandstone : SiteGround.Granite;
        // what falls from steep ground above lies here, the big ones furthest down
        var up = c.rise.normalized; float wall = 0f, was = here, own = c.degrees; float[] far = { 14f, 34f, 70f }; float from = 0f; foreach (float d in far) { float h = _g.Height(px + up.x * d, pz + up.y * d, 4f); wall = Mathf.Max(wall, (h - was) / (d - from) * (1f - 0.004f * d)); was = h; from = d; }
        o.scree = Mathf.Clamp01(c.grounds[SiteGround.Scree] + S(0.75f, 1.15f, wall) * S(44f, 36f, own)); o.foot = S(30f, 12f, own); o.bare = hard * S(52f, 40f, own);
        float loose = 1f - Mathf.Clamp01(c.grounds[SiteGround.Sand]); o.till = loose * (1f - hard) * Mathf.Lerp(0.25f, 1f, S(14f, 4f, c.mean)) * S(3f, 0.4f, c.soilDepth); o.shore = loose * S(5f, 0.8f, here) * S(-1.5f, -0.3f, here) * S(90f, 40f, c.toSea) * S(1.5f, 6f, own); if (_lies.Count > 40000) _lies.Clear(); return _lies[(i, j)] = o;
    }
    static Lie Mix(in Lie a, in Lie b, float t) => new Lie { scree = Mathf.Lerp(a.scree, b.scree, t), foot = Mathf.Lerp(a.foot, b.foot, t), till = Mathf.Lerp(a.till, b.till, t), bare = Mathf.Lerp(a.bare, b.bare, t), shore = Mathf.Lerp(a.shore, b.shore, t), rock = t < 0.5f ? a.rock : b.rock };

    // Shares of the ground covered, by size, small to large
    static readonly float[] kScree = { 1.0f, 0.95f, 0.62f, 0.26f, 0.07f }, kRiver = { 0.75f, 0.50f, 0.16f, 0.02f, 0f }, kSteep = { 0.3f, 0.4f, 0.45f, 0.35f, 0.12f }, kShore = { 0.55f, 0.35f, 0.12f, 0.03f, 0.006f }, kTill = { 0.022f, 0.020f, 0.016f, 0.010f, 0.005f }, kBare = { 0.09f, 0.07f, 0.045f, 0.02f, 0.007f };

    // The tile a place is in, and the stones of a tile, by its number in the world
    public (int, int) TileAt(int c, float px, float pz) => ((int)Math.Floor((_x + px) / Tile(c)), (int)Math.Floor((_z + pz) / Tile(c)));
    public void Stones(int c, int ti, int tj, List<Stone> into)
    {
        float cell = Cell(c), most = Mathf.Min(0.96f, 1.15f * (c < 2 ? 1f : 2f) * kScree[c] + kRiver[c] + kSteep[c] + 1.5f * 2.2f * kShore[c] + 2.25f * 1.6f * 1.4f * kTill[c] + 1.3f * 2.2f * kBare[c] + 0.001f), fine = c < 3 ? 0.5f : c == 3 ? 1f : 2f; float H(float x, float z) => _g.Height(x, z, fine); _near.Clear(); slides?.Near((ti + 0.5) * Tile(c), (tj + 0.5) * Tile(c), 0.71f * Tile(c) + 14f, _near); if (_near.Count > 0) most = 0.96f; for (int b = 0; b < Cells; b++) for (int a = 0; a < Cells; a++)
        {
            int ci = ti * Cells + a, cj = tj * Cells + b; uint id = TerrainNoise.Hash(unchecked((uint)ci), unchecked((uint)cj), 900u + (uint)c); float pick = U(id, 1, 1); if (pick > most) continue; double mx = (ci + 0.12 + 0.76 * U(id, 2, 1)) * cell, mz = (cj + 0.12 + 0.76 * U(id, 3, 1)) * cell; if (cleared != null && cleared(mx, mz)) continue;
            double u = mx / kStep, v = mz / kStep; int i = (int)Math.Floor(u), j = (int)Math.Floor(v); float fu = (float)(u - i); var l = Mix(Mix(Look(i, j), Look(i + 1, j), fu), Mix(Look(i, j + 1), Look(i + 1, j + 1), fu), (float)(v - j));
            // they lie in patches, small ones round the large
            float patch = Mathf.Clamp01(0.5f + 1.5f * TerrainNoise.Fbm((float)(mx / 23.0), (float)(mz / 23.0), 3, 77u)) * Mathf.Clamp01(0.45f + 1.9f * TerrainNoise.Fbm((float)(mx / 5.3), (float)(mz / 5.3), 2, 78u)) * 1.5f, river = 0f, steep = 0f; var r = _s.world.rivers != null ? _s.world.rivers.At(mx, mz) : default; if (r.near) { river = S(5f + 2f * r.half * Mathf.Max(0f, -r.side), 0f, r.edge) * Mathf.Lerp(0.35f, 1f, patch) * S(0.0002f, 0.004f, r.steep); steep = river * S(0.012f, 0.05f, r.steep); }
            float scree = l.scree * Mathf.Lerp(0.55f, 1.15f, Mathf.Clamp01(patch)) * kScree[c] * Mathf.Lerp(c < 2 ? 1f : 0.45f, c < 2 ? 0.8f : 2f, l.foot), water = river * kRiver[c] + steep * kSteep[c], shore = l.shore * patch * kShore[c], till = l.till * patch * patch * 1.6f * kTill[c], bare = l.bare * Mathf.Lerp(0.2f, 1.3f, patch) * kBare[c];
            float all = scree + water + shore + till + bare; if (_near.Count == 0 && pick >= Mathf.Min(2.2f * all, 0.96f)) continue;
            // what is loose has rolled off the humps and into the hollows; the ice and the river leave theirs anywhere
            float px = (float)(mx - _x), pz = (float)(mz - _z), y = H(px, pz), w = 1.6f + Largest(c), dip = (0.25f * (H(px - w, pz) + H(px + w, pz) + H(px, pz - w) + H(px, pz + w)) - y) / w, lies = Mathf.Lerp(0.08f, 2.2f, S(-0.10f, 0.14f, dip)); shore *= lies; bare *= lies; till *= Mathf.Lerp(0.5f, 1.4f, S(-0.10f, 0.14f, dip)); float slid = 0f, on = 0f; SiteGround of = l.rock; foreach (var h in _near) { float d = RockSlides.Deep(h, (float)(mx - h.x), (float)(mz - h.z), y, out float off); if (off > 2.4f) continue; float much = d > 0.25f ? (c < 3 ? 0f : 1.3f) : S(2.4f, 0.95f, off) * Mathf.Lerp(0.5f, 1.2f, patch); if (d > 0.25f && c < 3) { scree = till = bare = shore = 0f; } if (much * kSlide[c] > slid || d > on) { slid = much * kSlide[c]; on = Mathf.Max(d, 0f); of = h.rock; } }
            all = scree + water + shore + till + bare + slid; if (pick >= Mathf.Min(all, 0.96f)) continue; float who = U(id, 4, 1) * all, mix = U(id, 5, 1); bool layered = l.rock == SiteGround.Sandstone || l.rock == SiteGround.DesertRock; StoneForm kind; float sink;
            if ((who -= slid) < 0f) { kind = mix < 0.8f ? StoneForm.Scree : StoneForm.Fieldstone; sink = on > 0.25f ? 0.35f : 0.2f; y += on; } else if ((who -= scree) < 0f) { kind = layered && mix < 0.45f ? StoneForm.Slab : mix < 0.85f ? StoneForm.Scree : StoneForm.Fieldstone; sink = 0.22f; } else if ((who -= water) < 0f) { kind = c > 2 || c == 2 && mix < 0.5f ? StoneForm.Boulder : StoneForm.Cobble; sink = 0.3f; } else if ((who -= shore) < 0f) { kind = c > 1 ? StoneForm.Boulder : mix < 0.8f ? StoneForm.Cobble : StoneForm.Fieldstone; sink = 0.25f; }
            else if ((who -= till) < 0f) { kind = c > 2 || mix < 0.3f ? StoneForm.Boulder : StoneForm.Fieldstone; sink = 0.38f; } else { kind = layered && mix < 0.6f ? StoneForm.Slab : mix < 0.6f ? StoneForm.Scree : mix < 0.85f ? StoneForm.Fieldstone : StoneForm.Boulder; sink = 0.14f; }
            float size = Largest(c) * Mathf.Lerp(0.5f, 1f, U(id, 6, 1)), e = Mathf.Max(0.5f, 0.4f * size), h0 = H(px - e, pz), h1 = H(px + e, pz), h2 = H(px, pz - e), h3 = H(px, pz + e); var n = new Vector3(h0 - h1, 2f * e, h2 - h3).normalized; y = Mathf.Min(y, Mathf.Min(0.5f * (h0 + h1), 0.5f * (h2 + h3)) + on);      // over a hump it would hang in the air
           
            float tilt = kind == StoneForm.Slab ? 0.10f : 0.28f; n = (Vector3.Lerp(n, Vector3.up, 0.25f) + tilt * new Vector3(U(id, 7, 1) - 0.5f, 0f, U(id, 8, 1) - 0.5f) * 2f).normalized; float yaw = 6.2832f * U(id, 9, 1); float high = size * (kind == StoneForm.Slab ? 0.17f : kind == StoneForm.Boulder ? 0.65f : 0.5f);
            into.Add(new Stone { at = new Vector3(px, y, pz) + n * high * (0.5f - sink), turn = Turn(n, yaw), size = size, kind = kind, rock = slid > 0f ? of : l.rock, id = id });
        }
    }
    // Upright along n, then turned about it. By hand: Unity's own may not be called from every thread
    static Quaternion Turn(Vector3 n, float yaw) { float s = Mathf.Sin(0.5f * yaw), c = Mathf.Cos(0.5f * yaw); var q = new Vector4(n.z, 0f, -n.x, 1f + n.y); q /= Mathf.Sqrt(q.x * q.x + q.z * q.z + q.w * q.w); return new Quaternion(q.x * c - q.z * s, q.w * s, q.z * c + q.x * s, q.w * c); }
}

using System;
using System.Collections.Generic;
using UnityEngine;

// Limestone in the sea: what the islands of the Mediterranean and of Thailand have in common, towers that stand in the water and arches from one rock to another
public abstract class SeaRock : RockForm
{
    protected bool kMedi; protected SeaRock(int seed) : base(seed) { } protected float Rr(int k, float a, float b) => a + (b - a) * Rnd(k, 400);
    // Under water a rock goes straight on down to the bed, and a little wider: its shape is asked for just under the surface, and this much is taken off
    protected const float Under = -3f; protected static Vector3 Dry(Vector3 p) { p.y = Mathf.Max(p.y, Under); return p; } protected static float Foot(float y) => y < Under ? 0.15f * Mathf.Min(Under - y, 80f) : 0f;
    // middle, half lengths, height
    protected float Tower(Vector3 p, float cx, float cz, float rx, float rz, float H, float k, out float lid) { float dx = p.x - cx, dz = p.z - cz, t = Mathf.Clamp01(p.y / H); float w = .16f * (rx + rz) * N(p.x / (rx + rz) * 1.7f + k, p.z / (rx + rz) * 1.7f, 251) + 2.4f * N(p.x / 11, p.z / 11 + k, 252); float slim = kMedi ? 0 : Mathf.Clamp01(H / rx / 3 - .8f), r = 1 + (.26f * slim - .10f) * t - (.55f + .15f * slim) * Mathf.Pow(t, kMedi ? 5 : 6) + .10f * N(p.y / (.4f * H), k, 253), u = Mathf.Sqrt(dx * dx / (rx * rx) + dz * dz / (rz * rz)); lid = p.y - H * (1 + (kMedi ? .10f * N(p.x / 24, p.z / 24 + k, 254) : .20f * N(p.x / 19, p.z / 19 + k, 254))); return Smax((u - r) * Mathf.Min(rx, rz) * .9f + w, .8f * lid, 5); }
    // an arch the water has dissolved out of the rock: from, over, to, half height, half width. Bent, thick here and thin there, wide where it grows out of its cliffs
    protected float Reach(Vector3 p, float[] a, int k, out float lid) { var f = new Vector3(a[0], a[1], a[2]); var m = new Vector3(a[3], a[4], a[5]); var e = new Vector3(a[6], a[7], a[8]); lid = -99; float L = Mathf.Sqrt((e.x - f.x) * (e.x - f.x) + (e.z - f.z) * (e.z - f.z)), t0 = ((p.x - f.x) * (e.x - f.x) + (p.z - f.z) * (e.z - f.z)) / (L * L); if (t0 < -.6f || t0 > 1.6f) return 1e6f;
 p += new Vector3(TerrainNoise.Fbm3(p.x / 17, p.y / 17, p.z / 17 + k, 2, 280), .8f * TerrainNoise.Fbm3(p.x / 15, p.y / 15, p.z / 15 + k, 2, 281), TerrainNoise.Fbm3(p.x / 17 + k, p.y / 17, p.z / 17, 2, 282)) * 8; float t = Mathf.Clamp01(((p.x - f.x) * (e.x - f.x) + (p.z - f.z) * (e.z - f.z)) / (L * L)); var c = Vector3.Lerp(Vector3.Lerp(f, m, t), Vector3.Lerp(m, e, t), t); float u = 2 * t - 1, wide = 1 + 1.5f * u * u * u * u + .75f * N(t * 2.6f, k * 3 + .5f, 283), rv = a[9] * wide * (p.y < c.y ? 1 + 1.3f * u * u * u * u : 1), rh = a[10] * (1 + .7f * u * u * u * u + .6f * N(t * 2.2f, k * 3 + 1.7f, 284)); var d = p - c; float side = Mathf.Sqrt(d.x * d.x + d.z * d.z); lid = d.y - rv; return .75f * (Mathf.Sqrt(side * side / (rh * rh) + d.y * d.y / (rv * rv)) - 1) * Mathf.Min(rv, rh); }
}

using System;
using UnityEngine;

// A landform of bare rock that is more than a height: islands with caves, pillars, mesas, arches. Made by Stonecutter (RockLayers) from a seed; RockForms says where in the world they stand.
// Local metres: x east, z north from its middle, y from its level (a plane that may lean a little). Distances are BELOW 0 IN ROCK here; the terrain's density is the other way round.
// Nothing changes after it is made: any thread, and the same place always has the same answer.
public interface IPlanted
{
    // A landform that says itself what grows on it: whether that goes for a place, how high the plants stand there (over its level), and what is there. u, v: chance, 0..1
    bool Self(float x, float z); float Foot(float x, float z); MediHills.Plant Tree(float x, float z, float u, float v, out float tall); bool Bush(float x, float z, float u, float v, out float tall);
}
public abstract class RockForm
{
    public enum Kind { MediIsland, ThaiIsland, Mesa, Pillars, Dolomite, Granite, Karst, Canyon, Rift, Chalk, Arches, MediHills, MediShore }
    public readonly int seed; public double x, z; public float level, leanX, leanZ;        // where it stands: metres of the map, m above the sea in its middle, its rise per metre
    public float reach { get; protected set; }      // m from the middle: beyond it nothing is changed
    public float high { get; protected set; }       // m over its level: no rock above
    public virtual float Roof(float x, float z) => high;       // the same for one place
    public virtual float Pond(float x, float z) => float.NaN;       // how high the water of a pond stands there, NaN: none
    public abstract Kind kind { get; }
    protected RockForm(int seed) { this.seed = seed; }

    // The ground under and between the rock; land: how high the world's own ground lies there
    public abstract float Ground(float x, float z, float land);
    // m outside the rock, below 0 in it. Right in sign everywhere and never more than the true way to it by much. spacing: m between the points asked for; leaf: 0 bare rock .. 1 covered by what grows on it
    public abstract float Rock(Vector3 p, float land, float spacing, out float leaf);
    // What the ground looks like from above there; how much of it: a. Rock has its colour from the shader
    public virtual Color Paint(float x, float z, float ground, float land) => default;
    public virtual SiteGround Stone => SiteGround.Granite;
    // Whether its own ground there is fallen rock; whether it is a green slope, however steep
    public virtual bool Scree(float x, float z, float ground, float land) => ground > land + 2f; public virtual bool Meadow(float x, float z) => false;
    // Its ground for the colours: -1 as any other, -0.875 fallen stones lie on it where nothing grows, -0.75 green however steep
    public virtual float Bed(float x, float z) => Meadow(x, z) ? -0.75f : -1f;

    // The best place to see it from, if it is one inside it, and where to look from there
    public virtual bool Stand(out Vector2 at, out Vector2 to) { at = to = default; return false; }
    public float Level(float x, float z) => level + leanX * x + leanZ * z;
    // How high you would stand coming down from the sky, at or over `ground`
    const float kFast = 1.5f;      // times the spacing
    public float Top(float x, float z, float ground, float land, float spacing, float from = 1e9f)
    {
        float y = Roof(x, z), step = Mathf.Max(0.12f, 0.3f * spacing); if (from < y && Rock(new Vector3(x, from, z), land, spacing, out _) > 0f) y = from;      // from: not above it, by what stands round about
        // a column of rock is solid from its top down: for land far off large steps find it, then halves close in on the top. Near the ground small ones, for the boulders
        if (spacing >= 2f)
        {
            float last = y, fine = 2f * step, large = kFast * spacing; while (y > ground) { float d = Rock(new Vector3(x, y, z), land, spacing, out _); if (d <= 0f) { for (int i = 0; i < 8 && last - y > step; i++) { float m = 0.5f * (last + y); if (Rock(new Vector3(x, m, z), land, spacing, out _) <= 0f) y = m; else last = m; } return 0.5f * (last + y); } last = y; float over = y - ground - 16f; y -= over > 0f ? Mathf.Min(Mathf.Max(large, 0.7f * d), Mathf.Max(over, fine)) : Mathf.Max(fine, 0.22f * d); } return ground;
        } for (int i = 0; i < 900 && y > ground; i++) { float d = Rock(new Vector3(x, y, z), land, spacing, out _); if (d <= 0f) return y + Mathf.Clamp(0.5f * step, 0f, 1f); y -= Mathf.Max(step, d > 9f ? 0.7f * d : 0.22f * d); } return ground;      // short steps near it: ledges stand out more than the distance knows
    }

    protected float Rnd(int k, uint salt) => (TerrainNoise.Hash(unchecked((uint)seed), unchecked((uint)k), salt) & 65535) / 65536f;
    protected static float N(float x, float z, uint s) => TerrainNoise.Fbm(x, z, 3, s);
    protected static float S(float t) => Mathf.SmoothStep(0f, 1f, t);
    protected static float Smin(float a, float b, float k) { float h = Mathf.Clamp01(.5f + .5f * (b - a) / k); return Mathf.Lerp(b, a, h) - k * h * (1 - h); }
    protected static float Smax(float a, float b, float k) => -Smin(-a, -b, k);
    protected static float Ridge(float x, float z, uint s) => 1 - Mathf.Min(1, 2.6f * Mathf.Abs(TerrainNoise.Fbm(x, z, 2, s)));
    // Fallen blocks lying on the ground, one to a cell, tilted; g: m over the ground
    protected static float Stones(Vector3 p, float g, float size, float share, uint s0)
    {
        if (g > .6f * size || share <= 0) return g; float o = g; int i = Mathf.FloorToInt(p.x / size), j = Mathf.FloorToInt(p.z / size); for (int n = -1; n <= 1; n++) for (int m = -1; m <= 1; m++)
        {
            uint h = TerrainNoise.Hash((uint)(i + m), (uint)(j + n), s0), k = h * 2654435769u; if ((k >> 24) / 255f > share) continue; float r0 = (h >> 16 & 255) / 255f, r = size * (.10f + .26f * r0 * r0 * r0), dx = p.x - (i + m + .2f + .6f * (h & 255) / 255f) * size, dz = p.z - (j + n + .2f + .6f * (h >> 8 & 255) / 255f) * size, dy = g - .25f * r;
            float an = 6.28f * (k & 255) / 255f, c = Mathf.Cos(an), v = Mathf.Sin(an), x = c * dx + v * dz, z = c * dz - v * dx, t = .9f * ((k >> 8 & 255) / 255f - .5f), y = dy - t * x; x += t * dy; float q = Mathf.Max(Mathf.Max(Mathf.Abs(x) - r, Mathf.Abs(y) - .62f * r), Mathf.Max(Mathf.Abs(z) - .8f * r, (Mathf.Abs(x) + Mathf.Abs(y) + Mathf.Abs(z)) * .62f - r * .98f)); o = Mathf.Min(o, .8f * q);
        }
        return o;
    }
}

using System;
using UnityEngine;

// Everything known about the wind at one point.
public struct WindSample
{
    public Vector3 velocity;        // m/s, world x / up / z, at the height asked for
    public Vector2 world, region;   // the layers above, m/s
    public float pressure, storm, moisture;
    public float ownPressure;       // the deepest live level's own highs and lows, about -1..1
    public float turbulence;        // 0..1
    public float shelter;           // 0..1 for the wind blowing now
    public float roughness;         // 0..1, -1 = sea
    public float ground;            // m above sea level
    public Vector2 valley;          // axis (unit) x strength 0..1
    public Vector2 coast, slope;    // sea breeze and slope wind, m/s

    public Vector2 Horizontal => new Vector2(velocity.x, velocity.z);
    public float Speed => Horizontal.magnitude;
}

// Heating of the land at one place and time: the engine of sea breezes and slope winds.
public struct WindEnv
{
    public float heating;   // -1 cooling (night) .. 1 heating (afternoon)
}

// The rules, in order: solved flow -> shelter -> valley (per layer), coast and slope winds, updraft, ground drag, height.
// One function for maps, points and trees.
public static class WindComposer
{
    // The solved flow, with its speed-up softly capped.
    public static Vector2 Flow(Vector2 v, float ex, float ez, float nx, float nz, float cap)
    {
        var f = new Vector2(v.x * ex + v.y * nx, v.x * ez + v.y * nz);
        return CapSpeedUp(f, v.magnitude, cap);
    }

    static Vector2 CapSpeedUp(Vector2 f, float from, float cap)
    {
        float to = f.magnitude;
        if (from < 1e-4f || to <= from || cap <= 1f) return f;
        float r = to / from;
        return f * ((1f + (cap - 1f) * (float)Math.Tanh((r - 1f) / (cap - 1f))) / r);
    }

    // Shelter of the cell for wind v (which comes from -v), between the two nearest of the 8 directions.
    static float Shelter(ReadOnlySpan<float> c, Vector2 v)
    {
        if (v.sqrMagnitude < 1e-8f) return 0f;
        float a = Mathf.Atan2(-v.y, -v.x) * (4f / Mathf.PI);
        if (a < 0f) a += 8f;
        int k = (int)a & 7;
        return Mathf.Lerp(c[4 + k], c[4 + ((k + 1) & 7)], a - (int)a);
    }

    // What ridges, slopes and hollows make of the wind v: more where the ground it comes over is lower, less where it is higher
    // open: the wind shelter has left; both together keep at least the floor
    static Vector2 Relief(Vector2 v, ReadOnlySpan<float> c, float open, WindParams p)
    {
        float speed = v.magnitude; if (p.reliefWind <= 0f || speed < 1e-4f) return v;
        float a = Mathf.Atan2(-v.y, -v.x) * (4f / Mathf.PI); if (a < 0f) a += 8f; int k = (int)a & 7;
        float to = speed * Mathf.Clamp(Mathf.Exp(p.reliefWind * Mathf.Lerp(c[24 + k], c[24 + ((k + 1) & 7)], a - (int)a)), Mathf.Max(p.reliefRange.x, Mathf.Min(1f, p.shelterFloor / Mathf.Max(open, 1e-3f))), Mathf.Max(1f, p.reliefRange.y));
        if (to > speed) to = p.reliefMost > 0f ? speed + p.reliefMost * (float)Math.Tanh((to - speed) / p.reliefMost) : speed;
        return v * (to / speed);
    }

    static Vector2 Valley(Vector2 v, float c2, float s2, WindParams p)
    {
        float s = Mathf.Sqrt(c2 * c2 + s2 * s2);
        if (s < 1e-4f) return v;
        float half = 0.5f * Mathf.Atan2(s2, c2);
        var axis = new Vector2(Mathf.Cos(half), Mathf.Sin(half));
        Vector2 across = v - axis * Vector2.Dot(v, axis);
        Vector2 turned = v - across * Mathf.Min(0.95f, s * p.valleyStrength);
        float speed = v.magnitude, now = turned.magnitude, keep = speed * p.valleyKeep;
        return now < keep && now > 1e-4f ? turned * (keep / now) : turned;
    }

    static Vector2 Layer(Vector2 v, ReadOnlySpan<float> c, WindParams p, WindTerms terms, ref float open)
    {
        if ((terms & WindTerms.TerrainFlow) != 0) v = Flow(v, c[0], c[1], c[2], c[3], p.layerSpeedUp);
        if ((terms & WindTerms.Shelter) != 0) open *= 1f - Shelter(c, v) * p.shelterStrength * (1f - p.shelterFloor);
        if ((terms & WindTerms.Valley) != 0) v = Valley(v, c[12], c[13], p);
        return v;
    }

    // region / local: blended tile cells; local may be empty (not baked, or the region map).
    public static WindSample Compose(Vector2 world, float storm, in WindEnv env, ReadOnlySpan<float> region, ReadOnlySpan<float> local,
                                     float heightAboveGround, WindParams p, WindTerms terms, Vector2 regionEddy = default, Vector2 localEddy = default)
    {
        var o = new WindSample { world = world, storm = storm };
        bool hasLocal = local.Length > 0;
        ReadOnlySpan<float> top = hasLocal ? local : region;
        float agl = Mathf.Max(0f, heightAboveGround);
        float kDrag = Mathf.Exp(-agl / p.influenceHeights.x), kLocal = Mathf.Exp(-agl / p.influenceHeights.y), kRegion = Mathf.Exp(-agl / p.influenceHeights.z);

        // --- terrain, layer by layer; "open" is the wind left by shelter, floored over both layers together
        float open = 1f;
        Vector2 r = Layer(world, region, p, terms, ref open) + regionEddy;   // the local terrain bends the region's live wind
        float openRegion = Mathf.Max(p.shelterFloor, open);
        o.region = r * openRegion;
        Vector2 near = r;
        if (hasLocal) near = Layer(r, local, p, terms, ref open);
        open = Mathf.Max(p.shelterFloor, open);
        near = CapSpeedUp(near, world.magnitude + regionEddy.magnitude, p.totalSpeedUp);
        near = (near + localEddy) * open;
        if (hasLocal && (terms & WindTerms.Shelter) != 0) near = Relief(near, local, open, p);
        o.shelter = 1f - open;

        // --- heat: sea breeze over the region, slope wind on the local ground; both drown in a strong wind
        float calm = near.magnitude / Mathf.Max(0.1f, p.heatFadeWind);
        calm = 1f / (1f + calm * calm);
        if ((terms & WindTerms.Coast) != 0)
        {
            float reach = Mathf.Exp(-Mathf.Abs(region[17]) / Mathf.Max(1f, p.coastRange));
            o.coast = new Vector2(region[18], region[19]) * (env.heating * reach * p.coastWind * calm);
        }
        var grad = new Vector2(top[14], top[15]);
        float steep = grad.magnitude;
        if ((terms & WindTerms.Slope) != 0 && steep > 1e-5f)
        {
            float heat = env.heating > 0f ? env.heating * top[22] : env.heating;   // shaded slopes heat less, all cool
            float land = Mathf.Clamp01(region[20] * 20f + 1f);
            o.slope = grad * (heat * land * Mathf.Clamp01(steep / 0.35f) / steep * p.slopeWind * calm);
        }

        // --- ground drag
        float rough = region[20];
        float drag = 1f;
        if ((terms & WindTerms.Roughness) != 0)
        {
            float onLand = Mathf.Lerp(p.groundWind.y, p.groundWind.z, Mathf.Clamp01(rough));
            drag = Mathf.Lerp(onLand, p.groundWind.x, Mathf.Clamp01(-rough));
        }
        o.roughness = rough;

        // --- height: local ground, then the region, then the world wind
        Vector2 h = Vector2.Lerp(world, o.region, kRegion);
        h = Vector2.Lerp(h, near, kLocal);
        h = h * Mathf.Lerp(1f, drag, kDrag) + (o.coast * kRegion + o.slope * kDrag);

        float up = 0f;
        if ((terms & WindTerms.Updraft) != 0)
        {
            up = Vector2.Dot(h, grad) * kRegion;
            up = p.maxUpdraft * (float)Math.Tanh(up / p.maxUpdraft);
        }
        o.velocity = new Vector3(h.x, up, h.y);

        if ((terms & WindTerms.Turbulence) != 0)
        {
            float edge = 4f * open * (1f - open);
            float speed = Mathf.Clamp01(h.magnitude / 14f);
            o.turbulence = Mathf.Clamp01(p.turbulenceStrength * (0.35f * speed + 0.35f * top[21] + 0.25f * edge + 0.35f * storm + 0.1f * Mathf.Clamp01(rough))) * Mathf.Lerp(0.3f, 1f, kLocal);
        }

        o.ground = top[16];
        float vs = Mathf.Sqrt(top[12] * top[12] + top[13] * top[13]);
        if (vs > 1e-4f)
        {
            float half = 0.5f * Mathf.Atan2(top[13], top[12]);
            o.valley = new Vector2(Mathf.Cos(half), Mathf.Sin(half)) * vs;
        }
        return o;
    }
}

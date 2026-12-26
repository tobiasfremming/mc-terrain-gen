using UnityEngine;

// Metals in plain numbers. Copper gives soonest and stretches most; what does not bend at all (cast iron) is a BreakMaterial and cracks.
[System.Serializable] public struct MetalStuff
{
    [Tooltip("MPa. From here on it stays bent.")] public float yield;
    [Tooltip("How much stronger it gets by being bent: 1 doubles it at a stretch of 0.3.")] public float hardens;
    [Tooltip("GPa. What springs back.")] public float stiff;
    [Tooltip("kg a cubic metre.")] public float density;
    [Tooltip("Stretch at which it tears: 0.25 is a quarter longer.")] [Range(0.01f, 1f)] public float bends;
    [Tooltip("Degrees C at which half of its strength is left.")] public float half;
    public Color tint, paint; [Range(0f, 1f)] public float rust;       // linear; paint.a 0: bare metal
    public MetalStuff(float yield, float hardens, float stiff, float density, float bends, Color tint, float rust, float half = 600f) { this.half = half; this.yield = yield; this.hardens = hardens; this.stiff = stiff; this.density = density; this.bends = bends; this.tint = tint; this.rust = rust; paint = default; }
    public MetalStuff Painted(Color c) { var s = this; c.a = 1f; s.paint = c; return s; }

    public static readonly MetalStuff WroughtIron = new MetalStuff(210f, 0.9f, 190f, 7750f, 0.30f, new Color(0.23f, 0.22f, 0.21f), 0.55f), Steel = new MetalStuff(260f, 1.1f, 205f, 7850f, 0.25f, new Color(0.36f, 0.36f, 0.37f), 0.25f), Copper = new MetalStuff(80f, 1.8f, 118f, 8900f, 0.45f, new Color(0.62f, 0.26f, 0.14f), 0f, 380f);

    // Share of its strength at so many degrees C: steel loses little up to 400, half at 600, nearly all by 850.
    public float Left(float hot) => 1f / (1f + Mathf.Exp((hot - half) / 75f));
    // The same against a load that stays: red hot metal creeps under a weight that it would stand for a moment.
    public float Creeps(float hot) { float t = Mathf.Clamp01((hot - half + 50f) / 170f); return Left(hot) * Mathf.Lerp(1f, 0.04f, t * t * (3f - 2f * t)); }

    // Pa, after it has been stretched by `strain` already. Close to where it tears it takes hardly more in one place: the rest of the bending goes to its neighbours.
    public float Holds(float strain) { float over = Mathf.Max(0f, strain - 0.8f * bends) / Mathf.Max(bends, 0.01f); return yield * 1e6f * (1f + hardens * Mathf.Min(strain / 0.3f, 1.5f) + 60f * over * over); }
}

public struct MetalHit { public Vector3 at, way; public float energy, radius, mass, room; }      // at, way (unit): in the thing's own axes; radius: of what struck, m; mass: of what struck, kg; room: m of free way behind the place (sheets)

// Small turns, on any thread.
static class MetalMath
{
    public static Quaternion Small(Vector3 w) { float a = w.magnitude; if (a < 1e-6f) return new Quaternion(0.5f * w.x, 0.5f * w.y, 0.5f * w.z, 1f); float s = Mathf.Sin(0.5f * a) / a; return new Quaternion(w.x * s, w.y * s, w.z * s, Mathf.Cos(0.5f * a)); }
    public static Quaternion FromTo(Vector3 a, Vector3 b) { a.Normalize(); b.Normalize(); float d = Vector3.Dot(a, b); if (d < -0.9999f) { Vector3 o = Vector3.Cross(a, Mathf.Abs(a.x) < 0.8f ? Vector3.right : Vector3.up).normalized; return new Quaternion(o.x, o.y, o.z, 0f); } Vector3 c = Vector3.Cross(a, b); return ItemMath.Unit(new Quaternion(c.x, c.y, c.z, 1f + d)); }
}

using UnityEngine;

// How burning wood changes its shape, shared by the trees (Scripts/Wood) and the loose wood (Scripts/Items). Shaders/Wood/BurnShape.hlsl has the same sums: change both.
// Bending: char takes less room than the wood it was, so a piece bends towards the side that has charred more, like a match (after Melek & Keyser 2007). Loss: the surface goes back
// as the wood is eaten, more where it is hottest (Pirk et al. 2017, 6.3). Only of what has burnt, never of time: it cannot jump. Plain sums: any thread, no allocation, no native call.
//   charred, gone 0..1 (gone: share of the wood)   radius m, unburnt   side: towards what heated it, in the piece's own axes, length 0..1   seed 0..1   s: m along the wood   a: rad round it
public static class BurnShape
{
    public const float MostBend = 2.8f;         // rad in one piece of wood
    public const float Through = 0.80f;         // gone: it breaks here
    static float Smooth(float a, float b, float x) { x = Mathf.Clamp01((x - a) / (b - a)); return x * x * (3f - 2f * x); }

    // Radius now / at first, the mean of a cross-section.
    public static float Mean(float gone) => Mathf.Sqrt(Mathf.Clamp01(1f - gone));
    // -1..1, closed round the wood
    static float Lumps(float s, float a, float seed) => 0.45f * Mathf.Sin(s * 23f + a + seed * 6.3f) + 0.33f * Mathf.Sin(s * 41f - 2f * a + seed * 11f) + 0.22f * Mathf.Sin(s * 67f + 3f * a + seed * 17f);
    // On top of the mean. facing: cosine between this place on the skin and side, times the length of side.
    public static float Uneven(float gone, float facing, float s, float a, float seed) { float g = Mathf.Clamp01(gone); return 1f - g * (2f - g) * (0.28f * Mathf.Max(facing, 0f) + 0.15f * (1f + Lumps(s, a, seed))); }
    // Ends burn round. end: m from the end.
    public static float End(float gone, float end, float radius) { float x = 1f - Mathf.Clamp01(end / (1.3f * Mathf.Max(radius, 1e-4f))); return 1f - Mathf.Clamp01(1.6f * gone) * (1f - Mathf.Sqrt(Mathf.Max(0f, 1f - x * x))); }
    // Long splits, 0..1; wide: half their width, rad. Only wood thicker than a thumb has them.
    public static float Split(float charred, float radius, float s, float a, float seed, float wide)
    {
        float most = 0f; for (int k = 0; k < 3; k++) { float d = a - (2.1f * k + seed * 6.2832f + 0.35f * Mathf.Sin(s * 9f + 2f * k)); d -= 6.2832f * Mathf.Floor(d / 6.2832f + 0.5f); most = Mathf.Max(most, Mathf.Clamp01(1f - Mathf.Abs(d) / wide) * Mathf.Clamp01(0.3f + 1.5f * Mathf.Sin(s * 7f + 3f * k + seed * 9f))); }
        return most * Smooth(0.35f, 1f, charred) * Smooth(0.015f, 0.035f, radius);
    }

    // How much of the thickness takes part: thin twigs char through, a log keeps a stiff heart.
    public static float Supple(float radius) { float r = radius / 0.011f; return 1f / (1f + r * r); }
    // 1/m, across the wood: the way it bends (the tangent turns towards it).
    public static Vector3 Bend(float charred, Vector3 side, float radius, float s, float seed)
    {
        float c = Mathf.Clamp01(charred), k = 0.045f / Mathf.Max(radius, 0.002f) * Supple(radius) * c * Mathf.Sqrt(c), w = 0.45f;
        return new Vector3(0.8f * side.x + w * Mathf.Sin(s * 9f + seed * 13f), 0f, 0.8f * side.z + w * Mathf.Sin(s * 7f + 2f + seed * 21f)) * k;
    }
    public static float Twist(float charred, float radius, float s, float seed) => 7f * Mathf.Clamp01(charred) * Supple(radius) * Mathf.Sin(s * 5f + seed * 29f);      // rad/m
    // 1/m, by its own weight where little is left.
    public static float Sag(float gone) => 1.2f * Smooth(0.35f, 0.9f, gone);

    // Leaves and blades: share of the size that is left, and how far they roll up, rad.
    public static void Leaf(float charred, float seed, out float size, out float curl) { float c = Mathf.Clamp01(1.5f * charred - 0.5f * seed); c = c * c * (3f - 2f * c); size = 1f - 0.45f * c; curl = c * (1.6f + 1.8f * seed); }
}

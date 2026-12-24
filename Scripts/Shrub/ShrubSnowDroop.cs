using UnityEngine;

// Snow droop (GPU trees plan 2026-12-23, Task 7k; agreed with the weather / wood session 2026-12-24).
// ONE formula for both sides: Shrub.shader bends undriven trees with the HLSL twin (Shaders/Compute/ShrubSnowDroop.hlsl),
// the wood tool's rods (WoodWorld) bend driven trees with this C# twin, so nothing jumps when a tree is woken.
// Pure and stateless; springing in / back out is the caller's job.
// Rules (frozen):
//  1. Angle is the bend of one segment RELATIVE TO ITS PARENT; children inherit the parent's turn, so bends add along a limb.
//  2. restDir is the segment's direction before any droop (pure, order-free).
//  3. Turn applies the accumulated bend and clamps at straight down - a limb never curls past vertical.
// Units: load kg per m2 of crown seen from above (already limited to what the plant holds), bends 0..1 (flexibility),
// radius / length in metres at the tree's real scale, angles in radians.
public static class ShrubSnowDroop
{
    // Visual strength: ~10x real wood on purpose so the droop reads (WOOD, beam theory: stiffness ~ r^3). Tune here only.
    public const float SnowDroopK = 1.5e-6f;
    // Stiffness floor radius (m): keeps thin twigs from hanging like ropes.
    public const float SnowDroopFloorRadius = 0.035f;
    // Per-segment smoothness cap (rad). The real limit is Turn's clamp at straight down.
    public const float SnowDroopMaxAngle = 1.2f;

    // Extra downward bend of one segment relative to its parent (rad, >= 0). Level 0 (the trunk) never droops.
    public static float Angle(float loadKgPerM2, float bends, float radiusM, float lengthM, int level, Vector3 restDir)
    {
        if (level <= 0) return 0f;
        float load = Mathf.Max(0f, loadKgPerM2), b = Mathf.Clamp01(bends), len = Mathf.Max(0f, lengthM);
        float r = Mathf.Max(0f, radiusM), f = SnowDroopFloorRadius;
        float m = restDir.sqrMagnitude;
        if (m < 1e-12f) return 0f;
        float y = restDir.y / Mathf.Sqrt(m);
        float flat = Mathf.Sqrt(Mathf.Max(0f, 1f - y * y));           // horizontal part of the unit restDir
        float a = SnowDroopK * load * b * len * flat / (r * r * r + f * f * f);
        return Mathf.Min(SnowDroopMaxAngle, a);
    }

    // The drooped direction: dirAfterParent (restDir carried by the parent's accumulated droop) rotated down by angle in
    // its own vertical plane, clamped at straight down. Vertical dir -> horizontal axis from restDir; both vertical -> no
    // turn. The segment's frame rotation is the shortest rotation dirAfterParent -> result.
    public static Vector3 Turn(Vector3 dirAfterParent, Vector3 restDir, float angle)
    {
        float m = dirAfterParent.sqrMagnitude;
        if (m < 1e-12f) return dirAfterParent;
        Vector3 d = dirAfterParent / Mathf.Sqrt(m);
        Vector2 h = new Vector2(d.x, d.z);
        if (h.sqrMagnitude < 1e-10f) h = new Vector2(restDir.x, restDir.z);
        if (h.sqrMagnitude < 1e-10f || angle <= 0f) return d;
        h.Normalize();
        float e = Mathf.Asin(Mathf.Clamp(d.y, -1f, 1f));                // elevation
        float e2 = Mathf.Max(e - angle, -0.5f * Mathf.PI);              // clamp at straight down
        float c = Mathf.Cos(e2), s = Mathf.Sin(e2);
        return new Vector3(h.x * c, s, h.y * c);
    }

    // Optional helper for shedding: the snow slides when the load passes what the plant holds.
    public static bool Slides(float loadKgPerM2, float holds) => loadKgPerM2 > holds;
}

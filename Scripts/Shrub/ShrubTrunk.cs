using UnityEngine;

// Trunk cross-sections (GPU trees plan 2026-12-23, Task 2): what makes a tree trunk "clearly not round" in the bark mesh.
// Per axis, ShrubBuild.SweepAxis builds one AxisSection (ShrubTrunk.For) and hands it to every EmitRing of the axis; a
// ring vertex at angle ang then sits at r x ovality x RadiusScale(...) instead of r x ovality.
//   ridges      n lobes around (bark ridges / fluting), depth a fraction of the radius; sharpness turns round ridges into
//               broad ridges between narrow grooves. Level 0 full depth, levels 1..ridgeMaxLevel half. Faded out where
//               the ring has too few sides to draw them (LobeFade), so a 4-sided far ring stays round, not aliased.
//   buttresses  root axes only: n broad root lobes ((1 + cos n ang) / 2)^2 that flare the trunk at the ground and die out over buttressHeightRadii base
//               radii (exp). Where the ring cannot draw the lobes they blend to their angular mean (the flare stays, as
//               an even one).
//   fork swell  the parent bulges where a lateral leaves it: a Gaussian along the axis per lateral, width
//               forkSwellLengthRadii x the child's radius, height forkSwell x child r / r.
// Everything defaults OFF (ShrubBuildSettings "Trunk sections"): an inactive section leaves EmitRing on its old
// arithmetic, so the hazel and the bramble build bit for bit as before (identity_digest.py).
internal static class ShrubTrunk
{
    internal struct AxisSection
    {
        public bool active;
        public int ridgeCount;
        public float ridgeDepth;        // fraction of the radius (level scaled)
        public float ridgeSharpness;    // 0 round ridges .. 1 sharp grooves
        public float ridgePhase;        // radians
        public int buttressCount;       // 0 = none (not a root axis, or off)
        public float buttressFlare;     // extra radius fraction at the ground
        public float buttressHeight;    // metres: buttressHeightRadii x the axis' base radius
        public float buttressPhase;
        public float forkSwell, forkSwellLengthRadii;
        public float[] forkAlong;       // metres from the axis start, one per lateral leaving the axis
        public float[] forkRadius;      // the lateral's start radius
    }

    // The settings ask for any trunk section at all (and the A/B switch ShrubBuild.TrunkSectionsEnabled is on).
    internal static bool Active(ShrubBuildSettings s) =>
        ShrubBuild.TrunkSectionsEnabled && s != null
        && ((s.ridgeDepth > 0f && Mathf.Max(s.ridgeCount.x, s.ridgeCount.y) > 0)
            || (s.buttressFlare > 0f && Mathf.Max(s.buttressCount.x, s.buttressCount.y) > 0)
            || s.forkSwell > 0f);

    internal static AxisSection For(ShrubBuildSettings s, int level, bool isRoot, float axisHash, float r0,
                                    float[] forkAlong, float[] forkRadius)
    {
        var a = new AxisSection();
        if (!Active(s)) return a;
        uint h = (uint)(axisHash * 16777216f);
        if (s.ridgeDepth > 0f && level <= s.ridgeMaxLevel)
        {
            a.ridgeCount = Pick(s.ridgeCount, Hash(h, 0x51D6u));
            a.ridgeDepth = s.ridgeDepth * (level == 0 ? 1f : 0.5f);
            a.ridgeSharpness = Mathf.Clamp01(s.ridgeSharpness);
            a.ridgePhase = Hash01(Hash(h, 0x51D7u)) * 2f * Mathf.PI;
            if (a.ridgeCount <= 0) a.ridgeDepth = 0f;
        }
        if (isRoot && s.buttressFlare > 0f)
        {
            a.buttressCount = Pick(s.buttressCount, Hash(h, 0xB077u));
            a.buttressFlare = a.buttressCount > 0 ? s.buttressFlare : 0f;
            a.buttressHeight = Mathf.Max(1e-4f, s.buttressHeightRadii * r0);
            a.buttressPhase = Hash01(Hash(h, 0xB078u)) * 2f * Mathf.PI;
        }
        if (s.forkSwell > 0f && forkAlong != null && forkAlong.Length > 0)
        {
            a.forkSwell = s.forkSwell;
            a.forkSwellLengthRadii = Mathf.Max(0.05f, s.forkSwellLengthRadii);
            a.forkAlong = forkAlong;
            a.forkRadius = forkRadius;
        }
        a.active = a.ridgeDepth > 0f || a.buttressFlare > 0f || a.forkSwell > 0f;
        return a;
    }

    // How much of an n-lobed pattern a ring of `sides` vertices can draw: 0 at sides <= 2n (Nyquist), 1 from 4n.
    internal static float LobeFade(int lobes, int sides) =>
        lobes <= 0 ? 0f : Mathf.Clamp01((sides - 2f * lobes) / (2f * lobes));

    // The radius multiplier at angle ang (radians from the ring's seam direction u) and alongFromStart metres from the
    // axis start; r = the ring's own radius (fork swell is relative to it). Never below 0.55.
    internal static float RadiusScale(in AxisSection a, float ang, float alongFromStart, float r, int sides)
    {
        float sc = 1f;
        if (a.ridgeDepth > 0f)
        {
            float d = a.ridgeDepth * LobeFade(a.ridgeCount, sides);
            if (d > 0f)
            {
                // w: 0 on a ridge crest, 1 in the groove; k > 1 narrows the groove and flattens the ridges between
                float w = 0.5f * (1f - Mathf.Cos(a.ridgeCount * (ang - a.ridgePhase)));
                float k = 1f + 3f * a.ridgeSharpness;
                sc *= 1f + d * (1f - 2f * Mathf.Pow(w, k));
            }
        }
        float add = 0f;
        if (a.buttressFlare > 0f)
        {
            // a broad, smooth lobe ((1 + cos) / 2)^2 = cos^4(half angle): harmonics up to 2n, so the low-side fade is on
            // 2n lobes; where the ring cannot draw them it blends to the angular mean 0.375 (an even flare)
            float c = 0.5f + 0.5f * Mathf.Cos(a.buttressCount * (ang - a.buttressPhase));
            float lobe = Mathf.Lerp(0.375f, c * c, LobeFade(2 * a.buttressCount, sides));
            add += a.buttressFlare * Mathf.Exp(-Mathf.Max(0f, alongFromStart) / a.buttressHeight) * lobe;
        }
        if (a.forkSwell > 0f)
        {
            float rr = Mathf.Max(r, 1e-5f);
            for (int i = 0; i < a.forkAlong.Length; i++)
            {
                float cr = a.forkRadius[i];
                float x = (alongFromStart - a.forkAlong[i]) / Mathf.Max(1e-5f, a.forkSwellLengthRadii * cr);
                if (x * x < 16f) add += a.forkSwell * (cr / rr) * Mathf.Exp(-x * x);
            }
        }
        return Mathf.Max(0.55f, sc * (1f + add));
    }

    static int Pick(Vector2Int range, uint h)
    {
        int lo = Mathf.Min(range.x, range.y), hi = Mathf.Max(range.x, range.y);
        return lo + Mathf.Min(hi - lo, (int)(Hash01(h) * (hi - lo + 1)));
    }

    static uint Hash(uint a, uint b)
    {
        uint h = a * 0x9E3779B1u ^ (b + 0x7F4A7C15u) * 0x85EBCA77u;
        h ^= h >> 15; h *= 0x2C1B3C6Du;
        h ^= h >> 12; h *= 0x297A2D39u;
        h ^= h >> 15;
        return h;
    }

    static float Hash01(uint h) => (h >> 8) * (1f / 16777216f);
}

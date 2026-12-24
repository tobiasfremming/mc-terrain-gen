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
//               forkSwellLengthRadii x the child's radius, height forkSwell x child r / r; laterals at one node
//               (a whorl) take the largest, never the sum.
//   split       stems (level 0) only, Task 3b: over [splitStart, splitEnd] of the axis length the section becomes k strands
//               (splitStrands) - petals of the rose |cos(k a / 2)| cut flat at the bottom into a thin web at the axis -
//               with depth e = splitDepth x a smoothstep in and out over 30 % of the span at each end:
//               scale = (1 + 0.35 e) x ((1 - e) + e (web + (1 - web) P)), P the petal profile (0 in the cleft, 1 on a
//               strand's crest). Applied after the 0.55 floor (the clefts go to the web); outside the span (e = 0) the
//               section is the no-split one bit for bit. Rings with fewer than 8 sides per strand blend the petals to
//               their own low-pass (mean + first harmonic: a plain k-flute, LobeFade), so LOD1 / LOD2 keep the mean
//               radius and never alias the clefts; stems get >= 8 sides per strand at LOD0 and 4 at LOD1 (SplitSides, up
//               to 48), LOD2 keeps its own (a round trunk at the mean radius).
//               Uneven strands (Task 3d, splitStrandVariation v > 0): cleft j sits at its even angle + 0.2 v x spacing x
//               (2 hash - 1) + a wander 0.15 v x spacing x n(along) (ShrubGnarl.RateNoise, wavelength gnarlTwistWavelength),
//               so strands differ in width (>= 1 - 0.7 v of the even one) and drift round the stem; a strand's petal runs
//               over its own angular span (P = Petal(sin(pi x)), x 0..1 between its clefts), and each cleft has its own
//               depth d_j in [1 - 0.65 v, 1]: P' = 1 - d (1 - P) on the half strand next to it, smoothstep-blended across the crest (a shallow cleft = two
//               strands fused along that seam). v = 0 is the even split above, bit for bit.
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
        public int splitStrands;        // split strands (Task 3b): 0 = none (not a stem, or off)
        public float splitDepth;        // 0..1
        public float splitPhase;        // radians: a strand's crest
        public float splitA0, splitA1;  // metres from the axis start: the span
        public float splitVariation;    // uneven strands (Task 3d): 0 = even
        public float[] splitCleft;      // per cleft: base angle (radians, sorted, phase included)
        public float[] splitCleftDepth; // per cleft: depth factor 1 - 0.65 v .. 1
        public uint splitHash;          // the wander streams
        public float splitHalfWave;     // metres per wander knot
        public float splitWeb;          // the web at the axis, x the scaled radius (SplitWeb; splitOpen thins it, Task 13)
        public bool splitStays;         // splitRejoin off (Task 13): no blend back at the span's end (it runs to the axis end)
        public ShrubOlive.Section olive;   // olive bosses, flutes, lumpy section (Task 13; inactive = none)
    }

    // the split's petal shape (stems, Task 3b): the cleft is cut flat at SplitCleft of the rose (about one LOD0 ring step
    // wide at 8 sides per strand, so a vertex always lies on the web), the web is SplitWeb x the scaled radius, and the
    // section swells by SplitSwell at full depth (the strands spread)
    const float SplitCleft = 0.2f, SplitWeb = 0.1f, SplitSwell = 0.35f, SplitBlend = 0.3f;
    internal const int SplitMaxSides = 48;
    // uneven strands: base cleft offset, wander (x the even spacing x variation), shallowest cleft (1 - this x variation)
    const float SplitJitter = 0.2f, SplitWander = 0.15f, SplitShallow = 0.65f;
    internal const float SplitNarrowest = 2f * (SplitJitter + SplitWander);   // the narrowest strand: 1 - this x variation
    // mean and first harmonic (cos k a) of the petal profile P(|cos(k a / 2)|): its low-pass, the plain flute
    static readonly float SplitMean, SplitHarm1;

    static ShrubTrunk()
    {
        const int N = 4096;
        double m = 0, h = 0;
        for (int i = 0; i < N; i++)
        {
            double x = (i + 0.5) * System.Math.PI / N;   // x = k a / 2 over one strand period
            double p = Petal((float)System.Math.Abs(System.Math.Cos(x)));
            m += p; h += p * System.Math.Cos(2.0 * x);
        }
        SplitMean = (float)(m / N);
        SplitHarm1 = (float)(2.0 * h / N);
    }

    static float Petal(float S) => Mathf.Max(0f, (S - SplitCleft) / (1f - SplitCleft));

    // The settings ask for any trunk section at all (and the A/B switch ShrubBuild.TrunkSectionsEnabled is on).
    internal static bool Active(ShrubBuildSettings s) =>
        ShrubBuild.TrunkSectionsEnabled && s != null
        && ((s.ridgeDepth > 0f && Mathf.Max(s.ridgeCount.x, s.ridgeCount.y) > 0)
            || (s.buttressFlare > 0f && Mathf.Max(s.buttressCount.x, s.buttressCount.y) > 0)
            || s.forkSwell > 0f || s.splitDepth > 0f || ShrubOlive.SectionActive(s));

    // axisLength: metres, the whole axis (the split span is a share of it). age: the tree's (ShrubOlive.Age; 1 = off).
    internal static AxisSection For(ShrubBuildSettings s, int level, bool isRoot, float axisHash, float r0,
                                    float[] forkAlong, float[] forkRadius, float axisLength, float age = 1f)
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
        if (s.splitDepth > 0f && level == 0)
        {
            float a0 = Mathf.Clamp01(Mathf.Min(s.splitStart, s.splitEnd)) * axisLength;
            float a1 = Mathf.Clamp01(Mathf.Max(s.splitStart, s.splitEnd)) * axisLength;
            if (!s.splitRejoin) a1 = axisLength + 1f;   // stays split: past the axis end, no blend back
            if (a1 - a0 > 1e-4f)
            {
                a.splitStrands = Mathf.Clamp(s.splitStrands, 2, 5);
                a.splitDepth = Mathf.Clamp01(s.splitDepth);
                if (ShrubOlive.AgeOn(s)) a.splitDepth *= ShrubOlive.YoungScale(s, age);
                a.splitWeb = SplitWeb * (1f - 0.8f * Mathf.Clamp01(s.splitOpen));
                a.splitStays = !s.splitRejoin;
                a.splitPhase = Hash01(Hash(h, 0x5A17u)) * 2f * Mathf.PI;
                a.splitA0 = a0; a.splitA1 = a1;
                float v = Mathf.Clamp01(s.splitStrandVariation);
                if (v > 0f)
                {
                    int k = a.splitStrands;
                    float sp = 2f * Mathf.PI / k;
                    a.splitVariation = v;
                    a.splitCleft = new float[k];
                    a.splitCleftDepth = new float[k];
                    a.splitHash = Hash(h, 0x5A18u);
                    a.splitHalfWave = 0.5f * Mathf.Max(0.05f, s.gnarlTwistWavelength);
                    // cleft depths on a ladder from full to the shallowest (1 - 0.65 v), turned by a random offset, so every
                    // seed has both a deep and a near-fused seam
                    float off = Hash01(Hash(a.splitHash, 0x1Fu));
                    for (int j = 0; j < k; j++)
                    {
                        // the even clefts lie half a strand off the crest at splitPhase (|cos(k psi / 2)| = 0)
                        a.splitCleft[j] = a.splitPhase + (j + 0.5f) * sp + SplitJitter * v * sp * (2f * Hash01(Hash(a.splitHash, 0x10u + (uint)j)) - 1f);
                        float q = Mathf.Repeat((j + 0.3f * Hash01(Hash(a.splitHash, 0x20u + (uint)j))) / k + off, 1f);
                        a.splitCleftDepth[j] = 1f - SplitShallow * v * q;
                    }
                }
            }
        }
        if (ShrubOlive.SectionActive(s)) a.olive = ShrubOlive.For(s, level, isRoot, Hash(h, 0x011Eu), r0, axisLength, age);
        a.active = a.ridgeDepth > 0f || a.buttressFlare > 0f || a.forkSwell > 0f || a.splitStrands > 0 || a.olive.active;
        return a;
    }

    // ring sides of a split axis: at least perStrand per strand (LOD0 8: the petals; LOD1 4: the full flute; capped at
    // SplitMaxSides); others, and perStrand 0, unchanged
    internal static int SplitSides(in AxisSection a, int sides, int perStrand) =>
        a.splitStrands > 0 && perStrand > 0 ? Mathf.Max(sides, Mathf.Min(SplitMaxSides, perStrand * a.splitStrands)) : sides;

    // the split depth e at alongFromStart metres: splitDepth inside the span, smoothstep in / out over SplitBlend of it
    // at each end, 0 outside
    internal static float SplitWeight(in AxisSection a, float alongFromStart)
    {
        if (a.splitStrands <= 0 || alongFromStart <= a.splitA0 || alongFromStart >= a.splitA1) return 0f;
        float bl = SplitBlend * (a.splitA1 - a.splitA0);
        float w = Smooth((alongFromStart - a.splitA0) / bl) * (a.splitStays ? 1f : Smooth((a.splitA1 - alongFromStart) / bl));
        return a.splitDepth * w;
    }

    // How cleft the wood at angle ang is, 0 (a strand's crest, or no split) .. 1 (the web at the bottom of a cleft at full
    // depth): e x (1 - P). The hook for the dry-wood / callus look in the clefts (Task 4 may read it for damage).
    internal static float SplitCleftAt(in AxisSection a, float ang, float alongFromStart)
    {
        float e = SplitWeight(in a, alongFromStart);
        if (e <= 0f) return 0f;
        if (a.splitVariation > 0f)
        {
            StrandAt(in a, ang, alongFromStart, out float x, out float d);
            return e * d * (1f - Petal(Mathf.Sin(Mathf.PI * x)));
        }
        return e * (1f - Petal(Mathf.Abs(Mathf.Cos(0.5f * a.splitStrands * (ang - a.splitPhase)))));
    }

    // Uneven strands: where ang lies within its strand (x 0 at the cleft below, 1 at the one above, going round) at
    // alongFromStart, and the depth factor of the nearer cleft.
    internal static void StrandAt(in AxisSection a, float ang, float alongFromStart, out float x, out float depth)
    {
        int k = a.splitStrands;
        float sp = 2f * Mathf.PI / k, wa = SplitWander * a.splitVariation * sp;
        // cleft angles now (base + wander), as offsets from cleft 0 in [0, 2 pi): sorted, gaps >= (1 - 0.7 v) sp
        float c0 = a.splitCleft[0] + wa * ShrubGnarl.RateNoise(Hash(a.splitHash, 0x30u), alongFromStart / a.splitHalfWave);
        float rel = Mathf.Repeat(ang - c0, 2f * Mathf.PI);
        float lo = 0f, hi = 2f * Mathf.PI; int jl = 0, jh = 0;
        for (int j = 1; j < k; j++)
        {
            float cj = a.splitCleft[j] + wa * ShrubGnarl.RateNoise(Hash(a.splitHash, 0x30u + (uint)j), alongFromStart / a.splitHalfWave) - c0;
            if (cj <= rel) { lo = cj; jl = j; }
            else { hi = cj; jh = j; break; }
        }
        x = Mathf.Clamp01((rel - lo) / Mathf.Max(1e-6f, hi - lo));
        // the near cleft's depth, blended across the crest (x 0.35 .. 0.65): at mid LODs the low-passed petal is < 1 at the
        // crest, so a hard switch there would step the radius
        float u = Mathf.Clamp01((x - 0.35f) / 0.3f);
        depth = Mathf.Lerp(a.splitCleftDepth[jl], a.splitCleftDepth[jh], u * u * (3f - 2f * u));
    }

    // the split's radius multiplier (1 at e = 0)
    static float SplitScale(in AxisSection a, float e, float ang, int sides, float alongFromStart)
    {
        int k = a.splitStrands;
        float full = Mathf.Clamp01((sides / (float)k - 4f) / 4f);
        float P;
        if (a.splitVariation > 0f)
        {
            // uneven strands: the petal over the strand's own span (cos(k psi) = -cos(2 pi x) there), each cleft its depth
            StrandAt(in a, ang, alongFromStart, out float x, out float d);
            P = Petal(Mathf.Sin(Mathf.PI * x));
            if (full < 1f) P = Mathf.Lerp(SplitMean - SplitHarm1 * LobeFade(k, sides) * Mathf.Cos(2f * Mathf.PI * x), P, full);
            P = 1f - d * (1f - P);
        }
        else
        {
            float psi = ang - a.splitPhase;
            P = Petal(Mathf.Abs(Mathf.Cos(0.5f * k * psi)));
            if (full < 1f)
                P = Mathf.Lerp(SplitMean + SplitHarm1 * LobeFade(k, sides) * Mathf.Cos(k * psi), P, full);
        }
        return (1f + SplitSwell * e) * ((1f - e) + e * (a.splitWeb + (1f - a.splitWeb) * P));
    }

    static float Smooth(float x)
    {
        x = Mathf.Clamp01(x);
        return x * x * (3f - 2f * x);
    }

    // How much of an n-lobed pattern a ring of `sides` vertices can draw: 0 at sides <= 2n (Nyquist), 1 from 4n.
    internal static float LobeFade(int lobes, int sides) =>
        lobes <= 0 ? 0f : Mathf.Clamp01((sides - 2f * lobes) / (2f * lobes));

    // The radius multiplier at angle ang (radians from the ring's seam direction u) and alongFromStart metres from the
    // axis start; r = the ring's own radius (fork swell is relative to it). Never below 0.55, except in a split's clefts.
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
            // look round 1 (2026-12-23): the largest lateral's bulge here, not their sum - a pine whorl of 4-6 limbs at one
            // node summed to a 1.6-2.3 x lump round the trunk ("a limp where the branches are"); one fork reads the same
            float rr = Mathf.Max(r, 1e-5f), swell = 0f;
            for (int i = 0; i < a.forkAlong.Length; i++)
            {
                float cr = a.forkRadius[i];
                float x = (alongFromStart - a.forkAlong[i]) / Mathf.Max(1e-5f, a.forkSwellLengthRadii * cr);
                if (x * x < 16f) swell = Mathf.Max(swell, (cr / rr) * Mathf.Exp(-x * x));
            }
            add += a.forkSwell * swell;
        }
        if (a.olive.active)
        {
            sc *= ShrubOlive.Scale(in a.olive, ang, alongFromStart, sides, out float bossAdd);   // Task 13
            add += bossAdd;
        }
        float scale = Mathf.Max(0.55f, sc * (1f + add));
        if (a.splitStrands > 0)
        {
            float e = SplitWeight(in a, alongFromStart);
            if (e > 0f) scale *= SplitScale(in a, e, ang, sides, alongFromStart);   // after the floor: the clefts reach the web
        }
        return scale;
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

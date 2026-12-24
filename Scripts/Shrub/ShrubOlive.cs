using UnityEngine;

// Olive deformers (GPU trees plan 2026-12-23, Task 13): what an old olive has that the pine machinery does not - the
// swollen base, deep spiral fluting with rope-like cords, a lumpy section that is never round, and an age that sweeps one
// species from a slim orchard tree to a monument. Two halves:
//   section  (ShrubTrunk, rest rings; the gnarl twist then spirals them with the wood, every LOD evaluates the same
//            function and fades what its ring sides cannot draw)
//     bosses   root stems: bossCount irregular lobes ("ovoli", basal burls) round the root collar and the lower trunk,
//              each a cos^2 bump in angle x along, height bossFlare x (0.4..1) x age of the radius; below its centre a
//              lobe reaches down to the ground (it merges into the root flare). Where a ring cannot draw a lobe (half
//              width < 2 ring steps) it blends to its angular mean (the swelling stays, as an even one).
//     flutes   levels <= fluteMaxLevel: fluteCount deep grooves (cos^2, half width fluteWidth x the spacing) with rounded
//              cords between them: radius x 1 + D (0.25 - 1.25 G), D = fluteDepth x age (limbs half), G the groove profile
//              (per groove its own depth 1 - 0.6 v .. 1 and angle jitter, wandering along with ShrubGnarl.RateNoise), fading
//              out over the top 30 % of fluteHeight x the axis length. LOD fade like the bosses (to the mean groove).
//     lumps    levels <= 1: sectionLumps x age x (harmonics 2, 3, 4 of random size), each phase drifting along the axis
//              (half a lobe period per sectionLumpWavelength metres at most), LobeFade per harmonic: a section that is
//              never round and changes shape up the trunk.
//   age      ageRadius (x, y): the longest root axis' base radius at which the tree counts as young (age 0) .. ancient (1),
//            smoothstep between. Age scales every olive deformer, and with ageYoungGnarl < 1 also the old machinery on
//            the youngest trees: twist rate, gnarl noise, knots / scars and the split keep ageYoungGnarl of their
//            strength at age 0 (smooth grey young bark, light twist). ageRadius (0, 0) = age 1 everywhere (off).
//   features (ShrubGnarl kinds 7 / 8, on the swept mesh; dry wood in UV1.w, ShrubDamage's contract)
//     prune bosses  pruneBossesPerMetre x age on axes of level <= pruneMaxLevel: stubby swollen knobs (a flat-topped
//                   cos^2 dome, pruneBossHeight radii) where an old limb was cut; the flat top is dry wood (d 1), its
//                   rim the callus.
//     cavities      a root stem gets cavitiesPerTree hollows with chance cavityChance x age: a deep basin (cavityDepth
//                   radii, steep walls, never closer than 0.15 r to the axis and never past a lateral's guard) with a
//                   rolled callus lip; the inside is dry (rotten heart) wood.
// Everything defaults OFF (ShrubBuildSettings "Olive deformers"): no section field is built, no feature is added, so
// hazel, bramble, oaks and pines build bit for bit as before (identity_digest.py).
internal static class ShrubOlive
{
    internal struct Section
    {
        public bool active;
        public int bossCount;
        public float[] bossAng, bossAlong, bossHalfA, bossHalfL, bossH;
        public int fluteCount;
        public float[] fluteAng, fluteDep;
        public float fluteHalf, fluteD, fluteTop;
        public uint fluteHash;
        public float fluteWander, halfWave;
        public float lumpAmp;
        public float[] lumpA, lumpPh;
        public uint lumpHash;
        public float lumpHalfWave;
    }

    const float CordLift = 0.25f;     // the cords between grooves stand this x D proud
    const float FluteFade = 0.3f;     // share of the flute height over which the flutes fade out at the top

    internal static bool AgeOn(ShrubBuildSettings s) => s != null && s.ageRadius.y > s.ageRadius.x && s.ageRadius.y > 0f;

    internal static bool SectionActive(ShrubBuildSettings s) =>
        s != null && ((s.bossFlare > 0f && Mathf.Max(s.bossCount.x, s.bossCount.y) > 0)
                      || (s.fluteDepth > 0f && Mathf.Max(s.fluteCount.x, s.fluteCount.y) > 0) || s.sectionLumps > 0f);

    internal static bool FeaturesActive(ShrubBuildSettings s) =>
        s != null && (s.pruneBossesPerMetre > 0f || s.cavityChance > 0f);

    // the tree's age 0 (young) .. 1 (ancient) from its longest root axis' base radius; 1 with ageRadius off
    internal static float Age(ShrubBuildSettings s, ShrubSegment[] segs)
    {
        if (!AgeOn(s) || segs == null) return 1f;
        // fix round 1: the base radius of the LONGEST root axis (the young tree's stem, an old tree's longest strand = a
        // scaffold lead), which grows smoothly with the grammar's age; not the thickest root stem, which on old trees
        // is the stool (a short wide cone that appears at a >= STA and would make a step in the age sweep)
        int n = segs.Length;
        var len = new float[n];
        for (int i = 0; i < n; i++)
        {
            int a = segs[i].axisStart;
            if (a >= 0 && a < n) len[a] += segs[i].pivotLength.w;
        }
        float best = -1f, r = 0f;
        for (int i = 0; i < n; i++)
            if (segs[i].level == 0 && segs[i].parent < 0 && segs[i].axisStart == i && len[i] > best) { best = len[i]; r = segs[i].axisRadius0.w; }
        return Smooth((r - s.ageRadius.x) / (s.ageRadius.y - s.ageRadius.x));
    }

    // the share of twist / noise / knots / split a tree of this age keeps (1 with ageRadius off)
    internal static float YoungScale(ShrubBuildSettings s, float age) =>
        AgeOn(s) ? Mathf.Lerp(Mathf.Clamp01(s.ageYoungGnarl), 1f, Mathf.Clamp01(age)) : 1f;

    internal static Section For(ShrubBuildSettings s, int level, bool isRoot, uint h, float r0, float axisLength, float age)
    {
        var o = new Section();
        if (!SectionActive(s)) return o;
        age = Mathf.Clamp01(age);
        if (isRoot && s.bossFlare > 0f && age > 0f)
        {
            int n = Pick(s.bossCount, Hash(h, 0xB055u));
            if (n > 0)
            {
                o.bossCount = n;
                o.bossAng = new float[n]; o.bossAlong = new float[n]; o.bossHalfA = new float[n]; o.bossHalfL = new float[n]; o.bossH = new float[n];
                float H = Mathf.Max(1e-3f, s.bossHeightRadii * r0);
                float lo = Mathf.Min(s.bossSize.x, s.bossSize.y), hi = Mathf.Max(s.bossSize.x, s.bossSize.y);
                float ph = Hash01(Hash(h, 0xB056u)) * 2f * Mathf.PI;
                for (int j = 0; j < n; j++)
                {
                    uint q = Hash(h, 0xB100u + (uint)j);
                    // spread round the stem (not two lobes on one side), most of them low
                    o.bossAng[j] = ph + (j + 0.7f * (Hash01(Hash(q, 1u)) - 0.5f)) * 2f * Mathf.PI / n;
                    float u = Hash01(Hash(q, 2u));
                    o.bossAlong[j] = H * u * u;
                    o.bossHalfL[j] = H * (0.35f + 0.35f * Hash01(Hash(q, 3u)));
                    o.bossHalfA[j] = Mathf.Lerp(lo, hi, Hash01(Hash(q, 4u)));
                    o.bossH[j] = s.bossFlare * age * (0.4f + 0.6f * Hash01(Hash(q, 5u)));
                }
            }
        }
        if (s.fluteDepth > 0f && level <= s.fluteMaxLevel && age > 0f)
        {
            int n = Pick(s.fluteCount, Hash(h, 0xF107u));
            if (n > 0)
            {
                float v = Mathf.Clamp01(s.fluteVariation), sp = 2f * Mathf.PI / n;
                o.fluteCount = n;
                o.fluteAng = new float[n]; o.fluteDep = new float[n];
                o.fluteHash = Hash(h, 0xF108u);
                float ph = Hash01(Hash(h, 0xF109u)) * 2f * Mathf.PI;
                for (int j = 0; j < n; j++)
                {
                    o.fluteAng[j] = ph + (j + 0.25f * v * (2f * Hash01(Hash(o.fluteHash, 0x10u + (uint)j)) - 1f)) * sp;
                    o.fluteDep[j] = 1f - 0.6f * v * Hash01(Hash(o.fluteHash, 0x20u + (uint)j));
                }
                o.fluteHalf = Mathf.Clamp(s.fluteWidth, 0.1f, 0.5f) * sp;
                o.fluteD = Mathf.Min(0.45f, s.fluteDepth) * age * (level == 0 ? 1f : 0.5f);
                o.fluteTop = Mathf.Max(1e-3f, Mathf.Clamp01(s.fluteHeight) * axisLength);
                o.fluteWander = 0.15f * v * sp;
                o.halfWave = 0.5f * Mathf.Max(0.05f, s.gnarlTwistWavelength);
            }
        }
        if (s.sectionLumps > 0f && level <= 1 && age > 0f)
        {
            o.lumpAmp = Mathf.Min(0.3f, s.sectionLumps) * age * (level == 0 ? 1f : 0.6f);
            o.lumpA = new float[3]; o.lumpPh = new float[3];
            o.lumpHash = Hash(h, 0x1A70u);
            for (int k = 0; k < 3; k++)
            {
                o.lumpA[k] = (0.35f + 0.65f * Hash01(Hash(o.lumpHash, 0x10u + (uint)k))) / (1f + 0.5f * k);
                o.lumpPh[k] = Hash01(Hash(o.lumpHash, 0x20u + (uint)k)) * 2f * Mathf.PI;
            }
            o.lumpHalfWave = 0.5f * Mathf.Max(0.1f, s.sectionLumpWavelength);
        }
        o.active = o.bossCount > 0 || o.fluteCount > 0 || o.lumpAmp > 0f;
        return o;
    }

    // The section's radius multiplier at angle ang (radians from the ring's seam) and alongFromStart metres up the axis.
    // add: the bosses' extra radius fraction (summed with the buttresses, before the 0.55 floor).
    internal static float Scale(in Section o, float ang, float along, int sides, out float add)
    {
        add = 0f;
        float sc = 1f;
        float step = 2f * Mathf.PI / Mathf.Max(3, sides);
        if (o.bossCount > 0)
            for (int j = 0; j < o.bossCount; j++)
            {
                float dl = along - o.bossAlong[j];
                // below the centre the lobe reaches the ground (it merges into the flare)
                float xl = dl >= 0f ? dl / o.bossHalfL[j] : -dl / (o.bossAlong[j] + o.bossHalfL[j]);
                if (xl >= 1f) continue;
                float fl = Cos2(xl);
                float q = Mathf.Clamp01(o.bossHalfA[j] / step - 1f);   // full from 2 ring steps of half width
                float da = Mathf.Abs(Wrap(ang - o.bossAng[j]));
                float lobe = Mathf.Lerp(o.bossHalfA[j] / (2f * Mathf.PI), Cos2(da / o.bossHalfA[j]), q);
                add += o.bossH[j] * fl * lobe;
            }
        if (o.fluteCount > 0 && o.fluteD > 0f)
        {
            float top = o.fluteTop;
            float fade = along <= top * (1f - FluteFade) ? 1f : Cos2(Mathf.Clamp01((along - top * (1f - FluteFade)) / (top * FluteFade)));
            if (fade > 0f)
            {
                float G = 0f, mean = 0f;
                for (int j = 0; j < o.fluteCount; j++)
                {
                    float cj = o.fluteAng[j] + o.fluteWander * ShrubGnarl.RateNoise(Hash(o.fluteHash, 0x30u + (uint)j), along / o.halfWave);
                    float da = Mathf.Abs(Wrap(ang - cj));
                    G = Mathf.Max(G, o.fluteDep[j] * Cos2(da / o.fluteHalf));
                    mean += o.fluteDep[j];
                }
                mean *= o.fluteHalf / (2f * Mathf.PI);
                float q = Mathf.Clamp01(o.fluteHalf / step - 1f);
                G = Mathf.Lerp(mean, G, q);
                sc *= 1f + o.fluteD * fade * (CordLift - (1f + CordLift) * G);
            }
        }
        if (o.lumpAmp > 0f)
        {
            float m = 0f;
            for (int k = 0; k < 3; k++)
            {
                int hh = k + 2;
                float drift = Mathf.PI / hh * ShrubGnarl.RateNoise(Hash(o.lumpHash, 0x30u + (uint)k), along / o.lumpHalfWave);
                m += o.lumpA[k] * ShrubTrunk.LobeFade(hh, sides) * Mathf.Cos(hh * (ang - o.lumpPh[k] - drift));
            }
            sc *= 1f + o.lumpAmp * m;
        }
        return sc;
    }

    // The most lobes the olive section puts on a ring (ShrubGnarl.Lobes: the twist's ring density). 0 = none.
    internal static int Lobes(ShrubBuildSettings s, int level, bool isRoot)
    {
        if (!SectionActive(s)) return 0;
        int L = 0;
        if (s.sectionLumps > 0f && level <= 1) L = 4;
        if (s.fluteDepth > 0f && level <= s.fluteMaxLevel)
            L = Mathf.Max(L, Mathf.CeilToInt(Mathf.Max(s.fluteCount.x, s.fluteCount.y) / (2f * Mathf.Clamp(s.fluteWidth, 0.1f, 0.5f))));
        if (isRoot && s.bossFlare > 0f)
            L = Mathf.Max(L, Mathf.CeilToInt(Mathf.PI / (2f * Mathf.Max(0.05f, Mathf.Min(s.bossSize.x, s.bossSize.y)))));
        return L;
    }

    // the largest radius factor of a root ring the section can make (ShrubBuild.RootRingBound)
    internal static float RootBound(ShrubBuildSettings s)
    {
        if (!SectionActive(s)) return 1f;
        return (1f + Mathf.Max(0f, s.bossFlare)) * (1f + CordLift * Mathf.Min(0.45f, Mathf.Max(0f, s.fluteDepth)))
             * (1f + 1.6f * Mathf.Min(0.3f, Mathf.Max(0f, s.sectionLumps)));
    }

    // ---- gnarl features (ShrubGnarl kinds 7 prune boss, 8 cavity) ----------------------------------------------

    internal const int KindPrune = 7, KindCavity = 8;   // 4-6 are Task 7i's pruned sites (open knot, healed scar, burl)
    // look round 4: the UV1.w mark of a dark hole (a cavity's floor, a knot hole's socket): inside the bark shader's callus
    // crease band (0.36 .. 0.5 with the bark height's +-0.15), so it is drawn as the dark crease (callusDarken), not dry wood
    internal const float DarkMark = 0.40f;

    // prune boss: a flat-topped dome (the cut face) at distance d (0 centre .. 1 edge)
    internal static float PruneProfile(float d) => Mathf.Min(1f, 1.6f * Cos2(d));

    // cavity: the basin's depth share (1 inside 0.35, 0 from 0.85: steep walls) and the callus lip (+, round 0.85)
    internal static float CavityBasin(float d) => 1f - Smooth((d - 0.35f) / 0.5f);
    internal static float CavityLip(float d) => 0.15f * Cos2(Mathf.Abs(d - 0.88f) / 0.12f);

    // dry wood (UV1.w) of a feature at distance d: the cut face of a prune boss, the inside of a cavity (round 4: its deep
    // floor dark, DarkMark - the hole reads dark, its walls rotten tan); their rims the callus (0.15 .. 0.5)
    internal static float Dry(int kind, float d)
    {
        if (kind == KindPrune) return d < 0.36f ? 1f : d < 0.5f ? 0.3f : 0f;
        if (kind == KindCavity) return d < 0.4f ? DarkMark : d < 0.72f ? 1f : d < 0.95f ? 0.3f : 0f;
        return 0f;
    }

    static float Wrap(float a) => Mathf.Repeat(a + Mathf.PI, 2f * Mathf.PI) - Mathf.PI;

    internal static float Cos2(float x)
    {
        if (x >= 1f) return 0f;
        float c = Mathf.Cos(0.5f * Mathf.PI * x);
        return c * c;
    }

    static float Smooth(float x)
    {
        x = Mathf.Clamp01(x);
        return x * x * (3f - 2f * x);
    }

    static int Pick(Vector2Int range, uint h)
    {
        int lo = Mathf.Min(range.x, range.y), hi = Mathf.Max(range.x, range.y);
        return lo + Mathf.Min(hi - lo, (int)(Hash01(h) * (hi - lo + 1)));
    }

    internal static uint Hash(uint a, uint b)
    {
        uint h = a * 0x9E3779B1u ^ (b + 0x7F4A7C15u) * 0x85EBCA77u;
        h ^= h >> 15; h *= 0x2C1B3C6Du;
        h ^= h >> 12; h *= 0x297A2D39u;
        h ^= h >> 15;
        return h;
    }

    internal static float Hash01(uint h) => (h >> 8) * (1f / 16777216f);
}

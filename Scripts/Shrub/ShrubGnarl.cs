using System.Collections.Generic;
using UnityEngine;

// Gnarl deformers (GPU trees plan 2026-12-23, Task 3): what makes old wood read as wood - spiral grain, burly lumps, knots
// and scars, and the cords (sinews) that run down a trunk from under each big limb. They act on the SWEPT bark mesh (after
// the trunk sections of ShrubTrunk), each LOD with the same Field: every vertex from its rest position, its UV1 (segment
// id, t) and the segment table, ring vertices also from their own ring (the twist resamples it), so the three bark LODs
// carry the same shape and nothing else of the build moves (segments, tubes, leaves, parts).
//
// Per vertex of a deformed segment (levels <= gnarlMaxLevel, grammar levels only, base radius >= gnarlMinRadius):
//   centre   the vertex's ring centre and direction T on the swept centreline (the Hermite of SweepAxis, or the segment
//            line for an axis swept straight at that LOD: whichever plane the vertex lies in), rest radial = p - centre
//            off T, rest angle a in the segment's frame (its seam side vector, made perpendicular to T).
//   twist    the wood at pre-twist angle b shows at b + theta; theta = -2 pi x (turns from here to the end of the
//            deformed run), turns = integral of rate x ramp(r) along the axis, rate = gnarlTwistTurnsPerMetre x (1 +
//            gnarlTwistJitter x (hash - 0.5)) per axis, x (1 + 1.25 gnarlTwistVariation n(along)) with variation on
//            (Task 3d: n = RateNoise, a smooth 1D noise of alternating swings of random size and spacing; every
//            integral - twist, grain shift, ring counts, helix - takes the varying rate). 0 at the run's end: the first untouched segment meets an
//            unturned ring, nothing unwinds; thin ends turn slower. A ring is twisted by RESAMPLING, not by turning its
//            vertices: each slot keeps its rest direction (rings never shear or pinch at any rate or ring spacing; U and
//            tangents stay put) and takes the rest radius / UV1.w of the wood at (slot angle - theta), the radius
//            resampled trigonometrically (every harmonic the ring holds keeps its amplitude). With twist on, SweepAxis
//            adds rings (TwistRings, up to 2 x the LOD's cap) so the wood turns < ~0.9 x half a lobe period (ridges,
//            buttresses, ovality; split strands count twice their number) between rings.
//   bark     gnarlTwistBark (0..1) of the twist moves the texture with the wood (Task 3b): a ring slot's UV0.x = the rest
//            U of the wood the twist brings there (U interpolated between the rest slots), its whole shift being the
//            grain shift GrainShiftAt (turns integrated against the rest girth 2 pi r: a material line advances by
//            rate x 2 pi r per metre, and a taper or flare does not tilt the texture); the seam vertex stays slot 0 +
//            girth, UV0.y / .z stay; a counter-twisted axis runs U the other way (girth - U, tangents flipped) so every
//            ring's low end stays >= 0, where Shrub.shader's girth seam blend works; UV0.w = the ring's low-end U (the
//            seam coordinate U - UV0.w spans [0, girth]: the hook for Task 6), tangents turn by the helix angle
//            (atan(gnarlTwistBark x rate x ramp x 2 pi r)) so the normal map's grain follows. 0 = UV0 untouched.
//   push     along the slot's radial: strength x (r x gnarl noise + knots + sinew) of that wood, soft-clamped to
//            [-0.45, +0.6] x r (identity to 3/4 of either limit; r = the segment's base radius at t), then raised by the
//            lateral guards: around each sprout's sunk start (all the way round the parent, a window along it) the bark
//            stays >= 1.25 x the sunk centre's distance from the axis, whatever hollows, scars or rest ridges do.
//            strength = lerp(1, gnarlTopFactor, y / (gnarlLowHeightFraction x plant height)) x (r / max r0)^gnarlRadiusExponent
//            x (1 on stems, gnarlLimbFactor above) x a fade from gnarlMinRadius to twice it.
//   noise    2-octave gradient fBm in trunk space (cos a, sin a) x radius / wavelength around, grain coordinate (metres
//            along / local radius, integrated) / wavelength along (2 x around: lumps run along the grain like cords),
//            domain-warped by a second noise x gnarlWarp; bulges 1 x, hollows gnarlHollows x (burls .. deep fluting).
//   knots    rounded bumps cos^2(pi/2 d) in (angle, along) distance / size: random spots (knotsPerMetre, knotSunkenShare
//            of them with a sunken centre inside a rim), scars (knotScarsPerMetre, always sunken, long along the grain),
//            and a swelling at each lateral's base (knotBranchBase x the lateral's radius, longer below the branch).
//   sinew    for each lateral with r child / r parent >= sinewMinChildRatio a cord from under it down the parent over
//            sinewLengthRadii x r parent (on a stem: all the way into the root flare, widening), width sinewWidthRadii x
//            r child, height sinew x r child, fading out.
// Sampling rule (like ShrubTrunk.LobeFade): a feature's half-width is at least 2 LOD0 ring steps around and along (and
// a noise wavelength at least 4), so LOD0 draws what LOD1 / LOD2 sample instead of aliasing it.
// Normals are rebuilt from the deformed triangles (area-weighted, ring seam pairs summed), tangents = the rest around-ring
// direction (non-ring vertices: turned with them) made perpendicular to the normal. Everything defaults OFF
// (ShrubBuildSettings "Gnarl deformers"): ShrubBuild skips the pass, so the hazel and the bramble build bit for bit as
// before (identity_digest.py).
internal static class ShrubGnarl
{
    const float PushMin = -0.45f, PushMax = 0.6f;  // x the local radius (lateral sunk starts: the guards, not this floor)
    const float ClampKnee = 0.75f;                 // the soft clamp is the identity up to this share of either limit
    const float GrainStretch = 2f;                 // noise wavelength along the grain = this x around
    const float MinSteps = 2f;                     // a feature half-width >= this x the LOD0 ring step

    internal struct Feature
    {
        public int kind;            // 0 raised bump, 1 sunken knot (rim + hollow), 2 cord, 3 lateral guard (push floor),
                                    // Task 7i pruned sites: 4 open knot (lip + sunken dry core), 5 healed scar (rolled lip,
                                    // dimple), 6 burl (lumpy dome; widen / tail = its two lump phases); Task 13 olive: 7 prune
                                    // boss, 8 cavity (ShrubOlive.KindPrune / KindCavity)
        public float along;         // metres from the stool (the vertex's along coordinate) of its centre / top
        public float angle;         // pre-twist angle (radians, the segment frame)
        public float halfAround;    // radians
        public float halfUp, halfDown;   // metres along (bump: above / below the centre; cord: fade-in above, length below)
        public float height;        // metres (negative never: sunken knots carry their hollow in the profile)
        public float widen;         // cord: half-width grows by (1 + widen x fraction down); guard: flat half-angle (radians)
        public float tail;          // cord: 0 fades to nothing over its length, > 0 keeps (1 - tail) at the end (stems)
    }

    internal struct Field
    {
        public bool active;
        public bool knotMarks;          // Task 7i: pruned open knots / healed scars write UV1.w marks (dry core, lip)
        public float knotHole;          // olive round 4: knotHoleDepth (open knots sink a dark socket; 0 = off)
        public bool[] on;               // per segment: deformed
        public Vector3[] tan0, tan1;    // per segment: SweepAxis' Hermite node tangents (unit) at t = 0 / 1
        public float[] w0;              // per segment: grain coordinate (radii, integrated along the axis) at its pivot
        public float[] axisAlong0;      // per segment: along (m) of its axis' start
        public float[] rate;            // per segment: its axis' twist, turns per metre (x ramp(r) along the wood)
        public float[] twistEnd;        // per segment: turns of twist from its end (t = 1) to the end of its deformed run
        public float[] shiftEnd;        // per segment: the bark's grain shift (metres, integral of 2 pi r d turns) from its end to the run's end
        public Vector3[] offset;        // per segment: its axis' noise offset
        public float[] nAround, nAlong; // per segment: its axis' noise wavelengths (radii)
        public int[] featStart, featCount;   // per segment: its axis' features
        public Feature[] feats;
        public float noise, warp, lowHeight, topFactor, minR, maxR0, limbFactor, radiusExp, hollows;
        public float bark;              // gnarlTwistBark: share of the twist the bark texture follows
        // irregular twist (Task 3d; variation 0 = the even rate, every expression below as before)
        public float variation;         // gnarlTwistVariation
        public float halfWave;          // metres: gnarlTwistWavelength / 2 (one noise knot)
        public uint[] axisHash;         // per segment: its axis' hash (the rate noise stream)
        public float[] lift;            // per segment x LiftSamples: the grain-shift lift (metres; a brief reversal would dip U below 0)
        public bool olive;              // Task 13: prune bosses / cavities present (kinds 7 / 8; dry wood marks)
    }

    // The settings ask for any gnarl at all (and the A/B switch ShrubBuild.GnarlEnabled is on). A split (ShrubTrunk,
    // Task 3b) counts: its clefts reach the web near the axis, where a lateral's sunk start would show without the
    // lateral guards; with nothing else on, only the bark a guard lifts moves.
    internal static bool Active(ShrubBuildSettings s) =>
        ShrubBuild.GnarlEnabled && s != null
        && (s.gnarlTwistTurnsPerMetre != 0f || s.gnarlNoise > 0f || s.knotsPerMetre > 0f || s.knotScarsPerMetre > 0f
            || s.knotBranchBase > 0f || s.sinew > 0f || s.splitDepth > 0f || ShrubOlive.FeaturesActive(s) || s.prunedKnotChance > 0f);

    // segs: the sorted segment table after the LOD0 sweep (side vectors written); cont[i] = i's continuation (-1 none).
    internal static Field Prepare(ShrubSegment[] segs, int[] cont, ShrubBuildSettings s, uint seed)
    {
        var f = new Field();
        if (!Active(s) || segs == null || segs.Length == 0) return f;
        int n = segs.Length;
        f.active = true;
        f.on = new bool[n];
        f.tan0 = new Vector3[n]; f.tan1 = new Vector3[n];
        f.w0 = new float[n]; f.axisAlong0 = new float[n]; f.rate = new float[n]; f.twistEnd = new float[n]; f.shiftEnd = new float[n];
        f.offset = new Vector3[n]; f.nAround = new float[n]; f.nAlong = new float[n];
        f.featStart = new int[n]; f.featCount = new int[n];
        f.noise = Mathf.Max(0f, s.gnarlNoise);
        // Task 13: the tree's age (olive; 1 with ageRadius off) and the share of twist / noise / knots a young tree keeps
        bool ageOn = ShrubOlive.AgeOn(s);
        float age = ageOn ? ShrubOlive.Age(s, segs) : 1f, young = ShrubOlive.YoungScale(s, age);
        if (ageOn) f.noise *= young;
        f.knotMarks = s.prunedKnotChance > 0f;
        f.knotHole = s.prunedKnotChance > 0f ? Mathf.Max(0f, s.knotHoleDepth) : 0f;
        f.warp = Mathf.Clamp01(s.gnarlWarp);
        float plantH = 1e-3f;
        for (int i = 0; i < segs.Length; i++) plantH = Mathf.Max(plantH, Mathf.Max(segs[i].pivotLength.y, segs[i].End.y));
        f.lowHeight = Mathf.Max(1e-3f, Mathf.Clamp01(s.gnarlLowHeightFraction) * plantH);   // metres (a share of this plant's height)
        f.topFactor = s.gnarlTopFactor;
        f.limbFactor = Mathf.Max(0f, s.gnarlLimbFactor);
        f.radiusExp = Mathf.Max(0f, s.gnarlRadiusExponent);
        f.hollows = Mathf.Clamp01(s.gnarlHollows);
        f.minR = Mathf.Max(0f, s.gnarlMinRadius);
        f.bark = Mathf.Clamp01(s.gnarlTwistBark);
        f.variation = Mathf.Clamp01(s.gnarlTwistVariation);
        f.halfWave = 0.5f * Mathf.Max(0.05f, s.gnarlTwistWavelength);
        if (f.variation > 0f) { f.axisHash = new uint[n]; f.lift = new float[n * LiftSamples]; }
        f.maxR0 = 1e-6f;
        for (int i = 0; i < n; i++) f.maxR0 = Mathf.Max(f.maxR0, segs[i].axisRadius0.w);

        var prev = new int[n];
        for (int i = 0; i < n; i++) prev[i] = -1;
        for (int i = 0; i < n; i++) if (cont != null && cont[i] >= 0 && cont[i] < n) prev[cont[i]] = i;
        // node tangents exactly as SweepAxis: the mean of the two adjacent directions inside an axis, the own one at its ends
        for (int i = 0; i < n; i++)
        {
            Vector3 ax = segs[i].axisRadius0;
            f.tan0[i] = NodeTangent(prev[i] >= 0 ? (Vector3)segs[prev[i]].axisRadius0 : ax, ax);
            int nx = cont != null ? cont[i] : -1;
            f.tan1[i] = nx >= 0 ? NodeTangent(ax, segs[nx].axisRadius0) : NodeTangent(ax, ax);
        }

        int maxLevel = Mathf.Min(s.gnarlMaxLevel, 2);   // levels 3+ are volume twigs
        int[] sidesTable = s.ringSidesByLevel != null && s.ringSidesByLevel.Length > 0 ? s.ringSidesByLevel : new[] { 6 };
        var feats = new List<Feature>();
        var chain = new List<int>();
        var children = new List<int>[n];   // grammar laterals (levels <= 2) leaving each axis
        var sprouts = new List<int>[n];    // every axis leaving each axis (volume twigs too): their sunk starts need room
        for (int j = 0; j < n; j++)
        {
            ShrubSegment c = segs[j];
            if (c.axisStart != j || c.parent < 0) continue;
            int a = segs[c.parent].axisStart;
            (sprouts[a] ??= new List<int>()).Add(j);
            if (c.level <= 2) (children[a] ??= new List<int>()).Add(j);
        }

        for (int a0 = 0; a0 < n; a0++)
        {
            if (segs[a0].axisStart != a0) continue;
            chain.Clear();
            for (int c = a0; c >= 0 && chain.Count <= n; c = cont != null ? cont[c] : -1) chain.Add(c);
            ShrubSegment first = segs[a0];
            int level = first.level;
            float along0 = first.wind.y;
            uint h = Hash(seed, (uint)a0);
            float rate = s.gnarlTwistTurnsPerMetre * (1f + s.gnarlTwistJitter * (Hash01(Hash(h, 0x7157u)) - 0.5f));
            if (ageOn) rate *= young;   // Task 13: a young olive twists lightly (AxisRateMax stays an upper bound)
            var off = new Vector3(Hash01(Hash(h, 0x0FF1u)) * 157f, Hash01(Hash(h, 0x0FF2u)) * 157f, Hash01(Hash(h, 0x0FF3u)) * 157f);
            int sides = Mathf.Clamp(sidesTable[Mathf.Min(level, sidesTable.Length - 1)], 3, 32);
            bool straight = first.axisRadius0.w < s.straightBelowRadius;
            // radians (= radii of arc) between ring vertices, plus how far the twist turns the wood between two LOD0
            // rings (seen from a slot, pre-twist features slide round by that much per ring: the sampling lattice shears)
            float aroundStep = 2f * Mathf.PI / sides
                             + 2f * Mathf.PI * Mathf.Abs(rate) * (1f + VariationGain * f.variation) * Step(first, s, straight);
            float N = Mathf.Max(0.25f, s.gnarlNoiseRadii);
            float nAround = Mathf.Max(N, 2f * MinSteps * aroundStep);
            float nAlong = Mathf.Max(GrainStretch * N, 2f * MinSteps * Step(first, s, straight) / Mathf.Max(1e-5f, RAvg(first)));

            int fs = feats.Count;
            bool axisOn = level <= maxLevel && first.axisRadius0.w >= f.minR;

            // per segment of the axis: switches, grain coordinate, axis constants
            float w = 0f;
            foreach (int c in chain)
            {
                ShrubSegment g = segs[c];
                f.on[c] = axisOn && g.level <= maxLevel && g.axisRadius0.w >= f.minR;
                f.w0[c] = w;
                w += Grain(g, 1f);
                f.axisAlong0[c] = along0;
                f.rate[c] = rate;
                f.offset[c] = off;
                f.nAround[c] = nAround;
                f.nAlong[c] = nAlong;
                if (f.axisHash != null) f.axisHash[c] = h;
            }
            // twist measured from the END of each deformed run (0 there, so the first untouched segment meets an
            // unturned ring and nothing has to unwind); the rate fades with ramp(r), so thin ends turn slower
            {
                float acc = 0f, accS = 0f;
                for (int k = chain.Count - 1; k >= 0; k--)
                {
                    int c = chain[k];
                    if (!f.on[c]) { acc = 0f; accS = 0f; continue; }
                    f.twistEnd[c] = acc;
                    f.shiftEnd[c] = accS;
                    if (f.variation > 0f)
                    {
                        acc += segs[c].pivotLength.w * RateIntegral(in f, segs[c], c, 0f);
                        accS += segs[c].pivotLength.w * RateIntegral(in f, segs[c], c, 0f, true);
                        continue;
                    }
                    acc += rate * segs[c].pivotLength.w * RampIntegral(f.minR, segs[c], 0f);
                    accS += rate * segs[c].pivotLength.w * RampIntegral(f.minR, segs[c], 0f, true);
                }
                // a varying rate can briefly turn back (variation near 1): the grain shift would then dip the wrong way
                // somewhere along the run, and a ring's low-end U below 0 breaks the shader's seam blend; the bark is lifted
                // by the deepest dip between a ring and the run's end (a suffix minimum: 0 at the run end, where the shift
                // is 0 and the untouched bark carries on, growing smoothly toward the base - no step where the run stops)
                if (f.variation > 0f && f.bark > 0f && rate != 0f)
                {
                    float run = 0f, sg = Mathf.Sign(rate);
                    for (int k = chain.Count - 1; k >= 0; k--)
                    {
                        int c = chain[k];
                        if (!f.on[c]) { run = 0f; continue; }
                        for (int q = LiftSamples - 1; q >= 0; q--)
                        {
                            run = Mathf.Min(run, sg * GrainShiftAt(in f, segs, c, q / (float)(LiftSamples - 1), 0f));
                            f.lift[c * LiftSamples + q] = -1.02f * run;
                        }
                    }
                }
            }
            if (axisOn)
            {
                float L = 0f;
                foreach (int c in chain) L += segs[c].pivotLength.w;
                float minAround = MinSteps * aroundStep;
                // random knots and scars along the axis (per-axis hash stream, no LRandom touched)
                uint k = Hash(h, 0x4E07u);
                int nk = Mathf.FloorToInt(Mathf.Max(0f, s.knotsPerMetre) * (ageOn ? young : 1f) * L + Hash01(k));
                int ns = Mathf.FloorToInt(Mathf.Max(0f, s.knotScarsPerMetre) * (ageOn ? young : 1f) * L + Hash01(Hash(k, 1u)));
                float sLo = Mathf.Min(s.knotSize.x, s.knotSize.y), sHi = Mathf.Max(s.knotSize.x, s.knotSize.y);
                for (int q = 0; q < nk + ns; q++)
                {
                    uint hq = Hash(k, 0x100u + (uint)q);
                    bool scar = q >= nk;
                    int cnt = scar ? ns : nk, qi = scar ? q - nk : q;   // stratified along the axis
                    float sOff = (qi + Hash01(Hash(hq, 1u))) / cnt * L;
                    Locate(chain, segs, sOff, out int si, out float t);
                    float rb = Mathf.Lerp(segs[si].axisRadius0.w, segs[si].sideRadius1.w, t);
                    float size = Mathf.Lerp(sLo, sHi, Hash01(Hash(hq, 2u)));
                    float along = Mathf.Max(MinSteps * Step(segs[si], s, straight), size * rb * (scar ? 1.8f : 1f));
                    feats.Add(new Feature
                    {
                        kind = scar || Hash01(Hash(hq, 3u)) < s.knotSunkenShare ? 1 : 0,
                        along = along0 + sOff,
                        angle = Hash01(Hash(hq, 4u)) * 2f * Mathf.PI,
                        halfAround = Mathf.Max(minAround, size),
                        halfUp = along, halfDown = along,
                        height = Mathf.Max(0f, s.knotHeight) * rb * (scar ? 1f : 0.7f + 0.3f * Hash01(Hash(hq, 5u))),
                    });
                }
                // Task 13 (olive): pruning bosses (old cut limbs) and cavities (root stems), own hash streams
                int oliveFirst = feats.Count;
                if (ShrubOlive.FeaturesActive(s) && age > 0f)
                    AddOliveFeatures(feats, chain, segs, s, h, level, first.parent < 0, L, along0, age, minAround, straight, ref f.olive);
                // Task 7i: knots, healed scars and burls where old branches fell off (pruned sites); with the olive's
                // pruning bosses on, a site that falls on one of this axis' bosses is that boss (one cut limb, one feature)
                if (s.prunedKnotChance > 0f && level <= Mathf.Min(s.prunedKnotMaxLevel, 2) && children[a0] != null)
                    AddPrunedSites(feats, chain, segs, children[a0], in f, s, h, along0, L, minAround, straight, s.pruneBossesPerMetre > 0f ? oliveFirst : -1);
                // lateral bases: a swelling, and a cord down the parent under each big enough lateral
                if (children[a0] != null && (s.knotBranchBase > 0f || s.sinew > 0f))
                    foreach (int j in children[a0])
                    {
                        ShrubSegment c = segs[j];
                        int p = c.parent;
                        float tp = Mathf.Clamp01(c.wind.w);
                        float rp = Mathf.Lerp(segs[p].axisRadius0.w, segs[p].sideRadius1.w, tp);
                        float rc = c.axisRadius0.w;
                        if (rp < 1e-6f) continue;
                        // the lateral's direction around its parent at the attach point, in pre-twist angle space
                        Vector3 T = Vector3.Lerp(f.tan0[p], f.tan1[p], tp).normalized;
                        Vector3 d = (Vector3)c.axisRadius0 - T * Vector3.Dot(c.axisRadius0, T);
                        if (d.sqrMagnitude < 1e-6f) continue;   // straight along the parent: no side to swell
                        Frame(segs[p], T, out Vector3 e1, out Vector3 e2);
                        float sA = c.wind.y;   // the lateral's along = where it leaves the parent
                        float thetaA = TwistAt(in f, segs, p, tp, 0f);
                        float ang = Mathf.Atan2(Vector3.Dot(d, e2), Vector3.Dot(d, e1)) - thetaA;
                        float step = Step(segs[p], s, straight);
                        float ratio = rc / rp;
                        if (s.knotBranchBase > 0f)
                        {
                            float up = Mathf.Max(MinSteps * step, 1.3f * rc);
                            feats.Add(new Feature
                            {
                                kind = 0, along = sA, angle = ang,
                                halfAround = Mathf.Clamp(1.3f * ratio, minAround, 0.6f * Mathf.PI),
                                halfUp = up, halfDown = 1.8f * up,
                                height = s.knotBranchBase * rc,
                            });
                        }
                        if (s.sinew > 0f && ratio >= s.sinewMinChildRatio)
                        {
                            float len = Mathf.Max(MinSteps * step, s.sinewLengthRadii * rp);
                            bool stem = level == 0;
                            if (stem) len = Mathf.Max(len, sA - along0);   // into the root flare
                            feats.Add(new Feature
                            {
                                kind = 2, along = sA, angle = ang,
                                halfAround = Mathf.Clamp(s.sinewWidthRadii * ratio, minAround, 0.5f * Mathf.PI),
                                halfUp = Mathf.Max(MinSteps * step, rc), halfDown = len,
                                height = s.sinew * rc,
                                widen = stem ? 1f : 0.3f,
                                tail = stem ? 0.45f : 0f,
                            });
                        }
                    }
                // guards: a lateral's start ring sinks 0.6 x the parent radius back along its own axis, i.e. through the
                // parent's centreline to its far side, up to 0.6 rp x sin(angle) off it. Around that point (all the way
                // round the parent, a window along it) the bark may not come closer than 1.25 x that, whatever the
                // hollows, scars or rest ridges do.
                // On a split stem (Task 3b) a guard inside the split span holds only the side the sunk start lies on (flat
                // over +-0.35 pi of it, gone at +-0.7 pi, compared in twisted wood), so the other clefts stay open.
                float spA0 = float.MaxValue, spA1 = float.MinValue;
                if (level == 0 && s.splitDepth > 0f)
                {
                    spA0 = along0 + Mathf.Clamp01(Mathf.Min(s.splitStart, s.splitEnd)) * L;
                    spA1 = s.splitRejoin ? along0 + Mathf.Clamp01(Mathf.Max(s.splitStart, s.splitEnd)) * L : along0 + L + 1f;
                }
                if (sprouts[a0] != null)
                    foreach (int j in sprouts[a0])
                    {
                        ShrubSegment c = segs[j];
                        int p = c.parent;
                        float tp = Mathf.Clamp01(c.wind.w);
                        float rp = Mathf.Lerp(segs[p].axisRadius0.w, segs[p].sideRadius1.w, tp);
                        if (rp < 1e-6f) continue;
                        Vector3 T = Vector3.Lerp(f.tan0[p], f.tan1[p], tp).normalized;
                        Vector3 ax = c.axisRadius0;
                        float sink = 0.6f * rp;
                        float d0 = sink * Vector3.Cross(ax, T).magnitude;
                        var gd = new Feature
                        {
                            kind = 3,
                            along = c.wind.y - sink * Vector3.Dot(ax, T),
                            halfUp = 0.5f * rp + 0.5f * c.axisRadius0.w,   // flat part (both ways)
                            halfDown = 0.8f * rp,                           // fade beyond it
                            height = 1.25f * d0 + 0.02f * rp,               // the floor: bark radius >= this
                        };
                        Vector3 toSunk = -(ax - T * Vector3.Dot(ax, T));       // from the parent axis toward the sunk centre
                        if (gd.along > spA0 - gd.halfUp - gd.halfDown && gd.along < spA1 + gd.halfUp + gd.halfDown && toSunk.sqrMagnitude > 1e-6f)
                        {
                            Frame(segs[p], T, out Vector3 e1, out Vector3 e2);
                            gd.angle = Mathf.Atan2(Vector3.Dot(toSunk, e2), Vector3.Dot(toSunk, e1));   // geometric (twisted) angle
                            gd.widen = 0.35f * Mathf.PI;
                            gd.halfAround = 0.7f * Mathf.PI;
                        }
                        feats.Add(gd);
                    }
            }
            foreach (int c in chain)
            {
                f.featStart[c] = fs;
                f.featCount[c] = feats.Count - fs;
            }
        }
        f.feats = feats.ToArray();
        return f;
    }

    // Task 13 (olive): pruning bosses along axes of level <= pruneMaxLevel (stratified, x age), cavities on root stems
    // (chance x age). Features in pre-twist angle space like the knots; their dry wood is marked in Deform (DryAt).
    static void AddOliveFeatures(List<Feature> feats, List<int> chain, ShrubSegment[] segs, ShrubBuildSettings s, uint h,
                                 int level, bool rootStem, float L, float along0, float age, float minAround, bool straight, ref bool any)
    {
        if (s.pruneBossesPerMetre > 0f && level <= Mathf.Min(s.pruneMaxLevel, 2))
        {
            uint k = Hash(h, 0x9B05u);
            int n = Mathf.FloorToInt(s.pruneBossesPerMetre * age * L + Hash01(k));
            float lo = Mathf.Min(s.pruneBossSize.x, s.pruneBossSize.y), hi = Mathf.Max(s.pruneBossSize.x, s.pruneBossSize.y);
            for (int q = 0; q < n; q++)
            {
                uint hq = Hash(k, 0x100u + (uint)q);
                float sOff = (0.15f + 0.75f * (q + Hash01(Hash(hq, 1u))) / n) * L;   // not at the very base or the tip
                Locate(chain, segs, sOff, out int si, out float t);
                float rb = Mathf.Lerp(segs[si].axisRadius0.w, segs[si].sideRadius1.w, t);
                float size = Mathf.Lerp(lo, hi, Hash01(Hash(hq, 2u)));
                float alongH = Mathf.Max(MinSteps * Step(segs[si], s, straight), size * rb);
                feats.Add(new Feature
                {
                    kind = ShrubOlive.KindPrune, along = along0 + sOff, angle = Hash01(Hash(hq, 4u)) * 2f * Mathf.PI,
                    halfAround = Mathf.Max(minAround, size), halfUp = alongH, halfDown = alongH,
                    height = Mathf.Max(0f, s.pruneBossHeight) * rb * (0.7f + 0.3f * Hash01(Hash(hq, 5u))),
                });
                any = true;
            }
        }
        if (s.cavityChance > 0f && level == 0 && rootStem && Hash01(Hash(h, 0xCA71u)) < s.cavityChance * age)
        {
            uint k = Hash(h, 0xCA72u);
            int lo = Mathf.Min(s.cavitiesPerTree.x, s.cavitiesPerTree.y), hi = Mathf.Max(s.cavitiesPerTree.x, s.cavitiesPerTree.y);
            int n = Mathf.Max(0, lo + Mathf.Min(hi - lo, (int)(Hash01(k) * (hi - lo + 1))));
            for (int q = 0; q < n; q++)
            {
                uint hq = Hash(k, 0x200u + (uint)q);
                float sOff = (0.06f + 0.5f * (q + Hash01(Hash(hq, 1u))) / n) * L;   // the lower trunk
                Locate(chain, segs, sOff, out int si, out float t);
                float rb = Mathf.Lerp(segs[si].axisRadius0.w, segs[si].sideRadius1.w, t);
                float sc = 0.7f + 0.3f * Hash01(Hash(hq, 2u));
                float alongH = Mathf.Max(MinSteps * Step(segs[si], s, straight), s.cavitySize.y * rb * sc);
                feats.Add(new Feature
                {
                    kind = ShrubOlive.KindCavity, along = along0 + sOff,
                    angle = (q + 0.6f * Hash01(Hash(hq, 4u))) * 2f * Mathf.PI / Mathf.Max(1, n),
                    halfAround = Mathf.Max(2f * minAround, Mathf.Min(0.45f * Mathf.PI, s.cavitySize.x * sc)), halfUp = alongH, halfDown = alongH,
                    height = Mathf.Max(0f, s.cavityDepth) * rb * (0.75f + 0.25f * Hash01(Hash(hq, 5u))),
                });
                any = true;
            }
        }
    }

    // The dry-wood mark (UV1.w, ShrubDamage's contract) the olive features put on the wood at pre-twist angle a, along
    // alongV of segment si: 0 without them.
    internal static float DryAt(in Field f, int si, float a, float alongV)
    {
        if (!f.olive || !f.on[si]) return 0f;
        float d = 0f;
        int k0 = f.featStart[si], k1 = k0 + f.featCount[si];
        for (int k = k0; k < k1; k++)
        {
            ref readonly Feature ft = ref f.feats[k];
            if (ft.kind != ShrubOlive.KindPrune && ft.kind != ShrubOlive.KindCavity) continue;
            float x = FeatureDist(in ft, a, alongV);
            if (x < 1f) d = Mathf.Max(d, ShrubOlive.Dry(ft.kind, x));
        }
        return d;
    }

    // normalised (angle, along) distance of the wood from a bump feature's centre (>= 1 outside)
    static float FeatureDist(in Feature ft, float a, float alongV)
    {
        float dl = alongV - ft.along;
        if (dl > ft.halfUp || dl < -ft.halfDown) return 1f;
        float da = Mathf.Repeat(a - ft.angle + Mathf.PI, 2f * Mathf.PI) - Mathf.PI;
        float y = dl / (dl >= 0f ? ft.halfUp : ft.halfDown), xa = da / ft.halfAround;
        return Mathf.Sqrt(xa * xa + y * y);
    }

    // ---- Task 7i: pruned sites (knots, healed scars, burls where old branches fell off) ---------------------------------
    // SpeedTree's knot generator places a knot (outer lip, inner, core) on the parent where a branch was; our build keeps
    // no record of branches that never grew, so the sites come from the axis' OWN lateral pattern: its laterals' tiers
    // (laterals within half an axis radius along are one tier: a whorl) and their median spacing, continued down the bare
    // stretch below the lowest tier (the clean bole under a crown: self-pruned lower limbs) and into gaps longer than 1.7
    // spacings between tiers, the angle continuing the golden angle from the nearest lateral. Each site is kept with
    // prunedKnotChance; prunedBurlShare of the kept become burls, prunedKnotHealed of the rest healed scars. Hash stream
    // per axis (no LRandom touched), sizes from the axis' mean lateral base radius; the sampling rule (>= 2 LOD0 ring
    // steps) as every feature.
    const float GoldenAngle = 2.39996323f;
    // olive fix round 1: knot holes - the socket's radius in the knot's footprint, its least width in LOD0 ring steps,
    // the widest footprint (radians round the stem) a hole may take
    const float HoleR = 0.65f, HoleSteps = 2.5f, HoleMaxAround = 1.0f;
    static void AddPrunedSites(List<Feature> feats, List<int> chain, ShrubSegment[] segs, List<int> kids, in Field f,
                               ShrubBuildSettings s, uint h, float along0, float L, float minAround, bool straight, int oliveFirst = -1)
    {
        int oliveEnd = feats.Count;   // this axis' olive features: feats[oliveFirst .. oliveEnd)
        int nk = kids.Count;
        if (nk == 0 || L <= 1e-4f) return;
        var al = new float[nk]; var ang = new float[nk];
        float rcSum = 0f;
        for (int q = 0; q < nk; q++)
        {
            ShrubSegment c = segs[kids[q]];
            int p = c.parent;
            float tp = Mathf.Clamp01(c.wind.w);
            al[q] = c.wind.y - along0;
            rcSum += c.axisRadius0.w;
            Vector3 T = Vector3.Lerp(f.tan0[p], f.tan1[p], tp).normalized;
            Vector3 d = (Vector3)c.axisRadius0 - T * Vector3.Dot(c.axisRadius0, T);
            Frame(segs[p], T, out Vector3 e1, out Vector3 e2);
            ang[q] = d.sqrMagnitude > 1e-8f ? Mathf.Atan2(Vector3.Dot(d, e2), Vector3.Dot(d, e1)) - TwistAt(in f, segs, p, tp, 0f) : 0f;
        }
        System.Array.Sort(al, ang);
        float r0 = segs[chain[0]].axisRadius0.w;
        float rcMean = rcSum / nk;
        // tiers (whorls)
        var tierA = new List<float>(); var tierAng = new List<float>();
        float merge = 0.5f * r0;
        for (int q = 0; q < nk; q++)
            if (tierA.Count == 0 || al[q] - tierA[tierA.Count - 1] > merge) { tierA.Add(al[q]); tierAng.Add(ang[q]); }
        float ds;
        if (tierA.Count >= 2)
        {
            var gaps = new float[tierA.Count - 1];
            for (int q = 0; q + 1 < tierA.Count; q++) gaps[q] = tierA[q + 1] - tierA[q];
            System.Array.Sort(gaps);
            ds = gaps[gaps.Length / 2];
        }
        else ds = Mathf.Max(4f * r0, L / 8f);
        ds = Mathf.Max(ds, 2f * r0, 0.05f);
        var sites = new List<Vector2>();   // (along from the axis start, angle)
        float lowStop = Mathf.Max(2.5f * r0, 0.06f * L);
        for (int j = 1; j < 64; j++)
        {
            float x = tierA[0] - j * ds;
            if (x <= lowStop) break;
            sites.Add(new Vector2(x, tierAng[0] - j * GoldenAngle));
        }
        for (int q = 0; q + 1 < tierA.Count; q++)
        {
            float gap = tierA[q + 1] - tierA[q];
            if (gap <= 1.7f * ds) continue;
            int ni = Mathf.Max(1, Mathf.RoundToInt(gap / ds) - 1);
            for (int e = 1; e <= ni && e < 64; e++) sites.Add(new Vector2(tierA[q] + gap * e / (ni + 1), tierAng[q] + e * GoldenAngle));
        }
        float zLo = Mathf.Min(s.prunedKnotSize.x, s.prunedKnotSize.y), zHi = Mathf.Max(s.prunedKnotSize.x, s.prunedKnotSize.y);
        uint hp = Hash(h, 0x7B0E7u);
        for (int q = 0; q < sites.Count; q++)
        {
            uint hq = Hash(hp, (uint)q);
            if (Hash01(hq) >= s.prunedKnotChance) continue;
            float sOff = sites[q].x;
            Locate(chain, segs, sOff, out int si, out float t);
            if (!f.on[si]) continue;
            float rb = Mathf.Max(1e-4f, Mathf.Lerp(segs[si].axisRadius0.w, segs[si].sideRadius1.w, t));
            float rk = Mathf.Min(rcMean * Mathf.Lerp(zLo, zHi, Hash01(Hash(hq, 1u))), 0.6f * rb);
            bool burl = Hash01(Hash(hq, 2u)) < s.prunedBurlShare;
            bool healed = !burl && Hash01(Hash(hq, 3u)) < s.prunedKnotHealed;
            float step = Step(segs[si], s, straight);
            float a = sites[q].y + 0.35f * (Hash01(Hash(hq, 4u)) - 0.5f);
            if (oliveFirst >= 0 && OnPruneBoss(feats, oliveFirst, oliveEnd, along0 + sOff, a, rk, rb)) continue;
            if (burl)
            {
                float rr = Mathf.Min(rk * Mathf.Max(1f, s.prunedBurlSize), 1.2f * rb);
                feats.Add(new Feature
                {
                    kind = 6, along = along0 + sOff, angle = a,
                    halfAround = Mathf.Clamp(rr / rb, minAround, 0.8f * Mathf.PI),
                    halfUp = Mathf.Max(MinSteps * step, rr), halfDown = Mathf.Max(MinSteps * step, 1.15f * rr),
                    height = Mathf.Max(0f, s.prunedBurlHeight) * rb,
                    widen = 6.2831853f * Hash01(Hash(hq, 5u)), tail = 6.2831853f * Hash01(Hash(hq, 6u)),
                });
                continue;
            }
            float kA = Mathf.Clamp(rk / rb, minAround, 0.6f * Mathf.PI);
            float kU = Mathf.Max(MinSteps * step, rk), kD = Mathf.Max(MinSteps * step, 1.3f * rk);
            float holeFlag = 0f;
            if (f.knotHole > 0f && !healed)
            {
                // olive fix round 1: a knot hole's socket (radius HoleR x the footprint) spans >= HoleSteps LOD0 ring steps
                // round and along, so the bowl is drawn by several rings; the knot grows to make room, and one that would
                // grow past HoleMaxAround (radians) or 1.2 rb stays a plain knot (no socket, no dark mark)
                float hA = Mathf.Max(kA, HoleSteps * (minAround / MinSteps) / HoleR);
                float hU = Mathf.Max(kU, HoleSteps * step / HoleR), hD = Mathf.Max(kD, HoleSteps * step / HoleR);
                if (hA <= HoleMaxAround && hD <= 1.2f * rb) { kA = hA; kU = hU; kD = hD; holeFlag = 1f; }
            }
            feats.Add(new Feature
            {
                kind = healed ? 5 : 4, along = along0 + sOff, angle = a,
                halfAround = kA, halfUp = kU, halfDown = kD,
                height = Mathf.Max(0f, s.prunedKnotHeight) * rk * (healed ? 0.8f : 1f),
                widen = holeFlag,   // kind 4: 1 = a knot hole (socket + dark mark)
            });
        }
    }

    // olive round 4: does a pruned site (along, pre-twist angle a, size rk on radius rb) overlap one of the axis' prune bosses?
    static bool OnPruneBoss(List<Feature> feats, int first, int end, float along, float a, float rk, float rb)
    {
        for (int k = first; k < end; k++)
        {
            Feature b = feats[k];
            if (b.kind != ShrubOlive.KindPrune) continue;
            float dl = along - b.along;
            if (dl > b.halfUp + rk || dl < -(b.halfDown + rk)) continue;
            float da = Mathf.Abs(Mathf.Repeat(a - b.angle + Mathf.PI, 2f * Mathf.PI) - Mathf.PI);
            if (da < b.halfAround + rk / rb) return true;
        }
        return false;
    }

    // The UV1.w mark (Task 7i) of the pruned sites at pre-twist angle a, alongV: an open knot's core 0.62 (>= 0.5: bare
    // dry wood in the tree bark variant, its edge following the bark plates) inside a callus-lip band 0.28 (the shader's
    // rolled, lighter lip); a healed scar the lip band only (0.24). 0 elsewhere (max'ed with the damage marks).
    static float KnotMark(in Field f, int si, float a, float alongV)
    {
        float m = 0f;
        int k0 = f.featStart[si], k1 = k0 + f.featCount[si];
        for (int k = k0; k < k1; k++)
        {
            ref readonly Feature ft = ref f.feats[k];
            if (ft.kind != 4 && ft.kind != 5) continue;
            float dl = alongV - ft.along;
            if (dl > ft.halfUp || dl < -ft.halfDown) continue;
            float da = Mathf.Repeat(a - ft.angle + Mathf.PI, 2f * Mathf.PI) - Mathf.PI;
            float y = dl / (dl >= 0f ? ft.halfUp : ft.halfDown), xa = da / ft.halfAround;
            float d = Mathf.Sqrt(xa * xa + y * y);
            if (d >= 0.8f) continue;
            if (ft.kind == 4) m = Mathf.Max(m, ft.widen > 0.5f ? (d < 0.5f ? ShrubOlive.DarkMark : 0.28f) : d < 0.38f ? 0.62f : 0.28f);
            else if (d > 0.3f) m = Mathf.Max(m, 0.24f);
        }
        return m;
    }

    // How far (metres) any vertex can move off its rest radius: the clamp's upper bound on the thickest deformed segment.
    internal static float MaxPush(in Field f, ShrubSegment[] segs)
    {
        if (!f.active || segs == null) return 0f;
        float m = 0f;
        for (int i = 0; i < segs.Length; i++)
            if (f.on[i]) m = Mathf.Max(m, PushMax * Mathf.Max(segs[i].axisRadius0.w, segs[i].sideRadius1.w));
        return m;
    }

    // The push (metres, after the clamp and the lateral guards) the wood at a rest vertex of segment si at t gets;
    // 0 off a deformed segment or on the axis.
    internal static float PushAt(in Field f, ShrubSegment[] segs, int si, float t, Vector3 p)
    {
        if (!f.active || si < 0 || si >= segs.Length || !f.on[si]) return 0f;
        ShrubSegment g = segs[si];
        Centre(in f, g, si, t, p, out Vector3 c, out Vector3 T);
        Vector3 rel = p - c;
        float sAx = Vector3.Dot(rel, T);
        Vector3 rad = rel - T * sAx;
        float rho = rad.magnitude;
        float tc = Mathf.Clamp01(t);
        float rb = Mathf.Max(1e-5f, Mathf.Lerp(g.axisRadius0.w, g.sideRadius1.w, tc));
        if (rho < 1e-4f * rb) return 0f;
        Frame(g, T, out Vector3 e1, out Vector3 e2);
        float a = Mathf.Atan2(Vector3.Dot(rad, e2), Vector3.Dot(rad, e1));
        return PushCore(in f, g, si, tc, rb, rho, a, sAx, p.y);
    }

    // The twist (radians) at segment si, t, sAx metres along T off the ring plane: minus 2 pi x the turns from there to
    // the end of the deformed run (rate x ramp(r) integrated), so it is 0 where the untouched wood begins. The wood
    // at pre-twist angle b shows at b + twist. One float per axis (rate) scales all of it (an age mapping can scale
    // gnarlTwistTurnsPerMetre).
    internal static float TwistAt(in Field f, ShrubSegment[] segs, int si, float t, float sAx)
    {
        if (!f.active || !f.on[si] || f.rate[si] == 0f) return 0f;
        return TwistCore(in f, segs[si], si, t, sAx);
    }

    static float TwistCore(in Field f, in ShrubSegment g, int si, float t, float sAx)
    {
        float tc = Mathf.Clamp01(t);
        float rb = Mathf.Lerp(g.axisRadius0.w, g.sideRadius1.w, tc);
        if (f.variation > 0f)
        {
            float tv = f.twistEnd[si] + g.pivotLength.w * RateIntegral(in f, g, si, tc)
                     - RateAt(in f, si, g.wind.y + tc * g.pivotLength.w) * Ramp(f.minR, rb) * sAx;
            return -2f * Mathf.PI * tv;
        }
        float turns = f.twistEnd[si] + f.rate[si] * (g.pivotLength.w * RampIntegral(f.minR, g, tc) - Ramp(f.minR, rb) * sAx);
        return -2f * Mathf.PI * turns;
    }

    // ---- irregular twist (Task 3d) ------------------------------------------------------------------------------
    internal const float VariationGain = 1.25f;   // rate x (1 + this x variation x n): variation 1 reaches -0.25 .. 2.25 x

    // A smooth 1D noise in -1..1 with ALTERNATING swings: knot j sits at j + 0.35 (hash - 0.5) (x in knots) with value
    // (-1)^j x (0.35 + 0.65 hash), smoothstep between knots, so the rate speeds up and slows down by random amounts at
    // random spacing (a value noise would sometimes run flat for metres). Extremes only at knots (|n| <= 1).
    internal static float RateNoise(uint h, float x)
    {
        int j = Mathf.FloorToInt(x);
        float xj = KnotX(h, j);
        if (x < xj) { j--; xj = KnotX(h, j); }
        else { float xn = KnotX(h, j + 1); if (x >= xn) { j++; xj = xn; } }
        float x1 = KnotX(h, j + 1);
        float u = Mathf.Clamp01((x - xj) / Mathf.Max(1e-6f, x1 - xj));
        u = u * u * (3f - 2f * u);
        float a = KnotV(h, j), b = KnotV(h, j + 1);
        return a + (b - a) * u;
    }

    const int LiftSamples = 17;

    // the grain-shift lift at t of segment si (linear between its samples)
    internal static float LiftAt(in Field f, int si, float t)
    {
        float x = Mathf.Clamp01(t) * (LiftSamples - 1);
        int q = Mathf.Min(LiftSamples - 2, (int)x);
        return Mathf.Lerp(f.lift[si * LiftSamples + q], f.lift[si * LiftSamples + q + 1], x - q);
    }

    static float KnotX(uint h, int j) => j + 0.35f * (Hash01(Hash(h, 0x2A00u + (uint)j)) - 0.5f);
    static float KnotV(uint h, int j) => ((j & 1) == 0 ? 1f : -1f) * (0.35f + 0.65f * Hash01(Hash(h, 0x2B00u + (uint)j)));

    // knot coordinate of `along` (metres from the stool) on an axis: half a wavelength per knot, a per-axis offset
    static float KnotCoord(uint h, float along, float halfWave) => along / halfWave + 37f * Hash01(Hash(h, 0x2C00u));

    // The rate factor 1 + VariationGain x variation x n at `along` on the axis with hash h (variation 0: 1).
    internal static float RateFactor(uint h, float along, float variation, float halfWave) =>
        variation <= 0f ? 1f : 1f + VariationGain * variation * RateNoise(h, KnotCoord(h, along, halfWave));

    // the twist rate (turns / m, before the radius ramp) at `along` on segment si's axis
    internal static float RateAt(in Field f, int si, float along) =>
        f.variation > 0f ? f.rate[si] * RateFactor(f.axisHash[si], along, f.variation, f.halfWave) : f.rate[si];

    // The axis' twist rate as Prepare sets it (base x jitter; per axis hash, axis = its first segment's sorted index).
    internal static float AxisRate(ShrubBuildSettings s, uint seed, int axis) =>
        s.gnarlTwistTurnsPerMetre * (1f + s.gnarlTwistJitter * (Hash01(Hash(Hash(seed, (uint)axis), 0x7157u)) - 0.5f));

    // The largest |rate| (turns / m) the axis reaches between along a0 and a1 (metres from the stool): exact for this
    // noise (extremes at its knots), so TwistRings gives each segment the rings its own stretch needs.
    internal static float AxisRateMax(ShrubBuildSettings s, uint seed, int axis, float a0, float a1)
    {
        float v = Mathf.Clamp01(s.gnarlTwistVariation), hw = 0.5f * Mathf.Max(0.05f, s.gnarlTwistWavelength);
        float rate = Mathf.Abs(AxisRate(s, seed, axis));
        uint h = Hash(seed, (uint)axis);
        float m = Mathf.Max(Mathf.Abs(RateFactor(h, a0, v, hw)), Mathf.Abs(RateFactor(h, a1, v, hw)));
        if (v > 0f)
        {
            float x0 = KnotCoord(h, Mathf.Min(a0, a1), hw), x1 = KnotCoord(h, Mathf.Max(a0, a1), hw);
            for (int j = Mathf.FloorToInt(x0); j <= Mathf.CeilToInt(x1) && j - x0 < 4096; j++)
            {
                float xj = KnotX(h, j);
                if (xj >= x0 && xj <= x1) m = Mathf.Max(m, Mathf.Abs(1f + VariationGain * v * KnotV(h, j)));
            }
        }
        return rate * m;
    }

    // integral over [t, 1] of rate(along) x ramp(r) dt (girth: x 2 pi r) on segment si, Simpson with at least 16 steps
    // per wavelength (the noise is a smoothstep between knots half a wavelength apart)
    static float RateIntegral(in Field f, in ShrubSegment g, int si, float t, bool girth = false)
    {
        float len = g.pivotLength.w, span = (1f - t) * len;
        int N = Mathf.Clamp(2 * Mathf.CeilToInt(span / (f.halfWave / 8f) * 0.5f), 8, 512);
        float r0 = g.axisRadius0.w, r1 = g.sideRadius1.w, h = (1f - t) / N, sum = 0f;
        for (int k = 0; k <= N; k++)
        {
            float w = k == 0 || k == N ? 1f : (k % 2 == 1 ? 4f : 2f);
            float tt = t + k * h, r = Mathf.Lerp(r0, r1, tt);
            sum += w * RateAt(in f, si, g.wind.y + tt * len) * Ramp(f.minR, r) * (girth ? 2f * Mathf.PI * r : 1f);
        }
        return sum * h / 3f;
    }

    // integral of ramp(r(t')) dt' over [t, 1] on the segment's linear taper (Simpson, 8 intervals); girth: of
    // 2 pi r(t') ramp(r(t')) dt' (the bark's grain shift)
    static float RampIntegral(float minR, in ShrubSegment g, float t, bool girth = false)
    {
        float r0 = g.axisRadius0.w, r1 = g.sideRadius1.w;
        if (minR <= 0f && !girth) return 1f - t;
        float h = (1f - t) / 8f, sum = 0f;
        for (int k = 0; k <= 8; k++)
        {
            float w = k == 0 || k == 8 ? 1f : (k % 2 == 1 ? 4f : 2f);
            float r = Mathf.Lerp(r0, r1, t + k * h);
            sum += w * Ramp(minR, r) * (girth ? 2f * Mathf.PI * r : 1f);
        }
        return sum * h / 3f;
    }

    // The bark texture's grain shift (metres of U) at segment si, t, sAx (Task 3b fix round 1): the twist's turns
    // integrated against the rest girth 2 pi r, from the end of the deformed run (0 there). Locally it advances by
    // rate x ramp x 2 pi r per metre - the helix the tangents turn by - so a taper or a root flare does not tilt the
    // texture (turns x the local girth would: its d/dy has a turns x d girth term, near-horizontal bands at a flare).
    internal static float GrainShiftAt(in Field f, ShrubSegment[] segs, int si, float t, float sAx)
    {
        if (!f.active || !f.on[si] || f.rate[si] == 0f) return 0f;
        ShrubSegment g = segs[si];
        float tc = Mathf.Clamp01(t);
        float rb = Mathf.Lerp(g.axisRadius0.w, g.sideRadius1.w, tc);
        if (f.variation > 0f)
            return f.shiftEnd[si] + g.pivotLength.w * RateIntegral(in f, g, si, tc, true)
                 - RateAt(in f, si, g.wind.y + tc * g.pivotLength.w) * 2f * Mathf.PI * rb * Ramp(f.minR, rb) * sAx;
        return f.shiftEnd[si] + f.rate[si] * (g.pivotLength.w * RampIntegral(f.minR, g, tc, true)
                                             - 2f * Mathf.PI * rb * Ramp(f.minR, rb) * sAx);
    }

    // Twist + push on one bark mesh. Ring vertices (runs of UV0.z != 0 with one UV1 segment / t and one UV0.y, the
    // last repeating the first) are twisted by RESAMPLING: each slot keeps its rest direction around the ring (so
    // consecutive rings never shear, whatever the rate or the ring spacing, and U / tangents stay put) and takes the
    // rest radius, along offset and UV1.w of the wood that the twist brings there (pre-twist angle = slot angle -
    // twist, linear between the two rest slots around it), plus that wood's push. Ridges, lobes, gnarl features and
    // UV1.w marks therefore spiral; the bark texture too with gnarlTwistBark (header: bark). Other vertices
    // (tip caps, prickles) turn rigidly about T and take the push of their own wood.
    internal static void Deform(ref ShrubBarkGeometry g, in Field f, ShrubSegment[] segs)
    {
        if (!f.active || g == null || g.Positions == null || segs == null) return;
        int n = g.Positions.Length;
        var pos = (Vector3[])g.Positions.Clone();
        var nrm = (Vector3[])g.Normals.Clone();
        var tan = (Vector4[])g.Tangents.Clone();
        var uv1 = (Vector4[])g.Uv1.Clone();
        Vector4[] uv0 = null;            // only when the bark follows the twist
        float[] helix = null;            // per vertex: tan of the grain's helix angle (bark follow), tangents turn by it
        bool[] mirror = null;            // per axis (start segment): bark follow on a counter-twist, U runs the other way
        var moved = new bool[n];
        int any = 0;
        const int MaxSides = ShrubTrunk.SplitMaxSides;
        var rho = new float[MaxSides + 1]; var sAxs = new float[MaxSides + 1]; var dirs = new Vector3[MaxSides + 1];
        int H = MaxSides / 2 + 1;
        var re = new float[H]; var im = new float[H]; var re2 = new float[H]; var im2 = new float[H];
        for (int i = 0; i < n;)
        {
            int si = (int)(g.Uv1[i].x + 0.5f);
            if (si < 0 || si >= segs.Length || !f.on[si]) { i++; continue; }
            ShrubSegment sg = segs[si];
            Vector4 u0 = g.Uv0[i], w1 = g.Uv1[i];
            int j = i + 1;
            // a run ends at its seam vertex (U = girth): with rootSink 0 the sunk start ring and the first ring share
            // segment, t and along, and would otherwise read as one run
            if (u0.z != 0f)
                while (j < n && g.Uv0[j - 1].x != g.Uv0[j - 1].z && g.Uv0[j].z != 0f && g.Uv0[j].y == u0.y
                       && g.Uv1[j].x == w1.x && g.Uv1[j].y == w1.y && g.Uv1[j].z == w1.z) j++;
            int sides = j - i - 1;
            if (u0.z == 0f || sides < 3 || sides > MaxSides || g.Uv0[j - 1].x != g.Uv0[j - 1].z)
            {
                // not a ring: turn rigidly, push by its own wood
                pos[i] = MoveRigid(in f, segs, si, w1.y, g.Positions[i], out Vector3 T, out float th);
                if (th == 0f && pos[i].Equals(g.Positions[i])) { i++; continue; }   // untouched (exactly as swept)
                Vector3 tg = Rotate(g.Tangents[i], T, th);
                tan[i] = new Vector4(tg.x, tg.y, tg.z, g.Tangents[i].w);
                moved[i] = true; any++;
                i++;
                continue;
            }
            float tc = Mathf.Clamp01(w1.y);
            Centre(in f, sg, si, w1.y, g.Positions[i], out Vector3 c, out Vector3 Tr);
            Frame(sg, Tr, out Vector3 e1, out Vector3 e2);
            for (int k = 0; k < sides; k++)
            {
                Vector3 rel = g.Positions[i + k] - c;
                sAxs[k] = Vector3.Dot(rel, Tr);
                Vector3 rad = rel - Tr * sAxs[k];
                rho[k] = rad.magnitude;
                dirs[k] = rho[k] > 1e-12f ? rad / rho[k] : e1;
            }
            float a0 = Mathf.Atan2(Vector3.Dot(dirs[0], e2), Vector3.Dot(dirs[0], e1));
            float step = 2f * Mathf.PI / sides;
            float theta = TwistAt(in f, segs, si, w1.y, sAxs[0]);
            float rb = Mathf.Max(1e-5f, Mathf.Lerp(sg.axisRadius0.w, sg.sideRadius1.w, tc));
            float shift = theta / step;
            // band-limited (trigonometric) resample of the rest radius and along offset: every harmonic the ring holds
            // (ridges, ovality, buttress lobes) keeps its amplitude at any fractional shift; linear interpolation would
            // flatten them between slots and make spiral ridges pulse along the trunk. An untwisted ring reads its own
            // slots, and a slot nothing pushes stays exactly as swept (a split alone runs this pass for its guards).
            bool still = theta == 0f;
            if (!still)
            {
                Spectrum(rho, sides, re, im);
                Spectrum(sAxs, sides, re2, im2);
            }
            for (int k = 0; k < sides; k++)
            {
                float r, ax, fr = 0f;
                int s0 = k, s1 = k;
                if (still) { r = rho[k]; ax = sAxs[k]; }
                else
                {
                    float jf = k - shift;
                    float j0 = Mathf.Floor(jf);
                    fr = jf - j0;
                    s0 = Mod((int)j0, sides); s1 = Mod((int)j0 + 1, sides);
                    r = Mathf.Max(0f, Resample(re, im, sides, jf));
                    ax = Resample(re2, im2, sides, jf);
                }
                float push = PushCore(in f, sg, si, tc, rb, r, a0 + k * step - theta, ax, g.Positions[i + k].y);
                if (still && push == 0f) continue;
                pos[i + k] = c + Tr * ax + dirs[k] * (r + push);
                uv1[i + k].w = Mathf.Lerp(g.Uv1[i + s0].w, g.Uv1[i + s1].w, fr);
                if (f.olive)   // Task 13: prune-boss cut faces and cavity insides are dry wood
                    uv1[i + k].w = Mathf.Max(uv1[i + k].w, DryAt(in f, si, a0 + k * step - theta, sg.wind.y + tc * sg.pivotLength.w + ax));
                if (f.knotMarks) uv1[i + k].w = Mathf.Max(uv1[i + k].w, KnotMark(in f, si, a0 + k * step - theta, sg.wind.y + tc * sg.pivotLength.w + ax));
                moved[i + k] = true;
                any++;
            }
            pos[i + sides] = pos[i];               // the seam vertex repeats slot 0
            uv1[i + sides].w = uv1[i].w;
            moved[i + sides] = moved[i];
            if (f.bark > 0f && theta != 0f)
            {
                // the bark follows the wood: slot k shows the wood of rest slot k - shift, so it takes that wood's U
                // (linear between the rest slots, + one perimeter per whole turn); the seam vertex stays slot 0 + girth
                uv0 ??= (Vector4[])g.Uv0.Clone();
                helix ??= new float[n];
                float perim = g.Uv0[i + sides].x;
                float rateHere = f.variation > 0f ? RateAt(in f, si, sg.wind.y + tc * sg.pivotLength.w + sAxs[0]) : f.rate[si];
                float tanB = f.bark * rateHere * Ramp(f.minR, rb) * 2f * Mathf.PI * rb;   // d(grain shift)/d(along)
                // the whole shift as the ring's own turns x perimeter (uw - uk on a uniform ring), swapped for the
                // integrated grain shift: what stays of uw - uk is the wood's place within the ring (lobes, uneven U)
                float dS = GrainShiftAt(in f, segs, si, w1.y, sAxs[0]) + theta * perim / (2f * Mathf.PI);
                if (f.lift != null) dS += Mathf.Sign(f.rate[si]) * LiftAt(in f, si, w1.y);   // irregular twist: a brief reversal's dip
                for (int k = 0; k < sides; k++)
                {
                    float jf = k - shift;
                    float j0 = Mathf.Floor(jf), fr = jf - j0;
                    int s0 = Mod((int)j0, sides);
                    float turnsOff = ((int)j0 - s0) / sides;                    // whole perimeters
                    float uw = g.Uv0[i + s0].x + fr * (g.Uv0[i + s0 + 1].x - g.Uv0[i + s0].x) + turnsOff * perim;
                    float uk = g.Uv0[i + k].x;
                    uv0[i + k].x = uk + f.bark * (uw - uk + dS);
                    helix[i + k] = tanB;
                }
                uv0[i + sides].x = uv0[i].x + perim;
                helix[i + sides] = tanB;
                for (int k = 0; k <= sides; k++) uv0[i + k].w = uv0[i].x;        // slot 0's shift (metres)
                if (f.rate[si] < 0f && sg.axisStart >= 0 && sg.axisStart < segs.Length)
                    (mirror ??= new bool[segs.Length])[sg.axisStart] = true;
            }
            i = j;
        }
        if (any == 0) return;

        // normals: area-weighted face normals of every triangle touching a moved vertex
        var acc = new Vector3[n];
        int[] idx = g.Indices;
        for (int k = 0; k + 2 < idx.Length; k += 3)
        {
            int i0 = idx[k], i1 = idx[k + 1], i2 = idx[k + 2];
            if (!(moved[i0] || moved[i1] || moved[i2])) continue;
            Vector3 fn = Vector3.Cross(pos[i1] - pos[i0], pos[i2] - pos[i0]);
            acc[i0] += fn; acc[i1] += fn; acc[i2] += fn;
        }
        // ring seam pairs (U = girth repeats U = 0 at the same point): one normal for both
        for (int i = 0; i < n; i++)
        {
            Vector4 u = g.Uv0[i];
            if (!moved[i] || u.z == 0f || u.x != u.z) continue;
            for (int j = i - 1; j >= 0 && j >= i - MaxSides - 2; j--)
            {
                if (g.Uv1[j].x != g.Uv1[i].x || g.Uv1[j].y != g.Uv1[i].y || g.Uv0[j].y != u.y || g.Uv0[j].z == 0f) break;
                if (g.Uv0[j].x == 0f) { Vector3 sum = acc[i] + acc[j]; acc[i] = sum; acc[j] = sum; break; }
            }
        }
        for (int i = 0; i < n; i++)
        {
            if (!moved[i]) continue;
            Vector3 a = acc[i];
            float m = a.magnitude;
            Vector3 nn = m > 1e-20f ? a / m : nrm[i];
            nrm[i] = nn;
            Vector3 tg = tan[i];
            tg -= nn * Vector3.Dot(tg, nn);
            float tm = tg.magnitude;
            if (tm > 1e-8f) tg /= tm; else tg = (Vector3)tan[i];
            if (helix != null && helix[i] != 0f)
            {
                // the texture's grain runs along B + tanB T: turn T by the helix angle so the shader's bitangent
                // (n x T) follows it
                float cb = 1f / Mathf.Sqrt(1f + helix[i] * helix[i]), sb = helix[i] * cb;
                Vector3 bt = Vector3.Cross(nn, tg) * tan[i].w;
                tg = (tg * cb - bt * sb).normalized;
            }
            tan[i] = new Vector4(tg.x, tg.y, tg.z, tan[i].w);
        }
        // Shrub.shader's girth seam blend (toward tex(U - girth) over smoothstep(girth - band, girth, U)) is
        // continuous only while a ring's low end (the U of the slot-0 / seam pair that is the smaller) lies in
        // [0, girth - band). A twist one way shifts U up (shift = the grain shift >= 0: fine below ~0.9 turn per run,
        // a taper only helps). A counter-twist (rate < 0) would shift it below 0, and no constant per axis lifts it
        // back on a tapering axis (the thin end needs lift < its girth, the base more than the base's shift), so
        // such an axis runs U the other way: U' = girth - U (every bark vertex of the axis, its untwisted rings too,
        // so the texture stays continuous along it), the shift then >= 0 as well; tangents flip (xyz and w: the
        // bitangent, and so the grain's helix, stays). UV0.w = the ring's low-end U (U - UV0.w spans [0, girth]).
        if (mirror != null)
            for (int i = 0; i < n; i++)
            {
                float z = g.Uv0[i].z;
                if (z == 0f) continue;
                int si = (int)(g.Uv1[i].x + 0.5f);
                if (si < 0 || si >= segs.Length) continue;
                int ax = segs[si].axisStart;
                if (ax < 0 || ax >= segs.Length || !mirror[ax]) continue;
                uv0[i].x = z - uv0[i].x;
                uv0[i].w = 0f - uv0[i].w;
                tan[i] = -tan[i];
            }
        g.Positions = pos; g.Normals = nrm; g.Tangents = tan; g.Uv1 = uv1;
        if (uv0 != null) g.Uv0 = uv0;
    }

    static int Mod(int a, int m) { int r = a % m; return r < 0 ? r + m : r; }

    // real DFT of x[0..n) (n <= 32): harmonics 0..n/2, scaled so that x[j] = sum_h re[h] cos(2 pi h j / n) - im[h] sin(..)
    static void Spectrum(float[] x, int n, float[] re, float[] im)
    {
        int H = n / 2;
        for (int h = 0; h <= H; h++)
        {
            double a = 0, b = 0, w = 2.0 * System.Math.PI * h / n;
            for (int j = 0; j < n; j++) { a += x[j] * System.Math.Cos(w * j); b -= x[j] * System.Math.Sin(w * j); }
            double sc = (h == 0 || (n % 2 == 0 && h == H)) ? 1.0 / n : 2.0 / n;
            re[h] = (float)(a * sc); im[h] = (float)(b * sc);
        }
    }

    // the band-limited ring function at fractional slot position jf (the Nyquist term of an even ring keeps its
    // cosine, so integer jf returns the slots exactly)
    static float Resample(float[] re, float[] im, int n, float jf)
    {
        int H = n / 2;
        double v = 0;
        for (int h = 0; h <= H; h++)
        {
            double w = 2.0 * System.Math.PI * h * jf / n;
            if (n % 2 == 0 && h == H && h > 0) { v += re[h] * System.Math.Cos(w); continue; }
            v += re[h] * System.Math.Cos(w) - im[h] * System.Math.Sin(w);
        }
        return (float)v;
    }

    // ---- twist ring density -----------------------------------------------------------------------------------

    // The most lobes a rest ring of this axis carries (ridges, root buttresses, ovality's 2), capped at what `sides`
    // can hold. 0 = round.
    // split: the ring lies in (or next to) a split span - its strands count twice (the clefts are narrow: the wood may
    // turn only ~half a strand's half period per ring, else a cleft steps round in a sawtooth).
    internal static int Lobes(ShrubBuildSettings s, int level, bool isRoot, int sides, bool split = false)
    {
        int L = 0;
        if (s.ovality > 0f) L = 2;
        if (s.ridgeDepth > 0f && level <= s.ridgeMaxLevel) L = Mathf.Max(L, Mathf.Max(s.ridgeCount.x, s.ridgeCount.y));
        if (isRoot && s.buttressFlare > 0f) L = Mathf.Max(L, Mathf.Max(s.buttressCount.x, s.buttressCount.y));
        if (split && level == 0 && s.splitDepth > 0f)
        {
            int k2 = 2 * Mathf.Clamp(s.splitStrands, 2, 5);
            // uneven strands (Task 3d): the narrowest strand is (1 - 0.7 variation) of the even width (ShrubTrunk)
            if (s.splitStrandVariation > 0f) k2 = Mathf.CeilToInt(k2 / (1f - ShrubTrunk.SplitNarrowest * Mathf.Clamp01(s.splitStrandVariation)));
            L = Mathf.Max(L, k2);
        }
        if (ShrubOlive.SectionActive(s)) L = Mathf.Max(L, ShrubOlive.Lobes(s, level, isRoot));   // Task 13
        return Mathf.Min(L, sides / 2);
    }

    // The fastest twist (turns / m) any axis of these settings gets (rate x (1 + jitter / 2)); 0 with gnarl off.
    // With variation (Task 3d) x the largest rate factor 1 + 1.25 variation.
    internal static float MaxRate(ShrubBuildSettings s) =>
        Active(s) ? Mathf.Abs(s.gnarlTwistTurnsPerMetre) * (1f + 0.5f * Mathf.Abs(s.gnarlTwistJitter))
                    * (s.gnarlTwistVariation > 0f ? 1f + VariationGain * Mathf.Clamp01(s.gnarlTwistVariation) : 1f) : 0f;

    // Rings per segment with twist: the wood may turn at most ~0.9 x half a lobe period between rings, else a slot's
    // edge joins a ridge to its neighbour on the next ring and the spiral breaks up or reads backwards. Raises m up to
    // 2 x maxRings; gnarl off / no twist / round / not deformed: m unchanged.
    // split: the segment overlaps its axis' split span.
    // rateMax >= 0: the segment's own largest |rate| (irregular twist, AxisRateMax) instead of the settings' bound.
    // turn: the bound as a share of half a lobe period (AliasTurn 0.9 = no alias; LOD0 NearTwistTurn, see there); the cap
    // grows with 0.9 / turn so the stricter bound is not cut off by it.
    internal static int TwistRings(ShrubBuildSettings s, int level, bool isRoot, float r0, int sides, float len, int m, int maxRings,
                                   bool split = false, float rateMax = -1f, float turn = AliasTurn)
    {
        float rate = rateMax >= 0f && Active(s) ? rateMax : MaxRate(s);
        if (rate <= 0f || level > Mathf.Clamp(s.gnarlMaxLevel, 0, 2) || r0 < Mathf.Max(0f, s.gnarlMinRadius)) return m;
        int L = Lobes(s, level, isRoot, sides, split);
        if (L <= 0) return m;
        turn = Mathf.Clamp(turn, 0.05f, AliasTurn);
        float spacing = turn / (2f * rate * L);   // turn per ring 2 pi rate d <= turn x pi / L
        int cap = Mathf.CeilToInt(2 * Mathf.Max(1, maxRings) * AliasTurn / turn - 1e-3f);
        return Mathf.Max(m, Mathf.Min(Mathf.CeilToInt(len / spacing), cap));
    }

    // The twist resamples each ring (slots keep their direction, the wood turns through them), and the mesh interpolates
    // linearly between rings: an L-lobed section turned by q x half a lobe period between two rings is, halfway, the mean
    // of two copies phase-shifted by q pi, so its ridges keep only |cos(q pi / 2)| of their depth there. At AliasTurn 0.9
    // that is 0.16: on strongly twisted trunks every ring showed as a horizontal band where the ridges came back (look
    // round 1). LOD0 (seen up close) works to NearTwistTurn 0.35 (ridges keep >= 0.85 of their depth between rings);
    // LOD1 / Far keep the alias bound.
    internal const float AliasTurn = 0.9f;
    internal const float NearTwistTurn = 0.35f;

    // ---- per vertex --------------------------------------------------------------------------------------------

    // a non-ring vertex: turned rigidly about T by the twist, pushed by its own (pre-twist) wood
    static Vector3 MoveRigid(in Field f, ShrubSegment[] segs, int si, float t, Vector3 p, out Vector3 T, out float theta)
    {
        ShrubSegment g = segs[si];
        Centre(in f, g, si, t, p, out Vector3 c, out T);
        Vector3 rel = p - c;
        float sAx = Vector3.Dot(rel, T);
        Vector3 rad = rel - T * sAx;
        float rho = rad.magnitude;
        float tc = Mathf.Clamp01(t);
        float rb = Mathf.Max(1e-5f, Mathf.Lerp(g.axisRadius0.w, g.sideRadius1.w, tc));
        theta = TwistAt(in f, segs, si, t, sAx);
        if (rho < 1e-4f * rb) return p;   // on the axis (tip cap): nothing to turn or push
        Frame(g, T, out Vector3 e1, out Vector3 e2);
        float a = Mathf.Atan2(Vector3.Dot(rad, e2), Vector3.Dot(rad, e1));
        float push = PushCore(in f, g, si, tc, rb, rho, a, sAx, p.y);
        if (theta == 0f && push == 0f) return p;
        Vector3 dir = rad / rho;
        Vector3 rotated = dir * Mathf.Cos(theta) + Vector3.Cross(T, dir) * Mathf.Sin(theta);
        return c + T * sAx + rotated * (rho + push);
    }

    // The push (metres) of the wood at pre-twist angle a (segment frame), rest radius rho, sAx off the ring plane:
    // strength x (noise + features), soft-clamped to [PushMin, PushMax] x rb, then raised where a lateral's sunk start
    // needs room (guards).
    static float PushCore(in Field f, in ShrubSegment g, int si, float tc, float rb, float rho, float a, float sAx, float y)
    {
        float alongV = g.wind.y + tc * g.pivotLength.w + sAx;
        float ramp = Ramp(f.minR, rb);
        float strength = Mathf.Lerp(1f, f.topFactor, Mathf.Clamp01(y / f.lowHeight))
                       * (f.radiusExp > 0f ? Mathf.Pow(Mathf.Clamp01(rb / f.maxR0), f.radiusExp) : 1f)
                       * (g.level == 0 ? 1f : f.limbFactor) * ramp;
        float push = 0f;
        int k0 = f.featStart[si], k1 = k0 + f.featCount[si];
        if (strength > 0f)
        {
            float m = 0f;
            if (f.noise > 0f)
            {
                float rn = rho / rb;
                float w = f.w0[si] + Grain(g, tc) + sAx / rb;
                var q = new Vector3(Mathf.Cos(a) * rn / f.nAround[si], Mathf.Sin(a) * rn / f.nAround[si], w / f.nAlong[si]) + f.offset[si];
                if (f.warp > 0f)
                    q += f.warp * new Vector3(Noise(q + new Vector3(31.4f, 0f, 0f)), Noise(q + new Vector3(0f, 47.2f, 0f)), Noise(q + new Vector3(0f, 0f, 63.9f)));
                // normalised so the 1st / 99th percentiles sit near -1 / +1 (std ~0.45): gnarlNoise is the push of the
                // tallest common bulge
                float fbm = (Noise(q) + 0.5f * Noise(q * 2.03f + new Vector3(17.1f, 9.3f, 5.7f))) * (2.2f / 1.5f);
                // burls: bulges 1 x, hollows gnarlHollows x (smooth; 1 = symmetric, deep fluting between the bulges)
                float ha = 0.5f * (1f + f.hollows), hb = 0.5f * (1f - f.hollows);
                float shaped = ha * fbm + hb * (Mathf.Sqrt(fbm * fbm + 0.04f) - 0.2f);
                m += rb * f.noise * shaped;
            }
            for (int k = k0; k < k1; k++)
                if (f.feats[k].kind != 3) m += FeatureAt(in f.feats[k], a, alongV);   // the cavity (ShrubOlive.KindCavity): its lip only
            // the deepest hollow is PushMin x rb; where the rest wood lies closer to the axis than half rb (a split's
            // clefts, Task 3b) it shrinks with it, so the bark never crosses the axis (sections otherwise stay >= 0.55 rb)
            float lo = PushMin * rb * Mathf.Max(1e-3f, Mathf.Min(1f, rho / (0.5f * rb)));
            push = SoftClamp(strength * m, lo, PushMax * rb);
        }
        if (f.olive || f.knotHole > 0f)
        {
            // Task 13: cavities sink past the clamp's floor (a deep hollow), never closer than 0.15 rb to the axis;
            // round 4: so do the knot holes (an open knot's socket inside its lip ring, knotHoleDepth x its size)
            float cav = 0f;
            for (int k = k0; k < k1; k++)
            {
                int kind = f.feats[k].kind;
                if (kind == ShrubOlive.KindCavity)
                {
                    float x = FeatureDist(in f.feats[k], a, alongV);
                    if (x < 1f) cav = Mathf.Max(cav, f.feats[k].height * ShrubOlive.CavityBasin(x));
                }
                else if (kind == 4 && f.feats[k].widen > 0.5f)
                {
                    // a smooth bowl over the whole socket (>= HoleSteps ring steps wide), depth knotHole x the knot's size
                    float x = FeatureDist(in f.feats[k], a, alongV) / HoleR;
                    if (x < 1f) cav = Mathf.Max(cav, f.knotHole * f.feats[k].halfUp * ShrubOlive.Cos2(x));
                }
            }
            if (cav > 0f) push -= Mathf.Min(cav * ramp, Mathf.Max(0f, rho + push - 0.15f * rb));
        }
        // guards: never closer to the axis than a lateral's sunk start needs (flat window, cos^2 fade beyond it; on a
        // split stem only on the sunk start's side, in twisted wood: pre-twist angle a shows at a + twist)
        float twistHere = 0f; bool haveTwist = false;
        for (int k = k0; k < k1; k++)
        {
            ref readonly Feature ft = ref f.feats[k];
            if (ft.kind != 3) continue;
            float dl = Mathf.Abs(alongV - ft.along) - ft.halfUp;
            float wgt = dl <= 0f ? 1f : Cos2(dl / ft.halfDown);
            if (wgt <= 0f) continue;
            if (ft.halfAround > 0f)
            {
                if (!haveTwist)
                {
                    haveTwist = true;
                    if (f.variation > 0f) twistHere = f.rate[si] != 0f ? TwistCore(in f, g, si, tc, sAx) : 0f;
                    else if (f.rate[si] != 0f)
                        twistHere = -2f * Mathf.PI * (f.twistEnd[si] + f.rate[si] * (g.pivotLength.w * RampIntegral(f.minR, g, tc) - Ramp(f.minR, rb) * sAx));
                }
                float da = Mathf.Abs(Mathf.Repeat(a + twistHere - ft.angle + Mathf.PI, 2f * Mathf.PI) - Mathf.PI);
                if (da > ft.widen) wgt *= Cos2((da - ft.widen) / (ft.halfAround - ft.widen));
                if (wgt <= 0f) continue;
            }
            float lack = ft.height - (rho + push);
            if (lack > 0f) push += wgt * lack;
        }
        return push;
    }

    static float FeatureAt(in Feature ft, float a, float alongV)
    {
        float dl = alongV - ft.along;
        if (dl > ft.halfUp || dl < -ft.halfDown) return 0f;
        float da = Mathf.Repeat(a - ft.angle + Mathf.PI, 2f * Mathf.PI) - Mathf.PI;
        if (ft.kind == 2)
        {
            float fa;
            if (dl >= 0f) { float x = dl / ft.halfUp; fa = Cos2(x); }
            else
            {
                float x = -dl / ft.halfDown;
                fa = ft.tail > 0f ? 1f - ft.tail * x : (1f - x) * (1f - x) * (1f + 2f * x);
                float hw = ft.halfAround * (1f + ft.widen * x);
                return ft.height * fa * Cos2(Mathf.Abs(da) / hw);
            }
            return ft.height * fa * Cos2(Mathf.Abs(da) / ft.halfAround);
        }
        float y = dl / (dl >= 0f ? ft.halfUp : ft.halfDown);
        float xa = da / ft.halfAround;
        float d2 = xa * xa + y * y;
        if (d2 >= 1f) return 0f;
        float d = Mathf.Sqrt(d2);
        if (ft.kind == ShrubOlive.KindPrune) return ft.height * ShrubOlive.PruneProfile(d);   // Task 13
        if (ft.kind == ShrubOlive.KindCavity) return ft.height * ShrubOlive.CavityLip(d);
        float prof = Cos2(d);
        if (ft.kind == 1 && d < 0.55f) prof -= 1.8f * Cos2(d / 0.55f);   // a hollow inside a rim: an old branch stub
        else if (ft.kind == 4)
            // open knot (SpeedTree Outer lip, Inner, Core): a lip ring at 0.65, a dish inside it, a small stub in the core
            prof = Cos2(Mathf.Abs(d - 0.65f) / 0.35f) - 0.8f * Cos2(d / 0.45f) + 0.3f * Cos2(d / 0.18f);
        else if (ft.kind == 5)
            // healed scar: a low mound with a rolled lip, a shallow dimple where the stub was
            prof = 0.55f * prof + 0.5f * Cos2(Mathf.Abs(d - 0.55f) / 0.3f) - 0.45f * Cos2(d / 0.32f);
        else if (ft.kind == 6)
            // burl: a dome, lumpy (two crossed waves of random phase)
            prof = Mathf.Sqrt(prof) * prof * (1f + 0.3f * (Mathf.Sin(5.1f * xa + ft.widen) + Mathf.Sin(4.3f * y + ft.tail)));
        return ft.height * prof;
    }

    // cos^2(pi/2 x) for |x| < 1, else 0
    static float Cos2(float x)
    {
        if (x >= 1f) return 0f;
        float c = Mathf.Cos(0.5f * Mathf.PI * x);
        return c * c;
    }

    // The vertex's ring centre and direction: SweepAxis' Hermite through the segment's ends, or the segment line (an
    // axis swept straight at this LOD) - whichever ring plane the vertex lies in. At t = 0 of an axis both agree, and
    // a sunk start ring lies on the same line (its offset along T stays the along offset).
    static void Centre(in Field f, ShrubSegment g, int si, float t, Vector3 p, out Vector3 c, out Vector3 T)
    {
        Vector3 a = g.pivotLength, ax = g.axisRadius0;
        float len = g.pivotLength.w;
        Vector3 cl = a + ax * (len * t);
        if (len < 1e-6f) { c = cl; T = ax; return; }
        Vector3 b = a + ax * len;
        ShrubBuild.Hermite(a, b, f.tan0[si] * len, f.tan1[si] * len, t, out Vector3 ch, out Vector3 th);
        th = th.sqrMagnitude < 1e-10f ? ax : th.normalized;
        float eh = Mathf.Abs(Vector3.Dot(p - ch, th)), el = Mathf.Abs(Vector3.Dot(p - cl, ax));
        if (eh <= el) { c = ch; T = th; } else { c = cl; T = ax; }
    }

    // The ring centre and direction Deform uses for a bark vertex at p of segment si at t (tests and tools).
    internal static void RingCentre(in Field f, ShrubSegment[] segs, int si, float t, Vector3 p, out Vector3 c, out Vector3 T) =>
        Centre(in f, segs[si], si, t, p, out c, out T);

    // the segment's frame around T: its seam side vector made perpendicular to T, and T x that
    static void Frame(in ShrubSegment g, Vector3 T, out Vector3 e1, out Vector3 e2)
    {
        Vector3 side = g.sideRadius1;
        e1 = side - T * Vector3.Dot(side, T);
        if (e1.sqrMagnitude < 1e-8f) e1 = Vector3.Cross(T, Mathf.Abs(T.x) < 0.9f ? Vector3.right : Vector3.up);
        e1.Normalize();
        e2 = Vector3.Cross(T, e1);
    }

    static Vector3 NodeTangent(Vector3 dPrev, Vector3 dNext)
    {
        Vector3 m = dPrev + dNext;
        return m.sqrMagnitude > 1e-8f ? m.normalized : dNext;
    }

    // grain coordinate from the pivot to t: integral of ds / r over the segment's linear taper (radii)
    static float Grain(in ShrubSegment g, float t)
    {
        float r0 = Mathf.Max(1e-5f, g.axisRadius0.w), r1 = Mathf.Max(1e-5f, g.sideRadius1.w), len = g.pivotLength.w;
        if (Mathf.Abs(r0 - r1) < 1e-4f * r0) return len * t / r0;
        float rt = Mathf.Lerp(r0, r1, t);
        return len * (Mathf.Log(r0) - Mathf.Log(rt)) / (r0 - r1);
    }

    // the LOD0 ring step along a segment (SweepAxis' ring count)
    static float Step(in ShrubSegment g, ShrubBuildSettings s, bool straight)
    {
        float len = g.pivotLength.w;
        if (straight) return len;
        float spacing = Mathf.Max(s.ringSpacingMin, s.ringSpacingRadii * RAvg(g));
        int m = Mathf.Clamp(Mathf.CeilToInt(len / Mathf.Max(1e-6f, spacing)), 1, Mathf.Max(1, s.maxRingsPerSegment));
        return len / m;   // (twist may add rings, TwistRings: this LOD0 step is then an upper bound, which is the safe side)
    }

    static float RAvg(in ShrubSegment g) => 0.5f * (g.axisRadius0.w + g.sideRadius1.w);

    // 0 at gnarlMinRadius, 1 from twice it (smooth)
    static float Ramp(float minR, float rb)
    {
        if (minR <= 0f) return 1f;
        float x = Mathf.Clamp01((rb - minR) / minR);
        return x * x * (3f - 2f * x);
    }


    static Vector3 Rotate(Vector3 v, Vector3 axis, float theta)
    {
        if (theta == 0f) return v;
        float c = Mathf.Cos(theta), s = Mathf.Sin(theta);
        return v * c + Vector3.Cross(axis, v) * s + axis * (Vector3.Dot(axis, v) * (1f - c));
    }

    // identity up to ClampKnee (3/4) of either limit, then an exponential approach to it (continuous slope)
    static float SoftClamp(float x, float lo, float hi)
    {
        float kh = ClampKnee * hi, kl = ClampKnee * lo;          // knees (kl < 0)
        float rh = hi - kh, rl = kl - lo;                        // what is left above / below them (> 0)
        if (x > kh) return hi - rh * Mathf.Exp(-(x - kh) / rh);
        if (x < kl) return lo + rl * Mathf.Exp((x - kl) / rl);
        return x;
    }

    static void Locate(List<int> chain, ShrubSegment[] segs, float sOff, out int si, out float t)
    {
        float acc = 0f;
        for (int k = 0; k < chain.Count; k++)
        {
            int c = chain[k];
            float l = segs[c].pivotLength.w;
            if (sOff <= acc + l || k == chain.Count - 1)
            {
                si = c;
                t = l > 1e-6f ? Mathf.Clamp01((sOff - acc) / l) : 1f;
                return;
            }
            acc += l;
        }
        si = chain[0]; t = 0f;
    }

    // ---- 3D gradient noise (Perlin, 12 edge gradients, quintic fade): about -1..1 ------------------------------------

    static float Noise(Vector3 q)
    {
        float fx = Mathf.Floor(q.x), fy = Mathf.Floor(q.y), fz = Mathf.Floor(q.z);
        int ix = (int)fx, iy = (int)fy, iz = (int)fz;
        float x = q.x - fx, y = q.y - fy, z = q.z - fz;
        float u = Fade(x), v = Fade(y), w = Fade(z);
        float n000 = Grad(ix, iy, iz, x, y, z), n100 = Grad(ix + 1, iy, iz, x - 1f, y, z);
        float n010 = Grad(ix, iy + 1, iz, x, y - 1f, z), n110 = Grad(ix + 1, iy + 1, iz, x - 1f, y - 1f, z);
        float n001 = Grad(ix, iy, iz + 1, x, y, z - 1f), n101 = Grad(ix + 1, iy, iz + 1, x - 1f, y, z - 1f);
        float n011 = Grad(ix, iy + 1, iz + 1, x, y - 1f, z - 1f), n111 = Grad(ix + 1, iy + 1, iz + 1, x - 1f, y - 1f, z - 1f);
        float x00 = n000 + (n100 - n000) * u, x10 = n010 + (n110 - n010) * u;
        float x01 = n001 + (n101 - n001) * u, x11 = n011 + (n111 - n011) * u;
        float y0 = x00 + (x10 - x00) * v, y1 = x01 + (x11 - x01) * v;
        return y0 + (y1 - y0) * w;
    }

    static float Fade(float t) => t * t * t * (t * (t * 6f - 15f) + 10f);

    static float Grad(int ix, int iy, int iz, float x, float y, float z)
    {
        uint h = Hash(Hash(Hash((uint)ix, 0x3C6Fu) ^ (uint)iy, 0x91E1u) ^ (uint)iz, 0x6A3Du) % 12u;
        switch (h)
        {
            case 0: return x + y;
            case 1: return -x + y;
            case 2: return x - y;
            case 3: return -x - y;
            case 4: return x + z;
            case 5: return -x + z;
            case 6: return x - z;
            case 7: return -x - z;
            case 8: return y + z;
            case 9: return -y + z;
            case 10: return y - z;
            default: return -y - z;
        }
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

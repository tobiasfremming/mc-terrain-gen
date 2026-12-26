using System;
using System.Globalization;
using System.Text;
using UnityEngine;

// Plants of few, large leaves: palms, tree ferns, bananas, monsteras, gingers, bamboo. Metres and degrees, not shares of the
// height: these plants keep their size. Plain data, any thread. FrondGrammar turns it into an L-system whose leaves stand
// exactly where they are put (ShrubBuildSettings.placedLeaves).
[Serializable]
public class FrondRecipe
{
    [Header("Stems")]
    public int stems = 1;
    [Tooltip("The stems stand within this far of the middle.")] public float clump = 0f;
    [Tooltip("0: the leaves come straight from the ground.")] public float height = 0f;
    public float radius = 0.1f;
    [Tooltip("Thickness at the ground, over the radius.")] public float foot = 1.3f;
    public float lean = 0f;
    [Tooltip("How far a leaning stem has stood up again at its top, 0..1.")] public float rights = 0f;
    public float kink = 2f;
    public int joints = 8;
    [Tooltip("A smooth green sheath over the top of the stem, this long.")] public float shaft = 0f;

    [Header("Leaves")]
    [Tooltip("Leaves of a crown, for each stem. With along: one at every joint instead.")] public int leaves = 12;
    [Tooltip("The leaves stand along the stem from this share of its height, not in a crown at its top. 0: a crown.")] public float along = 0f;
    [Tooltip("How far round the stem the next leaf stands. 180: two rows, a flat fan.")] public float turn = 137.5f;
    [Tooltip("From upright, of the youngest leaf (the top one).")] public float young = 15f;
    public float old = 80f;
    [Tooltip("The stalk before the blade.")] public float stalk = 0.5f;
    public float thick = 0.01f;
    public int bends = 3;
    [Tooltip("How far the whole leaf bends down along its length.")] public float sag = 20f;
    [Tooltip("Sizes differ by this share.")] public float vary = 0.15f;

    [Header("A single blade at the end of the stalk (rachis 0)")]
    public float blade = 0.5f;
    [Tooltip("How far the blade hangs from the line of its stalk.")] public float face = 40f;

    [Header("Or leaflets along it")]
    public float rachis = 0f;
    public int ribs = 6, pairs = 3;
    public float leaflet = 0.3f, angle = 55f, lift = 0.1f;
    [Tooltip("Length of the leaflets from the first to the last.")] public float[] outline = { 0.55f, 1f, 1f, 0.75f, 0.35f };

    [Header("Flower or fruit stalks, for each stem")]
    public int blooms = 0;
    public float bloom = 0.5f, bloomAt = 20f, bloomSag = 15f;

    // About how high it stands
    public float Height
    {
        get
        {
            float leaf = stalk + (rachis > 0f ? 0.8f * rachis : blade * Mathf.Cos(Mathf.Min(face, 90f) * Mathf.Deg2Rad));
            float crown = leaf * Mathf.Cos(Mathf.Min(young + 0.35f * sag, 80f) * Mathf.Deg2Rad);
            return height * Mathf.Cos(lean * (1f - 0.6f * rights) * Mathf.Deg2Rad) + shaft + (along > 0f ? 0.5f : 1f) * crown;
        }
    }
}

// A FrondRecipe -> L-system text.
//   A(n)      the stems, set out round the middle
//   T(i, z)   a stem, joint by joint (z its height over the recipe's); with along, a leaf at each joint
//   K(n)      the crown: leaf n at its place round the stem and its angle from upright, the oldest lowest
//   S(j, z)   a leaf's stalk; then its blade V, or D(j, z): the midrib with a V of leaflet pairs on every piece
//   G(b)      the flower stalks; W marks the tip that bears
public static class FrondGrammar
{
    static string N(float v) => v.ToString("0.#####", CultureInfo.InvariantCulture);

    public static string Compose(FrondRecipe r)
    {
        var b = new StringBuilder(4096);
        void Def(string name, float v) => b.Append("#define ").Append(name).Append(' ').Append(N(v)).Append('\n');
        int stems = Mathf.Max(1, r.stems), joints = Mathf.Max(1, r.joints), leaves = Mathf.Max(1, r.leaves), bends = Mathf.Max(1, r.bends), ribs = r.rachis > 0f ? Mathf.Max(1, r.ribs) : 0;
        bool stem = r.height > 0f, along = stem && r.along > 0f;
        float whole = Mathf.Max(0.02f, r.stalk) + r.rachis, part = Mathf.Max(0.02f, r.stalk) / whole;   // the stalk's share of the bend
        Def("STEMS", stems); Def("CLUMP", r.clump); Def("H", r.height); Def("DIA", 2f * r.radius); Def("LEAN", r.lean); Def("RIGHTS", 1f - Mathf.Pow(1f - Mathf.Clamp(r.rights, 0f, 0.99f), 1f / joints)); Def("KINK", r.kink);
        Def("JN", joints); Def("LEAVES", leaves); Def("FROM", r.along); Def("TURN", r.turn); Def("YOUNG", r.young); Def("OLD", r.old);
        Def("STALK", Mathf.Max(0.02f, r.stalk)); Def("THICK", 2f * r.thick); Def("BENDS", bends); Def("SAGA", r.sag * (ribs > 0 ? part : 1f)); Def("SAGB", r.sag * (1f - part)); Def("VARY", r.vary);
        Def("BLADE", r.blade); Def("FACE", r.face); Def("RACHIS", r.rachis); Def("RIBS", Mathf.Max(1, ribs)); Def("PAIRS", r.pairs); Def("LEAFLET", r.leaflet); Def("ANGLE", r.angle); Def("LIFT", r.lift);
        Def("BLOOMS", r.blooms); Def("BLOOM", r.bloom); Def("BLOOMAT", r.bloomAt); Def("BLOOMSAG", r.bloomSag); Def("SHAFT", r.shaft);
        b.Append("#curve girth ").Append(N(r.foot)).Append(' ').Append(N(1f + 0.25f * (r.foot - 1f))).Append(" 1 0.97 0.94 0.9 0.85\n#curve size");
        foreach (float v in r.outline) b.Append(' ').Append(N(v));
        string spread = stems > 1 && r.clump > 0f ? "&(90) f(CLUMP*sqrt((n+0.5)/STEMS)*rand(0.75,1.1)) ^(90) " : "";
        b.Append("\n#axiom: /(rand(360)) A(0)\nA(n) : n < STEMS -> [ /(n*137.5+rand(-30,30)) ").Append(spread).Append("&(LEAN*rand(0.6,1.35)) ").Append(stem ? "!(DIA*" + N(r.foot) + ") T(0, rand(" + (stems > 1 ? "0.65" : "0.93") + ",1.06))" : "!(THICK) K(0)").Append(" ] A(n+1)\nA(n) : n >= STEMS -> \n");
        const string leaf = "S(0, rand(1-VARY,1+VARY)";
        if (stem)
        {
            const string grow = "!(DIA*girth((i+1)/JN)) F(H*z/JN*rand(0.9,1.1)) ";
            const string on = "~(RIGHTS) &(rand(-KINK,KINK)) +(rand(-KINK,KINK)) T(i+1, z)\n";
            if (along)
            {
                b.Append("T(i,z) : i < JN && (i+1)/JN < FROM -> ").Append(grow).Append(on);
                b.Append("T(i,z) : i < JN && (i+1)/JN >= FROM -> ").Append(grow).Append("[ /(i*TURN+rand(-10,10)) &(OLD+(YOUNG-OLD)*((i+1)/JN-FROM)/max(0.01,1-FROM)+rand(-7,7)) $ ").Append(leaf).Append("*(1-0.3*((i+1)/JN)^3)) ] ").Append(on);
                b.Append("T(i,z) : i >= JN -> G(0)\n");
            }
            else
            {
                b.Append("T(i,z) : i < JN -> ").Append(grow).Append(on).Append("T(i,z) : i >= JN -> ");
                if (r.shaft > 0f) b.Append("[ &(0.5) !(DIA*0.98) F(SHAFT*0.5) !(DIA*0.55) F(SHAFT*0.5) K(0) ]\n"); else b.Append("K(0)\n");
            }
        }
        // the youngest are not full-grown
        b.Append("K(n) : n < LEAVES -> [ /(n*TURN+rand(-9,9)) &(YOUNG+(OLD-YOUNG)*(n/max(1,LEAVES-1))^0.85+rand(-6,6)) $ ").Append(leaf).Append("*min(1,0.72+n/LEAVES)) ] K(n+1)\nK(n) : n >= LEAVES -> G(0)\n");
        b.Append("S(j,z) : j < BENDS -> !(THICK*z*(1-0.3*j/BENDS)) F(STALK*z/BENDS) &(SAGA/BENDS*rand(0.6,1.4)) +(rand(-4,4)) $ S(j+1, z)\n");
        if (ribs > 0)
        {
            b.Append("S(j,z) : j >= BENDS -> D(0, z)\n");
            b.Append("D(j,z) : j < RIBS -> !(THICK*z*(0.7-0.55*(j+1)/RIBS)) F(RACHIS*z/RIBS) V(LEAFLET*z*size((j+0.5)/RIBS)*rand(0.95,1.05), 1.3, PAIRS, ANGLE*(1.15-0.45*(j+0.5)/RIBS), LIFT) &(SAGB/RIBS*rand(0.6,1.4)*(0.5+j/RIBS)) +(rand(-3,3)) $ D(j+1, z)\n");
            b.Append("D(j,z) : j >= RIBS -> V(LEAFLET*z*size(1)*0.9, 1.3, 0, 0, 0)\n");
        }
        else b.Append("S(j,z) : j >= BENDS -> &(FACE*rand(0.8,1.2)) \\(rand(-16,16)) V(BLADE*z, 1.3, 0, 0, 0)\n");
        b.Append("G(b) : b < BLOOMS -> [ /(b*137.5+rand(-30,30)) &(BLOOMAT*rand(0.8,1.2)) $ !(THICK) F(BLOOM*0.5) &(BLOOMSAG*rand(0.7,1.3)) !(THICK*0.7) F(BLOOM*0.5) W ] G(b+1)\nG(b) : b >= BLOOMS -> \n");
        b.Append("#iterations: ").Append(stems + (stem ? joints : 0) + leaves + bends + ribs + r.blooms + 12).Append('\n');
        return b.ToString();
    }

    // The template's build settings for such a plant. Any thread
    public static void Tune(ShrubBuildSettings s, FrondRecipe r)
    {
        PlantBook.Slender(s);
        s.placedLeaves = true; s.radiusScale = 1f; s.heightRange = new Vector2(0.01f, 1000f);   // as drawn, metres
        s.clumpCards = s.crownField = s.cloudClumps = s.twigCards = s.frondCards = s.jointFillet = s.leafBlobs = false;
        s.leavesPerTwigMetre = 0f; s.leafletsPerLeaf = Vector2Int.one; s.leafCrownShade = 0.75f; s.crownNormalBlend = s.crownPuffiness = s.crownLobeRadius = 0f;
        s.bladeLength = (r.rachis > 0f ? r.leaflet : r.blade) * new Vector2(0.8f, 1.2f);
        s.gnarlTwistTurnsPerMetre = s.gnarlNoise = s.knotsPerMetre = s.knotBranchBase = s.sinew = s.splitDepth = s.ridgeDepth = s.buttressFlare = s.forkSwell = 0f;
        s.ringSidesByLevel = new[] { 14, 7, 6, 5, 4 }; s.ringSidesLod1 = new[] { 8, 5, 4, 3, 3 }; s.ringSidesLod2 = new[] { 5, 3, 3, 3, 3 };
        if (r.height <= 0f || r.radius < 0.04f) { s.ringSidesByLevel[0] = 7; s.ringSidesLod1[0] = 5; s.ringSidesLod2[0] = 3; }
        s.maxRingsPerSegment = 3; s.minRadius = 0.0012f; s.lumpAmplitude = 0.03f; s.ovality = 0.03f; s.collar = 0.35f; s.rootFlare = 0.12f; s.rootSink = 0.12f; s.straightBelowRadius = 0.003f; s.smoothCentreline = true;
        // stems stand firm, leaves nod: level 0 the stem (or the stalk of a leaf from the ground), 3 the stalks
        s.windBendByLevel = new Vector4(r.height > 0f ? 0.05f : 0.35f, 0.2f, 0.2f, 0.22f); s.windFrequencyByLevel = new Vector4(0.6f, 0.7f, 0.7f, 0.6f); s.windTurbulenceByLevel = new Vector4(0.5f, 0.6f, 0.6f, 0.6f);
        s.berriesOnTwigs = false; s.partGroundClearance = 0.02f;
    }
}

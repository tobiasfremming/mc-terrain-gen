using System.Globalization;
using System.Text;
using UnityEngine;

// A TreeRecipe -> L-system source text. The parts are pieces of grammar that only meet at hook symbols, so any trunk goes
// with any layout and any twigs. Any thread.
//
//   trunk    X -> T...      drops Y(i, p) at every crown internode: node i, azimuth p
//   layout   Y(i, p)        opens one or more branches with C(u), u = 0 the lowest .. 1 the top
//   crown    C(u)           how far the branch reaches and climbs (reach curve, lift, flat top) -> D -> L
//            ~ first: a branch is aimed in the world's frame, not the leaning stem's
//   branch   L(...)         a limb: arch + one curve of the library + kinks that find their way back; Z at every fork
//   twigs    Z(...)         the fork, ending in V(r, e) foliage (ShrubBuild runs the leafy twigs into it)
//
// Angles in degrees. e is a limb's estimated elevation: "$ &(e) +(a) ^(b)" lays the fork level, turns it round the world's
// vertical and lifts it again. A kink is drawn one segment ahead and carried (dp, dy), so the next one can undo part of it:
// limbs are crooked but end where the crown wants them. Formulas from ProcThreeTree's grow.js (MIT, THIRD_PARTY.md).
public static class TreeGrammar
{
    public const int BoleSegments = 4;

    public static string Compose(TreeRecipe recipe)
    {
        TreeRecipe r = recipe.Grown();
        bool tiers = r.layout == TreeLayout.Tiers, pairs = r.layout == TreeLayout.Opposite;
        bool spreading = r.trunk == TreeTrunk.Spreading;   // its crown is a few heavy limbs that divide, not many branches on a pole
        int stems = r.trunk == TreeTrunk.Single || spreading ? 1 : Mathf.Clamp(r.stems, 2, 7);
        int perNode = tiers ? Mathf.Max(2, r.perTier) : pairs ? 2 : 1;
        int nodes = spreading ? Mathf.Max(1, Mathf.RoundToInt(Mathf.Clamp(r.stems, 2, 7) / (float)perNode)) : Mathf.Max(2, Mathf.RoundToInt(r.branches / (float)(perNode * stems)));
        int forks = Mathf.Max(2, r.forks);
        float fs = Mathf.Clamp(r.forkStart, 0f, 0.8f);
        int bare = Mathf.Clamp(Mathf.RoundToInt(forks * fs / (1f - fs)), 1, 8);
        float wild = Mathf.Clamp01(r.wildness);

        var b = new StringBuilder(8192);
        void Def(string name, float v) => b.Append("#define ").Append(name).Append(' ').Append(N(v)).Append('\n');
        Def("H", r.height);
        Def("DIA", 2f * r.radius * r.height);
        Def("START", r.start);
        Def("STEM", spreading ? r.start + 0.1f : Mathf.Max(r.stem, r.start + 0.05f));   // spreading: only how far strands may hang
        Def("NB", BoleSegments);
        Def("NODES", nodes);
        Def("STEMS", stems);
        Def("STEMW", stems == 1 ? 1f : Mathf.Pow(1f / stems, 0.42f));   // pipe model
        Def("LEAN", r.leanDegrees);
        Def("KT", Mathf.Min(2f, 20f * r.bend) + 11f * r.bend * (1f + wild) + 14f * wild * wild);
        Def("UPRIGHT", Mathf.Clamp01(r.aimForLight));
        Def("PER", perNode);
        Def("SPREAD", r.spread);
        Def("LIFT", r.lift);
        Def("FLAT", Mathf.Clamp01(r.flatTop));
        Def("FAN", Mathf.Clamp01(r.fan));
        Def("DROP", r.lowerDrop);
        Def("ARCH", r.arch);
        Def("IRR", 0.11f + 0.28f * r.irregularity + 0.2f * wild);
        Def("AZ", 8f + 22f * r.irregularity + 20f * wild);
        Def("NF", forks);
        Def("BARE", bare);
        Def("NSEG", bare + forks);
        Def("FLIFT", r.forkLift);
        Def("FLEN", r.forkLength);
        Def("KB", 3f + 14f * r.twist * (0.6f + 0.8f * wild));
        Def("CURVE", (0.35f + 2.6f * wild * wild) * (0.5f + r.twist));
        Def("DROOP", r.droop);
        Def("FOL", Mathf.Max(0f, r.foliage));
        Def("DEG", Mathf.Rad2Deg);
        float plain = r.straight * (1f - 0.85f * wild);   // a wild tree picks the bent curves more often
        float sum = 0f, total = Mathf.Max(1e-4f, plain + r.sBend + r.elbow + r.swoop + r.corkscrew);
        Def("Q1", (sum += plain) / total); Def("Q2", (sum += r.sBend) / total);
        Def("Q3", (sum += r.elbow) / total); Def("Q4", (sum += r.swoop) / total);
        Curve(b, "reach", r.reach, 0.8f);
        Curve(b, "girth", r.trunkShape, 1f);
        b.Append(BranchCurves).Append(Layout(r.layout));
        if (spreading) b.Append(Heavy(r)); else b.Append(Trunk(r.trunk)).Append(Crown);
        b.Append(Twigs(r.twigs, r.leafyShoots && !spreading));
        // X, bole, nodes, Y, C, D, limb, Z, fork and strand, with room to spare (extra passes change nothing)
        b.Append("#iterations: ").Append(BoleSegments + nodes + Mathf.Max(bare + forks, spreading ? 14 : 0) + 24).Append('\n');
        return b.ToString();
    }

    static string N(float v) => v.ToString("0.#####", CultureInfo.InvariantCulture);

    static void Curve(StringBuilder b, string name, float[] v, float fallback)
    {
        b.Append("#curve ").Append(name);
        if (v == null || v.Length == 0) b.Append(' ').Append(N(fallback));
        else foreach (float x in v) b.Append(' ').Append(N(x));
        b.Append('\n');
    }

    // The library: how far a limb points away from its straight line along its length, degrees at strength 1.
    // Rows: straight | S-bend | elbow | swoop (dips, then climbs) | corkscrew.
    const string BranchCurves = @"
#curve side 0 | 26 30 8 -22 -34 -26 -8 14 | -14 -16 -12 34 30 14 4 0 | 6 4 0 -4 -6 -6 -4 0 | 34 0 -34 0 34 0 -34 0 34
#curve rise 0 | 0 4 0 -4 0 4 0 | -6 -4 0 16 20 10 4 0 | -8 -26 -30 -14 8 26 34 30 | 0 30 0 -30 0 30 0 -30 0
";

    // T(i, k, dp, dy, p): internode i, thickness k, this internode's kink, azimuth of the next branch.
    const string TrunkRules = @"
T(i,k,dp,dy,p) : i < NB -> !(DIA*k*girth((i+1)/NB*START)) F(H*START/NB*rand(0.85,1.15)) &(dp) +(dy) T(i+1, k, rand(-KT,KT)-dp*0.6, rand(-KT,KT)-dy*0.6, p)
T(i,k,dp,dy,p) : i >= NB && i < NB+NODES -> !(DIA*k*girth(START+(1-START)*(i-NB+1)/(NODES+1))) F(H*(STEM-START)/(NODES+1)*rand(0.8,1.2)) Y(i-NB, k, p) &(dp) +(dy) T(i+1, k, rand(-KT,KT)-dp*0.6, rand(-KT,KT)-dy*0.6, p+TURN+rand(-AZ,AZ))
T(i,k,dp,dy,p) : i >= NB+NODES -> !(DIA*k*girth(1)) F(H*(STEM-START)/(NODES+1)) V(H*0.045*FOL, 1.2)
";

    static string Trunk(TreeTrunk t)
    {
        switch (t)
        {
            case TreeTrunk.Forked:   // one bole, then the leaders part and each carries its share of the crown
                return "\n#axiom: X\nX -> !(DIA) /(rand(360)) &(rand(0,LEAN)) B(0)\n" +
                       "B(i) : i < NB-1 -> !(DIA*girth((i+1)/NB*START)) F(H*START/NB*rand(0.85,1.15)) &(rand(-KT,KT)*0.5) +(rand(-KT,KT)*0.5) B(i+1)\n" +
                       "B(i) : i >= NB-1 -> A(1) &(rand(6,14)) T(NB-1, STEMW, 0, 0, rand(360))\n" +
                       "A(n) : n < STEMS -> [ /(n*360/STEMS+rand(-20,20)) &(rand(18,32)) T(NB-1, STEMW*rand(0.8,1), rand(-6,0), 0, rand(360)) ] A(n+1)\nA(n) : n >= STEMS -> $\n" + TrunkRules;
            case TreeTrunk.ManyStems:   // every stem from the ground
                return "\n#axiom: A(0)\nA(n) : n < STEMS -> [ !(DIA*STEMW) /(n*360/STEMS+rand(-25,25)) &(rand(6,14)+LEAN) T(0, STEMW*rand(0.7,1), 0, 0, rand(360)) ] A(n+1)\nA(n) : n >= STEMS -> $\n" + TrunkRules;
            default:
                return "\n#axiom: X\nX -> !(DIA) /(rand(360)) &(rand(0,LEAN)) T(0, 1, rand(-KT,KT), rand(-KT,KT), rand(360))\n" + TrunkRules;
        }
    }

    // Y(i, k, p): the branches of one node. TURN: how far round the next node's branch goes.
    static string Layout(TreeLayout l)
    {
        const string u = "min(1,max(0,(i+0.5+rand(-0.35,0.35))/NODES))";
        switch (l)
        {
            case TreeLayout.Tiers:
                return "\n#define TURN 41\nY(i,k,p) -> W(0, (i+0.5)/NODES, k, p)\n" +
                       "W(n,u,k,p) : n < PER -> [ /(p+n*360/PER+rand(-AZ,AZ)*0.6) C(u, k) ] W(n+1, u, k, p)\nW(n,u,k,p) : n >= PER -> \n";
            case TreeLayout.Opposite:
                return "\n#define TURN 90\nY(i,k,p) -> [ /(p) C(" + u + ", k) ] [ /(p+180+rand(-AZ,AZ)*0.4) C(" + u + ", k) ]\n";
            case TreeLayout.TwoSided:
                return "\n#define TURN 180\nY(i,k,p) -> [ /(p) C(" + u + ", k) ]\n";
            default:
                return "\n#define TURN 137.5\nY(i,k,p) -> [ /(p) C(" + u + ", k) ]\n";
        }
    }

    // The spreading tree: trunk and crown in one, from our own oak (Tools~/TreeAssets/oak.lsys). A short heavy trunk drops
    // its limbs one node after the other and goes on as the leader; every limb is a crooked walk that divides HF times and
    // its side limbs divide again; foliage sits in separate pads on spurs and tips, with sky between them.
    // K(k,l,w,r,i,v,fa,nf,d,u,q,g): k segments left, l length, w thickness, r rise per segment, i segments grown, v level
    // (0 leader, 1 limb, 2 side limb), fa segment of the next fork, nf forks left, d side, u height in the crown, q / g curve.
    // N: what sprouts on a segment. "$ ~(1) &(90)" lays the frame level in the limb's own direction, so any twigs fit.
    static string Heavy(TreeRecipe r)
    {
        bool leafy = r.twigs == TreeTwigs.Leafy;
        int n = Mathf.Clamp(r.forks + 3, 5, 12);   // segments of a limb
        float sum = (1f - Mathf.Pow(0.96f, n)) / 0.04f;
        float spur = Mathf.Clamp01((leafy ? 0.42f : 0.75f) * Mathf.Min(1.3f, 12f / n));
        const string row = "(step(q,Q1)+step(q,Q2)+step(q,Q3)+step(q,Q4))";
        string Bow(string curve) => "CURVE*0.6*(" + curve + "(" + row + ", (i+0.5)/HN) - (i > 0)*" + curve + "(" + row + ", max(0, i-0.5)/HN))";
        const string ramp = "*max(0.6, 2.5-0.4*k)";   // weak along the limb, stronger at its end: reach out level, then turn up
        const string wide = "!(w*rand(0.93,1.07)) ";
        string climb = "~(" + N(0.2f * Mathf.Clamp01(r.wildness) * Mathf.Clamp01(r.wildness)) + ") $ ^(r*rand(0.4,1.8)" + ramp + " + " + Bow("rise") + ")";
        // climb starts with ~: a wild limb may dive, but finds its way up again before the ground
        const string next = " N(i, v, w, d, u) K(k-1, l*0.96, w*0.94, r, i+1, v, fa, nf, -d, u, q, g)\n";
        const string walk = "K(k,l,w,r,i,v,fa,nf,d,u,q,g) : k > 0 && (v >= 2 || nf <= 0 || i != fa) : ";
        string tip = leafy ? "$ ^(8) V(PAD*rand(1,1.3)*FOL, rand(1.1,1.4))" : "$ ~(1) &(90) Z(0.9, PAD*2.4, w, 0, u, d) Z(0.9, PAD*2.2, w, 0, u, -d)";
        float rise = 12f * r.arch - 3f * r.droop - 4f * r.flatTop;
        return "\n#define HN " + n + "\n#define HF " + Mathf.Clamp(Mathf.RoundToInt(r.forks * 0.45f), 1, 5) +
            "\n#define SEG " + N(1.12f / sum) + "\n#define PAD " + N(0.082f * r.height) + "\n#define RISE0 " + N(0.6f + rise) + "\n#define RISE1 " + N(2.6f + rise) +
            "\n#define AWAY " + N(Mathf.Lerp(88f, 36f, r.lift) - 18f * r.flatTop) +
            "\n\n#axiom: X\nX -> !(DIA) /(rand(360)) &(rand(0,LEAN)) T(0, 1, rand(-KT,KT), rand(-KT,KT), rand(360))\n" +
            "T(i,k,dp,dy,p) : i < NB -> !(DIA*k) F(H*START/NB*rand(0.8,1.2)) &(dp) +(dy) T(i+1, k*0.97, rand(-KT,KT)-dp*0.6, rand(-KT,KT)-dy*0.6, p)\n" +
            "T(i,k,dp,dy,p) : i >= NB && i < NB+NODES -> !(DIA*k) F(H*START*0.13*rand(0.8,1.2)) Y(i-NB, k, p) &(dp) +(dy) T(i+1, k*0.9, rand(-KT,KT)-dp*0.6, rand(-KT,KT)-dy*0.6, p+TURN+rand(-AZ,AZ))\n" +
            "T(i,k,dp,dy,p) : i >= NB+NODES -> !(DIA*k) $ /(p) &(rand(10,28)) K(HN-floor(rand(0,1.99)), H*(1-START*1.4)*0.92*SEG, DIA*k*0.8, RISE1, 0, 0, floor(rand(2,3.99)), HF, 1, 1, rand(), 1)\n" +
            "C(u,k) -> ~(UPRIGHT) &(AWAY+DROP*25*(1-u)+rand(-13,13)) K(HN-floor(rand(0,2.99)), H*SPREAD*reach(u)*SEG*(1+IRR*0.6*rand(-1,1)), DIA*k*rand(0.6,0.75), rand(RISE0,RISE1), 0, 1, floor(rand(2,3.99)), HF, 1-2*step(rand(),0.5), u, rand(), 1-2*step(rand(),0.5))\n" +
            "K(k,l,w,r,i,v,fa,nf,d,u,q,g) : k > 0 && v < 2 && nf > 0 && i == fa -> " + wide + "F(l*rand(0.7,1.3)) /(rand(-50,50)) [ +(d*rand(28,48)) ^(rand(0,15)) K(max(2, k-floor(rand(1,2.99))), l*0.9*FLEN, w*rand(0.58,0.72), (1-v)*r+v*(r*0.5-0.5), 0, v+1, floor(rand(2,3.99)), max(1, HF-1), -d, u, rand(), d) ] -(d*rand(10,20)) $ ^(r*rand(0.5,1.5)" + ramp + ") K(k-1, l*0.96, w*0.88, r, i+1, v, fa+floor(rand(2,3.99)), nf-1, -d, u, q, g)\n" +
            walk + "0.75 -> " + wide + "F(l*rand(0.6,1.4)) &(rand(-KB,KB)) +(rand(-KB,KB)*1.45 + g*" + Bow("side") + ") /(rand(-40,40)) " + climb + next +
            walk + "0.25 -> " + wide + "F(l*rand(0.5,0.9)) $ +(d*KB*rand(1.6,3)) &(rand(-10,10)) " + climb + next +
            "K(k,l,w,r,i,v,fa,nf,d,u,q,g) : k <= 0 -> !(w*0.8) F(l*0.5) " + tip + "\n" +
            "N(i,v,w,d,u) : i+v*0.5 >= 1.6 : " + N(spur) + " -> [ $ ~(1) &(90) Z(rand(0.3,0.8), PAD*rand(1.6,2.3), max(w*0.6, DIA*0.03), 0, u, d) ]\n" +
            "N(i,v,w,d,u) : i+v*0.5 >= 1.6 : " + N(1.0001f - spur) + " -> $\nN(i,v,w,d,u) : i+v*0.5 < 1.6 -> $\n";
    }

    // C: reach and climb of the branch at u. D(u,k,x,y): out x, up y. L(i,l,w,a,u,q,g,dp,dy): segment i, segment length,
    // thickness, angle from the vertical, u, which curve (q) and to which side (g), this segment's kink.
    const string Crown = @"
C(u,k) -> ~(UPRIGHT) D(u, k, 0.77*H*SPREAD*reach(u)*max(0.3, 0.87+IRR*rand(-1,1)), 0.83*(lerp(H*(1-START-(STEM-START)*u)*(LIFT*(lerp(0.71,0.26,FAN)+lerp(0.27,0.92,FAN)*u)+0.15*u*(1-FAN)+0.115*rand(-1,1)), H*(0.94-0.12*u-START-(STEM-START)*u)*rand(1.05,1.2), FLAT) - DROP*H*SPREAD*reach(u)*(1-u)^2))
D(u,k,x,y) -> &(atan2(x,y)*DEG) L(0, sqrt(x*x+y*y)/NSEG*1.05, DIA*k*min(0.5-0.4*u, 0.85*girth(START+(1-START)*u)), atan2(x,y)*DEG, u, rand(), 1-2*step(rand(),0.5), 0, 0)
L(i,l,w,a,u,q,g,dp,dy) : i < NSEG -> !(w*(1-0.9*((i+1)/NSEG)^1.15)) $ ^((atan((ARCH*(1-0.55*u))*pi*cos(pi*(i+0.5)/NSEG))*DEG + CURVE*rise((step(q,Q1)+step(q,Q2)+step(q,Q3)+step(q,Q4)), (i+0.5)/NSEG)) - (i > 0)*(atan((ARCH*(1-0.55*u))*pi*cos(pi*(i-0.5)/NSEG))*DEG + CURVE*rise((step(q,Q1)+step(q,Q2)+step(q,Q3)+step(q,Q4)), (i-0.5)/NSEG)) + dp) +(g*CURVE*(side((step(q,Q1)+step(q,Q2)+step(q,Q3)+step(q,Q4)), (i+0.5)/NSEG) - (i > 0)*side((step(q,Q1)+step(q,Q2)+step(q,Q3)+step(q,Q4)), (i-0.5)/NSEG)) + dy) F(l*rand(0.75,1.25)) M(i, l*NSEG, w*(1-0.9*((i+1)/NSEG)^1.15), 90-a+(atan((ARCH*(1-0.55*u))*pi*cos(pi*(i+0.5)/NSEG))*DEG + CURVE*rise((step(q,Q1)+step(q,Q2)+step(q,Q3)+step(q,Q4)), (i+0.5)/NSEG)), u) L(i+1, l, w, a, u, q, g, rand(-KB,KB)*0.7-dp*0.55, rand(-KB,KB)-dy*0.55)
L(i,l,w,a,u,q,g,dp,dy) : i >= NSEG -> V(max(H*0.03, l*NSEG*0.13)*FOL, 1.3)
M(i,x,w,e,u) : i >= BARE -> Z((i-BARE+0.75)/NF, x, w, e, u, 1-2*(i%2))
M(i,x,w,e,u) : i < BARE -> $
";

    static string Twigs(TreeTwigs t, bool sprays)
    {
        // G(v,x,w,b,u): fork of length x at elevation b
        const string open = "\nZ(v,x,w,e,u,s) -> [ $ &(e) +(s*DEG*(0.32+(1-v)*1.19+rand(-0.35,0.35))) G(v, FLEN*max(0.046*H, x*(0.21+0.17*(1-v)))*rand(0.75,1.2), w*(0.62-0.2*v), ";
        switch (t)
        {
            case TreeTwigs.Weeping:   // the fork rises a little and lets long strands fall
                return open + "rand(5,35), u) ]\n" +
                       "G(v,x,w,b,u) -> !(w*0.8) ^(b) F(x*0.4) S(1, u) !(w*0.6) &(rand(5,20)) F(x*0.35) S(-1, u) &(b+rand(35,60)) V(H*DROOP*0.03*FOL, 1.5) P(0, w*0.4, min(H*DROOP*rand(0.12,0.42), 0.8*H*(START+(STEM-START)*u)))\n" +
                       "S(s,u) -> [ +(s*rand(40,100)) &(rand(50,75)) V(H*DROOP*0.03*FOL, 1.5) P(0, DIA*0.012, min(H*DROOP*rand(0.12,0.42), 0.8*H*(START+(STEM-START)*u))) ]\n" +
                       "P(n,w,l) : n < 4 -> !(w*(1-0.2*n)) F(l/4*rand(0.85,1.15)) $ &((82-24*n)*max(0,1-0.35*n)*0.5+rand(-6,6)) V(l*0.13*FOL, 1.5) P(n+1, w, l)\n" +
                       "P(n,w,l) : n >= 4 -> $\n";
            case TreeTwigs.Plates:   // flat, level sprays with air between the layers
                return open + "rand(-4,10)*FLIFT, u) ]\n" +
                       "G(v,x,w,b,u) -> !(w*0.8) ^(b) F(x*0.35) &(rand(-8,8)) +(rand(-KB,KB)) !(w*0.5) F(x*0.35) $ V(x*0.5*FOL, 1.25)\n";
            default:
                const string climb = "atan2(FLIFT*lerp(0.47+LIFT*0.55+0.52*rand(-1,1), 0.15+0.68*u+0.51*rand(-1,1)+0.17*sin(v*pi), FAN) - DROOP*0.9*(1-u)*(1-FAN), 0.87)*DEG, u) ]\n";
                if (sprays)   // a short bare foot, then one long spray: its leader is the rest of the fork, its shoots carry the leaves
                    return open + climb +
                       "G(v,x,w,b,u) -> !(w*0.8) ^(b*0.55) F(x*0.17*rand(0.7,1.3)) ^(b*0.45+rand(-KB,KB)) +(rand(-KB,KB)*1.2) !(w*0.6) F(x*0.17*rand(0.7,1.3)) $ &(rand(-KB,KB)) V((x*0.4+H*0.052)*FOL, 1.1)\n";
                return open + climb +
                       "G(v,x,w,b,u) -> !(w*0.8) ^(b*0.55) F(x*0.24*rand(0.7,1.3)) ^(b*0.5+rand(-KB,KB)*1.4) +(rand(-KB,KB)*1.6) !(w*0.6) F(x*0.24*rand(0.7,1.3)) $ &(rand(-KB,KB)*1.4+b*0.3) +(rand(-KB,KB)*1.6) !(w*0.4) F(x*0.22) V(x*0.46*FOL, 1.35)\n";
        }
    }
}

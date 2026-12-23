using System.Collections.Generic;
using LSystems;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace TerrainGen.Tests
{
    // GPU trees (plan 2026-12-23): oak + pines on the shrub system. One seed (23) per test; the shape is the user's call
    // (look checklist). Until the tree assets exist (Task 5+) these build the hazel grammar with tree knobs on a plain
    // ShrubBuildSettings through ShrubBuild.BuildFromSkeleton.
    public class TreeTests
    {
        const string HazelPath = "Assets/TerrainGen/Config/Shrub/HazelShrub.asset";
        const uint Seed = 23u;

        static LSkeleton HazelSkeleton()
        {
            var sp = AssetDatabase.LoadAssetAtPath<ShrubSpecies>(HazelPath);
            Assert.That(sp, Is.Not.Null, HazelPath);
            Assert.That(sp.grammar != null && sp.grammar.IsValid, Is.True, "hazel grammar parses");
            int n = sp.iterationsOverride >= 0 ? sp.iterationsOverride : sp.grammar.EffectiveIterations;
            LModuleString word = new LSystemRewriter().Rewrite(sp.grammar.Grammar, n, Seed, 0u);
            return TurtleInterpreter.Build(word, ShrubBuild.Turtle);
        }

        static ShrubData Build(ShrubBuildSettings s) => ShrubBuild.BuildFromSkeleton(HazelSkeleton(), s, Seed, false);

        // the ridge settings of Trunk_SectionIsNotRound / Trunk_RidgesFadeWithFewSides
        static ShrubBuildSettings Ridged() => new ShrubBuildSettings
        {
            ridgeCount = new Vector2Int(7, 7), ridgeDepth = 0.15f, ringSidesByLevel = new[] { 20, 12, 7, 4, 3 },
        };

        // One bark ring: its vertices (seam repeat excluded), centroid, the max / min distance from it.
        struct Ring { public int segment, sides; public Vector3 centre; public float rMax, rMin; }

        // Rings = runs of UV0.z != 0 vertices with the same UV1 (segment, t, level) and UV0.y (along); level 0 only.
        static List<Ring> Level0Rings(ShrubBarkGeometry g)
        {
            var rings = new List<Ring>();
            int n = g.Positions.Length;
            for (int i = 0; i < n;)
            {
                if (g.Uv0[i].z == 0f) { i++; continue; }
                int j = i + 1;
                while (j < n && g.Uv1[j] == g.Uv1[i] && g.Uv0[j].y == g.Uv0[i].y && g.Uv0[j].z != 0f) j++;
                int sides = j - i - 1;
                if (g.Uv1[i].z == 0f && sides >= 3)
                {
                    Vector3 c = Vector3.zero;
                    for (int k = 0; k < sides; k++) c += g.Positions[i + k];
                    c /= sides;
                    float mx = 0f, mn = float.MaxValue;
                    for (int k = 0; k < sides; k++) { float d = (g.Positions[i + k] - c).magnitude; mx = Mathf.Max(mx, d); mn = Mathf.Min(mn, d); }
                    rings.Add(new Ring { segment = (int)(g.Uv1[i].x + 0.5f), sides = sides, centre = c, rMax = mx, rMin = mn });
                }
                i = j;
            }
            return rings;
        }

        [Test]
        public void Trunk_SectionIsNotRound()
        {
            ShrubBuildSettings s = Ridged();
            ShrubData d = Build(s);
            int checkedRings = 0;
            foreach (Ring r in Level0Rings(d.BarkGeometry))
            {
                if (r.centre.y <= s.rootSink) continue;
                Assert.That(r.rMax / r.rMin, Is.GreaterThan(1.15f), $"ring on seg {r.segment} at y {r.centre.y:F3} ({r.sides} sides) is round");
                checkedRings++;
            }
            Assert.That(checkedRings, Is.GreaterThan(10), "level-0 rings checked");
        }

        [Test]
        public void Trunk_ButtressFlaresAtTheGround()
        {
            var s = new ShrubBuildSettings
            {
                // 32 sides: the broad lobe has harmonics up to 2 x 4, drawn in full from 4 x 8 sides (LobeFade)
                buttressCount = new Vector2Int(4, 4), buttressFlare = 0.8f, ringSidesByLevel = new[] { 32, 12, 7, 4, 3 },
            };
            ShrubData d = Build(s);
            // the first stem (segment 0 is a root axis start: parents come first)
            Assert.That(d.Segments[0].parent, Is.LessThan(0), "segment 0 is a root");
            float r0 = d.Segments[0].axisRadius0.w, y0 = d.Segments[0].Pivot.y;
            Ring low = default, up = default; bool haveLow = false, haveUp = false; float bestUp = float.MaxValue;
            foreach (Ring r in Level0Rings(d.BarkGeometry))
            {
                if (d.Segments[r.segment].axisStart != 0) continue;
                if (r.centre.y > y0 + 1e-4f && (!haveLow || r.centre.y < low.centre.y)) { low = r; haveLow = true; }
                float e = Mathf.Abs(r.centre.y - (y0 + s.buttressHeightRadii * r0));
                if (e < bestUp) { bestUp = e; up = r; haveUp = true; }
            }
            Assert.That(haveLow && haveUp, "stem rings found");
            Assert.That(low.rMax, Is.GreaterThan(1.4f * up.rMax), $"flare: low ring y {low.centre.y:F3} r {low.rMax:F4} vs y {up.centre.y:F3} r {up.rMax:F4}");
            Assert.That(low.rMax / low.rMin, Is.GreaterThan(1.3f), "the flare is lobed (buttresses), not round");
        }

        [Test]
        public void Trunk_RidgesFadeWithFewSides()
        {
            ShrubBuildSettings s = Ridged();
            ShrubData d = Build(s);
            int checkedRings = 0;
            foreach (Ring r in Level0Rings(d.BarkLodGeometry[1]))
            {
                if (r.centre.y <= s.rootSink) continue;
                Assert.That(r.sides, Is.EqualTo(4), "LOD2 level-0 sides");
                Assert.That(r.rMax / r.rMin, Is.LessThan(1.08f), $"LOD2 ring on seg {r.segment} at y {r.centre.y:F3} keeps aliased ridges");
                checkedRings++;
            }
            Assert.That(checkedRings, Is.GreaterThan(3), "LOD2 level-0 rings checked");
        }

        // The A/B switch: every section knob ON with ShrubBuild.TrunkSectionsEnabled false must build today's bark (the
        // knobs-off build) bit for bit, and the same knobs with the switch on must not.
        [Test]
        public void Trunk_OffIsToday()
        {
            var knobs = new ShrubBuildSettings
            {
                ridgeCount = new Vector2Int(7, 7), ridgeDepth = 0.15f, ridgeMaxLevel = 1,
                buttressCount = new Vector2Int(4, 4), buttressFlare = 0.8f, forkSwell = 0.6f,
            };
            ShrubData today = Build(new ShrubBuildSettings()), on = Build(knobs);
            bool was = ShrubBuild.TrunkSectionsEnabled;
            ShrubData off;
            try { ShrubBuild.TrunkSectionsEnabled = false; off = Build(knobs); }
            finally { ShrubBuild.TrunkSectionsEnabled = was; }
            Assert.That(SameBark(off, today), Is.True, "switch off with the knobs on differs from today's bark");
            Assert.That(SameBark(on, today), Is.False, "the knobs change nothing with the switch on (the test proves nothing)");
        }

        // ---- Task 3: gnarl deformers (ShrubGnarl). The checks return null or the failure; the same text runs offline
        // (scratch mirror compiled against Scripts/Shrub, hazel grammar text, seed 23) - keep them free of NUnit / Editor calls.

        [Test]
        public void Gnarl_OffIsToday()
        {
            // default settings: the pass is skipped
            Assert.That(GnarlCheck.SameBark3(Build(new ShrubBuildSettings()), BuildGnarlOff(new ShrubBuildSettings())), Is.Null, "defaults");
            // the switch: knobs on with ShrubBuild.GnarlEnabled false = the same settings without the knobs, and on differs
            ShrubBuildSettings plain = GnarlCheck.Gnarled();
            plain.gnarlTwistTurnsPerMetre = 0f; plain.gnarlNoise = 0f; plain.knotsPerMetre = 0f; plain.knotBranchBase = 0f; plain.sinew = 0f;
            ShrubData today = Build(plain);
            Assert.That(GnarlCheck.SameBark3(BuildGnarlOff(GnarlCheck.Gnarled()), today), Is.Null, "switch off with the knobs on");
            Assert.That(GnarlCheck.SameBark3(Build(GnarlCheck.Gnarled()), today), Is.Not.Null, "the knobs change nothing (the test proves nothing)");
        }

        [Test]
        public void Gnarl_LodsAgreeInShape() =>
            Assert.That(GnarlCheck.LodsAgree(Build(GnarlCheck.Gnarled()), BuildGnarlOff(GnarlCheck.Gnarled()), GnarlCheck.Gnarled(), out _), Is.Null);

        [Test]
        public void Gnarl_BoundsHoldTheDeformedMesh()
        {
            ShrubData d = Build(GnarlCheck.Gnarled());
            ShrubSystemCpu.RestBounds(d, out Vector3 c, out Vector3 e);
            Assert.That(GnarlCheck.BoundsHold(d, c, e), Is.Null);
        }

        [Test]
        public void Gnarl_LateralStartsStayInsideParent()
        {
            // the strongest gnarl the knobs allow (deep hollows, high twist) on a ridged trunk: the hardest case
            ShrubBuildSettings s = GnarlCheck.Strong();
            Assert.That(GnarlCheck.LateralStartsInside(Build(s), s), Is.Null);
        }

        [Test]
        public void Gnarl_ThinTwigsUntouched() =>
            Assert.That(GnarlCheck.ThinUntouched(Build(GnarlCheck.Gnarled()), BuildGnarlOff(GnarlCheck.Gnarled()), GnarlCheck.Gnarled()), Is.Null);

        [Test]
        public void Gnarl_TubeStrandsStillBuild() =>
            Assert.That(GnarlCheck.SameTubes(Build(GnarlCheck.Gnarled()), BuildGnarlOff(GnarlCheck.Gnarled())), Is.Null);

        [Test]
        public void Gnarl_TwistKeepsRidgeDepth()
        {
            // a 7-ridge thick trunk, twist only: the 7-lobe amplitude of the stem rings (median and 10th percentile) stays
            // within 10 % of the untwisted trunk's at 0.3, 0.5 and 1 turn / m, with default and dense rings
            foreach (bool dense in new[] { false, true })
            {
                ShrubData flat = BuildGnarlOff(GnarlCheck.Ridged(0f, dense));
                foreach (float rate in new[] { 0.3f, 0.5f, 1f })
                    Assert.That(GnarlCheck.RidgeDepthKept(Build(GnarlCheck.Ridged(rate, dense)), flat, 7, 0.1f, out _), Is.Null,
                        $"twist {rate}, {(dense ? "dense" : "default")} rings");
            }
        }

        // ---- Task 3b: extreme twist, split strands, the bark following the twist (bodies in GnarlCheck, mirrored offline)

        [Test]
        public void Split_LobesSeparateInSpan()
        {
            ShrubBuildSettings s = GnarlCheck.Split(0f);
            Assert.That(GnarlCheck.LobesSeparate(Build(s), s, out _), Is.Null);
        }

        [Test]
        public void Split_BlendsBackToOneTrunk()
        {
            // 24 / 12 trunk sides = 8 / 4 per strand at LOD0 / LOD1: the split adds none, so the two builds have the same
            // vertices; ridges on both, so the plain build's stems are section rings too (the no-split section)
            ShrubBuildSettings s = GnarlCheck.Split(0f), plain = GnarlCheck.Split(0f);
            foreach (ShrubBuildSettings x in new[] { s, plain })
            {
                x.ringSidesByLevel[0] = 24; x.ringSidesLod1 = new[] { 12, 5, 3, 3, 3 };
                x.ridgeCount = new Vector2Int(7, 7); x.ridgeDepth = 0.1f;
            }
            plain.splitDepth = 0f;
            Assert.That(GnarlCheck.SplitOnlyInSpan(Build(s), Build(plain), s), Is.Null);
        }

        [Test]
        public void Split_LateralStartsStayInside()
        {
            // a split alone (no gnarl knob): laterals leaving a cleft keep their sunk start inside the bark (the lateral
            // guards run for the split)
            ShrubBuildSettings s = GnarlCheck.Split(0f);
            Assert.That(GnarlCheck.LateralStartsInside(Build(s), s), Is.Null);
        }

        [Test]
        public void Twist_ExtremeStaysSane()
        {
            // sane: 3 turns / m (jitter 1) on every gnarl knob near its maximum, ridges and a 3-strand split, the bark
            // following; LODs: the test settings (Gnarled) at 3 turns / m with the split (full-strength noise departs at
            // LOD1 at any twist, Task 3 R2-1)
            ShrubBuildSettings s = GnarlCheck.Extreme();
            Assert.That(GnarlCheck.Sane(Build(s), s), Is.Null);
            ShrubBuildSettings t = GnarlCheck.ExtremeTwist();
            Assert.That(GnarlCheck.LodsAgree(Build(t), BuildGnarlOff(t), t, out _), Is.Null);
        }

        [Test]
        public void Twist_BarkSpiralsWithTheWood()
        {
            ShrubBuildSettings s = GnarlCheck.RoundTwist(0.5f);
            ShrubData on = Build(s);
            Assert.That(GnarlCheck.BarkFollows(on, BuildGnarlOff(s), s, Seed), Is.Null);
            // the helix tangent's sign: the shader's bitangent follows the grain
            ShrubBuildSettings b0 = GnarlCheck.RoundTwist(0.5f);
            b0.gnarlTwistBark = 0f;
            Assert.That(GnarlCheck.HelixFollowsGrain(on, Build(b0), out _, out _), Is.Null, "helix");
            // no twist (the pass still runs: noise): UV0 bit for bit as swept
            ShrubBuildSettings z = GnarlCheck.RoundTwist(0f);
            z.gnarlNoise = 0.1f;
            Assert.That(GnarlCheck.SameUv0(Build(z), BuildGnarlOff(z)), Is.Null);
        }

        [Test]
        public void Twist_BarkSeamStaysInRange()
        {
            // the per-axis lift: both twist directions under ~0.9 turn per run keep every ring's slot-0 U in
            // [0, girth - band), where Shrub.shader's girth seam blend is continuous
            foreach (float rate in new[] { 0.3f, -0.3f })
            {
                ShrubBuildSettings s = GnarlCheck.RoundTwist(rate);
                Assert.That(GnarlCheck.SeamInRange(Build(s), s, Seed, out float turns, out _), Is.Null, $"rate {rate}");
                Assert.That(turns, Is.InRange(0.3f, 0.9f), $"rate {rate}: turns per run");
            }
        }

        [Test]
        public void Twist_RingsFollowTheRate()
        {
            // twist 0 adds no rings (the pass runs: noise), and with twist every LOD0 ring pair below the cap turns
            // <= 0.9 x half a lobe period
            ShrubBuildSettings z = GnarlCheck.Ridged(0f, false);
            z.gnarlNoise = 0.1f;
            Assert.That(GnarlCheck.SameSizes(Build(z), BuildGnarlOff(z)), Is.Null, "twist 0");
            ShrubBuildSettings s = GnarlCheck.Ridged(1f, false);
            Assert.That(GnarlCheck.RingTurnBelowCap(Build(s), s, Seed, out _), Is.Null, "twist 1");
        }

        [Test]
        public void Twist_RootSinkZeroKeepsRings()
        {
            // rootSink 0: the sunk start ring and the stem's first ring share segment, t and along; both must still be
            // twisted as rings (they coincide, as at rest)
            ShrubBuildSettings s = GnarlCheck.Ridged(1f, false);
            s.rootSink = 0f;
            Assert.That(GnarlCheck.SunkRingsCoincide(Build(s)), Is.Null);
        }

        // ---- Task 3c: trunk spline (ShrubSpline). Bodies in SplineCheck (mirrored offline); a straight-trunk test grammar
        // (SplineCheck.Grammar) so the bend is measured against a vertical trunk, seed 23.

        [Test]
        public void Spline_OffIsToday()
        {
            // defaults: Warp is not called; switch off with the knobs on = today; the knobs on differ (else this proves nothing)
            ShrubData today = SplineCheck.Build(new ShrubBuildSettings(), true);
            Assert.That(SplineCheck.SameBuild(SplineCheck.Build(SplineCheck.SCurve(), false), today), Is.Null, "switch off with the knobs on");
            Assert.That(SplineCheck.SameBuild(SplineCheck.Build(SplineCheck.SCurve(), true), today), Is.Not.Null, "the knobs change nothing");
            // and the hazel (its real grammar) with default settings is untouched by the switch
            bool was = ShrubBuild.TrunkSplineEnabled;
            ShrubData off;
            try { ShrubBuild.TrunkSplineEnabled = false; off = Build(new ShrubBuildSettings()); }
            finally { ShrubBuild.TrunkSplineEnabled = was; }
            Assert.That(SplineCheck.SameBuild(Build(new ShrubBuildSettings()), off), Is.Null, "hazel defaults");
        }

        [Test]
        public void Spline_LateralsFollowTrunk()
        {
            ShrubData off = SplineCheck.Build(new ShrubBuildSettings(), true);
            foreach (ShrubBuildSettings s in new[] { SplineCheck.SCurve(), SplineCheck.Windswept(), SplineCheck.Coil() })
                Assert.That(SplineCheck.LateralsFollow(SplineCheck.Build(s, true), off), Is.Null);
        }

        [Test]
        public void Spline_PreservesLengths()
        {
            ShrubData off = SplineCheck.Build(new ShrubBuildSettings(), true);
            foreach (ShrubBuildSettings s in new[] { SplineCheck.SCurve(), SplineCheck.Literati(), SplineCheck.Coil() })
                Assert.That(SplineCheck.LengthsKept(SplineCheck.Build(s, true), off), Is.Null);
        }

        [Test]
        public void Spline_StartRingStaysInTheGround()
        {
            // every style, the strongest lean the knob allows, a long bole (first internode 30 % of the trunk), thick trunks
            foreach (var (name, s, grammar) in SplineCheck.StartRingCases())
                Assert.That(SplineCheck.StartRingBelowGround(SplineCheck.Build(s, true, grammar), out _), Is.Null, name);
        }

        [Test]
        public void Spline_NoElbowAtBase()
        {
            // no single trunk joint takes more than 0.4 of the trunk's largest tilt off +Y (the base ramp spreads it)
            foreach (ShrubBuildSettings s in new[] { new ShrubBuildSettings { trunkLeanDeg = 60f }, SplineCheck.Windswept(), SplineCheck.Coil(), SplineCheck.Literati() })
                Assert.That(SplineCheck.NoElbow(SplineCheck.Build(s, true), 0.4f, out _), Is.Null);
        }

        [Test]
        public void Spline_SCurveApexOverBase() =>
            Assert.That(SplineCheck.ApexOverBase(SplineCheck.Build(SplineCheck.SCurve(), true), out _), Is.Null);

        // ---- Task 3d: irregular twist, uneven split strands, wind bias, smooth centreline (bodies in T3dCheck, mirrored
        // offline)

        [Test]
        public void TwistVariation_RateVaries() { T3dCheck.Hazel = Build; Assert.That(T3dCheck.RateVaries(out _), Is.Null); }

        [Test]
        public void Split_StrandsUnequal() { T3dCheck.Hazel = Build; Assert.That(T3dCheck.StrandsUnequal(out _), Is.Null); }

        [Test]
        public void WindBias_LateralsPointDownwind() => Assert.That(T3dCheck.LateralsDownwind(out _), Is.Null);

        [Test]
        public void Smooth_NoCornersAtJoints() => Assert.That(T3dCheck.NoCorners(out _), Is.Null);

        static ShrubData BuildGnarlOff(ShrubBuildSettings s)
        {
            bool was = ShrubBuild.GnarlEnabled;
            try { ShrubBuild.GnarlEnabled = false; return Build(s); }
            finally { ShrubBuild.GnarlEnabled = was; }
        }

        static bool SameBark(ShrubData x, ShrubData y)
        {
            ShrubBarkGeometry[] gx = { x.BarkGeometry, x.BarkLodGeometry[0], x.BarkLodGeometry[1] };
            ShrubBarkGeometry[] gy = { y.BarkGeometry, y.BarkLodGeometry[0], y.BarkLodGeometry[1] };
            for (int l = 0; l < 3; l++)
            {
                ShrubBarkGeometry a = gx[l], b = gy[l];
                if (a.Positions.Length != b.Positions.Length || a.Indices.Length != b.Indices.Length) return false;
                for (int i = 0; i < a.Positions.Length; i++)
                {
                    Vector3 p = a.Positions[i], q = b.Positions[i], n = a.Normals[i], m = b.Normals[i];
                    Vector4 u = a.Uv0[i], v = b.Uv0[i];
                    if (!(p.x == q.x && p.y == q.y && p.z == q.z && n.x == m.x && n.y == m.y && n.z == m.z
                          && u.x == v.x && u.y == v.y && u.z == v.z && u.w == v.w)) return false;
                }
                for (int i = 0; i < a.Indices.Length; i++) if (a.Indices[i] != b.Indices[i]) return false;
            }
            return true;
        }
    }

    // ---- gnarl checks (mirrored offline) ----
    // The Task 3 test bodies: plain C# over ShrubData (no NUnit, no Editor), so the same text runs in an offline mirror.
    static class GnarlCheck
    {
        // the brief's settings: hazel grammar, trunk sides 20
        public static ShrubBuildSettings Gnarled() => new ShrubBuildSettings
        {
            gnarlTwistTurnsPerMetre = 0.15f, gnarlNoise = 0.12f, knotsPerMetre = 0.8f, knotBranchBase = 0.3f, sinew = 0.4f,
            gnarlMinRadius = 0.004f, ringSidesByLevel = new[] { 20, 12, 7, 4, 3 },
        };

        // every gnarl knob near its maximum (twist 1 turn / m, noise 1 with hollows as deep as the bulges, every knot and
        // cord), on a ridged trunk (7 ridges x 0.15 on levels 0..1)
        public static ShrubBuildSettings Strong()
        {
            ShrubBuildSettings s = Gnarled();
            s.gnarlTwistTurnsPerMetre = 1f; s.gnarlTwistJitter = 1f;
            s.gnarlNoise = 1f; s.gnarlHollows = 1f; s.gnarlWarp = 0.7f; s.gnarlTopFactor = 1f; s.gnarlRadiusExponent = 0f;
            s.knotsPerMetre = 1.5f; s.knotHeight = 0.5f; s.knotSunkenShare = 1f; s.knotScarsPerMetre = 1f;
            s.knotBranchBase = 0.8f; s.sinew = 1f; s.gnarlMaxLevel = 2;
            s.ridgeCount = new Vector2Int(7, 7); s.ridgeDepth = 0.15f; s.ridgeMaxLevel = 1;
            return s;
        }

        // twist only (no noise, knots or cords) on a thick 7-ridge trunk (radiusScale 6, 20 sides), default rings or dense
        // ones (0.5 r, up to 8 a segment)
        public static ShrubBuildSettings Ridged(float twist, bool dense)
        {
            var s = new ShrubBuildSettings
            {
                gnarlTwistTurnsPerMetre = twist, gnarlMinRadius = 0.02f, radiusScale = 6f, ringSidesByLevel = new[] { 20, 12, 7, 4, 3 },
                ridgeCount = new Vector2Int(7, 7), ridgeDepth = 0.15f, ridgeMaxLevel = 1,
            };
            if (dense) { s.ringSpacingRadii = 0.5f; s.ringSpacingMin = 0.01f; s.maxRingsPerSegment = 8; }
            return s;
        }

        // The `lobes`-th harmonic amplitude / mean radius of every LOD0 bark ring of the first stem (level 0, full rings,
        // radius >= 2 x gnarlMinRadius), about the ring's centroid.
        public static List<float> LobeAmplitudes(ShrubData d, int lobes)
        {
            var g = d.BarkGeometry; var amps = new List<float>(); int n = g.Positions.Length;
            for (int i = 0; i < n;)
            {
                if (g.Uv0[i].z == 0f) { i++; continue; }
                int j = i + 1;
                while (j < n && g.Uv0[j].z != 0f && g.Uv0[j].y == g.Uv0[i].y && g.Uv1[j].x == g.Uv1[i].x && g.Uv1[j].y == g.Uv1[i].y) j++;
                int sides = j - i - 1, si = (int)(g.Uv1[i].x + 0.5f);
                ShrubSegment sg = d.Segments[si];
                float rb = Mathf.Lerp(sg.axisRadius0.w, sg.sideRadius1.w, Mathf.Clamp01(g.Uv1[i].y));
                if (sides >= 2 * lobes + 1 && sg.axisStart == 0 && sg.level == 0 && rb >= 0.04f && g.Uv1[i].y > 0f)
                {
                    Vector3 c = Vector3.zero;
                    for (int k = 0; k < sides; k++) c += g.Positions[i + k];
                    c /= sides;
                    double re = 0, im = 0, mean = 0;
                    for (int k = 0; k < sides; k++)
                    {
                        float r = (g.Positions[i + k] - c).magnitude; double w = 2.0 * System.Math.PI * lobes * k / sides;
                        re += r * System.Math.Cos(w); im += r * System.Math.Sin(w); mean += r;
                    }
                    amps.Add((float)(2.0 * System.Math.Sqrt(re * re + im * im) / mean));
                }
                i = j;
            }
            return amps;
        }

        // the twisted trunk's lobe amplitude (median and 10th percentile over the stem rings) within `tol` of the rest one
        public static string RidgeDepthKept(ShrubData twisted, ShrubData rest, int lobes, float tol, out string stats)
        {
            List<float> a = LobeAmplitudes(twisted, lobes), b = LobeAmplitudes(rest, lobes);
            stats = "";
            if (a.Count < 5 || b.Count < 5) return $"too few stem rings ({a.Count}, {b.Count})";
            a.Sort(); b.Sort();
            float am = a[a.Count / 2], bm = b[b.Count / 2], a10 = a[a.Count / 10], b10 = b[b.Count / 10];
            stats = $"median {am:F4} / {bm:F4}, p10 {a10:F4} / {b10:F4} ({a.Count} / {b.Count} rings)";
            if (Mathf.Abs(am / bm - 1f) > tol || Mathf.Abs(a10 / b10 - 1f) > tol) return "lobe amplitude twisted / rest " + stats;
            return null;
        }

        // ---- Task 3b ----

        // a thick trunk (radiusScale 6) splitting into 3 strands at full depth over 10..70 % of each stem, twist `twist`
        public static ShrubBuildSettings Split(float twist) => new ShrubBuildSettings
        {
            radiusScale = 6f, gnarlMinRadius = 0.02f, ringSidesByLevel = new[] { 20, 12, 7, 4, 3 },
            splitDepth = 1f, splitStrands = 3, splitStart = 0.1f, splitEnd = 0.7f, gnarlTwistTurnsPerMetre = twist,
        };

        // Strong() at 3 turns / m with a 3-strand split, the bark following the twist
        public static ShrubBuildSettings Extreme()
        {
            ShrubBuildSettings s = Strong();
            s.gnarlTwistTurnsPerMetre = 3f; s.gnarlTwistJitter = 1f; s.gnarlTwistBark = 1f;
            s.splitDepth = 1f; s.splitStrands = 3; s.splitStart = 0.1f; s.splitEnd = 0.7f;
            return s;
        }

        // the test settings (Gnarled) at 3 turns / m (jitter 1) with a 3-strand split, the bark following
        public static ShrubBuildSettings ExtremeTwist()
        {
            ShrubBuildSettings s = Gnarled();
            s.gnarlTwistTurnsPerMetre = 3f; s.gnarlTwistJitter = 1f; s.gnarlTwistBark = 1f;
            s.splitDepth = 1f; s.splitStrands = 3; s.splitStart = 0.1f; s.splitEnd = 0.7f;
            return s;
        }

        // a thick round trunk (no ridges, no ovality: uniform U, twist adds no rings), the bark following the twist
        public static ShrubBuildSettings RoundTwist(float twist) => new ShrubBuildSettings
        {
            radiusScale = 6f, gnarlMinRadius = 0.02f, ringSidesByLevel = new[] { 20, 12, 7, 4, 3 }, ovality = 0f,
            gnarlTwistTurnsPerMetre = twist, gnarlTwistBark = 1f,
        };

        // ring runs of a bark mesh: (first vertex, sides) - a run ends at its seam vertex (U = girth)
        public static List<(int i, int sides)> RingRuns(ShrubBarkGeometry g)
        {
            var runs = new List<(int, int)>(); int n = g.Positions.Length;
            for (int i = 0; i < n;)
            {
                if (g.Uv0[i].z == 0f) { i++; continue; }
                int j = i + 1;
                while (j < n && !IsSeam(g, i, j - 1) && g.Uv0[j].z != 0f && g.Uv0[j].y == g.Uv0[i].y && Same(g.Uv1[j], g.Uv1[i])) j++;
                if (j - i - 1 >= 3 && IsSeam(g, i, j - 1)) runs.Add((i, j - i - 1));
                i = j;
            }
            return runs;
        }

        // vertex v closes the ring that starts at i: its U is slot 0's + the girth (the bark may follow the twist, so not
        // simply U = girth)
        // the seam vertex: one girth from slot 0 (above it; below it where a counter-twisted axis runs U the other way)
        static bool IsSeam(ShrubBarkGeometry g, int i, int v) =>
            v > i && Mathf.Abs(Mathf.Abs(g.Uv0[v].x - g.Uv0[i].x) - g.Uv0[v].z) <= 1e-5f * (g.Uv0[v].z + Mathf.Abs(g.Uv0[v].x));

        static float AxisLength(ShrubData d, int axis)
        {
            float L = 0f;
            foreach (ShrubSegment x in d.Segments) if (x.axisStart == axis) L += x.Length;
            return L;
        }

        // the first stem's LOD0 ring nearest the middle of its split span: k crests above the mid radius, and its
        // smallest radius (about the ring centroid, the web in a cleft) < 0.25 x its largest (a strand's crest)
        public static string LobesSeparate(ShrubData d, ShrubBuildSettings s, out string stats)
        {
            stats = "";
            ShrubBarkGeometry g = d.BarkGeometry;
            float L = AxisLength(d, 0), along0 = d.Segments[0].wind.y;
            float mid = along0 + 0.5f * (s.splitStart + s.splitEnd) * L;
            int best = -1, bs = 0; float be = float.MaxValue;
            foreach (var (i, sides) in RingRuns(g))
            {
                if (d.Segments[Seg(g.Uv1[i])].axisStart != 0) continue;
                float e = Mathf.Abs(g.Uv0[i].y - mid);
                if (e < be) { be = e; best = i; bs = sides; }
            }
            if (best < 0) return "no stem ring";
            if (bs < 8 * s.splitStrands) return $"the split stem has {bs} LOD0 sides (< 8 per strand)";
            Vector3 c = Vector3.zero;
            for (int k = 0; k < bs; k++) c += g.Positions[best + k];
            c /= bs;
            var r = new float[bs]; float mx = 0f, mn = float.MaxValue;
            for (int k = 0; k < bs; k++) { r[k] = (g.Positions[best + k] - c).magnitude; mx = Mathf.Max(mx, r[k]); mn = Mathf.Min(mn, r[k]); }
            int crests = 0; float half = 0.5f * (mx + mn);
            for (int k = 0; k < bs; k++)
                if (r[k] > half && r[k] > r[(k + bs - 1) % bs] && r[k] >= r[(k + 1) % bs]) crests++;
            stats = $"ring at {g.Uv0[best].y - along0:F2} m of {L:F2}, {bs} sides: min / max {mn / mx:F3}, {crests} crests";
            if (crests != s.splitStrands) return $"{crests} crests, want {s.splitStrands} ({stats})";
            if (mn >= 0.25f * mx) return "the strands are not separate: " + stats;
            return null;
        }

        // split vs the same settings without it: every vertex of the three LODs outside the split spans of the stems
        // (and every non-stem vertex) is bit for bit the same in position and UV0 (normals too, beyond 0.1 r0 of a span
        // end: the section's along-derivative looks that far); inside, the stems differ
        public static string SplitOnlyInSpan(ShrubData split, ShrubData plain, ShrubBuildSettings s)
        {
            ShrubBarkGeometry[] ga = Lods(split), gb = Lods(plain);
            int inside = 0, differ = 0, outside = 0;
            var lenOf = new Dictionary<int, float>();
            for (int l = 0; l < 3; l++)
            {
                ShrubBarkGeometry a = ga[l], b = gb[l];
                if (a.Positions.Length != b.Positions.Length || a.Indices.Length != b.Indices.Length) return $"LOD{l} sizes differ";
                for (int i = 0; i < a.Positions.Length; i++)
                {
                    ShrubSegment sg = split.Segments[Seg(a.Uv1[i])];
                    bool inSpan = false, nearEnd = false;
                    if (sg.level == 0 && a.Uv0[i].z != 0f)
                    {
                        if (!lenOf.TryGetValue(sg.axisStart, out float L)) lenOf[sg.axisStart] = L = AxisLength(split, sg.axisStart);
                        float x = a.Uv0[i].y - split.Segments[sg.axisStart].wind.y, a0 = s.splitStart * L, a1 = s.splitEnd * L;
                        float band = 0.1f * split.Segments[sg.axisStart].axisRadius0.w;
                        inSpan = x > a0 && x < a1;
                        nearEnd = x > a0 - band && x < a1 + band;
                    }
                    bool samePos = Same(a.Positions[i], b.Positions[i]) && Same(a.Uv0[i], b.Uv0[i]);
                    if (inSpan) { inside++; if (!samePos) differ++; continue; }
                    outside++;
                    if (!samePos) return $"LOD{l} vertex {i} (level {sg.level}) outside the split span moved";
                    if (!nearEnd && !Same(a.Normals[i], b.Normals[i])) return $"LOD{l} vertex {i} (level {sg.level}) outside the split span: normal differs";
                }
                for (int i = 0; i < a.Indices.Length; i++) if (a.Indices[i] != b.Indices[i]) return $"LOD{l} index {i} differs";
            }
            if (inside == 0 || differ < inside / 4) return $"the split changes {differ} of {inside} span vertices";
            return outside > 0 ? null : "nothing outside the span";
        }

        // no NaN / infinity in any bark stream of the three LODs; on every LOD0 / LOD1 / LOD2 ring of a deformed segment the
        // vertices keep a positive distance from the ring's centreline and go round it in order (each wedge centre ->
        // slot k -> slot k + 1 turns the same way as the ring: no vertex through the axis, no fold in the section), and
        // every bark triangle of a deformed segment keeps a positive area
        public static string Sane(ShrubData d, ShrubBuildSettings s) => Sane(d, s, out _);

        public static string Sane(ShrubData d, ShrubBuildSettings s, out string stats)
        {
            stats = "";
            ShrubBarkGeometry[] gs = Lods(d);
            ShrubGnarl.Field f = ShrubGnarl.Prepare(d.Segments, Continuations(d), s, Seed23);
            int tris = 0, rings = 0; float minRho = float.MaxValue;
            for (int l = 0; l < 3; l++)
            {
                ShrubBarkGeometry g = gs[l];
                for (int i = 0; i < g.Positions.Length; i++)
                    if (!Finite(g.Positions[i]) || !Finite(g.Normals[i]) || !Finite(g.Tangents[i]) || !Finite(g.Uv0[i]) || !Finite(g.Uv1[i]))
                        return $"LOD{l} vertex {i}: NaN / infinity";
                foreach (var (i, sides) in RingRuns(g))
                {
                    int si = Seg(g.Uv1[i]);
                    if (!Deformed(d, s, si)) continue;
                    ShrubGnarl.RingCentre(in f, d.Segments, si, g.Uv1[i].y, g.Positions[i], out Vector3 c, out Vector3 T);
                    float rb = Mathf.Lerp(d.Segments[si].axisRadius0.w, d.Segments[si].sideRadius1.w, Mathf.Clamp01(g.Uv1[i].y));
                    Vector3 prev = Vector3.zero; float sign = 0f;
                    for (int k = 0; k <= sides; k++)
                    {
                        Vector3 rel = g.Positions[i + (k % sides)] - c, rad = rel - T * Vector3.Dot(rel, T);
                        minRho = Mathf.Min(minRho, rad.magnitude / rb);
                        if (rad.magnitude <= 1e-4f * rb) return $"LOD{l} ring at vertex {i} (segment {si}): slot {k % sides} on the axis";
                        if (k > 0)
                        {
                            float w = Vector3.Dot(Vector3.Cross(prev, rad), T);
                            if (sign == 0f) sign = Mathf.Sign(w);
                            if (w * sign <= 0f) return $"LOD{l} ring at vertex {i} (segment {si}, level {d.Segments[si].level}): slots {k - 1} -> {k % sides} fold back";
                        }
                        prev = rad;
                    }
                    rings++;
                }
                for (int k = 0; k + 2 < g.Indices.Length; k += 3)
                {
                    int i0 = g.Indices[k], i1 = g.Indices[k + 1], i2 = g.Indices[k + 2];
                    int si = Seg(g.Uv1[i0]);
                    if (!Deformed(d, s, si)) continue;
                    Vector3 fn = Vector3.Cross(g.Positions[i1] - g.Positions[i0], g.Positions[i2] - g.Positions[i0]);
                    float r = Mathf.Max(1e-5f, d.Segments[si].axisRadius0.w);
                    tris++;
                    if (fn.magnitude <= 1e-9f * r * r) return $"LOD{l} triangle {k / 3} (segment {si}) has no area";
                }
            }
            stats = $"{rings} rings, {tris} deformed triangles, closest slot {minRho:F3} rb from the centreline";
            return tris > 0 && rings > 0 ? null : "nothing deformed";
        }

        const uint Seed23 = 23u;   // = TreeTests.Seed

        static bool Finite(float x) => !float.IsNaN(x) && !float.IsInfinity(x);
        static bool Finite(Vector3 v) => Finite(v.x) && Finite(v.y) && Finite(v.z);
        static bool Finite(Vector4 v) => Finite(v.x) && Finite(v.y) && Finite(v.z) && Finite(v.w);

        // i's continuation on its axis (-1 none), as the build hands it to ShrubGnarl.Prepare
        public static int[] Continuations(ShrubData d)
        {
            int n = d.Segments.Length; var cont = new int[n];
            for (int i = 0; i < n; i++) cont[i] = -1;
            for (int i = 0; i < n; i++) { int p = d.Segments[i].parent; if (p >= 0 && d.Segments[i].axisStart == d.Segments[p].axisStart) cont[p] = i; }
            return cont;
        }

        // the bark follows the wood, LOD0 and LOD1: on every twisted ring of a deformed stem segment slot 0's U is
        // -twist x girth / 2 pi (a material line advances by the twist x girth / 2 pi), the slots keep their spacing,
        // the seam vertex is slot 0 + girth exactly, UV0.w = slot 0's shift, UV0.y / .z are the rest build's
        public static string BarkFollows(ShrubData d, ShrubData rest, ShrubBuildSettings s, uint seed)
        {
            ShrubGnarl.Field f = ShrubGnarl.Prepare(d.Segments, Continuations(d), s, seed);
            int tested = 0; float worstTurns = 0f;
            for (int l = 0; l < 2; l++)
            {
                var lift = new Dictionary<int, float>();   // per axis: the constant C the seam range lifts it by
                ShrubBarkGeometry g = l == 0 ? d.BarkGeometry : d.BarkLodGeometry[0], h = l == 0 ? rest.BarkGeometry : rest.BarkLodGeometry[0];
                if (g.Positions.Length != h.Positions.Length) return $"LOD{l}: twist added vertices (the test wants twins)";
                foreach (var (i, sides) in RingRuns(g))
                {
                    int si = Seg(g.Uv1[i]);
                    if (d.Segments[si].level != 0 || !Deformed(d, s, si)) continue;
                    for (int k = 0; k <= sides; k++)
                        if (g.Uv0[i + k].y != h.Uv0[i + k].y || g.Uv0[i + k].z != h.Uv0[i + k].z) return $"LOD{l} vertex {i + k}: UV0.y / .z changed";
                    float z = g.Uv0[i].z, x0 = g.Uv0[i].x;
                    ShrubGnarl.RingCentre(in f, d.Segments, si, g.Uv1[i].y, h.Positions[i], out Vector3 c, out Vector3 T);
                    float theta = ShrubGnarl.TwistAt(in f, d.Segments, si, g.Uv1[i].y, Vector3.Dot(h.Positions[i] - c, T));
                    if (theta == 0f) continue;
                    tested++;
                    worstTurns = Mathf.Max(worstTurns, -theta / (2f * Mathf.PI));
                    if (g.Uv0[i + sides].x != x0 + z) return $"LOD{l} ring at vertex {i}: seam U {g.Uv0[i + sides].x} != slot 0 + girth {x0 + z}";
                    // the grain shift: the turns integrated against the rest girth (+ the axis' constant lift, >= 0)
                    float want = ShrubGnarl.GrainShiftAt(in f, d.Segments, si, g.Uv1[i].y, Vector3.Dot(h.Positions[i] - c, T));
                    int axis = d.Segments[si].axisStart;
                    if (!lift.TryGetValue(axis, out float C)) { C = x0 - want; lift[axis] = C; if (C < -1e-5f) return $"LOD{l} axis {axis}: lift {C} < 0"; }
                    if (Mathf.Abs(x0 - want - C) > 2e-3f * z) return $"LOD{l} ring at vertex {i}: slot 0 U {x0:F5}, want the grain shift {want:F5} + lift {C:F5}";
                    for (int k = 0; k <= sides; k++)
                    {
                        if (Mathf.Abs(g.Uv0[i + k].x - x0 - k * z / sides) > 1e-4f * z + 1e-5f * Mathf.Abs(x0)) return $"LOD{l} ring at vertex {i}: slot {k} spacing";
                        if (g.Uv0[i + k].w != x0) return $"LOD{l} ring at vertex {i}: UV0.w {g.Uv0[i + k].w} != slot 0 shift {x0}";
                    }
                }
            }
            if (tested < 10) return $"only {tested} twisted rings tested";
            if (worstTurns < 1f) return $"the stems turn only {worstTurns:F2} turns (want > 1: the seam case)";
            return null;
        }

        // every ring of a twisted axis (all LODs): its low end (the smaller U of the slot-0 / seam pair; the other is
        // low end + girth; UV0.w = it) in [0, girth - band) - Shrub.shader's girth seam blend (band = min(0.25 girth,
        // 0.03)) is continuous there; turns = the most any deformed ring is turned (the test wants < 0.9: the range
        // only holds below about one turn per run)
        public static string SeamInRange(ShrubData d, ShrubBuildSettings s, uint seed, out float turns, out int rings)
        {
            turns = 0f; rings = 0;
            ShrubGnarl.Field f = ShrubGnarl.Prepare(d.Segments, Continuations(d), s, seed);
            ShrubBarkGeometry[] gs = Lods(d);
            var twisted = new HashSet<int>();
            for (int si = 0; si < d.Segments.Length; si++)
            {
                if (!f.on[si] || f.rate[si] == 0f) continue;
                twisted.Add(d.Segments[si].axisStart);
                turns = Mathf.Max(turns, Mathf.Abs(ShrubGnarl.TwistAt(in f, d.Segments, si, 0f, 0f)) / (2f * Mathf.PI));
            }
            for (int l = 0; l < 3; l++)
                foreach (var (i, sides) in RingRuns(gs[l]))
                {
                    ShrubBarkGeometry g = gs[l];
                    if (!twisted.Contains(d.Segments[Seg(g.Uv1[i])].axisStart)) continue;
                    float z = g.Uv0[i].z, band = Mathf.Min(0.25f * z, 0.03f);
                    float lo = Mathf.Min(g.Uv0[i].x, g.Uv0[i + sides].x), hi = Mathf.Max(g.Uv0[i].x, g.Uv0[i + sides].x);
                    rings++;
                    string at = $"LOD{l} ring at vertex {i} (level {d.Segments[Seg(g.Uv1[i])].level})";
                    if (Mathf.Abs(hi - lo - z) > 1e-4f * z + 1e-5f * hi) return $"{at}: the seam pair spans {hi - lo:F5}, not the girth {z:F5}";
                    if (lo < -1e-5f * z || lo >= z - band) return $"{at}: low end U {lo:F4} outside [0, girth {z:F4} - band {band:F4})";
                    for (int k = 0; k <= sides; k++)
                        if (Mathf.Abs(g.Uv0[i + k].w - lo) > 1e-5f * (z + hi)) return $"{at}: UV0.w {g.Uv0[i + k].w} != low end {lo}";
                }
            if (rings < 10) return $"only {rings} twisted rings";
            return null;
        }

        // the helix tangent turns the right way: on LOD0 rings of the first stem, compared with `still` (the same
        // build with gnarlTwistBark 0: same positions and normals, straight texture), the bark's grain (U constant on
        // the triangle up to the next ring) and the shader's bitangent (n x T) w turn the same way
        // about the normal, and the bitangent stays along the grain (dot > 0). A metre-space texture fans out on a
        // taper whatever the twist, so only the turn relative to `still` is the twist's. worst = smallest dot
        public static string HelixFollowsGrain(ShrubData d, ShrubData still, out float worst, out int tested)
        {
            worst = 1f; tested = 0;
            ShrubBarkGeometry g = d.BarkGeometry, h = still.BarkGeometry;
            if (g.Positions.Length != h.Positions.Length) return "the builds differ in size";
            var runs = RingRuns(g);
            for (int r = 0; r + 1 < runs.Count; r++)
            {
                var (a, na) = runs[r]; var (b, nb) = runs[r + 1];
                int sa = Seg(g.Uv1[a]), sb = Seg(g.Uv1[b]);
                if (d.Segments[sa].axisStart != 0 || d.Segments[sb].axisStart != 0) continue;
                if (g.Uv0[b].y - g.Uv0[a].y <= 1e-3f) continue;   // the sunk start ring, the next axis
                if (g.Uv0[a].x == h.Uv0[a].x) continue;            // untwisted: nothing to compare
                for (int k = 0; k < na; k += Mathf.Max(1, na / 5))
                {
                    Vector3 nn = g.Normals[a + k];
                    Vector3 g1 = Grain(g, a, k, b, nb, nn), g0 = Grain(h, a, k, b, nb, nn);
                    if (g1 == Vector3.zero || g0 == Vector3.zero) continue;
                    Vector4 t1 = g.Tangents[a + k], t0 = h.Tangents[a + k];
                    Vector3 b1 = Vector3.Cross(nn, t1).normalized * t1.w, b0 = Vector3.Cross(nn, t0).normalized * t0.w;
                    float turnGrain = Vector3.Dot(nn, Vector3.Cross(g0, g1)), turnB = Vector3.Dot(nn, Vector3.Cross(b0, b1));
                    float db = Vector3.Dot(b1, g1);
                    tested++;
                    worst = Mathf.Min(worst, db);
                    if (db <= 0f) return $"vertex {a + k}: bitangent . grain {db:F3} <= 0";
                    if (Mathf.Abs(turnGrain) < 1e-4f || Mathf.Abs(turnB) < 1e-4f) return $"vertex {a + k}: no turn (grain {turnGrain:E2}, bitangent {turnB:E2})";
                    if (turnGrain * turnB < 0f) return $"vertex {a + k}: the grain turns {turnGrain:F3}, the bitangent {turnB:F3} (wrong way)";
                }
            }
            if (tested < 20) return $"only {tested} slots tested";
            return null;
        }

        // unit direction of the bark's grain (U constant) on the triangle (ring a slot k, slot k + 1, ring b slot k),
        // pointing toward ring b, in the plane of nn (0 if degenerate). Ring slots keep their rest directions under
        // the twist, so the triangle is the same in both builds and only U differs.
        static Vector3 Grain(ShrubBarkGeometry g, int a, int k, int b, int nb, Vector3 nn)
        {
            if (k + 1 >= nb + 1) return Vector3.zero;
            Vector3 p0 = g.Positions[a + k], e1 = g.Positions[a + k + 1] - p0, e2 = g.Positions[b + k] - p0;
            float u1 = g.Uv0[a + k + 1].x - g.Uv0[a + k].x, u2 = g.Uv0[b + k].x - g.Uv0[a + k].x;
            Vector3 nt = Vector3.Cross(e1, e2);
            float nn2 = nt.sqrMagnitude;
            if (nn2 < 1e-16f) return Vector3.zero;
            Vector3 grad = (u1 * Vector3.Cross(nt, e2) + u2 * Vector3.Cross(e1, nt)) / nn2;
            Vector3 v = Vector3.Cross(nt, grad);
            if (Vector3.Dot(v, e2) < 0f) v = -v;
            v -= nn * Vector3.Dot(v, nn);
            return v.sqrMagnitude < 1e-16f ? Vector3.zero : v.normalized;
        }

        public static string SameUv0(ShrubData x, ShrubData y)
        {
            ShrubBarkGeometry[] gx = Lods(x), gy = Lods(y);
            for (int l = 0; l < 3; l++)
            {
                if (gx[l].Uv0.Length != gy[l].Uv0.Length) return $"LOD{l} sizes differ";
                for (int i = 0; i < gx[l].Uv0.Length; i++) if (!Same(gx[l].Uv0[i], gy[l].Uv0[i])) return $"LOD{l} vertex {i}: UV0 differs";
            }
            return null;
        }

        public static string SameSizes(ShrubData x, ShrubData y)
        {
            ShrubBarkGeometry[] gx = Lods(x), gy = Lods(y);
            for (int l = 0; l < 3; l++)
                if (gx[l].Positions.Length != gy[l].Positions.Length || gx[l].Indices.Length != gy[l].Indices.Length)
                    return $"LOD{l}: {gx[l].Positions.Length} vs {gy[l].Positions.Length} vertices";
            return null;
        }

        // consecutive LOD0 rings of a deformed axis (the sunk start ring excluded: its spacing is the sink): the twist
        // between them / (pi / Lobes) <= 0.9 (+ float slack), unless either ring's segment sits at the ring cap
        // (2 x maxRingsPerSegment rings with t > 0; collar rings count, which only skips more)
        public static string RingTurnBelowCap(ShrubData d, ShrubBuildSettings s, uint seed, out float worst)
        {
            worst = 0f;
            ShrubGnarl.Field f = ShrubGnarl.Prepare(d.Segments, Continuations(d), s, seed);
            ShrubBarkGeometry g = d.BarkGeometry;
            List<(int i, int sides)> runs = RingRuns(g);
            var ringsOf = new Dictionary<int, int>();
            foreach (var (i, _) in runs) { int si = Seg(g.Uv1[i]); if (g.Uv1[i].y > 0f) ringsOf[si] = (ringsOf.TryGetValue(si, out int c) ? c : 0) + 1; }
            int cap = 2 * Mathf.Max(1, s.maxRingsPerSegment), tested = 0;
            for (int q = 1; q < runs.Count; q++)
            {
                var (i0, n0) = runs[q - 1]; var (i1, n1) = runs[q];
                int s0 = Seg(g.Uv1[i0]), s1 = Seg(g.Uv1[i1]);
                ShrubSegment a = d.Segments[s0], b = d.Segments[s1];
                if (a.axisStart != b.axisStart || n0 != n1 || i1 != i0 + n0 + 1 || !f.on[s0] || !f.on[s1]) continue;
                if (g.Uv0[i0].y < d.Segments[a.axisStart].wind.y) continue;   // the sunk start ring
                if ((ringsOf.TryGetValue(s0, out int c0) ? c0 : 0) >= cap || (ringsOf.TryGetValue(s1, out int c1) ? c1 : 0) >= cap) continue;
                int L = ShrubGnarl.Lobes(s, b.level, d.Segments[b.axisStart].parent < 0, n1);
                if (L <= 0) continue;
                float dt = Mathf.Abs(ShrubGnarl.TwistAt(in f, d.Segments, s1, g.Uv1[i1].y, 0f) - ShrubGnarl.TwistAt(in f, d.Segments, s0, g.Uv1[i0].y, 0f));
                float ratio = dt / (Mathf.PI / L);
                worst = Mathf.Max(worst, ratio);
                tested++;
                if (ratio > 0.9f + 1e-3f) return $"rings at vertices {i0} / {i1} (segments {s0} / {s1}) turn {ratio:F3} x half a lobe period";
            }
            return tested >= 10 ? null : $"only {tested} ring pairs tested";
        }

        // the first stem's two rings at t = 0 of segment 0 (the sunk start ring and the first ring: with rootSink 0 at
        // the same place) coincide vertex for vertex within 1e-5 r0
        public static string SunkRingsCoincide(ShrubData d)
        {
            ShrubBarkGeometry g = d.BarkGeometry;
            var found = new List<(int i, int sides)>();
            foreach (var (i, sides) in RingRuns(g)) if (Seg(g.Uv1[i]) == 0 && g.Uv1[i].y == 0f) found.Add((i, sides));
            if (found.Count != 2) return $"{found.Count} rings at t = 0 of segment 0 (want 2)";
            if (found[0].sides != found[1].sides) return "the two rings have different sides";
            float r0 = d.Segments[0].axisRadius0.w, worst = 0f;
            for (int k = 0; k <= found[0].sides; k++) worst = Mathf.Max(worst, (g.Positions[found[0].i + k] - g.Positions[found[1].i + k]).magnitude);
            return worst <= 1e-5f * r0 ? null : $"the sunk start ring and the first ring are {worst / r0:F4} r0 apart";
        }

        static ShrubBarkGeometry[] Lods(ShrubData d) => new[] { d.BarkGeometry, d.BarkLodGeometry[0], d.BarkLodGeometry[1] };
        static int Seg(Vector4 uv1) => (int)(uv1.x + 0.5f);

        // a segment ShrubGnarl deforms: grammar level <= gnarlMaxLevel (3+ are volume twigs), it and its axis' first
        // segment at least gnarlMinRadius at the base
        public static bool Deformed(ShrubData d, ShrubBuildSettings s, int si)
        {
            ShrubSegment g = d.Segments[si];
            return g.level <= Mathf.Min(s.gnarlMaxLevel, 2) && g.axisRadius0.w >= s.gnarlMinRadius
                && d.Segments[g.axisStart].axisRadius0.w >= s.gnarlMinRadius;
        }

        static bool Same(Vector4 a, Vector4 b) => a.x == b.x && a.y == b.y && a.z == b.z && a.w == b.w;
        static bool Same(Vector3 a, Vector3 b) => a.x == b.x && a.y == b.y && a.z == b.z;

        // positions, normals, tangents, UV0, UV1 and indices of all three bark LODs bit for bit
        public static string SameBark3(ShrubData x, ShrubData y)
        {
            ShrubBarkGeometry[] gx = Lods(x), gy = Lods(y);
            for (int l = 0; l < 3; l++)
            {
                ShrubBarkGeometry a = gx[l], b = gy[l];
                if (a.Positions.Length != b.Positions.Length || a.Indices.Length != b.Indices.Length) return $"LOD{l} sizes differ";
                for (int i = 0; i < a.Positions.Length; i++)
                    if (!(Same(a.Positions[i], b.Positions[i]) && Same(a.Normals[i], b.Normals[i]) && Same(a.Tangents[i], b.Tangents[i])
                          && Same(a.Uv0[i], b.Uv0[i]) && Same(a.Uv1[i], b.Uv1[i]))) return $"LOD{l} vertex {i} differs";
                for (int i = 0; i < a.Indices.Length; i++) if (a.Indices[i] != b.Indices[i]) return $"LOD{l} index {i} differs";
            }
            return null;
        }

        // every 7th LOD1 ring vertex on a deformed segment lies within 0.12 local radii (girth / 2 pi) of a LOD0 triangle
        // of the same segment id (a triangle belongs to every segment id among its vertices), beyond what the same vertex
        // of the rest build (gnarl off) is off its LOD0: a thin curved twig's LOD0 chords already miss its LOD1 rings by
        // up to ~0.15 r without any gnarl (hazel seed 23), which is not the gnarl's to fix. worst = the gnarl build's own.
        public static string LodsAgree(ShrubData d, ShrubData rest, ShrubBuildSettings s, out float worst)
        {
            worst = 0f;
            string fail = null;
            int seen = 0, tested = 0;
            ShrubBarkGeometry g1 = d.BarkLodGeometry[0], h1 = rest.BarkLodGeometry[0];
            // twist adds rings (ShrubGnarl.TwistRings), so the rest build may have other vertices: then each vertex is
            // measured against the worst rest-build LOD1 vertex of its segment instead of its own twin
            bool twins = g1.Positions.Length == h1.Positions.Length;
            Dictionary<int, List<int>> bySeg = TrianglesBySegment(d.BarkGeometry), restBySeg = TrianglesBySegment(rest.BarkGeometry);
            var restWorst = new Dictionary<int, float>();
            if (!twins)
                for (int i = 0; i < h1.Positions.Length; i++)
                {
                    if (h1.Uv0[i].z == 0f) continue;
                    int si = Seg(h1.Uv1[i]);
                    float o = DistanceToSegment(rest.BarkGeometry, restBySeg, si, h1.Positions[i]);
                    restWorst[si] = restWorst.TryGetValue(si, out float w0) ? Mathf.Max(w0, o) : o;
                }
            for (int i = 0; i < g1.Positions.Length; i++)
            {
                if (g1.Uv0[i].z == 0f) continue;
                int si = Seg(g1.Uv1[i]);
                if (!Deformed(d, s, si) || seen++ % 7 != 0) continue;
                float r = g1.Uv0[i].z / (2f * Mathf.PI);
                float off = DistanceToSegment(d.BarkGeometry, bySeg, si, g1.Positions[i]);
                float restOff = twins ? DistanceToSegment(rest.BarkGeometry, restBySeg, si, h1.Positions[i])
                              : restWorst.TryGetValue(si, out float rw) ? rw : 0f;
                tested++;
                worst = Mathf.Max(worst, off / r);
                if (off - restOff >= 0.12f * r && fail == null)
                    fail = $"LOD1 vertex {i} (segment {si}, level {d.Segments[si].level}, t {g1.Uv1[i].y:F2}) is {off / r:F3} local radii off LOD0 (rest build {restOff / r:F3})";
            }
            if (tested < 20) return $"only {tested} LOD1 vertices tested";
            return fail;
        }

        static float DistanceToSegment(ShrubBarkGeometry g0, Dictionary<int, List<int>> bySeg, int si, Vector3 p)
        {
            float best = float.MaxValue;
            if (bySeg.TryGetValue(si, out List<int> tris))
                foreach (int k in tris)
                    best = Mathf.Min(best, PointTriangle(p, g0.Positions[g0.Indices[k]], g0.Positions[g0.Indices[k + 1]], g0.Positions[g0.Indices[k + 2]]));
            return best;
        }

        static Dictionary<int, List<int>> TrianglesBySegment(ShrubBarkGeometry g0)
        {
            var bySeg = new Dictionary<int, List<int>>();
            for (int k = 0; k + 2 < g0.Indices.Length; k += 3)
                for (int c = 0; c < 3; c++)
                {
                    int si = Seg(g0.Uv1[g0.Indices[k + c]]);
                    if (!bySeg.TryGetValue(si, out List<int> list)) bySeg[si] = list = new List<int>();
                    if (list.Count == 0 || list[list.Count - 1] != k) list.Add(k);
                }
            return bySeg;
        }

        // ShrubData.Bounds holds every vertex of the three LODs, and so does the ShrubSystem rest box (centre, extents)
        public static string BoundsHold(ShrubData d, Vector3 centre, Vector3 extents)
        {
            Vector3 bMin = d.Bounds.center - d.Bounds.extents, bMax = d.Bounds.center + d.Bounds.extents;
            const float eps = 1e-5f;
            ShrubBarkGeometry[] gs = Lods(d);
            for (int l = 0; l < 3; l++)
                foreach (Vector3 p in gs[l].Positions)
                {
                    if (p.x < bMin.x - eps || p.y < bMin.y - eps || p.z < bMin.z - eps || p.x > bMax.x + eps || p.y > bMax.y + eps || p.z > bMax.z + eps)
                        return $"LOD{l} vertex {p} outside ShrubData.Bounds {bMin}..{bMax}";
                    Vector3 o = p - centre;
                    if (Mathf.Abs(o.x) > extents.x + eps || Mathf.Abs(o.y) > extents.y + eps || Mathf.Abs(o.z) > extents.z + eps)
                        return $"LOD{l} vertex {p} outside RestBounds {centre} +- {extents}";
                }
            return null;
        }

        // every grammar lateral off a deformed parent: its sunk start ring centre (pivot - axis x 0.6 parent radius) lies
        // inside the parent's deformed LOD0 bark with a 10 % margin - the ray from the parent's segment line through it
        // meets the parent axis' triangles at least 1.1 x farther out than the centre
        public static string LateralStartsInside(ShrubData d, ShrubBuildSettings s) => LateralStartsInside(d, s, out _, out _);

        // minMargin = the smallest (bark distance / sunk centre distance) along those rays; minSin = its lateral's sin(angle to the parent)
        public static string LateralStartsInside(ShrubData d, ShrubBuildSettings s, out float minMargin, out float minSin)
        {
            minMargin = float.MaxValue; minSin = 0f;
            ShrubBarkGeometry g = d.BarkGeometry;
            var byAxis = new Dictionary<int, List<int>>();
            for (int k = 0; k + 2 < g.Indices.Length; k += 3)
            {
                int a = d.Segments[Seg(g.Uv1[g.Indices[k]])].axisStart;
                if (!byAxis.TryGetValue(a, out List<int> list)) byAxis[a] = list = new List<int>();
                list.Add(k);
            }
            int tested = 0;
            for (int j = 0; j < d.Segments.Length; j++)
            {
                ShrubSegment c = d.Segments[j];
                if (c.axisStart != j || c.parent < 0 || c.level > 2 || !Deformed(d, s, c.parent)) continue;
                ShrubSegment p = d.Segments[c.parent];
                float rp = Mathf.Lerp(p.axisRadius0.w, p.sideRadius1.w, c.wind.w);
                Vector3 sunk = c.Pivot - c.Axis * (0.6f * rp);
                Vector3 q = p.PointAt(Mathf.Clamp01(Vector3.Dot(sunk - p.Pivot, p.Axis) / Mathf.Max(1e-6f, p.Length)));
                Vector3 dir = sunk - q;
                float dist = dir.magnitude;
                if (dist < 1e-6f) continue;
                dir /= dist;
                float hit = float.MaxValue;
                foreach (int k in byAxis[p.axisStart])
                {
                    float t = RayTriangle(q, dir, g.Positions[g.Indices[k]], g.Positions[g.Indices[k + 1]], g.Positions[g.Indices[k + 2]]);
                    if (t > 0f) hit = Mathf.Min(hit, t);
                }
                tested++;
                if (hit / dist < minMargin) { minMargin = hit / dist; minSin = Vector3.Cross(c.Axis, p.Axis).magnitude; }
                if (hit == float.MaxValue) return $"lateral {j}: the ray from its parent {c.parent} through the sunk centre meets no parent bark";
                if (hit <= 1.1f * dist) return $"lateral {j}: sunk centre {dist * 1000f:F2} mm out, parent bark at {hit * 1000f:F2} mm (parent {c.parent})";
            }
            if (tested < 3) return $"only {tested} laterals tested";
            return null;
        }

        // every vertex of a volume twig (level 3+) or of a segment thinner than gnarlMinRadius is bit for bit unmoved
        public static string ThinUntouched(ShrubData on, ShrubData off, ShrubBuildSettings s)
        {
            ShrubBarkGeometry[] ga = Lods(on), gb = Lods(off);
            int tested = 0;
            for (int l = 0; l < 3; l++)
            {
                if (ga[l].Positions.Length != gb[l].Positions.Length) return $"LOD{l} vertex counts differ";
                for (int i = 0; i < ga[l].Positions.Length; i++)
                {
                    ShrubSegment g = on.Segments[Seg(ga[l].Uv1[i])];
                    if (g.level < 3 && g.axisRadius0.w >= s.gnarlMinRadius) continue;
                    tested++;
                    if (!Same(ga[l].Positions[i], gb[l].Positions[i])) return $"LOD{l} vertex {i} (level {g.level}, r0 {g.axisRadius0.w:F4}) moved";
                }
            }
            return tested > 0 ? null : "no thin vertex tested";
        }

        public static string SameTubes(ShrubData a, ShrubData b)
        {
            if (a.Tubes.Length != b.Tubes.Length) return "tube counts differ";
            for (int i = 0; i < a.Tubes.Length; i++)
            {
                ShrubTube x = a.Tubes[i], y = b.Tubes[i];
                if (x.segs01 != y.segs01 || x.segs23 != y.segs23 || x.nextPrev != y.nextPrev || x.sinkParentR != y.sinkParentR
                    || x.flags != y.flags || x.maxRadius != y.maxRadius || x.axisStart != y.axisStart || x.pad != y.pad) return $"tube {i} differs";
            }
            return a.Tubes.Length > 0 ? null : "no tubes";
        }

        // distance from p to triangle abc (Ericson, closest point on triangle)
        public static float PointTriangle(Vector3 p, Vector3 a, Vector3 b, Vector3 c)
        {
            Vector3 ab = b - a, ac = c - a, ap = p - a;
            float d1 = Vector3.Dot(ab, ap), d2 = Vector3.Dot(ac, ap);
            if (d1 <= 0f && d2 <= 0f) return (p - a).magnitude;
            Vector3 bp = p - b;
            float d3 = Vector3.Dot(ab, bp), d4 = Vector3.Dot(ac, bp);
            if (d3 >= 0f && d4 <= d3) return (p - b).magnitude;
            float vc = d1 * d4 - d3 * d2;
            if (vc <= 0f && d1 >= 0f && d3 <= 0f) return (p - (a + ab * (d1 / (d1 - d3)))).magnitude;
            Vector3 cp = p - c;
            float d5 = Vector3.Dot(ab, cp), d6 = Vector3.Dot(ac, cp);
            if (d6 >= 0f && d5 <= d6) return (p - c).magnitude;
            float vb = d5 * d2 - d1 * d6;
            if (vb <= 0f && d2 >= 0f && d6 <= 0f) return (p - (a + ac * (d2 / (d2 - d6)))).magnitude;
            float va = d3 * d6 - d5 * d4;
            if (va <= 0f && d4 - d3 >= 0f && d5 - d6 >= 0f) return (p - (b + (c - b) * ((d4 - d3) / ((d4 - d3) + (d5 - d6))))).magnitude;
            float den = 1f / (va + vb + vc);
            return (p - (a + ab * (vb * den) + ac * (vc * den))).magnitude;
        }

        // Moller-Trumbore, both faces: the ray parameter, or -1
        public static float RayTriangle(Vector3 o, Vector3 dir, Vector3 a, Vector3 b, Vector3 c)
        {
            Vector3 e1 = b - a, e2 = c - a, pv = Vector3.Cross(dir, e2);
            float det = Vector3.Dot(e1, pv);
            if (Mathf.Abs(det) < 1e-14f) return -1f;
            float inv = 1f / det;
            Vector3 tv = o - a;
            float u = Vector3.Dot(tv, pv) * inv;
            if (u < 0f || u > 1f) return -1f;
            Vector3 qv = Vector3.Cross(tv, e1);
            float v = Vector3.Dot(dir, qv) * inv;
            if (v < 0f || u + v > 1f) return -1f;
            return Vector3.Dot(e2, qv) * inv;
        }
    }
    // ---- end gnarl checks ----

    // ---- spline checks (mirrored offline) ----
    // The Task 3c test bodies (trunk spline, ShrubSpline): plain C# over ShrubData, no NUnit / Editor calls.
    static class SplineCheck
    {
        public const uint Seed = 23u;

        // A straight vertical trunk of twenty internodes (tapering; a spline trunk needs >= 8, a coil ~16 per turn), one
        // lateral per node (golden-angle roll, 55 deg out, a kink up, a leaf volume at its tip) and a volume at the apex:
        // every bend measured is the spline's.
        public const string Grammar =
            "#iterations: 24\n" +
            "#axiom: T(20, 0.3)\n" +
            "T(k, w) : k > 0 -> !(w) F(0.175) [ /(k*137.5) &(55) !(w*0.4) F(0.2) ^(15) F(0.17) V(0.13, 1.4) ] T(k-1, w*0.95)\n" +
            "T(k, w) : k <= 0 -> !(w*0.6) F(0.2) V(0.22, 1.3)\n";

        // The same tree on a long bole: the first trunk internode is 30 % of the trunk (the start ring must stay buried when
        // segment 0 takes the bend at its middle).
        public const string GrammarLongBole =
            "#iterations: 24\n" +
            "#axiom: !(0.3) F(1.1) T(14, 0.28)\n" +
            "T(k, w) : k > 0 -> !(w) F(0.175) [ /(k*137.5) &(55) !(w*0.4) F(0.2) ^(15) F(0.17) V(0.13, 1.4) ] T(k-1, w*0.95)\n" +
            "T(k, w) : k <= 0 -> !(w*0.6) F(0.2) V(0.22, 1.3)\n";

        static readonly Dictionary<string, LSkeleton> skels = new Dictionary<string, LSkeleton>();
        public static LSkeleton Skeleton(string grammar = Grammar)
        {
            if (skels.TryGetValue(grammar, out LSkeleton k)) return k;
            if (!LSystemParser.TryParse(grammar, out LSystemGrammar g, out var errors))
                throw new System.InvalidOperationException("SplineCheck grammar: " + string.Join("; ", errors));
            k = TurtleInterpreter.Build(new LSystemRewriter().Rewrite(g, g.DefaultIterations, Seed, 0u), ShrubBuild.Turtle);
            skels[grammar] = k;
            return k;
        }

        public static ShrubData Build(ShrubBuildSettings s, bool enabled, string grammar = Grammar)
        {
            bool was = ShrubBuild.TrunkSplineEnabled;
            try { ShrubBuild.TrunkSplineEnabled = enabled; return ShrubBuild.BuildFromSkeleton(Skeleton(grammar), s, Seed, false); }
            finally { ShrubBuild.TrunkSplineEnabled = was; }
        }

        // Spline_StartRingStaysInTheGround cases: name, settings, grammar
        public static (string, ShrubBuildSettings, string)[] StartRingCases()
        {
            ShrubBuildSettings Thick(ShrubBuildSettings x) { x.radiusScale *= 3f; return x; }
            ShrubBuildSettings Rough(ShrubBuildSettings x)
            {
                x.buttressCount = new Vector2Int(4, 4); x.buttressFlare = 3f; x.ridgeCount = new Vector2Int(7, 7); x.ridgeDepth = 0.15f;
                x.ringSidesByLevel = new[] { 24, 12, 7, 4, 3 }; x.ovality = 0.1f;
                x.gnarlNoise = 1f; x.gnarlHollows = 1f; x.gnarlTopFactor = 1f; x.gnarlRadiusExponent = 0f; x.gnarlMinRadius = 0.004f;
                x.knotsPerMetre = 1.5f; x.knotHeight = 0.5f; x.knotBranchBase = 0.8f; x.sinew = 1f; x.gnarlTwistTurnsPerMetre = 0.5f;
                return x;
            }
            return new[]
            {
                ("windswept", Windswept(), Grammar), ("coil", Coil(), Grammar), ("lean 60", new ShrubBuildSettings { trunkLeanDeg = 60f }, Grammar),
                ("S", SCurve(), Grammar), ("literati", Literati(), Grammar),
                ("S long bole", SCurve(), GrammarLongBole), ("literati long bole", Literati(), GrammarLongBole),
                ("lean 60 long bole", new ShrubBuildSettings { trunkLeanDeg = 60f }, GrammarLongBole),
                ("literati long bole thick", Thick(Literati()), GrammarLongBole), ("lean 60 long bole thick", Thick(new ShrubBuildSettings { trunkLeanDeg = 60f }), GrammarLongBole),
                // Task 3d: the start ring's bound holds root buttresses (flare 3, the knob's limit), ridges, a split and the
                // strongest gnarl push
                ("lean 60 long bole thick, buttresses 3 + gnarl", Rough(Thick(new ShrubBuildSettings { trunkLeanDeg = 60f })), GrammarLongBole),
                ("literati long bole thick, buttresses 3 + gnarl", Rough(Thick(Literati())), GrammarLongBole),
            };
        }

        // the "For Tasks 8/9" styles (report): informal upright S, windswept lean + curve, literati, olive coil
        public static ShrubBuildSettings SCurve() => new ShrubBuildSettings { trunkCurveX = new[] { 0f, 0.05f, 0.13f, 0.16f, 0.1f, 0.03f, 0f } };
        public static ShrubBuildSettings Windswept() => new ShrubBuildSettings { trunkLeanDeg = 15f, trunkCurveX = new[] { 0f, 0f, 0.02f, 0.06f, 0.13f, 0.21f, 0.28f } };
        public static ShrubBuildSettings Literati() => new ShrubBuildSettings
        {
            trunkCurveX = new[] { 0f, 0.06f, 0.16f, 0.27f, 0.35f, 0.39f, 0.37f },
            trunkCurveZ = new[] { 0f, 0.02f, 0.05f, 0.08f, 0.1f, 0.1f, 0.14f },
        };
        public static ShrubBuildSettings Coil() => new ShrubBuildSettings { trunkCoilTurns = 1.25f, trunkCoilRadius = 0.07f, trunkLeanDeg = 8f };

        static bool Same(Vector4 a, Vector4 b) => a.x == b.x && a.y == b.y && a.z == b.z && a.w == b.w;
        static bool Same(Vector3 a, Vector3 b) => a.x == b.x && a.y == b.y && a.z == b.z;

        // segments, volumes, leaves, parts and the three bark LODs bit for bit
        public static string SameBuild(ShrubData a, ShrubData b)
        {
            if (a.Segments.Length != b.Segments.Length) return "segment counts differ";
            for (int i = 0; i < a.Segments.Length; i++)
            {
                ShrubSegment x = a.Segments[i], y = b.Segments[i];
                if (!Same(x.pivotLength, y.pivotLength) || !Same(x.axisRadius0, y.axisRadius0) || !Same(x.sideRadius1, y.sideRadius1)
                    || !Same(x.wind, y.wind) || x.parent != y.parent || x.level != y.level) return $"segment {i} differs";
            }
            if (a.Volumes.Length != b.Volumes.Length) return "volume counts differ";
            for (int i = 0; i < a.Volumes.Length; i++)
            {
                ShrubLeafVolume x = a.Volumes[i], y = b.Volumes[i];
                if (!Same(x.centreRadius, y.centreRadius) || !Same(x.radii, y.radii) || !Same(x.rotation, y.rotation) || !Same(x.attachPoint, y.attachPoint))
                    return $"volume {i} differs";
            }
            if (a.Leaves.Length != b.Leaves.Length) return "leaf counts differ";
            for (int i = 0; i < a.Leaves.Length; i++)
            {
                ShrubLeaf x = a.Leaves[i], y = b.Leaves[i];
                if (x.volumeRank != y.volumeRank || x.segmentT != y.segmentT || !Same(x.localPos, y.localPos) || x.sizePetiole != y.sizePetiole
                    || x.tipOct != y.tipOct || x.rollHash != y.rollHash) return $"leaf {i} differs";
            }
            ShrubBarkGeometry[] ga = { a.BarkGeometry, a.BarkLodGeometry[0], a.BarkLodGeometry[1] };
            ShrubBarkGeometry[] gb = { b.BarkGeometry, b.BarkLodGeometry[0], b.BarkLodGeometry[1] };
            for (int l = 0; l < 3; l++)
            {
                if (ga[l].Positions.Length != gb[l].Positions.Length) return $"LOD{l} vertex counts differ";
                for (int i = 0; i < ga[l].Positions.Length; i++)
                    if (!Same(ga[l].Positions[i], gb[l].Positions[i]) || !Same(ga[l].Normals[i], gb[l].Normals[i])) return $"LOD{l} vertex {i} differs";
            }
            return null;
        }

        static Vector3 ClosestOnSegment(in ShrubSegment g, Vector3 p) =>
            g.PointAt(Mathf.Clamp01(Vector3.Dot(p - g.Pivot, g.Axis) / Mathf.Max(1e-9f, g.Length)));

        // Every lateral's start is inside its warped parent (on its line within the parent's radius) at the same distance
        // and the same joint angle as unbent; every leaf volume keeps its offset from its attach segment (length and angle
        // to the segment's axis) within 1e-3 relative. Same skeleton, so the records correspond index for index.
        public static string LateralsFollow(ShrubData on, ShrubData off)
        {
            if (on.Segments.Length != off.Segments.Length) return $"segment counts differ ({on.Segments.Length} vs {off.Segments.Length})";
            int tested = 0;
            for (int j = 0; j < on.Segments.Length; j++)   // volume twigs too (built in the turned volume frames)
            {
                ShrubSegment c = on.Segments[j], c0 = off.Segments[j];
                if (c.parent < 0 || c.level == on.Segments[c.parent].level) continue;   // continuations
                ShrubSegment p = on.Segments[c.parent], p0 = off.Segments[c0.parent];
                float d = (c.Pivot - ClosestOnSegment(p, c.Pivot)).magnitude, d0 = (c0.Pivot - ClosestOnSegment(p0, c0.Pivot)).magnitude;
                float pr = Mathf.Max(p.axisRadius0.w, p.sideRadius1.w);
                if (d > pr) return $"lateral {j}: start {d * 1000f:F2} mm off its parent's line, parent radius {pr * 1000f:F2} mm";
                if (Mathf.Abs(d - d0) > 1e-4f * Mathf.Max(1f, p.Length)) return $"lateral {j}: start moved on its parent ({d0:F5} -> {d:F5} m)";
                float ang = Vector3.Dot(c.Axis, p.Axis), ang0 = Vector3.Dot(c0.Axis, p0.Axis);
                if (Mathf.Abs(ang - ang0) > 1e-4f) return $"lateral {j}: joint angle changed (cos {ang0:F5} -> {ang:F5})";
                tested++;
            }
            if (tested < 5) return $"only {tested} laterals tested";
            if (on.Volumes.Length != off.Volumes.Length) return "volume counts differ";
            for (int v = 0; v < on.Volumes.Length; v++)
            {
                ShrubLeafVolume a = on.Volumes[v], b = off.Volumes[v];
                if (a.attachSegment != b.attachSegment) return $"volume {v}: attach segment differs";
                Vector3 oa = a.Centre - a.AttachPoint, ob = b.Centre - b.AttachPoint;
                float la = oa.magnitude, lb = ob.magnitude;
                if (Mathf.Abs(la - lb) > 1e-3f * Mathf.Max(lb, 1e-3f)) return $"volume {v}: offset from its attach point {lb:F4} -> {la:F4} m";
                float ca = Vector3.Dot(oa / Mathf.Max(la, 1e-9f), on.Segments[a.attachSegment].Axis);
                float cb = Vector3.Dot(ob / Mathf.Max(lb, 1e-9f), off.Segments[b.attachSegment].Axis);
                if (Mathf.Abs(ca - cb) > 1e-3f) return $"volume {v}: angle to its attach segment changed (cos {cb:F4} -> {ca:F4})";
                float dv = (a.AttachPoint - on.Segments[a.attachSegment].End).magnitude;
                if (dv > 1e-4f) return $"volume {v}: attach point {dv * 1000f:F2} mm off its segment's end";
            }
            return on.Volumes.Length > 0 ? null : "no volumes";
        }

        // every segment (grammar and volume twigs) keeps its length within 1e-4 relative
        public static string LengthsKept(ShrubData on, ShrubData off)
        {
            if (on.Segments.Length != off.Segments.Length) return "segment counts differ";
            for (int i = 0; i < on.Segments.Length; i++)
            {
                float a = on.Segments[i].Length, b = off.Segments[i].Length;
                if (Mathf.Abs(a - b) > 1e-4f * Mathf.Max(b, 1e-4f)) return $"segment {i} (level {on.Segments[i].level}): length {b:F5} -> {a:F5}";
            }
            return null;
        }

        // The stem (level 0, the only level-0 axis here) in chain order: base, the point at half its arc length, top.
        public static void TrunkPoints(ShrubData d, out Vector3 bas, out Vector3 mid, out Vector3 top, out float L)
        {
            var chain = new List<int>();
            for (int i = 0; i < d.Segments.Length; i++) if (d.Segments[i].level == 0) chain.Add(i);
            chain.Sort((x, y) => d.Segments[x].chainDepth.CompareTo(d.Segments[y].chainDepth));
            L = 0f;
            foreach (int i in chain) L += d.Segments[i].Length;
            bas = d.Segments[chain[0]].Pivot;
            top = d.Segments[chain[chain.Count - 1]].End;
            mid = top;
            float acc = 0f;
            foreach (int i in chain)
            {
                ShrubSegment g = d.Segments[i];
                if (acc + g.Length >= 0.5f * L) { mid = g.PointAt((0.5f * L - acc) / Mathf.Max(1e-9f, g.Length)); break; }
                acc += g.Length;
            }
        }

        // The trunk's sunk start ring (LOD0 ring vertices of the root segment at the lowest along) has its highest point at or
        // below y = 0: the lean / curve must not stand the root collar out of the ground uphill.
        public static string StartRingBelowGround(ShrubData d, out float top)
        {
            top = float.MinValue;
            int root = -1;
            for (int i = 0; i < d.Segments.Length && root < 0; i++) if (d.Segments[i].parent < 0 && d.Segments[i].level == 0) root = i;
            if (root < 0) return "no root segment";
            ShrubBarkGeometry g = d.BarkGeometry;
            float lo = float.MaxValue;
            for (int i = 0; i < g.Positions.Length; i++)
                if (g.Uv0[i].z != 0f && (int)(g.Uv1[i].x + 0.5f) == root) lo = Mathf.Min(lo, g.Uv0[i].y);
            if (lo == float.MaxValue) return "no ring on the root segment";
            int n = 0;
            for (int i = 0; i < g.Positions.Length; i++)
                if (g.Uv0[i].z != 0f && (int)(g.Uv1[i].x + 0.5f) == root && g.Uv0[i].y <= lo + 1e-5f) { top = Mathf.Max(top, g.Positions[i].y); n++; }
            if (n < 3) return $"start ring has {n} vertices";
            float r0 = d.Segments[root].axisRadius0.w;
            return top <= 0f ? null : $"start ring stands {top * 1000f:F1} mm ({top / r0:F2} trunk radii) above the ground";
        }

        // every joint between consecutive trunk segments <= frac x the largest angle of a trunk segment off +Y
        public static string NoElbow(ShrubData d, float frac, out string stats)
        {
            var chain = new List<int>();
            for (int i = 0; i < d.Segments.Length; i++) if (d.Segments[i].level == 0) chain.Add(i);
            chain.Sort((x, y) => d.Segments[x].chainDepth.CompareTo(d.Segments[y].chainDepth));
            float tilt = 0f, worst = 0f; int at = -1;
            foreach (int i in chain) tilt = Mathf.Max(tilt, Vector3.Angle(d.Segments[i].Axis, Vector3.up));
            for (int k = 1; k < chain.Count; k++)
            {
                float a = Vector3.Angle(d.Segments[chain[k - 1]].Axis, d.Segments[chain[k]].Axis);
                if (a > worst) { worst = a; at = k; }
            }
            stats = $"largest tilt {tilt:F1} deg, worst joint {worst:F1} deg at trunk node {at} ({worst / Mathf.Max(tilt, 1e-3f):F2} of the tilt), {chain.Count} segments";
            if (chain.Count < 3) return "trunk too short: " + stats;
            return worst <= frac * tilt ? null : "elbow: " + stats;
        }

        // an S with zero end offset: the top within 0.05 H of the base in x / z, mid-height offset >= 0.1 H (H = the
        // trunk's length = its unbent height)
        public static string ApexOverBase(ShrubData d, out string stats)
        {
            TrunkPoints(d, out Vector3 b, out Vector3 m, out Vector3 t, out float H);
            float top = new Vector2(t.x - b.x, t.z - b.z).magnitude / H, mid = new Vector2(m.x - b.x, m.z - b.z).magnitude / H;
            stats = $"H {H:F3} m, top offset {top:F3} H, mid offset {mid:F3} H, top height {(t.y - b.y) / H:F3} H";
            if (top > 0.05f) return "apex not over the base: " + stats;
            if (mid < 0.1f) return "mid-height not offset: " + stats;
            return null;
        }
    }
    // ---- end spline checks ----

    // ---- task 3d checks (mirrored offline) ----
    // The Task 3d test bodies: plain C# over ShrubData / the build's own functions, no NUnit / Editor calls.
    static class T3dCheck
    {
        const uint Seed = 23u;

        // A crooked tree: sixteen trunk internodes kinked 18 deg each (rolled 100 deg), one lateral per node kinked -25 / +25
        // deg, leaf volumes at the tips - every joint a real corner for the smooth-centreline test.
        public const string Crooked =
            "#iterations: 20\n" +
            "#axiom: T(16, 0.3)\n" +
            "T(k, w) : k > 0 -> !(w) F(0.2) +(18) /(100) [ /(k*137.5) &(55) !(w*0.45) F(0.22) -(25) F(0.2) +(25) F(0.18) V(0.13, 1.4) ] T(k-1, w*0.94)\n" +
            "T(k, w) : k <= 0 -> !(w*0.6) F(0.2) V(0.22, 1.3)\n";

        static ShrubData Build(ShrubBuildSettings s, string grammar = SplineCheck.Grammar) => SplineCheck.Build(s, true, grammar);

        // the hazel grammar build (seed 23) of TreeTests.Build; the offline mirror sets its own
        public static System.Func<ShrubBuildSettings, ShrubData> Hazel;

        static int Seg(Vector4 uv1) => (int)(uv1.x + 0.5f);

        // TwistVariation_RateVaries: a thick ridged trunk at 1 turn / m. (1) variation 0.6, wavelength 0.5 m: along the first
        // stem's deformed run the rate factor stays inside 1 +- 1.25 x 0.6, swings over at least 0.6 of that range, and the
        // local twist rate the build realises (d TwistAt / d along, ramp 1 there) is the base rate x that factor within 3 %
        // of the base rate; rings stay sane and below the per-ring turn cap. (2) variation 1: some stretch turns back
        // (factor < 0), still sane, and the bark seam (gnarlTwistBark 1) stays in range.
        public static string RateVaries(out string stats)
        {
            stats = "";
            ShrubBuildSettings s = GnarlCheck.Ridged(1f, false);
            s.gnarlTwistVariation = 0.6f; s.gnarlTwistWavelength = 0.5f;
            ShrubData d = Hazel(s);
            ShrubGnarl.Field f = ShrubGnarl.Prepare(d.Segments, GnarlCheck.Continuations(d), s, Seed);
            float lo = float.MaxValue, hi = float.MinValue, worstErr = 0f; int n = 0;
            for (int si = 0; si < d.Segments.Length; si++)
            {
                ShrubSegment g = d.Segments[si];
                if (g.axisStart != 0 || !f.on[si]) continue;
                float rb0 = Mathf.Min(g.axisRadius0.w, g.sideRadius1.w);
                for (int q = 1; q < 16; q++)
                {
                    float t = q / 16f, al = g.wind.y + t * g.Length;
                    float fac = ShrubGnarl.RateAt(in f, si, al) / f.rate[si];
                    lo = Mathf.Min(lo, fac); hi = Mathf.Max(hi, fac);
                    if (rb0 < 2f * s.gnarlMinRadius) continue;   // the radius ramp is 1 from twice gnarlMinRadius
                    float dt = 0.002f / Mathf.Max(1e-4f, g.Length);
                    float dTw = (ShrubGnarl.TwistAt(in f, d.Segments, si, t + dt, 0f) - ShrubGnarl.TwistAt(in f, d.Segments, si, t - dt, 0f)) / (2f * dt * g.Length);
                    float realised = dTw / (2f * Mathf.PI);   // turns / m (theta = -2 pi x turns to the run's end: d/ds = +2 pi rate)
                    worstErr = Mathf.Max(worstErr, Mathf.Abs(realised - f.rate[si] * fac) / Mathf.Abs(f.rate[si]));
                    n++;
                }
            }
            float A = ShrubGnarl.VariationGain * 0.6f;
            stats = $"factor {lo:F3} .. {hi:F3} (allowed 1 +- {A:F2}), realised rate error {worstErr:P1} of the base over {n} samples";
            if (n < 20) return "too few samples: " + stats;
            if (lo < 1f - A - 1e-4f || hi > 1f + A + 1e-4f) return "factor outside the setting: " + stats;
            if (hi - lo < 0.6f * 2f * A) return "the rate hardly varies: " + stats;
            if (worstErr > 0.03f) return "TwistAt does not integrate the varying rate: " + stats;
            string e = GnarlCheck.Sane(d, s) ?? GnarlCheck.RingTurnBelowCap(d, s, Seed, out float wt);
            if (e != null) return "variation 0.6: " + e;
            // variation 1: a brief reversal, the bark following
            ShrubBuildSettings r = GnarlCheck.RoundTwist(0.3f);   // the seam range holds below ~0.9 turn per run (Task 3b)
            r.gnarlTwistVariation = 1f; r.gnarlTwistWavelength = 0.5f;
            ShrubData d1 = Hazel(r);
            ShrubGnarl.Field f1 = ShrubGnarl.Prepare(d1.Segments, GnarlCheck.Continuations(d1), r, Seed);
            float lo1 = float.MaxValue;
            for (int si = 0; si < d1.Segments.Length; si++)
                if (f1.on[si]) for (int q = 0; q <= 32; q++) lo1 = Mathf.Min(lo1, ShrubGnarl.RateAt(in f1, si, d1.Segments[si].wind.y + q / 32f * d1.Segments[si].Length) / f1.rate[si]);
            stats += $"; variation 1: lowest factor {lo1:F3}";
            if (lo1 >= 0f) return "variation 1 never turns back: " + stats;
            e = GnarlCheck.Sane(d1, r) ?? GnarlCheck.SeamInRange(d1, r, Seed, out _, out _);
            return e == null ? null : "variation 1: " + e;
        }

        // Split_StrandsUnequal: a 3-strand split at full depth, splitStrandVariation 1. On the section (ShrubTrunk, 720
        // samples round, mid-span) the strands' widths differ (widest / narrowest >= 1.25, narrowest >= 0.25 x even) and so
        // do the clefts' depths (deepest / shallowest cleft radius <= 0.8); the clefts wander along the span (some cleft
        // moves >= 0.05 x the even spacing); on the LOD0 mesh every stem ring at >= half depth still shows 3 clefts (local radius
        // minima) and the build stays sane with twist; variation 0 keeps the even section (widths equal within 2 %).
        public static string StrandsUnequal(out string stats)
        {
            stats = "";
            ShrubBuildSettings s = GnarlCheck.Split(0f);
            s.splitStrandVariation = 1f; s.gnarlTwistWavelength = 0.5f;
            const float L = 1.5f;
            ShrubTrunk.AxisSection a = ShrubTrunk.For(s, 0, true, 0.37f, 0.1f, null, null, L);
            ShrubBuildSettings e0 = GnarlCheck.Split(0f);
            ShrubTrunk.AxisSection b = ShrubTrunk.For(e0, 0, true, 0.37f, 0.1f, null, null, L);
            float mid = 0.4f * L;
            List<float> cl = Clefts(a, mid, out List<float> depth), cl0 = Clefts(b, mid, out _);
            if (cl.Count != 3 || cl0.Count != 3) return $"{cl.Count} / {cl0.Count} clefts (want 3)";
            List<float> w = Widths(cl), w0 = Widths(cl0);
            float wMax = Mathf.Max(w[0], Mathf.Max(w[1], w[2])), wMin = Mathf.Min(w[0], Mathf.Min(w[1], w[2]));
            float w0Max = Mathf.Max(w0[0], Mathf.Max(w0[1], w0[2])), w0Min = Mathf.Min(w0[0], Mathf.Min(w0[1], w0[2]));
            float dMax = Mathf.Max(depth[0], Mathf.Max(depth[1], depth[2])), dMin = Mathf.Min(depth[0], Mathf.Min(depth[1], depth[2]));
            List<float> cl2 = Clefts(a, 0.55f * L, out _);
            float wander = 0f;
            for (int j = 0; j < 3; j++) { float best = float.MaxValue; foreach (float c in cl2) best = Mathf.Min(best, Mathf.Abs(Mathf.DeltaAngle(c * Mathf.Rad2Deg, cl[j] * Mathf.Rad2Deg))); wander = Mathf.Max(wander, best * Mathf.Deg2Rad); }
            float even = 2f * Mathf.PI / 3f;
            stats = $"widths {w[0] / even:F2} {w[1] / even:F2} {w[2] / even:F2} x even, cleft radius {dMin:F3} .. {dMax:F3}, wander {wander / even:F3} x spacing";
            if (wMax / wMin < 1.25f || wMin < 0.25f * even) return "strands not uneven (or too thin): " + stats;
            if (dMin / dMax > 0.8f) return "clefts equally deep: " + stats;
            if (wander < 0.05f * even) return "clefts do not wander: " + stats;
            if (w0Max / w0Min > 1.02f) return "variation 0 is uneven: " + stats;
            ShrubData d = Hazel(s);
            int rings = 0;
            foreach (var (i, sides) in GnarlCheck.RingRuns(d.BarkGeometry))
            {
                ShrubSegment g = d.Segments[Seg(d.BarkGeometry.Uv1[i])];
                if (g.axisStart != 0) continue;
                float axisLen = 0f; for (int c = 0; c < d.Segments.Length; c++) if (d.Segments[c].axisStart == 0) axisLen += d.Segments[c].Length;
                float al = d.BarkGeometry.Uv0[i].y - d.Segments[0].wind.y, sp0 = s.splitStart * axisLen, sp1 = s.splitEnd * axisLen, bl = 0.3f * (sp1 - sp0);
                if (al < sp0 + 0.5f * bl || al > sp1 - 0.5f * bl) continue;   // at least half depth
                Vector3 c0 = Vector3.zero; for (int k = 0; k < sides; k++) c0 += d.BarkGeometry.Positions[i + k]; c0 /= sides;
                int minima = 0;
                for (int k = 0; k < sides; k++)
                {
                    float rp = (d.BarkGeometry.Positions[i + (k + sides - 1) % sides] - c0).magnitude, rk = (d.BarkGeometry.Positions[i + k] - c0).magnitude, rn = (d.BarkGeometry.Positions[i + (k + 1) % sides] - c0).magnitude;
                    if (rk < rp && rk <= rn) minima++;
                }
                rings++;
                if (minima != 3) return $"mesh ring at vertex {i}: {minima} clefts (want 3); " + stats;
            }
            if (rings < 3) return $"only {rings} full-depth stem rings; " + stats;
            ShrubBuildSettings t = GnarlCheck.Split(2f);
            t.splitStrandVariation = 1f; t.gnarlTwistVariation = 0.5f; t.gnarlTwistBark = 1f;
            string e = GnarlCheck.Sane(Hazel(t), t);
            return e == null ? null : "twisted uneven split: " + e;
        }

        // cleft angles (local minima of RadiusScale over 720 samples at full sides) and each cleft's scale
        static List<float> Clefts(in ShrubTrunk.AxisSection a, float along, out List<float> depth)
        {
            const int N = 720; var r = new float[N]; var cl = new List<float>(); depth = new List<float>();
            for (int k = 0; k < N; k++) r[k] = ShrubTrunk.RadiusScale(in a, k * 2f * Mathf.PI / N, along, 0.1f, 48);
            for (int k = 0; k < N; k++)
                if (r[k] < r[(k + N - 1) % N] && r[k] <= r[(k + 1) % N]) { cl.Add(k * 2f * Mathf.PI / N); depth.Add(r[k]); }
            return cl;
        }

        static List<float> Widths(List<float> cl)
        {
            var w = new List<float>();
            for (int j = 0; j < cl.Count; j++) w.Add(Mathf.Repeat(cl[(j + 1) % cl.Count] - cl[j], 2f * Mathf.PI));
            return w;
        }

        // The grammar laterals (axis starts of levels 1-2): attach -> axis end chord, horizontal.
        public static List<Vector3> LateralChords(ShrubData d)
        {
            var list = new List<Vector3>();
            for (int j = 0; j < d.Segments.Length; j++)
            {
                ShrubSegment c = d.Segments[j];
                if (c.axisStart != j || c.parent < 0 || c.level < 1 || c.level > 2) continue;
                list.Add(MaxEnd(d, j) - c.Pivot);
            }
            return list;
        }

        static Vector3 MaxEnd(ShrubData d, int axis)
        {
            int best = axis;
            for (int k = 0; k < d.Segments.Length; k++) if (d.Segments[k].axisStart == axis && d.Segments[k].chainDepth > d.Segments[best].chainDepth) best = k;
            return d.Segments[best].End;
        }

        // WindBias_LateralsPointDownwind: the windswept trunk (Task 3c style) + windBias 1, downwind 30 deg: the laterals'
        // horizontal directions have mean cos >= 0.7 with downwind (each one's, averaged) and their mean direction too;
        // bias 0 has neither (else the test proves nothing); every segment keeps its length (1e-4 relative); on the crooked
        // tree with the strongest gnarl every lateral's sunk start stays inside its parent's bark.
        public static string LateralsDownwind(out string stats)
        {
            stats = "";
            ShrubBuildSettings on = SplineCheck.Windswept(), off = SplineCheck.Windswept();
            on.windBias = 1f; on.windDirDeg = 30f;
            ShrubData a = Build(on), b = Build(off);
            Vector3 W = ShrubSpline.Downwind(on);
            float Score(ShrubData d, out float meanDir, out int n)
            {
                float sum = 0f; Vector3 acc = Vector3.zero; n = 0;
                foreach (Vector3 c in LateralChords(d))
                {
                    var h = new Vector3(c.x, 0f, c.z);
                    if (h.sqrMagnitude < 1e-10f) continue;
                    h.Normalize(); sum += Vector3.Dot(h, W); acc += h; n++;
                }
                meanDir = acc.sqrMagnitude > 1e-12f ? Vector3.Dot(acc.normalized, W) : 0f;
                return n > 0 ? sum / n : 0f;
            }
            float sa = Score(a, out float da, out int na), sb = Score(b, out float db, out _);
            stats = $"{na} laterals: mean cos {sa:F3} (bias 0: {sb:F3}), mean direction cos {da:F3} (bias 0: {db:F3})";
            if (na < 10) return "too few laterals: " + stats;
            if (sa < 0.7f || da < 0.7f) return "laterals not downwind: " + stats;
            if (sb >= 0.7f) return "bias 0 already downwind (the test proves nothing): " + stats;
            string e = SplineCheck.LengthsKept(a, b);
            if (e != null) return e;
            ShrubBuildSettings g = GnarlCheck.Strong();
            g.windBias = 1f; g.windDirDeg = 30f;
            ShrubData c = Build(g, Crooked);
            return GnarlCheck.LateralStartsInside(c, g);
        }

        // ring centres of a bark LOD, per axis in sweep order: (centre, segment, t, along), the sunk start ring excluded
        static Dictionary<int, List<(Vector3 c, int seg, float t)>> AxisRings(ShrubData d, ShrubBarkGeometry g)
        {
            var axes = new Dictionary<int, List<(Vector3, int, float)>>();
            foreach (var (i, sides) in GnarlCheck.RingRuns(g))
            {
                int si = Seg(g.Uv1[i]);
                ShrubSegment sg = d.Segments[si];
                if (g.Uv0[i].y < d.Segments[sg.axisStart].wind.y - 1e-6f) continue;   // the sunk start ring
                Vector3 c = Vector3.zero; for (int k = 0; k < sides; k++) c += g.Positions[i + k]; c /= sides;
                if (!axes.TryGetValue(sg.axisStart, out var list)) axes[sg.axisStart] = list = new List<(Vector3, int, float)>();
                list.Add((c, si, g.Uv1[i].y));
            }
            return axes;
        }

        // the worst joint corner on curved grammar axes (levels 0-2, r0 >= the LOD's straight radius): at a ring on a node (t = 1
        // with a continuation) the turn between the chords to its neighbour rings, over 1.5 x max(the largest turn at an
        // interior ring of the two segments, the LOD's ring turn limit); worstTurn = the largest turn at any ring (deg)
        static float WorstJoint(ShrubData d, ShrubBarkGeometry g, float limit, float straightBelow, out float worstTurn, out int joints)
        {
            worstTurn = 0f; joints = 0; float worst = 0f;
            foreach (var kv in AxisRings(d, g))
            {
                ShrubSegment a0 = d.Segments[kv.Key];
                if (a0.level > 2 || a0.axisRadius0.w < straightBelow) continue;
                var R = kv.Value;
                var turn = new float[R.Count];
                for (int i = 1; i + 1 < R.Count; i++)
                    turn[i] = Vector3.Angle(R[i].c - R[i - 1].c, R[i + 1].c - R[i].c);
                var inner = new Dictionary<int, float>();
                for (int i = 1; i + 1 < R.Count; i++)
                {
                    worstTurn = Mathf.Max(worstTurn, turn[i]);
                    if (R[i].t < 1f && R[i].t > 0f) inner[R[i].seg] = Mathf.Max(inner.TryGetValue(R[i].seg, out float x) ? x : 0f, turn[i]);
                }
                for (int i = 1; i + 1 < R.Count; i++)
                {
                    if (R[i].t != 1f || R[i + 1].seg == R[i].seg) continue;
                    float within = Mathf.Max(inner.TryGetValue(R[i].seg, out float u) ? u : 0f, inner.TryGetValue(R[i + 1].seg, out float v) ? v : 0f);
                    worst = Mathf.Max(worst, turn[i] / (1.5f * Mathf.Max(within, limit)));
                    joints++;
                }
            }
            return worst;
        }

        // Smooth_NoCornersAtJoints: the crooked tree (18 deg trunk kinks, 25 deg limb kinks) on the windswept spline.
        // smoothCentreline on: at every joint of a curved axis the ring-to-ring turn <= 1.5 x max(the turns inside its
        // two segments, 6 deg) at LOD0 (LOD1: its 9.5 deg); off: some joint breaks it (the test proves something);
        // continuation segments start at their parent's end radius (no radius step at a joint).
        public static string NoCorners(out string stats)
        {
            stats = "";
            ShrubBuildSettings on = SplineCheck.Windswept(), off = SplineCheck.Windswept();
            on.smoothCentreline = true;
            ShrubData a = Build(on, Crooked), b = Build(off, Crooked);
            float lim0 = ShrubBuild.SmoothTurn * Mathf.Rad2Deg, lim1 = lim0 * Mathf.Sqrt(2.5f);
            // LOD1 sweeps axes thinner than 6 mm straight (ShrubBuild.BarkLod.Mid): those are its polylines by design
            float w0 = WorstJoint(a, a.BarkGeometry, lim0, on.straightBelowRadius, out float t0, out int j0);
            float w1 = WorstJoint(a, a.BarkLodGeometry[0], lim1, Mathf.Max(on.straightBelowRadius, 0.006f), out float t1, out int j1);
            float wb = WorstJoint(b, b.BarkGeometry, lim0, off.straightBelowRadius, out float tb, out _);
            stats = $"LOD0 worst joint {w0:F2} of the bound ({j0} joints, largest ring turn {t0:F1} deg), LOD1 {w1:F2} ({j1}, {t1:F1} deg); off: {wb:F2} ({tb:F1} deg); vertices {a.BarkGeometry.Positions.Length} vs {b.BarkGeometry.Positions.Length}";
            if (j0 < 20) return "too few joints: " + stats;
            if (w0 > 1f || w1 > 1f) return "corner at a joint: " + stats;
            if (wb <= 1f) return "off has no corner (the test proves nothing): " + stats;
            for (int i = 0; i < a.Segments.Length; i++)
            {
                ShrubSegment g = a.Segments[i];
                if (g.parent < 0 || g.axisStart == i) continue;
                float r1 = a.Segments[g.parent].sideRadius1.w;
                if (Mathf.Abs(g.axisRadius0.w - r1) > 1e-6f * Mathf.Max(1f, r1)) return $"segment {i}: radius steps {r1:F5} -> {g.axisRadius0.w:F5} at its joint";
            }
            return null;
        }
    }
    // ---- end task 3d checks ----
}

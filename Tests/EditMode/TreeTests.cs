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
                if (!ShrubBarkGeometry.IsRingVertex(g.Uv0[i])) { i++; continue; }
                int j = i + 1;
                while (j < n && (Vector3)g.Uv1[j] == (Vector3)g.Uv1[i] && g.Uv0[j].y == g.Uv0[i].y && ShrubBarkGeometry.IsRingVertex(g.Uv0[j])) j++;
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

        // ---- Task 4: bark damage, shari (bodies in ShariCheck, mirrored offline); the hazel grammar, seed 23, trunk
        // sides 20, shariChance 1, shariStrips (2, 2)

        [Test]
        public void Shari_OnlyOnDamagedTrees() { ShariCheck.Hazel = Build; Assert.That(ShariCheck.OnlyOnDamaged(out _), Is.Null); }

        [Test]
        public void Shari_LipRisesAndCoreSinks() { ShariCheck.Hazel = Build; Assert.That(ShariCheck.LipRisesCoreSinks(out _), Is.Null); }

        [Test]
        public void Shari_SameOnEveryLod() { ShariCheck.Hazel = Build; Assert.That(ShariCheck.SameOnEveryLod(out _), Is.Null); }

        [Test]
        public void Shari_LifelinesFeedLimbs() { ShariCheck.Hazel = Build; Assert.That(ShariCheck.LifelinesFeedLimbs(out _), Is.Null); }

        // ---- Task 5: broken branches and jin (bodies in BreakCheck, mirrored offline); the hazel grammar, seed 23,
        // brokenChance 1, jinChance 1, minimum radii 0.003 (the hazel's branches qualify). Damage_OffIsToday: ID-BUILD.

        [Test]
        public void Broken_NothingGrowsPastTheBreak() { BreakCheck.Hazel = Build; Assert.That(BreakCheck.NothingPastBreak(out _), Is.Null); }

        [Test]
        public void Jin_IsBareAndPale() { BreakCheck.Hazel = Build; Assert.That(BreakCheck.JinBareAndPale(out _), Is.Null); }

        [Test]
        public void Damage_NeverBreaksTheTrunkAndKeepsFoliage() { BreakCheck.Hazel = Build; Assert.That(BreakCheck.TrunkAndFoliageKept(out _), Is.Null); }

        [Test]
        public void Broken_SameOnEveryLod() { BreakCheck.Hazel = Build; Assert.That(BreakCheck.BreakSameOnLods(out _), Is.Null); }

        [Test]
        public void Broken_CapUvContinuous() { BreakCheck.Hazel = Build; Assert.That(BreakCheck.CapUvContinuous(out _), Is.Null); }

        [Test]
        public void Broken_CapUvFollowsTheTwistedBark()
        {
            BreakCheck.Hazel = Build;
            // (the deform measures twist and grain shift from each run's end: 0 at a cut end, so the twist case checks the
            // pushed ring's positions and U; the counter-twist's mirror flips U on the whole axis, the cut end's ring too)
            Assert.That(BreakCheck.CapUvContinuous(BreakCheck.Twisted(1f), 0, out _), Is.Null, "twist, the bark following");
            Assert.That(BreakCheck.CapUvContinuous(BreakCheck.Twisted(-1f), 2, out _), Is.Null, "counter-twist");
        }

        [Test]
        public void Broken_CapNotShearedByTheTwist() { BreakCheck.Hazel = Build; Assert.That(BreakCheck.NoShear(out _), Is.Null); }

        [Test]
        public void Broken_FlatCutWithoutJag() { BreakCheck.Hazel = Build; Assert.That(BreakCheck.FlatCutWithoutJag(out _), Is.Null); }

        [Test]
        public void Broken_CapSeamPacking() { BreakCheck.Hazel = Build; Assert.That(BreakCheck.CapSeamPacking(out _), Is.Null); }

        [Test]
        public void DeadApex_TopIsDryAndBare() { BreakCheck.Hazel = Build; Assert.That(BreakCheck.DeadApexDry(out _), Is.Null); }

        [Test]
        public void Tubes_DeadWoodIsDry() { BreakCheck.Hazel = Build; Assert.That(BreakCheck.TubesDry(out _), Is.Null); }

        // Task 6 review minor (fixed in Task 7): a damaged species WITHOUT dry wood must not shade its dead wood black. The
        // shader multiplies every dry blend (mesh wDry / lip / crease, tube dry share) by _ShrubDryLook.w, which only
        // SetTree writes (1) for a species with dry wood; unset it reads 0.
        [Test]
        public void DryLook_EnableOnlyWithDryWood()
        {
            var sp = ScriptableObject.CreateInstance<ShrubSpecies>();
            try
            {
                Assert.That(ShrubLook.DryLookVector(sp).w, Is.EqualTo(0f), "no dry wood: the dry blends are off");
                var m = new MaterialPropertyBlock();
                ShrubLook.SetTree(m, sp);
                Assert.That(m.GetVector("_ShrubDryLook").w, Is.EqualTo(0f), "SetTree leaves the block alone without dry wood");
                sp.dryAlbedo = Texture2D.grayTexture;
                Assert.That(ShrubLook.DryLookVector(sp).w, Is.EqualTo(1f), "dry wood: enabled");
                ShrubLook.SetTree(m, sp);
                Assert.That(m.GetVector("_ShrubDryLook").w, Is.EqualTo(1f));
            }
            finally { Object.DestroyImmediate(sp); }
        }

        // Task 7: a needle card (aspect a = width / length, blade L, no petiole) reaches its farthest corner at
        // sqrt(1 + a^2 / 4) L from the twig; the leaf cull sphere (CSLeafCull) is petiole + blade + 0.02 m.
        [Test]
        public void NeedleCard_FitsCullSphere()
        {
            Assert.That(ShrubLeafShapes.CardReach(0.22f, 0.45f), Is.LessThanOrEqualTo(0.22f + 0.02f), "a 0.45 card fits");
            Assert.That(ShrubLeafShapes.CardReach(0.22f, 0.45f), Is.EqualTo(Mathf.Sqrt(1f + 0.45f * 0.45f / 4f) * 0.22f).Within(1e-6f));
            Assert.That(ShrubLeafShapes.CardReach(0.3f, 1.2f), Is.GreaterThan(0.3f + 0.02f), "a 1.2 card pokes out of the sphere");
            Assert.That(ShrubLeafShapes.CardFitsCull(0.22f, 0.45f), Is.True);
            Assert.That(ShrubLeafShapes.CardFitsCull(0.3f, 1.2f), Is.False);
        }

        // Task 7: a NeedleCard build starts every card on its twig (no petiole) on the same twig points as the blade build
        // (same count; leafSpread is the card angle off the twig; the keep-inside-the-volume fit may turn / shrink less).
        [Test]
        public void NeedleCard_BuildHasNoPetiole()
        {
            var s = new ShrubBuildSettings();
            ShrubData blade = ShrubBuild.BuildFromSkeleton(HazelSkeleton(), s, Seed, false);
            ShrubData card = ShrubBuild.BuildFromSkeleton(HazelSkeleton(), s, Seed, false, null, ShrubLeafShape.NeedleCard);
            Assert.That(card.Leaves.Length, Is.EqualTo(blade.Leaves.Length));
            for (int i = 0; i < card.Leaves.Length; i++)
            {
                Assert.That(card.Leaves[i].sizePetiole >> 16, Is.EqualTo(0u), "card " + i + " has no petiole");
                Assert.That(card.Leaves[i].segmentT, Is.EqualTo(blade.Leaves[i].segmentT), "card " + i + " on the same twig point");
            }
        }

        // ---- Task 8: the oak species (Config/Shrub/OakTree.asset, grammar OakTreeGrammar.asset from
        // Tools~/TreeAssets/oak.lsys). Seed = the oak's first variant seed. The check bodies are OakCheck (plain C#, mirrored
        // offline against the grammar text and the asset's build settings).
        const string OakPath = "Assets/TerrainGen/Config/Shrub/OakTree.asset";

        static ShrubSpecies Oak()
        {
            var sp = AssetDatabase.LoadAssetAtPath<ShrubSpecies>(OakPath);
            Assert.That(sp, Is.Not.Null, OakPath);
            Assert.That(sp.grammar != null && sp.grammar.IsValid, Is.True, "oak grammar parses");
            Assert.That(sp.variantSeeds != null && sp.variantSeeds.Length > 0, Is.True, "oak variant seeds");
            Assert.That(sp.variantSeeds[0], Is.EqualTo(OakCheck.Seed), "OakCheck.Seed is the oak's first variant seed");
            return sp;
        }

        static void ReleaseMeshes(ShrubData d)
        {
            if (d == null) return;
            if (d.Bark != null) Object.DestroyImmediate(d.Bark);
            if (d.BarkLods != null) foreach (var m in d.BarkLods) if (m != null) Object.DestroyImmediate(m);
        }

        [Test]
        public void Oak_IsATree()
        {
            ShrubSpecies sp = Oak();
            ShrubData d = ShrubBuild.Build(sp, OakCheck.Seed);
            try { Assert.That(OakCheck.IsATree(d, sp.build, out string stats), Is.Null, stats); }
            finally { ReleaseMeshes(d); }
        }

        // ---- Task 7i (2026-12-24): SpeedTree-method wood on the oak, one seed (OakCheck.Seed). UNRUN until the Editor batch.
        [Test]
        public void Wood7i_OffByDefault()
        {
            var s = new ShrubBuildSettings();
            Assert.That(s.jointBarkBand, Is.EqualTo(0f)); Assert.That(s.prunedKnotChance, Is.EqualTo(0f));
            Assert.That(s.forceAttract, Is.EqualTo(0f)); Assert.That(s.ringOptimizeAngle, Is.EqualTo(0f));
            Assert.That(s.collisionAvoid, Is.EqualTo(0f));
            Assert.That(ShrubForces.Active(s, null), Is.False, "forces off");
            Assert.That(ShrubRingOpt.Active(s), Is.False, "adaptive rings off");
            var hz = AssetDatabase.LoadAssetAtPath<ShrubSpecies>(HazelPath);
            Assert.That(hz.barkDisplace, Is.EqualTo(0f), "hazel: no displacement");
            var m = new MaterialPropertyBlock();
            ShrubLook.SetWood(m, hz);
            Assert.That(m.HasVector("_ShrubBarkDisp"), Is.False, "hazel block carries no displacement");
        }

        [Test]
        public void Wood7i_OakAdaptiveRings_FewerVertsFilletsIntact()
        {
            ShrubSpecies sp = Oak();
            Assert.That(sp.build.ringOptimizeAngle, Is.GreaterThan(0f), "oak opts in");
            bool ro = ShrubBuild.RingOptEnabled;
            ShrubData on = null, off = null;
            try
            {
                ShrubBuild.RingOptEnabled = true; ShrubRingOpt.Last = default; on = ShrubBuild.Build(sp, OakCheck.Seed);
                int removed = ShrubRingOpt.Last.removed;
                ShrubBuild.RingOptEnabled = false; off = ShrubBuild.Build(sp, OakCheck.Seed);
                Assert.That(removed, Is.GreaterThan(0), "rings removed");
                Assert.That(on.BarkGeometry.Positions.Length, Is.LessThan(off.BarkGeometry.Positions.Length), "LOD0 lighter");
                Assert.That(on.BarkLodGeometry[0].Positions.Length, Is.LessThanOrEqualTo(off.BarkLodGeometry[0].Positions.Length), "LOD1 not heavier");
                foreach (var p in on.BarkGeometry.Positions) Assert.That(float.IsNaN(p.x + p.y + p.z), Is.False);
                int n = on.BarkGeometry.Positions.Length;
                foreach (int i in on.BarkGeometry.Indices) Assert.That(i >= 0 && i < n, Is.True, "indices remapped");
            }
            finally { ShrubBuild.RingOptEnabled = ro; ReleaseMeshes(on); ReleaseMeshes(off); }
            // the fillet gates still hold on the oak with the Task 7i knobs (Check builds with adaptive rings off itself)
            string fail = ShrubJoint.Check(() => ShrubBuild.Build(sp, OakCheck.Seed), out ShrubJoint.Stats st);
            Assert.That(fail, Is.Null, fail);
            Assert.That(ShrubJoint.FailedGates(st), Is.Empty);
        }

        [Test]
        public void Wood7i_OakPrunedKnots_MarkTheBole()
        {
            ShrubSpecies sp = Oak();
            ShrubData d = ShrubBuild.Build(sp, OakCheck.Seed);
            try
            {
                var f = ShrubGnarl.Prepare(d.Segments, GnarlCheck.Continuations(d), sp.build, OakCheck.Seed);
                int pruned = 0;
                foreach (var q in f.feats) if (q.kind >= 4 && q.kind <= 6) pruned++;
                Assert.That(pruned, Is.GreaterThan(0), "pruned sites placed");
                int marked = 0; var g = d.BarkGeometry;
                for (int i = 0; i < g.Uv1.Length; i++)
                    if (Mathf.Abs(g.Uv1[i].w - 0.62f) < 1e-4f || Mathf.Abs(g.Uv1[i].w - 0.28f) < 1e-4f || Mathf.Abs(g.Uv1[i].w - 0.24f) < 1e-4f) marked++;
                Assert.That(marked, Is.GreaterThan(0), "knot core / lip marks on the bark");
            }
            finally { ReleaseMeshes(d); }
        }

        [Test]
        public void Wood7i_OakForces_TurnLimbsKeepHeight()
        {
            ShrubSpecies sp = Oak();
            bool fe = ShrubBuild.ForcesEnabled;
            ShrubData d = null;
            try
            {
                ShrubBuild.ForcesEnabled = true; ShrubForces.Last = default;
                d = ShrubBuild.Build(sp, OakCheck.Seed);
                Assert.That(ShrubForces.Last.lobes, Is.GreaterThan(0), "crown lobes");
                Assert.That(ShrubForces.Last.turned, Is.GreaterThan(0), "limbs turned into the lobes");
                Assert.That(ShrubForces.Last.maxTurnDeg, Is.LessThanOrEqualTo(sp.build.forceMaxTurnDeg + 1e-3f), "turn bound");
                Assert.That(OakCheck.IsATree(d, sp.build, out string stats), Is.Null, stats);
            }
            finally { ShrubBuild.ForcesEnabled = fe; ReleaseMeshes(d); }
        }

        const uint CollideSeed = 2u;   // harness SHRUB_COLLIDE=1: oak seed 2 has 3 avoidance turns + 1 stop (seed 13 none)
        [Test]
        public void Wood7i_CollisionOptIn_Builds()
        {
            ShrubSpecies sp = Oak();
            var s = JsonUtility.FromJson<ShrubBuildSettings>(JsonUtility.ToJson(sp.build));
            s.collisionAvoid = 1f;
            ShrubForces.Last = default;
            var sp2 = Object.Instantiate(sp); sp2.build = s;
            ShrubData d = ShrubBuild.Build(sp2, CollideSeed);
            var hits = ShrubForces.Last;
            ShrubData d0 = ShrubBuild.Build(sp, CollideSeed);   // the same oak, collision off
            Object.DestroyImmediate(sp2);
            try
            {
                foreach (var p in d.BarkGeometry.Positions) Assert.That(float.IsNaN(p.x + p.y + p.z), Is.False);
                Assert.That(hits.collisions + hits.stopped, Is.GreaterThan(0), "collision avoidance acted on the oak");
                // end-point clearance: segment ends of one axis closer than the two radii to another axis' segment
                int near = NearEnds(d), near0 = NearEnds(d0);
                Assert.That(near, Is.LessThanOrEqualTo(near0), $"ends touching another limb: {near} with avoidance, {near0} without");
            }
            finally { ReleaseMeshes(d); ReleaseMeshes(d0); }
        }

        // segment ends (levels >= 1) within (own radius + other radius) of a segment of another axis that is not its
        // parent axis (the fork itself is not a collision)
        static int NearEnds(ShrubData d)
        {
            var sg = d.Segments; int cnt = 0;
            for (int a = 0; a < sg.Length; a++)
            {
                if (sg[a].level < 1) continue;
                Vector3 e = sg[a].End; float ra = sg[a].sideRadius1.w;
                int pa = sg[sg[a].axisStart].parent, paAx = pa >= 0 ? sg[pa].axisStart : -1;
                for (int b = 0; b < sg.Length; b++)
                {
                    if (sg[b].axisStart == sg[a].axisStart || sg[b].axisStart == paAx || sg[b].level < 1) continue;
                    int pb = sg[sg[b].axisStart].parent;
                    if (pb >= 0 && sg[pb].axisStart == sg[a].axisStart) continue;   // a child axis of this one
                    Vector3 p0 = sg[b].Pivot, p1 = sg[b].End, ab = p1 - p0;
                    float tt = Mathf.Clamp01(Vector3.Dot(e - p0, ab) / Mathf.Max(1e-9f, ab.sqrMagnitude));
                    if ((p0 + ab * tt - e).magnitude < ra + Mathf.Lerp(sg[b].axisRadius0.w, sg[b].sideRadius1.w, tt)) { cnt++; break; }
                }
            }
            return cnt;
        }

        [Test]
        public void Wood7i_OakBarkDisplacementUniforms()
        {
            ShrubSpecies sp = Oak();
            Assert.That(sp.barkDisplace, Is.GreaterThan(0f));
            Vector4 v = ShrubLook.BarkDispVector(sp);
            Assert.That(v.x, Is.EqualTo(sp.barkDisplace)); Assert.That(v.y, Is.EqualTo(sp.barkDisplaceFade.x));
            Assert.That(v.z, Is.EqualTo(1f / (sp.barkDisplaceFade.y - sp.barkDisplaceFade.x)).Within(1e-5f));
            Assert.That(v.w, Is.GreaterThan(0f), "mip floored by the ring spacing");
            var m = new MaterialPropertyBlock();
            ShrubLook.SetTree(m, sp);
            Assert.That(m.GetVector("_ShrubBarkDisp"), Is.EqualTo(v));
        }

        [Test]
        public void Oak_TrunkStifferThanLimbs()
        {
            ShrubData d = ShrubBuild.Build(Oak(), OakCheck.Seed);
            try { Assert.That(OakCheck.TrunkStifferThanLimbs(d, out string stats), Is.Null, stats); }
            finally { ReleaseMeshes(d); }
        }

        // Task 7d: the pad pre-cull's sphere (ShrubLeafLod.PadBounds: x + y) holds every rest leaf's cull sphere, and the
        // leaf LOD steps down with distance (one seed; the harness's PADWIND checks the wind poses)
        [Test]
        public void Oak_PadsHoldTheirLeavesAndLodStepsDown()
        {
            ShrubData d = ShrubBuild.Build(Oak(), OakCheck.Seed);
            try
            {
                Vector2[] pb = ShrubLeafLod.PadBounds(d, false);
                Assert.That(pb.Length, Is.EqualTo(d.Volumes.Length));
                foreach (ShrubLeaf l in d.Leaves)
                {
                    ShrubLeafVolume v = d.Volumes[l.Volume];
                    float need = (d.Segments[l.Segment].PointAt(l.T) - d.Segments[v.attachSegment].PointAt(v.radii.w)).magnitude + l.BladeLength + l.PetioleLength;
                    Assert.That(need, Is.LessThanOrEqualTo(pb[l.Volume].x + pb[l.Volume].y + 1e-4f), "a leaf outside its pad");
                }
                float f = ShrubLeafLod.FocalPixels(60f, 1080);
                var px = new Vector2(ShrubLeafLod.NearPixels, ShrubLeafLod.MidPixels);
                Assert.That(ShrubLeafLod.Pick(0.1f, 1f, 1f, 1f, f, 0.5f, px), Is.EqualTo(0), "near up close");
                Assert.That(ShrubLeafLod.Pick(0.1f, 1f, 1f, 5f, f, 0.5f, px), Is.EqualTo(2), "mid");
                Assert.That(ShrubLeafLod.Pick(0.1f, 1f, 1f, 40f, f, 0.5f, px), Is.EqualTo(1), "quad far");
                Assert.That(ShrubLeafLod.MidQuadIndices().Length, Is.EqualTo(ShrubLeafLod.MidIndexCount + ShrubLeafLod.QuadIndexCount));
            }
            finally { ReleaseMeshes(d); }
        }

        // Task 7e: the grove's threaded build (ShrubBuild.BuildMany on worker threads + CreateMeshes on this thread) is the
        // synchronous ShrubBuild.Build, bit for bit (one seed, two jobs on two threads).
        [Test]
        public void Oak_ThreadedBuildEqualsSync()
        {
            ShrubSpecies sp = Oak();
            ShrubData sync = ShrubBuild.Build(sp, OakCheck.Seed);
            ShrubBuild.BuildJob job = ShrubBuild.Job(sp, OakCheck.Seed);
            ShrubData[] many = ShrubBuild.BuildMany(new[] { job, job }, 2, out System.Exception[] errors);
            try
            {
                for (int k = 0; k < many.Length; k++)
                {
                    Assert.That(errors[k], Is.Null);
                    ShrubBuild.CreateMeshes(many[k], job.name);
                    ShrubData d = many[k];
                    Assert.That(d.Segments, Is.EqualTo(sync.Segments), "segments");
                    Assert.That(d.DepthStart, Is.EqualTo(sync.DepthStart), "depth start");
                    Assert.That(d.Volumes, Is.EqualTo(sync.Volumes), "volumes");
                    Assert.That(d.Leaves, Is.EqualTo(sync.Leaves), "leaves");
                    Assert.That(d.Cards, Is.EqualTo(sync.Cards), "cards");
                    Assert.That(d.Tubes, Is.EqualTo(sync.Tubes), "tubes");
                    Assert.That(d.BarkGeometry.Positions, Is.EqualTo(sync.BarkGeometry.Positions), "bark positions");
                    Assert.That(d.BarkGeometry.Uv1, Is.EqualTo(sync.BarkGeometry.Uv1), "bark uv1");
                    Assert.That(d.BarkGeometry.Indices, Is.EqualTo(sync.BarkGeometry.Indices), "bark indices");
                    for (int l = 0; l < d.BarkLodGeometry.Length; l++)
                        Assert.That(d.BarkLodGeometry[l].Positions, Is.EqualTo(sync.BarkLodGeometry[l].Positions), "bark lod " + (l + 1));
                    Assert.That(d.Bark != null && d.Bark.vertexCount == sync.Bark.vertexCount, Is.True, "bark mesh");
                }
            }
            finally { ReleaseMeshes(sync); foreach (var d in many) ReleaseMeshes(d); }
        }

        [Test]
        public void Oak_InstanceBoundsHoldWindPose()
        {
            ShrubData d = ShrubBuild.Build(Oak(), OakCheck.Seed);
            try { Assert.That(OakCheck.InstanceBoundsHoldWindPose(d), Is.Null); }
            finally { ReleaseMeshes(d); }
        }

        // ---- Task 9: the pine styles (Config/Shrub/Pine<Style>.asset, grammars Pine<Style>Grammar.asset, all from the
        // template Tools~/TreeAssets/pine.lsys + the style table in gen_tree_assets.py). One seed per test: the style's
        // first variant seed. Bodies in PineCheck (plain C#, mirrored offline).
        // Grove order = GpuFloraLayout.TreeNames: the oak, the calm oak (look round 1), the seven pine styles, the olive.
        const int Formal = 2, Informal = 3, Slanting = 4, Windswept = 5, Literati = 6, Ancient = 7;
        static readonly string[] GrovePaths =
        {
            OakPath,
            "Assets/TerrainGen/Config/Shrub/OakTreeCalm.asset",
            "Assets/TerrainGen/Config/Shrub/PineFormalUpright.asset",
            "Assets/TerrainGen/Config/Shrub/PineInformalUpright.asset",
            "Assets/TerrainGen/Config/Shrub/PineSlanting.asset",
            "Assets/TerrainGen/Config/Shrub/PineWindswept.asset",
            "Assets/TerrainGen/Config/Shrub/PineLiterati.asset",
            "Assets/TerrainGen/Config/Shrub/PineAncient.asset",
            "Assets/TerrainGen/Config/Shrub/PineHighCrown.asset",   // Task 7h (slot 8)
            "Assets/TerrainGen/Config/Shrub/OliveTree.asset",       // Task 13 (slot 9, the olive stand)
        };

        static ShrubSpecies Species(int i)
        {
            var sp = AssetDatabase.LoadAssetAtPath<ShrubSpecies>(GrovePaths[i]);
            Assert.That(sp, Is.Not.Null, GrovePaths[i]);
            Assert.That(sp.grammar != null && sp.grammar.IsValid, Is.True, GrovePaths[i] + " grammar parses");
            Assert.That(sp.variantSeeds != null && sp.variantSeeds.Length > 0, Is.True, GrovePaths[i] + " variant seeds");
            return sp;
        }

        static string OnPine(int i, System.Func<ShrubData, ShrubSpecies, string> check)
        {
            ShrubSpecies sp = Species(i);
            ShrubData d = ShrubBuild.Build(sp, sp.variantSeeds[0]);
            try { return check(d, sp); }
            finally { ReleaseMeshes(d); }
        }

        [Test]
        public void Pine_FormalUprightIsStraight() => Assert.That(OnPine(Formal, (d, sp) => PineCheck.FormalStraight(d)), Is.Null);

        [Test]
        public void Pine_SlantingAndWindsweptLean()
        {
            Assert.That(OnPine(Slanting, (d, sp) => PineCheck.Leans(d, 12f)), Is.Null, "slanting");
            Assert.That(OnPine(Windswept, (d, sp) => PineCheck.Leans(d, 20f)), Is.Null, "windswept");
        }

        [Test]
        public void Pine_WindsweptBranchesOneSide() => Assert.That(OnPine(Windswept, (d, sp) => PineCheck.BranchesOneSide(d)), Is.Null);

        [Test]
        public void Pine_LiteratiBareBelow() => Assert.That(OnPine(Literati, (d, sp) => PineCheck.LiteratiBareBelow(d)), Is.Null);

        [Test]
        public void Pine_InformalUprightApexOverBase() => Assert.That(OnPine(Informal, (d, sp) => PineCheck.ApexOverBase(d)), Is.Null);

        // every pine style's first variant seed: segments and leaves inside ShrubSystemCpu.InstanceBounds at rest and at 30 m/s
        [Test]
        public void Pine_InstanceBoundsHoldWindPose()
        {
            for (int i = 1; i < GrovePaths.Length; i++)
                Assert.That(OnPine(i, (d, sp) => OakCheck.InstanceBoundsHoldWindPose(d)), Is.Null, GrovePaths[i]);
        }

        // ---- look round 1 (2026-12-23 user notes). One seed each (the species' first variant seed); bodies in OakCheck /
        // PineCheck / GnarlCheck (mirrored offline).

        // "the oak branches sometimes become thicker further from the trunk": both oaks taper along every limb
        [Test]
        public void Oak_LimbsNeverThickenOutward()
        {
            foreach (int i in new[] { 0, 1 })
                Assert.That(OnPine(i, (d, sp) => OakCheck.Taper(d, out string st) is string f ? f + " | " + st : null), Is.Null, GrovePaths[i]);
        }

        // "the pines have a lump where the branches are": a whorl is a subtle collar (mean <= x1.12, worst <= x1.4; the
        // summed fork swell made x1.6 / x2.3 on the formal). Formal .. windswept: the literati's (and ancient's) burly gnarl
        // noise reads as lumps anywhere on its trunk (x1.18 at its whorls, x1.07 with gnarlNoise 0), so it is not measured.
        [Test]
        public void Pine_NoLumpsAtWhorls()
        {
            for (int i = Formal; i <= Windswept; i++)
                Assert.That(OnPine(i, (d, sp) => PineCheck.NoWhorlLumps(d, 1.12f, 1.4f, out string st) is string f ? f + " | " + st : null), Is.Null, GrovePaths[i]);
        }

        // "branches too regular": whorl counts vary, spacing varies, limbs spread up the trunk - the formal (the most
        // regular style, CV >= 0.1) and the informal upright (CV >= 0.1)
        [Test]
        public void Pine_WhorlsIrregular()
        {
            foreach (int i in new[] { Formal, Informal })
                Assert.That(OnPine(i, (d, sp) => PineCheck.WhorlsIrregular(d, 0.1f, out string st) is string f ? f + " | " + st : null), Is.Null, GrovePaths[i]);
        }

        // "a way thicker pine, very twisted, with dead parts": H / D <= 4.5, shari + jin / broken / dead top, >= 10 pads
        [Test]
        public void Pine_AncientIsMassiveAndDead() =>
            Assert.That(OnPine(Ancient, (d, sp) => PineCheck.Ancient(d, 4.5f, 10, out string st) is string f ? f + " | " + st : null), Is.Null);

        // "the extreme twisting one has horizontal edges": up close (LOD0) the wood turns <= ShrubGnarl.NearTwistTurn of half
        // a lobe period between rings on every twisted tree (the oak, windswept, literati, ancient)
        [Test]
        public void Twist_NoBandsUpClose()
        {
            foreach (int i in new[] { 0, Windswept, Literati, Ancient })
            {
                ShrubSpecies sp = Species(i);
                int cap = Mathf.CeilToInt(2 * Mathf.Max(1, sp.build.maxRingsPerSegment) * ShrubGnarl.AliasTurn / ShrubGnarl.NearTwistTurn - 1e-3f);
                Assert.That(OnPine(i, (d, s2) => GnarlCheck.RingTurnBelowCap(d, s2.build, s2.variantSeeds[0], out _, cap, ShrubGnarl.NearTwistTurn)), Is.Null, GrovePaths[i]);
            }
        }

        // every tree the grove places: species i, tree k of TreeCounts[i], seed variantSeeds[k % n]
        [Test]
        public void Grove_ShowsEveryDamageKind()
        {
            Assert.That(GpuFloraLayout.TreeSpeciesCount, Is.EqualTo(GrovePaths.Length));
            Assert.That(GpuFloraLayout.TreeCounts.Length, Is.EqualTo(GpuFloraLayout.TreeSpeciesCount));
            Assert.That(GpuFloraLayout.TreeNames.Length, Is.EqualTo(GpuFloraLayout.TreeSpeciesCount));
            var trees = new List<PineCheck.Damage>();
            for (int i = 0; i < GpuFloraLayout.TreeSpeciesCount; i++)
            {
                ShrubSpecies sp = Species(i);
                for (int k = 0; k < GpuFloraLayout.TreeCounts[i]; k++)
                {
                    uint seed = sp.variantSeeds[k % sp.variantSeeds.Length];
                    ShrubData d = ShrubBuild.Build(sp, seed);
                    try { trees.Add(PineCheck.DamageOf(d, GpuFloraLayout.TreeNames[i] + " seed " + seed)); }
                    finally { ReleaseMeshes(d); }
                }
            }
            Assert.That(PineCheck.EveryDamageKind(trees), Is.Null);
        }

        // ---- Task 3e: joint fillets (ShrubJoint; the checks are ShrubJoint.Check, shared with the offline harness's FILLET
        // line). The oak and every pine style on its first variant seed: the build with fillets, the same without the offset
        // (same rings and streams) and with ShrubJoint off. Built once per species (static cache: three oak builds are slow).
        static readonly Dictionary<int, (string fail, ShrubJoint.Stats st)> FilletCache = new Dictionary<int, (string, ShrubJoint.Stats)>();

        static ShrubJoint.Stats Fillet(int i, out string fail)
        {
            if (FilletCache.TryGetValue(i, out var c)) { fail = c.fail; return c.st; }
            ShrubSpecies sp = Species(i);
            Assert.That(sp.build.jointFillet, Is.True, GrovePaths[i] + " has joint fillets on");
            // the harness FILLET line's path: ShrubJoint.Check(build, out st) sets the switches, builds three times and
            // takes the skirt counts (skirtJoints, unskirted, ...) from the first build; the 3-build overload leaves them 0.
            // BuildMaths = ShrubBuild.Build without the meshes (Check reads the geometry only: nothing to release).
            ShrubBuild.BuildJob job = ShrubBuild.Job(sp, sp.variantSeeds[0]);
            fail = ShrubJoint.Check(() => ShrubBuild.BuildMaths(in job), out ShrubJoint.Stats st);
            FilletCache[i] = (fail, st);
            return st;
        }

        // one ShrubJoint.Gates condition on every grove tree (the harness FILLET line prints the same gates)
        static void OnEveryTree(string gate)
        {
            System.Func<ShrubJoint.Stats, bool> ok = ShrubJoint.Gate(gate);
            for (int i = 0; i < GrovePaths.Length; i++)
            {
                ShrubJoint.Stats st = Fillet(i, out string fail);
                Assert.That(st.joints, Is.GreaterThan(0), GrovePaths[i] + " has fillet joints | " + st);
                Assert.That(ok(st), Is.True, GrovePaths[i] + " | " + (fail ?? "") + " | " + st);
            }
        }

        // the push never flips a triangle, differs between neighbours by <= GradLimit x their distance, and the skirt
        // triangles are wound with their vertex normals
        [Test]
        public void Fillet_NoFolds() => OnEveryTree("NoFolds");

        // the child's buried rings land on the parent (the skirt) at some forks of every tree (not at every one: a joint
        // whose child never leaves its parent, or whose slots all fail, stays the plain pushed fillet, as on PineLiterati)
        [Test]
        public void Fillet_SkirtLands() => OnEveryTree("SkirtLands");

        // no parent-side vertex carries a bark blend weight (UV3.z > 0 only on child vertices at a crease and on skirts;
        // a sunk parent vertex is marked UV3.z = SunkMark < 0, so no triangle interpolates a blend onto the parent)
        [Test]
        public void Fillet_NoBarkBlendOnParent() => OnEveryTree("NoBarkBlendOnParent");

        // every parent vertex sunk under a skirt has a skirt triangle over it (none under a restored column: no dent)
        [Test]
        public void Fillet_SunkOnlyUnderSkirts() => OnEveryTree("SunkOnlyUnderSkirts");

        // a pushed vertex moves out of its own tube and ends outside the other one
        [Test]
        public void Fillet_OutsideBothTubes() => OnEveryTree("OutsideBothTubes");

        // rings away from every joint: bit-identical to ShrubJoint off (positions, normals, tangents, UV0, UV1)
        [Test]
        public void Fillet_ZeroAwayFromJoints() => OnEveryTree("ZeroAwayFromJoints");

        // a child keeps at most ShrubJoint.SkirtRings rings wholly inside its parent (the skirt's), a sunk ring never pokes
        // out (LOD0 and LOD1), and its first ring never stands out of the parent with the skirts on (no open end)
        [Test]
        public void Fillet_NoBuriedChildRings() => OnEveryTree("NoBuriedChildRings");

        // LOD1's fillet vertices (outside the other tube) lie on LOD0 as closely as the fillet-off build's LOD1 does in the
        // same zones (+ LodAgreeTol radii of the surface landed on)
        [Test]
        public void Fillet_LodsAgree() => OnEveryTree("LodsAgree");

        // the extra rings cost at most +25 % LOD0 / LOD1 triangles (brief estimate +10..20 %)
        [Test]
        public void Fillet_CostBounded() => OnEveryTree("CostBounded");

        // off (jointFillet false: the shrubs): no fillet streams on any LOD
        [Test]
        public void Fillet_OffLeavesNoStreams()
        {
            foreach (string path in new[] { "Assets/TerrainGen/Config/Shrub/HazelShrub.asset", "Assets/TerrainGen/Config/Shrub/BrambleShrub.asset" })
            {
                var sp = AssetDatabase.LoadAssetAtPath<ShrubSpecies>(path);
                Assert.That(sp, Is.Not.Null, path);
                Assert.That(sp.build.jointFillet, Is.False, path);
                ShrubData d = ShrubBuild.Build(sp, sp.variantSeeds[0]);
                try
                {
                    Assert.That(d.BarkGeometry.Uv2 == null && d.BarkGeometry.Uv3 == null, Is.True, path + " LOD0");
                    foreach (ShrubBarkGeometry g in d.BarkLodGeometry) Assert.That(g.Uv2 == null && g.Uv3 == null, Is.True, path + " LODs");
                }
                finally { ReleaseMeshes(d); }
            }
        }

        // ---- Task 10: tree-scale system settings + ShrubRenderer.ApplySettings ----
        // each species has its own system, so one leaf list must hold every leaf of that species' grove trees (first seed's
        // leaf count x its TreeCounts entry, the worst species)
        [Test]
        public void TreeScale_ListsHoldTheGrove()
        {
            ShrubSystemSettings s = ShrubSystemSettings.TreeScale();
            int worst = 0, worstCards = 0; string at = "", atCards = "";
            for (int i = 0; i < GpuFloraLayout.TreeSpeciesCount; i++)
            {
                ShrubSpecies sp = Species(i);
                ShrubData d = ShrubBuild.Build(sp, sp.variantSeeds[0]);
                try
                {
                    int need = d.Leaves.Length * GpuFloraLayout.TreeCounts[i];
                    if (need > worst) { worst = need; at = $"{GpuFloraLayout.TreeNames[i]}: {d.Leaves.Length} x {GpuFloraLayout.TreeCounts[i]}"; }
                    // clump cards (Task 7b): their own lists, sized from the BUDGET (every tree of the species at
                    // maxClumpCards x the build's overshoot), not from one seed's count; a seed's count must stay inside it
                    if (sp.build.clumpCards)
                    {
                        // Task 7c: frond cards (pines) have their own budget, maxFrondCards
                        int budget = sp.build.frondCards ? sp.build.maxFrondCards : sp.build.maxClumpCards;
                        Assert.That(budget, Is.GreaterThan(0), GrovePaths[i] + (sp.build.frondCards ? " maxFrondCards" : " maxClumpCards") + " (a card budget)");
                        Assert.That(d.Cards.Length, Is.LessThanOrEqualTo(Mathf.CeilToInt(budget * ShrubTreeScale.CardBudgetOvershoot)), GrovePaths[i] + " cards within the budget");
                        int needCards = Mathf.CeilToInt(budget * ShrubTreeScale.CardBudgetOvershoot) * GpuFloraLayout.TreeCounts[i];
                        if (needCards > worstCards) { worstCards = needCards; atCards = $"{GpuFloraLayout.TreeNames[i]}: budget {budget} x {ShrubTreeScale.CardBudgetOvershoot} x {GpuFloraLayout.TreeCounts[i]} trees"; }
                    }
                }
                finally { ReleaseMeshes(d); }
            }
            Assert.That(s.leafListCapacity, Is.GreaterThanOrEqualTo(worst), at);
            Assert.That(s.cardListCapacity, Is.GreaterThanOrEqualTo(worstCards), atCards);
            int maxTrees = 0;
            foreach (int n in GpuFloraLayout.TreeCounts) maxTrees = Mathf.Max(maxTrees, n);
            Assert.That(s.barkListCapacity, Is.GreaterThanOrEqualTo(maxTrees), "bark list holds a species' grove trees");
        }

        // kept leaves grow by min(rsqrt(keep), GrowCap) (CSLeafCull), so the far crown's cover keep x grow^2 stays whole
        // only while keepFar >= 1 / GrowCap^2 (~0.346). With clump cards (Task 7b) the far cover is the CARDS': the loose
        // leaves thin to nothing (looseLeafThin.z 0), so the rule moves to the card list's cardThin.z.
        [Test]
        public void TreeScale_KeepFarHoldsCover()
        {
            ShrubSystemSettings s = ShrubSystemSettings.TreeScale();
            float keep = s.cardThin.z;
            float grow = Mathf.Min(1f / Mathf.Sqrt(Mathf.Max(keep, 0.05f)), ShrubTreeScale.GrowCap);
            Assert.That(keep, Is.GreaterThanOrEqualTo(ShrubTreeScale.MinCoverKeep - 1e-4f), $"card cover {keep * grow * grow:F3}");
            Assert.That(s.cardThin.x, Is.LessThan(s.cardThin.y), "card thinning ordered");
            Assert.That(s.looseLeafThin.x, Is.LessThan(s.looseLeafThin.y), "loose-leaf thinning ordered");
            Assert.That(s.looseLeafThin.y, Is.LessThanOrEqualTo(s.cardThin.x), "loose leaves gone before the cards thin");
        }

        [Test]
        public void TreeScale_DistancesOrdered()
        {
            ShrubSystemSettings s = ShrubSystemSettings.TreeScale();
            Assert.That(s.thinStart, Is.LessThan(s.thinEnd), "thinStart < thinEnd");
            Assert.That(s.barkLodDistances.x, Is.LessThan(s.barkLodDistances.y), "bark LOD distances ordered");
            Assert.That(s.lodDistance, Is.LessThanOrEqualTo(s.thinEnd), "leaf LOD inside the thinning range");
            Assert.That(s.windDistance, Is.GreaterThanOrEqualTo(s.barkLodDistances.y), "wind reaches past bark LOD 2");
        }

        [Test]
        public void ApplySettings_CopiesDistances()
        {
            var go = new GameObject("ApplySettings test");
            go.SetActive(false);   // no OnEnable: nothing is built
            try
            {
                ShrubRenderer r = go.AddComponent<ShrubRenderer>();
                ShrubSystemSettings s = ShrubSystemSettings.TreeScale();
                s.windScale = 1.7f; s.trampleScale = 0.4f; s.trampleHeight = 3.2f;   // off the renderer's defaults
                r.ApplySettings(s);
                Assert.That(r.windScale, Is.EqualTo(s.windScale), "windScale");
                Assert.That(r.trampleScale, Is.EqualTo(s.trampleScale), "trampleScale");
                Assert.That(r.trampleHeight, Is.EqualTo(s.trampleHeight), "trampleHeight");
                Assert.That(r.thinStart, Is.EqualTo(s.thinStart), "thinStart");
                Assert.That(r.thinEnd, Is.EqualTo(s.thinEnd), "thinEnd");
                Assert.That(r.keepFar, Is.EqualTo(s.keepFar), "keepFar");
                Assert.That(r.lodDistance, Is.EqualTo(s.lodDistance), "lodDistance");
                Assert.That(r.farShading, Is.EqualTo(s.farShading), "farShading");
                Assert.That(r.billboard, Is.EqualTo(s.billboard), "billboard");
                Assert.That(r.barkLodDistances, Is.EqualTo(s.barkLodDistances), "barkLodDistances");
                Assert.That(r.barkLodFade, Is.EqualTo(s.barkLodFade), "barkLodFade");
                Assert.That(r.occlusionDepthMargin, Is.EqualTo(s.occlusionDepthMargin), "occlusionDepthMargin");
                Assert.That(r.cardThin, Is.EqualTo(s.cardThin), "cardThin");
                Assert.That(r.looseLeafThin, Is.EqualTo(s.looseLeafThin), "looseLeafThin");
                Assert.That(r.looseLeafShadowDistance, Is.EqualTo(s.looseLeafShadowDistance), "looseLeafShadowDistance");
            }
            finally { Object.DestroyImmediate(go); }
        }

        // ---- Task 7b: clump cards (research 2026-12-23-foliage-clumps §4). One seed each (the species' first variant
        // seed). Bodies in ShrubClumps.Check (plain C#, run offline by the PlantGates harness's CLUMPS row): every pad's
        // opaque card + leaf area >= 1.5 x its card shell, every card inside its cull sphere at rest and in a 30 m/s gust
        // (near and far grow), every card on its own volume's twigs (it rides the pad in wind), far cover kept.
        static string OnClumps(int i, out ShrubClumps.Stats st)
        {
            ShrubSpecies sp = Species(i);
            Assert.That(sp.build.clumpCards, Is.True, GrovePaths[i] + " clumpCards");
            Assert.That(sp.clusterCard, Is.Not.Null, GrovePaths[i] + " clusterCard");
            ShrubData d = ShrubBuild.Build(sp, sp.variantSeeds[0]);
            try
            {
                Assert.That(d.Cards.Length, Is.GreaterThan(0), "cards built");
                Assert.That(d.Leaves.Length, Is.LessThanOrEqualTo(sp.build.leavesOverClumps), "loose leaves capped by leavesOverClumps");
                return ShrubClumps.Check(d, sp.build, out st);
            }
            finally { ReleaseMeshes(d); }
        }

        [Test]
        public void Clump_OakPadsCovered() => Assert.That(OnClumps(0, out var st), Is.Null, st.ToString());

        // Task 7c: the pines' cards are branch fronds (tall, along the twigs) up to maxFrondCards (+ rounding)
        [Test]
        public void Clump_PineCards()
        {
            Assert.That(OnClumps(Formal, out var st), Is.Null, st.ToString());
            Assert.That(st.kind, Is.EqualTo(ShrubCardKind.Frond), "pine cards are fronds (Task 7c)");
            Assert.That(st.cards, Is.InRange(800, Species(Formal).build.maxFrondCards + 50), "a pine's frond cards");
        }

        // off (the A/B switch) = no cards, the full loose-leaf budget, the same pads (the twigs differ: clump pads push
        // theirs out to the card shell)
        [Test]
        public void Clump_OffBuildsNoCards()
        {
            ShrubSpecies sp = Species(0);
            bool was = ShrubBuild.ClumpCardsEnabled;
            ShrubData on = null, off = null;
            try
            {
                on = ShrubBuild.Build(sp, sp.variantSeeds[0]);
                ShrubBuild.ClumpCardsEnabled = false;
                off = ShrubBuild.Build(sp, sp.variantSeeds[0]);
                Assert.That(off.Cards.Length, Is.EqualTo(0), "no cards when off");
                Assert.That(off.CardKind, Is.EqualTo(ShrubCardKind.None), "no card kind when off");
                Assert.That(off.LeafOffsets, Is.False, "plain leaves on their twigs when off (Task 7c: the merged crown needs cards)");
                Assert.That(off.Leaves.Length, Is.GreaterThan(0), "the loose-leaf budget when off");
                Assert.That(off.Volumes.Length, Is.EqualTo(on.Volumes.Length), "same pads");
            }
            finally { ShrubBuild.ClumpCardsEnabled = was; ReleaseMeshes(on); ReleaseMeshes(off); }
        }

        // ---- Task 7c: foliage redo + ancient trunk (design docs/research/2026-12-23-foliage-redo-design.md). One seed each.

        // "not point upwards except if its very young": every grown formal pine's fronds level or drooping (droop >= 0),
        // their spines near the pad plane (the 90th percentile no steeper than 20 deg up); the youngest trees turn up.
        [Test]
        public void Frond_PineLevelNotUp()
        {
            ShrubSpecies sp = Species(Formal);
            Assert.That(ShrubBuild.FrondTreeDroop(sp.build, sp.build.heightRange.x), Is.LessThan(0f), "the youngest trees' fronds turn up");
            Assert.That(ShrubBuild.FrondTreeDroop(sp.build, sp.build.heightRange.y), Is.GreaterThanOrEqualTo(0f), "grown trees' fronds level or drooping");
            ShrubData d = ShrubBuild.Build(sp, sp.variantSeeds[0]);
            try
            {
                Assert.That(d.CardKind, Is.EqualTo(ShrubCardKind.Frond));
                Assert.That(d.FrondGrown, Is.EqualTo(1f).Within(1e-4f), "the shipped seed is a grown tree");
                // fix round 1: the TIP, not only the spine: rest tip - base = L (A - droop up) (ShrubFrondVertex at y 1)
                int up = 0; var deg = new List<float>();
                foreach (ShrubLeaf c in d.Cards)
                {
                    Vector3 A = c.Tip;
                    float rise = A.y - ShrubLeafShapes.FrondDroop(c.Hash16), run = new Vector2(A.x, A.z).magnitude;
                    float a = Mathf.Atan2(rise, run) * Mathf.Rad2Deg;
                    deg.Add(a);
                    if (a > 0.5f) up++;
                }
                deg.Sort();
                Assert.That(up, Is.LessThanOrEqualTo(0.05f * d.Cards.Length), $"a grown tree's frond tips point up ({up} of {d.Cards.Length})");
                Assert.That(deg[deg.Count / 2], Is.InRange(-15f, 0f), "level tiers with a gentle droop (median tip angle)");
            }
            finally { ReleaseMeshes(d); }
        }

        // option B: the oak's cards and its many loose leaves sit on one merged crown (cover over the crown's area, no
        // floaters: ShrubClumps.Check's Crown branch); the hybrid's near leaves ride offsets within their petiole slots
        [Test]
        public void Crown_OakMergedNoFloaters()
        {
            Assert.That(OnClumps(0, out var st), Is.Null, st.ToString());
            Assert.That(st.kind, Is.EqualTo(ShrubCardKind.Twig), "the oak's cards are leafy twigs (Task 7h; were the crown's round cards)");
            ShrubSpecies sp = Species(0);
            ShrubData d = ShrubBuild.Build(sp, sp.variantSeeds[0]);
            try
            {
                Assert.That(d.LeafOffsets, Is.True);
                Assert.That(d.Leaves.Length, Is.InRange(20000, sp.build.maxLeaves), "many real leaves near (the hybrid)");
                foreach (ShrubLeaf l in d.Leaves)
                {
                    float off = (d.Volumes[l.Volume].AttachPoint + l.localPos - d.Segments[l.Segment].PointAt(l.T)).magnitude;
                    Assert.That(off, Is.LessThanOrEqualTo(l.PetioleLength + 1e-3f), "a crown leaf's offset inside its petiole slot (the cull sphere)");
                }
            }
            finally { ReleaseMeshes(d); }
        }

        // fix round 1: the oak's volume twigs lose their bark only while the sprays that carry them are drawn (the clump
        // A/B off brings the twigs back, so the leaves never float); with the sprays on, the bark shrinks
        [Test]
        public void Twig_BarkHiddenOnlyWithSprays()
        {
            ShrubSpecies sp = Species(0);
            Assert.That(sp.build.twigHideBark, Is.True);
            bool was = ShrubBuild.ClumpCardsEnabled, hide = sp.build.twigHideBark;
            ShrubData a = null, b = null, c = null, e = null;
            try
            {
                a = ShrubBuild.Build(sp, sp.variantSeeds[0]);
                sp.build.twigHideBark = false;
                b = ShrubBuild.Build(sp, sp.variantSeeds[0]);
                Assert.That(a.BarkGeometry.Positions.Length, Is.LessThan(b.BarkGeometry.Positions.Length), "sprays on: the volume twigs' bark is gone");
                ShrubBuild.ClumpCardsEnabled = false;
                Assert.That(ShrubLook.UsesTwigs(sp), Is.False);
                c = ShrubBuild.Build(sp, sp.variantSeeds[0]);
                sp.build.twigHideBark = true;
                e = ShrubBuild.Build(sp, sp.variantSeeds[0]);
                Assert.That(e.Cards.Length, Is.EqualTo(0), "no sprays with the A/B off");
                Assert.That(e.BarkGeometry.Positions.Length, Is.EqualTo(c.BarkGeometry.Positions.Length), "no sprays: the twigs keep their bark");
            }
            finally { ShrubBuild.ClumpCardsEnabled = was; sp.build.twigHideBark = hide; ReleaseMeshes(a); ReleaseMeshes(b); ReleaseMeshes(c); ReleaseMeshes(e); }
        }

        // ---- Task 7h: SpeedTree's methods (leafy-twig cards, crown normals), the high-crown pine, calmer pine foliage. One seed each.

        const string HighCrownPath = "Assets/TerrainGen/Config/Shrub/PineHighCrown.asset";

        // leafy-twig cards: the oak's cards are twig sprays along its real pad twigs (ShrubClumps.Check's frond branch:
        // on their twigs, inside the cull, pad cover), the shader cuts them to the spray outline, the crown's loose leaves stay
        [Test]
        public void Twig_OakSpraysAlongTwigs()
        {
            ShrubSpecies sp = Species(0);
            Assert.That(ShrubLook.UsesTwigs(sp), Is.True, "the oak draws twig cards");
            Vector4 cr = ShrubLook.CrownVector(sp, true);
            Assert.That(cr.w, Is.EqualTo(1f), "_ShrubCrown.w = the twig outline");
            Assert.That(cr.y, Is.EqualTo(0f), "not the crown's round cards");
            Assert.That(OnClumps(0, out var st), Is.Null, st.ToString());
            Assert.That(ShrubCardKinds.FrondLike(st.kind), Is.True, "twig cards take the frond checks");
            Assert.That(st.cards, Is.InRange(1000, sp.build.maxFrondCards + 50), "the oak's twig cards");
            ShrubData d = ShrubBuild.Build(sp, sp.variantSeeds[0]);
            try
            {
                Assert.That(d.Leaves.Length, Is.GreaterThan(20000), "the near leaves stay over the sprays");
                int down = 0;
                foreach (ShrubLeaf c in d.Cards)
                {
                    Vector3 o = ShrubClumps.RestCentre(d, c), out0 = o - d.Volumes[c.Volume].Centre;
                    if (Vector3.Dot(c.Tip, out0) < 0f) down++;
                }
                // Task 7j: with cloud clumps the sprays fill the merged crown's volume (tied to the nearest twig of any pad,
                // facing out of the crown, not out of their own pad): the cover / floater checks above hold them instead
                if (!d.CloudClumps)
                    Assert.That(down, Is.LessThan(0.25f * d.Cards.Length), $"sprays grow out of their pad, not into it ({down} of {d.Cards.Length})");
                else
                {
                    // the oak's cloud sprays face out of their crown lobe, and their baked AO spans dark insides to a lit skin
                    float outward = CloudFacingOut(d);
                    Assert.That(outward, Is.GreaterThanOrEqualTo(0.65f), $"cloud sprays face out of their lobe ({outward:P0})");
                    int dark = 0, lit = 0;
                    foreach (ShrubLeaf c in d.Cards)
                    {
                        float ao = ShrubLeafShapes.CloudAo(c.Hash16);
                        Assert.That(ao, Is.InRange(0.05f, 1f), "a baked AO in range (never black)");
                        if (ao < 0.5f) dark++;
                        if (ao > 0.85f) lit++;
                    }
                    Assert.That(dark, Is.GreaterThan(d.Cards.Length / 20), $"dark insides ({dark} of {d.Cards.Length})");
                    Assert.That(lit, Is.GreaterThan(d.Cards.Length / 25), $"a lit skin ({lit} of {d.Cards.Length})");
                }
            }
            finally { ReleaseMeshes(d); }
        }

        // crown normals are shading only: a centre per volume when on, none when off, and every position identical
        [Test]
        public void CrownNormal_ShadingOnly()
        {
            ShrubSpecies sp = Species(0);
            Vector4 cn = ShrubLook.CrownNormalVector(sp);
            Assert.That(cn.x, Is.EqualTo(sp.build.crownNormalBlend));
            Assert.That(cn.y, Is.EqualTo(sp.build.crownPuffiness));
            Assert.That(cn.x, Is.InRange(0.3f, 1f), "the oak blends toward its crown lobes");
            float blend = sp.build.crownNormalBlend, puff = sp.build.crownPuffiness;
            ShrubData on = null, off = null;
            try
            {
                on = ShrubBuild.Build(sp, sp.variantSeeds[0]);
                sp.build.crownNormalBlend = 0f; sp.build.crownPuffiness = 0f;
                off = ShrubBuild.Build(sp, sp.variantSeeds[0]);
                Assert.That(on.VolumeLobes, Is.Not.Null, "lobe centres built");
                Assert.That(on.VolumeLobes.Length, Is.EqualTo(on.Volumes.Length), "one centre per volume");
                Bounds b = new Bounds(on.Volumes[0].Centre, Vector3.zero);
                foreach (var v in on.Volumes) b.Encapsulate(v.Centre);
                b.Expand(2f * sp.build.crownLobeRadius + 1f);
                foreach (Vector4 q in on.VolumeLobes) { Assert.That(q.w, Is.EqualTo(1f), "valid"); Assert.That(b.Contains(q), Is.True, "a lobe centre in the crown"); }
                Assert.That(off.VolumeLobes, Is.Null, "no centres when off");
                Assert.That(off.Leaves.Length, Is.EqualTo(on.Leaves.Length));
                Assert.That(off.Cards.Length, Is.EqualTo(on.Cards.Length));
                for (int i = 0; i < on.Leaves.Length; i++) Assert.That(off.Leaves[i].localPos, Is.EqualTo(on.Leaves[i].localPos), "leaf " + i + " moved");
                for (int i = 0; i < on.Cards.Length; i++) Assert.That(off.Cards[i].localPos, Is.EqualTo(on.Cards[i].localPos), "card " + i + " moved");
                Assert.That(off.Segments.Length, Is.EqualTo(on.Segments.Length), "same wood");
            }
            finally { sp.build.crownNormalBlend = blend; sp.build.crownPuffiness = puff; ReleaseMeshes(on); ReleaseMeshes(off); }
        }

        // the user: "i liked the sway in the pines, it is the foliage that moved a bit too much": the pines' foliage calm
        // (30-40 %) rides _ShrubCrownNormal.w only; the bark / tube wind response is the same with it on or off
        [Test]
        public void FoliageCalm_PineBarkWindUnchanged()
        {
            ShrubSpecies sp = Species(Formal);
            Assert.That(sp.build.foliageWindCalm, Is.InRange(0.3f, 0.4f), "the pines' foliage calms 30-40 %");
            Assert.That(ShrubLook.CrownNormalVector(sp).w, Is.EqualTo(sp.build.foliageWindCalm));
            Assert.That(Species(0).build.foliageWindCalm, Is.EqualTo(0f), "the oaks keep their foliage wind");
            float calm = sp.build.foliageWindCalm;
            ShrubData on = null, off = null;
            try
            {
                ShrubWindResponse.From(sp.build).Uniforms(out Vector4 b1, out Vector4 h1, out Vector4 t1, out Vector4 r1);
                on = ShrubBuild.Build(sp, sp.variantSeeds[0]);
                sp.build.foliageWindCalm = 0f;
                ShrubWindResponse.From(sp.build).Uniforms(out Vector4 b0, out Vector4 h0, out Vector4 t0, out Vector4 r0);
                off = ShrubBuild.Build(sp, sp.variantSeeds[0]);
                // the bark / wind sim inputs: the same uniforms, the same segments (the wind frames) and bark mesh
                Assert.That(b1, Is.EqualTo(b0)); Assert.That(h1, Is.EqualTo(h0)); Assert.That(t1, Is.EqualTo(t0)); Assert.That(r1, Is.EqualTo(r0));
                CollectionAssert.AreEqual(off.Segments, on.Segments, "the wind segments");
                CollectionAssert.AreEqual(off.BarkGeometry.Positions, on.BarkGeometry.Positions, "the bark mesh");
                CollectionAssert.AreEqual(off.Leaves, on.Leaves, "the leaves (calm is a draw-time knob)");
                Assert.That(ShrubLook.CrownNormalVector(sp).w, Is.EqualTo(0f), "off reaches the shader as 0");
            }
            finally { sp.build.foliageWindCalm = calm; ReleaseMeshes(on); ReleaseMeshes(off); }
            // the leaf paths read it (the tree-leaf vertex and the prep), the bark paths never: ID-FXC holds the bark
            // variants identical; here the source of the two consumers
            string shader = System.IO.File.ReadAllText("Assets/TerrainGen/Shaders/Shrub.shader");
            string prep = System.IO.File.ReadAllText("Assets/TerrainGen/Shaders/Compute/ShrubSystem.compute");
            StringAssert.Contains("amp *= 1.0 - _ShrubCrownNormal.w", shader, "the leaf flutter calms");
            StringAssert.Contains("1.0 - _ShrubCrownNormal.w)", shader, "the leaf frame follows its twig less");
            StringAssert.Contains("amp *= 1.0 - _ShrubCrownNormal.w", prep, "the prep's leaf flutter calms");
        }

        // the high-crown pine (the user's Scots pine reference): a sturdy clean bole, the crown mass in the upper half, every
        // frond level or drooping (a mature tree's), crown normals per clump
        [Test]
        public void HighCrown_BareBoleLevelFronds()
        {
            var sp = AssetDatabase.LoadAssetAtPath<ShrubSpecies>(HighCrownPath);
            Assert.That(sp, Is.Not.Null, HighCrownPath);
            Assert.That(sp.grammar != null && sp.grammar.IsValid, Is.True, "grammar parses");
            Assert.That(ShrubBuild.FrondTreeDroop(sp.build, sp.build.heightRange.x), Is.GreaterThanOrEqualTo(0f), "even the smallest one's fronds level or drooping");
            ShrubData d = ShrubBuild.Build(sp, sp.variantSeeds[0]);
            try
            {
                Assert.That(d.CardKind, Is.EqualTo(ShrubCardKind.Frond));
                float h = 0f, lowest = float.MaxValue, w = 0f;
                foreach (var g in d.Segments) h = Mathf.Max(h, Mathf.Max(g.PointAt(0f).y, g.PointAt(1f).y));
                int up = 0; var ys = new List<float>();
                foreach (ShrubLeaf c in d.Cards)
                {
                    Vector3 o = ShrubClumps.RestCentre(d, c);
                    lowest = Mathf.Min(lowest, o.y); w = Mathf.Max(w, new Vector2(o.x, o.z).magnitude); ys.Add(o.y);
                    Vector3 A = c.Tip;
                    if (Mathf.Atan2(A.y - ShrubLeafShapes.FrondDroop(c.Hash16), new Vector2(A.x, A.z).magnitude) * Mathf.Rad2Deg > 0.5f) up++;
                }
                ys.Sort();
                // Task 7m: the traced photo's crown starts at 0.37 H (its lowest shelves hang below the crown base; offline,
                // seed 7: lowest frond 0.37 H, crown 0.63 H) - was >= 0.48 and 0.38-0.55 (the 7h reading of the reference)
                Assert.That(lowest / h, Is.GreaterThanOrEqualTo(0.33f), $"a clean bole, over a third of the height (lowest frond {lowest:F1} m of {h:F1} m)");
                Assert.That((h - lowest) / h, Is.InRange(0.45f, 0.68f), "the crown about half to two thirds of the height");
                float r0 = d.Segments[0].axisRadius0.w;
                Assert.That(h / r0, Is.InRange(38f, 60f), "a sturdy bole: base radius ~ H/50 (the user's reference)");
                Assert.That(d.VolumeLobes, Is.Not.Null, "per-clump crown-normal centres");
                Assert.That(w, Is.GreaterThan(0.25f * h), "a large crown");
                // Task 7j: cloud-clump tufts rise out of the clump's skin on purpose (Cloud_HighCrownFillsClumps)
                if (!d.CloudClumps)
                    Assert.That(up, Is.LessThanOrEqualTo(0.05f * d.Cards.Length), $"fronds point up ({up} of {d.Cards.Length})");
            }
            finally { ReleaseMeshes(d); }
        }

        // Task 7j: the share of cloud tufts whose card face (rest normal) points away from their clump's centre (the
        // volume's crown-normal lobe) at the card's middle: skin tufts lie along the surface, facing out
        static float CloudFacingOut(ShrubData d)
        {
            Assert.That(d.VolumeLobes, Is.Not.Null, "clump centres (crown normals on)");
            int n = 0, outward = 0;
            foreach (ShrubLeaf c in d.Cards)
            {
                Vector3 mid = ShrubClumps.RestCentre(d, c) + c.Tip * (0.5f * ShrubClumps.FrondLength(d, c));
                Vector4 lobe = d.VolumeLobes[c.Volume];
                Vector3 r = mid - new Vector3(lobe.x, lobe.y, lobe.z);
                if (r.sqrMagnitude < 1e-6f) continue;
                n++;
                if (Vector3.Dot(c.Normal, r) > 0f) outward++;
            }
            return n > 0 ? (float)outward / n : 0f;
        }

        // Task 7j cloud clumps ("there is none of that cloudy texture"): PineHighCrown's fronds fill its clumps' volume -
        // the build says so, the clump checks pass over the clump surface (cover, cull sphere, on a twig of its own volume,
        // no floaters), the baked AO spans dark insides / undersides to a lit skin, and the A/B off builds the twig-lined
        // fronds with the shader's cloud vector 0 (the baked bits then unread). One seed.
        [Test]
        public void Cloud_HighCrownFillsClumps()
        {
            var sp = AssetDatabase.LoadAssetAtPath<ShrubSpecies>(HighCrownPath);
            Assert.That(sp, Is.Not.Null, HighCrownPath);
            Assert.That(sp.build.cloudClumps, Is.True, "PineHighCrown has cloud clumps on");
            bool was = ShrubBuild.CloudClumpsEnabled;
            ShrubData d = null, off = null;
            try
            {
                ShrubBuild.CloudClumpsEnabled = true;
                d = ShrubBuild.Build(sp, sp.variantSeeds[0]);
                Assert.That(d.CloudClumps, Is.True, "built as cloud clumps");
                Assert.That(d.CardKind, Is.EqualTo(ShrubCardKind.Frond));
                Assert.That(d.CrownArea, Is.GreaterThan(0f), "the clump field's surface area");
                string fail = ShrubClumps.Check(d, sp.build, out var st);
                Assert.That(fail, Is.Null, st.ToString());
                Assert.That(st.floaters, Is.EqualTo(0), "no tuft farther than MaxCrownOffset from its twig");
                int dark = 0, lit = 0;
                foreach (ShrubLeaf c in d.Cards)
                {
                    float ao = ShrubLeafShapes.CloudAo(c.Hash16);
                    if (ao < 0.4f) dark++;
                    if (ao > 0.85f) lit++;
                }
                Assert.That(dark, Is.GreaterThan(d.Cards.Length / 10), $"dark insides / undersides ({dark} of {d.Cards.Length})");
                Assert.That(lit, Is.GreaterThan(d.Cards.Length / 25), $"a lit skin on top ({lit} of {d.Cards.Length})");
                float outward = CloudFacingOut(d);
                // Task 7m: the layer gaps' flat undersides and the ragged rim sprays face away from the lobe centre less often
                // (offline, seed 7: 82 %; 94 % before); 0.85 still holds for a round cloud build
                float wantOut = sp.build.cloudLayerGap > 0f || sp.build.cloudRagged > 0f ? 0.75f : 0.85f;
                Assert.That(outward, Is.GreaterThanOrEqualTo(wantOut), $"tufts face out of their clump centre ({outward:P0})");
                Assert.That(ShrubLook.CloudVector(sp).x, Is.EqualTo(1f), "the shader reads the baked AO");
                ShrubBuild.CloudClumpsEnabled = false;
                off = ShrubBuild.Build(sp, sp.variantSeeds[0]);
                Assert.That(off.CloudClumps, Is.False, "A/B off: the fronds along the twigs");
                Assert.That(off.CardKind, Is.EqualTo(ShrubCardKind.Frond));
                Assert.That(ShrubLook.CloudVector(sp), Is.EqualTo(Vector4.zero), "A/B off: the shader's old AO");
            }
            finally
            {
                ShrubBuild.CloudClumpsEnabled = was;
                if (d != null) ReleaseMeshes(d);
                if (off != null) ReleaseMeshes(off);
            }
        }

        // "thinner towards the end, the branch part in 2 where the second part is just dead and broken": the trunk tapers
        // to <= 0.3 of its base, and a thick dead fork snag (a broken lateral >= 0.18 x the base radius, no leaves on it)
        [Test]
        public void Ancient_TaperAndDeadForkSnag()
        {
            ShrubSpecies sp = Species(Ancient);
            ShrubData d = ShrubBuild.Build(sp, sp.variantSeeds[0]);
            try
            {
                float r0 = d.Segments[0].axisRadius0.w, rTop = r0;
                for (int i = 0; i < d.Segments.Length; i++)
                    if (d.Segments[i].level == 0 && d.Segments[i].axisStart == d.Segments[0].axisStart) rTop = Mathf.Min(rTop, d.Segments[i].axisRadius0.w);
                Assert.That(rTop / r0, Is.LessThan(0.3f), "the trunk thins strongly toward its top");
                int snag = -1;
                foreach (int tip in d.BrokenTips)   // fix round 1: the thickest broken level-1 axis (the fork sits high now)
                {
                    float ra = d.Segments[d.Segments[tip].axisStart].axisRadius0.w;
                    if (d.Segments[tip].level == 1 && ra >= 0.12f * r0 && (snag < 0 || ra > d.Segments[d.Segments[snag].axisStart].axisRadius0.w)) snag = tip;
                }
                Assert.That(snag, Is.GreaterThanOrEqualTo(0), "a thick broken fork (the snag)");
                Assert.That(d.DeadStubs, Is.GreaterThanOrEqualTo(1), "the snag is dead wood");
                int axis = d.Segments[snag].axisStart;
                foreach (ShrubLeaf l in d.Leaves) Assert.That(d.Segments[l.Segment].axisStart, Is.Not.EqualTo(axis), "no foliage on the snag");
                foreach (ShrubLeafVolume v in d.Volumes) Assert.That(d.Segments[v.attachSegment].axisStart, Is.Not.EqualTo(axis), "no pad on the snag");
            }
            finally { ReleaseMeshes(d); }
        }

        // ---- Task 13: the olive deformers (ShrubOlive) and its age range. Each deformer on the thick split hazel trunk
        // (GnarlCheck.Split, seed 23): its knobs with the strength at 0 = today's mesh; on = a different mesh with no NaN,
        // inside the rest bounds' growth limit, the stem rings no wider than OliveCheck.MaxGrowth x today's. Bodies in OliveCheck.

        [Test] public void Olive_BossesOffIsTodayOnIsBounded() => OliveDeformer(s => { s.bossCount = new Vector2Int(5, 5); s.bossSize = new Vector2(0.45f, 0.9f); }, s => s.bossFlare = 0.8f, false);
        [Test] public void Olive_FlutesOffIsTodayOnIsBounded() => OliveDeformer(s => { s.fluteCount = new Vector2Int(6, 6); s.fluteMaxLevel = 1; }, s => s.fluteDepth = 0.3f, false);
        [Test] public void Olive_LumpsOffIsTodayOnIsBounded() => OliveDeformer(s => s.sectionLumpWavelength = 2f, s => s.sectionLumps = 0.2f, false);
        [Test] public void Olive_PruneBossesOffIsTodayOnIsBounded() => OliveDeformer(s => s.pruneMaxLevel = 1, s => s.pruneBossesPerMetre = 1f, true);
        [Test] public void Olive_CavitiesOffIsTodayOnIsBounded() => OliveDeformer(s => s.cavitiesPerTree = new Vector2Int(2, 2), s => s.cavityChance = 1f, true);
        [Test] public void Olive_SplitStaysOpenOffIsTodayOnIsBounded() => OliveDeformer(s => { }, s => { s.splitOpen = 0.8f; s.splitRejoin = false; }, false);

        static void OliveDeformer(System.Action<ShrubBuildSettings> knobs, System.Action<ShrubBuildSettings> on, bool dry)
        {
            ShrubBuildSettings today = GnarlCheck.Split(0f), off = GnarlCheck.Split(0f), with = GnarlCheck.Split(0f);
            knobs(off); knobs(with); on(with);
            ShrubData t = Build(today), o = Build(off), w = Build(with);
            try
            {
                Assert.That(SameBark(o, t), Is.True, "the knobs at strength 0 change the mesh");
                Assert.That(SameBark(w, t), Is.False, "on changes nothing (the test proves nothing)");
                ShrubSystemCpu.RestBounds(w, out Vector3 c, out Vector3 e);
                Assert.That(GnarlCheck.BoundsHold(w, c, e), Is.Null, "bounds");
                Assert.That(OliveCheck.Sane(w, t, dry), Is.Null);
            }
            finally { ReleaseMeshes(t); ReleaseMeshes(o); ReleaseMeshes(w); }
        }

        const string OlivePath = "Assets/TerrainGen/Config/Shrub/OliveTree.asset";

        // the variant seeds run young .. ancient (gen_tree_assets.py): the first is a slim young tree, the last a massive old one
        [Test]
        public void Olive_AgeRangeYoungSlimOldMassive()
        {
            var sp = AssetDatabase.LoadAssetAtPath<ShrubSpecies>(OlivePath);
            Assert.That(sp, Is.Not.Null, OlivePath);
            Assert.That(sp.variantSeeds != null && sp.variantSeeds.Length >= 2, Is.True, "variant seeds");
            ShrubData young = ShrubBuild.Build(sp, sp.variantSeeds[0]);
            ShrubData old = ShrubBuild.Build(sp, sp.variantSeeds[sp.variantSeeds.Length - 1]);
            try { Assert.That(OliveCheck.AgeRange(young, old), Is.Null); }
            finally { ReleaseMeshes(young); ReleaseMeshes(old); }
        }

        // the oldest variant: inside its instance bounds at rest and at 30 m/s (the deformers, crown and dead wood together)
        [Test]
        public void Olive_InstanceBoundsHoldWindPose()
        {
            var sp = AssetDatabase.LoadAssetAtPath<ShrubSpecies>(OlivePath);
            Assert.That(sp, Is.Not.Null, OlivePath);
            ShrubData d = ShrubBuild.Build(sp, sp.variantSeeds[sp.variantSeeds.Length - 1]);
            try { Assert.That(OakCheck.InstanceBoundsHoldWindPose(d), Is.Null); }
            finally { ReleaseMeshes(d); }
        }

        // ---- olive look round 4 (2026-12-24): knot holes, braid bundles (2-3 scaffolds), the stool. One seed: the ancient.

        [Test]
        public void Olive4_KnobsOffByDefault()
        {
            var s = new ShrubBuildSettings();
            Assert.That(s.knotHoleDepth, Is.EqualTo(0f), "knotHoleDepth");
            Assert.That(s.braidPart, Is.EqualTo(0f), "braidPart");
            Assert.That(s.braidBundle, Is.EqualTo(0f), "braidBundle");
        }

        // the dark eyes (015001) and the dark cavity floors: the ancient olive marks some bark with the dark crease band
        // (ShrubOlive.DarkMark: 0.36 <= UV1.w < 0.5), and still has bare dry wood (>= 0.5) and no NaN in any LOD
        [Test]
        public void Olive4_AncientHasDarkKnotHoles()
        {
            var sp = AssetDatabase.LoadAssetAtPath<ShrubSpecies>(OlivePath);
            Assert.That(sp, Is.Not.Null, OlivePath);
            Assert.That(sp.build.knotHoleDepth, Is.GreaterThan(0f), "the olive turns knot holes on");
            ShrubData d = ShrubBuild.Build(sp, sp.variantSeeds[sp.variantSeeds.Length - 1]);
            try
            {
                int dark = 0, dry = 0;
                foreach (Vector4 u in d.BarkGeometry.Uv1) { if (u.w >= 0.36f && u.w < 0.5f) dark++; else if (u.w >= 0.5f) dry++; }
                Assert.That(dark, Is.GreaterThan(0), "dark knot-hole / cavity-floor marks");
                Assert.That(dry, Is.GreaterThan(0), "dry wood marks");
                Assert.That(OliveCheck.Sane(d, d, true), Is.Null);
                // the shaded result (ShrubLook.BarkMarkAlbedoScale mirrors the bark shader): a dark mark is at least 50 %
                // darker than the plain bark at every bark height, and the dark-hole term is off on the oak
                for (float b = 0f; b <= 1.001f; b += 0.1f)
                    Assert.That(ShrubLook.BarkMarkAlbedoScale(sp, ShrubOlive.DarkMark, b), Is.LessThanOrEqualTo(0.5f), $"dark mark at bark height {b:F1}");
                var oak = AssetDatabase.LoadAssetAtPath<ShrubSpecies>(OakPath);
                Assert.That(ShrubLook.DryWoodVector(oak).w, Is.EqualTo(0f), "the oak has no dark-hole term");
            }
            finally { ReleaseMeshes(d); }
        }

        // "2-3 main scaffold limbs leaving the braided trunk": of the ancient's root axes (the strands and the stool), 2-3
        // are long (a bundle's lead, which peels into a scaffold: >= 0.6 x the longest), the rest end in the braid
        [Test]
        public void Olive4_AncientHasTwoOrThreeScaffolds()
        {
            var sp = AssetDatabase.LoadAssetAtPath<ShrubSpecies>(OlivePath);
            Assert.That(sp, Is.Not.Null, OlivePath);
            ShrubData d = ShrubBuild.Build(sp, sp.variantSeeds[sp.variantSeeds.Length - 1]);
            try
            {
                var len = new Dictionary<int, float>();
                ShrubSegment[] g = d.Segments;
                for (int i = 0; i < g.Length; i++)
                {
                    int a = g[i].axisStart;
                    if (a < 0 || a >= g.Length || g[a].parent >= 0) continue;   // root axes only
                    len[a] = (len.TryGetValue(a, out float l) ? l : 0f) + g[i].pivotLength.w;
                }
                float mx = 0f; foreach (float l in len.Values) mx = Mathf.Max(mx, l);
                int leads = 0; foreach (float l in len.Values) if (l >= 0.6f * mx) leads++;
                Assert.That(len.Count, Is.GreaterThanOrEqualTo(4), "a braid of strands");
                Assert.That(leads, Is.InRange(2, 3), $"long root axes (scaffold leads) of {len.Count}");
            }
            finally { ReleaseMeshes(d); }
        }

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
                if (!ShrubBarkGeometry.IsRingVertex(g.Uv0[i])) { i++; continue; }
                int j = i + 1;
                while (j < n && ShrubBarkGeometry.IsRingVertex(g.Uv0[j]) && g.Uv0[j].y == g.Uv0[i].y && g.Uv1[j].x == g.Uv1[i].x && g.Uv1[j].y == g.Uv1[i].y) j++;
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
                if (!ShrubBarkGeometry.IsRingVertex(g.Uv0[i])) { i++; continue; }
                int j = i + 1;
                while (j < n && !IsSeam(g, i, j - 1) && ShrubBarkGeometry.IsRingVertex(g.Uv0[j]) && g.Uv0[j].y == g.Uv0[i].y && SameRing(g.Uv1[j], g.Uv1[i])) j++;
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
                    if (sg.level == 0 && ShrubBarkGeometry.IsRingVertex(a.Uv0[i]))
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
        // the seam vertex is slot 0 + girth (to float rounding), UV0.w = slot 0's shift, UV0.y / .z are the rest build's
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
                    // the build stores (float)(slot 0 + girth); Mono may evaluate x0 + z wider than float, so an exact != fails
                    // on ~90 % of the rings in the Editor by one ulp. The tolerance is RingRuns' IsSeam one.
                    if (Mathf.Abs(g.Uv0[i + sides].x - (x0 + z)) > 1e-5f * (z + Mathf.Abs(x0))) return $"LOD{l} ring at vertex {i}: seam U {g.Uv0[i + sides].x:R} != slot 0 + girth {x0 + z:R}";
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
        public static string RingTurnBelowCap(ShrubData d, ShrubBuildSettings s, uint seed, out float worst, int capOverride = 0, float bound = 0.9f)
        {
            worst = 0f;
            ShrubGnarl.Field f = ShrubGnarl.Prepare(d.Segments, Continuations(d), s, seed);
            ShrubBarkGeometry g = d.BarkGeometry;
            List<(int i, int sides)> runs = RingRuns(g);
            var ringsOf = new Dictionary<int, int>();
            foreach (var (i, _) in runs) { int si = Seg(g.Uv1[i]); if (g.Uv1[i].y > 0f) ringsOf[si] = (ringsOf.TryGetValue(si, out int c) ? c : 0) + 1; }
            int cap = capOverride > 0 ? capOverride : 2 * Mathf.Max(1, s.maxRingsPerSegment), tested = 0;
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
                if (ratio > bound + 1e-3f) return $"rings at vertices {i0} / {i1} (segments {s0} / {s1}) turn {ratio:F3} x half a lobe period (bound {bound})";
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
        // one ring: segment, t, level (UV1.w is the bark damage, Task 4: it varies round a ring)
        static bool SameRing(Vector4 a, Vector4 b) => a.x == b.x && a.y == b.y && a.z == b.z;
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
                    if (!ShrubBarkGeometry.IsRingVertex(h1.Uv0[i])) continue;
                    int si = Seg(h1.Uv1[i]);
                    float o = DistanceToSegment(rest.BarkGeometry, restBySeg, si, h1.Positions[i]);
                    restWorst[si] = restWorst.TryGetValue(si, out float w0) ? Mathf.Max(w0, o) : o;
                }
            for (int i = 0; i < g1.Positions.Length; i++)
            {
                if (!ShrubBarkGeometry.IsRingVertex(g1.Uv0[i])) continue;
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
        // one ring: segment, t, level (UV1.w is the bark damage, Task 4: it varies round a ring)
        static bool SameRing(Vector4 a, Vector4 b) => a.x == b.x && a.y == b.y && a.z == b.z;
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
                if (ShrubBarkGeometry.IsRingVertex(g.Uv0[i]) && (int)(g.Uv1[i].x + 0.5f) == root) lo = Mathf.Min(lo, g.Uv0[i].y);
            if (lo == float.MaxValue) return "no ring on the root segment";
            int n = 0;
            for (int i = 0; i < g.Positions.Length; i++)
                if (ShrubBarkGeometry.IsRingVertex(g.Uv0[i]) && (int)(g.Uv1[i].x + 0.5f) == root && g.Uv0[i].y <= lo + 1e-5f) { top = Mathf.Max(top, g.Positions[i].y); n++; }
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
            // the seam lift fades to 0 at each deformed run's end (where the untouched bark carries on): no texture slide there
            float liftMax = 0f, liftEnd = 0f;
            var runEnd = new Dictionary<int, int>();
            for (int si = 0; si < d1.Segments.Length; si++)
            {
                if (!f1.on[si] || f1.lift == null) continue;
                for (int q = 0; q <= 16; q++) liftMax = Mathf.Max(liftMax, ShrubGnarl.LiftAt(in f1, si, q / 16f));
                int ax = d1.Segments[si].axisStart;
                if (!runEnd.TryGetValue(ax, out int cur) || d1.Segments[si].chainDepth > d1.Segments[cur].chainDepth) runEnd[ax] = si;
            }
            foreach (int si in runEnd.Values) liftEnd = Mathf.Max(liftEnd, Mathf.Abs(ShrubGnarl.LiftAt(in f1, si, 1f)));
            stats += $"; variation 1: lowest factor {lo1:F3}, seam lift max {liftMax * 1000f:F2} mm, at run ends {liftEnd * 1000f:F3} mm";
            if (lo1 >= 0f) return "variation 1 never turns back: " + stats;
            if (liftEnd > 1e-6f) return "the seam lift does not fade at a run end: " + stats;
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
            // at LOD1's side count (the petal low-passed, < 1 at the crest) the section stays continuous round the ring:
            // no step where the depth hands over from one cleft to the next
            // (a step = a spike in the second difference over 720 samples; the smooth section changes slope by < 0.001 a sample)
            float jump = 0f;
            var rs = new float[720];
            for (int k = 0; k < 720; k++) rs[k] = ShrubTrunk.RadiusScale(in a, k * 2f * Mathf.PI / 720f, mid, 0.1f, 12);
            for (int k = 0; k < 720; k++) jump = Mathf.Max(jump, Mathf.Abs(rs[(k + 1) % 720] - 2f * rs[k] + rs[(k + 719) % 720]));
            stats += $", largest slope change at 12 sides {jump:F4} a sample";
            if (jump > 0.003f) return "the section steps at a strand crest: " + stats;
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
            // "mostly" downwind: the upper crown keeps a lee-side fan (RMS azimuth off downwind >= 12 deg; a single plane measured 9.4), not one plane
            float H = 0f; foreach (ShrubSegment g0 in a.Segments) H = Mathf.Max(H, g0.End.y);
            float ss = 0f; int nu = 0;
            for (int j = 0; j < a.Segments.Length; j++)
            {
                ShrubSegment c0 = a.Segments[j];
                if (c0.axisStart != j || c0.parent < 0 || c0.level < 1 || c0.level > 2 || c0.Pivot.y < 0.5f * H) continue;
                Vector3 ch = MaxEnd(a, j) - c0.Pivot; var hz = new Vector3(ch.x, 0f, ch.z);
                if (hz.sqrMagnitude < 1e-10f) continue;
                float dz = Vector3.SignedAngle(W, hz, Vector3.up);
                ss += dz * dz; nu++;
            }
            float rms = nu > 0 ? Mathf.Sqrt(ss / nu) : 0f;
            stats += $"; upper crown spread {rms:F1} deg RMS over {nu}";
            if (nu < 5) return "too few upper laterals: " + stats;
            if (rms < 12f) return "the crown collapses into one plane: " + stats;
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
            // ring budgets: LOD1 at most 2 x its 2 rings a segment, the Far LOD not smoothed at all (it hands over to tubes)
            var per = new Dictionary<int, int>();
            foreach (var (i, _) in GnarlCheck.RingRuns(a.BarkLodGeometry[0])) if (a.BarkLodGeometry[0].Uv1[i].y > 0f) { int si = Seg(a.BarkLodGeometry[0].Uv1[i]); per[si] = (per.TryGetValue(si, out int c) ? c : 0) + 1; }
            int most1 = 0; foreach (int c in per.Values) most1 = Mathf.Max(most1, c);
            stats += $"; LOD1 most rings a segment {most1}; Far vertices {a.BarkLodGeometry[1].Positions.Length} vs {b.BarkLodGeometry[1].Positions.Length}";
            if (most1 > 4) return "LOD1 over its ring budget: " + stats;
            if (a.BarkLodGeometry[1].Positions.Length != b.BarkLodGeometry[1].Positions.Length) return "the Far LOD is smoothed: " + stats;
            // the ring placement itself: with the twist's mU rings already at the cap (or near it), the turn rings never
            // stretch a step past 1 / mU in t (the twist's per-ring bound); uncapped, no step turns more than the limit
            float worstDt = 0f, worstTurnStep = 0f;
            var ts = new List<float>();
            foreach (float bend in new[] { 0.3f, 0.8f, 1.2f, 1.5f })   // up to ~86 deg off the chord at each end
                foreach (int mU in new[] { 1, 2, 4, 7, 8 })
                    foreach (int cap in new[] { 8, 64 })
                    {
                        Vector3 p0 = Vector3.zero, p1 = new Vector3(0f, 0.2f, 0f);
                        Vector3 m0 = 0.2f * new Vector3(Mathf.Sin(bend), Mathf.Cos(bend), 0f), m1 = 0.2f * new Vector3(-Mathf.Sin(bend), Mathf.Cos(bend), 0.3f * Mathf.Sin(bend));
                        ts.Clear(); ts.Add(0f);
                        ShrubBuild.SmoothRingTs(ts, p0, p1, m0, m1, mU, ShrubBuild.SmoothTurn, cap);
                        for (int q = 1; q < ts.Count; q++)
                        {
                            worstDt = Mathf.Max(worstDt, (ts[q] - ts[q - 1]) * mU);
                            if (cap < 64) continue;
                            ShrubBuild.Hermite(p0, p1, m0, m1, ts[q - 1], out _, out Vector3 da);
                            ShrubBuild.Hermite(p0, p1, m0, m1, ts[q], out _, out Vector3 db);
                            worstTurnStep = Mathf.Max(worstTurnStep, Vector3.Angle(da, db) / (ShrubBuild.SmoothTurn * Mathf.Rad2Deg));
                        }
                    }
            stats += $"; ring placement: largest step {worstDt:F3} x 1 / mU, largest turn {worstTurnStep:F2} x the limit";
            if (worstDt > 1f + 1e-3f) return "a turn ring stretches the even spacing: " + stats;
            if (worstTurnStep > 1.05f) return "an uncapped step turns past the limit: " + stats;
            // twist + split + smooth on the crooked tree (the olive / old-pine mix): the extra turn rings never stretch the
            // twist's own ring spacing - every pair below half a lobe period, the ring cap not exempted
            ShrubBuildSettings tw = GnarlCheck.Split(2.5f);
            tw.smoothCentreline = true;
            ShrubData dt = Build(tw, Crooked);
            float wt = 0f;
            string e = GnarlCheck.Sane(dt, tw) ?? GnarlCheck.RingTurnBelowCap(dt, tw, Seed, out wt, int.MaxValue);
            stats += $"; twist + split + smooth: worst ring twist {wt:F3} x half a lobe";
            return e == null ? null : "twist + split + smooth: " + e;
        }
    }
    // ---- end task 3d checks ----

    // ---- shari checks (mirrored offline) ----
    // The Task 4 test bodies: plain C# over ShrubData / ShrubDamage, no NUnit / Editor calls.
    static class ShariCheck
    {
        const uint Seed = 23u;

        // the hazel grammar build (seed 23) of TreeTests.Build; the offline mirror sets its own
        public static System.Func<ShrubBuildSettings, ShrubData> Hazel;

        // the brief's settings: trunk sides 20, two strips on every tree (shariMinRadius 0.005: the hazel's stems are
        // shrub-thin, ~1-2 cm)
        public static ShrubBuildSettings Damaged(float chance) => new ShrubBuildSettings
        {
            ringSidesByLevel = new[] { 20, 12, 7, 4, 3 }, shariChance = chance, shariStrips = new Vector2Int(2, 2),
            shariMinRadius = 0.005f, shariLength = new Vector2(0.6f, 1.2f), shariWidth = new Vector2(0.25f, 0.4f),
        };

        static ShrubBarkGeometry[] Lods(ShrubData d) => new[] { d.BarkGeometry, d.BarkLodGeometry[0], d.BarkLodGeometry[1] };
        static int Seg(Vector4 uv1) => (int)(uv1.x + 0.5f);

        public static int[] Continuations(ShrubData d)
        {
            int n = d.Segments.Length; var cont = new int[n];
            for (int i = 0; i < n; i++) cont[i] = -1;
            for (int i = 0; i < n; i++) { int p = d.Segments[i].parent; if (p >= 0 && d.Segments[i].axisStart == d.Segments[p].axisStart) cont[p] = i; }
            return cont;
        }

        // The ring centre and T of a bark ring vertex, as SweepAxis placed it (smoothCentreline off): the segment's
        // Hermite (node tangents = the mean of the adjacent segment directions) or, swept straight at that LOD, the line -
        // whichever plane the vertex lies in; a sunk start ring lies on the line through the pivot along T.
        public static void Centre(ShrubData d, int[] cont, int si, float t, Vector3 p, out Vector3 c, out Vector3 T)
        {
            ShrubSegment g = d.Segments[si];
            Vector3 a = g.Pivot, ax = g.Axis; float len = g.Length;
            Vector3 prev = g.parent >= 0 && cont[g.parent] == si ? d.Segments[g.parent].Axis : ax;
            Vector3 next = cont[si] >= 0 ? d.Segments[cont[si]].Axis : ax;
            Vector3 t0 = (prev + ax).sqrMagnitude > 1e-8f ? (prev + ax).normalized : ax, t1 = (ax + next).sqrMagnitude > 1e-8f ? (ax + next).normalized : ax;
            Vector3 cl = a + ax * (len * t);
            ShrubBuild.Hermite(a, a + ax * len, t0 * len, t1 * len, t, out Vector3 ch, out Vector3 th);
            th = th.sqrMagnitude < 1e-10f ? ax : th.normalized;
            float eh = Mathf.Abs(Vector3.Dot(p - ch, th)), el = Mathf.Abs(Vector3.Dot(p - cl, ax));
            if (eh <= el) { c = ch; T = th; } else { c = cl; T = ax; }
            c += T * Vector3.Dot(p - c, T);
        }

        // (1) shariChance 0: no strips, every UV1.w 0 on all LODs. (2) chance 1: 2 strips, > 2 % of the LOD0 stem ring
        // vertices dry (UV1.w >= 0.5), every UV1.w in [0, 1].
        public static string OnlyOnDamaged(out string stats)
        {
            stats = null;
            ShrubData off = Hazel(Damaged(0f));
            if (off.ShariStrips != 0) return "chance 0: " + off.ShariStrips + " strips";
            foreach (ShrubBarkGeometry g in Lods(off))
                foreach (Vector4 w in g.Uv1) if (w.w != 0f) return "chance 0: UV1.w " + w.w;
            ShrubData on = Hazel(Damaged(1f));
            if (on.ShariStrips != 2) return "chance 1: " + on.ShariStrips + " strips (want 2)";
            foreach (ShrubBarkGeometry g in Lods(on))
                foreach (Vector4 w in g.Uv1) if (!(w.w >= 0f && w.w <= 1f)) return "UV1.w out of range " + w.w;
            ShrubBarkGeometry b = on.BarkGeometry; int trunk = 0, dry = 0, lip = 0;
            for (int i = 0; i < b.Positions.Length; i++)
            {
                if (!ShrubBarkGeometry.IsRingVertex(b.Uv0[i]) || b.Uv1[i].z != 0f) continue;
                trunk++;
                if (b.Uv1[i].w >= ShrubDamage.DryAt) dry++; else if (b.Uv1[i].w >= ShrubDamage.CallusAt) lip++;
            }
            float share = dry / (float)Mathf.Max(1, trunk);
            stats = $"stem ring verts {trunk}: dry {100f * share:F1} %, lip {100f * lip / Mathf.Max(1, trunk):F1} %";
            return share > 0.02f ? null : "dry share " + share;
        }

        // On the LOD0 ring with most dry vertices (radii about the true ring centre): the dry vertices' mean radius <
        // the ring median, and some lip vertex (0.15 <= d < 0.5) stands above the median.
        public static string LipRisesCoreSinks(out string stats)
        {
            stats = null;
            ShrubData d = Hazel(Damaged(1f)); ShrubBarkGeometry g = d.BarkGeometry; int[] cont = Continuations(d);
            int best = -1, bestSides = 0, bestDry = 0;
            foreach (var (i, sides) in GnarlCheck.RingRuns(g))
            {
                int dry = 0;
                for (int k = 0; k < sides; k++) if (g.Uv1[i + k].w >= ShrubDamage.DryAt) dry++;
                if (dry > bestDry && dry < sides) { bestDry = dry; best = i; bestSides = sides; }
            }
            if (best < 0) return "no ring with dry wood";
            var rad = new float[bestSides];
            for (int k = 0; k < bestSides; k++)
            {
                int v = best + k;
                Centre(d, cont, Seg(g.Uv1[v]), g.Uv1[v].y, g.Positions[v], out Vector3 c, out _);
                rad[k] = (g.Positions[v] - c).magnitude;
            }
            var sorted = (float[])rad.Clone(); System.Array.Sort(sorted);
            float med = sorted[bestSides / 2];
            float dryMean = 0f, lipMax = 0f; int nd = 0;
            for (int k = 0; k < bestSides; k++)
            {
                float w = g.Uv1[best + k].w;
                if (w >= ShrubDamage.DryAt) { dryMean += rad[k]; nd++; }
                else if (w >= ShrubDamage.CallusAt) lipMax = Mathf.Max(lipMax, rad[k]);
            }
            dryMean /= Mathf.Max(1, nd);
            stats = $"ring {best} ({bestSides} sides, {bestDry} dry): median {med * 1000f:F2} mm, dry mean {dryMean * 1000f:F2} mm, highest lip {lipMax * 1000f:F2} mm";
            if (!(dryMean < med)) return "dry core not sunk: " + stats;
            if (!(lipMax > med)) return "no lip above the median: " + stats;
            return null;
        }

        // Every LOD1 (and LOD2) ring vertex of a damaged axis: UV1.w = ShrubDamage.AmountMax of its strips at the vertex's
        // own pre-twist angle (its direction about the ring centre in the segment frame) and along (UV0.y), within 1e-4;
        // LOD0 too. Gnarl off (no twist to undo).
        public static string SameOnEveryLod(out string stats)
        {
            stats = null;
            ShrubBuildSettings s = Damaged(1f);
            ShrubData d = Hazel(s); int[] cont = Continuations(d);
            ShrubDamage.Strip[] all = ShrubDamage.ChooseStrips(d.Segments, cont, s, Seed);
            if (all == null || all.Length != d.ShariStrips) return "ChooseStrips does not repeat the build's strips";
            float worst = 0f; int tested = 0, dryTested = 0; string at = "";
            ShrubBarkGeometry[] lods = Lods(d);
            for (int l = 0; l < 3; l++)
            {
                ShrubBarkGeometry g = lods[l];
                for (int i = 0; i < g.Positions.Length; i++)
                {
                    if (!ShrubBarkGeometry.IsRingVertex(g.Uv0[i])) continue;
                    int si = Seg(g.Uv1[i]);
                    ShrubDamage.Strip[] mine = ShrubDamage.ForAxis(all, d.Segments[si].axisStart);
                    if (mine == null) { if (g.Uv1[i].w != 0f) return $"LOD{l} vertex {i}: UV1.w {g.Uv1[i].w} on an undamaged axis"; continue; }
                    Centre(d, cont, si, g.Uv1[i].y, g.Positions[i], out Vector3 c, out Vector3 T);
                    Vector3 dir = (g.Positions[i] - c).normalized;
                    float want = ShrubDamage.AmountMax(mine, ShrubDamage.AngleOf(d.Segments[si].sideRadius1, T, dir), g.Uv0[i].y);
                    float err = Mathf.Abs(want - g.Uv1[i].w);
                    tested++; if (want >= ShrubDamage.DryAt) dryTested++;
                    if (err > worst) { worst = err; at = $"LOD{l} vertex {i} want {want:F5} has {g.Uv1[i].w:F5}"; }
                }
            }
            stats = $"{tested} ring vertices on damaged axes ({dryTested} dry), worst |d - Amount| {worst:E2} ({at})";
            if (dryTested == 0) return "no dry vertex tested";
            // 1e-4, not the brief's 1e-5: the test recovers each vertex's angle from float positions (~1e-6 rad), and d
            // changes by up to ~5 per radian across a callus band; a frame error (RED: slot angles) is ~4e-2
            return worst <= 1e-4f ? null : "LODs disagree: " + stats;
        }

        // Lifeline mode (3 lifelines 0.15 of the girth each, dry up to 2 m, twist 0.6 turn / m, 32 trunk sides): most of
        // the stem is dry (> 50 % of its LOD0 ring vertices low in the span), and the thickest limb on it - always a
        // lifeline's first target - has bark (d < 0.15) under it after the twist carried the lifeline there; at least as
        // many limbs in the span have bark under them as there are lifelines (the others may stand over dry wood: Task 5's
        // jins). And the aim itself: a lifeline centre (the middle between two gaps) + the twist at the thickest limb's
        // attach (ShrubGnarl.TwistAt) lies within 0.05 rad of the limb's direction (pre-twist aim minus the twist).
        public static string LifelinesFeedLimbs(out string stats)
        {
            stats = null;
            ShrubBuildSettings s = Lifelines();
            ShrubData d = Hazel(s); ShrubBarkGeometry g = d.BarkGeometry; int[] cont = Continuations(d);
            ShrubDamage.Strip[] all = ShrubDamage.ChooseStrips(d.Segments, cont, s, Seed);
            if (all == null || all.Length == 0 || !all[0].lifeline) return "no lifeline gaps";
            int axis = all[0].axis; float a1 = all[0].along1, a0 = d.Segments[axis].wind.y;
            int inSpan = 0, dry = 0;
            for (int i = 0; i < g.Positions.Length; i++)
            {
                if (!ShrubBarkGeometry.IsRingVertex(g.Uv0[i]) || d.Segments[Seg(g.Uv1[i])].axisStart != axis) continue;
                if (g.Uv0[i].y < a0 || g.Uv0[i].y > a1 - 0.3f * (a1 - a0)) continue;
                inSpan++; if (g.Uv1[i].w >= ShrubDamage.DryAt) dry++;
            }
            float share = dry / (float)Mathf.Max(1, inSpan);
            var limbs = new List<int>();
            for (int j = 0; j < d.Segments.Length; j++)
            {
                ShrubSegment c = d.Segments[j];
                if (c.axisStart != j || c.parent < 0 || d.Segments[c.parent].axisStart != axis) continue;
                if (c.wind.y < a0 || c.wind.y > a1) continue;
                limbs.Add(j);
            }
            if (limbs.Count == 0) return "no limbs in the span";
            limbs.Sort((x, y) => d.Segments[y].axisRadius0.w.CompareTo(d.Segments[x].axisRadius0.w));
            int fed = 0; bool thickestFed = false;
            for (int li = 0; li < limbs.Count; li++)
            {
                ShrubSegment c = d.Segments[limbs[li]];
                // the stem ring vertex nearest the point 2 cm out along the limb, on the rings near its attach
                float bestD = float.MaxValue; int bv = -1;
                for (int i = 0; i < g.Positions.Length; i++)
                {
                    if (!ShrubBarkGeometry.IsRingVertex(g.Uv0[i]) || d.Segments[Seg(g.Uv1[i])].axisStart != axis) continue;
                    if (Mathf.Abs(g.Uv0[i].y - c.wind.y) > 0.6f * c.axisRadius0.w + 0.02f) continue;
                    float dd = (g.Positions[i] - (c.Pivot + c.Axis * 0.02f)).sqrMagnitude;
                    if (dd < bestD) { bestD = dd; bv = i; }
                }
                if (bv < 0 || g.Uv1[bv].w >= ShrubDamage.CallusAt) continue;
                fed++; if (li == 0) thickestFed = true;
            }
            int k = 0; foreach (ShrubDamage.Strip st in all) if (st.lifeline) k++;
            // the aim: lifeline centres from the gaps (gap i's high edge .. gap i+1's low edge, sorted round the ring)
            ShrubSegment top = d.Segments[limbs[0]], par = d.Segments[top.parent];
            ShrubGnarl.Field gf = ShrubGnarl.Prepare(d.Segments, cont, s, Seed);
            float theta = ShrubGnarl.TwistAt(in gf, d.Segments, top.parent, Mathf.Clamp01(top.wind.w), 0f);
            float phi = ShrubDamage.AngleOf(par.sideRadius1, par.Axis, top.Axis);
            var gaps = new List<ShrubDamage.Strip>(); foreach (ShrubDamage.Strip st in all) if (st.lifeline) gaps.Add(st);
            gaps.Sort((x, y) => Mathf.Repeat(x.angle0, 2f * Mathf.PI).CompareTo(Mathf.Repeat(y.angle0, 2f * Mathf.PI)));
            float aimErr = float.MaxValue;
            for (int i = 0; i < gaps.Count; i++)
            {
                float hiEdge = Mathf.Repeat(gaps[i].angle0, 2f * Mathf.PI) + gaps[i].halfWidth;
                float loNext = Mathf.Repeat(gaps[(i + 1) % gaps.Count].angle0, 2f * Mathf.PI) - gaps[(i + 1) % gaps.Count].halfWidth;
                if (loNext < hiEdge) loNext += 2f * Mathf.PI;
                float centre = 0.5f * (hiEdge + loNext);
                aimErr = Mathf.Min(aimErr, Mathf.Abs(Mathf.DeltaAngle((centre + theta) * Mathf.Rad2Deg, phi * Mathf.Rad2Deg)) * Mathf.Deg2Rad);
            }
            stats = $"{k} dry gaps, stem dry {100f * share:F0} % of {inSpan} span verts; limbs with bark under them {fed}/{limbs.Count} (thickest {thickestFed}); aim error {aimErr:F3} rad (twist there {theta:F2} rad)";
            if (aimErr > 0.05f) return "the lifeline misses the thickest limb: " + stats;
            if (share < 0.5f) return "stem not mostly dry: " + stats;
            if (!thickestFed) return "the thickest limb stands over dry wood: " + stats;
            if (fed < Mathf.Min(s.shariLifelines, limbs.Count)) return "fewer fed limbs than lifelines: " + stats;
            // Task 5 (carried from the Task 4 review): at shariRagged 0.8 (and a wide lip, callusWidth 0.45: the band at its
            // 0.9 x narrow cap) a lifeline's middle stays bark - the gaps' ragged edges and their lips stop short of it
            // (ShrubDamage: band <= 0.9 x narrow - ragged)
            ShrubBuildSettings sr = Lifelines(); sr.shariRagged = 0.8f; sr.callusWidth = 0.45f;
            ShrubData dr = Hazel(sr);
            ShrubDamage.Strip[] rs = ShrubDamage.ChooseStrips(dr.Segments, Continuations(dr), sr, Seed);
            var rg = new List<ShrubDamage.Strip>(); foreach (ShrubDamage.Strip st in rs) if (st.lifeline) rg.Add(st);
            rg.Sort((x, y) => Mathf.Repeat(x.angle0, 2f * Mathf.PI).CompareTo(Mathf.Repeat(y.angle0, 2f * Mathf.PI)));
            var rgA = rg.ToArray(); float worstMid = 0f;
            for (int i = 0; i < rgA.Length; i++)
            {
                float hiEdge = Mathf.Repeat(rgA[i].angle0, 2f * Mathf.PI) + rgA[i].halfWidth;
                float loNext = Mathf.Repeat(rgA[(i + 1) % rgA.Length].angle0, 2f * Mathf.PI) - rgA[(i + 1) % rgA.Length].halfWidth;
                if (loNext < hiEdge) loNext += 2f * Mathf.PI;
                float mid = 0.5f * (hiEdge + loNext);
                for (int q = 0; q <= 200; q++)
                    worstMid = Mathf.Max(worstMid, ShrubDamage.AmountMax(rgA, mid, Mathf.Lerp(rgA[0].along0, rgA[0].along1, q / 200f)));
            }
            stats += $"; ragged 0.8: worst d at a lifeline middle {worstMid:F3}";
            if (worstMid != 0f) return "a lifeline's middle is not bark (d 0) at shariRagged 0.8: " + stats;
            // Task 5 fix round 1: with jins on the stem no lifeline aims at a jin (dead wood feeds nothing): every jin on
            // the lifeline stem inside the span is > 0.05 rad from every lifeline centre (an aimed one is at 0.000)
            ShrubBuildSettings sj = Lifelines(); sj.jinChance = 1f; sj.jinPerTree = new Vector2Int(4, 4); sj.jinMinRadius = 0.003f; sj.jinMaxLevel = 1;
            ShrubData dj = Hazel(sj); int[] contJ = Continuations(dj);
            bool[] deadJ = BreakCheck.Subtree(dj, dj.JinAxes);
            ShrubDamage.Strip[] sjs = ShrubDamage.ChooseStrips(dj.Segments, contJ, sj, Seed, deadJ);
            var gj = new List<ShrubDamage.Strip>(); foreach (ShrubDamage.Strip st in sjs) if (st.lifeline) gj.Add(st);
            gj.Sort((x, y) => Mathf.Repeat(x.angle0, 2f * Mathf.PI).CompareTo(Mathf.Repeat(y.angle0, 2f * Mathf.PI)));
            int axJ = gj[0].axis; float a1J = gj[0].along1;
            ShrubGnarl.Field gfj = ShrubGnarl.Prepare(dj.Segments, contJ, sj, Seed);
            int jinsTested = 0; float closest = float.MaxValue;
            foreach (int j in dj.JinAxes)
            {
                ShrubSegment c = dj.Segments[j];
                if (dj.Segments[c.parent].axisStart != axJ || c.wind.y > a1J) continue;
                ShrubSegment parJ = dj.Segments[c.parent];
                float ph = ShrubDamage.AngleOf(parJ.sideRadius1, parJ.Axis, c.Axis);
                float th = ShrubGnarl.TwistAt(in gfj, dj.Segments, c.parent, Mathf.Clamp01(c.wind.w), 0f);
                for (int i = 0; i < gj.Count; i++)
                {
                    float hiEdge = Mathf.Repeat(gj[i].angle0, 2f * Mathf.PI) + gj[i].halfWidth;
                    float loNext = Mathf.Repeat(gj[(i + 1) % gj.Count].angle0, 2f * Mathf.PI) - gj[(i + 1) % gj.Count].halfWidth;
                    if (loNext < hiEdge) loNext += 2f * Mathf.PI;
                    float centre = 0.5f * (hiEdge + loNext);
                    closest = Mathf.Min(closest, Mathf.Abs(Mathf.DeltaAngle((centre + th) * Mathf.Rad2Deg, ph * Mathf.Rad2Deg)) * Mathf.Deg2Rad);
                }
                jinsTested++;
            }
            stats += $"; jins on the lifeline stem {jinsTested}, nearest lifeline aim {closest:F3} rad";
            if (jinsTested == 0) return "no jin on the lifeline stem to test: " + stats;
            if (closest <= 0.05f) return "a lifeline aims at a jin: " + stats;
            return null;
        }

        public static ShrubBuildSettings Lifelines()
        {
            ShrubBuildSettings s = Damaged(1f);
            s.shariLifelines = 3; s.shariLength = new Vector2(2f, 2f); s.lifelineWidth = new Vector2(0.15f, 0.15f);
            s.gnarlTwistTurnsPerMetre = 0.6f; s.gnarlMinRadius = 0.002f; s.ringSidesByLevel = new[] { 32, 12, 7, 4, 3 };
            return s;
        }
    }
    // ---- end shari checks ----

    // ---- break checks (mirrored offline) ----
    // The Task 5 test bodies: plain C# over ShrubData / ShrubDamage, no NUnit / Editor calls.
    static class BreakCheck
    {
        // the hazel grammar build (seed 23) of TreeTests.Build; the offline mirror sets its own
        public static System.Func<ShrubBuildSettings, ShrubData> Hazel;

        // the brief's settings: a broken limb and a jin on every tree, minimum radii 0.003 m (the hazel's branches qualify)
        public static ShrubBuildSettings Damaged() => new ShrubBuildSettings
        {
            brokenChance = 1f, jinChance = 1f, brokenMinRadius = 0.003f, jinMinRadius = 0.003f,
        };

        static bool In(int[] a, int v) => System.Array.IndexOf(a, v) >= 0;
        static int Seg(Vector4 uv1) => (int)(uv1.x + 0.5f);

        // segments inside the subtrees that start at the given segments (sorted: parents come first)
        public static bool[] Subtree(ShrubData d, int[] starts)
        {
            var inside = new bool[d.Segments.Length];
            for (int i = 0; i < inside.Length; i++)
                inside[i] = In(starts, i) || (d.Segments[i].parent >= 0 && inside[d.Segments[i].parent]);
            return inside;
        }

        // >= 1 broken limb; no segment grows from a cut end; every LOD0 cap vertex of a cut end (UV0.z 0, UV1 = (tip, 1))
        // is dry (UV1.w 1), at least 2 x sides of them, the tallest splinter >= 0.4 x breakJag end radii past the cut;
        // no leaf volume attaches to a cut end.
        public static string NothingPastBreak(out string stats)
        {
            stats = null;
            ShrubBuildSettings s = Damaged();
            ShrubData d = Hazel(s);
            if (d.BrokenBranches < 1 || d.BrokenTips.Length != d.BrokenBranches) return $"broken {d.BrokenBranches}, tips {d.BrokenTips.Length}";
            for (int i = 0; i < d.Segments.Length; i++)
                if (d.Segments[i].parent >= 0 && In(d.BrokenTips, d.Segments[i].parent)) return $"segment {i} grows from the cut end {d.Segments[i].parent}";
            ShrubBarkGeometry g = d.BarkGeometry;
            int cap = 0; float worstJag = float.MaxValue;
            foreach (int tip in d.BrokenTips)
            {
                ShrubSegment sg = d.Segments[tip];
                float end = sg.wind.y + sg.Length, r = sg.sideRadius1.w, tall = 0f; int mine = 0;
                for (int v = 0; v < g.Positions.Length; v++)
                {
                    if (ShrubBarkGeometry.IsRingVertex(g.Uv0[v]) || Seg(g.Uv1[v]) != tip || g.Uv1[v].y != 1f) continue;
                    mine++;
                    if (g.Uv1[v].w != 1f) return $"cap vertex {v} of tip {tip}: UV1.w {g.Uv1[v].w}";
                    tall = Mathf.Max(tall, g.Uv0[v].y - end);
                }
                if (mine < 6) return $"tip {tip}: {mine} cap vertices (no jagged cap)";
                if (tall / Mathf.Max(1e-6f, r) < 2.5f * s.breakJag * 0.99f) return $"tip {tip}: longest sliver {tall / r:F2} end radii (want >= 2.5 x breakJag)";
                cap += mine; worstJag = Mathf.Min(worstJag, tall / Mathf.Max(1e-6f, r));
            }
            foreach (ShrubLeafVolume vol in d.Volumes)
                if (In(d.BrokenTips, vol.attachSegment)) return "a leaf volume on the cut end " + vol.attachSegment;
            stats = $"broken {d.BrokenBranches} (stubs {d.DeadStubs}), {cap} cap vertices, shortest tallest splinter {worstJag:F2} radii";
            return worstJag >= 0.4f * s.breakJag ? null : "splinters too short: " + stats;
        }

        // the brief's damage on a twisting hazel (gnarlMinRadius 0.002: the broken limbs twist too), the bark following the
        // twist; turns < 0 = a counter-twist (Deform mirrors those axes' U)
        public static ShrubBuildSettings Twisted(float turns)
        {
            ShrubBuildSettings s = Damaged();
            s.gnarlTwistTurnsPerMetre = turns; s.gnarlTwistJitter = 0f; s.gnarlTwistBark = 1f; s.gnarlMinRadius = 0.002f;
            return s;
        }

        // a cut end's last ring on a mesh: the ring run of the tip at t 1 (sides + its seam vertex), or (-1, 0)
        static (int at, int sides) LastRing(ShrubBarkGeometry g, int tip)
        {
            var runs = GnarlCheck.RingRuns(g);
            foreach (var (i, sides) in runs) if (Seg(g.Uv1[i]) == tip && g.Uv1[i].y == 1f) return (i, sides);
            return (-1, 0);
        }

        static bool IsCap(ShrubBarkGeometry g, int v, int tip) => g.Uv0[v].w < -0.5f && Seg(g.Uv1[v]) == tip;

        // Cap UVs (fix rounds 2, 3): on every LOD, each collar point of a cut end (a cap vertex at V = the cut) lies on its
        // ACTUAL (deformed) last ring's outline and takes that ring's U there (linear between the two slots, the seam's
        // whole span allowed: the seam column and the zipper's wrapped start), UV0.z = the ring's girth, a tooth above it
        // at the same U; the collar's U spans the ring's span. Untwisted, twisted with the bark following (U shifted) and
        // counter-twisted (U mirrored).
        public static string CapUvContinuous(out string stats) => CapUvContinuous(Damaged(), 0, out stats);

        // need: 0 = nothing, 1 = some cut end's ring U shifted (low end > 0), 2 = some ring mirrored (U span < 0)
        // (a cut end is its axis's end, where Deform's twist and shift are 0: a shifted ring there needs a future lift)
        public static string CapUvContinuous(ShrubBuildSettings s, int need, out string stats)
        {
            stats = null;
            ShrubData d = Hazel(s);
            int cols = 0, shifted = 0, mirrored = 0; float worstPos = 0f, worstU = 0f;
            foreach (ShrubBarkGeometry g in new[] { d.BarkGeometry, d.BarkLodGeometry[0], d.BarkLodGeometry[1] })
                foreach (int tip in d.BrokenTips)
                {
                    var (ring, sides) = LastRing(g, tip);
                    if (ring < 0) continue;   // dropped on this LOD
                    ShrubSegment sg = d.Segments[tip];
                    float end = sg.wind.y + sg.Length, girth = g.Uv0[ring].z, span = g.Uv0[ring + sides].x - g.Uv0[ring].x;
                    float r = Mathf.Max(1e-6f, sg.sideRadius1.w);
                    if (Mathf.Min(g.Uv0[ring].x, g.Uv0[ring + sides].x) > 1e-4f) shifted++;
                    if (span < 0f) mirrored++;
                    if (Mathf.Abs(Mathf.Abs(span) - girth) > 1e-4f) return $"tip {tip}: ring U span {span:F5}, girth {girth:F5}";
                    var bases = new List<int>(); var others = new List<int>();
                    for (int v = 0; v < g.Positions.Length; v++)
                    {
                        if (!IsCap(g, v, tip)) continue;
                        if (g.Uv0[v].z != girth) return $"tip {tip}: cap vertex {v} UV0.z {g.Uv0[v].z:F5}, ring girth {girth:F5}";
                        if (Mathf.Abs(g.Uv0[v].y - end) < 1e-5f) bases.Add(v); else others.Add(v);
                    }
                    if (bases.Count < 4) return $"tip {tip}: {bases.Count} collar points";
                    float lo = float.MaxValue, hi = float.MinValue;
                    foreach (int b0 in bases)
                    {
                        // the nearest ring edge, and the U there
                        Vector3 p = g.Positions[b0]; float best = float.MaxValue, uAt = 0f;
                        for (int k = 0; k < sides; k++)
                        {
                            Vector3 a = g.Positions[ring + k], e = g.Positions[ring + k + 1] - a;
                            float f = Mathf.Clamp01(Vector3.Dot(p - a, e) / Mathf.Max(1e-12f, e.sqrMagnitude));
                            float dist = (a + e * f - p).magnitude;
                            if (dist < best) { best = dist; uAt = Mathf.Lerp(g.Uv0[ring + k].x, g.Uv0[ring + k + 1].x, f); }
                        }
                        float U = g.Uv0[b0].x, du = Mathf.Min(Mathf.Abs(U - uAt), Mathf.Min(Mathf.Abs(U - span - uAt), Mathf.Abs(U + span - uAt)));
                        worstPos = Mathf.Max(worstPos, best / r); worstU = Mathf.Max(worstU, du / r);
                        if (best > 1e-3f * r) return $"tip {tip}: collar point {b0} {best / r:F4} end radii off its ring";
                        if (du > 1e-3f * r) return $"tip {tip}: collar point {b0} U {U:F5}, its ring {uAt:F5} there (span {span:F5})";
                        lo = Mathf.Min(lo, U); hi = Mathf.Max(hi, U);
                        bool found = false;
                        // (the zipper's wrapped start copy: its tooth is the last column's, one span on)
                        foreach (int o in others)
                            if (g.Uv0[o].y > end - 1e-6f && Mathf.Min(Mathf.Abs(g.Uv0[o].x - U), Mathf.Abs(g.Uv0[o].x - span - U)) < 1e-6f) { found = true; break; }
                        if (!found) return $"tip {tip}: collar point {b0} (U {U:F4}) has no tooth above it at the same U";
                        cols++;
                    }
                    // the collar's columns + the wrapped start span one ring span and one collar step
                    if (hi - lo < Mathf.Abs(span) - 1e-4f || hi - lo > Mathf.Abs(span) * (1f + 2f / ShrubBuild.BreakTeeth) + 1e-4f)
                        return $"tip {tip}: collar U spans {hi - lo:F5}, ring span {span:F5}";
                }
            stats = $"{cols} collar columns over {d.BrokenTips.Length} cut ends x 3 LODs ({shifted} shifted, {mirrored} mirrored rings), worst {worstPos:E1} r off the ring, U {worstU:E1} r off";
            if (cols == 0) return "nothing tested";
            if (need == 1 && shifted == 0) return "no cut end's ring U is shifted: the twist case tests nothing: " + stats;
            if (need == 2 && mirrored == 0) return "no cut end's ring is mirrored: the counter-twist case tests nothing: " + stats;
            return null;
        }

        // No shear (fix round 3): twisted (1 turn / m, the bark following), every zipper triangle of a cut end (a triangle
        // with a vertex on its last ring and one on the cap) stays local: each edge <= 1.25 x the ring's side chord +
        // 1 collar step chord, so no triangle crosses the cut face (a cap turned against its ring by theta would span
        // chords of ~2 sin(theta / 2) radii).
        public static string NoShear(out string stats)
        {
            stats = null;
            ShrubData d = Hazel(Twisted(1f));
            int tris = 0; float worst = 0f;
            foreach (ShrubBarkGeometry g in new[] { d.BarkGeometry, d.BarkLodGeometry[0], d.BarkLodGeometry[1] })
                foreach (int tip in d.BrokenTips)
                {
                    var (ring, sides) = LastRing(g, tip);
                    if (ring < 0) continue;
                    Vector3 c = Vector3.zero; for (int k = 0; k < sides; k++) c += g.Positions[ring + k]; c /= sides;
                    float rho = 0f; for (int k = 0; k < sides; k++) rho += (g.Positions[ring + k] - c).magnitude; rho /= sides;
                    float limit = 1.25f * (2f * rho * Mathf.Sin(Mathf.PI / sides) + 2f * rho * Mathf.Sin(Mathf.PI / ShrubBuild.BreakTeeth));
                    for (int t = 0; t < g.Indices.Length; t += 3)
                    {
                        int a = g.Indices[t], b = g.Indices[t + 1], e = g.Indices[t + 2];
                        bool onRing = false, onCap = false;
                        foreach (int v in new[] { a, b, e }) { if (v >= ring && v <= ring + sides) onRing = true; else if (IsCap(g, v, tip)) onCap = true; }
                        if (!onRing || !onCap) continue;
                        tris++;
                        float m = Mathf.Max((g.Positions[a] - g.Positions[b]).magnitude, Mathf.Max((g.Positions[b] - g.Positions[e]).magnitude, (g.Positions[e] - g.Positions[a]).magnitude));
                        worst = Mathf.Max(worst, m / limit);
                        if (m > limit) return $"tip {tip}: zipper triangle {t / 3} edge {m / rho:F2} ring radii (limit {limit / rho:F2})";
                    }
                }
            stats = $"{tris} zipper triangles over {d.BrokenTips.Length} cut ends x 3 LODs, worst edge {worst:F2} x the limit";
            return tris > 0 ? null : "nothing tested";
        }

        // Seam packing (fix round 4): counter-twisted (-1 t/m, U mirrored), on every LOD the cap vertices' Task 6 seam
        // coordinate U - LowEndU stays within [-1 collar step, girth + 1 step] (the ring's own spans [0, girth]), and the
        // decoded low end equals the ring's.
        public static string CapSeamPacking(out string stats)
        {
            stats = null;
            ShrubData d = Hazel(Twisted(-1f));
            int n = 0, mirrored = 0; float lo = float.MaxValue, hi = float.MinValue;
            foreach (ShrubBarkGeometry g in new[] { d.BarkGeometry, d.BarkLodGeometry[0], d.BarkLodGeometry[1] })
                foreach (int tip in d.BrokenTips)
                {
                    var (ring, sides) = LastRing(g, tip);
                    if (ring < 0) continue;
                    float girth = g.Uv0[ring].z, ringLow = Mathf.Max(0f, g.Uv0[ring].w), step = girth / ShrubBuild.BreakTeeth;
                    if (g.Uv0[ring + sides].x < g.Uv0[ring].x) mirrored++;
                    for (int v = 0; v < g.Positions.Length; v++)
                    {
                        if (!IsCap(g, v, tip)) continue;
                        n++;
                        float low = ShrubBarkGeometry.LowEndU(g.Uv0[v]);
                        if (Mathf.Abs(low - ringLow) > 1e-5f) return $"tip {tip}: cap vertex {v} decodes low end {low:F5}, ring {ringLow:F5}";
                        float sc = g.Uv0[v].x - low;
                        lo = Mathf.Min(lo, sc / girth); hi = Mathf.Max(hi, sc / girth);
                        if (sc < -step - 1e-5f || sc > girth + step + 1e-5f) return $"tip {tip}: cap vertex {v} seam coordinate {sc:F5} outside [-{step:F5}, {girth + step:F5}]";
                    }
                }
            stats = $"{n} cap vertices ({mirrored} mirrored rings), seam coordinate {lo:F3} .. {hi:F3} girths";
            if (n == 0) return "nothing tested";
            return mirrored > 0 ? null : "no mirrored ring: " + stats;
        }

        // breakJag 0 (fix round 3): a flat cut - every cap vertex of every cut end within 1e-5 m of the cut (V and plane)
        public static string FlatCutWithoutJag(out string stats)
        {
            stats = null;
            ShrubBuildSettings s = Damaged(); s.breakJag = 0f;
            ShrubData d = Hazel(s);
            ShrubBarkGeometry g = d.BarkGeometry; int n = 0;
            foreach (int tip in d.BrokenTips)
            {
                var (ring, sides) = LastRing(g, tip);
                if (ring < 0) return $"tip {tip}: no last ring";
                ShrubSegment sg = d.Segments[tip];
                float end = sg.wind.y + sg.Length;
                Vector3 c = Vector3.zero; for (int k = 0; k < sides; k++) c += g.Positions[ring + k]; c /= sides;
                Vector3 T = sg.axisRadius0;
                float dev = 0f; for (int k = 0; k < sides; k++) dev = Mathf.Max(dev, Mathf.Abs(Vector3.Dot(g.Positions[ring + k] - c, T)));
                for (int v = 0; v < g.Positions.Length; v++)
                {
                    if (!IsCap(g, v, tip)) continue;
                    n++;
                    if (Mathf.Abs(g.Uv0[v].y - end) > 1e-5f) return $"tip {tip}: cap vertex {v} {g.Uv0[v].y - end:F5} m past the cut";
                    if (Mathf.Abs(Vector3.Dot(g.Positions[v] - c, T)) > dev + 1e-5f) return $"tip {tip}: cap vertex {v} off the cut plane";
                }
            }
            stats = $"{n} cap vertices on {d.BrokenTips.Length} flat cuts";
            return n > 0 ? null : "nothing tested";
        }

        // The break end's silhouette is the same on LOD0 and LOD1 (fix round 1, M1: teeth on a fixed grid in the segment
        // frame): per cut end, every LOD0 tooth vertex (> 0.25 end radii past the cut) has an LOD1 cap vertex at the same
        // height (UV0.y within 1e-5) within 0.3 end radii, and the other way round.
        public static string BreakSameOnLods(out string stats)
        {
            stats = null;
            ShrubData d = Hazel(Damaged());
            ShrubBarkGeometry g0 = d.BarkGeometry, g1 = d.BarkLodGeometry[0];
            float worst = 0f; int tested = 0;
            foreach (int tip in d.BrokenTips)
            {
                ShrubSegment sg = d.Segments[tip];
                float end = sg.wind.y + sg.Length, r = sg.sideRadius1.w;
                var a = new List<int>(); var b = new List<int>();
                for (int v = 0; v < g0.Positions.Length; v++) if (!ShrubBarkGeometry.IsRingVertex(g0.Uv0[v]) && Seg(g0.Uv1[v]) == tip && g0.Uv0[v].y - end > 0.25f * r) a.Add(v);
                for (int v = 0; v < g1.Positions.Length; v++) if (!ShrubBarkGeometry.IsRingVertex(g1.Uv0[v]) && Seg(g1.Uv1[v]) == tip && g1.Uv0[v].y - end > 0.25f * r) b.Add(v);
                if (a.Count == 0 || a.Count != b.Count) return $"tip {tip}: {a.Count} LOD0 / {b.Count} LOD1 sliver vertices";
                foreach (var (ga, gb, la, lb) in new[] { (g0, g1, a, b), (g1, g0, b, a) })
                    foreach (int v in la)
                    {
                        float best = float.MaxValue;
                        foreach (int w in lb) if (Mathf.Abs(gb.Uv0[w].y - ga.Uv0[v].y) < 1e-5f) best = Mathf.Min(best, (gb.Positions[w] - ga.Positions[v]).magnitude / r);
                        worst = Mathf.Max(worst, best); tested++;
                    }
            }
            stats = $"{tested} sliver vertices on {d.BrokenTips.Length} cut ends, worst LOD0/LOD1 distance {worst:F3} end radii";
            if (tested == 0) return "nothing tested";
            return worst <= 0.3f ? null : "break ends differ between LODs: " + stats;
        }

        // >= 1 jin; no leaf volume, leaf or part on its subtree; every LOD0 bark vertex of those segments dry (UV1.w 1);
        // its parent carries the wound: some parent-axis ring vertex near the jin's attach in the callus lip.
        public static string JinBareAndPale(out string stats)
        {
            stats = null;
            ShrubData d = Hazel(Damaged());
            if (d.JinBranches < 1 || d.JinAxes.Length != d.JinBranches) return $"jins {d.JinBranches}, axes {d.JinAxes.Length}";
            bool[] dead = Subtree(d, d.JinAxes);
            foreach (ShrubLeafVolume vol in d.Volumes) if (dead[vol.attachSegment]) return "a leaf volume on jin segment " + vol.attachSegment;
            foreach (ShrubLeaf lf in d.Leaves) if (dead[(int)(lf.segmentT & 0xFFFFFu)]) return "a leaf on a jin";
            foreach (ShrubPart pt in d.Parts) if (dead[(int)(pt.segmentT & 0xFFFFFu)]) return "a part on a jin";
            ShrubBarkGeometry g = d.BarkGeometry;
            int verts = 0;
            for (int v = 0; v < g.Positions.Length; v++)
            {
                if (!dead[Seg(g.Uv1[v])]) continue;
                verts++;
                if (g.Uv1[v].w != 1f) return $"jin vertex {v} (segment {Seg(g.Uv1[v])}): UV1.w {g.Uv1[v].w}";
            }
            int lips = 0;
            foreach (int j in d.JinAxes)
            {
                ShrubSegment c = d.Segments[j];
                int pAxis = d.Segments[c.parent].axisStart;
                for (int v = 0; v < g.Positions.Length; v++)
                {
                    if (!ShrubBarkGeometry.IsRingVertex(g.Uv0[v]) || d.Segments[Seg(g.Uv1[v])].axisStart != pAxis) continue;
                    if (Mathf.Abs(g.Uv0[v].y - c.wind.y) > 4f * c.axisRadius0.w + 0.01f) continue;
                    if (g.Uv1[v].w >= ShrubDamage.CallusAt && g.Uv1[v].w < ShrubDamage.DryAt) lips++;
                }
            }
            stats = $"jins {d.JinBranches}, {verts} dry jin vertices, {lips} lip vertices on the parents";
            if (verts == 0) return "no jin bark: " + stats;
            return lips > 0 ? null : "no callus lip round the jin: " + stats;
        }

        // No cut end and no jin on level 0; the damaged build keeps >= 0.7 of the leaf volumes of the undamaged one.
        public static string TrunkAndFoliageKept(out string stats)
        {
            stats = null;
            ShrubData d = Hazel(Damaged()), off = Hazel(new ShrubBuildSettings());
            foreach (int i in d.BrokenTips) if (d.Segments[i].level == 0) return "a broken tip on level 0: " + i;
            foreach (int i in d.JinAxes) if (d.Segments[i].level == 0) return "a jin on level 0: " + i;
            float kept = d.Volumes.Length / (float)Mathf.Max(1, off.Volumes.Length);
            stats = $"volumes {d.Volumes.Length} / {off.Volumes.Length} ({100f * kept:F0} %), broken {d.BrokenBranches}, jins {d.JinBranches}";
            return kept >= 0.7f ? null : "too much foliage lost: " + stats;
        }

        // deadApexChance 1: a dead apex on the leader (level 0, not its first segment); no leaf volume on the apex or
        // above it; the leader's ring vertices 1.5 radii above the apex start dry (>= 0.5), those 2.5 radii below it bark
        // (0); the leader's tip is a dry point >= 2 end radii past its last ring.
        public static string DeadApexDry(out string stats)
        {
            stats = null;
            ShrubBuildSettings s = new ShrubBuildSettings { deadApexChance = 1f };
            ShrubData d = Hazel(s);
            int a = d.DeadApex;
            if (a < 0) return "no dead apex";
            ShrubSegment ap = d.Segments[a];
            if (ap.level != 0 || ap.parent < 0 || ap.axisStart == a) return $"apex {a}: level {ap.level}, parent {ap.parent}";
            bool[] dead = Subtree(d, new[] { a });
            foreach (ShrubLeafVolume vol in d.Volumes) if (dead[vol.attachSegment]) return "a leaf volume on the dead apex: " + vol.attachSegment;
            ShrubBarkGeometry g = d.BarkGeometry;
            float from = ap.wind.y, r = ap.axisRadius0.w; int up = 0, down = 0, tipV = -1, last = a;
            for (int i = 0; i < d.Segments.Length; i++) if (d.Segments[i].axisStart == ap.axisStart && i > last && dead[i]) last = i;
            for (int v = 0; v < g.Positions.Length; v++)
            {
                int si = Seg(g.Uv1[v]);
                if (d.Segments[si].axisStart != ap.axisStart) continue;
                if (!ShrubBarkGeometry.IsRingVertex(g.Uv0[v])) { if (si == last && g.Uv1[v].y == 1f) tipV = v; continue; }
                float al = g.Uv0[v].y;
                if (al > from + 1.5f * r) { up++; if (g.Uv1[v].w < ShrubDamage.DryAt) return $"vertex {v} {al - from:F3} m above the apex start: d {g.Uv1[v].w}"; }
                else if (al < from - 2.5f * r) { down++; if (g.Uv1[v].w != 0f) return $"vertex {v} {from - al:F3} m below the apex start: d {g.Uv1[v].w}"; }
            }
            if (tipV < 0) return "no tip cap on the leader";
            ShrubSegment ls = d.Segments[last];
            float point = (g.Uv0[tipV].y - (ls.wind.y + ls.Length)) / Mathf.Max(1e-6f, ls.sideRadius1.w);
            stats = $"apex at segment {a} ({from:F2} m along), {up} dry verts above, {down} bark verts below, tip point {point:F2} end radii, d {g.Uv1[tipV].w}";
            if (up == 0 || down == 0) return "nothing tested: " + stats;
            if (g.Uv1[tipV].w != 1f || point < 2f) return "the leader's tip is no dry point: " + stats;
            return null;
        }

        // Task 6 (tube dry share, ShrubTube.pad): undamaged, every strand's pad 0; with a dead apex and jins, every strand
        // segment inside a jin / the apex above its first segment (wholly dry wood) packs >= 0.9, every living one with no
        // dry ring vertex packs 0, and each packed share is its LOD0 ring vertices' dry share to 1/255.
        public static string TubesDry(out string stats)
        {
            stats = null;
            ShrubData off = Hazel(new ShrubBuildSettings());
            foreach (ShrubTube t in off.Tubes) if (t.pad != 0u) return "undamaged tree with a tube pad " + t.pad;
            ShrubBuildSettings s = Damaged();
            s.deadApexChance = 1f;
            ShrubData d = Hazel(s);
            int n = d.Segments.Length;
            var all = new int[n]; var dry = new int[n];
            ShrubBarkGeometry g = d.BarkGeometry;
            for (int v = 0; v < g.Positions.Length; v++)
            {
                if (!ShrubBarkGeometry.IsRingVertex(g.Uv0[v])) continue;
                int si = Seg(g.Uv1[v]); all[si]++;
                if (g.Uv1[v].w >= ShrubDamage.DryAt) dry[si]++;
            }
            var starts = new List<int>(d.JinAxes);
            bool[] dead = Subtree(d, starts.ToArray());
            bool[] apex = d.DeadApex >= 0 ? Subtree(d, new[] { d.DeadApex }) : new bool[n];
            int deadSegs = 0, liveSegs = 0;
            foreach (ShrubTube t in d.Tubes)
                for (int k = 0; k < t.Count; k++)
                {
                    int si = t.Segment(k);
                    float packed = ((t.pad >> (8 * k)) & 0xFFu) / 255f;
                    float want = all[si] > 0 ? (float)dry[si] / all[si] : 0f;
                    if (Mathf.Abs(packed - want) > 0.6f / 255f) return $"segment {si}: packed {packed:F4}, ring share {want:F4}";
                    bool wholly = dead[si] || (apex[si] && si != d.DeadApex);
                    if (wholly && all[si] > 0) { deadSegs++; if (packed < 0.9f) return $"dead segment {si} packs {packed:F3}"; }
                    if (!dead[si] && !apex[si] && dry[si] == 0) { liveSegs++; if (packed != 0f) return $"living segment {si} packs {packed:F3}"; }
                }
            for (int k = 0; k < 4; k++)
                foreach (ShrubTube t in d.Tubes) if (k >= t.Count && ((t.pad >> (8 * k)) & 0xFFu) != 0u) return "an unused strand slot packs a share";
            stats = $"apex {d.DeadApex}, jins {d.JinBranches}, wholly dead strand segments {deadSegs}, living {liveSegs}, tubes {d.Tubes.Length}";
            if (deadSegs == 0 || liveSegs == 0) return "nothing tested: " + stats;
            return null;
        }
    }
    // ---- end break checks ----

    // ---- oak checks (Task 8; mirrored offline) ----
    // The Oak_* test bodies: plain C# over ShrubData (no NUnit, no Editor, no Unity natives: Bounds.Contains is done by
    // hand), so the same text runs offline on the oak grammar + build settings. Each returns null or the failure.
    static class OakCheck
    {
        public const uint Seed = 13u;   // OakTree.asset variantSeeds[0]

        // Height within heightRange; grammar segments at levels 0-2 only (volume twigs 3-4); MaxLevel <= 4; not truncated;
        // the trunk's LOD0 ring nearest 1.3 m up (first stem, as the harness "trunk:" line) is not round (max/min > 1.15).
        public static string IsATree(ShrubData d, ShrubBuildSettings s, out string stats)
        {
            stats = $"H {d.Height:F2} m (range {s.heightRange.x}-{s.heightRange.y}), MaxLevel {d.MaxLevel}, grammar segments {d.GrammarSegmentCount} of {d.Segments.Length}";
            if (d.Truncated) return "rewriter truncated";
            if (!(d.Height >= s.heightRange.x - 1e-3f && d.Height <= s.heightRange.y + 1e-3f)) return "height out of range: " + stats;
            if (d.MaxLevel > 4) return "MaxLevel above 4: " + stats;
            // segments are ordered parents first, grammar and volume twigs interleaved; volume twigs are level >= 3 by
            // construction, so "every grammar segment at level <= 2" = exactly GrammarSegmentCount segments at level <= 2
            int low = 0;
            foreach (var x in d.Segments) if (x.level <= 2) low++;
            if (low != d.GrammarSegmentCount) return $"{d.GrammarSegmentCount - low} grammar segment(s) above level 2: " + stats;
            ShrubBarkGeometry g = d.BarkGeometry;
            float y0 = d.Segments[0].Pivot.y, best = float.MaxValue, ratio = 0f;
            int n = g.Positions.Length;
            for (int i = 0; i < n;)
            {
                if (!ShrubBarkGeometry.IsRingVertex(g.Uv0[i])) { i++; continue; }
                int j = i + 1;
                while (j < n && (Vector3)g.Uv1[j] == (Vector3)g.Uv1[i] && g.Uv0[j].y == g.Uv0[i].y && ShrubBarkGeometry.IsRingVertex(g.Uv0[j])) j++;
                int sides = j - i - 1, sg = (int)(g.Uv1[i].x + 0.5f);
                if (sides >= 3 && g.Uv1[i].z == 0f && d.Segments[sg].axisStart == 0)
                {
                    Vector3 c = Vector3.zero;
                    for (int k = 0; k < sides; k++) c += g.Positions[i + k];
                    c /= sides;
                    float mx = 0f, mn = float.MaxValue;
                    for (int k = 0; k < sides; k++) { float r = (g.Positions[i + k] - c).magnitude; mx = Mathf.Max(mx, r); mn = Mathf.Min(mn, r); }
                    float e = Mathf.Abs(c.y - (y0 + 1.3f));
                    if (e < best) { best = e; ratio = mx / Mathf.Max(1e-9f, mn); }
                }
                i = j;
            }
            stats += $", trunk ring max/min at 1.3 m {ratio:F2}";
            if (best == float.MaxValue) return "no trunk rings: " + stats;
            if (!(ratio > 1.15f)) return "trunk round at 1.3 m: " + stats;
            return null;
        }

        // ShrubWindModel at 4-9 m/s gusts (as ShrubWindTests.Wind_HierarchyAmplitudeRises): rms tip angle of the axis tips
        // (segments with no same-level continuation), level 0 < level 1 < level 3+ (volume twigs).
        public static string TrunkStifferThanLimbs(ShrubData d, out string stats)
        {
            var st = ShrubWindModel.CreateState(d);
            const float dt = 1f / 60f;
            ShrubWindModel.Step(d, st, p => Vector4.zero, dt, 0f, true);
            int n = d.Segments.Length;
            var tip = new bool[n];
            for (int i = 0; i < n; i++) tip[i] = true;
            foreach (var x in d.Segments)
                if (x.parent >= 0 && x.wind.w >= 1f && d.Segments[x.parent].level == x.level) tip[x.parent] = false;
            var sum = new double[3];
            var cnt = new int[3];
            for (int k = 0; k < 720; k++)
            {
                float t = k * dt, gust = 0.5f + 0.5f * Mathf.Sin(1.7f * t);
                ShrubWindModel.Step(d, st, p => new Vector4(4f + 5f * gust, 0f, 1.5f * Mathf.Sin(0.9f * t), gust), dt, t, false);
                if (k < 120) continue;
                for (int i = 0; i < n; i++)
                {
                    if (!tip[i]) continue;
                    int lv = d.Segments[i].level;
                    int c = lv == 0 ? 0 : lv == 1 ? 1 : lv >= 3 ? 2 : -1;
                    if (c < 0) continue;
                    float a = ShrubWindModel.QAngle(st.frames[i].q1);
                    sum[c] += a * a;
                    cnt[c]++;
                }
            }
            stats = "no tips";
            if (!(cnt[0] > 0 && cnt[1] > 0 && cnt[2] > 0)) return "level 0, 1 and 3+ tips present: " + string.Join("/", cnt);
            double l0 = System.Math.Sqrt(sum[0] / cnt[0]), l1 = System.Math.Sqrt(sum[1] / cnt[1]), l3 = System.Math.Sqrt(sum[2] / cnt[2]);
            stats = $"rms tip angle level 0 {l0:F3} rad, level 1 {l1:F3}, level 3+ {l3:F3}";
            if (!(l0 < l1)) return "trunk tips move as much as limb tips: " + stats;
            if (!(l1 < l3)) return "limb tips move as much as the volume twigs: " + stats;
            return null;
        }

        // As ShrubBuildTests.Bramble_InstanceBoundsHoldWindPose on the oak (no ground clamp: trees have no tipClearance):
        // every segment's start, middle and end, and every leaf (moved petiole base + petiole + blade), stays inside
        // ShrubSystemCpu.InstanceBounds at rest and after 3 s of 30 m/s.
        public static string InstanceBoundsHoldWindPose(ShrubData d)
        {
            var p = ShrubSystemCpu.Pack(new[] { d });
            var pos = new Vector3(2f, 0.5f, 1f);
            Quaternion rot = ShrubGround.TiltTo(new Vector3(-0.2f, 1f, 0.1f).normalized);
            Bounds b = ShrubSystemCpu.InstanceBounds(p.variants[0], pos, rot, 1f);
            Vector3 lo = b.center - b.extents, hi = b.center + b.extents;
            var st = ShrubWindModel.CreateState(d);
            const float dt = 1f / 60f;
            ShrubWindModel.Step(d, st, x => Vector4.zero, dt, 0f, true);
            for (int pass = 0; pass < 2; pass++)
            {
                if (pass == 1)
                    for (int k = 0; k < 180; k++)
                        ShrubWindModel.Step(d, st, x => new Vector4(30f, 0f, 0f, 1f), dt, k * dt, false);
                for (int i = 0; i < d.Segments.Length; i++)
                    foreach (float t in new[] { 0f, 0.5f, 1f })
                    {
                        Vector3 w = pos + ShrubGround.Rotate(rot, ShrubWindModel.LinePoint(d, st, i, t));
                        if (w.x < lo.x - 1e-4f || w.y < lo.y - 1e-4f || w.z < lo.z - 1e-4f || w.x > hi.x + 1e-4f || w.y > hi.y + 1e-4f || w.z > hi.z + 1e-4f)
                            return (pass == 1 ? "30 m/s: " : "rest: ") + "segment " + i + " t " + t + " at " + w + " outside " + lo + " .. " + hi;
                    }
                // every leaf: its moved petiole base + its reach (petiole + blade) on every axis
                for (int li = 0; li < d.Leaves.Length; li++)
                {
                    ShrubLeaf l = d.Leaves[li];
                    Vector3 w = pos + ShrubGround.Rotate(rot, ShrubWindModel.LeafBase(d, st, l));
                    float r = l.PetioleLength + l.BladeLength;
                    if (w.x - r < lo.x - 1e-4f || w.y - r < lo.y - 1e-4f || w.z - r < lo.z - 1e-4f || w.x + r > hi.x + 1e-4f || w.y + r > hi.y + 1e-4f || w.z + r > hi.z + 1e-4f)
                        return (pass == 1 ? "30 m/s: " : "rest: ") + "leaf " + li + " at " + w + " (reach " + r + ") outside " + lo + " .. " + hi;
                }
            }
            return null;
        }

        // Look round 1 ("the oak branches sometimes become thicker further from the trunk"). Skeleton: along every grammar
        // axis (levels 0-2) no node is more than SkelTaperTol x the thinnest node before it, and a lateral starts no
        // thicker than its parent where it leaves. Mesh: the LOD0 ring radius (mean distance to the ring centre) along every
        // grammar axis at least MinAxisRadius thick, from 2.5 start radii on (past the collar), smoothed over +-1 local
        // radius (lumps and knots are not taper), never exceeds MeshTaperTol x the thinnest point before it.
        public const float SkelTaperTol = 1.12f, MeshTaperTol = 1.25f, MinAxisRadius = 0.03f;
        public static string Taper(ShrubData d, out string stats)
        {
            ShrubSegment[] sg = d.Segments;
            int n = Mathf.Min(d.GrammarSegmentCount, sg.Length);
            float worstSkel = 1f, worstChild = 0f, worstMesh = 1f; int axes = 0, meshAxes = 0; string fail = null;
            var chains = new Dictionary<int, List<int>>();
            for (int i = 0; i < n; i++)
            {
                if (sg[i].level > 2) continue;
                if (!chains.TryGetValue(sg[i].axisStart, out var c)) chains[sg[i].axisStart] = c = new List<int>();
                c.Add(i);
            }
            foreach (var kv in chains)
            {
                List<int> c = kv.Value; axes++;
                float m = sg[c[0]].axisRadius0.w, g = 1f;
                foreach (int i in c) { float r = sg[i].sideRadius1.w; g = Mathf.Max(g, r / Mathf.Max(1e-6f, m)); m = Mathf.Min(m, r); }
                worstSkel = Mathf.Max(worstSkel, g);
                if (g > SkelTaperTol && fail == null) fail = $"axis {kv.Key} (level {sg[kv.Key].level}) grows x{g:F2} along its skeleton";
                int p = sg[kv.Key].parent;
                if (p >= 0)
                {
                    float rp = Mathf.Lerp(sg[p].axisRadius0.w, sg[p].sideRadius1.w, Mathf.Clamp01(sg[kv.Key].wind.w));
                    float ratio = sg[kv.Key].axisRadius0.w / Mathf.Max(1e-6f, rp);
                    worstChild = Mathf.Max(worstChild, ratio);
                    if (ratio > 1f && fail == null) fail = $"axis {kv.Key} starts x{ratio:F2} its parent's radius";
                }
            }
            foreach (var kv in RingProfiles(d.BarkGeometry, sg))
            {
                int a = kv.Key;
                if (!chains.ContainsKey(a) || sg[a].axisRadius0.w < MinAxisRadius) continue;
                List<Vector2> v = kv.Value;   // (along, radius), sorted
                if (v.Count < 4) continue;
                float start = v[0].x + 2.5f * v[0].y;
                var sm = new List<float>();
                for (int i = 0; i < v.Count; i++)
                {
                    if (v[i].x <= start) continue;
                    float sum = 0f; int k = 0;
                    foreach (Vector2 q in v) if (Mathf.Abs(q.x - v[i].x) <= v[i].y) { sum += q.y; k++; }
                    sm.Add(sum / k);
                }
                if (sm.Count < 3) continue;
                meshAxes++;
                float mn = sm[0], g = 1f;
                for (int i = 1; i < sm.Count; i++) { g = Mathf.Max(g, sm[i] / Mathf.Max(1e-6f, mn)); mn = Mathf.Min(mn, sm[i]); }
                worstMesh = Mathf.Max(worstMesh, g);
                if (g > MeshTaperTol && fail == null) fail = $"axis {a} (level {sg[a].level}) mesh grows x{g:F2} away from its base";
            }
            stats = $"skeleton axes {axes}: worst growth x{worstSkel:F3} (tol {SkelTaperTol}), child / parent at the base {worstChild:F2} | mesh axes {meshAxes}: worst smoothed growth x{worstMesh:F3} (tol {MeshTaperTol})";
            return fail;
        }

        // LOD0 ring runs (UV0.y, UV1.x, UV1.y equal; the seam vertex dropped) grouped by axis: (along, mean radius about
        // the ring centre), sorted along
        public static Dictionary<int, List<Vector2>> RingProfiles(ShrubBarkGeometry g, ShrubSegment[] sg)
        {
            var o = new Dictionary<int, List<Vector2>>();
            int n = g.Positions.Length;
            for (int i = 0; i < n;)
            {
                if (!ShrubBarkGeometry.IsRingVertex(g.Uv0[i])) { i++; continue; }
                int j = i + 1;
                while (j < n && ShrubBarkGeometry.IsRingVertex(g.Uv0[j]) && g.Uv0[j].y == g.Uv0[i].y && g.Uv1[j].x == g.Uv1[i].x && g.Uv1[j].y == g.Uv1[i].y) j++;
                if (j - i >= 4)
                {
                    Vector3 c = Vector3.zero;
                    for (int k = i; k < j - 1; k++) c += g.Positions[k];
                    c /= j - 1 - i;
                    float r = 0f;
                    for (int k = i; k < j - 1; k++) r += (g.Positions[k] - c).magnitude;
                    int a = sg[(int)(g.Uv1[i].x + 0.5f)].axisStart;
                    if (!o.TryGetValue(a, out var l)) o[a] = l = new List<Vector2>();
                    l.Add(new Vector2(g.Uv0[i].y, r / (j - 1 - i)));
                }
                i = j;
            }
            foreach (var l in o.Values) l.Sort((x, y) => x.x.CompareTo(y.x));
            return o;
        }
    }
    // ---- end oak checks ----

    // ---- pine checks (Task 9; mirrored offline) ----
    // The Pine_* / Grove_* test bodies: plain C# over ShrubData (no NUnit, no Editor, no Unity natives). Each returns null
    // or the failure. H = d.Height (top of the bark or of a volume); the trunk = the root segment, then at every node the
    // level-0 child with the deepest level-0 descendant chain (so split strands or a level-0 fork never make the "top" a
    // side strand's end); its base the root segment's pivot, its top the end of the chain's last segment.
    static class PineCheck
    {
        static List<int> Trunk(ShrubData d)
        {
            var t = new List<int>();
            int n = d.Segments.Length, root = -1;
            for (int i = 0; i < n && root < 0; i++) if (d.Segments[i].level == 0 && d.Segments[i].parent < 0) root = i;
            if (root < 0) return t;
            var depth = new int[n];       // longest level-0 chain below and including i (segments are parents first)
            var best = new int[n];        // its next segment, -1 at a tip
            for (int i = 0; i < n; i++) best[i] = -1;
            for (int i = n - 1; i >= 0; i--)
            {
                if (d.Segments[i].level != 0) continue;
                depth[i] += 1;
                int q = d.Segments[i].parent;
                if (q >= 0 && d.Segments[q].level == 0 && depth[i] > depth[q]) { depth[q] = depth[i]; best[q] = i; }
            }
            for (int i = root; i >= 0; i = best[i]) t.Add(i);
            return t;
        }

        static float Horiz(Vector3 a, Vector3 b) => new Vector2(a.x - b.x, a.z - b.z).magnitude;

        // every level-0 segment axis within 4 deg of +Y; the trunk top within 0.03 H of the base x/z
        public static string FormalStraight(ShrubData d)
        {
            List<int> t = Trunk(d);
            if (t.Count == 0) return "no trunk";
            float worst = 0f;
            foreach (int i in t) worst = Mathf.Max(worst, Mathf.Acos(Mathf.Clamp(d.Segments[i].Axis.normalized.y, -1f, 1f)) * Mathf.Rad2Deg);
            Vector3 b = d.Segments[t[0]].Pivot, top = d.Segments[t[t.Count - 1]].End;
            float off = Horiz(top, b), H = d.Height;
            string st = $"worst level-0 axis {worst:F2} deg off +Y, top offset {off:F3} m = {off / H:F3} H (H {H:F2})";
            if (!(worst <= 4f)) return "trunk not straight: " + st;
            if (!(off <= 0.03f * H)) return "trunk top off the base: " + st;
            return null;
        }

        // the trunk top offset from the base >= tan(minDeg) x H
        public static string Leans(ShrubData d, float minDeg)
        {
            List<int> t = Trunk(d);
            if (t.Count == 0) return "no trunk";
            float off = Horiz(d.Segments[t[t.Count - 1]].End, d.Segments[t[0]].Pivot), H = d.Height;
            float need = Mathf.Tan(minDeg * Mathf.Deg2Rad) * H;
            return off >= need ? null : $"top offset {off:F2} m < tan({minDeg}) H = {need:F2} m (H {H:F2})";
        }

        // >= 75 % of the level-1 axis directions (axis start -> axis end, x z) within 70 deg of their mean
        public static string BranchesOneSide(ShrubData d)
        {
            var dirs = new List<Vector2>();
            for (int s = 0; s < d.Segments.Length; s++)
            {
                if (d.Segments[s].level != 1 || d.Segments[s].axisStart != s) continue;
                int last = s;
                for (int j = s + 1; j < d.Segments.Length; j++) if (d.Segments[j].axisStart == s) last = j;
                Vector3 c = d.Segments[last].End - d.Segments[s].Pivot;
                var h = new Vector2(c.x, c.z);
                if (h.magnitude > 1e-4f) dirs.Add(h.normalized);
            }
            if (dirs.Count < 4) return "fewer than 4 level-1 axes: " + dirs.Count;
            Vector2 mean = Vector2.zero;
            foreach (Vector2 v in dirs) mean += v;
            if (mean.magnitude < 1e-4f) return "level-1 directions cancel out";
            mean.Normalize();
            int within = 0;
            float cos70 = Mathf.Cos(70f * Mathf.Deg2Rad);
            foreach (Vector2 v in dirs) if (Vector2.Dot(v, mean) >= cos70) within++;
            float share = within / (float)dirs.Count;
            return share >= 0.75f ? null : $"only {within} of {dirs.Count} level-1 axes ({share:P0}) within 70 deg of their mean";
        }

        // no volume centre below 0.6 H; 2..20 volumes (fix round 1: a real living crown of pads, deliberately up from 12)
        public static string LiteratiBareBelow(ShrubData d)
        {
            float H = d.Height, low = float.MaxValue;
            foreach (ShrubLeafVolume v in d.Volumes) low = Mathf.Min(low, v.Centre.y);
            string st = $"volumes {d.Volumes.Length}, lowest centre {low:F2} m = {low / H:F2} H (H {H:F2})";
            if (d.Volumes.Length < 2 || d.Volumes.Length > 20) return "volume count out of 2..20: " + st;
            if (!(low >= 0.6f * H)) return "foliage below 0.6 H: " + st;
            return null;
        }

        // the trunk top within 0.15 H of the base x/z, some trunk node >= 0.08 H off it
        public static string ApexOverBase(ShrubData d)
        {
            List<int> t = Trunk(d);
            if (t.Count == 0) return "no trunk";
            Vector3 b = d.Segments[t[0]].Pivot;
            float H = d.Height, top = Horiz(d.Segments[t[t.Count - 1]].End, b), far = 0f;
            foreach (int i in t) far = Mathf.Max(far, Horiz(d.Segments[i].End, b));
            string st = $"top offset {top / H:F3} H, farthest trunk node {far / H:F3} H (H {H:F2})";
            if (!(top <= 0.15f * H)) return "apex not over the base: " + st;
            if (!(far >= 0.08f * H)) return "trunk not curved: " + st;
            return null;
        }

        // Look round 1: whorls. The trunk's limbs (level-1 axes leaving the trunk at >= 0.25 of its radius there; stubs are
        // thinner) grouped into whorls (starts within WhorlGap m of the previous one). Irregular: the limb counts are not
        // all equal, the whorl spacing varies (coefficient of variation >= minCv) and at least one whorl spreads its limbs
        // up the trunk (first to last > 0).
        public const float WhorlGap = 0.35f;
        public static List<List<float>> Whorls(ShrubData d)
        {
            ShrubSegment[] sg = d.Segments;
            var trunk = new HashSet<int>(Trunk(d));
            var al = new List<float>();
            for (int i = 0; i < sg.Length; i++)
            {
                if (sg[i].level != 1 || sg[i].axisStart != i || !trunk.Contains(sg[i].parent)) continue;
                int p = sg[i].parent;
                float rp = Mathf.Lerp(sg[p].axisRadius0.w, sg[p].sideRadius1.w, Mathf.Clamp01(sg[i].wind.w));
                if (sg[i].axisRadius0.w >= 0.25f * rp) al.Add(sg[i].wind.y);
            }
            al.Sort();
            var w = new List<List<float>>();
            foreach (float a in al)
                if (w.Count > 0 && a - w[w.Count - 1][w[w.Count - 1].Count - 1] < WhorlGap) w[w.Count - 1].Add(a); else w.Add(new List<float> { a });
            return w;
        }

        public static string WhorlsIrregular(ShrubData d, float minCv, out string stats)
        {
            List<List<float>> w = Whorls(d);
            stats = "whorls " + w.Count;
            if (w.Count < 3) return "fewer than 3 whorls: " + w.Count;
            bool countsVary = false, spread = false;
            var gaps = new List<float>();
            for (int i = 0; i < w.Count; i++)
            {
                countsVary |= w[i].Count != w[0].Count;
                spread |= w[i][w[i].Count - 1] - w[i][0] > 1e-3f;
                if (i > 0) gaps.Add(w[i][0] - w[i - 1][0]);
            }
            float mean = 0f; foreach (float g in gaps) mean += g; mean /= gaps.Count;
            float var = 0f; foreach (float g in gaps) var += (g - mean) * (g - mean); var /= gaps.Count;
            float cv = Mathf.Sqrt(var) / Mathf.Max(1e-6f, mean);
            var cs = new System.Text.StringBuilder(); foreach (var x in w) cs.Append(x.Count).Append(' ');
            stats = $"whorls {w.Count}, limbs per whorl {cs}| spacing mean {mean:F2} m CV {cv:F2} | spread {(spread ? "yes" : "no")}";
            if (!countsVary) return "every whorl has the same limb count: " + stats;
            if (!(cv >= minCv)) return "whorl spacing too even: " + stats;
            if (!spread) return "no whorl spreads its limbs up the trunk: " + stats;
            return null;
        }

        // the trunk's LOD0 ring radius within 0.3 m of each whorl, against the trend fitted 0.6..1.2 m either side: the
        // mean over whorls <= meanTol and the worst <= maxTol (a subtle branch collar, not a lump)
        public static string NoWhorlLumps(ShrubData d, float meanTol, float maxTol, out string stats)
        {
            List<int> t = Trunk(d);
            if (t.Count == 0) { stats = ""; return "no trunk"; }
            var prof = OakCheck.RingProfiles(d.BarkGeometry, d.Segments);
            if (!prof.TryGetValue(d.Segments[t[0]].axisStart, out var v)) { stats = ""; return "no trunk rings"; }
            float sum = 0f, worst = 0f; int k = 0;
            foreach (List<float> wh in Whorls(d))
            {
                float a = wh[0];
                float sx = 0, sy = 0, sxx = 0, sxy = 0; int m = 0;
                float peak = 0f, peakAt = a;
                foreach (Vector2 q in v)
                {
                    float dd = Mathf.Abs(q.x - a);
                    if (dd < 0.3f && q.y > peak) { peak = q.y; peakAt = q.x; }
                    if (dd > 0.6f && dd < 1.2f) { sx += q.x; sy += q.y; sxx += q.x * q.x; sxy += q.x * q.y; m++; }
                }
                if (peak <= 0f || m < 2) continue;
                float den = m * sxx - sx * sx;
                float slope = Mathf.Abs(den) > 1e-9f ? (m * sxy - sx * sy) / den : 0f, icpt = (sy - slope * sx) / m;
                float l = peak / Mathf.Max(1e-6f, icpt + slope * peakAt);
                sum += l; worst = Mathf.Max(worst, l); k++;
            }
            if (k == 0) { stats = "no whorl measured"; return stats; }
            stats = $"whorls {k}: lump mean x{sum / k:F3} worst x{worst:F3} (tol {meanTol} / {maxTol})";
            if (!(sum / k <= meanTol) || !(worst <= maxTol)) return "lumps at the whorls: " + stats;
            return null;
        }

        // the ancient pine: a massive bole (height : base diameter <= maxRatio) with dead wood (shari and a jin, a broken
        // limb or a dead top) and a living crown (>= minVolumes pads)
        public static string Ancient(ShrubData d, float maxRatio, int minVolumes, out string stats)
        {
            List<int> t = Trunk(d);
            if (t.Count == 0) { stats = ""; return "no trunk"; }
            float D = 2f * d.Segments[t[0]].axisRadius0.w, ratio = d.Height / Mathf.Max(1e-6f, D);
            stats = $"H {d.Height:F2} m, base diameter {D:F2} m, H / D {ratio:F2} | shari {d.ShariStrips} jin {d.JinBranches} broken {d.BrokenBranches} dead top {(d.DeadApex >= 0 ? "yes" : "no")} | pads {d.Volumes.Length}";
            if (!(ratio <= maxRatio)) return "bole not massive: " + stats;
            if (d.ShariStrips == 0 || d.JinBranches + d.BrokenBranches + (d.DeadApex >= 0 ? 1 : 0) == 0) return "not enough dead wood: " + stats;
            if (d.Volumes.Length < minVolumes) return "crown too bare: " + stats;
            return null;
        }

        public struct Damage { public string name; public int shari, broken, jin; public bool deadApex; }

        public static Damage DamageOf(ShrubData d, string name) => new Damage
        {
            name = name, shari = d.ShariStrips, broken = d.BrokenBranches, jin = d.JinBranches, deadApex = d.DeadApex >= 0,
        };

        // at least one tree with shari, one broken, one jin and one with none (no dead apex either)
        public static string EveryDamageKind(List<Damage> trees)
        {
            bool shari = false, broken = false, jin = false, none = false;
            var sb = new System.Text.StringBuilder();
            foreach (Damage t in trees)
            {
                shari |= t.shari > 0; broken |= t.broken > 0; jin |= t.jin > 0;
                none |= t.shari == 0 && t.broken == 0 && t.jin == 0 && !t.deadApex;
                sb.Append($"{t.name}: shari {t.shari} broken {t.broken} jin {t.jin} apex {(t.deadApex ? 1 : 0)}; ");
            }
            if (shari && broken && jin && none) return null;
            return $"missing{(shari ? "" : " shari")}{(broken ? "" : " broken")}{(jin ? "" : " jin")}{(none ? "" : " undamaged")}: {sb}";
        }
    }
    // ---- end pine checks ----
    // ---- olive checks (Task 13; plain C#, mirrored offline) ----
    static class OliveCheck
    {
        public const float MaxGrowth = 1.8f;   // a stem ring's widest radius at most this x today's widest

        static float StemRMax(ShrubData d)
        {
            ShrubBarkGeometry g = d.BarkGeometry; float mx = 0f; int n = g.Positions.Length;
            for (int i = 0; i < n;)
            {
                if (!ShrubBarkGeometry.IsRingVertex(g.Uv0[i])) { i++; continue; }
                int j = i + 1;
                while (j < n && ShrubBarkGeometry.IsRingVertex(g.Uv0[j]) && g.Uv0[j].y == g.Uv0[i].y && g.Uv1[j].x == g.Uv1[i].x && g.Uv1[j].y == g.Uv1[i].y) j++;
                int sides = j - i - 1;
                if (sides >= 3 && g.Uv1[i].z == 0f)
                {
                    Vector3 c = Vector3.zero;
                    for (int k = 0; k < sides; k++) c += g.Positions[i + k];
                    c /= sides;
                    for (int k = 0; k < sides; k++) mx = Mathf.Max(mx, (g.Positions[i + k] - c).magnitude);
                }
                i = j;
            }
            return mx;
        }

        static string NaN(ShrubBarkGeometry g, string what)
        {
            for (int i = 0; i < g.Positions.Length; i++)
            {
                Vector3 p = g.Positions[i], m = g.Normals[i];
                if (float.IsNaN(p.x + p.y + p.z) || float.IsInfinity(p.x + p.y + p.z) || float.IsNaN(m.x + m.y + m.z)) return $"{what} vertex {i} NaN";
            }
            return null;
        }

        // no NaN in any LOD, the stem no wider than MaxGrowth x today's, and (prune bosses, cavities) dry wood marked
        public static string Sane(ShrubData on, ShrubData today, bool dry)
        {
            string e = NaN(on.BarkGeometry, "LOD0") ?? NaN(on.BarkLodGeometry[0], "LOD1") ?? NaN(on.BarkLodGeometry[1], "LOD2");
            if (e != null) return e;
            float a = StemRMax(on), b = StemRMax(today);
            if (!(a <= MaxGrowth * b)) return $"stem ring radius {a:F3} > {MaxGrowth} x today's {b:F3}";
            if (dry)
            {
                int marked = 0;
                foreach (Vector4 u in on.BarkGeometry.Uv1) if (u.w >= 0.5f) marked++;
                if (marked == 0) return "no dry wood marked (uv1.w >= 0.5)";
            }
            return null;
        }

        // the stem's base radius and the tree's bark volume proxy (sum of r^2 x length): the old tree at least 3x / 8x the young
        public static string AgeRange(ShrubData young, ShrubData old)
        {
            float ry = BaseRadius(young), ro = BaseRadius(old), vy = Wood(young), vo = Wood(old);
            if (!(ry > 0f && ro >= 3f * ry)) return $"base radius young {ry:F3} old {ro:F3} (old < 3 x young)";
            if (!(vo >= 8f * vy)) return $"wood young {vy:F3} old {vo:F3} (old < 8 x young)";
            if (!(ry <= 0.12f)) return $"young base radius {ry:F3} > 0.12 m (not slim)";
            return null;
        }

        static float BaseRadius(ShrubData d)
        {
            float r = 0f;
            foreach (ShrubSegment s in d.Segments) if (s.level == 0 && s.axisStart == 0) { r = Mathf.Max(r, s.axisRadius0.w); }
            return r;
        }

        static float Wood(ShrubData d)
        {
            float v = 0f;
            foreach (ShrubSegment s in d.Segments)
            {
                float L = s.pivotLength.w, r = 0.5f * (s.axisRadius0.w + s.sideRadius1.w);
                v += r * r * L;
            }
            return v;
        }
    }
}

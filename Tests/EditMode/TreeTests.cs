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
}

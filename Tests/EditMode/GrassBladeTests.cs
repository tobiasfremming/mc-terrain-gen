using NUnit.Framework;
using UnityEngine;

namespace TerrainGen.Tests
{
    // Task 3 (grass-ghost): the Bezier blade. GrassBladeCpu mirrors GrassBlade.hlsl / GrassBezier.
    // Written offline: UNRUN in Unity so far.
    public class GrassBladeTests
    {
        static GrassBladeCpu.Params Blade(float tilt, float bend, float sideCurve)
        {
            return new GrassBladeCpu.Params
            {
                root = new Vector3(3.5f, 1.25f, -7f),
                up = Vector3.up,
                facingDir = Vector3.forward,
                tiltDir = Vector3.forward,
                sideDir = Vector3.right,
                height = 0.6f,
                tilt = tilt,
                bend = bend,
                sideCurve = sideCurve,
            };
        }

        [Test]
        public void Bezier_EndpointsAreRootAndTip()
        {
            var b = Blade(0.4f, 0.6f, 0.5f);
            var wind = new Vector3(0.7f, 0f, 0.2f);
            GrassBladeCpu.ControlPoints(b, wind, 0.03f, out var p0, out var p1, out var p2, out var p3);
            GrassBladeCpu.Bezier(p0, p1, p2, p3, 0f, out var root, out var t0);
            GrassBladeCpu.Bezier(p0, p1, p2, p3, 1f, out var tip, out var t1);
            Assert.Less((root - b.root).magnitude, 1e-6f, "t = 0 is the root");
            Assert.Less((tip - p3).magnitude, 1e-6f, "t = 1 is the tip control point");
            Assert.Less((t0 - 3f * (p1 - p0)).magnitude, 1e-5f, "tangent at the root");
            Assert.Less((t1 - 3f * (p3 - p2)).magnitude, 1e-5f, "tangent at the tip");
        }

        [Test]
        public void ArcLength_NearHeight_WhenBent()
        {
            // tilt 0.8 rad, wind 1.5 blade heights, seed-free: a strongly bent blade keeps its length (15 samples).
            var b = Blade(0.8f, 0.5f, 0f);
            foreach (var wind in new[] { new Vector3(0f, 0f, 1.5f), new Vector3(1.5f, 0f, 0f), new Vector3(0f, 0f, -1.5f) })
            {
                float len = GrassBladeCpu.PolylineLength(b, wind, 0f, 15);
                Assert.AreEqual(b.height, len, b.height * 0.08f, "arc length with wind " + wind);
            }
        }

        [Test]
        public void NoWind_UprightBladeHeightIsH()
        {
            var b = Blade(0f, 0.5f, 0f);
            var tip = GrassBladeCpu.Evaluate(b, Vector3.zero, 0f, 1f);
            Assert.AreEqual(b.height, tip.y - b.root.y, 1e-4f, "tip height");
            Assert.Less(new Vector2(tip.x - b.root.x, tip.z - b.root.z).magnitude, 1e-4f, "tip straight above the root");
        }

        // Task 6: at the switch distance the morphed 7-segment blade is exactly the 3-segment one (no pop).
        [Test]
        public void Lod_MorphMatchesLowAtSwitch()
        {
            const float highLod = 14f, morphRange = 4f;
            var b = Blade(0.5f, 0.7f, 0.6f);
            var wind = new Vector3(0.6f, 0f, 0.3f);
            // mid-wind, inside a gust: the bob, the flutter and its twist all move the vertices
            var sw = GrassBladeCpu.Sway.Default(12.3f, 0.37f, 0.81f, 0.5f, 0.7f);
            float halfWidth = 0.025f;
            float morph = GrassBladeCpu.LodMorph(highLod, highLod, morphRange);
            Assert.AreEqual(1f, morph, 0f, "fully morphed at highLodDistance");
            for (int row = 0; row <= GrassBladeCpu.HighSegments; row++)
            {
                float t = GrassBladeCpu.RowT(row, GrassBladeCpu.HighSegments, GrassBladeCpu.DefaultTipBias);
                foreach (float side in row == GrassBladeCpu.HighSegments ? new[] { 0f } : new[] { -1f, 1f })
                {
                    var high = GrassBladeCpu.HighVertex(b, wind, sw, halfWidth, row, side, morph);
                    var low = GrassBladeCpu.LowPolyline(b, wind, sw, halfWidth, t, side);
                    Assert.Less((high - low).magnitude, 1e-3f, $"row {row} side {side}");
                }
            }
            // and the morph has not started at highLodDistance - morphRange
            Assert.AreEqual(0f, GrassBladeCpu.LodMorph(highLod - morphRange, highLod, morphRange), 0f, "unmorphed at the band's start");
        }

        // Look pass 1 Task 6 (Task 4 review): the sway clock is the wind time wrapped by SwayPeriod, and the bob/flutter
        // frequencies are snapped to whole cycles per period, so a wrapped clock gives the same sway as the true one,
        // even after days (a raw float clock would be 8 ms coarse there). One seed of hashes.
        [Test]
        public void Sway_TimeWrapIsSeamless()
        {
            Assert.AreEqual(1.5f, WindField.WrapSwayTime(WindField.SwayPeriod * 1000.0 + 1.5), 1e-6f, "wrap");
            Assert.AreEqual((float)WindField.SwayPeriod, GrassBladeCpu.SwayPeriod, 0f, "one period");
            var rng = new System.Random(20261222);
            for (int k = 0; k < 16; k++)
            {
                float hb = (float)rng.NextDouble(), hf = (float)rng.NextDouble();
                // one period later is the same sway (the wrap is seamless)
                foreach (float time in new[] { 0.37f, 13.1f, 200f })
                {
                    float later = time + GrassBladeCpu.SwayPeriod;
                    Assert.AreEqual(GrassBladeCpu.Bob(time, hb, 0.6f, 0.5f, 2.2f, 0.02f, 0.06f),
                                    GrassBladeCpu.Bob(later, hb, 0.6f, 0.5f, 2.2f, 0.02f, 0.06f), 5e-4f, "bob, t " + time);
                    Assert.AreEqual(GrassBladeCpu.Flutter(time, hf, 0.7f, 4.5f, 0.015f, 0.05f),
                                    GrassBladeCpu.Flutter(later, hf, 0.7f, 4.5f, 0.015f, 0.05f), 5e-4f, "flutter, t " + time);
                }
                // three days in: the wrapped clock matches a double-precision reference of the true time
                double tTrue = 3.0 * 86400.0 + 0.123 + k;
                double hz = GrassBladeCpu.SwayHz(4.5f * (1f + GrassBladeCpu.FlutterHzVar * (2f * hf - 1f)));
                double cycles = hz * tTrue; cycles -= System.Math.Floor(cycles);
                double reference = System.Math.Sin(2.0 * System.Math.PI * cycles + hf * 6.2831853) * (0.015 + 0.05 * 0.7);
                float wrapped = GrassBladeCpu.Flutter(WindField.WrapSwayTime(tTrue), hf, 0.7f, 4.5f, 0.015f, 0.05f);
                Assert.AreEqual(reference, wrapped, 5e-4, "three days in, hash " + hf);
            }
        }

        // Look pass 1 Task 4 (Review Focus 1): the lean comes from the absolute wind speed, so calm air leaves the blades
        // within their static tilt and only strong wind lays them over. 2 m/s: < 0.1 rad extra; 12 m/s: > 0.7 rad. The
        // tip push tan(lean) turns an upright blade's chord by exactly the lean (GrassControlPoints' mapping).
        [Test]
        public void Lean_CalmIsSmall_StrongIsLarge()
        {
            const float maxDeg = 65f, u0 = 8f;   // Config/WindSettings.asset
            Assert.AreEqual(0f, WindField.LeanRad(0f, maxDeg, u0), 0f, "no wind, no lean");
            Assert.Less(WindField.LeanRad(2f, maxDeg, u0), 0.1f, "2 m/s");
            Assert.Greater(WindField.LeanRad(12f, maxDeg, u0), 0.7f, "12 m/s");
            Assert.Less(WindField.LeanRad(1000f, maxDeg, u0), maxDeg * Mathf.Deg2Rad + 1e-5f, "saturates at leanMaxDeg");
            float prev = -1f;
            for (float u = 0f; u <= 20f; u += 0.5f)
            {
                float l = WindField.LeanRad(u, maxDeg, u0);
                Assert.Greater(l, prev, $"monotonic at {u} m/s");
                prev = l;
            }

            var b = Blade(0f, 0f, 0f);
            foreach (float u in new[] { 2f, 4f, 12f })
            {
                var push = new Vector3(WindField.LeanPush(u, maxDeg, u0), 0f, 0f);
                var tip = GrassBladeCpu.Evaluate(b, push, 0f, 1f) - b.root;
                float angle = Mathf.Atan2(new Vector2(tip.x, tip.z).magnitude, tip.y);
                Assert.AreEqual(WindField.LeanRad(u, maxDeg, u0), angle, 1e-3f, $"tip chord angle at {u} m/s");
            }

            // calm on a statically tilted blade (8 deg, the scatter's mean): the wind adds < 0.1 rad to the chord
            var tilted = Blade(8f * Mathf.Deg2Rad, 0.5f, 0f);
            var calm = GrassBladeCpu.Evaluate(tilted, new Vector3(0f, 0f, WindField.LeanPush(2f, maxDeg, u0)), 0f, 1f) - tilted.root;
            float calmAngle = Mathf.Atan2(new Vector2(calm.x, calm.z).magnitude, calm.y);
            var still = GrassBladeCpu.Evaluate(tilted, Vector3.zero, 0f, 1f) - tilted.root;
            float stillAngle = Mathf.Atan2(new Vector2(still.x, still.z).magnitude, still.y);
            Assert.Less(calmAngle - stillAngle, 0.1f, "2 m/s on an 8 deg blade");
        }

        // Task 3: rows crowd toward the tip (t = 1 - (1 - r/N)^1.6), end at 1 exactly, bias 1 is the even spacing,
        // and TipU inverts TipT.
        [Test]
        public void TipBias_RowsCrowdTowardTheTip()
        {
            const int n = GrassBladeCpu.HighSegments;
            float prevGap = float.MaxValue;
            for (int r = 0; r < n; r++)
            {
                float gap = GrassBladeCpu.RowT(r + 1, n, 1.6f) - GrassBladeCpu.RowT(r, n, 1.6f);
                Assert.Less(gap, prevGap, $"row gap {r} shrinks toward the tip");
                prevGap = gap;
                Assert.AreEqual(r / (float)n, GrassBladeCpu.RowT(r, n, 1f), 1e-6f, "bias 1 = even rows");
            }
            Assert.AreEqual(0f, GrassBladeCpu.RowT(0, n, 1.6f), 0f);
            Assert.AreEqual(1f, GrassBladeCpu.RowT(n, n, 1.6f), 0f);
            Assert.AreEqual(0.4f, GrassBladeCpu.TipU(GrassBladeCpu.TipT(0.4f, 1.6f), 1.6f), 1e-5f);
        }

        // Task 6: 3 of 4 blades are gone just inside the fade end (pixel floor off).
        [Test]
        public void FarThinning_KeepsQuarterAtFadeEnd()
        {
            const float thinStart = 24f, fadeEnd = 70f;
            float widen = GrassBladeCpu.FarWiden(fadeEnd - 0.01f, thinStart, fadeEnd, 1f);
            int kept = 0;
            const int n = 10000;
            for (uint i = 0; i < n; i++)
                if (GrassBladeCpu.Kept(GrassClumpCpu.Hash01(i), widen)) kept++;   // = GrassKeepHash01 of 16-bit hash i
            Assert.AreEqual(0.25f, kept / (float)n, 0.02f, "kept fraction");
            Assert.AreEqual(4f, widen, 0.01f, "survivors widen by 1 / 0.25");
            Assert.AreEqual(1f, GrassBladeCpu.FarWiden(thinStart, thinStart, fadeEnd, 1f), 0f, "no thinning before thinStart");
            // merged with the pixel floor: the larger widen wins, not their product
            Assert.AreEqual(3f, GrassBladeCpu.FarWiden(thinStart, thinStart, fadeEnd, 3f), 0f, "pixel floor alone");
            // shrink: full height before any thinning, zero at the blade's own threshold
            Assert.AreEqual(1f, GrassBladeCpu.FarShrink(0.95f, 1f), 0f, "no shrink without thinning");
            Assert.AreEqual(0f, GrassBladeCpu.FarShrink(0.25f, 4f), 1e-5f, "gone at its threshold");
            // edge fade: the quarter left at the fade end shrinks to nothing there (no pop at the cut)
            Assert.AreEqual(1f, GrassBladeCpu.EdgeFade(fadeEnd - 0.1f * (fadeEnd - thinStart), thinStart, fadeEnd), 0f, "full height before the edge band");
            Assert.Less(GrassBladeCpu.EdgeFade(fadeEnd - 0.01f, thinStart, fadeEnd), 1e-3f, "about zero height at the fade end");
        }

        // Task 6: a short blade's second blade has its own facing and hash and sits 6 cm along sideDir.
        // Look pass 1 Task 1: facing is 9 bits, the tilt azimuth (bits 9..15) is turned by -16..+15 steps.
        [Test]
        public void ShortBlade_SecondBladeDistinct()
        {
            uint facingTilt = 0x1234u | (200u << 16) | (90u << 24);
            uint seed = 0xBEEFu | (0u << 16) | (180u << 24);
            GrassBladeCpu.SecondBlade(facingTilt, seed, out uint ft2, out uint seed2);
            Assert.AreNotEqual(facingTilt & GrassBladeCpu.FacingMask, ft2 & GrassBladeCpu.FacingMask, "own facing");
            Assert.AreNotEqual(seed & 0xFFFFu, seed2 & 0xFFFFu, "own hash");
            Assert.AreEqual(facingTilt >> 16, ft2 >> 16, "tilt and bend kept");
            Assert.AreEqual(seed >> 16, seed2 >> 16, "type and AO kept");
            int dAz = (int)((ft2 >> GrassBladeCpu.AzimuthShift) & GrassBladeCpu.AzimuthMask) - (int)((facingTilt >> GrassBladeCpu.AzimuthShift) & GrassBladeCpu.AzimuthMask);
            dAz = ((dAz % 128) + 128 + 64) % 128 - 64;
            Assert.That(dAz >= -16 && dAz <= 15, "tilt azimuth turned by at most 16 steps, got " + dAz);

            var a = Blade(0.3f, 0.5f, 0f);
            a.height = 0.25f;
            float angA = GrassBladeCpu.Facing(facingTilt), angB = GrassBladeCpu.Facing(ft2);
            a.sideDir = new Vector3(Mathf.Cos(angA), 0f, Mathf.Sin(angA));
            a.facingDir = Vector3.Cross(a.sideDir, a.up);
            a.tiltDir = GrassBladeCpu.TangentDir(a.up, GrassBladeCpu.TiltAzimuth(facingTilt));
            var bb = a;
            bb.root = a.root + a.sideDir * GrassBladeCpu.SecondOffset;
            bb.sideDir = new Vector3(Mathf.Cos(angB), 0f, Mathf.Sin(angB));
            bb.facingDir = Vector3.Cross(bb.sideDir, bb.up);
            bb.tiltDir = GrassBladeCpu.TangentDir(bb.up, GrassBladeCpu.TiltAzimuth(ft2));
            Assert.AreEqual(0.06f, (bb.root - a.root).magnitude, 1e-5f, "root offset");
            var tipA = GrassBladeCpu.Evaluate(a, Vector3.zero, 0f, 1f) - a.root;
            var tipB = GrassBladeCpu.Evaluate(bb, Vector3.zero, 0f, 1f) - bb.root;
            Assert.Greater((tipA - tipB).magnitude, 0.01f, "the two blades lean different ways");
        }
        // Straws/thatch/ground Task 4: a straw's rows sit exactly on its nodes and its head, the nodes turn the stem
        // without changing its length, the head widens to headWidth and a broken straw folds its top over. One seed.
        [Test]
        public void Straw_RowsOnNodes_LengthKept()
        {
            var sh = new GrassBladeCpu.StrawShape
            {
                top = 0.86f, headWidth = 2.6f, headShape = 0f, tipTaper = 0.25f, nodeWiden = 0.3f,
                nodeA = 0.3f, nodeB = 0.6f, angA = 6f * Mathf.Deg2Rad, angB = -5f * Mathf.Deg2Rad,
                axisA = Vector3.right, axisB = Vector3.forward,
            };
            const int segs = 12;
            bool hitA = false, hitB = false, hitTop = false;
            float prev = -1f;
            for (int r = 0; r <= segs; r++)
            {
                float t = GrassBladeCpu.StrawRowT(r, segs, sh);
                Assert.Greater(t, prev, "rows rise, row " + r);
                prev = t;
                hitA |= Mathf.Abs(t - sh.nodeA) < 1e-6f;
                hitB |= Mathf.Abs(t - sh.nodeB) < 1e-6f;
                hitTop |= Mathf.Abs(t - sh.top) < 1e-6f;
            }
            Assert.AreEqual(1f, prev, 0f, "the last row is the tip");
            Assert.IsTrue(hitA && hitB && hitTop, "a row on each node and on the head's base");
            // the 3-segment shadow strip: monotone, ends at the tip
            prev = -1f;
            for (int r = 0; r <= 3; r++) { float t = GrassBladeCpu.StrawRowT(r, 3, sh); Assert.Greater(t, prev); prev = t; }
            Assert.AreEqual(1f, prev, 0f);

            Assert.AreEqual(sh.headWidth, GrassBladeCpu.StrawWidth(sh.top + 0.5f * (1f - sh.top), sh), 0.05f, "the ear's middle is headWidth wide");
            Assert.AreEqual(1f + sh.nodeWiden, GrassBladeCpu.StrawWidth(sh.nodeA, sh), 1e-4f, "the node bulges");

            var b = Blade(0.1f, 0.5f, 0f);
            var wind = new Vector3(0.3f, 0f, 0.1f);
            float Len(in GrassBladeCpu.StrawShape s)
            {
                float len = 0f;
                var p = GrassBladeCpu.StrawCenter(b, s, wind, Vector3.zero, 0.2f, 0f);
                for (int i = 1; i <= 200; i++)
                {
                    var q = GrassBladeCpu.StrawCenter(b, s, wind, Vector3.zero, 0.2f, i / 200f);
                    len += (q - p).magnitude;
                    p = q;
                }
                return len;
            }
            var straight = sh; straight.angA = 0f; straight.angB = 0f;
            Assert.AreEqual(Len(straight), Len(sh), 1e-3f, "nodes turn the stem, they do not stretch it");
            Assert.AreEqual(b.height, Len(straight), b.height * 0.08f, "about the record height long");

            var broken = straight;
            broken.angA = 95f * Mathf.Deg2Rad;
            broken.nodeA = 0.5f;
            broken.axisA = Vector3.Cross(Vector3.up, Vector3.forward);   // folds toward +z
            var tipUp = GrassBladeCpu.StrawCenter(b, straight, Vector3.zero, Vector3.zero, 0.2f, 1f);
            var tipDown = GrassBladeCpu.StrawCenter(b, broken, Vector3.zero, Vector3.zero, 0.2f, 1f);
            Assert.Less(tipDown.y - b.root.y, 0.6f * (tipUp.y - b.root.y), "a broken straw's top hangs over");
            Assert.Greater(tipDown.y, b.root.y, "but stays above the ground");
        }
    }
}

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
            float windMag = wind.magnitude, hash01 = 0.37f, time = 12.3f, halfWidth = 0.025f;
            float morph = GrassBladeCpu.LodMorph(highLod, highLod, morphRange);
            Assert.AreEqual(1f, morph, 0f, "fully morphed at highLodDistance");
            for (int row = 0; row <= GrassBladeCpu.HighSegments; row++)
            {
                float t = GrassBladeCpu.RowT(row, GrassBladeCpu.HighSegments, GrassBladeCpu.DefaultTipBias);
                foreach (float side in row == GrassBladeCpu.HighSegments ? new[] { 0f } : new[] { -1f, 1f })
                {
                    var high = GrassBladeCpu.HighVertex(b, wind, windMag, hash01, time, halfWidth, row, side, morph);
                    var low = GrassBladeCpu.LowPolyline(b, wind, windMag, hash01, time, halfWidth, t, side);
                    Assert.Less((high - low).magnitude, 1e-3f, $"row {row} side {side}");
                }
            }
            // and the morph has not started at highLodDistance - morphRange
            Assert.AreEqual(0f, GrassBladeCpu.LodMorph(highLod - morphRange, highLod, morphRange), 0f, "unmorphed at the band's start");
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
    }
}

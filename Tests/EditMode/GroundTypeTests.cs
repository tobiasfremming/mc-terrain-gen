using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace TerrainGen.Tests
{
    // Scripts/Ground: what a ground is like, and which ground lies at a point
    public class GroundTypeTests
    {
        internal static GroundType G(float hard, float print = -1f) { var g = ScriptableObject.CreateInstance<GroundType>(); g.hardness = hard; g.footprint = print; return g; }
        internal static LandType L(GroundType steep, GroundType middle, GroundType flat) { var l = ScriptableObject.CreateInstance<LandType>(); l.steep = steep; l.middle = middle; l.flat = flat; l.steepUp = new Vector2(Up(43f), Up(37f)); l.flatUp = new Vector2(Up(23f), Up(17f)); return l; }
        internal static float Up(float deg) => Mathf.Cos(deg * Mathf.Deg2Rad);
        internal static Vector3 Lean(float deg) => new Vector3(Mathf.Sin(deg * Mathf.Deg2Rad), Mathf.Cos(deg * Mathf.Deg2Rad), 0f);

        [Test] public void AGroundsNumbersFollowItsHardness()
        {
            var g = G(0.2f); Assert.AreEqual(0.8f, g.Print, 1e-5f); Assert.AreEqual(1.36f, g.Wash, 1e-5f); Assert.AreEqual(0.2f, g.Resist, 1e-5f);
            g.footprint = 0.9f; Assert.AreEqual(0.9f, g.Print, 1e-5f); Assert.AreEqual(1.36f, g.Wash, 1e-5f); Assert.AreEqual(0.2f, g.Resist, 1e-5f);
        }

        [Test] public void SharesAddUpToOne()
        {
            var l = High();
            for (int d = 0; d <= 180; d++) foreach (float h in new[] { -100f, 0f, 320f, 500f, 5000f }) { var s = l.Shares(Up(d), h); Assert.AreEqual(1f, s.steep + s.middle + s.flat, 1e-5f, d + " deg, " + h + " m"); Assert.GreaterOrEqual(Mathf.Min(s.steep, Mathf.Min(s.middle, s.flat)), 0f); }
        }

        [Test] public void FlatMiddleSteep()
        {
            var l = L(G(1f), G(0.5f), G(0f)); Assert.Greater(l.Shares(Up(5f), 0f).flat, 0.99f); Assert.Greater(l.Shares(Up(30f), 0f).middle, 0.99f);
            Assert.Greater(l.Shares(Up(60f), 0f).steep, 0.99f); Assert.Greater(l.Shares(Up(150f), 0f).steep, 0.99f, "a roof is steep"); Assert.AreSame(l.middle, l.Main(Up(30f), 0f));
        }

        // meadow up to 300 m, none from 340 m
        static LandType High() { var e = ScriptableObject.CreateInstance<ErodedHeightField>(); e.baseHeight = 100f; e.grassLine = 200f; e.grassLineBlend = 40f; var l = On(e); l.bareAboveGrassLine = true; return l; }
        static LandType On(DensityField made) { var l = L(G(1f), G(0.5f), G(0f)); l.world = ScriptableObject.CreateInstance<WorldConfig>(); var b = B(l, 0.5f); b.terrain = made; l.world.defaultDensity = World(b); return l; }

        [Test] public void LowGroundIsSandOnEverySlope()
        {
            var e = ScriptableObject.CreateInstance<ErodedHeightField>(); e.sandEnabled = true; e.sandLevel = 10f; e.sandAmp = 5f; e.sandBlend = 20f; var l = On(e); l.flatBelowSandLine = true;
            Assert.AreEqual(1f, l.Shares(Up(60f), 14f).flat, 1e-5f); Assert.AreEqual(1f, l.Shares(Up(60f), 36f).steep, 1e-5f);
        }

        [Test] public void HighGroundIsBare()
        {
            var l = High(); var s = l.Shares(1f, 341f); Assert.AreEqual(0f, s.flat, 1e-5f); Assert.AreEqual(0.35f, s.steep, 1e-5f); Assert.AreEqual(0.65f, s.middle, 1e-5f); Assert.AreEqual(1f, l.Shares(1f, 299f).flat, 1e-5f);
        }

        [Test] public void AMissingGroundSaysSo()
        {
            var l = L(G(1f), null, G(0f)); Assert.IsFalse(l.Blend(1f, 0f, g => g.Print, out _)); l.middle = G(0.5f); Assert.IsTrue(l.Blend(1f, 0f, g => g.Print, out float p)); Assert.AreEqual(1f, p, 1e-5f);
        }

        // ---- footprints ask the ground

        static BiomeDensityField World(params Biome[] b) { var f = ScriptableObject.CreateInstance<BiomeDensityField>(); f.biomes = b; return f; }
        static Biome B(LandType land, float hard) { var b = ScriptableObject.CreateInstance<Biome>(); b.land = land; b.hardness = hard; b.terrain = ScriptableObject.CreateInstance<FlatField>(); return b; }
        sealed class FlatField : HeightDensityField { public override float HeightAt(float x, float z, float fw) => 0f; }

        [Test] public void WithoutALandNothingChanges()
        {
            foreach (var name in new[] { "Alien", "Canyon", "Desert", "DesertMountain", "Dolomite", "Frost", "Grove", "Mountain", "PebbleCanyon", "Sulfur" })
            {
                var real = AssetDatabase.LoadAssetAtPath<Biome>("Assets/TerrainGen/Config/" + name + "Biome.asset"); Assert.IsNotNull(real, name); var b = B(null, real.hardness); var f = World(b, B(null, 0.3f));
                for (int i = 0; i < 200; i++) { var p = new Vector3(i * 37.3f, i % 9, i * -21.7f); Assert.AreEqual(1f - f.SurfaceHardness(p), f.GroundPrint(p, Lean(i % 170)), 1e-5f, name); }
            }
        }

        [Test] public void RockWallsTakeNoPrints()
        {
            var f = World(B(L(G(0.95f), G(0.95f), G(0.05f)), 0.5f)); Assert.Less(f.GroundPrint(Vector3.zero, Lean(60f)), 0.06f); Assert.Greater(f.GroundPrint(Vector3.zero, Lean(0f)), 0.94f);
            Assert.AreEqual(0.95f, f.GroundAt(Vector3.zero, Lean(60f)).hardness, 1e-5f);
        }

        [Test] public void ALandWithAHoleInItUsesTheOldHardness() { var f = World(B(L(G(0.95f), null, G(0.05f)), 0.5f)); Assert.AreEqual(0.5f, f.GroundPrint(Vector3.zero, Vector3.up), 1e-5f); }

        [Test] public void DugGroundAsksTheSameLand() { var m = ScriptableObject.CreateInstance<ModifiedDensityField>(); m.source = World(B(L(G(0.95f), G(0.95f), G(0.05f)), 0.5f)); Assert.Greater(m.GroundPrint(Vector3.zero, Vector3.up), 0.94f); Assert.IsNotNull(m.GroundAt(Vector3.zero, Vector3.up)); }

        [Test] public void APlanetAsksTheSameLand()
        {
            var p = ScriptableObject.CreateInstance<PlanetField>(); p.radius = 1000f; p.center = new Vector3(5f, 6f, 7f); p.surface = World(B(L(G(0.95f), G(0.95f), G(0.05f)), 0.5f));
            foreach (var way in new[] { Vector3.up, Vector3.right, new Vector3(1f, -2f, 0.5f).normalized }) { var at = p.center + way * 1000f; Assert.Greater(p.GroundPrint(at, way), 0.94f, way.ToString()); var side = Vector3.Cross(way, new Vector3(0.3f, 0.5f, 0.8f)).normalized; Assert.Less(p.GroundPrint(at, side), 0.06f, way + " wall"); }
        }
    }
}

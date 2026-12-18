using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace TerrainGen.Tests
{
    // Every terrain style renders finite, in-range colour through the harness
    // (no NaN/Inf from a pow, normalize or divide in a module), at a near, a
    // blend-band and a far camera distance. Style 2 (Alien) is retired.
    public class TerrainStyleShadeTests
    {
        static readonly float[] kDistances = { 10f, 90f, 400f };

        [TestCase(0), TestCase(1), TestCase(3), TestCase(4), TestCase(5), TestCase(6)]
        public void Style_RendersFiniteInRange(int style)
        {
            TerrainShadeHarness.RequireGpu();
            Material mat = TerrainShadeHarness.TerrainMaterial();
            ShadeWorld world = ShadeWorld.ForStyle(style);
            ShadeProbe[] probes = TerrainShadeHarness.StandardProbes();
            foreach (float d in kDistances)
            {
                Color[] px = TerrainShadeHarness.Render(mat, world, probes, d);
                for (int i = 0; i < px.Length; i++)
                {
                    Color c = px[i];
                    float s = c.r + c.g + c.b;
                    Assert.IsFalse(float.IsNaN(s) || float.IsInfinity(s), $"style {style} ({world.source}) at {d} m: pixel {i} is {c}");
                    float mx = Mathf.Max(c.r, Mathf.Max(c.g, c.b)), mn = Mathf.Min(c.r, Mathf.Min(c.g, c.b));
                    Assert.That(mn >= 0f && mx <= 16f, $"style {style} ({world.source}) at {d} m: pixel {i} out of [0, 16]: {c}");
                }
                Debug.Log($"[TerrainStyleShadeTests] style {style} ({world.source}) at {d} m: mean {TerrainShadeHarness.MeanLum(px):F4}");
            }
        }

        // ---- material stack Task 5 ----

        // A 7-slice RGBA32 array (not saved): every slice mid-grey with a flat
        // normal, except `redSlice`, pure red.
        internal static void RedSliceArrays(int redSlice, out Texture2DArray albedo, out Texture2DArray normal)
        {
            int n = System.Enum.GetValues(typeof(TerrainLayerId)).Length;
            albedo = new Texture2DArray(4, 4, n, TextureFormat.RGBA32, false, false) { hideFlags = HideFlags.HideAndDontSave, wrapMode = TextureWrapMode.Repeat };
            normal = new Texture2DArray(4, 4, n, TextureFormat.RGBA32, false, true) { hideFlags = HideFlags.HideAndDontSave, wrapMode = TextureWrapMode.Repeat };
            for (int s = 0; s < n; s++)
            {
                var a = new Color32[16]; var nm = new Color32[16];
                for (int i = 0; i < 16; i++)
                {
                    a[i] = s == redSlice ? new Color32(255, 0, 0, 128) : new Color32(128, 128, 128, 128);
                    nm[i] = new Color32(128, 128, 255, 255);
                }
                albedo.SetPixels32(a, s);
                normal.SetPixels32(nm, s);
            }
            albedo.Apply(false, false);
            normal.Apply(false, false);
        }

        static Color Mean(Color[] px)
        {
            Color m = Color.clear;
            foreach (var c in px) m += c;
            return m / Mathf.Max(1, px.Length);
        }

        [Test]
        public void Mountain_SamplesLayerArray()
        {
            TerrainShadeHarness.RequireGpu();
            ShadeWorld world = ShadeWorld.ForStyle(5);
            RedSliceArrays((int)world.biome.layers.rock, out var alb, out var nrm);
            try
            {
                world.albedoOverride = alb;
                world.normalOverride = nrm;
                // one vertical probe: rock zone, no snow (rock faces shed it)
                var probe = new ShadeProbe { position = new Vector3(120f, 20f, -340f), normal = new Vector3(1f, 0f, 0f), ao = 1f };
                Color m = Mean(TerrainShadeHarness.Render(TerrainShadeHarness.TerrainMaterial(), world, new[] { probe }, 10f));
                Debug.Log($"[TerrainStyleShadeTests] Mountain rock with a red {(TerrainLayerId)world.biome.layers.rock} slice: mean {m}");
                Assert.Greater(m.r, 2f * m.g, "the Mountain rock does not come from its layer slice");
            }
            finally { Object.DestroyImmediate(alb); Object.DestroyImmediate(nrm); }
        }

        // r/g of the mean colour of one probe, with layer slice `redSlice` red
        // (-1: every slice grey)
        static float RedRatio(ShadeWorld world, ShadeProbe probe, int redSlice)
        {
            RedSliceArrays(redSlice, out var alb, out var nrm);
            try
            {
                world.albedoOverride = alb;
                world.normalOverride = nrm;
                Color m = Mean(TerrainShadeHarness.Render(TerrainShadeHarness.TerrainMaterial(), world, new[] { probe }, 10f));
                Assert.IsFalse(float.IsNaN(m.r + m.g + m.b), "non-finite");
                return m.r / Mathf.Max(m.g, 1e-4f);
            }
            finally
            {
                world.albedoOverride = null;
                world.normalOverride = null;
                Object.DestroyImmediate(alb);
                Object.DestroyImmediate(nrm);
            }
        }

        // Task 6: Canyon, Dolomite and Desert Mountain walls come from their
        // biome's rock layer: a red rock slice makes a vertical wall clearly
        // redder than all-grey slices do.
        [TestCase(1), TestCase(4), TestCase(6)]
        public void RockStyle_SamplesItsRockLayer(int style)
        {
            TerrainShadeHarness.RequireGpu();
            ShadeWorld world = ShadeWorld.ForStyle(style);
            var wall = new ShadeProbe { position = new Vector3(-260f, 100f, 410f), normal = new Vector3(1f, 0f, 0f), ao = 1f };
            float grey = RedRatio(world, wall, -1), red = RedRatio(world, wall, (int)world.biome.layers.rock);
            Debug.Log($"[TerrainStyleShadeTests] style {style} wall r/g: grey slices {grey:F2}, red {world.biome.layers.rock} slice {red:F2}");
            Assert.Greater(red, 1.5f * grey, $"style {style}: the wall does not come from its rock layer");
        }

        // Task 6: Dolomite meadows (flat, below the rock line) are textured
        // with the biome's ground layer (turf).
        [Test]
        public void DolomiteMeadow_SamplesTurf()
        {
            TerrainShadeHarness.RequireGpu();
            ShadeWorld world = ShadeWorld.ForStyle(4);
            var meadow = new ShadeProbe { position = new Vector3(330f, -60f, -120f), normal = Vector3.up, ao = 1f };
            float grey = RedRatio(world, meadow, -1), red = RedRatio(world, meadow, (int)world.biome.layers.ground);
            Debug.Log($"[TerrainStyleShadeTests] Dolomite meadow r/g: grey slices {grey:F2}, red {world.biome.layers.ground} slice {red:F2}");
            Assert.Greater(red, 1.5f * grey, "the Dolomite meadow does not come from its ground layer");
        }

        // ---- Task 7: lighting ----

        // Mean of the central 4x4 pixels of probe 0 (the quad covers them at any
        // of these view angles).
        static Color Centre(Color[] px)
        {
            int t = TerrainShadeHarness.Tile;
            Color m = Color.clear;
            for (int y = t / 2 - 2; y < t / 2 + 2; y++)
                for (int x = t / 2 - 2; x < t / 2 + 2; x++) m += px[y * t + x];
            return m / 16f;
        }

        static float Lum(Color c) => 0.299f * c.r + 0.587f * c.g + 0.114f * c.b;

        // One probe, one normal, one light: viewed from the mirror direction and
        // from 40 degrees off it. Diffuse and albedo are identical; the
        // difference is the specular (and, on sand, the sheen).
        static (float mirror, float off) MirrorVsOff(ShadeWorld world, Vector3 normal)
        {
            Vector3 L = TerrainShadeHarness.LightDirection;
            Vector3 mirror = Vector3.Reflect(-L, normal).normalized;
            Vector3 axis = Vector3.Cross(mirror, normal).sqrMagnitude > 1e-6f ? Vector3.Cross(mirror, normal).normalized : Vector3.right;
            Vector3 off = (Quaternion.AngleAxis(40f, axis) * mirror).normalized;
            if (Vector3.Dot(off, normal) < 0.2f) off = (Quaternion.AngleAxis(-40f, axis) * mirror).normalized;
            var pos = new Vector3(210f, 15f, -95f);
            Material mat = TerrainShadeHarness.TerrainMaterial();
            Color a = Centre(TerrainShadeHarness.Render(mat, world, new[] { new ShadeProbe { position = pos, normal = normal, ao = 1f, view = mirror } }, 10f));
            Color b = Centre(TerrainShadeHarness.Render(mat, world, new[] { new ShadeProbe { position = pos, normal = normal, ao = 1f, view = off } }, 10f));
            Assert.IsFalse(float.IsNaN(Lum(a) + Lum(b)) || float.IsInfinity(Lum(a) + Lum(b)), "non-finite");
            return (Lum(a), Lum(b));
        }

        [Test]
        public void Frost_HasSpecularHighlight()
        {
            TerrainShadeHarness.RequireGpu();
            var (mirror, off) = MirrorVsOff(ShadeWorld.ForStyle(3), new Vector3(0.2f, 1f, 0.1f).normalized);
            Debug.Log($"[TerrainStyleShadeTests] Frost: mirror view {mirror:F4}, 40 deg off {off:F4}");
            Assert.Greater(mirror, off + 0.01f, "ice shows no specular highlight at the mirror angle");
        }

        // Wet ground (under a water body): darker off the mirror angle (wet
        // albedo, WaterApplyCaustics still runs), brighter at it (wet specular).
        // Desert sand: no dry specular to confuse it.
        [Test]
        public void WetGround_IsDarkerAndShinier()
        {
            TerrainShadeHarness.RequireGpu();
            var normal = new Vector3(0.2f, 1f, 0.1f).normalized;
            ShadeWorld dry = ShadeWorld.Desert(), wet = ShadeWorld.Desert();
            wet.setupGlobals = () =>
            {
                Shader.SetGlobalFloat("_WaterCount", 1f);
                var levels = new float[8]; levels[0] = 15f + 1f;           // the probe sits 1 m under the surface
                Shader.SetGlobalFloatArray("_WaterLevels", levels);
                var centres = new Vector4[8]; centres[0] = new Vector4(210f, 16f, -95f, 0f);
                var radii = new Vector4[8]; radii[0] = new Vector4(200f, 200f, 0f, 0f);  // strength 0: no caustic light
                var ups = new Vector4[8]; for (int i = 0; i < 8; i++) ups[i] = new Vector4(0f, 1f, 0f, 0f);
                Shader.SetGlobalVectorArray("_WaterCentres", centres);
                Shader.SetGlobalVectorArray("_WaterRadii", radii);
                Shader.SetGlobalVectorArray("_WaterUps", ups);
                Shader.SetGlobalVector("_WaterShoreParams", new Vector4(0.5f, 0.6f, 0f, 0f));
                Shader.SetGlobalVector("_WaterCausticInfo2", Vector4.zero);   // no flipbook bound
            };
            var (dryMirror, dryOff) = MirrorVsOff(dry, normal);
            var (wetMirror, wetOff) = MirrorVsOff(wet, normal);
            Debug.Log($"[TerrainStyleShadeTests] dry mirror {dryMirror:F4} off {dryOff:F4}; wet mirror {wetMirror:F4} off {wetOff:F4}");
            Assert.Less(wetOff, dryOff * 0.95f, "wet ground is not darker off the mirror angle");
            Assert.Greater(wetMirror, dryMirror, "wet ground is not shinier at the mirror angle");
        }

        // ---- Task 9: exposure covers ----

        static Color CentreOf(ShadeWorld world, ShadeProbe probe)
        {
            Color c = Centre(TerrainShadeHarness.Render(TerrainShadeHarness.TerrainMaterial(), world, new[] { probe }, 10f));
            Assert.IsFalse(float.IsNaN(c.r + c.g + c.b) || float.IsInfinity(c.r + c.g + c.b), "non-finite");
            return c;
        }

        static float FreezingY(ShadeWorld world)
        {
            var cfg = AssetDatabase.LoadAssetAtPath<BiomeDensityField>("Assets/TerrainGen/Config/BiomeWorld.asset");
            return cfg.edgeHeight + TerrainClimate.FreezingAltitude(world.biome.climate, cfg.climate);
        }

        [Test]
        public void ColdHighFlat_IsSnowCovered()
        {
            TerrainShadeHarness.RequireGpu();
            ShadeWorld world = ShadeWorld.ForStyle(5);
            float y = FreezingY(world) + 50f;
            Color c = CentreOf(world, new ShadeProbe { position = new Vector3(140f, y, 260f), normal = Vector3.up, ao = 1f });
            Debug.Log($"[TerrainStyleShadeTests] Mountain flat 50 m above freezing (y {y}): {c}, luminance {Lum(c):F3}");
            Assert.Greater(Lum(c), 0.7f, "high flat ground below freezing is not snow-covered");
        }

        [Test]
        public void WarmFlat_HasNoSnow()
        {
            TerrainShadeHarness.RequireGpu();
            ShadeWorld world = ShadeWorld.ForStyle(5);
            float yc = FreezingY(world) + 50f, yw = FreezingY(world) - 50f;
            Color cold = CentreOf(world, new ShadeProbe { position = new Vector3(140f, yc, 260f), normal = Vector3.up, ao = 1f });
            Color warm = CentreOf(world, new ShadeProbe { position = new Vector3(140f, yw, 260f), normal = Vector3.up, ao = 1f });
            Debug.Log($"[TerrainStyleShadeTests] Mountain flat: 50 m above freezing {Lum(cold):F3}, 50 m below {Lum(warm):F3}");
            Assert.Less(Lum(warm), Lum(cold) - 0.2f, "ground 50 m below freezing still looks snow-covered");
        }

        [Test]
        public void HumidCrease_IsGreener_DryCrease_IsDustier()
        {
            TerrainShadeHarness.RequireGpu();
            // Dolomite (humid): a shaded rock wall, crease vs neutral
            ShadeWorld dolo = ShadeWorld.ForStyle(4);
            var wall = new ShadeProbe { position = new Vector3(-180f, 60f, 75f), normal = new Vector3(1f, 0f, 0f), ao = 1f };
            Color dn = CentreOf(dolo, wall);
            wall.ridge = -1f;
            Color dc = CentreOf(dolo, wall);
            float gn = dn.g / Mathf.Max(dn.r + dn.b, 1e-4f), gc = dc.g / Mathf.Max(dc.r + dc.b, 1e-4f);
            Debug.Log($"[TerrainStyleShadeTests] Dolomite wall g/(r+b): neutral {gn:F3}, crease {gc:F3}");
            Assert.Greater(gc, gn, "a humid crease is not greener (moss)");

            // Desert Mountain (dry): a rock face, crease vs neutral, distance to the dust colour
            ShadeWorld dm = ShadeWorld.ForStyle(6);
            var face = new ShadeProbe { position = new Vector3(95f, 120f, -310f), normal = new Vector3(0f, 0.2f, 1f).normalized, ao = 1f };
            Color mn = CentreOf(dm, face);
            face.ridge = -1f;
            Color mc = CentreOf(dm, face);
            // dust is MC_DUST_COLOR (0.32, 0.22, 0.13) x light; compare chromaticity
            Vector3 dust = new Vector3(0.32f, 0.22f, 0.13f).normalized;
            float an = Vector3.Angle(new Vector3(mn.r, mn.g, mn.b), dust), ac = Vector3.Angle(new Vector3(mc.r, mc.g, mc.b), dust);
            Debug.Log($"[TerrainStyleShadeTests] Desert Mountain chroma angle to dust: neutral {an:F2} deg, crease {ac:F2} deg; colours {mn} -> {mc}");
            Assert.That(ac < an || (mc - mn).maxColorComponent > 0.01f || (mn - mc).maxColorComponent > 0.01f, "a dry crease shows no dust");
            Assert.LessOrEqual(ac, an + 0.5f, "a dry crease moved away from the dust colour");
        }

        // ---- T3 (2026-12-18): TAA-stable sand glitter ----
        // Flat desert probes viewed from the sun's mirror direction, glitter at full
        // strength vs off: glints exist, and they are not single pixels (most glint
        // pixels have a glinting 4-neighbour), so TAA's jitter accumulates them.
        [Test]
        public void Desert_GlitterVisibleAndNotSinglePixel()
        {
            TerrainShadeHarness.RequireGpu();
            Material mat = TerrainShadeHarness.TerrainMaterial();
            ShadeWorld desert = ShadeWorld.Desert();
            Vector3 L = TerrainShadeHarness.LightDirection;
            ShadeProbe[] probes = TerrainShadeHarness.StandardProbes();
            for (int k = 0; k < probes.Length; k++)
            {
                probes[k].normal = Vector3.up;
                probes[k].view = Vector3.Reflect(-L, Vector3.up);
            }
            Color[] on = TerrainShadeHarness.Render(mat, desert, probes, 10f, Color.white, m => m.SetFloat("_GlitterStrength", 1f));
            Color[] off = TerrainShadeHarness.Render(mat, desert, probes, 10f, Color.white, m => m.SetFloat("_GlitterStrength", 0f));
            int t = TerrainShadeHarness.Tile, glints = 0, clustered = 0;
            bool G(int p, int x, int y) => x >= 0 && y >= 0 && x < t && y < t && Lum(on[(p * t + y) * t + x]) - Lum(off[(p * t + y) * t + x]) > 0.02f;
            for (int p = 0; p < probes.Length; p++)
                for (int y = 0; y < t; y++)
                    for (int x = 0; x < t; x++)
                    {
                        Assert.IsFalse(float.IsNaN(on[(p * t + y) * t + x].r), "non-finite");
                        if (!G(p, x, y)) continue;
                        glints++;
                        if (G(p, x - 1, y) || G(p, x + 1, y) || G(p, x, y - 1) || G(p, x, y + 1)) clustered++;
                    }
            Debug.Log($"[TerrainStyleShadeTests] desert glitter: {glints} glint pixels, {clustered} with a glinting neighbour");
            Assert.Greater(glints, 0, "no sand glitter at the mirror angle");
            Assert.GreaterOrEqual(clustered, glints / 2, "glints are single pixels: TAA would average them away");
        }

        // 2026-12-18: the Frost sparkle was painted albedo flecks -- hard 1/3 m
        // squares, read as floating particles. Now it is the sun glitter on the
        // ice: with the sun off it adds nothing (no albedo), at the mirror angle
        // it glints, in clusters of more than one pixel (TAA-stable).
        [Test]
        public void Frost_SparkleIsAGlint_NotAlbedoSquares()
        {
            TerrainShadeHarness.RequireGpu();
            Material mat = TerrainShadeHarness.TerrainMaterial();
            ShadeWorld frost = ShadeWorld.ForStyle(3);
            Vector3 L = TerrainShadeHarness.LightDirection;
            ShadeProbe[] probes = TerrainShadeHarness.StandardProbes();
            for (int k = 0; k < probes.Length; k++)
            {
                probes[k].normal = Vector3.up;
                probes[k].view = Vector3.Reflect(-L, Vector3.up);
            }
            float[] darkOn = TerrainShadeHarness.FlattenRgb(TerrainShadeHarness.Render(mat, frost, probes, 10f, Color.black, m => m.SetFloat("_FrostSparkleStrength", 1f)));
            float[] darkOff = TerrainShadeHarness.FlattenRgb(TerrainShadeHarness.Render(mat, frost, probes, 10f, Color.black, m => m.SetFloat("_FrostSparkleStrength", 0f)));
            float flecks = TerrainShadeHarness.MaxAbsDiff(darkOn, darkOff, out _);
            Debug.Log($"[TerrainStyleShadeTests] frost sparkle with the sun off: max change {flecks:E2}");
            Assert.LessOrEqual(flecks, 1f / 255f, "frost sparkle changes the albedo (painted flecks are back)");

            Color[] on = TerrainShadeHarness.Render(mat, frost, probes, 10f, Color.white, m => { m.SetFloat("_FrostSparkleStrength", 1f); m.SetFloat("_GlitterStrength", 1f); });
            Color[] off = TerrainShadeHarness.Render(mat, frost, probes, 10f, Color.white, m => { m.SetFloat("_FrostSparkleStrength", 0f); m.SetFloat("_GlitterStrength", 1f); });
            int t = TerrainShadeHarness.Tile, glints = 0, clustered = 0;
            bool G(int p, int x, int y) => x >= 0 && y >= 0 && x < t && y < t && Lum(on[(p * t + y) * t + x]) - Lum(off[(p * t + y) * t + x]) > 0.02f;
            for (int p = 0; p < probes.Length; p++)
                for (int y = 0; y < t; y++)
                    for (int x = 0; x < t; x++)
                    {
                        Assert.IsFalse(float.IsNaN(on[(p * t + y) * t + x].r), "non-finite");
                        if (!G(p, x, y)) continue;
                        glints++;
                        if (G(p, x - 1, y) || G(p, x + 1, y) || G(p, x, y - 1) || G(p, x, y + 1)) clustered++;
                    }
            Debug.Log($"[TerrainStyleShadeTests] frost glints: {glints} pixels, {clustered} with a glinting neighbour");
            Assert.Greater(glints, 0, "no frost glints at the mirror angle");
            Assert.GreaterOrEqual(clustered, glints / 2, "frost glints are single pixels: TAA would average them away");
        }

        // Far from the origin the textures must not move when the UV origin
        // snaps: the same far probes rendered with two different snapped
        // origins (8192 m apart) match per pixel. Finite throughout.
        [Test]
        public void GlobeOrigin_SnapDoesNotMoveTextures()
        {
            TerrainShadeHarness.RequireGpu();
            Material mat = TerrainShadeHarness.TerrainMaterial();
            var offset = new Vector3(100000f, 0f, 100000f);
            ShadeProbe[] probes = TerrainShadeHarness.StandardProbes();
            for (int i = 0; i < probes.Length; i++) probes[i].position += offset;
            foreach (int style in new[] { 0, 5 })
            {
                ShadeWorld a = ShadeWorld.ForStyle(style), b = ShadeWorld.ForStyle(style);
                a.uvOrigin = TerrainMaterialStack.SnapOrigin(offset);
                b.uvOrigin = a.uvOrigin + new Vector3(TerrainMaterialStack.UVOriginSnap, 0f, -TerrainMaterialStack.UVOriginSnap);
                float[] pa = TerrainShadeHarness.FlattenRgb(TerrainShadeHarness.Render(mat, a, probes, 10f));
                float[] pb = TerrainShadeHarness.FlattenRgb(TerrainShadeHarness.Render(mat, b, probes, 10f));
                foreach (float v in pa) Assert.IsFalse(float.IsNaN(v) || float.IsInfinity(v), $"style {style}: non-finite far from the origin");
                float d = TerrainShadeHarness.MaxAbsDiff(pa, pb, out int worst);
                Debug.Log($"[TerrainStyleShadeTests] style {style} at ~141 km: max |origin A - origin B| = {d:E2}");
                Assert.LessOrEqual(d, 0.02f, $"style {style}: textures moved when the origin snapped (worst float {worst})");
            }
        }

        // 2026-12-18 T4: "I can see the tiles" on flat mountain ground up close.
        // Flat Mountain ground 60 m apart -- a whole number of near tiles for
        // every layer the style can pick there (2.5, 3, 4, 5, 6 m) -- used to
        // render the same texels (plain repetition, correlation ~1). Hex-tiling
        // gives each spot its own offsets and rotations: the pattern correlation
        // between the two must be low.
        [Test]
        public void Mountain_FlatGround_DoesNotRepeatEveryTile()
        {
            TerrainShadeHarness.RequireGpu();
            Material mat = TerrainShadeHarness.TerrainMaterial();
            ShadeWorld w = ShadeWorld.ForStyle(5);
            var probes = new ShadeProbe[8];
            for (int k = 0; k < 4; k++)
            {
                var p = new Vector3(37.3f + k * 311f, 0f, -12.9f + k * 173f);
                probes[2 * k] = new ShadeProbe { position = p, normal = Vector3.up, ridge = 0f, ao = 1f };
                probes[2 * k + 1] = new ShadeProbe { position = p + new Vector3(60f, 0f, 0f), normal = Vector3.up, ridge = 0f, ao = 1f };
            }
            Color[] img = TerrainShadeHarness.Render(mat, w, probes, 10f);
            int tp = TerrainShadeHarness.Tile * TerrainShadeHarness.Tile;
            double sum = 0;
            for (int k = 0; k < 4; k++)
            {
                double c = Correlation(img, 2 * k * tp, (2 * k + 1) * tp, tp);
                Debug.Log($"[TerrainStyleShadeTests] flat Mountain pair {k}: pattern correlation 60 m apart = {c:F3}");
                sum += c;
            }
            Assert.Less(sum / 4, 0.5, "flat Mountain ground repeats with the tile (the texture grid is back)");
        }

        static double Correlation(Color[] img, int a, int b, int n)
        {
            double ma = 0, mb = 0;
            for (int i = 0; i < n; i++) { ma += img[a + i].grayscale; mb += img[b + i].grayscale; }
            ma /= n; mb /= n;
            double sab = 0, saa = 0, sbb = 0;
            for (int i = 0; i < n; i++)
            {
                double x = img[a + i].grayscale - ma, y = img[b + i].grayscale - mb;
                sab += x * y; saa += x * x; sbb += y * y;
            }
            return sab / System.Math.Sqrt(System.Math.Max(saa * sbb, 1e-20));
        }
    }
}

using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace TerrainGen.Tests
{
    // The burning fluid and the wood that feeds it (Scripts/Fire).
    public class FireTests
    {
        static FireWood Heap(int logs, float water = 0.12f)
        {
            var w = new FireWood();
            for (int i = 0; i < logs; i++) { var p = new FireWood.Part { log = FireLog.Of(i + 1, new Vector3(-0.3f, 0.06f + 0.05f * i, 0.09f * i), new Vector3(0.3f, 0.06f + 0.05f * i, 0.09f * i), 0.05f, water) }; p.Size(); w.parts.Add(p); }
            return w;
        }
        static void Run(FireWood w, float seconds, float wind = 0.3f, float rain = 0f) { for (int i = 0; i < seconds * 10f; i++) { foreach (var p in w.parts) p.wind = wind; w.Tick(0.1f, rain); } }

        [Test]
        public void ABlastGrowsWithTheCubeRootOfItsEnergy()
        {
            float one = FireBlast.RadiusOf(0.9e6f), thousand = FireBlast.RadiusOf(0.9e9f); Assert.AreEqual(10f, thousand / one, 0.01f); Assert.That(one, Is.InRange(1.2f, 1.8f));
        }

        [Test]
        public void BlastsCloseByShareOneCloud()
        {
            Assert.IsTrue(FireBlast.Joins(new Vector3(1.5f, 0f, 0f), 1.5f, 1.5f, out float d)); Assert.That(d, Is.InRange(0.3f, 0.5f)); Assert.IsFalse(FireBlast.Joins(new Vector3(6f, 0f, 0f), 1.5f, 1.5f, out _), "too far"); Assert.IsFalse(FireBlast.Joins(Vector3.zero, 1.5f, 15f, out _), "a thousand times as strong needs its own");
        }

        // ground at y = 0 with this slope along x, and a wall at x = 2 if wanted
        static FuelRay Land(FuelOn kind, float slope = 0f, bool wall = false) => (Vector3 from, Vector3 way, float far, out Vector3 at, out Vector3 n, out FuelOn on) =>
        {
            at = n = default; on = kind; float best = far; bool any = false; Vector3 up = new Vector3(slope, 1f, 0f).normalized; float d = Vector3.Dot(way, up), t = d < -1e-5f ? -Vector3.Dot(from, up) / d : -1f; if (t > 0f && t <= best) { best = t; n = up; any = true; }
            if (wall && way.x > 1e-5f) { t = (2f - from.x) / way.x; if (t > 0f && t <= best && from.y + way.y * t > 0f) { best = t; n = Vector3.left; on = FuelOn.Stone; any = true; } } at = from + way * best; return any;
        };
        static float Seconds(FuelFilm f, FuelRay land, float rain = 0f) { float t = 0f; for (; t < 120f && (f.Burns || t < 0.5f); t += 0.1f) f.Step(0.1f, land, null, null, rain, 1f); return t; }

        [Test]
        public void SpiltFuel_StoneShortAndWide_SoilLonger_DiesFromTheRim()
        {
            FuelFilm Pour(FuelOn on, out FuelRay land) { land = Land(on); var f = new FuelFilm(); Assert.IsTrue(f.Spill(land, Vector3.zero, Vector3.up, new Vector3(4f, 0f, 0f), 0.5f, true, 3f)); return f; }
            var stone = Pour(FuelOn.Stone, out var a); var soil = Pour(FuelOn.Soil, out var b); float ts = Seconds(stone, a), tg = Seconds(soil, b);
            Assert.That(ts, Is.InRange(12f, 32f), "stone"); Assert.That(tg, Is.InRange(25f, 50f), "soil"); Assert.Greater(tg, 1.2f * ts); Assert.Greater(stone.spots.Count, 1.3f * soil.spots.Count, "wider on stone"); foreach (var s in stone.spots) Assert.LessOrEqual(s.flame, 0f);
            var f2 = Pour(FuelOn.Soil, out b); float late = 0f; int half = 0; for (int i = 0; i < 600 && half == 0; i++) { f2.Step(0.1f, b, null, null, 0f, 1f); int n = 0; foreach (var s in f2.spots) if (s.flame > 0.02f) n++; if (i > 50 && n > 0 && n <= f2.spots.Count / 2) half = n; }
            Vector3 mid = Vector3.zero; foreach (var s in f2.spots) mid += s.at / f2.spots.Count; float live = 0f, dead = 0f; int l = 0, d = 0; foreach (var s in f2.spots) { late = (s.at - mid).magnitude; if (s.flame > 0.02f) { live += late; l++; } else { dead += late; d++; } } Assert.Greater(dead / d, live / l, "the rim goes first");
        }

        [Test]
        public void SpiltFuel_RunsDownhillAndDownAWall_WaitsUnlit_RainPutsItOut()
        {
            var land = Land(FuelOn.Stone, 0.4f); var f = new FuelFilm(); f.Spill(land, Vector3.zero, new Vector3(0.4f, 1f, 0f).normalized, Vector3.zero, 0.5f, false, 5f); Assert.IsFalse(f.Burns); for (int i = 0; i < 50; i++) f.Step(0.1f, land, null, null, 0f, 0f);
            float low = 0f, high = 0f; foreach (var s in f.spots) { low = Mathf.Min(low, s.at.y); high = Mathf.Max(high, s.at.y); Assert.AreEqual(0f, s.at.y + 0.4f * s.at.x, 0.01f); } Assert.Greater(-low, 2f * high, "downhill"); Assert.IsTrue(f.Light(f.spots[0].at, 0.05f), "a flame lights it later"); for (int i = 0; i < 20; i++) f.Step(0.1f, land, null, null, 0f, 0f); Assert.Greater(f.Flame, 3f, "and it goes over all of it");
            Assert.Greater(f.HeatAt(f.Heart + Vector3.up * 0.2f, Vector3.zero), 2e4f); Assert.Less(f.HeatAt(f.Heart + Vector3.right * 6f, Vector3.zero), 3000f); Assert.Less(Seconds(f, land, 1f), 9f, "rain");
            var room = Land(FuelOn.Soil, 0f, true); var w = new FuelFilm(); w.Spill(room, new Vector3(2f, 1f, 0f), Vector3.left, new Vector3(0f, -1f, 2f), 0.5f, true, 3f); for (int i = 0; i < 60; i++) w.Step(0.1f, room, null, null, 0f, 0f); int floor = 0; foreach (var s in w.spots) if (s.n.y > 0.9f) floor++; Assert.Greater(floor, 0, "it reaches the foot of the wall"); Assert.Less(Seconds(w, room), 45f, "and does not burn there for ever");
        }

        [Test]
        public void SparksLightTinder_NotALog_AndTinderLightsTheHeap()
        {
            var w = Heap(3); Assert.Greater(w.Ignite(new Vector3(0f, 0.12f, 0f), 4000f, 0.1f), 0f); Run(w, 5f); Assert.IsFalse(w.Burning, "a solid log does not catch from sparks");
            for (int i = 0; i < 3; i++) { var t = new FireWood.Part { log = FireLog.Of(10 + i, new Vector3(-0.1f, 0.02f, 0.06f * i), new Vector3(0.1f, 0.02f, 0.06f * i), 0.04f, 0.1f, i == 0 ? 20f : 8f) }; t.Size(); w.parts.Add(t); }
            w.Ignite(new Vector3(0f, 0.06f, 0f), 4000f, 0.1f); Assert.IsTrue(w.Burning, "tinder does");
            Run(w, 60f); Assert.Greater(w.parts[0].flame, 0.3f, "and the log over it burns within a minute");
        }

        [Test]
        public void StrongWindPutsItOut_LightWindDoesNot_EmbersComeBack()
        {
            var w = Heap(4); foreach (var p in w.parts) { p.flame = 1f; p.log.heat = 600f; p.log.charred = 0.6f; p.log.water = 0f; }
            Run(w, 20f, 2f); Assert.IsTrue(w.Burning, "a breeze"); Run(w, 4f, 16f); Assert.IsFalse(w.Burning, "a storm");
            Assert.AreEqual(FireState.Embers, w.parts[1].log.state);
            Run(w, 20f, 1.5f); Assert.IsTrue(w.Burning, "embers light it again when the wind falls");
        }

        [Test]
        public void ACampfireStandsWindOfEight_AndSmokesOutWithinAMinute()
        {
            var w = Heap(7); foreach (var p in w.parts) { p.flame = 1f; p.log.heat = 800f; p.log.charred = 0.9f; p.log.water = 0f; }
            Run(w, 60f, 8f); Assert.IsTrue(w.Burning, "8 m/s"); Run(w, 25f, 18f); Assert.IsFalse(w.Burning, "18 m/s");
            float Fumes() { float s = 0f; foreach (var p in w.parts) s += FireWood.Fumes(p); return s; }
            Run(w, 60f, 18f); Assert.Less(Fumes(), 0.1f * w.parts.Count, "blown-out wood hardly smokes after a minute");
        }

        [Test]
        public void GreenWoodDoesNotCatch_RainPutsOut()
        {
            var dry = Heap(4); var green = Heap(4, 0.8f); dry.parts[0].flame = green.parts[0].flame = 1f; dry.parts[0].log.heat = green.parts[0].log.heat = 600f; dry.parts[0].log.water = green.parts[0].log.water = 0f;
            Run(dry, 40f); Run(green, 40f); Assert.Greater(dry.parts[1].flame, 0.3f, "dry catches from its neighbour"); Assert.AreEqual(0f, green.parts[1].flame, "green does not");
            Run(dry, 60f, 0.3f, 1f); Assert.IsFalse(dry.Burning);
        }

        [Test]
        public void Fluid_BurnsRisesAndStaysFinite()
        {
            var cs = AssetDatabase.LoadAssetAtPath<ComputeShader>("Assets/TerrainGen/Shaders/Fire/FireFluid3D.compute"); if (!FireFluid3D.Ready(cs)) Assert.Ignore("needs compute shaders");
            using var f = new FireFluid3D(cs, Vector3.zero, new Vector3Int(20, 36, 20), Vector3.one * 0.08f, 2, null); using var cmd = new CommandBuffer();
            f.Add(FireFluid3D.Shape.Wood(new Vector3(0.6f, 0.15f, 0.8f), new Vector3(1f, 0.15f, 0.8f), 0.08f, 0.8f));
            for (int i = 0; i < 60; i++) { if (i == 30) f.MoveBy(new Vector3Int(1, 0, 0)); cmd.Clear(); f.Step(cmd, 1f / 60f); Graphics.ExecuteCommandBuffer(cmd); }
            var r = AsyncGPUReadback.Request(f.Velocity, 0, 0, 20, 0, 36, 0, 20, TextureFormat.RGBAFloat); r.WaitForCompletion(); Assert.IsFalse(r.hasError);
            float up = 0f; for (int z = 0; z < r.layerCount; z++) foreach (var v in r.GetData<Vector4>(z)) { Assert.IsFalse(float.IsNaN(v.y) || float.IsInfinity(v.y)); up = Mathf.Max(up, v.y); }
            Assert.Greater(up, 0.8f); Assert.Less(up, 8f); Assert.AreEqual(0.08f, f.Corner.x, 1e-5f);
            cmd.Clear(); f.Measure(cmd); Graphics.ExecuteCommandBuffer(cmd); var m = new uint[FireFluid3D.MeasureWords]; f.Measured.GetData(m); Assert.Greater(m[0], 0u, "it glows");
        }

        static Vector4[] Read(RenderTexture t, int w, int h, int d)
        {
            var r = AsyncGPUReadback.Request(t, 0, 0, w, 0, h, 0, d, TextureFormat.RGBAFloat); r.WaitForCompletion(); Assert.IsFalse(r.hasError); var all = new Vector4[w * h * d];
            for (int z = 0; z < d; z++) Unity.Collections.NativeArray<Vector4>.Copy(r.GetData<Vector4>(z), 0, all, z * w * h, w * h); return all;
        }

        [Test]
        public void SavingsDoNotChangeTheFire_TilesAndANewBox()
        {
            var cs = AssetDatabase.LoadAssetAtPath<ComputeShader>("Assets/TerrainGen/Shaders/Fire/FireFluid3D.compute"); if (!FireFluid3D.Ready(cs)) Assert.Ignore("needs compute shaders");
            Vector3 cell = Vector3.one * 0.08f; var n = new Vector3Int(20, 32, 20); using var whole = new FireFluid3D(cs, Vector3.zero, n, cell, 2, null) { tiles = false }; using var some = new FireFluid3D(cs, Vector3.zero, n, cell, 2, null); using var cmd = new CommandBuffer();
            foreach (var f in new[] { whole, some }) f.Add(FireFluid3D.Shape.Wood(new Vector3(0.6f, 0.15f, 0.8f), new Vector3(1f, 0.15f, 0.8f), 0.08f, 0.8f));
            for (int i = 0; i < 30; i++) { cmd.Clear(); whole.Step(cmd, 1f / 60f); some.Step(cmd, 1f / 60f); Graphics.ExecuteCommandBuffer(cmd); }
            Vector4[] a = Read(whole.Gas, 40, 64, 40), b = Read(some.Gas, 40, 64, 40); float off = 0f, most = 0f; for (int i = 0; i < a.Length; i++) { off = Mathf.Max(off, Mathf.Abs(a[i].x - b[i].x)); most = Mathf.Max(most, a[i].x); }
            Assert.Greater(most, 0.5f); Assert.Less(off, 0.05f, "only the tiles with gas");
            using var wide = new FireFluid3D(cs, new Vector3(-0.32f, 0f, -0.32f), new Vector3Int(28, 32, 28), cell, 2, null); cmd.Clear(); Assert.IsTrue(wide.TakeOver(cmd, some)); Graphics.ExecuteCommandBuffer(cmd);
            var c = Read(wide.Gas, 56, 64, 56); off = 0f; for (int z = 0; z < 40; z++) for (int y = 0; y < 64; y++) for (int x = 0; x < 40; x++) off = Mathf.Max(off, Mathf.Abs(c[x + 8 + 56 * (y + 64 * (z + 8))].x - b[x + 40 * (y + 64 * z)].x));
            Assert.Less(off, 1e-3f, "a wider box goes on with the same gas");
        }

        [Test]
        public void ShelterLampAndBlowOut()
        {
            float no = float.PositiveInfinity;
            Assert.AreEqual(Vector4.one, FireShelter.Column(Vector4.one * no)); Vector4 boulder = FireShelter.Column(new Vector4(1.4f, 1.4f, 1.6f, no)); Assert.Less(boulder.x, 0.35f, "behind a boulder"); Assert.Greater(boulder.w, 0.9f, "over it"); Assert.Greater(FireShelter.Column(new Vector4(1.4f, no, no, no)).x, 0.6f, "a small stone that far off");
            // measured in the fluid for a heap of 5 logs: 0.183 of the wind in the open, about 0.14 in a ring of stones, each flattened by the speed limit
            float Reach(float share, float w) => share * w / Mathf.Pow(1f + Mathf.Pow(0.64f * w / 7f, 4f), 0.25f); float holds = FireWood.Holds(1f);
            Assert.Less(FireSite.AtWood(Reach(0.183f, 10f), 10f, 7f), holds); Assert.Greater(FireSite.AtWood(Reach(0.183f, 13f), 13f, 7f), holds, "out in the open"); Assert.Less(FireSite.AtWood(Reach(0.14f, 14f), 14f, 7f), holds, "not in the ring"); Assert.AreEqual(6f, FireSite.AtWood(9f, 6f, 7f), "never more than there is");
            // the lamp: far above the flame's own light at night, next to nothing beside the sun, no darker when the flame grows
            Assert.Greater(FireEye.Opens(0.02f, 0.33f), 200f); Assert.Less(FireEye.Opens(1.8f, 0.33f), 12f); Assert.Greater(FireEye.Opens(0.02f, 0.6f) * 0.6f, FireEye.Opens(0.02f, 0.3f) * 0.3f);
        }

        [Test]
        public void LogIsHottestAndBurnsThroughWhereTheFireIs()
        {
            var w = new FireWood(); w.parts.Add(new FireWood.Part { log = FireLog.Of(1, new Vector3(-0.5f, 0.1f, 0f), new Vector3(0.5f, 0.1f, 0f), 0.04f), gasKnown = true, gas = new Vector4(0.1f, 0.1f, 0.9f, 1.1f), gasFrom = Vector3.down });
            var p = w.parts[0]; p.Size(); p.log.heat = 600f; p.flame = 1f; for (int i = 0; i < 900; i++) { p.flame = 1f; w.Tick(0.1f, 0f); } var l = p.log;
            Assert.Greater(l.heats.w, l.heats.x + 200f, "hot at the end in the flames"); Assert.Greater(l.chars.w, l.chars.x); Assert.Less(l.lefts.w, l.lefts.x, "and there it burns through"); Assert.Less(l.hotSide.y, -0.8f);
            Assert.AreEqual(l.heat, l.heats.w, 0.12f * l.heat); Assert.AreEqual(l.wood / p.wood0, 0.25f * (l.lefts.x + l.lefts.y + l.lefts.z + l.lefts.w), 0.02f, "on the whole as much as before");
        }

        [Test]
        public void HeldStickCatchesFromTheHeap()
        {
            var w = Heap(3); foreach (var p in w.parts) p.flame = 1f; Vector3 over = new Vector3(0f, 0.3f, 0.09f), away = new Vector3(2f, 0.3f, 0f); Assert.Greater(w.HeatAt(over), 2e4f); Assert.Less(w.HeatAt(away), 1f);
            var stick = new FireWood(); var tip = new FireWood.Part { log = FireLog.Of(1, over, over + Vector3.right * 0.05f, 0.012f, 0.12f, 3f) }; tip.Size(); stick.parts.Add(tip);
            for (int i = 0; i < 300 && !stick.Burning; i++) { tip.heated = w.HeatAt(over); stick.Tick(0.1f, 0f); } Assert.IsTrue(stick.Burning, "within half a minute in the flames");
        }

        static SmokeColumn Smoke(float wind, float seconds)
        {
            var c = new SmokeColumn(); Vector3 ten = new Vector3(wind, 0f, 0f), went = Vector3.zero; const float dt = 1f / 30f;
            for (float t = 0f; t < seconds; t += dt) { went += ten * dt; float now = t; c.Feed(new Vector3(0f, 1.4f, 0f), 0.3f, 0.5f, 25f, Vector3.right, dt); c.Step(dt, p => FireWind.Of(ten, went, 0.5f, p, 0f, now)); }
            return c;
        }

        [Test]
        public void SmokeGoesHighAndBendsWithTheWind_AndEndsThin()
        {
            foreach (float wind in new[] { 0f, 4f })
            {
                var c = Smoke(wind, 80f); float top = 0f, far = 0f; foreach (var p in c.puffs) { top = Mathf.Max(top, p.at.y); far = Mathf.Max(far, p.at.x); Assert.IsFalse(float.IsNaN(p.at.x + p.at.y + p.at.z)); }
                Assert.Greater(top, wind > 0f ? 15f : 35f, "tens of metres"); if (wind > 0f) Assert.Greater(far, 2f * top, "far down the wind");
                Assert.LessOrEqual(c.puffs.Count, SmokeColumn.Most + 1); var seen = new System.Collections.Generic.List<SmokeColumn.Seen>(); Assert.Greater(c.Show(seen, 0.002f, Vector3.zero, Vector3.zero), 4);
            }
        }

        [Test]
        public void SmokeEndsSoftly_AndACloudTakesItIn()
        {
            var c = new SmokeColumn(); c.Begin(Vector3.zero, 0.3f); for (int i = 0; i < 240; i++) { c.Feed(Vector3.zero, 0.3f, i < 120 ? 0.5f : 0f, i < 120 ? 20f : 0f, new Vector3(1f, 0f, 0f), 1f / 30f); c.Step(1f / 30f, p => new Vector3(1f, 0f, 0f)); }
            var seen = new System.Collections.Generic.List<SmokeColumn.Seen>(); int n = c.Show(seen, 0f, Vector3.zero, Vector3.zero); Assert.Greater(n, 5); float most = 0f; foreach (var s in seen) most = Mathf.Max(most, s.across.w);
            Assert.Greater(most, 0f); Assert.Less(seen[0].across.w, 0.02f * most, "where the fire was"); Assert.Less(seen[n - 1].across.w, 0.02f * most, "the top"); Assert.Less(seen[n - 2].across.w, 0.75f * most, "not over one piece only");
            Vector3 mid = new Vector3(0f, 7f, 0f); Assert.AreEqual(1f, SmokeColumn.Taken(new Vector3(1f, -0.4f, 0f), mid, 10f, 15f, 6f, 1f), 1e-3f, "below its foot as well"); Assert.AreEqual(0f, SmokeColumn.Taken(new Vector3(6f, 1f, 0f), mid, 10f, 15f, 6f, 1f), 1e-3f); Assert.AreEqual(0f, SmokeColumn.Taken(mid, mid, 10f, 15f, 6f, 0f), 1e-3f, "the cloud has gone");
        }

        [Test]
        public void BurningFuelFlaresUpAtOnce()
        {
            bool Wall(Vector3 from, Vector3 way, float far, out Vector3 at, out Vector3 n, out FuelOn on) { n = Vector3.left; on = FuelOn.Stone; at = from; if (way.x < 1e-3f) return false; float t = (2f - from.x) / way.x; at = from + t * way; return t >= 0f && t < far; }
            var f = new FuelFilm(); Assert.IsTrue(f.Spill(Wall, new Vector3(2f, 1.2f, 0f), Vector3.left, new Vector3(6f, 0f, 0f), 0.5f, true, 3f)); float most = 0f; foreach (var s in f.spots) most = Mathf.Max(most, s.flame); Assert.Greater(most, 0.6f, "in the first picture, not after a second");
        }

        [Test]
        public void LampsNearACloud_FourAtMost_AndNoLightIsLost()
        {
            SmokeLamps.Lamp At(float x, float z, float light, float reach) => new SmokeLamps.Lamp { at = new Vector3(x, 1f, z), light = new Vector3(light, 0.4f * light, 0.1f * light), reach = reach, a = 1f }; Vector3 mid = new Vector3(0f, 1f, 0f); var to = new SmokeLamps.Lamp[4];
            var all = new System.Collections.Generic.List<SmokeLamps.Lamp> { At(-9f, 0f, 20f, 30f), At(-9.5f, 0.5f, 20f, 30f), At(12f, 0f, 20f, 30f), At(0f, 40f, 500f, 30f) };
            Assert.AreEqual(2, SmokeLamps.Choose(all, mid, 8f, 0.001f, null, to), "two of one fire are one lamp, and one is out of reach"); Assert.AreEqual(40f, to[0].light.x, 1e-3f); Assert.Less(to[0].at.x, -9f); Assert.AreEqual(12f, to[1].at.x, 1e-3f);
            all.Clear(); for (int i = 0; i < 6; i++) { float a = i * Mathf.PI / 3f; all.Add(At(12f * Mathf.Cos(a), 12f * Mathf.Sin(a), 20f, 60f)); }
            Assert.AreEqual(4, SmokeLamps.Choose(all, mid, 8f, 0.001f, null, to)); float sum = 0f; foreach (var l in to) sum += l.light.x; Assert.AreEqual(120f, sum, 0.5f, "what is over shines from the nearest direction");
        }

        [Test]
        public void LightningOnSmoke_CloseStandsOut_FarHardlyShows()
        {
            Vector3 blue = new Vector3(0.66f, 0.78f, 1f); float night = 10.7f, near = SmokeLamps.Shown(0.09f * night * blue, night, 10f).z, far = SmokeLamps.Shown(0.003f * night * blue, night, 10f).z; Assert.Greater(near, 1.5f); Assert.Less(near, 5f); Assert.Less(far, 0.02f, "less than the moon's 0.04");
        }

        [Test]
        public void ABigFiresSmokeIsOneTube_WithoutFolds_AndEverySquareHasItsPieces()
        {
            var c = new SmokeColumn(); c.Begin(new Vector3(0f, 10f, 0f), 1.8f); for (int i = 0; i < 1800; i++) { c.Feed(new Vector3(0f, 10f, 0f), 1.8f, 40f, 3000f * Mathf.Clamp01(i / 600f), new Vector3(0.2f, 0f, 0.8f), 1f / 30f); c.Step(1f / 30f, p => new Vector3(0.3f, 0f, 0f)); }
            Assert.GreaterOrEqual(c.Pull(new Vector3(3f, 8.5f, 0f), 0.4f, 260f), 0f, "a flame in the same crown"); Assert.Less(c.Pull(new Vector3(8f, 10f, 0f), 3f, 3000f), 0f, "the next tree");
            var seen = new System.Collections.Generic.List<SmokeColumn.Seen>(); int n = c.Show(seen, 0f, Vector3.zero, Vector3.zero); Assert.Greater(n, 6);
            for (int i = 0; i + 1 < n; i++) { Vector3 a = seen[i].at, b = seen[i + 1].at; Assert.Greater(Vector3.Dot(b - a, seen[i].across), 0f, "piece " + i); Assert.Greater(Vector3.Dot(b - a, seen[i + 1].across), 0f, "piece " + i); }
            // every piece is in the list of each square where it may be seen
            var pieces = new System.Collections.Generic.List<Vector2>(); for (int i = 0; i + 1 < n; i++) pieces.Add(new Vector2(i, 0f)); Vector3 eye = new Vector3(5f, 25f, -30f); var view = Matrix4x4.Scale(new Vector3(1f, 1f, -1f)) * Matrix4x4.Translate(-eye); var p = Matrix4x4.identity; p.m00 = 1f; p.m11 = 16f / 9f;
            var tiles = new SmokeTiles(); tiles.Begin(320, 180, eye, view, p); tiles.Fill(0, seen, pieces, 1e9f, 2e9f, false); tiles.Fill(1, seen, pieces, 0f, 1e9f, false); Assert.AreEqual(0, tiles.from[1]); int looked = 0;
            for (int i = 0; i + 1 < n; i++) for (int s = 0; s < 40; s++)
            {
                Vector3 side = seen[i].side, other = Vector3.Cross(seen[i].across, side); float turn = s * 0.7f, r = 1.2f * Mathf.Min(seen[i].at.w, seen[i + 1].at.w); Vector3 at = Vector3.Lerp(seen[i].at, seen[i + 1].at, s / 40f) + (side * Mathf.Cos(turn) + other * Mathf.Sin(turn)) * r, d = at - eye; float x = (0.5f + 0.5f * d.x / d.z) * 320f, y = (0.5f + 0.5f * p.m11 * d.y / d.z) * 180f;
                if (d.z < 0.1f || x < 0f || x >= 320f || y < 0f || y >= 180f) continue; int want = (int)(x / 16f) | (int)(y / 16f) << 16; bool there = false; for (int t = 0; t < tiles.count; t++) if (tiles.tiles[t].x == want) for (int k = 0; k < (tiles.tiles[t].y & 255); k++) there |= tiles.list[(tiles.tiles[t].y >> 8) + k] == i; Assert.IsTrue(there, "piece " + i); looked++;
            }
            Assert.Greater(looked, 50);
        }

        [Test]
        public void GaleAndRain_LeaveALargeFireInStillAirAsItWas()
        {
            Assert.AreEqual(0f, FireBlast.Gale(0f)); Assert.AreEqual(0f, FireBlast.Gale(5f)); Assert.AreEqual(1f, FireBlast.Gale(13f), 1e-4f); Assert.AreEqual(1f, FireBlast.Rained(5f, 0f));
            Assert.Less(FireBlast.Rained(3f, 1f), 0.4f); Assert.Greater(FireBlast.Rained(100f, 1f), 0.95f); Assert.Less(FireBlast.Rained(5f, 0.8f), FireBlast.Rained(5f, 0.3f));
        }

        [Test]
        public void ALargeFiresPlume_FewPlacesWithAllTheHeat_LeansAndGoesOver()
        {
            var from = new System.Collections.Generic.List<FireBlast.Spot>(); float all = 0f; for (int i = 0; i < 900; i++) { var p = new FireBlast.Spot { at = new Vector3(i * 0.37f % 16f, 9f + i * 0.71f % 5f, i * 0.93f % 7f), kw = 5f + i % 40 }; all += p.kw; from.Add(p); }
            var to = new System.Collections.Generic.List<FireBlast.Spot>(); FireBlast.Gather(from, to); float sum = 0f; foreach (var p in to) sum += p.kw; Assert.LessOrEqual(to.Count, 256); Assert.Greater(to.Count, 60); Assert.AreEqual(all, sum, 0.01f * all);
            // one of which only the middle is known burns at several places within its width; a row of fires has room around it
            to.Clear(); FireBlast.Strew(Vector3.zero, 2f, 1000f, to); sum = 0f; foreach (var p in to) { sum += p.kw; Assert.Less(p.at.magnitude, 2.4f); } Assert.Greater(to.Count, 6); Assert.AreEqual(1000f, sum, 120f); Assert.Greater(FireBlast.WideOf(9000f, 13f), 1.6f * 26f);
            Assert.Greater(FireBlast.WayOf(Vector3.zero, 25f).y, 0.999f); Vector3 way = FireBlast.WayOf(new Vector3(10f, 0f, 0f), 25f); Assert.That(way.x, Is.InRange(0.6f, 0.85f));
            // the far smoke is not seen in the box, and all of it beyond; without the fluid it is all there is
            var q = new FireBlast.Plume { axis = Vector3.up, side = Vector3.right, share = 1f }; q.boom = new FireBlast.Boom { L = 3f, plume = q, box = new Vector4(-4f, -1f, -4f, 8f / 48f) }; Assert.AreEqual(1f, FireBlast.Beyond(q, Vector3.zero)); Assert.AreEqual(0f, q.Shown); Assert.AreEqual(0.5f, q.Along(new Vector3(0f, 15f, 0f), out bool inside), 0.001f); Assert.IsTrue(inside); q.Along(new Vector3(13f, 15f, 0f), out inside); Assert.IsFalse(inside);
            // a house goes from the ground's map, a hill stays
            var map = new float[32 * 32]; var low = new float[32 * 32]; for (int z = 0; z < 32; z++) for (int x = 0; x < 32; x++) map[z * 32 + x] = 0.5f * x + (x > 13 && x < 17 && z > 13 && z < 17 ? 8f : 0f); FireBlast.Open(map, low, 32, 3); Assert.Less(low[15 * 32 + 15], 9.1f); Assert.AreEqual(12f, low[5 * 32 + 24], 0.01f);
        }

        [Test]
        public void HotAirLeansWithTheWind()
        {
            Vector3 over = new Vector3(0f, 1.5f, 0f), lee = new Vector3(1.5f, 1.2f, 0f), wind = new Vector3(4f, 0f, 0f);
            Assert.Greater(FireHeat.Plume(over, 25f, Vector3.zero), 1000f); Assert.Less(FireHeat.Plume(over, 25f, wind), 0.3f * FireHeat.Plume(over, 25f, Vector3.zero)); Assert.Greater(FireHeat.Plume(lee, 25f, wind), 10f * FireHeat.Plume(lee, 25f, Vector3.zero) + 100f);
        }

        [Test]
        public void ScreenRectAndRayBudget()
        {
            Matrix4x4 clip = Matrix4x4.Perspective(60f, 1f, 0.1f, 100f) * Matrix4x4.Scale(new Vector3(1f, 1f, -1f));      // a camera at 0 looking along +z
            Assert.IsTrue(FireRenderer.RectOf(new Vector3(-1f, -1f, 9f), Vector3.one * 2f, clip, 1000, 1000, out var r)); Assert.AreEqual(500f, r.center.x, 1.5f); Assert.AreEqual(192f, r.width, 4f);
            Assert.IsTrue(FireRenderer.RectOf(-Vector3.one, Vector3.one * 2f, clip, 1000, 1000, out r)); Assert.AreEqual(1000, r.width, "inside it: the whole picture");
            Assert.IsFalse(FireRenderer.RectOf(new Vector3(0f, 0f, -9f), Vector3.one, clip, 1000, 1000, out r));
            Assert.AreEqual(1, FireRenderer.ScaleFor(100000, 170000)); Assert.AreEqual(2, FireRenderer.ScaleFor(400000, 170000)); Assert.AreEqual(4, FireRenderer.ScaleFor(2073600, 170000));
        }
    }
}

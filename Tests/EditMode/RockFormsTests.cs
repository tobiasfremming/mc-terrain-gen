using System;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

// The landforms of rock: what a chunk is filled with is what a single point says, loose pieces go, and none stands where its climate is wrong
public class RockFormsTests
{
    static readonly RockForm.Kind[] kKinds = new List<RockForm.Kind>(Array.ConvertAll(RockForms.kRules, r => r.kind)) { RockForm.Kind.Rift }.ToArray();
    static float Land(RockForm.Kind k, float x, float z) => RockForms.IsSea(k) ? -40f : 3f * TerrainNoise.Fbm(x / 300f, z / 300f, 3, 5u);

    static bool Large(RockForm.Kind k) => k == RockForm.Kind.Canyon || k == RockForm.Kind.MediHills;      // these lay out a map of themselves first

        // The hills you stand on lost their map as soon as three other landforms had made theirs, and made it again on the main thread: four seconds
        [Test] public void TheLandformYouStandOnKeepsItsMap()
        {
            int keeps = Tabled.Keeps; Tabled.Keeps = 3; try {
            const System.Reflection.BindingFlags own = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance; var map = typeof(Tabled).GetField("_map", own); var used = typeof(Tabled).GetField("_used", own);
            var here = new MediHills(11); float h = here.Ground(40f, 60f, 0f); var first = map.GetValue(here); Assert.IsNotNull(first, "it has a map"); var left = new MediHills(12); left.Ground(0f, 0f, 0f); used.SetValue(left, System.Environment.TickCount - 90000);
            for (int k = 0; k < 3; k++) { new MediHills(20 + k).Ground(0f, 0f, 0f); Assert.AreEqual(h, here.Ground(40f, 60f, 0f)); } Assert.AreSame(first, map.GetValue(here), "in use: kept"); Assert.IsNull(map.GetValue(left), "left long ago: gone"); Assert.AreEqual(new MediHills(12).Ground(5f, 5f, 0f), left.Ground(5f, 5f, 0f), "and the same when made again");
            used.SetValue(left, System.Environment.TickCount - 90000); used.SetValue(here, System.Environment.TickCount - 1000); here.Ground(1f, 1f, 0f); Assert.IsNull(map.GetValue(left), "goes without a new one being made, too"); Assert.AreSame(first, map.GetValue(here));
            } finally { Tabled.Keeps = keeps; }
        }

    [Test] public void AtItsEdgeEachIsTheLandAndNoRockIsThere()
    {
        foreach (var k in kKinds) for (int seed = 1; seed < (Large(k) ? 2 : 9); seed++)
        {
            var f = RockForms.Make(k, seed * 7919); for (int i = 0; i < 48; i++) { float a = i * 0.1309f, x = 0.998f * f.reach * Mathf.Cos(a), z = 0.998f * f.reach * Mathf.Sin(a), l = Land(k, x, z), g = f.Ground(x, z, l); Assert.AreEqual(l, g, 0.35f, $"{k} {seed}: a step in the ground at its edge"); for (float y = g + 0.5f; y < f.high; y += 7f) Assert.Greater(f.Rock(new Vector3(x, y, z), l, 1f, out _), 0f, $"{k} {seed}: rock at its edge, {y:0} m up"); }
        }
    }
    [Test] public void NoRockIsHigherThanItSays()
    {
        var r = new System.Random(3); foreach (var k in kKinds) for (int seed = 1; seed < (Large(k) ? 2 : 5); seed++) { var f = RockForms.Make(k, seed * 104729); for (int i = 0; i < 1500; i++) { float a = 6.2832f * (float)r.NextDouble(), q = f.reach * Mathf.Sqrt((float)r.NextDouble()), x = q * Mathf.Cos(a), z = q * Mathf.Sin(a), l = Land(k, x, z); Assert.Greater(f.Rock(new Vector3(x, f.high + 1f, z), l, 1f, out _), 0f, $"{k} {seed} at {x:0} {z:0}"); Assert.Less(f.Ground(x, z, l), f.high, $"{k} {seed}: ground"); } }
    }
    [Test] public void NoneReachesFurtherThanItsRule()
    {
        foreach (var r in RockForms.kRules) for (int i = 0; i < 40; i++) Assert.LessOrEqual(RockForms.Make(r.kind, r.Seed(i * 26107 & 0xFFFFF)).reach, r.reach, $"{r.kind}");
    }
    [Test] public void TheSameSeedIsTheSamePlaceInAnyOrder()
    {
        foreach (var k in kKinds)
        {
            RockForm a = RockForms.Make(k, 77), b = RockForms.Make(k, 77), other = RockForms.Make(k, 78); var p = new Vector3[600]; var r = new System.Random(8); for (int i = 0; i < p.Length; i++) p[i] = new Vector3((float)(r.NextDouble() - 0.5) * a.reach, (float)r.NextDouble() * a.high * 0.7f, (float)(r.NextDouble() - 0.5) * a.reach); var d = new float[p.Length]; for (int i = 0; i < p.Length; i++) d[i] = a.Rock(p[i], Land(k, p[i].x, p[i].z), 0.5f, out _); int same = 0;
            for (int i = p.Length - 1; i >= 0; i--) { float l = Land(k, p[i].x, p[i].z), o = other.Rock(p[i], l, 0.5f, out _); Assert.AreEqual(d[i], b.Rock(p[i], l, 0.5f, out _), $"{k}"); if (o == d[i]) same++; } Assert.Less(same, p.Length / 2, $"{k}: another seed gives another one");
        }
    }

    // The seeds of the world are large: added to a place in a noise they once left it only steps of 20 to 85 m, and the islands got straight edges
    [Test] public void WithTheLargeSeedsOfTheWorldTheShallowsHaveNoSteps()
    {
        foreach (var k in new[] { RockForm.Kind.MediIsland, RockForm.Kind.ThaiIsland, RockForm.Kind.Chalk }) foreach (int seed in new[] { 11, 903217 })
        {
            var f = RockForms.Make(k, seed); float most = 0f; for (int line = -4; line <= 4; line++) { float was = float.NaN; for (float x = -f.reach; x < f.reach; x += 0.25f) { float h = f.Ground(x, 47f * line, -60f); if (h > -40f && h < -1f && was > -40f && was < -1f) most = Mathf.Max(most, Mathf.Abs(h - was)); was = h; } } Assert.Less(most, 1.5f, k + " " + seed);
        }
    }
    // Cliffs round most of a Mediterranean island, and somewhere a way down to the sea
    [Test] public void AMediterraneanIslandSlopesToTheSeaInPlacesOnly()
    {
        int tipped = 0, cut = 0; foreach (int seed in new[] { 1, 2, 3, 11, 77, 903217, 475327, 31337 })
        {
            var f = new MediIsland(seed); if (f.Tipped) tipped++; else cut++; int low = 0; const int n = 120; for (int i = 0; i < n; i++)
            {
                float a = i * 6.2832f / n, c = Mathf.Cos(a), s = Mathf.Sin(a), r = f.reach; while (r > 30f && f.Foot(r * c, r * s) <= 0f) r -= 2f; r -= 14f; if (f.Foot(r * c, r * s) < 9f) low++;
            }
            float share = low / (float)n; Assert.Greater(share, 0.04f, seed + ": no way down"); Assert.Less(share, f.Tipped ? 0.4f : 0.24f, seed + ": slopes nearly everywhere");
        }
        Assert.Greater(tipped, 0); Assert.Greater(cut, 0);
    }
    [Test] public void ASmallIslandIsLowAndHasNoCliffs()
    {
        for (int i = 0; i < 12; i++)
        {
            var f = new MediIsland(MediIsland.kSmall + i * 26107); Assert.IsTrue(f.Small); Assert.Less(f.high, 38f, i + ""); int steps = 0, steep = 0; float top = 0f; for (int k = 0; k < 60; k++) { float a = k * 0.10472f, c = Mathf.Cos(a), s = Mathf.Sin(a), was = 0f; for (float r = f.reach; r > 0f; r -= 4f) { float y = f.Foot(r * c, r * s); top = Mathf.Max(top, y); if (was > 0f && y > 0f) { steps++; if (Mathf.Abs(y - was) > 7f) steep++; } was = y; } } Assert.Less(steep, 0.01f * steps, i + ": cliffs"); Assert.Greater(top, 3f, i + ": hardly out of the water");
            Assert.Greater(f.Giants.Count, 3, i + ": boulders"); foreach (var o in f.Giants) { float bed = f.Ground(o[0], o[2], -60f); Assert.Less(o[1] - 0.6f * o[3], bed, i + ": a boulder floats"); Assert.Less(f.Rock(new Vector3(o[0], 0.2f, o[2]), -60f, 0.5f, out _), 0f, i + ": a boulder under water"); }
        }
    }
    // All that people made lies round their hamlets, and some hills have nobody
    [Test] public void FieldsAndTerracesLieRoundHamletsOnly()
    {
        int none = 0, fields = 0, walls = 0, terraces = 0, trees = 0; for (int seed = 1; seed <= 12; seed++)
        {
            var f = (MediHills)RockForms.Make(RockForm.Kind.MediHills, seed * 7717); if (f.Hamlets.Length == 0) none++; if (seed > 3) continue; var r = new System.Random(seed); for (int i = 0; i < 16000; i++)
            {
                float x = (float)(r.NextDouble() - 0.5) * 2400f, z = (float)(r.NextDouble() - 0.5) * 2400f, near = 1e9f; foreach (var h in f.Hamlets) near = Mathf.Min(near, (new Vector2(x, z) - h.at).magnitude / h.reach); bool field = f.PlotAt(x, z, out var p) && p.share > 0f, wall = f.Wall(x, z, out float off, out float foot, out float top) && off < 0.3f; if (field && p.share > 0.3f) { fields++; if (f.Tree(x, z, (float)r.NextDouble(), 0.5f, out _) != MediHills.Plant.None) trees++; } if (wall) { if (field) walls++; else { terraces++; Assert.Greater(top - foot, 0.5f); } Assert.Less(top - foot, 2.6f); }
                if (near > 1.5f) { Assert.False(field); Assert.False(wall); }
            }
        }
        Assert.Greater(none, 0); Assert.Less(none, 8); Assert.Greater(fields, 50); Assert.Greater(walls, 5); Assert.Greater(terraces, 20); Assert.Less(trees, 0.02f * fields);
    }
    // The walls from afar stand where the stones of the near ones lie, and nothing is sown in a wall
    [Test] public void WallsStandOnTheBordersOfTheFields()
    {
        MediHills f = null; for (int seed = 1; f == null; seed++) { var g = (MediHills)RockForms.Make(RockForm.Kind.MediHills, seed * 7717); foreach (var h in g.Hamlets) if (h.fields) f = g; }
        int found = 0; for (int j = -40; j < 40; j++) for (int i = -30; i < 30; i++) { if (!f.Border(i, j, true, out float gap)) continue; float t = gap < 0.5f ? 0.85f : 0.15f; var at = f.Place(i, j + t); f.GridAt(at.x, at.y, out float u, out float v); Assert.AreEqual(i, u, 0.01f); Assert.AreEqual(j + t, v, 0.01f); if (at.magnitude > 1100f || !f.PlotAt(at.x, at.y, out var p) || p.share < 0.95f) continue; Assert.True(f.Wall(at.x, at.y, out float off, out _, out _)); Assert.Less(off, 0.2f); Assert.Less(p.edge, 0.6f); found++; } Assert.Greater(found, 5);
    }
    [Test] public void HutsOfAScatteredSettlementDoNotTouch()
    {
        for (uint seed = 1; seed < 30; seed++) { int want = 1 + (int)(seed % 14u); var v = StoneVillage.Scattered(seed * 977u, want); Assert.Greater(v.houses.Count, want * 2 / 3); for (int i = 0; i < v.houses.Count; i++) { var a = v.houses[i]; Assert.Less(a.at.magnitude, v.yard); for (int j = 0; j < i; j++) { var b = v.houses[j]; Assert.Greater((a.at - b.at).magnitude, a.hut.room + a.hut.wall + b.hut.room + b.hut.wall); } } }
    }
    // The land a village and its fields stand on leans, and the walls have to stand on it all the same
    [Test] public void WallsFollowTheLeanOfTheLand()
    {
        MediHills f = null; for (int seed = 1; f == null; seed++) { var g = (MediHills)RockForms.Make(RockForm.Kind.MediHills, seed * 7717); foreach (var h in g.Hamlets) if (h.fields) f = g; } f.level = 40f; f.leanX = 0.01f; f.leanZ = -0.02f; int some = 0; var at = f.Hamlets[0].at; for (int k = 0; k < 40 && some < 300; k++)
        {
            float a = k * 2.4f, d = f.Hamlets[0].yard + 15f + 4f * k; foreach (var (_, stones) in WorldFields.Stonework(f, Mathf.Floor((at.x + d * Mathf.Cos(a)) / 16f) * 16f, Mathf.Floor((at.y + d * Mathf.Sin(a)) / 16f) * 16f, true, new Vector3(0f, f.level, 0f)).kinds) foreach (var q in stones) { some++; float over = q.at.y - f.Level(q.at.x, q.at.z) - f.Foot(q.at.x, q.at.z); Assert.Greater(over, -3f); Assert.Less(over, 3f); }
        }
        Assert.Greater(some, 100);
    }
    // What stands in the sea stands on its floor, however deep that is, and boulders carry nothing green
    [Test] public void RocksInTheSeaReachItsFloor()
    {
        foreach (var kind in new[] { RockForm.Kind.MediIsland, RockForm.Kind.ThaiIsland }) for (int seed = 1; seed <= 3; seed++)
        {
            var f = RockForms.Make(kind, seed * 7717); var r = new System.Random(seed); int some = 0, open = 0; for (int i = 0; i < 1500; i++)
            {
                float x = (float)(r.NextDouble() - 0.5) * 1.6f * f.reach, z = (float)(r.NextDouble() - 0.5) * 1.6f * f.reach, bed = f.Ground(x, z, -140f), gap = 0f; if (bed > -4f || f.Rock(new Vector3(x, -1f, z), -140f, 0.5f, out _) >= 0f) continue; some++; for (float y = -1.5f; y > bed; y -= 1f) if (f.Rock(new Vector3(x, y, z), -140f, 0.5f, out _) >= 0f) gap++; if (gap > 9f) open++;
            }
            Assert.LessOrEqual(open, 0.03f * some + 1f, kind + " " + seed + " of " + some);
        }
    }
    // Every hut stands on a lane and none in one; the lanes hang together with the square and lead out
    [Test] public void LanesReachEveryHutAndNoneIsInTheWay()
    {
        for (uint seed = 1; seed < 40; seed++)
        {
            int want = 6 + (int)(seed % 9u); var v = StoneVillage.Scattered(seed * 1237u, want); Assert.Greater(v.lanes.Count, 1); foreach (var h in v.houses) { float r = h.hut.room + h.hut.wall, a = h.turn * Mathf.Deg2Rad, d = v.Street(h.at) - r; Assert.Greater(d, 0.2f); bool sees = false; for (float k = 0f; k < 5f; k += 0.2f) sees |= v.Street(h.at + (r + k) * new Vector2(Mathf.Sin(a), Mathf.Cos(a))) < 0f; Assert.IsTrue(sees, "no lane before the door"); }
            var out1 = v.gate * (v.yard + 2.5f); Assert.Less(v.Street(out1), 0f); foreach (var l in v.lanes) { bool joins = (l.a - v.hearth).magnitude < 0.01f; foreach (var o in v.lanes) joins |= (o.b - l.a).magnitude < 0.01f; Assert.IsTrue(joins); }
            foreach (var w in v.walls) for (int k = 0; k <= 10; k++) Assert.Greater(v.Street(Vector2.Lerp(w.a, w.b, k / 10f)), 0f, "a wall across a lane");
        }
    }
    // The shores' climate is that of the islands; what stands in RockForms.Above has a colour for each kind
    [Test] public void AShoreHasTheClimateOfItsIslands()
    {
        var c = new SiteConditions { summer = 24f, winter = 10f, rain = 600f, mean = 17f }; Assert.Greater(RockForms.Fit(RockForm.Kind.MediShore, c, 0f, 0f), 0.9f); Assert.AreEqual(RockForms.Fit(RockForm.Kind.MediIsland, c, 0f, 0f), RockForms.Fit(RockForm.Kind.MediShore, c, 0f, 0f)); c.winter = -8f; Assert.Zero(RockForms.Fit(RockForm.Kind.MediShore, c, 0f, 0f));
    }
    [Test] public void RiftsOnlyStandInTheWorldTheyWereWorkedOutFor()
    {
        var world = new byte[28 + 8]; BitConverter.GetBytes(2).CopyTo(world, 4); BitConverter.GetBytes(2).CopyTo(world, 8); for (int i = 0; i < 8; i++) world[28 + i] = (byte)(i + 1); uint sum = 0; for (int i = 0; i < 4; i++) sum += BitConverter.ToUInt16(world, 28 + 2 * i);
        var p = new byte[12 + 16]; p[0] = (byte)'P'; p[3] = (byte)'1'; BitConverter.GetBytes(sum).CopyTo(p, 4); BitConverter.GetBytes(1).CopyTo(p, 8); BitConverter.GetBytes(1234f).CopyTo(p, 12); var o = RockForms.Parting(p, world); Assert.AreEqual(1, o.Count); Assert.AreEqual(1234f, o[0].x); world[30]++; Assert.IsNull(RockForms.Parting(p, world), "another world"); Assert.IsNull(RockForms.Parting(null, world));
    }
    [Test] public void NoCliffRoughnessHangsOverTheHills()
    {
        var f = RockForms.Make(RockForm.Kind.MediHills, 5); var r = new System.Random(4); for (int i = 0; i < 3000; i++) { float x = (float)(r.NextDouble() - 0.5) * 2000f, z = (float)(r.NextDouble() - 0.5) * 2000f, most = float.MinValue; for (int k = 0; k < 9; k++) most = Mathf.Max(most, f.Ground(x + 5f * (k % 3 - 1), z + 5f * (k / 3 - 1), 0f)); Assert.Greater(f.Rock(new Vector3(x, most + 22f, z), 0f, 1f, out _), 0f, $"rock 22 m over all ground around {x:0} {z:0}"); }
    }

    [Test] public void NothingGrowsInTheWrongClimate()
    {
        SiteConditions C(float mean, float swing, float rain, float height) => new SiteConditions { mean = mean, summer = mean + swing, winter = mean - swing, rain = rain, height = height }; float F(RockForm.Kind k, SiteConditions c, float canyon = 0f, float dolomite = 0f) => RockForms.Fit(k, c, canyon, dolomite);
        SiteConditions hotSea = C(27f, 1f, 1700f, -80f), mildSea = C(17f, 5f, 600f, -80f), coldSea = C(-4f, 8f, 600f, -80f), desert = C(18f, 9f, 220f, 200f), wetHills = C(17f, 8f, 1400f, 500f), alps = C(4f, 9f, 1000f, 700f), tropics = C(24f, 3f, 1600f, 60f), arctic = C(-15f, 12f, 200f, 100f);
        Assert.Greater(F(RockForm.Kind.Chalk, C(10f, 5f, 850f, -60f)), 0.8f); Assert.Zero(F(RockForm.Kind.Chalk, hotSea)); Assert.Zero(F(RockForm.Kind.Chalk, coldSea)); Assert.Greater(F(RockForm.Kind.Canyon, desert, 1f), 0.8f); Assert.Zero(F(RockForm.Kind.Canyon, desert), "other rock"); Assert.Greater(F(RockForm.Kind.MediHills, C(17f, 8f, 600f, 90f)), 0.8f); Assert.Zero(F(RockForm.Kind.MediHills, arctic)); Assert.Greater(F(RockForm.Kind.ThaiIsland, hotSea), 0.8f); Assert.Zero(F(RockForm.Kind.ThaiIsland, mildSea)); Assert.Greater(F(RockForm.Kind.MediIsland, mildSea), 0.8f); Assert.Zero(F(RockForm.Kind.MediIsland, hotSea)); Assert.Zero(F(RockForm.Kind.MediIsland, coldSea)); Assert.Greater(F(RockForm.Kind.Mesa, desert, 1f), 0.8f); Assert.Zero(F(RockForm.Kind.Mesa, desert), "no sandstone"); Assert.Zero(F(RockForm.Kind.Mesa, wetHills, 1f), "too wet");
        Assert.Greater(F(RockForm.Kind.Pillars, wetHills), 0.8f); Assert.Zero(F(RockForm.Kind.Pillars, desert)); Assert.Greater(F(RockForm.Kind.Dolomite, alps, 0f, 1f), 0.8f); Assert.Zero(F(RockForm.Kind.Dolomite, alps), "other rock"); Assert.Greater(F(RockForm.Kind.Karst, tropics), 0.8f); foreach (var k in kKinds) Assert.Zero(F(k, arctic, 1f, 1f), $"{k} in the ice"); var hot = desert; hot.boils = 0.5f; Assert.Zero(F(RockForm.Kind.Mesa, hot, 1f), "ground that boils");
    }

    [Test] public void LoosePiecesGoAndGroundStays()
    {
        const int n = 20; float At(int x, int y, int z) => y < 4 ? 1f : x >= 5 && x < 8 && y >= 10 && y < 13 && z >= 5 && z < 8 ? 1f : x >= 14 && y >= 10 && y < 13 && z >= 5 && z < 8 ? 1f : -1f;      // ground, a block in the air, and one that goes on outside for ever
        var d = new float[n * n * n]; for (int z = 0; z < n; z++) for (int y = 0; y < n; y++) for (int x = 0; x < n; x++) d[(z * n + y) * n + x] = At(x, y, z); Assert.AreEqual(27, LoosePieces.Drop(d, n, n, n, 200, At)); Assert.Less(d[(6 * n + 11) * n + 6], 0f); Assert.Greater(d[(6 * n + 11) * n + 16], 0f, "goes on outside the chunk"); Assert.Greater(d[(3 * n + 2) * n + 3], 0f);
    }
}

// The same as the terrain's chunks see them
public class RockFormsFieldTests
{
    static WorldGroundField Field(RockForm.Kind k, int seed, out RockForm f)
    {
        var m = TerrainGen.Tests.WorldGroundTests.Coast(); f = RockForms.Make(k, seed); f.x = 700.0; f.z = 650.0; f.level = 30f; var forms = new RockForms(); forms.Add(f); var o = ScriptableObject.CreateInstance<WorldGroundField>(); o.ground = new WorldGround(m, 700.0, 650.0, 0.5f) { forms = forms }; return o;
    }
    [Test] public void AChunkIsFilledWithWhatEachPointSays()
    {
        int near = 0, sign = 0; foreach (var (k, seed) in new[] { (RockForm.Kind.Arches, 5), (RockForm.Kind.MediIsland, 11), (RockForm.Kind.Pillars, 3), (RockForm.Kind.Mesa, 4) }) foreach (float step in new[] { 0.5f, 2f, 8f })
        {
            var field = Field(k, seed, out var f); const int n = 34; var d = new float[n * n * n]; for (int c = 0; c < 4; c++)
            {
                float x = f.reach * (c * 0.23f - 0.35f), z = f.reach * (0.3f - c * 0.17f); float size = 32f * step; var at = new Vector3(Mathf.Floor(x / size) * size, 0f, Mathf.Floor(z / size) * size); at.y = Mathf.Floor(0.5f * (field.ground.Height(at.x + size / 2, at.z + size / 2, step) + field.ground.Under(at.x + size / 2, at.z + size / 2, step)) / size) * size; at -= Vector3.one * step; field.SampleGrid(at, n, n, n, step, d);
                for (int i = 0; i < d.Length; i += 13) { var p = at + new Vector3(i % n, i / n % n, i / n / n) * step; float one = field.Sample(p, step); if (Mathf.Abs(one) < 1.2f * step) { near++; if (Mathf.Abs(one - d[i]) > 1e-3f) sign++; } else if (one > 0f != d[i] > 0f) sign++; }
            }
        }
        Assert.Greater(near, 2000); Assert.Less(sign, near / 200, "only the loose pieces may differ");
    }
    [Test] public void ChunksBesideEachOtherHaveTheSameWall()
    {
        int rock = 0; foreach (var (k, seed) in new[] { (RockForm.Kind.Pillars, 3), (RockForm.Kind.MediIsland, 11), (RockForm.Kind.Arches, 5) })
        {
            var field = Field(k, seed, out var f); const int n = 33; float[] a = new float[n * n * n], b = new float[n * n * n]; const float step = 1f; for (int c = 0; c < 6; c++) { var at = new Vector3(32f * (c * 3 - 8), 32f, 32f * (5 - c * 2)); if (k == RockForm.Kind.Arches) at = new Vector3(32f * (c % 3 - 1), 32f, 32f * (c / 3 - 1)); field.SampleGrid(at, n, n, n, step, a); field.SampleGrid(at + new Vector3(32f, 0f, 0f), n, n, n, step, b); for (int z = 0; z < n; z++) for (int y = 0; y < n; y++) { float p = a[(z * n + y) * n + 32], q = b[(z * n + y) * n]; if (p > 0f) rock++; if (Mathf.Abs(p) < 2f || Mathf.Abs(q) < 2f) Assert.AreEqual(p, q, 1e-3f, $"{k} chunk {c}: {y} {z}"); else Assert.AreEqual(p > 0f, q > 0f); } }
        }
        Assert.Greater(rock, 300);
    }
    // Where a chunk meets a coarser one it also samples its side: a sheet one point thick
    [Test] public void ASheetOnePointThickIsThatSideOfTheChunk()
    {
        int rock = 0; foreach (var (k, seed) in new[] { (RockForm.Kind.Pillars, 3), (RockForm.Kind.Mesa, 4) })
        {
            var field = Field(k, seed, out var f); const int n = 33; const float step = 1f; var a = new float[n * n * n]; var b = new float[n * n]; for (int c = 0; c < 4; c++)
            {
                var at = new Vector3(32f * (c * 3 - 5), 32f, 32f * (4 - c * 2)); field.SampleGrid(at, n, n, n, step, a); for (int side = 0; side < 6; side++)
                {
                    int axis = side / 2, far = side % 2 * 32; int nx = axis == 0 ? 1 : n, ny = axis == 1 ? 1 : n, nz = axis == 2 ? 1 : n; var o = new Vector3(axis == 0 ? far : 0, axis == 1 ? far : 0, axis == 2 ? far : 0); field.SampleGrid(at + o * step, nx, ny, nz, step, b);
                    for (int z = 0; z < nz; z++) for (int y = 0; y < ny; y++) for (int x = 0; x < nx; x++) { float p = a[((z + (int)o.z) * n + y + (int)o.y) * n + x + (int)o.x], q = b[(z * ny + y) * nx + x]; if (p > 0f) rock++; if (Mathf.Abs(p) < 2f || Mathf.Abs(q) < 2f) Assert.AreEqual(p, q, 1e-3f, $"{k} chunk {c} side {side}: {x} {y} {z}"); else Assert.AreEqual(p > 0f, q > 0f); }
                }
            }
        }
        Assert.Greater(rock, 300);
    }
    [Test] public void AnEmptyChunkIsReallyEmpty()
    {
        var field = Field(RockForm.Kind.Pillars, 3, out _); int skipped = 0, full = 0; var d = new float[33 * 33 * 33]; for (int i = 0; i < 75; i++) { var at = new Vector3(64f * (i % 5 - 2), 64f * (2 * (i / 25) - 1), 64f * (i / 5 % 5 - 2)); field.ground.Height(at.x + 1f, at.z + 1f, 2f); bool skip = field.TryGetEmptySkip(at, at + Vector3.one * 64f); field.SampleGrid(at, 33, 33, 33, 2f, d); bool any = false, air = false; foreach (float v in d) { any |= v > 0f; air |= v <= 0f; } if (skip) { skipped++; Assert.IsFalse(any && air, $"{at}: a surface in a chunk that is left out"); } else if (any && air) full++; } Assert.Greater(skipped, 8); Assert.Greater(full, 12);
    }
    [Test] public void WhatYouStandOnIsTheTopOfTheRock()
    {
        var field = Field(RockForm.Kind.Mesa, 4, out var f); var g = field.ground; int up = 0; for (int i = 0; i < 300; i++) { float x = 31f * (i % 20 - 10), z = 29f * (i / 20 - 7), h = g.Height(x, z), u = g.Under(x, z); Assert.GreaterOrEqual(h, u - 1e-3f); if (h < u + 20f) continue; if (g.Ledge(x, z)) continue; up++; Assert.Less(field.Sample(new Vector3(x, h + 1.2f, z), 0.5f), 0f, $"{x} {z}"); Assert.Greater(field.Sample(new Vector3(x, h - 1.2f, z), 0.5f), 0f, $"{x} {z}"); Assert.AreEqual(SiteGround.Sandstone, g.KindAt(new Vector3(x, h - 0.6f, z))); Assert.Greater(field.SurfaceRidge(new Vector3(x, h + 1f, z), 0.5f), -0.5f); }
        Assert.Greater(up, 30); Assert.AreEqual(-1f, field.SurfaceRidge(new Vector3(f.reach + 50f, 100f, 0f), 0.5f));
    }
    // The meshes for afar: on the rock's surface, facing out of it, and closed but for where they end under the ground and the sea
    [Test] public void FarMeshesAreClosedAndFaceOutwards()
    {
        foreach (var (k, seed) in new[] { (RockForm.Kind.Arches, 5), (RockForm.Kind.MediIsland, 11) })
        {
            const float cell = 4f; var f = RockForms.Make(k, seed); float land = k == RockForm.Kind.Arches ? 0f : -60f; var m = FarForm.Make(f, cell, (x, z) => land); Assert.Greater(m.triangles.Length, 900, k.ToString()); int off = 0, wrong = 0, open = 0, edges = 0; float low = k == RockForm.Kind.Arches ? -16f : -8f;
            foreach (var p in m.points) if (Mathf.Abs(f.Rock(p.at, land, cell, out _)) > 2f) off++; Assert.Less(off, 0.03f * m.points.Length, k + ": beside the surface");
            var count = new System.Collections.Generic.Dictionary<(Vector3Int, Vector3Int), int>(); Vector3Int Key(Vector3 p) => Vector3Int.RoundToInt(p * 200f);
            for (int i = 0; i < m.triangles.Length; i += 3)
            {
                Vector3 a = m.points[m.triangles[i]].at, b = m.points[m.triangles[i + 1]].at, c = m.points[m.triangles[i + 2]].at; if (Vector3.Dot(Vector3.Cross(b - a, c - a), m.points[m.triangles[i]].up + m.points[m.triangles[i + 1]].up + m.points[m.triangles[i + 2]].up) < 0f) wrong++;
                foreach (var (p, q) in new[] { (a, b), (b, c), (c, a) }) { if (Mathf.Min(p.y, q.y) < low + 0.1f) continue; Vector3Int u = Key(p), v = Key(q); if (u == v) continue; bool turn = u.x != v.x ? u.x > v.x : u.y != v.y ? u.y > v.y : u.z > v.z; var e = turn ? (v, u) : (u, v); count.TryGetValue(e, out int n); count[e] = n + 1; }
            }
            foreach (var e in count) { edges++; if (e.Value == 1) open++; } Assert.Zero(wrong, k.ToString()); Assert.Less(open, 0.01f * edges, k + ": holes");
        }
    }
}

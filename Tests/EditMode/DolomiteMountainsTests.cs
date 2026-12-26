using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using UnityEngine;

namespace TerrainGen.Tests
{
    // The world's own mountains of dolomite: two ridges with a valley between them, dolomite in the west of the map only
    public class DolomiteMountainsTests
    {
        const int W = 72, D = 48; const float C = 75f, Low = -100f, High = 3000f; const uint Seed = 1;
        static float Rise(int x, int z) => Mathf.Max(190f, 420f + 330f * Mathf.Cos((z - 16) * 0.39f)) + 70f * Mathf.Cos((x - 20) * 0.25f);
        static SiteModel Model()
        {
            int n = W * D; var m = new MemoryStream(); var b = new BinaryWriter(m); b.Write(new[] { (byte)'W', (byte)'L', (byte)'D', (byte)'1' }); b.Write(W); b.Write(D); b.Write(C); b.Write(Low); b.Write(High); b.Write(0); var k = new byte[n]; var l = new ushort[n];
            for (int i = 0; i < n; i++) b.Write(l[i] = (ushort)((Rise(i % W, i / W) - Low) / (High - Low) * 65535f)); for (int i = 0; i < n; i++) { b.Write((byte)100); b.Write((byte)128); b.Write((ushort)0); } for (int i = 0; i < n; i++) { b.Write((ushort)0); b.Write((byte)(i % W < 36 ? 255 : 0)); b.Write((byte)0); } b.Flush();
            var steepest = new float[GroundMix.Count]; for (int i = 0; i < steepest.Length; i++) steepest[i] = 60f; return new SiteModel(WorldData.Load(m.ToArray(), true), new SiteWater(W, D, C, Low, High, k, l, new byte[n]), new SiteTests.Climate(), SoilTraits.FirstGuesses(), steepest, new SiteParams());
        }
        static WorldGroundField Field(out DolomiteMountains m, IList<Vector3> clear = null)
        {
            var s = Model(); m = new DolomiteMountains(s, clear, Seed); var o = ScriptableObject.CreateInstance<WorldGroundField>(); o.ground = new WorldGround(s, 1500.0, 1500.0, 0.5f) { forms = new RockForms { mountains = m } }; return o;
        }

        // a card that is none: it works everything out as the graphics card's program does, from the same request
        sealed class Card : RockCard
        {
            public int grids, tops; public DolomiteMountains all;
            public override bool Ask(Request r)
            {
                var o = r.grid ? new uint[r.nx * r.ny * r.nz] : null; if (r.grid) { System.Threading.Interlocked.Increment(ref grids); for (int i = 0; i < o.Length; i++) { int x = i % r.nx, y = i / r.nx % r.ny, z = i / (r.nx * r.ny); var s = r.spots[z * r.nx + x]; float h = r.origin.y + y * r.spacing, d = 6e4f, leaf = 0f; if (s.slot >= 0 && h <= r.squares[s.slot].Roof(s.x, s.z) + 2f) d = r.squares[s.slot].Rock(new Vector3(s.x, h, s.z), s.ground, r.spacing, out leaf); o[i] = Pack(Mathf.Clamp(d, -6e4f, 6e4f)) | Pack(leaf) << 16; } r.rock = o; }
                else { System.Threading.Interlocked.Increment(ref tops); r.tops = new Vector2[r.count]; for (int i = 0; i < r.count; i++) { var s = r.spots[i]; r.tops[i] = s.slot < 0 ? new Vector2(s.ground, -1f) : new Vector2(r.squares[s.slot].Top(s.x, s.z, s.ground, s.ground, r.spacing), 0.25f); } }
                r.Answer(true); return true;
            }
            static uint Pack(float f) { uint v = (uint)System.BitConverter.SingleToInt32Bits(f), s = v >> 16 & 32768u; int e = (int)(v >> 23 & 255u) - 112; return e <= 0 ? s : s | (uint)e << 10 | (v >> 13 & 1023u); }
        }
        // scree away from the rock is ground at every cell size, asked as the mesher asks: 2.5 cells out from the slope, right after the chunk
        [Test] public void OpenScreeIsNeverPaintedAsRock()
        {
            var f = Field(out _); var g = f.ground; g.card = new Card(); int open = 0; const int n = 19; var o = new float[n * n * n]; foreach (float step in new[] { 0.25f, 0.5f, 1f, 2f }) for (int i = 0; i < 400; i++)
            {
                float x = 47f * (i % 20 - 10), z = 47f * (i / 20 - 10), u = g.Under(x, z, step); if (g.Height(x, z, step) > u + 0.05f) continue; var form = g.FormAt(x, z, step, out float lx, out float lz, out float level, out float land); if (form == null) continue; bool wall = false; for (int k = 0; k < 8; k++) wall |= g.Height(x + 9f * step * Mathf.Cos(k), z + 9f * step * Mathf.Sin(k), step) > g.Under(x + 9f * step * Mathf.Cos(k), z + 9f * step * Mathf.Sin(k), step) + 0.3f; if (wall) continue;
                var up = new Vector3(g.Under(x - step, z, step) - g.Under(x + step, z, step), 2f * step, g.Under(x, z - step, step) - g.Under(x, z + step, step)).normalized; var p = new Vector3(x, u, z) + up * 2.5f * step; f.SampleGrid(new Vector3(x, u, z) - Vector3.one * 9f * step, n, n, n, step, o); open++; Assert.Less(f.SurfaceRidge(p, step), -0.5f, $"{x} {z} cells {step}: scree painted as rock");
            }
            Assert.Greater(open, 60);
        }
        // the land far off builds no fine squares, not even for a pond in it
        [Test] public void FarOffNoPondIsWorkedOut()
        {
            var f = Field(out var m); Assert.Greater(m.ponds.Count, 0, "this land has ponds"); foreach (float step in new[] { 16f, 64f }) for (int i = 0; i < 900; i++) f.ground.Under(100f * (i % 30 - 15), 100f * (i / 30 - 15), step); foreach (var p in m.ponds) Assert.IsFalse(p.Known);
            var q = m.ponds[0]; f.ground.Under((float)(q.x - f.ground.x), (float)(q.z - f.ground.z), 0.5f); Assert.IsTrue(q.Known);
        }
        [Test] public void TheCardsRockIsTheSameLand()
        {
            var a = Field(out _); var b = Field(out _); var card = new Card(); b.ground.card = card; const int n = 19; float[] p = new float[n * n * n], q = new float[n * n * n]; int walls = 0, stood = 0;
            foreach (float step in new[] { 0.5f, 2f }) for (int c = 0; c < 9; c++)
            {
                float x = 300f * (c % 3 - 1), z = 280f * (c / 3 - 1); x = Mathf.Floor(x / step) * step; z = Mathf.Floor(z / step) * step; var o = new Vector3(x, Mathf.Floor(Mathf.Lerp(a.ground.Under(x, z, step), a.ground.Height(x, z, step), 0.5f) / step) * step - 9f * step, z); a.SampleGrid(o, n, n, n, step, p); b.SampleGrid(o, n, n, n, step, q);
                for (int i = 0; i < p.Length; i++) { if (Mathf.Abs(p[i]) > 2f) continue; walls++; if (Mathf.Abs(p[i] - q[i]) < 0.02f) stood++; }
                // what the colours ask for afterwards
                for (int i = 0; i < 40; i++) { var v = o + new Vector3(1 + i * 7 % 16, 1 + i * 5 % 16, 1 + i * 11 % 16) * step; float s = a.Sample(v, step); if (Mathf.Abs(s) < 1.5f * step) Assert.AreEqual(s, b.Sample(v, step), 0.03f); }
            }
            Assert.Greater(card.grids, 5); Assert.Greater(walls, 4000); Assert.Greater(stood, 0.99f * walls);
            // far off
            b.ground.Raise(-256f, -256f, 247f, 247f, 8f); Assert.AreEqual(4, card.tops); int high = 0; for (int i = 0; i < 400; i++) { float x = 24f * (i % 20 - 10), z = 24f * (i / 20 - 10), h = b.ground.Height(x, z, 8f), u = b.ground.Under(x, z, 8f); Assert.GreaterOrEqual(h, u - 1e-3f); if (h > u + 20f) { high++; Assert.AreEqual(0.25f, b.ground.Cover(x, z, h, 8f)); } } Assert.Greater(high, 10);
        }

        [Test] public void GroundBesideStonesIsGround()
        {
            var f = Field(out _); var g = f.ground; int ground = 0, rock = 0; for (int i = 0; i < 900; i++)
            {
                float x = 31f * (i % 30 - 15), z = 31f * (i / 30 - 15), u = g.Under(x, z), h = g.Height(x, z); if (h > u + 0.05f) { if (h > u + 20f) rock++; continue; } var form = g.FormAt(x, z, 0.5f, out float lx, out float lz, out float level, out float land); if (form == null || form.Rock(new Vector3(lx, u - level + 1.25f, lz), land, 0.5f, out _) < 1.27f) continue; ground++; Assert.Less(f.SurfaceRidge(new Vector3(x, u + 1.25f, z), 0.5f), -0.5f, $"{x} {z}: ground painted as rock");
            }
            Assert.Greater(ground, 60); Assert.Greater(rock, 20, "walls stand on the ridges");
        }
        // the shader lays fallen stones where the ground says -0.875: in the Dolomites, and nowhere else
        [Test] public void OnlyTheDolomitesHaveScree()
        {
            var f = Field(out _); int scree = 0; for (int i = 0; i < 400; i++)
            {
                float x = 40f * (i % 20 - 10), z = 40f * (i / 20 - 10), far = x + 3000f; float r = f.SurfaceRidge(new Vector3(x, f.ground.Under(x, z) + 0.1f, z), 0.5f); if (r == -0.875f) scree++;
                Assert.AreEqual(-1f, f.SurfaceRidge(new Vector3(far, f.ground.Under(far, z) + 0.1f, z), 0.5f)); Assert.AreEqual(-1f, f.ground.Cover(far, z, f.ground.Height(far, z, 4f), 4f));
            }
            Assert.Greater(scree, 40);
        }
        // close to a boulder the grass is grass, and its top is stone
        [Test] public void AStoneIsStoneAndTheGrassBesideItIsNot()
        {
            var f = Field(out var m); var g = f.ground; int tops = 0, beside = 0, wrong = 0; foreach (var p in m.ponds)
            {
                if (tops > 12 || p.Dry) continue; for (int i = 0; i < 500; i++) { float a = i * 2.39996f, q = 1.6f * p.r * Mathf.Sqrt(i / 500f), x = (float)(p.x - g.x) + q * Mathf.Cos(a), z = (float)(p.z - g.z) + q * Mathf.Sin(a), u = g.Under(x, z), h = g.Height(x, z); if (h > u + 1.5f && !g.Ledge(x, z)) { tops++; if (f.SurfaceRidge(new Vector3(x, h + 1.25f, z), 0.5f) < -0.5f) wrong++; } else if (h < u + 0.05f) { beside++; if (f.SurfaceRidge(new Vector3(x, u + 1.25f, z), 0.5f) > -0.5f) wrong++; } }
            }
            Assert.Greater(tops, 8); Assert.Greater(beside, 200); Assert.Less(wrong, (tops + beside) / 50);
        }
        [Test] public void GreatGroupsStandApart()
        {
            Field(out var m); Assert.Greater(m.great.Count, 0); for (int i = 0; i < m.great.Count; i++) { Vector3 g = m.great[i]; Assert.Greater(m.IsGreat(g.x, g.y), 0.99f); for (int j = 0; j < i; j++) Assert.Greater(Vector2.Distance(g, m.great[j]), 8900f); }
            int inside = 0, all = 0; for (int i = 0; i < 3000; i++) { double x = i * 0.7548776662 % 1 * 2700, z = i * 0.5698402910 % 1 * 3600; if (m.Own(x, z) < 0.9f) continue; all++; if (m.IsGreat(x, z) > 0.5f) inside++; } Assert.Less(inside, all / 2, "green ridges between them");
        }
        [Test] public void PondsHoldTheirWater()
        {
            Field(out var m); int full = 0; foreach (var p in m.ponds)
            {
                if (p.Dry) continue; full++; for (int i = 0; i < 48; i++) { float a = i * 0.1309f; for (float q = 1f; q < 1.16f; q += 0.05f) { double x = p.x + q * p.r * Mathf.Cos(a), z = p.z + q * p.r * Mathf.Sin(a); m.PondAt(x, z, out float u); if (u < 1f) continue; var s = m.At(x, z, 1f, out float lx, out float lz); Assert.Greater(s.Ground(lx, lz, 0f), p.level - 0.45f, "water over the edge"); } } var mid = m.At(p.x, p.z, 1f, out float mx, out float mz); Assert.Less(mid.Ground(mx, mz, 0f), p.level - 1f); Assert.AreEqual(p.level, mid.Pond(mx, mz));
            }
            Assert.Greater(full, 0);
        }
        [Test] public void SquaresMeet()
        {
            Field(out var m); int seen = 0; for (int i = 0; i < 200; i++)
            {
                double z = 700 + 11.0 * i; var a = m.At(1024.0 - 0.01, z, 1f, out float ax, out float az); var b = m.At(1024.0 + 0.01, z, 1f, out float bx, out float bz); if (a == null || b == null) continue; Assert.AreNotSame(a, b); seen++; Assert.AreEqual(a.Ground(ax, az, 400f), b.Ground(bx, bz, 400f), 0.15f, $"ground at {z}"); for (float y = 200f; y < 1200f; y += 31f) { float p = a.Rock(new Vector3(ax, y, az), 400f, 1f, out _), q = b.Rock(new Vector3(bx, y, bz), 400f, 1f, out _); if (Mathf.Abs(p) < 9f) Assert.AreEqual(p, q, 0.4f, $"{y} m up at {z}"); }
            }
            Assert.Greater(seen, 100);
        }
        [Test] public void OnlyDolomiteAndOnlyWhatIsFree()
        {
            Field(out var m, new[] { new Vector3(1500f, 1500f, 200f) }); Assert.IsNull(m.At(72 * C - 900.0, 1500.0, 1f, out _, out _), "no dolomite there"); for (int i = 0; i < 40; i++) Assert.IsNull(m.At(1500.0 + 200.0 * Mathf.Cos(i * 0.157f), 1500.0 + 200.0 * Mathf.Sin(i * 0.157f), 1f, out _, out _), "taken by another"); Assert.IsNotNull(m.At(1500.0, 2100.0, 1f, out _, out _));
        }
        [Test] public void AChunkIsFilledWithWhatEachPointSays()
        {
            var field = Field(out _); int near = 0, wrong = 0; const int n = 34; var d = new float[n * n * n]; foreach (float step in new[] { 0.5f, 2f, 8f }) for (int c = 0; c < 6; c++)
            {
                float size = 32f * step; var at = new Vector3(Mathf.Floor((c * 130f - 300f) / size) * size, 0f, Mathf.Floor((c % 3 * 170f - 350f) / size) * size); float x = at.x + size / 2, z = at.z + size / 2; at.y = Mathf.Floor(0.5f * (field.ground.Height(x, z, step) + field.ground.Under(x, z, step)) / size) * size; field.SampleGrid(at, n, n, n, step, d); for (int i = 0; i < d.Length; i += 7) { var p = at + new Vector3(i % n, i / n % n, i / n / n) * step; float one = field.Sample(p, step); if (Mathf.Abs(one) < 1.2f * step) { near++; if (Mathf.Abs(one - d[i]) > 1e-3f) wrong++; } else if (one > 0f != d[i] > 0f) wrong++; }
            }
            Assert.Greater(near, 1500); Assert.Less(wrong, near / 200, "only the loose pieces may differ");
        }
        [Test] public void FromAnyThreadInAnyOrderTheSame()
        {
            Field(out var a); Field(out var b); var p = new List<Vector2>(); for (int i = 0; i < 60; i++) p.Add(new Vector2(600f + 41f * i, 800f + 37f * (i * 7 % 60))); float[] one = new float[60], two = new float[60]; float V(DolomiteMountains m, Vector2 q) { var s = m.At(q.x, q.y, 1f, out float x, out float z); return s == null ? -1f : s.Ground(x, z, 300f) + s.Rock(new Vector3(x, 700f, z), 300f, 1f, out _); }
            for (int i = 0; i < 60; i++) one[i] = V(a, p[i]); System.Threading.Tasks.Parallel.For(0, 60, i => two[59 - i] = V(b, p[59 - i])); Assert.AreEqual(one, two);
        }
    }
}

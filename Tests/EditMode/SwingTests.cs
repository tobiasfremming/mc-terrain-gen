using NUnit.Framework;
using UnityEngine;

namespace TerrainGen.Tests
{
    public class SwingTests
    {
        static Item Stick(float water = 0.12f, float r = 0.015f, float l = 0.8f) => Item.Wood(l, r, 0.8f * r, water);
        static Vector3 Tip(Swing s, Item it, float lean = 0f) { s.Pose(it, lean, out _, out var at, out var q); return at + q * it.chain[it.chain.Length - 1].b; }

        [Test] public void Swing_AStickIsQuickALogIsLateAndSwingsWide()
        {
            float[] late = new float[2], over = new float[2], fast = new float[2]; var things = new[] { Stick(), Item.Wood(1.2f, 0.09f, 0.09f, 0.4f) };
            for (int k = 0; k < 2; k++)
            {
                var it = things[k]; var s = new Swing(); s.Take(it); s.on = true; for (int i = 0; i < 180; i++) s.Step(it, 1f / 60f); float from = s.yaw, goal = from + 12f * Swing.MouseTurns; late[k] = 9f; Vector3 was = Tip(s, it);
                for (int i = 0; i < 180; i++) { s.Aim(i < 6 ? new Vector2(2f, 0f) : Vector2.zero); s.Step(it, 1f / 60f); if (late[k] > 8f && s.yaw > goal - 5f) late[k] = i / 60f; over[k] = Mathf.Max(over[k], s.yaw - goal); Vector3 now = Tip(s, it); fast[k] = Mathf.Max(fast[k], (now - was).magnitude * 60f); was = now; }
                s.on = false; for (int i = 0; i < 300; i++) { s.Aim(default); s.Step(it, 1f / 60f); } Assert.IsTrue(s.Calm(it), "back at rest");
            }
            System.Console.WriteLine($"stick: {late[0]:F2} s late, {over[0]:F0} deg over, tip {fast[0]:F1} m/s; log: {late[1]:F2} s, {over[1]:F0} deg, {fast[1]:F1} m/s");
            Assert.Less(late[0], 0.2f); Assert.Greater(late[1], 1.6f * late[0]); Assert.Less(over[0], 4f); Assert.Greater(over[1], 6f); Assert.That(fast[0], Is.InRange(5f, 16f)); Assert.Less(fast[1], fast[0]);
        }

        [Test] public void Swing_AClickWithAnUnquietHandStaysAClick()
        {
            Assert.IsFalse(Swing.Begins(0.09f, 2f)); Assert.IsFalse(Swing.Begins(0.2f, 0.5f)); Assert.IsTrue(Swing.Begins(0.03f, 3.5f)); Assert.IsTrue(Swing.Begins(0.13f, 1.5f)); Assert.IsTrue(Swing.Begins(0.4f, 0f));
        }

        // Standing (eye at 1.6 m), looking down at a fire a good metre ahead: the tip gets into the flames.
        [Test] public void Swing_AStickReachesAFireOnTheGround()
        {
            var it = Stick(); var s = new Swing(); s.Take(it); s.on = true; float look = -50f; float best = 9f; var fire = new Vector3(0f, 0.25f, 1.05f);
            for (int i = 0; i < 240; i++) { s.Aim(new Vector2(0f, i < 60 ? -0.12f : 0f)); s.Step(it, 1f / 60f); Vector3 t = ItemMath.Turn(Vector3.right, -look) * Tip(s, it, 1f) + new Vector3(0f, 1.6f, 0f); best = Mathf.Min(best, (t - fire).magnitude); }
            System.Console.WriteLine($"nearest {best:F2} m"); Assert.Less(best, 0.2f);
        }

        // Carried in both arms, a keg, crates and a heavy stone show in the lower part of the picture (60 deg high, 16:9) and leave its middle free, also when held out.
        [Test] public void Swing_BigThingsShowBelowTheMiddle()
        {
            foreach (var (name, half) in new[] { ("keg", new Vector3(0.13f, 0.17f, 0.13f)), ("crate", new Vector3(0.21f, 0.12f, 0.15f)), ("small crate", new Vector3(0.147f, 0.084f, 0.105f)), ("biggest crate", new Vector3(0.357f, 0.204f, 0.255f)), ("stone", new Vector3(0.2f, 0.16f, 0.17f)) }) foreach (bool held in new[] { false, true })
            {
                var it = new Item { kind = ItemKind.Stone, half = half, radius = Mathf.Max(half.x, half.z), length = 2f * Mathf.Max(half.x, half.z), stoneMass = 20f }; var s = new Swing(); s.Take(it); s.on = held; for (int i = 0; i < 200; i++) s.Step(it, 1f / 60f); s.Pose(it, 0f, out _, out var at, out var q);
                float top = -9f, near = 9f; int seen = 0, all = 0; for (int i = 0; i < 9 * 9 * 9; i++) { var g = new Vector3(i % 9 / 4f - 1f, i / 9 % 9 / 4f - 1f, i / 81 / 4f - 1f); if (g.y < 0.99f) continue; Vector3 p = at + q * Vector3.Scale(g, half); near = Mathf.Min(near, p.z); if (p.z < 0.05f) continue; float y = p.y / p.z / 0.57735f, x = p.x / p.z / (0.57735f * 16f / 9f); all++; if (y > -1f && Mathf.Abs(x) < 1f) seen++; top = Mathf.Max(top, y); }
                System.Console.WriteLine($"{name}, {(held ? "held out" : "carried")}: top at {top:F2} (-1 lower edge, 0 middle), {100f * seen / all:F0} % of its upper side in the picture, nearest {near:F2} m"); Assert.That(top, Is.InRange(-0.75f, -0.2f), name); Assert.Greater(seen, 0.4f * all, name); Assert.Greater(near, 0.1f, name);
            }
        }

        // ---- the burning stick --------------------------------------------------------------------------------------------------
        struct Run { public float lit, warned, dropped, broke, outAt; public int lost; public Brand b; }
        // The thin end is held in a fire for `dip` seconds, then the stick is carried. slope: 1 tip up, -1 tip down.
        static Run Carry(Item it, float dip, float slope, float seconds, float wind = 0f, float rain = 0f)
        {
            var b = new Brand(); b.Hold(it); var r = new Run { lit = -1f, warned = -1f, dropped = -1f, broke = -1f, outAt = -1f, b = b }; var q = ItemMath.Along(new Vector3(0.6f, slope * 0.8f, 0f), 0f, 0f);
            for (float t = 0f; t < seconds; t += 0.1f)
            {
                bool inFire = t < dip; Item now = it; System.Func<Vector3, float> heat = p => { if (!inFire) return 0f; Vector3 end = q * new Vector3(0f, 0.5f * now.length, 0f); return 50e3f * Mathf.Exp(-(p - end).magnitude / 0.12f); };
                b.Step(Vector3.zero, q, 0.1f, heat, new Vector3(0f, 0f, inFire ? 0f : wind), inFire ? 0f : rain, 0.101f); if (b.Flame > 0.3f && r.lit < 0f) r.lit = t; if (r.lit >= 0f && !inFire && b.Flame < 0.02f && r.outAt < 0f) r.outAt = t; if (b.ToHand < Brand.Near && r.warned < 0f) r.warned = t; if (b.TooHot) { r.dropped = t; break; }
                if (b.Broke != 0) { if (r.broke < 0f) r.broke = t; r.lost++; if (!it.Shorten(b.Broke > 0, out _, out _, out _)) break; b.Lost(b.Broke); }
            }
            return r;
        }
        static string Say(Run r) => $"lit {r.lit:F0} s, warned {r.warned:F0}, let go {r.dropped:F0}, first char falls {r.broke:F0}, pieces lost {r.lost}, out {r.outAt:F0}";

        [Test] public void Brand_ADryStickIsATorchForMinutesATwigForLess()
        {
            var up = Carry(Stick(), 15f, 1f, 900f); var down = Carry(Stick(), 15f, -1f, 900f); var twig = Carry(Stick(0.12f, 0.005f, 0.5f), 12f, 1f, 900f);
            System.Console.WriteLine("tip up: " + Say(up)); System.Console.WriteLine("tip down: " + Say(down)); System.Console.WriteLine("twig: " + Say(twig));
            Assert.That(up.lit, Is.InRange(1f, 15f)); float a = up.dropped > 0f ? up.dropped : up.outAt, d = down.dropped > 0f ? down.dropped : down.outAt, t = twig.dropped > 0f ? twig.dropped : twig.outAt; Assert.Greater(a, 90f); Assert.Less(d, a); Assert.That(t, Is.InRange(15f, 110f));
        }
        [Test] public void Brand_GreenWoodSmokesAndDoesNotTake()
        {
            var g = Stick(0.8f); var r = Carry(g, 20f, 1f, 25f); System.Console.WriteLine(Say(r) + $", tip {g.along[7].heat:F0} C, water {g.along[7].water:F2}"); Assert.Less(r.lit, 0f); Assert.Less(g.along[7].water, 0.8f); Assert.Less(g.along[0].heat, 40f);
        }
        [Test] public void Brand_StormAndRainPutItOutABreezeDoesNot()
        {
            var calm = Carry(Stick(), 15f, 1f, 40f, 5f); var storm = Carry(Stick(), 15f, 1f, 40f, 16f); var wet = Carry(Stick(), 15f, 1f, 60f, 0f, 1f); System.Console.WriteLine("5 m/s: " + Say(calm)); System.Console.WriteLine("16 m/s: " + Say(storm)); System.Console.WriteLine("rain: " + Say(wet));
            Assert.Less(calm.outAt, 0f); Assert.Greater(storm.outAt, 0f); Assert.Greater(wet.outAt, 0f);
        }
        // Another stick picked up goes under the burning one in the hand, not over it.
        [Test] public void Bag_TheHandKeepsWhatItHolds() { var b = new Bag(); Item one = Stick(), two = Stick(); b.Take(one); b.Take(two); Assert.AreSame(one, b.InHand); b.Release(); Assert.AreSame(two, b.InHand); }
        [Test] public void Heap_AStickWithOneEndOutCanBeTakenByItForAWhile()
        {
            Assert.IsTrue(Item.EndIsOut(50f, 25000f, 32000f)); Assert.IsFalse(Item.EndIsOut(20000f, 40000f, 25000f)); Assert.IsFalse(Item.EndIsOut(0f, 100f, 500f));
            var w = new FireWood(); for (int i = 0; i < 4; i++) { float y = 0.05f + 0.1f * (i / 2), z = 0.13f * (i % 2); var g = FireLog.Of(100 + i, new Vector3(-0.3f, y, z), new Vector3(0.3f, y, z), 0.05f); g.heat = 650f; g.charred = 0.5f; var p = new FireWood.Part { log = g, flame = 0.8f }; p.Size(); w.parts.Add(p); }
            var it = Stick(); it.Split(); Vector3 at = new Vector3(0f, 0.16f, 0.3f); Quaternion q = ItemMath.Along(Vector3.forward, 0f, 0f);
            for (int i = 0; i < 8; i++) { var c = it.InHeap(i, at, q); var s = it.along[i]; var p = new FireWood.Part { log = new FireLog { id = 1, part = i, a = c.a, b = c.b, ra = c.ra, rb = c.rb, wood = s.wood, water = s.water, heat = s.heat, fineness = it.Fineness } }; p.Size(); w.parts.Add(p); }
            float lit = -1f, hot = -1f; for (int k = 0; k < 4000 && hot < 0f; k++) { w.Tick(0.1f, 0f); for (int i = 0; i < 8; i++) { it.along[i].heat = w.parts[4 + i].log.heat; if (w.parts[4 + i].flame > 0.3f && lit < 0f) lit = 0.1f * k; } if (it.Hot) hot = 0.1f * k; }
            System.Console.WriteLine($"stick in a heap: lit {lit:F0} s, no cool end after {hot:F0} s"); Assert.Greater(lit, 0f); Assert.Greater(hot, lit + 15f);
        }
        [Test] public void Shorten_KeepsTheRestInPlace()
        {
            var it = Stick(); it.Split(); float w = it.state.wood, last = it.along[7].wood; Vector3 a = it.chain[0].a; Assert.IsTrue(it.Shorten(true, out _, out float to, out float shift)); Assert.AreEqual(w - last, it.state.wood, 1e-4f); Assert.AreEqual(a.y, it.chain[0].a.y + shift, 1e-4f); Assert.AreEqual(7, it.along.Length); Assert.AreEqual(it.length, to + 0.4f, 1e-4f); Assert.Less(shift, 0f);
        }
    }
}

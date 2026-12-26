using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

namespace TerrainGen.Tests
{
    // The items' own weights and sizes on the real wood fire (FireWood), as FireSiteLink hands them over.
    public class ItemLinkTests
    {
        static void Put(FireWood f, Item it, Vector3 at, float yaw)
        {
            var c = it.Part(0, at, it.kind == ItemKind.Tinder ? ItemMath.Turn(Vector3.up, yaw) : ItemMath.Along(ItemMath.Ahead(yaw), 0f, 0f)); var p = new FireWood.Part { log = new FireLog { id = it.id, a = c.a, b = c.b, ra = c.ra, rb = c.rb, wood = it.state.wood, water = it.state.water, heat = 15f, fineness = it.Fineness }, wood0 = it.state.wood }; p.Size(); f.parts.Add(p);
        }
        // Dry grass, twigs over it, a crossed stack of sticks, two logs on top.
        static FireWood Camp(float water, out int log)
        {
            var f = new FireWood(); Put(f, Item.DryGrass(water), new Vector3(0f, 0.05f, 0f), 0f); Put(f, Item.TwigBundle(water), new Vector3(0f, 0.08f, 0.05f), 90f); Put(f, Item.TwigBundle(water), new Vector3(0f, 0.08f, -0.05f), 90f);
            for (int i = 0; i < 6; i++) Put(f, Item.Wood(0.6f, 0.015f, 0.012f, water), new Vector3((i % 3 - 1) * 0.06f, 0.14f + 0.03f * (i / 3), (i % 3 - 1) * 0.06f), i < 3 ? 0f : 90f);
            var a = Item.Wood(0.7f, 0.05f, 0.045f, water); var b = Item.Wood(0.7f, 0.05f, 0.045f, water); Put(f, a, new Vector3(-0.06f, 0.25f, 0f), 0f); Put(f, b, new Vector3(0.06f, 0.25f, 0f), 0f); log = f.parts.Count - 1; return f;
        }
        static float Most(FireWood f, int part, float seconds, float wind) { float most = 0f; for (float t = 0f; t < seconds; t += 0.1f) { foreach (var p in f.parts) p.wind = wind; f.Tick(0.1f, 0f); most = Mathf.Max(most, f.parts[part].flame); } return most; }

        [Test] public void AStrikeOnDryGrassLightsTheLogs()
        {
            var f = Camp(0.14f, out int log); Assert.Greater(f.Ignite(new Vector3(0f, 0.05f, 0f), Flint.Joules, Flint.Radius), 0f); float most = Most(f, log, 420f, 0.5f); Assert.Greater(most, 0.3f, "the logs burn"); 
            f = Camp(0.7f, out log); f.Ignite(new Vector3(0f, 0.05f, 0f), Flint.Joules, Flint.Radius); Assert.Less(Most(f, log, 420f, 0.5f), 0.1f, "green wood does not");
        }
        // A stick of 0.7 m held into a campfire from the side and above, as a player does. Its tip is in the flames; the hand is half a metre off.
        [Test] public void AHeldStickLightsAtItsTipAndTheHandStaysCool()
        {
            var f = new FireWood(); for (int i = 0; i < 5; i++) { var l = Item.Wood(0.45f, 0.04f, 0.035f, 0.12f); Put(f, l, new Vector3(0.09f * (i % 3 - 1), 0.04f + 0.08f * (i / 3), 0f), i < 3 ? 0f : 90f); } foreach (var p in f.parts) { p.log.heat = 650f; p.log.charred = 0.3f; p.flame = 0.8f; }
            foreach (float r in new[] { 0.008f, 0.012f, 0.016f })
            {
                var it = Item.Wood(0.7f, r, 0.8f * r, 0.12f); var b = new Brand(); b.Hold(it); var q = ItemMath.Along(new Vector3(0.75f, -0.66f, 0f), 0f, 0f); Vector3 at = new Vector3(0f, 0.17f, 0f) - q * Vector3.up * 0.35f; float lit = -1f, out_ = -1f;
                for (float t = 0f; t < 20f && lit < 0f; t += 0.1f) { b.Step(at, q, 0.1f, f.HeatAt, Vector3.zero, 0f, 0.1f); Assert.IsFalse(b.TooHot, "let go before it burns"); if (b.Flame > 0.3f && it.state.heat > 440f) lit = t; }
                string how = ""; foreach (var s in it.along) how += $" {s.heat:F0}"; float hand = it.along[0].heat; for (float t = 0f; t < 400f && out_ < 0f; t += 0.1f) { b.Step(at, ItemMath.Along(new Vector3(0.3f, 1f, 0f), 0f, 0f), 0.1f, null, Vector3.zero, 0f, 0.1f); if (b.Broke != 0 && it.Shorten(b.Broke > 0, out _, out _, out _)) b.Lost(b.Broke); if (b.TooHot || b.Flame < 0.02f) out_ = t; }
                System.Console.WriteLine($"held stick {2000f * r:F0} mm: lit after {lit:F0} s, from hand to tip{how}; then a torch for {out_:F0} s"); Assert.That(lit, Is.InRange(4f, 16f)); Assert.Less(hand, 45f);
            }
        }
        // air: m/s at a man's height, some 0.55 of the scene's wind.
        [Test] public void AHeldFlameGuttersAndGoesOutInAStorm()
        {
            foreach (float wind in new[] { 5f, 8f, 10f, 12f })
            {
                var it = Item.Wood(0.7f, 0.012f, 0.010f, 0.12f); var b = new Brand(); b.Hold(it); it.Split(); it.along[7].heat = 700f; it.along[7].charred = 0.3f; b.Hold(null); b.Hold(it); var q = ItemMath.Along(Vector3.up, 0f, 0f); Quaternion Q = q; void Go(float s, float w) { for (float t = 0f; t < s; t += 0.1f) b.Step(Vector3.zero, Q, 0.1f, null, Vector3.right * (0.55f * w), 0f, 0.1f); }
                Go(10f, 0f); float calm = b.Flame, sum = 0f; Assert.Greater(calm, 0.3f); for (int k = 0; k < 80; k++) { Go(0.1f, wind); sum += b.Flame / 80f; } float then = b.Flame; Go(4f, 1f); System.Console.WriteLine($"wind {wind:F0} m/s: flame {calm:F2}, mean {sum:F2}, after 8 s {then:F2}, sheltered again {b.Flame:F2}");
                if (wind < 6f) Assert.Greater(sum, 0.8f * calm); else if (wind < 9f) { Assert.Less(sum, 0.93f * calm); Assert.Greater(then, 0.05f); } if (wind > 11f) Assert.Less(then, 0.02f); Assert.Greater(b.Flame, 0.2f, "its ember lights it again");
            }
        }
        [Test] public void AStrongWindPutsAYoungFireOut()
        {
            var f = Camp(0.14f, out _); f.Ignite(new Vector3(0f, 0.05f, 0f), Flint.Joules, Flint.Radius); Most(f, 0, 3f, 0.5f); Assert.IsTrue(f.Burning); Most(f, 0, 12f, 9f); Assert.IsFalse(f.Burning);
        }
        // A bottle that is dropped rolls, a thrown one breaks; its cloth stands a throw and a breeze, not a gale or rain, and warns before it hurts.
        [Test] public void ABottleIsThrownNotDropped()
        {
            Assert.IsFalse(Bottle.Breaks(Mathf.Sqrt(2f * 9.81f * 1.5f), false)); Assert.IsTrue(Bottle.Breaks(0.7f * Bottle.Throw, false)); Assert.IsTrue(Bottle.Breaks(4f, false, 0.8f * Bottle.Throw), "thrown flat along the ground"); Assert.IsFalse(Bottle.Breaks(4f, false, 1.5f), "let go while walking"); Assert.Less(Wick.Warns, Wick.Hurts); Assert.Less(Wick.Hurts, Wick.Lasts);
            Wick After(float wind, float own, float rain, float s) { var w = new Wick(); Assert.IsTrue(w.Light()); for (float t = 0f; t < s; t += 0.05f) w.Step(0f, wind, own, rain, 0.05f); return w; }
            Assert.IsTrue(After(3f, Bottle.Throw, 0f, 2f).Lit); Assert.IsFalse(After(14f, 0f, 0f, 2f).Lit); Assert.IsFalse(After(0f, 0f, 1f, 6f).Lit); Assert.IsTrue(After(0f, 0f, 0f, Wick.Lasts + 1f).Spent);
            var cold = new Wick(); for (int i = 0; i < 40; i++) cold.Step(2000f, 0f, 0f, 0f, 0.05f); Assert.IsFalse(cold.Lit); for (int i = 0; i < 40; i++) cold.Step(40e3f, 0f, 0f, 0f, 0.05f); Assert.IsTrue(cold.Lit);
        }
        // Somebody 1.6 m tall stands before a fire, looks at it and holds the button: the cloth burns within a second. The fires are those of FlameLab, and one three times as big.
        [TestCase("campfire", 0.9f, 0.3f)] [TestCase("campfire", 1.8f, 0.3f)] [TestCase("torch", 0.8f, 1.85f)] [TestCase("torch", 1.6f, 1.85f)] [TestCase("log", 1.5f, 0.3f)] [TestCase("big", 2.4f, 0.8f)]
        public void AClothCatchesAtAnyFlame(string which, float away, float lookAt)
        {
            var all = Fire(which); Vector3 eye = new Vector3(0f, 1.6f, -away), z = new Vector3(0f, lookAt, 0f) - eye; z = z.normalized; Vector3 x = Vector3.Cross(Vector3.up, z).normalized, y = Vector3.Cross(z, x);
            Vector3 Out(Vector3 p) => eye + x * p.x + y * p.y + z * p.z; Vector3 In(Vector3 p) { p -= eye; return new Vector3(Vector3.Dot(p, x), Vector3.Dot(p, y), Vector3.Dot(p, z)); }
            var it = Item.GlassBottle(); var arm = new Swing(); arm.Take(it); var w = new Wick(); Assert.IsTrue(OpenFlame.Seen(all, eye, z, 3.2f), "he looks at it"); float t = 0f; const float dt = 1f / 60f;
            for (; t < 3f && !w.Lit; t += dt)
            {
                Assert.IsTrue(OpenFlame.Goal(all, Out(arm.Cloth(it, 0f)), eye, out var goal)); Assert.IsTrue(arm.Reaches(it, 0f, In(goal)), "within reach");
                arm.Toward(true, In(goal), dt); arm.Step(it, dt); arm.Pose(it, 0f, out _, out var at, out var q); w.Step(OpenFlame.Heat(all, Out(at + q * Bottle.Cloth), 0.25f), 1f, 0.5f, 0f, dt);
                for (float h = -0.13f; h < 0.04f; h += 0.03f) { Vector3 o = Out(at + q * new Vector3(0f, h, 0f)); Assert.Greater(o.y, 0.1f); foreach (var f in all) { Vector3 d = f.b - f.a; Assert.Greater((o - f.a - d * Mathf.Clamp01(Vector3.Dot(o - f.a, d) / d.sqrMagnitude)).magnitude, f.radius + Bottle.Wide, "the glass stays clear of the wood"); } }
            }
            System.Console.WriteLine($"{which} from {away} m: alight after {t:F2} s"); Assert.Less(t, 1f);
        }
        static List<OpenFlame> Fire(string which)
        {
            var all = new List<OpenFlame>(); void Wood(float k, float ax, float ay, float az, float bx, float by, float bz, float r) => all.Add(OpenFlame.Over(new Vector3(ax, ay, az) * k, new Vector3(bx, by, bz) * k, r * k, OpenFlame.High(30f), Vector3.zero));
            if (which == "torch") { all.Add(OpenFlame.Over(new Vector3(0f, 1.75f, 0f), new Vector3(0f, 1.83f, 0f), 0.045f, OpenFlame.Small(0.045f), Vector3.zero)); return all; }
            if (which == "log") { Wood(1f, -.75f, .13f, 0f, .75f, .13f, .05f, .12f); return all; } float s = which == "big" ? 3f : 1f;
            Wood(s, -.34f, .07f, -.10f, .30f, .06f, .12f, .055f); Wood(s, -.10f, .07f, .33f, .12f, .06f, -.32f, .055f); Wood(s, .27f, .06f, .26f, -.06f, .33f, -.03f, .045f); Wood(s, -.29f, .06f, .22f, .04f, .36f, 0f, .045f); Wood(s, .02f, .06f, -.36f, 0f, .34f, .03f, .045f); return all;
        }
        // A flame that comes and goes lights it a little later; one just put out is left alone for a moment; from across the camp nothing happens; the flint nearly always takes.
        [Test] public void AClothForgivesAnUnquietHand()
        {
            var w = new Wick(); float t = 0f; for (; t < 5f && !w.Lit; t += 0.05f) w.Step(t % 0.4f < 0.25f ? 40e3f : 2000f, 0f, 0f, 0f, 0.05f); Assert.Less(t, 1.6f);
            w.PutOut(false); for (t = 0f; t < 1.2f; t += 0.05f) w.Step(50e3f, 0f, 0f, 0f, 0.05f); Assert.IsFalse(w.Lit); for (; t < 3f; t += 0.05f) w.Step(50e3f, 0f, 0f, 0f, 0.05f); Assert.IsTrue(w.Lit);
            foreach (var f in new[] { "campfire", "torch", "log" }) { var p = new Vector3(0f, 1.2f, -3f); Assert.AreEqual(0f, OpenFlame.Heat(Fire(f), p, 0.25f)); Assert.IsFalse(OpenFlame.Seen(Fire(f), p, new Vector3(0f, 0f, 1f), 2.4f)); }
            Assert.AreEqual(0.85f, Flint.Cloth(0f, 1f, 0f, 1f, out _), 0.01f); Assert.Less(Flint.Cloth(1f, 1f, 0f, 1f, out _), 0.01f);
        }
        // Bottle and flint in the hands: the bottle comes before the eyes and goes back, a click is one blow, 85 of 100 light the cloth in calm air, fewer in wind, none in rain or beside the cloth.
        [Test] public void TheFlintLightsTheBottleInTheHand()
        {
            var it = Item.GlassBottle(); var arm = new Swing(); arm.Take(it); Vector3 before = new Vector3(-0.01f, -0.03f, 0.42f), rest = arm.Cloth(it, 0f); Vector3 Now() { arm.Pose(it, 0f, out _, out var at, out var q); return at + q * Bottle.Cloth; }
            for (int i = 0; i < 30; i++) { arm.Toward(true, before, 1f / 60f); arm.Step(it, 1f / 60f); } Assert.Less((Now() - before).magnitude, 0.01f); for (int i = 0; i < 30; i++) { arm.Toward(false, default, 1f / 60f); arm.Step(it, 1f / 60f); } Assert.Less((Now() - rest).magnitude, 0.01f);
            var dice = new System.Random(7); int Lit(float wind, float rain, Vector2 mouse)
            {
                int n = 0; for (int k = 0; k < 1000; k++) { var w = new Wick(); var f = new FlintStrike(); f.Begin(); f.Aim(mouse); Assert.IsTrue(f.Strike()); int landed = 0; for (int i = 0; i < 30; i++) { if (i == 3) Assert.IsFalse(f.Strike(), "one blow at a time"); if (!f.Step(1f / 60f)) continue; landed++; if (f.Hits && dice.NextDouble() < Flint.Cloth(w.Wet, wind, rain, 1f, out _)) w.Light(); } Assert.AreEqual(1, landed); Assert.IsTrue(f.Idle); if (w.Lit) n++; } return n;
            }
            int calm = Lit(1f, 0f, Vector2.zero), breeze = Lit(5f, 0f, Vector2.zero); System.Console.WriteLine($"flint: {calm} of 1000 in calm air, {breeze} at 5 m/s"); Assert.That(calm, Is.InRange(810, 890)); Assert.That(breeze, Is.InRange(200, 700)); Assert.AreEqual(0, Lit(1f, 0.6f, Vector2.zero)); Assert.AreEqual(0, Lit(1f, 0f, new Vector2(9f, 0f)));
        }
        // However the bottle lies, the surface stands where the same amount is below it; and it comes to rest level after a shake, with bubbles only after a hard one.
        [Test] public void TheLiquidKeepsItsVolumeAndSettles()
        {
            // counted: small cells of the room inside, 1 mm3 to 8 mm3
            float Counted(Vector3 n, float level)
            {
                var p = Bottle.Inside; const float s = 0.0011f; double sum = 0; int k = 1; for (float y = p[0].y + 0.5f * s; y < p[p.Length - 1].y; y += s) { while (k < p.Length - 1 && p[k].y < y) k++; float r = Mathf.Lerp(p[k - 1].x, p[k].x, (y - p[k - 1].y) / Mathf.Max(p[k].y - p[k - 1].y, 1e-6f)); for (float x = -0.035f; x < 0.035f; x += s) for (float z = -0.035f; z < 0.035f; z += s) if (x * x + z * z < r * r && n.x * x + n.y * y + n.z * z < level) sum += s * s * s * 1000.0; }
                return (float)sum;
            }
            float worst = 0f, most = 0f; Assert.That(Bottle.Room, Is.InRange(0.55f, 0.65f));
            foreach (float fill in new[] { 0.1f, 0.25f, 0.5f, 0.83f, 0.95f }) for (int i = 0; i <= 36; i++)
            {
                float a = i * 5f * Mathf.Deg2Rad, b = 0.7f * i; var n = new Vector3(Mathf.Sin(a) * Mathf.Cos(b), Mathf.Cos(a), Mathf.Sin(a) * Mathf.Sin(b)); float level = BottleLiquid.Level(n, fill), want = fill * Bottle.Room; worst = Mathf.Max(worst, Mathf.Abs(BottleLiquid.Volume(n, level) / want - 1f)); if (i % 3 == 0) most = Mathf.Max(most, Mathf.Abs(Counted(n, level) / want - 1f));
            }
            System.Console.WriteLine($"room {Bottle.Room:F3} l; volume off by {100f * worst:F2} % in its own sums, {100f * most:F2} % counted"); Assert.Less(worst, 0.005f); Assert.Less(most, 0.02f);
            var up = new Vector3(0f, 1f, 0f); var stand = new Quaternion(0f, 0f, 0f, 1f); var l = new BottleLiquid(0.5f); float Lean() => Mathf.Acos(Mathf.Clamp(Vector3.Dot(l.Normal, up), -1f, 1f)) * Mathf.Rad2Deg; const float dt = 1f / 60f; float t = 0f, x = 0f, wide = 0f; void Move(float s, System.Func<float, float> at) { for (float e = t + s; t < e; t += dt) { x = at(t); l.Step(new Vector3(x, 0f, 0f), stand, up, dt); wide = Mathf.Max(wide, Lean()); } }
            Move(1f, _ => 0f); Assert.Less(Lean(), 0.1f); Move(1f, q => 0.03f * Mathf.Sin(6f * (q - 1f))); float walk = wide, calm = l.Foam; Move(0.8f, q => 0.05f * Mathf.Sin(28f * q)); float hard = wide, foam = l.Foam; float stop = x; wide = 0f; Move(0.3f, _ => stop); float after = wide; Move(4f, _ => stop);
            System.Console.WriteLine($"carried: leans {walk:F0} deg, foam {calm:F2}; shaken hard: {hard:F0} deg, foam {foam:F2}; let go {after:F0} deg, 4 s later {Lean():F2} deg"); Assert.That(walk, Is.InRange(2f, 25f)); Assert.Less(calm, 0.01f); Assert.Greater(hard, 20f); Assert.Less(hard, 95f); Assert.Greater(foam, 0.3f); Assert.Greater(after, 5f); Assert.Less(Lean(), 0.5f);
        }
        // Beside a burning tree grass goes in seconds, a stick within a minute or so, a log later; far off nothing ever does. A bottle in flames cracks.
        [Test] public void HeatAloneLightsThinThingsFirst()
        {
            float After(Item it, float heat, float rain) { var c = new Catching(); for (float t = 0.2f; t < 900f; t += 0.2f) if (c.Step(it, heat, rain, 0.2f)) return t; return 1e9f; }
            float grass = After(Item.DryGrass(0.1f), 30e3f, 0f), twigs = After(Item.TwigBundle(0.12f), 30e3f, 0f), stick = After(Item.Wood(0.7f, 0.01f, 0.008f, 0.12f), 30e3f, 0f), log = After(Item.Wood(1f, 0.06f, 0.05f, 0.12f), 30e3f, 0f), green = After(Item.Wood(1f, 0.06f, 0.05f, 0.7f), 30e3f, 0f);
            System.Console.WriteLine($"30 kW/m2: grass {grass:F0} s, twigs {twigs:F0} s, stick {stick:F0} s, log {log:F0} s, green log {green:F0} s"); Assert.Less(grass, 6f); Assert.Less(grass, twigs); Assert.Less(twigs, stick); Assert.Less(stick, log); Assert.Less(log, 180f); Assert.Less(log, green);
            Assert.Greater(After(Item.DryGrass(0.1f), 6e3f, 0f), 1e6f); Assert.Greater(After(Item.Wood(1f, 0.06f, 0.05f, 0.12f), 30e3f, 1f), 1e6f);
            float Crack(float heat) { var w = new Wick(); for (float t = 0.2f; t < 300f; t += 0.2f) if (w.Cracks(heat, 0.5f, 0.2f)) return t; return 1e9f; }
            Assert.That(Crack(40e3f), Is.InRange(5f, 25f)); Assert.Greater(Crack(3e3f), 1e6f);
        }
    }
}

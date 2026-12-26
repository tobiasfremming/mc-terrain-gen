using System;
using System.Collections.Generic;
using UnityEngine;

public enum PlantLife { Alive, Dying, Dead }

// What fire asks about a tree. A scene answers for itself (TreeFireStage), later the plants' own system does.
public interface IPlantState
{
    float Dryness(int tree);        // 0 soaked .. 0.35 an ordinary green summer .. 1 a long drought, against what the species is used to
    PlantLife PlantLife(int tree);
    float Flammability(int tree);   // 0 .. 1, of the species: resin, oils, thin leaves
}

// Trees that catch fire, burn and hand it on. After Pirk et al. 2017, "Interactive Wood Combustion for Botanical Tree Models", in a cheap form: every rod of a WoodWorld tree is one piece of wood and one tuft (its twigs and leaves),
// and each follows FireWood's rules, as the logs of a camp do: water boils off first, then it burns; char shields thick wood. Between pieces go flames along the wood, hot air (FireHeat.Plume) and glow.
// Burnt wood gets thinner in the WoodWorld, so it sags, cracks and falls there. No Unity objects: also run outside the Editor. "Fire" in WOOD.md.
public sealed class TreeFire
{
    public readonly WoodWorld world; public IPlantState plants;
    public Func<Vector3, float> heat = p => 0f;                             // W/m^2 from other fires (FireHeat.At), only asked near a hearth
    public Func<Vector3, float> bath;                                       // W/m^2 from what burns without a known place (FireHeat.Others): burning ground, a blast. Asked every frame at three heights of each tree within detail; null: there is none
    public readonly List<Vector3> hearths = new List<Vector3>();            // where those are
    public Func<Vector3, float> rain = p => 0f;                             // 0 .. 1
    public float detail = 60f, reach = 8f;                                  // m: farther trees burn by a slower clock; hearths are felt within reach
    public event Action<Vector3, Vector3> OnEmber;                          // a glowing piece flies: from, to
    public readonly List<Burn> burns = new List<Burn>();

    // A clump of flames, about a metre wide.
    public struct Clump { public Vector3 at; public float kw, column; public long cell; }     // column: with what burns below it, for one tall flame rises there

    // One tree that has been hot. Kept as long as it carries marks.
    public sealed class Burn
    {
        internal object stands; public int tree; public WoodShape shape; public readonly FireWood all = new FireWood(); public FireWood.Part[] wood, tuft;     // by rod; no tuft: null
        public float[] leaf, told, air, airPilot, child; public float kw; public bool hot, warm;            // leaf 0 fresh .. 0.4 shrivelled brown .. 1 gone; told: share of the radius the WoodWorld knows of
        public readonly List<Clump> clumps = new List<Clump>(); public Vector4[] segments; public int version;                  // for the renderer, by segment: charred, wood gone, heat / 1000, leaf
        public float[] wither;                                                                                                // of a tuft: 0 fresh .. 1 brown, curled and dry; only then can it burn
        internal float[] steams;                                                                                              // wood, then tufts: scalded by lightning, 1 just now .. 0 cold
        internal float clock, ember, dry, dead, bathed, stirred; internal bool now, flashed; internal float[] felt, flash, cover, gets, soak; internal bool snowy;
        // the hot air, a few pieces a frame: the clumps as they were when this round began, the first 'own' its own; heaps of them for what is farther off
        internal readonly List<Clump> near = new List<Clump>(); internal readonly List<WoodHeap> heaps = new List<WoodHeap>(); internal WoodHeap[] heap = new WoodHeap[16]; internal WoodFlame[] flame = new WoodFlame[64]; internal int own, next = -1; internal float round, waited; internal long[] cell; internal bool hearth; internal Vector3 wind, mid; internal float span;
        public float Burnt { get { float a = 0f, b = 0f; foreach (var p in tuft) if (p != null) { a += p.wood0; b += p.log.wood; } return a > 0f ? 1f - b / a : 0f; } }
    }
    readonly Dictionary<int, Burn> _of = new Dictionary<int, Burn>(); float _look; readonly Dictionary<long, int> _cells = new Dictionary<long, int>(); int _turn; uint _seed = 7u;

    public TreeFire(WoodWorld world, IPlantState plants) { this.world = world; this.plants = plants; }
    public Burn Of(int tree) => _of.TryGetValue(tree, out var b) && Same(b) ? b : null;
    // The world gives the number of a tree that is gone to the next one: a new tree has no fire, also where one of the same shape burnt.
    bool Same(Burn b) => world.Exists(b.tree) && world.Stands(b.tree) == b.stands;
    void Forget() { for (int k = burns.Count - 1; k >= 0; k--) if (!Same(burns[k])) { _of.Remove(burns[k].tree); burns.RemoveAt(k); } }
    float R() { _seed = _seed * 1664525u + 1013904223u; return (_seed >> 8) / 16777216f; }

    // ---- lighting -------------------------------------------------------------------------------------------------------
    // Sparks, a torch, a burning brand. Wet leaves only hiss. True: something caught.
    public bool Ignite(int tree, Vector3 point, float radius = 0.6f)
    {
        var b = Make(tree); if (b == null) return false; Dry(b); Place(b); FireWood.Part best = null; float far = radius;
        foreach (var p in b.all.parts) { if (p.log.wood <= 0.2f * p.wood0 || p.log.water > 0.45f || p.flame > 0.05f) continue; float d = FireWood.Distance(point, p.log.a, p.log.b) - p.log.Radius + (p.log.fineness > 10f ? 0f : 0.3f); if (d < far) { far = d; best = p; } }
        if (best == null) return false; best.log.heat = Mathf.Max(best.log.heat, 480f); best.flame = Mathf.Max(best.flame, 0.2f); if (best.log.part == 1) b.wither[best.log.id - 1] = 1f; b.hot = true; return true;
    }

    // For labs: the limbs of the lower crown alight, and here and there its leaves; the others there wither first.
    public void Force(int tree) { var b = Make(tree); if (b == null) return; Place(b); world.Place(tree, out var foot, out _, out float s); foreach (var p in b.all.parts) if (p.log.a.y - foot.y < 0.55f * b.shape.height * s && p.log.Radius < 0.6f) { p.log.water = Mathf.Min(p.log.water, 0.1f); if (p.log.part == 1) { float w = 1.15f * WoodMath.Hash01((uint)p.log.id, 91u); b.wither[p.log.id - 1] = Mathf.Max(b.wither[p.log.id - 1], Mathf.Min(1f, w)); if (w < 1f) continue; } p.log.heat = 620f; p.flame = 0.8f; b.kw += Power(p, p.log.part == 1); } b.hot = true; }
    public void PutOut() { foreach (var b in burns) foreach (var p in b.all.parts) { p.flame = 0f; p.log.heat = FireWood.Air; } }

    // Lightning, which came in at point: down the limb it met and the trunk. It splits the trunk and scars all that way. What was dry enough there before is alight in places; green wood only steams and smokes. The rain may put it out again.
    public void Lightning(int tree, Vector3 point)
    {
        if (!world.Exists(tree)) return; world.Split(tree, point); var b = Make(tree); if (b == null) return; Dry(b); Place(b); int n = b.wood.Length, met = -1; float near = 1e9f; var way = new bool[n];
        for (int i = 0; i < n; i++) { var l = b.wood[i].log; if (l.wood <= 0f) continue; float d = FireWood.Distance(point, l.a, l.b); if (d < near) { near = d; met = i; } }
        for (int i = met; i >= 0; i = b.shape.rods[i].parent) way[i] = true;
        for (int i = 0; i < n; i++)
        {
            var p = b.wood[i]; float d = FireWood.Distance(point, p.log.a, p.log.b); if (!way[i] && d > 1.5f) continue;
            bool lit = p.log.water < kTinder && (d < 2.5f || WoodMath.Hash01((uint)i, 97u) < 0.4f); p.log.charred = Mathf.Max(p.log.charred, 0.35f); p.log.water *= lit ? 0.5f : 0.85f; p.log.heat = Mathf.Max(p.log.heat, lit ? 520f : 290f); if (!lit) b.steams[i] = 1f; if (lit) p.flame = Mathf.Max(p.flame, 0.5f);
            var q = b.tuft[i]; if (q == null || d > 2f) continue; lit = q.log.water < kTinder; b.wither[i] = 1f; q.log.water *= lit ? 0.5f : 0.85f; q.log.heat = Mathf.Max(q.log.heat, lit ? 520f : 290f); if (!lit) b.steams[n + i] = 1f; if (lit) q.flame = Mathf.Max(q.flame, 0.5f);
        }
        b.hot = true;
    }
    const float kTinder = 0.45f;     // kg water in a kg of wood: with less, lightning lights it

    // W/m^2 that the burning trees give a small thing here. For what lies about (FireHeat.Others).
    public float HeatAt(Vector3 p)
    {
        float sum = 0f; foreach (var b in burns)
        {
            if (b.clumps.Count == 0) continue; bool close = false; Vector3 w = Mid(b); foreach (var c in b.clumps) { Vector3 to = p - c.at; if (to.sqrMagnitude > 400f) continue; sum += FireHeat.Plume(to, c.kw, w) + FireHeat.Glow(to.sqrMagnitude, c.kw); close |= to.sqrMagnitude < 2.5f; }
            if (close) sum += b.all.HeatAt(p);
        }
        return Mathf.Min(sum, 60e3f);
    }
    Vector3 Mid(Burn b) { world.Place(b.tree, out var foot, out _, out _); return world.wind(foot + Vector3.up * 4f); }

    // ---- the pieces -----------------------------------------------------------------------------------------------------
    Burn Make(int tree)
    {
        Forget(); if (_of.TryGetValue(tree, out var b)) return b; if (!world.Exists(tree)) return null; var sh = world.Shape(tree); world.Place(tree, out _, out _, out float scale); int n = sh.count; var c = world.Condition(tree); var life = plants.PlantLife(tree); float dry = plants.Dryness(tree), dead = Mathf.Max(c.dead, life == PlantLife.Dead ? 1f : life == PlantLife.Dying ? 0.5f : 0f);
        b = new Burn { stands = world.Stands(tree), dry = dry, dead = dead, tree = tree, shape = sh, wood = new FireWood.Part[n], tuft = new FireWood.Part[n], leaf = new float[n], told = new float[n], felt = new float[n], wither = new float[n], steams = new float[2 * n], flash = new float[2 * n], cell = new long[2 * n], air = new float[2 * n], child = new float[n], airPilot = new float[2 * n], segments = new Vector4[sh.segments.Length + WoodTree.Spare], clock = 0.1f * R() };
        var twigs = new float[n]; for (int j = 0; j < sh.segments.Length; j++) { int r = sh.rodOf[j]; if (sh.segmentOf[r] == j) continue; ref var g = ref sh.segments[j]; float a = 0.5f * (g.axisRadius0.w + g.sideRadius1.w); twigs[r] += Mathf.PI * a * a * g.Length * 520f; }
        for (int i = 0; i < n; i++)
        {
            float gone = Mathf.Max(dead, sh.deadRod[i] ? 0.9f : 0f); var r = sh.rods[i]; float ra = r.radius * scale, L = r.end.magnitude * scale, d2 = scale * scale;
            var p = b.wood[i] = new FireWood.Part(); p.log.id = i + 1; p.log.ra = ra; p.log.rb = r.tipRadius * scale; p.log.heat = FireWood.Air; p.log.wood = p.wood0 = Mathf.PI * (ra * ra - (ra - Shell(ra)) * (ra - Shell(ra))) * L * 520f; p.log.water = WoodWater(dry, gone);
            p.log.fineness = Mathf.Lerp(8f, 1f, Mathf.Clamp01((Mathf.Lerp(ra, p.log.rb, 0.7f) - 0.012f) / 0.05f)); /* it catches at its thin end */ p.area = Mathf.Max(1e-3f, 2f * Mathf.PI * ra * (L + ra)); b.all.parts.Add(p);
            // what a tuft shows the heat is its outline, not the surface of all its leaves
            float leaves = r.pad > 0f ? 0.45f * r.pad * r.pad * d2 * (1f - c.Bare) : 0f, m = leaves + twigs[i] * d2 * scale; if (m < 0.01f) continue; float pad = Mathf.Max(r.pad * scale, 0.12f);
            var q = b.tuft[i] = new FireWood.Part(); q.log.id = i + 1; q.log.part = 1; q.log.ra = q.log.rb = 0.35f * pad; q.log.heat = FireWood.Air; q.log.wood = q.wood0 = m; q.log.fineness = 12f; q.log.water = LeafWater(dry, gone); q.area = Mathf.Clamp(1.1f * pad * pad, 0.05f, 2.5f); b.wither[i] = 0.5f * gone; b.all.parts.Add(q);
        }
        burns.Add(b); _of[tree] = b; return b;
    }

    // m: fire works its way this deep into a trunk, then the char keeps it out. Thinner wood burns through.
    static float Shell(float radius) => Mathf.Min(radius, 0.05f);
    // Share of the radius that is gone.
    static float Eaten(FireWood.Part p) { float r = p.log.ra, d = Shell(r), left = p.wood0 > 0f ? Mathf.Clamp01(p.log.wood / p.wood0) : 1f, inner = r - d; return 1f - Mathf.Sqrt(Mathf.Max(0f, inner * inner + (r * r - inner * inner) * left)) / Mathf.Max(r, 1e-4f); }

    static float WoodWater(float dry, float gone) => Mathf.Lerp(Mathf.Lerp(0.95f, 0.10f, dry), Mathf.Lerp(0.6f, 0.05f, Mathf.Pow(dry, 0.6f)), gone);
    static float LeafWater(float dry, float gone) => Mathf.Lerp(Mathf.Lerp(1.2f, 0.06f, Mathf.Pow(dry, 0.8f)), Mathf.Lerp(0.55f, 0.06f, dry), gone);
    // Drought or rain since it was first looked at.
    void Dry(Burn b)
    {
        float now = plants.Dryness(b.tree); if (Mathf.Abs(now - b.dry) < 0.01f) return;
        for (int i = 0; i < b.wood.Length; i++) { float gone = Mathf.Max(b.dead, b.shape.deadRod[i] ? 0.9f : 0f); var p = b.wood[i]; if (p.log.heat < 90f) p.log.water = Mathf.Clamp(p.log.water + WoodWater(now, gone) - WoodWater(b.dry, gone), 0f, 1.2f); p = b.tuft[i]; if (p != null && p.log.heat < 90f) p.log.water = Mathf.Clamp(p.log.water + LeafWater(now, gone) - LeafWater(b.dry, gone), 0f, 1.2f); }
        b.dry = now;
    }

    void Place(Burn b)
    {
        for (int i = 0; i < b.wood.Length; i++)
        {
            if (!world.Rod(b.tree, i, out Vector3 a, out Vector3 e, out Vector3 mid)) { b.wood[i].log.wood = 0f; b.wood[i].flame = 0f; if (b.tuft[i] != null) { b.tuft[i].log.wood = 0f; b.tuft[i].flame = 0f; } continue; }
            b.wood[i].log.a = a; b.wood[i].log.b = e; var q = b.tuft[i]; if (q == null) continue; Vector3 half = 0.3f * (e - a); q.log.a = mid - half; q.log.b = mid + half;
        }
    }

    // ---- the clock ------------------------------------------------------------------------------------------------------
    public void Step(float dt)
    {
        if (!(dt > 0f)) return; Forget(); _look -= dt; if (_look <= 0f) { _look = 0.5f; Look(); } if (bath != null) Bathe();
        // one tree a frame, two when many burn: then each takes longer steps. So a burning grove costs about as much a frame as one tree.
        int lit = 0; Burn first = null, second = null; float late = 0f, later = 0f; foreach (var o in burns) if (o.kw > 1f) lit++; float slower = Mathf.Clamp(0.5f * lit, 1f, 4f); lit = 0;
        for (int k = burns.Count - 1; k >= 0; k--)
        {
            var b = burns[k];
            var t = world.Tree(b.tree); if (t != null) t.char01 = b.segments; if (!b.hot) continue; lit++; b.clock += dt; b.waited += dt; if (b.now) { Turn(b); continue; }
            world.Place(b.tree, out var foot, out _, out _); float away = (foot - world.viewer).magnitude, step = away < detail ? (b.kw > 0f || b.bathed > 0f || b.warm ? 0.1f : 0.4f) : away < 3f * detail ? 0.5f : 1f, over = b.clock / Mathf.Min(step * slower, Mathf.Max(step, 0.4f)); if (over < 1f) continue;
            if (over > late) { second = first; later = late; first = b; late = over; } else if (over > later) { second = b; later = over; }
        }
        if (first != null) Turn(first); if (second != null && lit * dt > 0.4f) Turn(second); if (lit > 0) Airs(Mathf.Clamp((int)(3000f * dt), 24, 120));
    }
    void Turn(Burn b) { world.Place(b.tree, out var foot, out _, out _); float step = Mathf.Min(b.clock, 1f); b.clock = 0f; Tick(b, step, foot, (foot - world.viewer).magnitude < 0.75f * detail); }

    // Who stands near enough to anything hot?
    void Look()
    {
        for (int j = 0; j < world.Count; j++)
        {
            var b = Of(j); if (b != null && b.hot || !world.Exists(j)) continue; world.Place(j, out var foot, out _, out float scale); float wide = Wide(world.Shape(j)) * scale; bool near = false;
            foreach (var h in hearths) if (Flat(h - foot) < wide + 2.5f) near = true;
            Vector3 w = world.wind(foot + Vector3.up * 4f); foreach (var o in burns) if (!near && o.tree != j && Flat(o.mid + 0.3f * w - foot) < o.span + wide + 3f) foreach (var c in o.clumps) if (Flat(c.at + 0.3f * w - foot) < wide + 3f) { near = true; break; }
            if (!near) continue; b = Make(j); if (b != null) b.hot = true;
        }
    }
    // m from the foot to the farthest leaf, as grown.
    readonly Dictionary<WoodShape, float> _wide = new Dictionary<WoodShape, float>();
    float Wide(WoodShape sh) { if (_wide.TryGetValue(sh, out float w)) return w; w = 1f; for (int i = 0; i < sh.count; i++) w = Mathf.Max(w, Flat(sh.still[i].at + sh.rods[i].dragAt) + sh.rods[i].pad); _wide[sh] = w; return w; }
    static float Flat(Vector3 v) => Mathf.Sqrt(v.x * v.x + v.z * v.z);

    const float kTuftPower = 50f, kWoodPower = 43f;     // kW from a square metre in full flame
    const float kLinger = 0.3f;                         // how fast a burning tuft is eaten, against FireWood's twigs, which all burn at once
    public static float Power(FireWood.Part p, bool tuft) => p.flame * p.area * (tuft ? kTuftPower : kWoodPower);

    void Tick(Burn b, float dt, Vector3 foot, bool near)
    {
        Place(b); var sh = b.shape; int n = b.wood.Length; world.Place(b.tree, out _, out _, out float scale); float wet = rain(foot), top = sh.height * scale, wide = Wide(sh) * scale, resin = Mathf.Lerp(0.8f, 1.3f, plants.Flammability(b.tree)), sap = plants.PlantLife(b.tree) == PlantLife.Dead ? 1f : Mathf.Lerp(0.5f, 1f, Mathf.Pow(Mathf.Clamp01(plants.Dryness(b.tree) / 0.8f), 2f));   // a living trunk keeps its bark moist and does not feed its own fire
        Vector3 wind = world.wind(foot + Vector3.up * (0.6f * top));
        float speed = wind.magnitude;
        Dry(b); b.wind = wind; if (b.bathed > 0f) Flash(b); else if (b.flashed) { b.flashed = false; Array.Clear(b.flash, 0, b.flash.Length); }
        // a big fire is not blown out, nor is what burns right beside one
        float big = b.kw; foreach (var o in burns) if (o != b && o.kw > big && Flat(o.mid - foot) < o.span + wide + 3f) foreach (var c in o.clumps) if (Flat(c.at - foot) < wide + 3f) { big = o.kw; break; }
        float strength = Mathf.Clamp01(big / 30f), holds = FireWood.Holds(strength) + 14f * Mathf.Clamp01(big / 400f);
        float kw = 0f, most = 0f; bool changed = false; b.snowy = world.Covers(b.tree, ref b.cover); float above = 0f; if (b.snowy) { b.gets ??= new float[n]; b.soak ??= new float[n]; above = 20e3f * Mathf.Clamp01((b.kw - 50f) / 1500f); }   // snow on a limb takes most of the heat and wets it: until it has slid off and the wood has dried, it hardly burns
        Array.Clear(b.child, 0, n); bool steams = Cool(b, dt);
        for (int i = 1; i < n; i++) { int down = sh.rods[i].parent; if (down >= 0 && b.wood[i].flame > 0.01f) b.child[down] = Mathf.Max(b.child[down], Close(b.wood[i], b.wood[down])); }     // the one that burns best of those that grow from it
        for (int i = 0; i < n; i++)
        {
            var p = b.wood[i]; var q = b.tuft[i]; if (p.wood0 <= 0f) continue; float r = p.log.Radius, thick = Mathf.Clamp01((r - 0.02f) / 0.10f), snow = b.snowy ? b.cover[i] : 0f, takes = 1f - 0.75f * snow, damp = Mathf.Max(wet, snow); if (b.soak != null) { b.soak[i] = Mathf.Max(snow, b.soak[i] - dt * (0.01f + b.air[i] / 6e5f)); damp = Mathf.Max(damp, 0.7f * b.soak[i]); }     // still wet when it has slid off, for a minute or so
            if (b.snowy) { Vector3 m = 0.5f * (p.log.a + p.log.b); float air = q != null ? Mathf.Max(b.air[i], b.air[n + i]) : b.air[i]; b.gets[i] = Mathf.Max(air, Rises(m)) + b.flash[i] + 30e3f * Mathf.Max(p.flame, q != null ? q.flame : 0f) + (m.y > b.mid.y - b.span ? above : 0.3f * above); }      // a tree in full flame is hot all over
            // flames run along the wood, much better up than down
            float along = 0f, pilot = 0f; int down = sh.rods[i].parent; if (down >= 0) { float c = Close(b.wood[down], p); along += c * FireWood.kNext; pilot = c; } along += b.child[i] * FireWood.kNext; pilot = Mathf.Max(pilot, b.child[i]);
            if (q != null && q.flame > 0.02f) { along += 0.65f * FireWood.kNext * q.flame * (1f - 0.6f * thick); pilot = Mathf.Max(pilot, 0.6f * q.flame); }
            // what burns by itself: thin wood does, a thick log alone goes out; the char on it keeps the heat off
            float self = FireWood.kOwn * p.flame * (1f + 0.04f * (p.log.fineness - 1f)) * Mathf.Lerp(1.05f, 0.45f, thick), shield = (1f - 0.55f * p.log.charred * thick) * Mathf.Lerp(1f, sap, thick) * takes;
            if (p.log.wood > 0f) { p.wind = 0.6f * speed; Eat(p, (self + (along + b.air[i] + b.flash[i]) * resin) * shield, Mathf.Max(p.flame, Mathf.Max(pilot, Mathf.Max(b.airPilot[i], b.flash[i] / 40e3f))), strength, holds, damp, dt); }
            kw += Power(p, false); most = Mathf.Max(most, Mathf.Max(p.flame * 1000f, p.log.heat));
            if (q != null && q.log.wood > 0f)
            {
                // a flame anywhere in a dry tuft runs through it
                float mine = q.flame > 0.03f ? 1.76f * FireWood.kOwn * Mathf.Lerp(0.55f, 1f, q.flame) : 0f, from = 0.5f * FireWood.kNext * p.flame; if (down >= 0 && b.tuft[down] != null) from += 0.12f * FireWood.kNext * b.tuft[down].flame;
                q.wind = 0.25f * speed;     // in the crown it is calmer
                // leaves first lose their water, brown and curl, some seconds in the flames, longer in warm air; the sooner the drier. A flash does it at once. Only then they burn.
                float gets = (from + b.air[n + i] + b.flash[n + i]) * resin * takes, was = q.log.wood, brown = b.wither[i]; if (brown < 1f) { brown = b.wither[i] = Mathf.Min(1f, brown + dt * Mathf.Max(0f, gets - 3e3f) / 22e3f * Mathf.Clamp01(1.4f - q.log.water) / Mathf.Lerp(3f, 11f, q.log.water / 0.5f)); if (brown < 1f) q.log.heat = Mathf.Min(q.log.heat, 280f); }
                Eat(q, mine + gets, brown < 1f ? 0f : Mathf.Max(q.flame, Mathf.Max(0.7f * p.flame, Mathf.Max(b.airPilot[n + i], b.flash[n + i] / 40e3f))), strength, holds, damp, dt); if (brown < 1f) { q.flame = 0f; q.log.wood = was; }
                else if (b.flash[n + i] <= 0f) q.log.wood = was - (was - q.log.wood) * kLinger * (0.6f + 0.8f * WoodMath.Hash01((uint)i, 93u));     // not all leaves of a tuft burn at once
                kw += Power(q, true); most = Mathf.Max(most, Mathf.Max(q.flame * 1000f, q.log.heat));
                float left = q.log.wood / q.wood0, l = Mathf.Max(0.4f * (brown - 0.5f * b.dead) / (1f - 0.5f * b.dead), left < 0.97f ? 0.4f + 0.6f * Mathf.Clamp01((1f - left) * 1.6f) : 0f); if (l > b.leaf[i] + 0.004f) { b.leaf[i] = l; changed = true; }
            }
            else if (q != null) b.leaf[i] = 1f;
            // the breaking knows only the radius
            float share = Eaten(p); if (share > b.told[i] + 0.012f) { b.told[i] = share; world.Weaken(b.tree, sh.segmentOf[i], share); if (share >= BurnShape.Through) world.Through(b.tree, i); changed = true; }
        }
        if (b.snowy) world.Melt(b.tree, b.gets, dt, near);
        // losing wood wakes the tree when it sags or when what is left is near its limit, not at every crumb
        b.stirred += dt; if (near && b.stirred > 4f) { b.stirred = 0f; bool more = false; for (int i = 0; i < n; i++) if (b.told[i] > b.felt[i] + 0.04f) { more = true; if (b.told[i] > b.felt[i] + 0.15f) { b.felt[i] = b.told[i]; world.Stir(b.tree, i); } } if (more) world.Feel(b.tree); }
        b.now = false; b.kw = kw; Gather(b, n); Embers(b, dt, foot, wind, wet); b.warm = most > 60f || steams; b.hot = b.warm || b.bathed > 0f || Hearth(foot, wide) || Beside(b, foot, wide); Fill(b); b.version++;
        if (changed && near) world.Stripped(b.tree, b.leaf);
    }
    // The hot air of a fire below spreads under a crown, far wider than its column in the open, and goes through all its needles, several times the area that carries the snow. For snow only: leaves do not catch from it.
    float Rises(Vector3 at)
    {
        float most = 0f; foreach (var h in hearths) { float up = at.y - h.y; if (up < 0.3f || up > 10f) continue; float wide = 1.2f + 0.45f * up, off = Flat(at - h) / wide; if (off > 1.6f) continue; most = Mathf.Max(most, 3.5f * heat(h + Vector3.up * 0.8f) * Mathf.Min(1f, 0.8f / up) * Mathf.Exp(-off * off)); }
        return Mathf.Min(most, 60e3f);
    }
    // Share of a flame's heat that goes from one piece to the next it grows from or bears: up well, down a little.
    static float Close(FireWood.Part o, FireWood.Part to)
    {
        if (o.flame <= 0.01f) return 0f; float rise = 0.5f * (to.log.a.y + to.log.b.y - o.log.a.y - o.log.b.y) / Mathf.Max(0.2f, 0.5f * (Vector3.Distance(to.log.a, to.log.b) + Vector3.Distance(o.log.a, o.log.b)));
        return 0.62f * Mathf.Clamp(0.55f + 0.5f * rise, 0.25f, 1f) * Mathf.Sqrt(o.flame);
    }
    bool Hearth(Vector3 foot, float wide) { foreach (var h in hearths) if (Flat(h - foot) < wide + 2.5f) return true; return false; }

    // One piece for dt, in steps that its thin skin can follow.
    static void Eat(FireWood.Part p, float gain, float pilot, float strength, float holds, float wet, float dt) { int k = Mathf.CeilToInt(dt / 0.4f - 1e-3f); for (int i = 0; i < k; i++) FireWood.One(p, gain, pilot, strength, holds, wet, dt / k); }

    // What lightning only scalded: it heated the skin and no more, so the sap boils off in one burst and the wood is cold again within half a minute, unless a fire stands at it.
    static bool Cool(Burn b, float dt)
    {
        int n = b.wood.Length; bool any = false; float left = Mathf.Exp(-dt / 5f); for (int i = 0; i < 2 * n; i++)
        {
            if (b.steams[i] <= 0f) continue; var p = i < n ? b.wood[i] : b.tuft[i - n]; if (p == null || p.flame > 0.02f) { b.steams[i] = 0f; continue; }
            b.steams[i] = b.steams[i] * left; if (b.steams[i] < 0.04f) b.steams[i] = 0f; else any = true; if (b.air[i] < 2000f) p.log.heat = Mathf.Min(p.log.heat, Mathf.Lerp(FireWood.Air, 290f, b.steams[i]));
        }
        return any;
    }
    // kW of steam from a piece that is hot and does not burn. Of one that was scalded much at first, then wisps; it goes on longer than its heat, for the damp wood still smokes in the cold.
    public static float Steam(Burn b, int slot, FireWood.Part p)
    {
        if (p.flame >= 0.02f || p.log.wood <= 0f) return 0f; float w = p.area * Mathf.Clamp01(p.log.water * 2f) * 2.5f, s = b.steams[slot]; return s > 0f ? w * s * (0.35f + 1.6f * s * s) : p.log.heat > 95f ? w : 0f;
    }

    // The steam of a tree that burns belongs to its fire's smoke. Where nothing burns, or little, it must not be told as a fire: FireSmoke gives any 250 kW near by a fluid with flames in it, and lightning drives more than that out of green wood.
    public static bool Smokes(float burns, float wet) => burns > 100f && burns > wet;

    // A fireball is far stronger than any flame, and over at once: every piece, every time.
    void Flash(Burn b)
    {
        b.flashed = true; int n = b.wood.Length; for (int i = 0; i < n; i++) { b.flash[i] = One(b.wood[i], 1f); b.flash[n + i] = b.tuft[i] != null ? One(b.tuft[i], 2f) : 0f; }
        float One(FireWood.Part p, float more) => p.log.wood > 0f ? Mathf.Min(1.5e6f, bath(0.5f * (p.log.a + p.log.b)) * more) : 0f;
    }

    // Hot air for so many pieces, tree after tree: the sums that cost.
    void Airs(int many)
    {
        for (int k = 0; k < burns.Count && many > 0; k++)
        {
            _turn = (_turn + 1) % burns.Count; var b = burns[_turn]; if (!b.hot) { b.next = -1; continue; } if (b.next < 0) { if (b.waited < 0.2f) continue; Round(b); }
            int n = b.wood.Length; for (; b.next < 2 * n && many > 0; b.next++) { int i = b.next; var p = i < n ? b.wood[i] : b.tuft[i - n]; if (p == null) continue; Air(b, p, i, i >= n); many--; }
            if (b.next < 2 * n) { _turn = (_turn + burns.Count - 1) % burns.Count; return; } b.next = -1;
        }
    }
    void Round(Burn b)
    {
        world.Place(b.tree, out var foot, out _, out float scale); float wide = Wide(b.shape) * scale; b.next = 0; b.round = b.waited; b.waited = 0f; b.near.Clear(); b.near.AddRange(b.clumps); b.own = b.near.Count;
        foreach (var o in burns) if (o != b && Flat(o.mid - foot) < o.span + wide + 12f) foreach (var c in o.clumps) if (Flat(c.at - foot) < wide + 12f) b.near.Add(c);
        b.hearth = false; foreach (var h in hearths) if (Flat(h - foot) < wide + reach) b.hearth = true;
        // heaps of 2.5 m, their clumps one after the other. Clumps of its own tree stay in heaps of their own.
        b.heaps.Clear(); _cells.Clear(); for (int i = 0; i < b.near.Count; i++) { var c = b.near[i]; long cell = Cell(c.at / 2.5f) * 2 + (i < b.own ? 1 : 0); if (!_cells.TryGetValue(cell, out int h)) { h = b.heaps.Count; _cells.Add(cell, h); b.heaps.Add(default); } var g = b.heaps[h]; g.at = (g.at * g.kw + c.at * c.kw) / (g.kw + c.kw); g.kw += c.kw; g.count++; b.heaps[h] = g; }
        int at = 0; if (b.heap.Length < b.heaps.Count) b.heap = new WoodHeap[Mathf.NextPowerOfTwo(b.heaps.Count)]; if (b.flame.Length < b.near.Count) b.flame = new WoodFlame[Mathf.NextPowerOfTwo(b.near.Count)]; for (int h = 0; h < b.heaps.Count; h++) { var g = b.heaps[h]; g.from = at; at += g.count; g.count = 0; b.heap[h] = g; }
        for (int i = 0; i < b.near.Count; i++) { var c = b.near[i]; ref var g = ref b.heap[_cells[Cell(c.at / 2.5f) * 2 + (i < b.own ? 1 : 0)]]; b.flame[g.from + g.count++] = WoodFlame.Of(c.at, c.kw, c.column, i < b.own ? c.cell : long.MinValue); }
    }
    static long Cell(Vector3 p) => (((long)Mathf.Floor(p.x) & 0xFFFFF) << 40) | (((long)Mathf.Floor(p.y) & 0xFFFFF) << 20) | ((long)Mathf.Floor(p.z) & 0xFFFFF);

    // W/m^2 that comes to a piece through the air.
    void Air(Burn b, FireWood.Part p, int slot, bool tuft)
    {
        if (p.log.wood <= 0f) { b.air[slot] = b.airPilot[slot] = 0f; return; } Vector3 mid = 0.5f * (p.log.a + p.log.b);
        float sum = WoodFast.Warm(b.heap, b.heaps.Count, b.flame, mid, b.wind, b.cell[slot], Power(p, tuft), tuft, tuft ? 3f : Mathf.Lerp(1.5f, 1f, Mathf.Clamp01(p.log.Radius / 0.06f)), 1.8f * p.log.ra);   // hot air gives far more to a twig than to a trunk
        float pilot = Mathf.Clamp01(sum / 40e3f);
        if (b.hearth)
        {
            Vector3 at = mid; float far = 1e9f; foreach (var h in hearths) { Vector3 ab = p.log.b - p.log.a, x = p.log.a + ab * Mathf.Clamp01(Vector3.Dot(h - p.log.a, ab) / Mathf.Max(1e-6f, ab.sqrMagnitude)); float d = (h - x).magnitude; if (d < far) { far = d; at = Vector3.MoveTowards(x, h, Mathf.Min((tuft ? 1.8f : 1f) * p.log.Radius, 0.8f * d)); } }
            if (far < reach) { float g = heat(at) * (tuft ? 3f : 1f); sum += g;
                // dry leaves over a fire: sooner or later a spark takes
                if (tuft && g > 2500f && !(b.snowy && b.cover[slot - b.wood.Length] > 0.3f) && p.log.water < 0.3f && p.flame <= 0f && R() < b.round / 40f * Mathf.Min(3f, g / 4000f)) { p.log.heat = Mathf.Max(p.log.heat, 480f); p.flame = 0.2f; b.wither[slot - b.wood.Length] = 1f; }
                pilot = Mathf.Max(pilot, Mathf.Clamp01(g / 40e3f)); }
        }
        b.air[slot] = Mathf.Min(sum, 60e3f); b.airPilot[slot] = pilot;
    }

    static float Sq(float x) => x * x;
    bool Beside(Burn b, Vector3 foot, float wide) { foreach (var o in burns) if (o != b && Flat(o.mid - foot) < o.span + wide + 6f) foreach (var c in o.clumps) if (Flat(c.at - foot) < wide + 6f) return true; return false; }

    // Heat that comes from no known place. The first and the last moment of a flash are not to be missed.
    void Bathe()
    {
        for (int j = 0; j < world.Count; j++)
        {
            if (!world.Exists(j)) continue; world.Place(j, out var foot, out _, out float s); if ((foot - world.viewer).sqrMagnitude > detail * detail) continue; float high = world.Shape(j).height * s, h = Mathf.Max(bath(foot + Vector3.up * 0.3f), Mathf.Max(bath(foot + Vector3.up * (0.35f * high)), bath(foot + Vector3.up * (0.7f * high)))); if (h < 1000f) h = 0f;
            var b = Of(j); if (b == null) { if (h == 0f) continue; b = Make(j); if (b == null) continue; } if (Mathf.Abs(h - b.bathed) > 0.25f * Mathf.Max(h, b.bathed)) b.now = true; b.bathed = h; if (h > 0f) b.hot = true;
        }
    }

    // Flames that burn within a metre of each other rise as one.
    void Gather(Burn b, int n)
    {
        b.clumps.Clear(); _cells.Clear(); Array.Clear(b.cell, 0, 2 * n); for (int i = 0; i < n; i++) { Put(b.wood[i], false, i); if (b.tuft[i] != null) Put(b.tuft[i], true, n + i); }
        Vector3 lo = Vector3.one * 1e9f, hi = -lo; for (int k = 0; k < b.clumps.Count; k++) { var c = b.clumps[k]; c.column = c.kw; lo = Vector3.Min(lo, c.at); hi = Vector3.Max(hi, c.at); for (int m = 0; m < b.clumps.Count; m++) { var o = b.clumps[m]; float up = c.at.y - o.at.y, x = c.at.x - o.at.x, z = c.at.z - o.at.z; if (up > 0.05f && up < 6f && x * x + z * z < Sq(0.8f + 0.15f * up)) c.column += o.kw * (1f - up / 6f); } b.clumps[k] = c; }
        if (b.clumps.Count > 0) { b.mid = 0.5f * (lo + hi); b.span = 0.5f * Flat(hi - lo); } else b.span = -1e6f;
        void Put(FireWood.Part p, bool tuft, int slot)
        {
            float kw = Power(p, tuft); if (kw < 0.3f) return; Vector3 at = 0.5f * (p.log.a + p.log.b); long cell = b.cell[slot] = Cell(at) + 1;
            if (_cells.TryGetValue(cell, out int k)) { var c = b.clumps[k]; c.at = (c.at * c.kw + at * kw) / (c.kw + kw); c.kw += kw; b.clumps[k] = c; } else { _cells.Add(cell, b.clumps.Count); b.clumps.Add(new Clump { at = at, kw = kw, cell = cell }); }
        }
    }

    // Glowing bits fly downwind and light what is dry enough.
    void Embers(Burn b, float dt, Vector3 foot, Vector3 wind, float wet)
    {
        if (b.clumps.Count == 0) return; float speed = wind.magnitude; b.ember += dt * Mathf.Min(b.kw / 900f, 3f) * (0.15f + speed / 9f) * (1f - wet); if (b.ember < 1f) return; b.ember -= 1f;
        var c = b.clumps[(int)(R() * 0.999f * b.clumps.Count)]; float far = (1.5f + 0.16f * speed * Mathf.Max(1f, c.at.y - foot.y)) * -Mathf.Log(Mathf.Max(0.02f, R())), side = (R() - 0.5f) * (1f + 0.35f * far); Vector3 way = speed > 0.1f ? wind / speed : new Vector3(R() - 0.5f, 0f, R() - 0.5f).normalized; way.y = 0f; Vector3 to = c.at + way * far + new Vector3(-way.z, 0f, way.x) * side; to.y = Mathf.Max(world.ground(to.x, to.z), c.at.y - (0.1f + 0.35f * R()) * far - R()); OnEmber?.Invoke(c.at, to);
        int best = -1; float close = 1e9f; for (int j = 0; j < world.Count; j++) { if (j == b.tree || !world.Exists(j)) continue; world.Place(j, out var f, out _, out float s); float d = Flat(f - to) - Wide(world.Shape(j)) * s; if (d < 0.5f && d < close) { close = d; best = j; } }
        if (best >= 0 && R() < Mathf.Clamp01(1.5f * plants.Dryness(best) - 0.5f + 0.4f * (plants.Flammability(best) - 0.4f))) Ignite(best, to, 1.2f);
    }

    // What the renderer needs, by segment. In a tuft the tips go first.
    static void Fill(Burn b)
    {
        var sh = b.shape; for (int j = 0; j < sh.segments.Length; j++)
        {
            int r = sh.rodOf[j]; var p = b.wood[r]; var q = b.tuft[r]; float leaf = b.leaf[r];
            // wood glows where flames stand on it or right beside it; what they have left shows a dull red at most
            if (sh.segmentOf[r] == j || q == null) { float by = Mathf.Max(p.flame, Mathf.Max(b.child[r], q != null ? 0.6f * q.flame : 0f)); b.segments[j] = new Vector4(p.log.charred, 1f - (1f - Eaten(p)) * (1f - Eaten(p)), p.log.heat * 0.001f * (0.68f + 0.32f * Mathf.Sqrt(Mathf.Clamp01(1.3f * by))), leaf); continue; }
            int up = sh.segments[j].parent; float gone = 1f - q.log.wood / q.wood0, own = WoodMath.Hash01((uint)j, 61u) * 0.3f + 0.7f * (1f - Mathf.Clamp01(sh.segments[j].axisRadius0.w / 0.008f)), c = Mathf.Clamp01(q.log.charred * 1.5f - 0.5f * (1f - own)), g = Mathf.Clamp01((gone - 0.55f + 0.3f * own) / 0.55f);
            if (up >= 0 && b.segments[up].y > 0.97f) g = 1f;     // what it grew on is gone
            var was = b.segments[j]; b.segments[j] = new Vector4(Mathf.Max(was.x, c), Mathf.Max(was.y, g), q.log.heat * 0.001f, leaf);
        }
    }
}

// Flammability by species, for whoever has no better answer.
public static class TreeFuel
{
    public static float Of(string species)
    {
        if (string.IsNullOrEmpty(species)) return 0.4f; string s = species.ToLowerInvariant();
        return s.Contains("pine") ? 0.80f : s.Contains("olive") ? 0.60f : s.Contains("bramble") ? 0.55f : s.Contains("hazel") ? 0.40f : s.Contains("oak") ? 0.35f : 0.40f;
    }
}

public sealed partial class WoodWorld
{
    public int Count => _stands.Count;
    public bool Exists(int tree) => tree >= 0 && tree < _stands.Count && !_stands[tree].gone;
    public WoodShape Shape(int tree) => _stands[tree].shape;
    internal object Stands(int tree) => _stands[tree];     // another one for every tree that was ever planted
    // Where rod i is now, standing or fallen; mid: the middle of its leaves. False: it was carried away.
    public bool Rod(int tree, int i, out Vector3 a, out Vector3 b, out Vector3 mid)
    {
        var s = _stands[tree]; if (s.tree != null) { ref var r = ref s.tree.rods[i]; a = s.tree.ShownAt(i, 0f); b = s.tree.ShownAt(i, 1f); mid = s.tree.Drawn(i, s.foot + s.tree.state[i].at + s.tree.state[i].turn * r.dragAt); return r.mass > 0f && mid.sqrMagnitude < 1e12f && b.sqrMagnitude < 1e12f; }
        Quaternion q = s.tip > 0f ? WoodMath.FromRotVec(s.tipAxis * s.tip) * s.turn : s.turn; ref var o = ref s.shape.rods[i]; bool snowy = Laden(s); a = s.foot + q * ((snowy ? s.hungAt[i] : s.shape.still[i].at) * s.scale); if (snowy) q *= s.hungTurn[i]; b = a + q * (o.end * s.scale); mid = a + q * (o.dragAt * s.scale); return true;
    }
    // Fire has changed rod i: the tree must feel it.
    public void Stir(int tree, int i) { var t = Wake(tree); if (t == null || i >= t.count || t.rods[i].mass <= 0f) return; t.Rouse(i); t.calm = 0f; }
    // Looks whether what the fire has left still holds in the gusts, and wakes what is near its limit. A tree that has never been awake is looked at in Step anyway. Back: the worst joint, load / limit.
    public float Feel(int tree)
    {
        var s = _stands[tree]; var t = s.tree; if (t == null) return s.danger; if (t.fallen || t.down || t.rods[0].mass <= 0f) return 0f; var h = s.shape; Room(t.rods.Length); float top = h.height * s.scale, worst = 0f; Vector3 w0 = wind(s.foot + Vector3.up * (0.35f * top)), w1 = wind(s.foot + Vector3.up * top);
        for (int i = 0; i < h.count; i++) { _k[i] = t.strength[i] * t.braced[i]; _w[i] = Vector3.LerpUnclamped(w0, w1, Mathf.Max(0f, (h.still[i].at.y / h.height - 0.35f) / 0.65f)); }
        WoodFast.Check(t.rods, t.state, h.order, h.count, _k, _w, gravity, 1.6f, _s, _m, _f, s.plant.folds);
        for (int i = 0; i < h.count; i++) if (t.rods[i].mass > 0f && _s[i] > settings.wakeAt && t.rods[t.Root(i)].free == 0) { worst = Mathf.Max(worst, _s[i]); if (!Far(s)) { t.Rouse(i); t.calm = 0f; } }
        return worst;
    }
    // Rod i has burnt through at its root: what grows on it falls.
    public void Through(int tree, int i)
    {
        var t = _stands[tree].tree; if (t == null || i >= t.shape.count || t.rods[i].mass <= 0f || t.rods[i].free != 0 || t.rods[i].parent < 0) return; var b = t.BreakOf(i); if (b == null) { b = t.Crack(i, Take(), Vector3.zero, 0f, settings); Report(t, b, WoodEventKind.Crack); }
        t.Rouse(i); t.calm = 0f; b.alive = 0u; b.left = 0; b.version++;
    }
    // Leaves that have burnt off catch no wind and do not cushion. leaf by rod, 0.4 .. 1.
    public void Stripped(int tree, float[] leaf) { var t = _stands[tree].tree; if (t != null) { t.harmed = true; for (int i = 0; i < leaf.Length; i++) t.Strip(i, Mathf.Clamp01((leaf[i] - 0.4f) / 0.6f)); } }
}

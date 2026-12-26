using System;
using System.Collections.Generic;
using UnityEngine;

// One moving (or broken and lying) tree. World axes seen from its foot, metres. Pooled by WoodWorld; asleep it costs nothing.
public sealed class WoodTree
{
    public const int Spare = 24;               // rods for the second half of a split trunk
    // Rows of a pose for our own drawing: the segments, the second halves of a split trunk (the last of these is Foot), its first halves. Those need rows of their own: their segment's says that nothing of the whole trunk is drawn there (start 1).
    public static int Rows(WoodShape s) => s.segments.Length + 2 * Spare;
    public int HalfRow(int k, bool second) => shape.segments.Length + (second ? 0 : Spare) + k;     // of the k-th split rod
    // The rod whose half such a row draws, -1: none now.
    public int HalfOf(int row) { int k = row - shape.segments.Length; bool second = k < Spare; if (!second) k -= Spare; if (k < 0 || k >= count - shape.count) return -1; int rod = second ? shape.count + k : twin[shape.count + k]; return rods[rod].mass > 0f ? rod : -1; }
    // From where on row 'row' is drawn, for the shader: 0 .. below 1 from there on, 2 nothing at all (1 would leave rings folded on its end).
    public float Drawn(int row) => row >= shape.segments.Length ? HalfOf(row) >= 0 ? 0f : 2f : Shown(row) is var from && from == 1f ? 2f : from;
    // The row that the wood below a break moves with: a limb may have grown on the second half. -1: the ground.
    public int StubRow(WoodBreak b) => b.stub >= shape.count ? HalfRow(b.stub - shape.count, true) : shape.segments[SegOf(b.rod)].parent;
    public int SegOf(int rod) => shape.segmentOf[rod < shape.count ? rod : twin[rod]];
    // The row that the wood above it moves with: the feet of the halves have theirs.
    public int OverRow(WoodBreak b) { if (b.side == Vector2.zero) return shape.segmentOf[b.rod]; if (b.rod >= shape.count) return HalfRow(b.rod - shape.count, true); for (int k = 0; k < count - shape.count; k++) if (twin[shape.count + k] == b.rod) return HalfRow(k, false); return shape.segmentOf[b.rod]; }
    // A break of a half across has no torn end of its own (WoodMeshes.HalfEnds).
    public bool Bare(WoodBreak b) => b.side == Vector2.zero && Halved(b.rod);
    // Is this trunk rod half a trunk? Its breaks have no torn end of their own.
    public bool Halved(int rod) { if (rod >= shape.count) return true; for (int k = shape.count; k < count; k++) if (twin[k] == rod) return true; return false; }
    public int id = -1; internal uint serial; public WoodShape shape; public Vector3 foot; public Quaternion turn; public float scale; public uint seed; public WoodCondition condition;
    public WoodRod[] rods = Array.Empty<WoodRod>(); public WoodState[] state = Array.Empty<WoodState>(); internal readonly WoodRoom work = new WoodRoom();
    public int[] order = Array.Empty<int>(); public int awake;   // the rods that move, parents first
    public int count;                          // rods in use, split halves included
    public float[] strength = Array.Empty<float>(), share = Array.Empty<float>(), eased = Array.Empty<float>(), burnt = Array.Empty<float>(), brittle = Array.Empty<float>(), holds = Array.Empty<float>(), shaken = Array.Empty<float>();   // holds: a blow the joint stands, in strengths; shaken: share of the rod's leaves knocked off
    public Vector3[] wind = Array.Empty<Vector3>(), shift = Array.Empty<Vector3>();   // shift: how far the joint was moved into the break
    public int[] brokeFrom = Array.Empty<int>(); public int[] twin = Array.Empty<int>();   // twin: the rod's other half, -1
    public float[] start = Array.Empty<float>();   // per segment: drawn from this share of its length on (1: not at all)
    public readonly List<WoodBreak> breaks = new List<WoodBreak>();
    public readonly WoodRoots roots = new WoodRoots();
    public int version;                        // grows when segments or breaks change
    internal WoodCapsule[] around = Array.Empty<WoodCapsule>(); internal int arounds;   // what stands still round it, seen once a frame
    public bool Awake => awake > 0; public float calm, age, stress; public int group; public bool harmed; public int leafy; internal Vector4[] char01; float[] _strip = Array.Empty<float>(); internal bool fallen, down; internal float lull, restWind; internal int broken;
    // pulls on single rods, set from outside every step
    public int pulled = -1; public Vector3 pullAt, pullTo; public float pullForce; Vector3 _fell; float _fellFor; internal bool felling; internal float creak; internal int creaks; internal PlantWind plant; internal float[] braced = Array.Empty<float>(); internal float jolted, blasted; internal float[] quiet = Array.Empty<float>();

    static void Grow<T>(ref T[] a, int n) { if (a.Length < n) a = new T[n]; }

    internal void Set(WoodShape sh, int id, Vector3 foot, Quaternion turn, float scale, uint seed, WoodCondition cond, WoodSettings set, float[] weak, float wet, float soil, float loosened, in PlantWind plant)
    {
        shape = sh; this.plant = plant; jolted = blasted = 0f; whole = false; this.id = id; this.foot = foot; this.turn = turn; this.scale = scale; this.seed = seed; condition = cond; count = sh.count; int cap = count + Spare;
        Grow(ref rods, cap); Grow(ref state, cap); work.Need(cap); Grow(ref order, cap); Grow(ref strength, cap); Grow(ref share, cap); Grow(ref eased, cap); Grow(ref burnt, cap); Grow(ref brittle, cap); Grow(ref holds, cap); Grow(ref braced, cap); Grow(ref shaken, cap); Grow(ref thrown, cap); Grow(ref throwing, cap); Array.Clear(thrown, 0, cap); Array.Clear(throwing, 0, cap); Grow(ref leant, cap); Grow(ref leaning, cap); Grow(ref bent, cap); Grow(ref moved, cap); Array.Clear(leant, 0, cap); Array.Clear(leaning, 0, cap); Array.Clear(bent, 0, cap); Array.Clear(moved, 0, cap); swings = sway = 0f; Grow(ref _strip, cap); Array.Clear(_strip, 0, cap); char01 = null; Grow(ref wind, cap); Grow(ref shift, cap); Grow(ref brokeFrom, cap); Grow(ref twin, cap); Grow(ref quiet, cap); Grow(ref start, sh.segments.Length);
        Array.Clear(start, 0, start.Length); breaks.Clear(); version = 1; arounds = 0; calm = age = stress = 0f; group = 0; harmed = fallen = down = false; leafy = 0; _due = 0f; lull = 0f; broken = 0; pulled = -1; _fellFor = creak = 0f; felling = false; creaks = 0; lifts = sunk = sinks = _sinking = 0f; float s2 = scale * scale, s3 = s2 * scale;
        for (int i = 0; i < count; i++)
        {
            WoodRod r = sh.rods[i]; float dead = Mathf.Max(cond.dead, sh.deadRod[i] ? 0.8f : 0f), light = Light(cond.dry, dead);
            r.offset *= scale; r.end *= scale; r.radius *= scale; r.tipRadius *= scale; r.com *= scale; r.dragAt *= scale; r.pad *= scale * (1f - Mathf.Max(cond.bare, 0.55f * dead)); r.drag *= s2 * Sail(cond.bare, dead); r.mass *= s3 * light; r.inertia *= s3 * s2 * light; r.inertiaOff *= s3 * s2 * light;
            WoodShape.Stiffen(ref r, Young(cond.dry, dead), sh.reach[i] * scale); rods[i] = r;
            state[i] = new WoodState { turn = turn, at = turn * (sh.still[i].at * scale), ground = new Vector4(0f, 1f, 0f, -1e6f) };
            strength[i] = Strength(sh, i, seed, dead, cond.dry, scale, set, plant); braced[i] = Braced(sh, i, seed, cond.dead, strength[i], scale, plant); brittle[i] = Mathf.Clamp01(Mathf.Max(dead * 1.4f, cond.dry * 0.75f)); share[i] = eased[i] = burnt[i] = quiet[i] = 0f; wind[i] = shift[i] = Vector3.zero; brokeFrom[i] = twin[i] = -1; order[i] = i; shaken[i] = 0f; holds[i] = Holds(i, dead, set);
        }
        int limbs = sh.Limbs.first.Length; if (hung.Length < limbs) { hung = new float[limbs]; _hanging = new float[limbs]; lying = new float[limbs]; lays = new float[limbs]; slidFrom = new float[limbs]; slidFor = new float[limbs]; slid = new float[limbs]; freed = new float[limbs]; } Array.Clear(lying, 0, lying.Length); Array.Fill(slid, -1f); Array.Clear(freed, 0, freed.Length); Grow(ref weighs, cap); Array.Clear(hung, 0, hung.Length); Array.Clear(_hanging, 0, _hanging.Length); Array.Clear(weighs, 0, cap); laden = sags = false; _hangFresh = true;
        awake = count;
        roots.Set(sh, seed, cond.dead, scale, wet, soil, loosened, plant);
        if (weak != null) for (int i = 0; i < count; i++) if (weak[i] > 0f) Burn(i, weak[i]);
    }

    // down: cut or torn loose at the foot. From then on it is blows that break it, not wind. Wood stands a short blow better than a steady load (impact bending is near twice the static), and rot eats thin wood through while a thick limb keeps a sound core:
    // a dead tree that falls loses its twigs and thin branches, not its limbs. 1 for green wood, which is right as it is.
    float Holds(int i, float dead, WoodSettings set)
    {
        if (dead <= 0f) return 1f; float core = Mathf.Lerp(0.30f, 0.85f, Mathf.Clamp01((rods[i].radius - 0.02f) / 0.09f)) * set.deadBlow;
        return Mathf.Max(1f, Mathf.Lerp(1f, core * Strength(shape, i, seed, 0f, condition.dry, scale, set, plant) / Mathf.Max(strength[i], 1f), Mathf.Clamp01(1.25f * dead)));
    }

    // Leaves knocked off by what the rod hits; dry ones also by the rush of the fall. Returns how many are seen to fly. leafy grows as leaves come off.
    float _due;
    internal int Shake(int i, float dt)
    {
        ref WoodRod r = ref rods[i]; if (r.pad <= 0f || i >= shape.count) return 0; int limb = shape.Limbs.of[i]; if (!down && !fallen && condition.dead < 0.5f && !shape.deadRod[i] && (lying[limb] > 0.3f || freed[limb] > 0f)) return 0;     /* the snow takes the blow, and letting it go strips no green twig */ float v = state[i].speed.magnitude, dead = Mathf.Max(condition.dead, shape.deadRod[i] ? 0.8f : 0f), most = Mathf.Lerp(0.45f, 0.75f, dead), rate = state[i].struck > 0f && v > 1f ? 0.28f * v : dead * Mathf.Max(0f, v - 5f) * 0.04f;
        float more = Mathf.Min(rate * dt * (1f + dead), most - shaken[i]); if (more <= 0f) return 0; shaken[i] += more; leafy++; _due += more * r.pad * r.pad * 70f * (1f + 1.5f * dead) * (1f - condition.Bare); int n = (int)_due; _due -= n; return n;
    }

    // Twigs are no rods: a blast throws all those of a rod over together, and they swing back past where they were. Which way and how far (rad), world.
    internal Vector3[] thrown = Array.Empty<Vector3>(), throwing = Array.Empty<Vector3>(); internal float swings;
    internal void Throw(int i, Vector3 air, float dt)
    {
        float u = air.magnitude; if (u < 0.3f && swings <= 0f) return; Vector3 to = u > 0.01f ? air * (1.1f * (1f - Mathf.Exp(-u * u / 350f)) / u) : Vector3.zero; float w = 6.28f * Mathf.Lerp(1.3f, 2.2f, WoodMath.Hash01(seed + 5u, (uint)i)); int n = Steps(ref dt);
        for (int k = 0; k < n; k++) { throwing[i] += ((to - thrown[i]) * (w * w) - throwing[i] * (0.36f * w)) * dt; thrown[i] += throwing[i] * dt; }
    }

    // Green wood is too stiff for a short blast to move it much, and pushed harder it would only break. So the lean of the whole tree is drawn on top: each rod bends by a spring of its own, slow at the trunk, quicker in thin limbs,
    // and carries all above it along (WoodShape.Limber). No load comes of it. leant 0.03: the crown is 3 % of the tree's height off, on average; low trees a little more, or nobody sees it. bent (rad) and moved (m): what a rod gets of it, world.
    internal Vector3[] leant = Array.Empty<Vector3>(), leaning = Array.Empty<Vector3>(), bent = Array.Empty<Vector3>(), moved = Array.Empty<Vector3>(); internal float sway;   // sway: the most that anything is moved
    internal void Lean(int i, Vector3 air, float dt)
    {
        if (i >= shape.count) return; air.y = 0f; float u = air.magnitude; if (u < 0.3f && swings <= 0f) return; Vector3 to = u > 0.01f && !down ? air * (kLean * Mathf.Clamp(Mathf.Sqrt(17f / Mathf.Max(shape.height * scale, 1f)), 1f, 1.6f) * (1f - Mathf.Exp(-u * u / 350f)) / u) : Vector3.zero;
        float w = 6.28f * Mathf.Clamp(1.12f / Mathf.Pow(Mathf.Max(shape.height * scale, 1f), 0.15f), 0.6f, 2f) * Mathf.Lerp(1.25f, 1f, Mathf.Clamp01(rods[i].radius / 0.2f)) * Mathf.Lerp(0.92f, 1.08f, WoodMath.Hash01(seed + 6u, (uint)i)), slows = down ? 2f * w : kSlows; int n = Steps(ref dt);
        for (int k = 0; k < n; k++) { leaning[i] += ((to - leant[i]) * (w * w) - leaning[i] * slows) * dt; leant[i] += leaning[i] * dt; }
    }
    // The whole of a slow frame, in short steps: cut off, the sway would be small and in slow motion.
    static int Steps(ref float dt) { dt = Mathf.Min(dt, 0.35f); int n = Mathf.Max(2, Mathf.CeilToInt(dt / 0.0125f)); dt /= n; return n; }
    const float kMost = 0.09f;                                              // however strong the blast: the crown never leans farther than this share of the height on average
    const float kLean = 0.17f, kSlows = 1.5f;                               // 1/s: a swing is down to a tenth after 3 s
    // From the foot up. What came loose keeps where it was and loses it soon.
    internal void Bend(float dt, bool all = false)
    {
        sway = 0f; float fades = Mathf.Exp(-4f * dt); var own = shape.Limber;
        for (int k = 0; k < (all ? count : awake); k++)
        {
            int i = all ? k : order[k], p = rods[i].parent; if (rods[i].free != 0) { bent[i] *= fades; moved[i] *= fades; }
            else { bent[i] = i < shape.count ? new Vector3(leant[i].z, 0f, -leant[i].x) * (own[i] / Mathf.Pow(1f + leant[i].sqrMagnitude * leant[i].sqrMagnitude / (kMost * kMost * kMost * kMost), 0.25f)) : Vector3.zero; moved[i] = Vector3.zero; if (p >= 0) { Vector3 arm = state[i].at - state[p].at; bent[i] += bent[p]; moved[i] = moved[p] + WoodMath.FromRotVec(bent[p]) * (laden || sags ? state[p].turn * (Hung(p) * (WoodMath.Conj(state[p].turn) * arm)) : arm) - arm; } }
            sway = Mathf.Max(sway, moved[i].magnitude + bent[i].magnitude * rods[i].end.magnitude); if (laden || sags) sway = Mathf.Max(sway, 1e-4f);
        }
    }
    // Snow: how the tree hangs under it, drawn on top like the lean (its weight on the joints: weighs, in strengths). hung: by limb, kg/m2 as it hangs now, a spring after what lies on it, so that a limb that lets go springs up; hangs: by segment, its turn against how it grew, object space.
    internal float[] hung = Array.Empty<float>(), _hanging = Array.Empty<float>(), lying = Array.Empty<float>(), weighs = Array.Empty<float>(); internal Quaternion[] hangs = Array.Empty<Quaternion>(); public bool laden, sags; bool _hangFresh;
    // Snow that slides off a limb goes piece by piece: slid s of its slidFor, from slidFrom to lays, what is to lie there. Each rod has its moment (Goes, share of slidFor): then its white goes and its lumps fall (WoodWorld.Falls). freed: s in which the limb is still shaken by it.
    internal float[] lays = Array.Empty<float>(), slidFrom = Array.Empty<float>(), slidFor = Array.Empty<float>(), slid = Array.Empty<float>(), freed = Array.Empty<float>(); internal const float kFades = 0.2f;
    internal float Goes(int rod) => 0.7f * WoodMath.Hash01(seed + 61u, (uint)rod);
    internal void Slide(int limb, float seconds) { slidFrom[limb] = lying[limb]; slidFor[limb] = seconds; slid[limb] = 0f; freed[limb] = 2f; }
    internal void Hang(float[] kept, float load, float bends, float dt)
    {
        var l = shape.Limbs; int n = l.first.Length; bool any = false, moves = _hangFresh; sags = false; if (hangs.Length < shape.segments.Length) hangs = new Quaternion[shape.segments.Length];
        float whole = Mathf.Min(dt, 0.35f); int steps = Steps(ref dt);
        for (int k = 0; k < n; k++)
        {
            bool off = down || fallen || rods[Root(l.first[k])].free != 0; float to = off ? 0f : load * (kept?[k] ?? 1f); if (_hangFresh) { hung[k] = lying[k] = to; _hanging[k] = 0f; slid[k] = -1f; } lays[k] = to; freed[k] = Mathf.Max(0f, freed[k] - whole);
            if (slid[k] >= 0f) { moves = true; slid[k] += whole; if (slid[k] >= slidFor[k] + kFades) { slid[k] = -1f; lying[k] = to; } else lying[k] = Mathf.Lerp(slidFrom[k], to, slid[k] / slidFor[k]); }
            else if (Mathf.Abs(to - lying[k]) > 0.02f) { moves = true; lying[k] += (to - lying[k]) * (1f - Mathf.Exp((to < lying[k] ? -14f : -3f) * whole)); } else lying[k] = to;   // what lies there: drawn white. Never hung, that swings through nothing and back while the limb springs
            if (_hangFresh) { }
            else if (Mathf.Abs(to - hung[k]) > 0.02f || Mathf.Abs(_hanging[k]) > 0.05f)
            {   // slowly loaded it only follows; let go it swings
                moves = true; if (to > hung[k] && _hanging[k] <= 0f && Mathf.Abs(_hanging[k]) < 0.5f) { hung[k] += (to - hung[k]) * (1f - Mathf.Exp(-3f * whole)); _hanging[k] = 0f; }
                else { float w = 6.28f * Mathf.Clamp(0.25f / Mathf.Sqrt(Mathf.Max(l.radius[k] * scale, 0.01f)), 0.7f, 2.2f); for (int q = 0; q < steps; q++) { _hanging[k] += ((to - hung[k]) * (w * w) - 0.35f * w * _hanging[k]) * dt; hung[k] += _hanging[k] * dt; } }
            }
            else if (hung[k] != to) { moves = true; hung[k] = to; _hanging[k] = 0f; }
            any |= hung[k] != 0f || lying[k] != 0f;
        }
        if (moves || laden && !any) { WoodLimbs.Hang(shape, turn, scale, bends, hung, hangs); sags = true; if (awake == 0) Bend(0f, true); } laden = any; _hangFresh = false;
    }
    // The load by segment, for Wood.shader.
    internal void Whiten(ShrubSegFrame[] poses) { var of = shape.Limbs.of; for (int j = 0; j < shape.segments.Length; j++) poses[j].pivotPrev.w = LiesOn(j, of[shape.rodOf[j]]); }
    // kg/m2 drawn on segment j of that limb.
    internal float LiesOn(int j, int limb)
    {
        if (slid[limb] < 0f) return lying[limb]; float u = Mathf.Clamp01((slid[limb] - slidFor[limb] * (Goes(shape.rodOf[j]) + 0.3f * WoodMath.Hash01((uint)j, 62u))) / kFades); return Mathf.Lerp(slidFrom[limb], lays[limb], u * u * (3f - 2f * u));
    }
    Quaternion Hung(int i) => hangs[shape.segmentOf[i < shape.count ? i : twin[i]]];

    // Where a rod is drawn.
    Quaternion Turned(int i) { Quaternion q = laden || sags ? state[i].turn * Hung(i) : state[i].turn; return sway > 0f ? WoodMath.FromRotVec(bent[i]) * q : q; }
    public Vector3 ShownAt(int rod, float t) => foot + state[rod].at + (sway > 0f ? moved[rod] : Vector3.zero) + Turned(rod) * (rods[rod].end * t);
    // The lean and the snow are only drawn, the rods know nothing of them. Whatever comes from outside (a blow, a ray, a hand) meets the wood as drawn: Held carries a world point on a drawn rod to the same place on the rod itself, Drawn the other way.
    public Vector3 Held(int rod, Vector3 p) => sway > 0f ? foot + state[rod].at + state[rod].turn * (WoodMath.Conj(Turned(rod)) * (p - foot - state[rod].at - moved[rod])) : p;
    public Vector3 Drawn(int rod, Vector3 p) => sway > 0f ? foot + state[rod].at + moved[rod] + Turned(rod) * (WoodMath.Conj(state[rod].turn) * (p - foot - state[rod].at)) : p;

    // The wind of a blast, u m/s, strips the rod: thin leaves go from a hard gale on. The same as Shake.
    internal int Blow(int i, float u, float dt)
    {
        ref WoodRod r = ref rods[i]; if (r.pad <= 0f || i >= shape.count || u < 18f) return 0; float more = Mathf.Min((u - 18f) * 0.15f * dt * (shape.kind.density < 900f ? 0.6f : 1f), 0.95f - shaken[i]); if (more <= 0f) return 0;
        shaken[i] += more; leafy++; _due += more * r.pad * r.pad * 70f * (1f - condition.Bare); int n = (int)_due; _due -= n; return n;
    }

    float Young(float dry, float dead) => shape.kind.stiffness * Mathf.Lerp(1f, 1.35f, dry) * Mathf.Lerp(1f, 0.45f, dead);

    // The stress a joint holds: clear wood x soundness x its own flaw x fork, drier is stronger, dead is weak. A tree lays on wood where it is loaded, so a living joint also stands the wind that its thickness asks for (PlantWind), and whatever stands holds itself up.
    public static float Strength(WoodShape sh, int rod, uint seed, float dead, float dry, float scale, WoodSettings set, in PlantWind plant)
    {
        float u = WoodMath.Hash01(seed * 0x9E37u + 77u, (uint)sh.segmentOf[rod]), thick = sh.rods[rod].radius * scale, rests = sh.rests[rod] * scale * Light(dry, dead); bool trunk = sh.segments[sh.segmentOf[rod]].level == 0;
        float wood = sh.kind.strength * set.soundness * (1f - set.flaws * u * u * u) * (sh.fork[rod] ? 0.8f : 1f) * Mathf.Lerp(1f, 1.4f, dry) * Mathf.Lerp(1f, 0.28f, dead);
        if (plant.bends) wood *= 50f; float goes = trunk ? plant.Goes(seed, sh.height * scale, dead) : 0f, stands = (trunk ? Mathf.Lerp(plant.trunk, 1.5f * goes, dead) : Mathf.Lerp(plant.limbs, plant.deadLimbs, dead)) * (1.5f - 0.5f * u);
        float storm = rests * Mathf.Lerp(1.4f, 1f, dead) + sh.bears[rod] * Sail(0f, sh.deadRod[rod] ? 0f : dead) * plant.Load(stands);   // drag grows as speed^1.45: crowns stream out; a heavy limb rocks its own weight too
        if (trunk && plant.Snaps(seed, dead) && Weakest(sh, rod, seed, dead)) return Mathf.Max(rests + sh.bears[rod] * Sail(0f, dead) * plant.Load(goes) * Mathf.Lerp(0.8f, 1.1f, dead), 1.6f * rests);
        return Mathf.Max(Mathf.Lerp(Mathf.Max(wood, storm), trunk ? storm : Mathf.Clamp(storm, 0.2f * wood, wood), Mathf.Clamp01(1.25f * dead)), 1.6f * rests);
    }

    // A tree that snaps does so at one place of its trunk, a dead one often lower.
    static bool Weakest(WoodShape sh, int rod, uint seed, float dead) { float y = Mathf.Lerp(Mathf.Lerp(0.2f, 0.08f, dead), Mathf.Lerp(0.6f, 0.45f, dead), WoodMath.Hash01(seed, 403u)) * sh.height, a = sh.still[rod].at.y; return a <= y && y < a + sh.rods[rod].end.y; }

    // A long dead tree gives way when the gusts pass its own wind (PlantWind.Goes), whatever its shape: every such gust rots loose a little more of what it goes by, its roots or the weak place in its trunk. left: what still holds.
    internal float tired = 1f;
    internal void Tire(float left)
    {
        if (left >= 1f) return; tired *= left; if (!plant.Snaps(seed, condition.dead)) { roots.Tire(left); return; }
        int at = -1; for (int i = 0; i < shape.count && at < 0; i++) if (shape.segments[shape.segmentOf[i]].level == 0 && !shape.fork[i] && Weakest(shape, i, seed, condition.dead)) at = i; if (at < 0) roots.Tire(left); else strength[at] *= left;
    }

    // A storm took a limb of a living tree. The open crown lets the wind through, so the other limbs hold longer: it loses one or two, not all. But the lopsided jolts have loosened its foot by as much as its sail shrank: it still goes in the wind the plant tells.
    const float Opens = 8f;
    internal void Lost(int rod)
    {
        if (condition.dead > 0.5f || down || fallen || rod >= shape.count || shape.segments[shape.segmentOf[rod]].level == 0) return;
        float all = 0f, off = 0f; for (int i = 0; i < shape.count; i++) { float d = shape.rods[i].drag * (shape.deadRod[i] ? 0.4f : 1f); if (Root(i) == rod) off += d; else if (rods[Root(i)].free == 0) all += d; }
        off /= Mathf.Max(all + off, 1e-6f); Tire(1f - off); float more = 1f + Opens * off; for (int i = 0; i < shape.count; i++) if (shape.segments[shape.segmentOf[i]].level > 0) braced[i] *= more;
    }

    // A dead tree has lost what was loose long ago: in the wind all of it outlasts what it goes by. How many times its strength a joint stands then. Not in a fall, nor when something has just hit it.
    public static float Braced(WoodShape sh, int rod, uint seed, float dead, float strength, float scale, in PlantWind plant)
    {
        if (dead <= 0f || sh.segments[sh.segmentOf[rod]].level == 0 && plant.Snaps(seed, dead) && Weakest(sh, rod, seed, dead)) return 1f; float need = sh.rests[rod] * scale + sh.bears[rod] * plant.Load(2.5f * plant.Goes(seed, sh.height * scale, 1f)) * Sail(0f, sh.deadRod[rod] ? 0f : dead); return Mathf.Lerp(1f, Mathf.Max(1f, need / Mathf.Max(strength, 1f)), 2f * dead - 0.5f);
    }

    public static float Light(float dry, float dead) => Mathf.Lerp(1f, 0.6f, Mathf.Max(dead, 0.55f * dry));   // dead wood has lost its water
    public static float Sail(float bare, float dead) => Mathf.Lerp(1f, 0.25f, Mathf.Max(bare, dead));         // and its leaves

    // The joints' share of the weight at rest, so that the tree stands as it grew.
    internal void Balance(Vector3 gravity, Vector3[] m, Vector3[] f)
    {
        WoodFast.Check(rods, state, order, count, strength, wind, gravity, 0f, share, m, f);
        for (int i = 0; i < count; i++) rods[i].restTorque = WoodMath.Conj(state[i].turn) * -m[i];
    }

    public int RodOf(int segment) => shape.rodOf[segment];
    public Vector3 End(int rod) => rods[rod].end;   // its joint to its tip, in its own axes: for WoodWorld.Pull
    public Vector3 PointAt(int rod, float t) => foot + state[rod].at + state[rod].turn * (rods[rod].end * t);

    // The rod drawn nearest to a world point. t: share of its length.
    public int Nearest(Vector3 p, out float t, float thinnest = 0f)
    {
        int best = -1; float far = 1e30f; t = 0f; bool off = sway > 0f; p -= foot;
        for (int i = 0; i < count; i++)
        {
            if (rods[i].radius < thinnest || rods[i].mass <= 0f) continue;
            Vector3 a = off ? state[i].at + moved[i] : state[i].at, d = (off ? Turned(i) : state[i].turn) * rods[i].end; float u = Mathf.Clamp01(Vector3.Dot(p - a, d) / Mathf.Max(d.sqrMagnitude, 1e-9f)), e = (a + d * u - p).magnitude - rods[i].radius; if (e < far) { far = e; best = i; t = u; }
        }
        return best;
    }

    public void Push(int rod, Vector3 worldPoint, Vector3 impulse) { state[rod].push += impulse; state[rod].pushTurn += Vector3.Cross(worldPoint - foot - state[rod].at, impulse); }

    // What a burnt joint still stands. PlantWind's limit is a bending load, and a round limb carries with the cube of its radius: (1 - share)^3 of it, less while the wood under the char is hot and half cooked. The brace that keeps a dead tree whole in the wind (Braced) goes too.
    public static float Hot(float share) => 1f - 0.3f * Mathf.Clamp01(3f * share);
    public static float Keeps(float share) => 1f - Mathf.Clamp01(2.5f * share);
    public static float Left(float share) => (1f - share) * (1f - share) * (1f - share) * Hot(share);

    // Fire eats the wood: share of the radius gone. What is left is thinner, lighter and dry.
    public void Burn(int i, float share01)
    {
        share01 = Mathf.Clamp(share01, 0f, 0.95f); float old = 1f - burnt[i], now = 1f - share01; if (now >= old) return;
        ref WoodRod r = ref rods[i]; float k = now / old; r.radius *= k; r.tipRadius *= k; r.mass *= k * k; r.inertia *= k * k; r.inertiaOff *= k * k; r.bend *= k * k * k * k; r.twist *= k * k * k * k; r.restTorque *= k * k;   // it no longer carries all of its load as it grew: it sags
       
        strength[i] *= Hot(share01) / Hot(burnt[i]); float held = Keeps(burnt[i]); braced[i] = 1f + (braced[i] - 1f) * (held > 0f ? Keeps(share01) / held : 0f); burnt[i] = share01; brittle[i] = Mathf.Max(brittle[i], Mathf.Clamp01(share01 * 1.5f)); harmed = true;
        foreach (var b in breaks) if (b.rod == i && !b.done) { b.radius *= k; b.full *= k * k * k; }
    }

    // Leaves burnt off rod i: 0 none .. 1 all.
    internal void Strip(int i, float share)
    {
        share = Mathf.Min(share, 0.99f); if (share <= _strip[i] + 0.02f) return; float k = (1f - share) / (1f - _strip[i]); _strip[i] = share; rods[i].pad *= k; rods[i].drag *= Mathf.Lerp(k, 1f, 0.25f);
    }

    // ---- breaking --------------------------------------------------------------------------------------------------
    public WoodBreak BreakOf(int rod) { foreach (var b in breaks) if (b.rod == rod && !b.done) return b; return null; }

    // Starts a break in the joint below rod i. pull: the stretched side (world), zero: from the load. saw > 0: cut from that side, this share of the wood is left.
    internal WoodBreak Crack(int i, WoodBreak b, Vector3 pull, float saw, WoodSettings set, float place = -1f, float blast = 0f)   // blast: how many times enough the charge was, 0 for none; under 1 it leaves a wound
    {
        ref WoodRod r = ref rods[i]; ref WoodState s = ref state[i]; Quaternion inv = WoodMath.Conj(s.turn); WoodKind kind = shape.kind; ShrubSegment seg = shape.segments[shape.segmentOf[i < shape.count ? i : twin[i]]];
        Vector3 T = inv * s.torque; T -= r.axis * Vector3.Dot(T, r.axis); Vector3 way = pull != Vector3.zero ? inv * pull : Vector3.Cross(T, r.axis); way -= r.axis * Vector3.Dot(way, r.axis);
        way = way.sqrMagnitude > 1e-12f ? way.normalized : WoodMath.Side(r.axis);
        b.tree = this; b.rim = null; b.rod = i; b.stub = r.parent; b.serial++; b.seed = WoodMath.Hash(seed, (uint)(i * 7 + 13)); b.radius = r.radius; b.axis = r.axis; b.e1 = way; b.e2 = Vector3.Cross(r.axis, way); b.squeezed = -way; b.alive = 0xFFFFFFFFu; b.left = WoodBreak.Fibres; b.done = b.parted = false; b.pending = true; b.flat = saw > 0f; b.blown = blast > 0f; b.wound = blast > 0f && blast < 1f; b.hurt = blast; b.peels = false; b.energy = 0f; b.version = 1; b.side = Vector2.zero; b.along0 = seg.wind.y;
        Vector3 rate = s.spin - (r.parent >= 0 ? state[r.parent].spin : Vector3.zero);
        float blow = saw > 0f || pull != Vector3.zero ? 0f : Mathf.Max(Mathf.Clamp01((rate.magnitude - 1f) / 5f), Mathf.Clamp01((share[i] - 1.35f) / 2f));   // a blow far over what the joint holds snaps even green wood; a slow bend tears it
        b.brittle = Mathf.Max(brittle[i], 0.4f * blow); b.strength = saw > 0f ? Mathf.Min(strength[i], 0.35f * kind.strength) : strength[i]; b.stretch = Mathf.Lerp(kind.stretch, 0.004f, Mathf.Pow(b.brittle, 0.35f)) * (saw > 0f ? 1f : Mathf.Lerp(1f, 0.6f, Mathf.InverseLerp(0.08f, 0.20f, r.radius)));   // thick wood tears sooner
        b.stiffness = Young(condition.dry, condition.dead);
        float vary = Mathf.Lerp(0.7f, 1.35f, WoodMath.Hash01(b.seed, 9u)); b.half = Mathf.Clamp(r.radius * kind.splinter * vary * Mathf.Lerp(1f, 0.3f, b.brittle), 0.012f, 1.3f); b.length = Mathf.Clamp(2.2f * b.half, 0.02f, 1.6f);
        bool side = i < shape.count && shape.fork[i]; float collar = side && r.parent >= 0 ? rods[r.parent].tipRadius * 0.9f : 0f, len = r.end.magnitude;
        float run = len; if (i < shape.count) for (int k = Next(i); k >= 0 && run < 3f; k = Next(k)) { if (start[shape.segmentOf[k]] > 0f || rods[k].free != 0 || rods[k].parent < 0) break; run += rods[k].end.magnitude; }
        b.cut = saw > 0f ? Mathf.Clamp(0.35f - seg.Pivot.y * scale, 0.05f, 0.9f * len) : collar + b.half; if (side) { b.cut = Mathf.Min(b.cut, 0.75f * len); b.half = Mathf.Min(b.half, 0.95f * b.cut); }
        else if (saw <= 0f && b.half > 0.48f * run) { b.half = b.cut = 0.48f * run; b.length = Mathf.Clamp(2.2f * b.half, 0.02f, 1.6f); }   // not into the next break
        if (b.blown) { b.half = Mathf.Clamp(r.radius * kind.splinter * vary * Mathf.Lerp(1f, 2f, (blast - 1f) / 6f), 0.15f, 1.1f); b.cut = Mathf.Clamp(place, Mathf.Min(b.half / 0.95f, 0.9f * len), 0.9f * len); b.half = Mathf.Min(b.half, 0.95f * b.cut); b.length = Mathf.Clamp(2.2f * b.half, 0.02f, 1.6f); }
        b.half = Mathf.Min(b.half, Mathf.Max(0.97f * run - b.cut, 0.01f));
        if (saw > 0f) b.half = Mathf.Min(b.half, 0.3f); if (place >= 0f && !b.blown) { b.cut = Mathf.Clamp(place, 0.02f, 0.9f * len); b.half = Mathf.Min(0.6f * r.radius, 0.1f); } b.stubGone = b.overGone = false;
        b.Shape(way, kind.splinter); if (b.flat) for (int k = 0; k < WoodBreak.Fibres; k++) { b.bent[k] = 0f; b.torn[k] = Mathf.Clamp(b.torn[k] * 0.04f * b.radius / b.half, -1f, 1f); }   // the strip left between two cuts tears off almost level with them
        if (b.blown)
        {   // the side of the charge is gone, a strip on the far side holds it for a moment, thinner the stronger the charge
            int keep = b.wound ? WoodBreak.Keeps(blast) : Mathf.RoundToInt(Mathf.Lerp(7f, 2f, (blast - 1f) / 4f)); for (int k = 0; k < WoodBreak.Fibres; k++) b.bent[k] *= 1.7f;
            b.Take(keep);
        }
        if (saw > 0f)
        {   // a notch on the side it falls to, a cut from behind, a strip of holding wood between
            float lo = -1f + 0.45f, hi = lo + 2f * saw;
            for (int k = 0; k < WoodBreak.Fibres; k++) { float d = Vector3.Dot(b.Place(k), b.e1) / b.radius; if (d < lo || d > hi) { b.alive &= ~(1u << k); b.left--; b.torn[k] = 0f; } }
            if (b.left == 0) { b.alive = 1u << 7; b.left = 1; }
        }
        // the joint moves into the zone, to the squeezed side
        Vector3 at = r.axis * b.cut - way * (saw > 0f ? 0.4f : 0.6f) * r.radius; Move(i, at); b.centre = r.axis * b.cut + way * 0f;
        b.Begin(ref r, way); r.restTorque = Vector3.zero; Vector3 now = inv * s.torque - Vector3.Cross(at, inv * s.force); Quaternion parent = r.parent >= 0 ? state[r.parent].turn : turn;
        if (saw <= 0f) { if (pull == Vector3.zero) b.full = Mathf.Min(b.full, 0.97f * (now - r.axis * Vector3.Dot(now, r.axis)).magnitude); Vector3 L = now / Mathf.Max(r.bend, 1e-3f); r.rest = WoodMath.Unit(WoodMath.Conj(parent) * (s.turn * WoodMath.FromRotVec(L))); }
        else r.rest = WoodMath.Unit(WoodMath.Conj(parent) * s.turn);
        // the renderer leaves out the torn zone: our own mesh stands there
        float to = b.cut + b.half; for (int k = i; k >= 0 && k < shape.count && to > 0f;) { float L = shape.segments[shape.segmentOf[k]].Length * scale; start[shape.segmentOf[k]] = Mathf.Max(start[shape.segmentOf[k]], Mathf.Clamp01(to / L)); to -= L; k = Next(k); }
        breaks.Add(b); harmed = true; version++; Regroup(); return b;
    }

    // An axe through rod i, place metres above its joint: a rough, flat cut, and the wood above is loose.
    internal WoodBreak Sever(int i, float place, WoodBreak b, WoodSettings set)
    {
        Crack(i, b, state[i].turn * WoodMath.Side(rods[i].axis), 0.5f, set, place); b.alive = 0u; b.left = 0; b.done = true;
        for (int k = 0; k < WoodBreak.Fibres; k++) b.torn[k] = 0.45f * WoodBreak.Cells[k].mid.x + 0.30f * (WoodMath.Hash01(b.seed, 400u + (uint)k) - 0.5f);   // slanting and hacked
        Loosen(i); Sort(); Regroup(); return b;
    }

    // Joules: moving, lifted and bent, against the pose at rest.
    public float Energy(Vector3 gravity)
    {
        float e = 0f; for (int k = 0; k < awake; k++) if (order[k] < shape.count) e += rods[order[k]].mass * Vector3.Dot(gravity, turn * ((shape.still[order[k]].at + shape.rods[order[k]].com) * scale));
        for (int k = 0; k < awake; k++)
        {
            int i = order[k]; ref WoodRod r = ref rods[i]; ref WoodState s = ref state[i]; Quaternion inv = WoodMath.Conj(s.turn); Vector3 w = inv * s.spin, o = r.inertiaOff, I = r.inertia;
            e += 0.5f * r.mass * s.speed.sqrMagnitude + 0.5f * (I.x * w.x * w.x + I.y * w.y * w.y + I.z * w.z * w.z + 2f * (o.x * w.x * w.y + o.y * w.x * w.z + o.z * w.y * w.z)) - r.mass * Vector3.Dot(gravity, s.at + s.turn * r.com);
            if (r.free != 0) continue; Quaternion below = r.parent >= 0 ? state[r.parent].turn : turn; Vector3 bent = WoodMath.RotVec(WoodMath.Conj(r.rest) * (WoodMath.Conj(below) * s.turn)); float tw = Vector3.Dot(bent, r.axis); Vector3 b = bent - r.axis * tw; e += 0.5f * (r.bend * b.sqrMagnitude + r.twist * tw * tw) - Vector3.Dot(r.restTorque, bent);
        }
        return e;
    }

    // A limb begins at the axis of what it grows on, out of sight; where the trunk is split that lies open. The share of the limb's first segment that is left out there, 0: nothing.
    public float Rooted(int segment)
    {
        ref ShrubSegment g = ref shape.segments[segment]; if (count == shape.count || g.parent < 0 || g.axisStart != segment) return 0f; ref ShrubSegment p = ref shape.segments[g.parent]; int on = shape.rodOf[g.parent]; if (p.level != 0 || shape.segmentOf[on] != g.parent || !Halved(on)) return 0f;
        float R = Mathf.Lerp(p.axisRadius0.w, p.sideRadius1.w, g.wind.w), leans = Vector3.Cross(g.Axis, p.Axis).magnitude, inside = 0.85f * R / Mathf.Max(leans, 0.3f); if (Next(on) < 0) inside = Mathf.Min(inside, (1f - g.wind.w) * p.Length / Mathf.Max(Vector3.Dot(g.Axis, p.Axis), 0.1f));     // out through its side, or out of its top
        return Mathf.Clamp(inside / Mathf.Max(g.Length, 0.01f), 0f, 0.9f);
    }

    // The rod that carries the same branch on, -1: its tip.
    public int Next(int i) => shape.next[i];

    public bool Has(int rod) => rods[rod].mass > 0f;    // not carried away
    // Split, but the meshes of its halves are not made yet: till then it is drawn in one piece, as the staying half stands. Whoever draws them clears this.
    public bool whole;
    // start, but whole where a renderer has not made the torn end yet (WoodBreak.pending): what it should leave out now.
    public float Shown(int segment)
    {
        float s = start[segment]; if (s <= 0f || s > 1f) return s; int r = shape.rodOf[segment]; if (shape.segmentOf[r] != segment) return s; if (whole && Halved(r)) return 0f;
        foreach (var b in breaks)
        {
            if (!b.pending || b.rod >= shape.count || b.side != Vector2.zero) continue; float to = b.cut + b.half; for (int k = b.rod; k >= 0 && to > 0f; k = shape.next[k]) { if (k == r) return 0f; to -= shape.segments[shape.segmentOf[k]].Length * scale; }
        }
        return s;
    }

    // The joint of rod i, moved by d (its own axes) without moving any wood.
    void Move(int i, Vector3 d)
    {
        ref WoodRod r = ref rods[i]; ref WoodState s = ref state[i]; Quaternion below = r.parent >= 0 ? state[r.parent].turn : turn;
        r.offset += WoodMath.Conj(below) * (s.turn * d); r.end -= d; r.com -= d; r.dragAt -= d; shift[i] += d; s.at += s.turn * d; for (int k = 0; k < count; k++) if (rods[k].parent == i && rods[k].free == 0) rods[k].offset -= d;
    }

    // A stump whose ground has gone goes straight down with it, sinks m below where it grew.
    internal float sunk, sinks, lifts; float _sinking;    // lifts: s that new ground may still rise under it, slowly, so that it does not throw it
    internal void Sink(float h, float gravity) { _sinking += gravity * h; float d = Mathf.Min(_sinking * h, sinks - sunk); sunk += d; if (sunk >= sinks) _sinking = 0f; if (rods[0].free != 0) { version++; return; } for (int i = 0; i < count; i++) if (Root(i) == 0) state[i].at += Vector3.down * d; quiet[0] = 0f; }
    // Cut or torn within its lowest rod: that rod went with the trunk, and the stump is only a torn end on the ground. It is drawn with the last place of the pose (Foot), which goes down by sunk.
    internal bool Stubbed { get { foreach (var b in breaks) if (b.rod == 0 && b.done && !b.stubGone && b.side == Vector2.zero) return true; return false; } }
    internal ShrubSegFrame Foot { get { var one = new Vector4(0f, 0f, 0f, 1f); Vector3 p = WoodMath.Conj(turn) * (Vector3.down * (sunk / scale)); return new ShrubSegFrame { q0 = one, q1 = one, q0Prev = one, q1Prev = one, pivot = p, pivotPrev = p }; } }
    // Its plate has turned so far that it goes over: nothing more to fell. One whose roots only shifted, or that leans, can still be cut and torn
    internal bool Toppled => roots.moved && (down || fallen || roots.angle > 0.35f);
    // The lowest rod that may break: once the roots have shifted, the first one hangs on their hinge and carries their earth
    internal int Lowest => roots.moved && Next(0) >= 0 ? Next(0) : 0;
    internal void MoveRoot(Vector3 d) => Move(0, d);

    internal void Loosen(int i)
    {
        rods[i].free = 1; brokeFrom[i] = rods[i].parent; quiet[i] = 0f; version++;
    }

    internal bool Peels { get { foreach (var b in breaks) if (b.peels && !b.done) return true; return false; } }   // a half is on its way off

    // Lightning: the trunk splits lengthwise from rod low upwards. Every limb goes with the half it grows on. n: across the split (object axes).
    internal int Split(int low, Vector3 n, WoodSettings set, WoodBreak a, WoodBreak b)
    {
        if (low < 0 || low >= shape.count || BreakOf(low) != null || twin[low] >= 0) return 0; n -= rods[low].axis * Vector3.Dot(n, rods[low].axis); n = n.normalized;
        Vector3 load = state[low].torque; int made = 0, before = -1, old = shape.count; bool gone = false;
        for (int i = low; i >= 0 && count < rods.Length && made < Spare - 1;)
        {
            int next = -1; for (int k = i + 1; k < old; k++) if (rods[k].parent == i && rods[k].free == 0 && !shape.fork[k] && twin[k] < 0) { next = k; break; }
            foreach (var x in breaks) if (x.rod == i && !x.done) gone = true; if (gone) break;
            int t = count++; WoodRod r = rods[i]; float R = r.radius, half = 0.5f;
            r.mass *= half; r.inertia *= half; r.inertiaOff *= half; r.radius *= 0.70f; r.tipRadius *= 0.70f; r.bend *= 0.24f; r.twist *= 0.12f; r.drag *= half; r.damping = 0.05f;
            WoodRod o = r; r.com -= n * (0.42f * R); o.com += n * (0.42f * R); r.restTorque *= half; o.restTorque *= half; rods[i] = r; o.parent = before >= 0 ? before : r.parent; rods[t] = o;
            state[t] = state[i]; strength[t] = strength[i]; brittle[t] = brittle[i]; burnt[t] = burnt[i]; share[t] = eased[t] = quiet[t] = 0f; wind[t] = wind[i]; shift[t] = Vector3.zero; brokeFrom[t] = -1; braced[t] = braced[i]; holds[t] = holds[i]; weighs[t] = 0f; twin[t] = i; start[shape.segmentOf[i]] = 1f; order[awake++] = t;
            for (int k = i + 1; k < old; k++) if (k != next && rods[k].parent == i && rods[k].free == 0 && Vector3.Dot(rods[k].axis, n) > 0f) rods[k].parent = t;
            made++; before = t; i = next;
        }
        if (made == 0) return 0;
        int second = old == count ? -1 : count - made; Vector3 across = state[low].turn * n;
        foreach (int i in new[] { low, second })
        {   // the foot of either half still holds on by its own half of the wood
            float sign = i == low ? -1f : 1f; WoodBreak x = i == low ? a : b; Crack(i, x, across * -sign, 0f, set); x.side = new Vector2(Vector3.Dot(n, x.e1), Vector3.Dot(n, x.e2)) * sign; x.radius = rods[i].radius / 0.7f; x.stretch *= 2.5f; x.length *= 2f; x.cut = x.half = 0f; x.peels = i == second;
            for (int k = 0; k < WoodBreak.Fibres; k++) if (Vector2.Dot(WoodBreak.Cells[k].mid, x.side) < 0f) { x.alive &= ~(1u << k); x.left--; }
            x.Begin(ref rods[i], across * 0f + (WoodMath.Conj(state[i].turn) * (across * -sign)));
        }
        for (int j = 0; j < shape.segments.Length; j++) if (start[j] < 1f) start[j] = Mathf.Max(start[j], Rooted(j)); harmed = whole = true; version++; Sort(); Regroup(); return made;
    }

    internal void Regroup()
    {
        group = 0;
        for (int k = 0; k < awake; k++) { int i = order[k], p = rods[i].parent; bool own = rods[i].free != 0 || p < 0 || twin[i] >= 0; if (!own) foreach (var b in breaks) if (b.rod == i && !b.done) { own = true; break; } state[i].group = own ? ++group : state[p].group; }
    }

    // Parents first, the resting pieces left out.
    internal void Sort()
    {
        int n = 0; if (_mark.Length < rods.Length) _mark = new byte[rods.Length]; Array.Clear(_mark, 0, count);
        for (bool more = true; more;)
        {
            more = false;
            for (int i = 0; i < count; i++)
            {
                if (_mark[i] != 0 || rods[i].mass <= 0f) continue; int p = rods[i].free != 0 ? -1 : rods[i].parent; if (p >= 0 && _mark[p] == 0) continue;
                _mark[i] = p >= 0 ? _mark[p] : quiet[i] < 0f ? (byte)2 : (byte)1; if (_mark[i] == 1) order[n++] = i; more = true;
            }
        }
        awake = n;
    }
    byte[] _mark = Array.Empty<byte>();

    // A resting piece moves again.
    internal void Rouse(int i) { int r = Root(i); if (quiet[r] < 0f) { quiet[r] = 0f; Sort(); Regroup(); } }

    public int Root(int i) { while (rods[i].free == 0 && rods[i].parent >= 0) i = rods[i].parent; return i; }

    // From the cut on it is pushed, first a little, then harder and the way it leans by now, until it is over. What hangs in its neighbours is let go after half a minute.
    internal void Fell(Vector3 way) { _fell = way; _fellFor = 0f; felling = true; }

    // Forces of the lab's hand and of the woodcutter's wedge.
    internal void Outside(float dt, float gravity)
    {
        if (pulled >= 0)
        {
            Vector3 p = state[pulled].at + state[pulled].turn * pullAt, d = pullTo - foot - p, v = state[pulled].speed + Vector3.Cross(state[pulled].spin, p - state[pulled].at - state[pulled].turn * rods[pulled].com);
            Vector3 f = d * (pullForce * 2f) - v * (pullForce * 0.25f); if (f.magnitude > pullForce) f *= pullForce / f.magnitude; state[pulled].push += f * dt; state[pulled].pushTurn += Vector3.Cross(state[pulled].turn * pullAt, f * dt);
        }
        if (felling && (fallen || rods[0].mass <= 0f || (_fellFor += dt) > 30f)) felling = false;
        if (felling) { float g = _fellFor < 2.5f ? 0.10f : Mathf.Min(0.10f + 0.03f * (_fellFor - 2.5f), 0.45f); Vector3 lean = state[0].turn * shape.rods[0].axis - turn * shape.rods[0].axis; foreach (var b in breaks) if (b.flat) lean = state[b.rod].turn * rods[b.rod].axis - turn * rods[b.rod].axis; lean.y = 0f; Vector3 fell = lean.magnitude > 0.08f ? lean.normalized : _fell; for (int k = 0; k < awake; k++) { int i = order[k]; if (rods[Root(i)].free == 0) { Vector3 j = fell * (rods[i].mass * gravity * g * dt); state[i].push += j; state[i].pushTurn += Vector3.Cross(state[i].turn * rods[i].com, j); } } }
    }

    // ---- the pose, for the renderer ----------------------------------------------------------------------------------
    // ShrubSegFrame: a segment's frame in the tree's own space, a point at t moves to pivot + nlerp(q0, q1, t) (x - rest pivot). ShrubVolState: a leaf cluster's spring.
    static Vector4 V(Quaternion q) => new Vector4(q.x, q.y, q.z, q.w);
    static Quaternion Q(Vector4 v) => new Quaternion(v.x, v.y, v.z, v.w);

    // Fills what CSStep's compose would have written: rods from the simulation, twigs from the branch they ride on, clusters by the same spring. First call after waking: fresh.
    // The second halves of a split trunk follow after the segments, if there is room (segments + Spare).
    public void FillPose(ShrubSegFrame[] poses, ShrubVolState[] clusters, float dt, bool fresh)
    {
        var segs = shape.segments; Quaternion home = WoodMath.Conj(turn); float inv = 1f / scale;
        for (int j = 0; j < segs.Length; j++)
        {
            ref ShrubSegment g = ref segs[j]; int r = shape.rodOf[j], p = g.parent; bool rod = shape.segmentOf[r] == j; ref ShrubSegFrame f = ref poses[j]; f.q0Prev = f.q0; f.q1Prev = f.q1; f.pivotPrev = f.pivot;
            if (rod && (p < 0 || shift[r] != Vector3.zero || rods[r].free != 0 || rods[r].parent != shape.rodOf[p]))
            {
                var way = Turned(r); f.q0 = f.q1 = V(home * way); f.pivot = home * (state[r].at + moved[r] - way * shift[r]) * inv;   // a joint of its own place
            }
            else
            {
                ref ShrubSegFrame o = ref poses[p]; float w = g.wind.w; Vector4 q = o.q0;
                if (q.x != o.q1.x || q.y != o.q1.y || q.z != o.q1.z || q.w != o.q1.w) q = V(WoodMath.Nlerp(Q(o.q0), Q(o.q1), w));   // twigs on twigs share one turn
                ref ShrubSegment b = ref segs[p]; float l = b.pivotLength.w * w, vx = b.axisRadius0.x * l, vy = b.axisRadius0.y * l, vz = b.axisRadius0.z * l, tx = 2f * (q.y * vz - q.z * vy), ty = 2f * (q.z * vx - q.x * vz), tz = 2f * (q.x * vy - q.y * vx);
                f.pivot = new Vector4(o.pivot.x + vx + q.w * tx + q.y * tz - q.z * ty, o.pivot.y + vy + q.w * ty + q.z * tx - q.x * tz, o.pivot.z + vz + q.w * tz + q.x * ty - q.y * tx); f.q0 = q; f.q1 = rod ? V(home * Turned(r)) : char01 != null && char01[j].x > 0.04f ? V(Q(q) * Curl(j)) : laden || sags ? V(Q(q) * WoodMath.Conj(hangs[p]) * hangs[j]) : q;
                if (!rod && swings > 0f) { Vector3 over = Vector3.Cross(Q(f.q1) * g.Axis, home * thrown[r]); if (over.sqrMagnitude > 1e-6f) f.q1 = V(WoodMath.FromRotVec(over * 0.7f) * Q(f.q1)); }
            }
            if (fresh) { f.q0Prev = f.q0; f.q1Prev = f.q1; f.pivotPrev = f.pivot; }
        }
        if (poses.Length >= segs.Length + Spare) poses[segs.Length + Spare - 1] = Foot;
        for (int k = shape.count; k < count && segs.Length + k - shape.count < poses.Length; k++)
        {
            ShrubSegFrame f = poses[segs.Length + k - shape.count]; f.q0Prev = f.q0; f.q1Prev = f.q1; f.pivotPrev = f.pivot; var way = Turned(k); f.q1 = V(home * way); int p = rods[k].free == 0 ? rods[k].parent : -1;
            f.q0 = p >= shape.count ? poses[segs.Length + p - shape.count].q1 : f.q1; f.pivot = home * (state[k].at + moved[k] - way * shift[k]) * inv; poses[segs.Length + k - shape.count] = f;
        }
        if (poses.Length >= segs.Length + 2 * Spare) for (int k = 0; k < count - shape.count; k++) { ShrubSegFrame f = poses[shape.segmentOf[twin[shape.count + k]]]; f.pivot.w = f.pivotPrev.w = 0f; poses[HalfRow(k, false)] = f; }
        var vols = shape.volumes; if (clusters == null) return;
        for (int v = 0; v < vols.Length; v++)
        {
            int a = vols[v].attachSegment; ShrubVolState c = clusters[v]; Vector3 now = On(poses[a], segs[a], vols[v].radii.w), w = home * Vector3.ClampMagnitude(wind[shape.rodOf[a]], 45f); c.windPrev = c.wind; c.wind = new Vector4(w.x, w.y, w.z, 0.5f);
            if (fresh || !(dt > 0f)) { if (fresh) { c.rot = c.vel = c.attachVel = Vector4.zero; c.windPrev = c.wind; } c.attach = new Vector4(now.x, now.y, now.z, 1f); }
            else
            {
                float h = Mathf.Clamp(dt, 1e-4f, 0.05f); Vector3 vel = (now - (Vector3)c.attach) / h, acc = (vel - (Vector3)c.attachVel) / h, rot = c.rot, spin = c.vel;
                ShrubWindModel.VolumeStep(ref rot, ref spin, vols[v].Centre - vols[v].AttachPoint, w, 0.5f, acc, dt); c.rot = rot; c.vel = spin; c.attach = new Vector4(now.x, now.y, now.z, 1f); c.attachVel = vel;
            }
            clusters[v] = c;
        }
    }

    // Where bark is left out (start) the rings below it are drawn together at its edge: pivot.w tells how much thinner the segment is at its end, so that a wide foot leaves no rim there. For WoodStage's own meshes, after FillPose.
    public void Taper(ShrubSegFrame[] poses)
    {
        for (int j = 0; j < shape.segments.Length; j++) if (start[j] > 0f && start[j] <= 1f) { ref ShrubSegment g = ref shape.segments[j]; poses[j].pivot.w = Mathf.Clamp(g.sideRadius1.w / Mathf.Max(g.axisRadius0.w, 1e-4f), 0.2f, 2f); }
    }

    // A charred twig bends and twists (BurnShape, after Melek and Keyser 2007): upwards, where its own flame stood, and to and fro. All that grows on it turns with it.
    Quaternion Curl(int j)
    {
        ref ShrubSegment g = ref shape.segments[j]; float r = g.axisRadius0.w * scale, L = g.Length * scale, own = WoodMath.Hash01((uint)g.axisStart * 31u + seed, 51u), s = g.wind.y * scale; Vector3 y = g.Axis, x = WoodMath.Side(y), z = Vector3.Cross(x, y), up = Vector3.up;
        Vector3 k = BurnShape.Bend(char01[j].x, new Vector3(Vector3.Dot(up, x), 0f, Vector3.Dot(up, z)), r, s, own), way = x * k.x + z * k.z, turn = Vector3.Cross(y, way) * L + y * (BurnShape.Twist(char01[j].x, r, s, own) * L); return WoodMath.FromRotVec(Vector3.ClampMagnitude(turn, 0.3f * BurnShape.MostBend));
    }

    public static Vector3 On(in ShrubSegFrame f, in ShrubSegment s, float t) => (Vector3)f.pivot + WoodMath.Nlerp(Q(f.q0), Q(f.q1), t) * (s.Axis * (s.Length * t));
}

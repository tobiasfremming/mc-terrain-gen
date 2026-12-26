using System;
using UnityEngine;

public enum WoodBark { Oak, Pine }
public enum ItemKind { Log, Stick, Twigs, Tinder, Stone, Flint, Bottle }

// What wood is like now. The fire changes it while the piece lies in one; it stays with the piece when it is picked up.
[Serializable] public struct ItemState
{
    public float wood;      // kg of dry wood left
    public float water;     // kg of water per kg of dry wood: 0.12 seasoned, 0.8 green
    public float heat;      // deg C at the surface
    public float charred;   // 0..1
    public float dead;      // 0..1, how rotten
}

// One thing that can be picked up. Its shape is in its own space: metres, centre of mass at 0, wood lies along +Y with the thick end at -Y.
public sealed class Item
{
    static int s_next;
    public readonly int id = ++s_next;
    public ItemKind kind; public string name;
    public float woodAtFirst;             // kg; 0: does not burn
    public float stoneMass;               // kg, for things that are not wood
    public float length, radius;          // m, whole length and thickest radius
    public float roll;                    // deg about Y at which it bends, see Along
    public Vector3 half;                  // half size, stones and bundles
    public ItemCapsule[] chain;           // what it collides with
    public ItemState state;
    public Mesh mesh; public bool ownsMesh; public Mesh hull;   // hull: what a stone collides with
    public Color tint = Color.white; public uint seed;
    public WoodBark bark;                 // which bark it has
    public float sap = 1f;                // the driest it has been, water per wood: only what is above that is wet outside
    [NonSerialized] public Catching catching;      // how warm heat from outside has made its skin
    [NonSerialized] public Wick wick;     // a bottle's cloth; null for all else
    [NonSerialized] public BottleLiquid liquid;      // and what is in it
    public object origin;                 // the maker's own data (a WoodPiece)

    public bool Burns => woodAtFirst > 0f;
    public float Mass => Burns ? state.wood * (1f + state.water) : stoneMass;
    public float Left => Burns ? Mathf.Clamp01(state.wood / woodAtFirst) : 1f;
    public float Thin => skin != null || along != null ? 1f : Mathf.Sqrt(Mathf.Max(Left, 0.04f));                      // radius now / at first
    public bool Soft => kind == ItemKind.Tinder || kind == ItemKind.Twigs;        // gives way: may be put under and between things
    public bool Lies => kind == ItemKind.Log || kind == ItemKind.Stick;
    // Surface for its weight against a log. A stick lit in the hand counts by its thickness: a thin one takes in seconds.
    public float Fineness => Lies && along != null ? Mathf.Clamp(0.045f / Mathf.Max(radius, 0.003f), 1f, 4f) : kind == ItemKind.Tinder ? 20f : kind == ItemKind.Twigs ? 8f : 1f;
    // Rain on it, 0..1. Sap does not show: green wood is as pale outside as dry wood.
    public float Wet { get { if (state.water < sap) sap = state.water; return Burns ? Mathf.Clamp01((state.water - Mathf.Max(sap, 0.12f)) * 2.5f) : 0f; } }
    public bool Hot => along == null ? state.heat > 80f : along[0].heat > 70f && along[along.Length - 1].heat > 70f;      // nowhere to hold it
    public bool Lit { get { if (along == null) return state.heat > 420f; foreach (var s in along) if (s.heat > 420f && s.wood > 0f) return true; return false; } }

    // ---- wood that is not the same all along: a stick that burns at one end ----------------------------------------------------
    [NonSerialized] public ItemState[] along;      // pieces from the thick end to the thin one; null: `state` holds for all of it
    [NonSerialized] public float[] first;          // kg of each at first
    [NonSerialized] public BurnSkin skin;          // logs and sticks that have been in a fire: their shape as it is now; `chain` then has one capsule for each of its pieces
    public const int Pieces = 8;
    public void Split(int n = Pieces)
    {
        if (along != null || !Burns) return; if (Lies) { Skin(); n = skin.n; } along = new ItemState[n]; first = new float[n]; float all = 0f; for (int i = 0; i < n; i++) { float r = skin != null ? 1f : Piece(i, Vector3.zero, new Quaternion(0, 0, 0, 1)).Radius; all += first[i] = skin != null ? skin.Share(i, i + 1) : r * r; }
        for (int i = 0; i < n; i++) { float share = first[i] / all; along[i] = state; along[i].wood = state.wood * share; first[i] = woodAtFirst * share; }
        if (skin == null) return; skin.told = false; float sum = 0f; for (int i = 0; i < n; i++) sum += along[i].wood = first[i] * (1f - skin.gone[i]); for (int i = 0; i < n; i++) { along[i].wood *= state.wood / Mathf.Max(sum, 1e-6f); along[i].charred = skin.charred[i]; }
    }
    // A stick in a heap is one piece until the heat at its ends and middle (W/m2) shows that an end lies out of the fire: then it is split, and that end stays cool for a while.
    public static bool EndIsOut(float a, float mid, float b) { float most = Mathf.Max(mid, Mathf.Max(a, b)); return most > 3000f && Mathf.Min(a, b) < 0.25f * most; }
    // Such a piece as the heap sees it: with a gap to the next one, so that fire creeps along the stick instead of racing.
    public ItemCapsule InHeap(int i, Vector3 p, Quaternion q) { var c = Piece(i, p, q); if (!Lies) return c; Vector3 cut = 0.275f * (c.b - c.a); c.a += cut; c.b -= cut; return c; }
    // `state` again from its pieces: the hottest, the mean of the rest.
    public void Gather()
    {
        float w = 0f, wet = 0f, hot = 0f, c = 0f; foreach (var s in along) { w += s.wood; wet += s.wood * s.water; hot = Mathf.Max(hot, s.heat); c += s.charred; } state.wood = w; state.water = w > 1e-5f ? wet / w : 0f; state.heat = hot; state.charred = c / along.Length;
    }
    public float Path { get { float l = 0f; foreach (var c in chain) l += (c.b - c.a).magnitude; return l; } }
    void At(float s, out Vector3 p, out float r) { for (int i = 0; ; i++) { float l = (chain[i].b - chain[i].a).magnitude; if (s <= l || i == chain.Length - 1) { float t = l > 0f ? Mathf.Clamp01(s / l) : 0f; p = Vector3.Lerp(chain[i].a, chain[i].b, t); r = Mathf.Lerp(chain[i].ra, chain[i].rb, t); return; } s -= l; } }
    public ItemCapsule Piece(int i, Vector3 p, Quaternion q) { if (skin != null) return chain[i].Moved(p, q); float l = Path / along.Length; At(l * i, out var a, out float ra); At(l * (i + 1), out var b, out float rb); return new ItemCapsule(p + q * a, p + q * b, ra, rb); }
    // From now on it can burn unevenly and bend.
    public void Skin()
    {
        if (skin != null || !Lies) return; float g = 1f - Left; skin = BurnSkin.Of(chain, length, seed); for (int i = 0; i < skin.n; i++) skin.Set(i, state.charred, state.heat, g, Vector3.zero); chain = new ItemCapsule[skin.n]; Follow();
    }
    // Shape and chain from what the pieces are now.
    public void Follow()
    {
        skin.Bend(); if (chain.Length != skin.n) chain = new ItemCapsule[skin.n];
        for (int i = 0; i < skin.n; i++) { float r = skin.RadiusNow(i); chain[i] = new ItemCapsule(skin.now[i], skin.now[i + 1], Mathf.Max(r, 0.002f), Mathf.Max(r, 0.002f)); } radius = skin.radius;
    }
    // One piece to the fire, which has measured along it: for wood that only shows (FlameLab). hot: the item's axes.
    public void Burnt(Vector4 heats, Vector4 chars, bool flaming, Vector3 hot, Vector3 up)
    {
        Skin(); if (skin == null) return; skin.Tell(0, skin.n, heats, chars, state.heat, flaming, 1f, hot, up); skin.Eat(1f - Left, state.heat); Follow();
    }
    // A stick that burns piece by piece: its skin after its pieces. up: the item's axes; its own flame stands above it.
    public void Weather(Vector3 up)
    {
        if (skin == null || along == null) return; float top = 0f; for (int i = 0; i < skin.n; i++) top = Mathf.Max(top, along[i].heat); bool flaming = top > 420f; skin.Alight(flaming);
        for (int i = 0; i < skin.n; i++) { var s = along[i]; skin.Set(i, s.charred, skin.Shows(i, s.heat, flaming && s.charred < 0.9f), 1f - s.wood / Mathf.Max(first[i], 1e-6f), 0.8f * up); } Follow();
    }
    // Only the pieces from .. to - 1 are left. shift: how far the item's middle moves along its Y; lo, hi: what is left of the old shape, for the mesh.
    void Keep(int from, int to, out float lo, out float hi, out float shift)
    {
        lo = from == 0 ? -0.5f * length : skin.rest[from].y; hi = to == skin.n ? 0.5f * length : skin.rest[to].y; shift = 0.5f * (lo + hi); length = hi - lo; half.y = 0.5f * length; skin.Keep(from, to, 0.5f * length, shift); origin = null; Follow();
    }
    static T[] Some<T>(T[] of, int from, int to) { var a = new T[to - from]; Array.Copy(of, from, a, 0, to - from); return a; }
    // The outermost piece has burnt through and falls off. thin: at the thin end. shift: how far the middle moves along Y; from / to: what is left of the old shape. False: nothing worth holding is left.
    public bool Shorten(bool thin, out float from, out float to, out float shift)
    {
        from = to = shift = 0f; int n = along.Length; if (n <= 2 || skin == null) return false; int a = thin ? 0 : 1, b = thin ? n - 1 : n;
        woodAtFirst -= first[thin ? n - 1 : 0]; along = Some(along, a, b); first = Some(first, a, b); Keep(a, b, out from, out to, out shift); Gather(); return length > 0.16f;
    }
    // Breaks before piece `at`. This item keeps the thick part; the rest is a new one that shares nothing with it but the mesh, which the caller has to copy.
    public Item BreakOff(int at, out float lo, out float mid, out float hi, out float shift, out float restShift)
    {
        int n = skin.n; float a = 0f, all = 0f; for (int i = 0; i < n; i++) { float w = skin.rest[i].w + skin.rest[i + 1].w; w *= w; all += w; if (i < at) a += w; } float share = a / all, left = 0f, sum = 0f; for (int i = 0; i < n; i++) { float w = skin.rest[i].w + skin.rest[i + 1].w; w *= w * (1.001f - skin.gone[i]); sum += w; if (i < at) left += w; } left /= sum;
        var o = new Item { kind = kind, name = name, seed = seed, bark = bark, sap = sap, tint = tint, roll = roll, length = length, half = half, chain = chain, state = state, mesh = mesh, skin = skin.Copy(), woodAtFirst = woodAtFirst * (1f - share) }; o.state.wood *= 1f - left; woodAtFirst *= share; state.wood *= left;
        if (along != null) { o.along = Some(along, at, n); o.first = Some(first, at, n); along = Some(along, 0, at); first = Some(first, 0, at); o.woodAtFirst = 0f; foreach (float f in o.first) o.woodAtFirst += f; woodAtFirst = 0f; foreach (float f in first) woodAtFirst += f; }
        o.Keep(at, n, out _, out hi, out restShift); Keep(0, at, out lo, out mid, out shift); if (along != null) { Gather(); o.Gather(); } o.Name(); Name(); return o;
    }
    void Name() { kind = WoodKindOf(length, radius); name = kind == ItemKind.Log ? "log" : "stick"; }

    // Dry weight of wood from its size. density: kg/m3, dry.
    public static float DryWood(float length, float ra, float rb, float density = 600f) => density * length * Mathf.PI * (ra * ra + ra * rb + rb * rb) / 3f;
    public static ItemKind WoodKindOf(float length, float radius) => radius > 0.03f || length > 1.3f ? ItemKind.Log : ItemKind.Stick;

    public static Item Wood(float length, float ra, float rb, float water, uint seed = 1)
    {
        var it = new Item { kind = WoodKindOf(length, Mathf.Max(ra, rb)), length = length, radius = Mathf.Max(ra, rb), seed = seed, chain = new[] { new ItemCapsule(new Vector3(0f, -0.5f * length + ra, 0f), new Vector3(0f, 0.5f * length - rb, 0f), ra, rb) } };
        it.name = it.kind == ItemKind.Log ? "log" : "stick"; it.woodAtFirst = it.state.wood = DryWood(length, ra, rb); it.state.water = water; it.state.heat = 15f; it.half = new Vector3(it.radius, 0.5f * length, it.radius); return it;
    }
    public static Item TwigBundle(float water, uint seed = 1) => new Item { kind = ItemKind.Twigs, name = "twigs", seed = seed, length = 0.4f, radius = 0.045f, half = new Vector3(0.045f, 0.2f, 0.045f), woodAtFirst = 0.25f, state = new ItemState { wood = 0.25f, water = water, heat = 15f }, chain = new[] { new ItemCapsule(new Vector3(0f, -0.155f, 0f), new Vector3(0f, 0.155f, 0f), 0.045f, 0.045f) } };
    public static Item DryGrass(float water, uint seed = 1) => new Item { kind = ItemKind.Tinder, name = "dry grass", seed = seed, length = 0.24f, radius = 0.05f, half = new Vector3(0.08f, 0.05f, 0.08f), woodAtFirst = 0.06f, state = new ItemState { wood = 0.06f, water = water, heat = 15f }, chain = new[] { new ItemCapsule(new Vector3(-0.05f, 0f, 0f), new Vector3(0.05f, 0f, 0f), 0.045f, 0.045f) } };
    // A stone fills about two thirds of its ellipsoid's room (flat faces are cut off).
    public static Item Stone(Vector3 half, uint seed = 1, float density = 2500f) => new Item { kind = ItemKind.Stone, name = "stone", seed = seed, half = half, length = 2f * Mathf.Max(half.x, half.z), radius = Mathf.Max(half.x, half.z), stoneMass = density * 0.68f * 4.18879f * half.x * half.y * half.z, chain = new[] { StoneShape(half) } };
    public static Item Flintstone(uint seed = 1) { var f = Stone(new Vector3(0.045f, 0.02f, 0.03f), seed); f.kind = ItemKind.Flint; f.name = "flint"; return f; }
    // Glass, with a cloth in its neck (Bottle.cs). fill: 0..1 of the room inside; below 0: as full as a rule.
    public static Item GlassBottle(uint seed = 1, float fill = -1f) { var l = new BottleLiquid(fill < 0f ? Bottle.Litres / Bottle.Room : fill); return new Item { kind = ItemKind.Bottle, name = "bottle", seed = seed, half = new Vector3(Bottle.Wide, 0.5f * Bottle.Height, Bottle.Wide), length = Bottle.Height, radius = Bottle.Wide, stoneMass = Bottle.Weight(l.Litres), liquid = l, state = new ItemState { heat = 15f }, wick = new Wick(), chain = new[] { new ItemCapsule(new Vector3(0f, -0.093f, 0f), new Vector3(0f, 0.093f, 0f), Bottle.Wide, Bottle.Wide) } }; }
    static ItemCapsule StoneShape(Vector3 h) { bool x = h.x >= h.z; float r = Mathf.Min(h.y, Mathf.Min(h.x, h.z)), reach = Mathf.Max(h.x, h.z) - r; Vector3 d = (x ? Vector3.right : Vector3.forward) * reach; return new ItemCapsule(-d, d, r, r); }

    // Burnt from outside: the shape as it is now.
    public ItemCapsule Part(int i, Vector3 p, Quaternion q) { var c = chain[i]; float f = Thin; if (Burns) { c.a.x *= f; c.a.z *= f; c.b.x *= f; c.b.z *= f; c.ra *= f; c.rb *= f; } return c.Moved(p, q); }

    // Chops wood at `along` (m from the middle, towards +Y). The two halves share what it was; each has its own middle at 0, `shift` says where that was (m along Y).
    public bool Cut(float along, out Item low, out Item high, out float lowShift, out float highShift)
    {
        low = high = null; lowShift = highShift = 0f; const float least = 0.18f;
        if (!Lies || length < 2f * least) return false;
        along = Mathf.Clamp(along, -0.5f * length + least, 0.5f * length - least);
        float t = along / length + 0.5f, ra = chain[0].ra, rb = chain[chain.Length - 1].rb, rm = Mathf.Lerp(ra, rb, t), l0 = length * t, l1 = length - l0;
        float w0 = DryWood(l0, ra, rm), w1 = DryWood(l1, rm, rb), share = w0 / (w0 + w1);
        low = Half(l0, ra, rm, share, seed * 2u + 1u); high = Half(l1, rm, rb, 1f - share, seed * 2u + 2u); lowShift = 0.5f * (l0 - length); highShift = 0.5f * (length - l1); return true;
    }
    Item Half(float l, float ra, float rb, float share, uint s) { var h = Wood(l, ra, rb, state.water, s); h.woodAtFirst = woodAtFirst * share; h.state = state; h.state.wood *= share; h.tint = tint; h.bark = bark; h.sap = sap; return h; }
}

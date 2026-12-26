using System.Collections.Generic;
using UnityEngine;

public struct Pick { public float distance; public Vector3 point; public string name; public ItemKind kind; public float mass; public bool small; public int a, b; }

// Something that is no item yet but can become one: broken wood, grass, and later the small rocks of the world (PlantScatter): aim, hide the instance, give a stone.
public interface IItemSource
{
    bool Aim(in Ray ray, float reach, out Pick pick);       // every frame: no allocation
    Item Take(in Pick pick);                                // null: it could not be taken
    bool Chop(in Pick pick);
}

// All items that lie in the scene, and their dealings with the fire.
public sealed class ItemWorld : MonoBehaviour
{
    public static ItemWorld Instance { get; private set; }
    public Material material;
    [Tooltip("Most items lying about; the oldest twig, stick or grass far from the player goes first.")] public int most = 160;

    public readonly List<ItemBody> bodies = new List<ItemBody>(); public readonly List<IItemSource> sources = new List<IItemSource>();
    public ICampFire fire; public IHeldFire held;
    [Tooltip("Wood near a fire dries by its glow. dryingSpeed: how many times faster than in life (60: green sticks at a metre take about ten minutes).")] public bool drying = true; [Min(0f)] public float dryingSpeed = 60f;
    public readonly List<ISwingTarget> targets = new List<ISwingTarget>();      // what has no collider but can be hit
    // Cuts wood that came from elsewhere with its own mesh; null result: the plain cut.
    public System.Func<Item, float, (Item low, Item high, float lowShift, float highShift)?> cutter;
    struct Big { public int id; public Vector3 at, half; public Quaternion turn; public bool given; }
    readonly List<Big> _bigs = new List<Big>(); static int s_big = 1 << 24; int _poll; float _moveAt, _wetAt, _feelAt; bool _ownsMaterial;

    public static ItemWorld Ensure(Material m = null)
    {
        if (Instance == null) Instance = FindFirstObjectByType<ItemWorld>(); if (Instance == null) Instance = new GameObject("Items").AddComponent<ItemWorld>(); if (m != null) Instance.material = m; return Instance;
    }
    void Awake() { Instance = this; }
    void OnDestroy() { if (Instance == this) Instance = null; foreach (var b in bodies) if (b != null) Discard(b.item); _ash.Close(); if (_ownsMaterial) Destroy(material); }
    public static void Discard(Item it) { if (it.ownsMesh && it.mesh != null) Destroy(it.mesh); if (it.hull != null) Destroy(it.hull); it.mesh = it.hull = null; }
    public Material Material { get { if (material == null) { var s = Shader.Find("MarchingCubes/Item"); material = new Material(s != null ? s : Shader.Find("Universal Render Pipeline/Lit")) { name = "Items" }; _ownsMaterial = true; } return material; } }

    // Wood carries its tree's bark (Resources/Items/BarkOak.mat, BarkPine.mat); all else the plain material.
    readonly Material[] _barks = new Material[2]; bool _askedBarks;
    public Material MaterialOf(Item it)
    {
        var stone = StonePiece.Of(it); if (stone != null) return stone.kind.Material;
        if (!_askedBarks) { _askedBarks = true; _barks[0] = Resources.Load<Material>("Items/BarkOak"); _barks[1] = Resources.Load<Material>("Items/BarkPine"); }
        var m = it.Lies || it.kind == ItemKind.Twigs ? _barks[(int)it.bark] : null; return m != null ? m : Material;
    }

    public ItemBody Spawn(Item it, Vector3 at, Quaternion turn) { if (bodies.Count >= most) Forget(at); var b = ItemBody.Make(it, at, turn, MaterialOf(it), transform); bodies.Add(b); b.Show(0f); IntoFire(b); return b; }
    // As Placing found it: it already rests, so it begins asleep.
    public ItemBody Place(Item it, in Placed p) { var b = Spawn(it, p.at, p.turn); if (p.stands) { b.Stand(true); b.apex = p.apex; } else if (!it.Soft) { b.apex = p.apex; b.rb.linearVelocity = b.rb.angularVelocity = Vector3.zero; } return b; }
    // Out of the world, into a hand. The body goes; the item and its mesh live on.
    public Item Lift(ItemBody b) { OutOfFire(b); bodies.Remove(b); Wake(b.transform.position, 0.5f * b.item.length + 0.3f); Item it = b.item; b.gameObject.SetActive(false); Destroy(b.gameObject); return it; }
    void Remove(ItemBody b) => Discard(Lift(b));
    void Forget(Vector3 near) { ItemBody far = null; foreach (var b in bodies) if (!b.inFire && b.item.kind != ItemKind.Flint && (b.transform.position - near).sqrMagnitude > 64f) { far = b; break; } if (far != null) Remove(far); }
    void Wake(Vector3 p, float r) { foreach (var b in bodies) { float far = r + 0.5f * b.item.length; if (b.rb.isKinematic || (b.transform.position - p).sqrMagnitude > far * far) continue; b.quiet = 0f; b.rb.WakeUp(); } }

    public static ItemBody Of(Collider c) { var rb = c != null ? c.attachedRigidbody : null; return rb != null && rb.TryGetComponent(out ItemBody b) ? b : null; }
    public void Near(Vector3 p, float r, Things to) { to.Clear(); foreach (var b in bodies) { float far = r + 0.5f * b.item.length; Vector3 at = b.transform.position; if ((at - p).sqrMagnitude < far * far) to.Add(b.item, at, b.transform.rotation, b.stands, b.apex); } }

    // C: chops at a point. A short stick breaks up into twigs.
    public bool Chop(ItemBody b, Vector3 point)
    {
        Item it = b.item; if (!it.Lies || it.state.heat > 80f) return false; Vector3 at = b.transform.position; Quaternion q = b.transform.rotation;
        if (it.length < 0.45f && it.radius < 0.03f) { var t = Item.TwigBundle(it.state.water, it.seed); t.bark = it.bark; t.woodAtFirst = t.state.wood = Mathf.Clamp(it.state.wood, 0.05f, 0.4f); Remove(b); Spawn(t, at + Vector3.up * 0.02f, q); return true; }
        float along = Vector3.Dot(point - at, q * Vector3.up); if (it.skin != null && (it.Left < 0.98f || it.state.charred > 0.05f)) { int cut = 0; float off = 1e9f; for (int i = 1; i < it.skin.n; i++) { float d = Mathf.Abs(it.skin.rest[i].y - along); if (d < off) { off = d; cut = i; } } if (cut == 0) return false; Break(b, cut); return true; }
        Item low, high; float s0, s1; var own = cutter?.Invoke(it, along);
        if (own.HasValue) (low, high, s0, s1) = own.Value; else if (!it.Cut(along, out low, out high, out s0, out s1)) return false;
        Vector3 y = q * Vector3.up; Remove(b); Spawn(low, at + y * (s0 - 0.004f), q); Spawn(high, at + y * (s1 + 0.004f), q); return true;
    }

    // The glow of a fire on what lies beside it. Called about five times a second.
    void Dry(ItemBody b)
    {
        Item it = b.item; float glow = fire.Warmth(b.transform.position); if (!b.inFire) glow = Mathf.Max(glow, fire.Around(b.transform.position)); if (glow < 15f) return;
        float lost = glow * 2f * it.radius * it.length * Mathf.Sqrt(it.Fineness) * 0.2f * dryingSpeed / 2.5e6f / Mathf.Max(it.state.wood, 0.01f);      // kg water per kg wood in a fifth of a second
        if (it.along != null) { for (int i = 0; i < it.along.Length; i++) it.along[i].water = Mathf.Max(0.08f, it.along[i].water - lost); it.Gather(); } else it.state.water = Mathf.Max(0.08f, it.state.water - lost);
        if (!b.inFire) return; for (int i = 0; i < Parts(it); i++) if (fire.Get(it.id, i, out var f) && f.heat < 95f) { f.water = Mathf.Max(0.08f, f.water - lost); fire.Put(f); }
    }

    // A flame held here for a tenth of a second: lights what lies in a fireplace, or makes one of the grass, twigs or stick it touches.
    public void Kindle(Vector3 p, float joules, float reach)
    {
        Bottles.Touch(p, joules, reach); if (fire == null) return; if (fire.Has(p)) { fire.Ignite(p, joules, reach); return; }
        ItemBody best = null; float near = reach; foreach (var b in bodies) { if (b.inFire || !b.item.Burns) continue; float far = b.item.length + 0.3f; Vector3 at = b.transform.position; if ((at - p).sqrMagnitude > far * far) continue; for (int i = 0; i < b.item.chain.Length; i++) { float g = ItemMath.Gap(b.item.Part(i, at, b.transform.rotation), new ItemCapsule(p, p, 0f, 0f)) - (b.item.Soft ? 0.03f : 0f); if (g < near) { near = g; best = b; } } }
        if (best == null) return; BeginFire(Under(best.transform.position)); fire.Ignite(p, joules, reach + 0.03f);
    }
    // Heat from outside, a burning tree say: it catches where most of it comes in. In a fireplace the fire itself sees to that (ICampFire.Feel).
    bool Catch(ItemBody b, float rain)
    {
        Item it = b.item; Vector3 at = b.transform.position; Quaternion q = b.transform.rotation; float most = fire.Around(at); if (it.Lies && (most > 1500f || it.length > 0.8f)) for (int i = 0; i < it.chain.Length; i++) { var c = it.Part(i, at, q); most = Mathf.Max(most, fire.Around(0.5f * (c.a + c.b))); }
        if (!it.catching.Step(it, most, rain, 0.2f) || !fire.Room(at)) return false; it.catching = default; const float hot = 600f; it.state.water = Mathf.Min(it.state.water, 0.12f);
        if (it.along != null) for (int i = 0; i < it.along.Length; i++) { ref var s = ref it.along[i]; float k = Here(i); s.heat = Mathf.Max(s.heat, hot * k); s.charred = Mathf.Max(s.charred, 0.3f * k); s.water = Mathf.Min(s.water, 0.12f); }
        else if (it.Lies) { it.Skin(); var k = it.skin; k.told = true; for (int i = 0; i < k.n; i++) { k.near[i] = Here(i); k.charred[i] = Mathf.Max(k.charred[i], 0.3f * k.near[i]); } }
        it.state.heat = hot; it.state.charred = Mathf.Max(it.state.charred, 0.3f); if (it.along != null) it.Gather(); b.Stale(); if (it.Lies) Wake(at, 0.3f); BeginFire(Under(at)); if (!b.inFire) IntoFire(b); return true;
        float Here(int i) { var c = it.Part(Mathf.Min(i, it.chain.Length - 1), at, q); float k = fire.Around(0.5f * (c.a + c.b)) / Mathf.Max(most, 1f); return Mathf.Clamp01(k * k); }
    }
    // A thing that was let go while it burnt keeps burning where it lies.
    public void KeepBurning(ItemBody b) { if (fire != null && b.item.Burns && b.item.Lit && !b.inFire) BeginFire(Under(b.transform.position)); }
    static Vector3 Under(Vector3 p) { int n = Physics.RaycastNonAlloc(p + Vector3.up * 0.1f, Vector3.down, s_hits, 4f, ~0, QueryTriggerInteraction.Ignore); float y = -1e9f; for (int i = 0; i < n; i++) if (s_hits[i].point.y > y && Of(s_hits[i].collider) == null && !(s_hits[i].collider is CharacterController)) y = s_hits[i].point.y; if (y > -1e8f) p.y = y; return p; }

    // ---- shelter that never moves: boulders ------------------------------------------------------------------------------
    public void AddBig(Vector3 at, Vector3 half, Quaternion turn) => _bigs.Add(new Big { id = ++s_big, at = at, half = half, turn = turn });

    // ---- the fire -----------------------------------------------------------------------------------------------------------
    public void BeginFire(Vector3 p)
    {
        if (fire == null) return; if (!fire.Has(p)) fire.Begin(p); foreach (var b in bodies) if (!b.inFire) IntoFire(b);
        for (int i = 0; i < _bigs.Count; i++) { var s = _bigs[i]; float r = Mathf.Max(s.half.x, s.half.z) + 1.5f; if (s.given || (s.at - p).sqrMagnitude > r * r) continue; fire.PutStone(s.id, s.at, s.half, s.turn); s.given = true; _bigs[i] = s; }
    }
    void IntoFire(ItemBody b)
    {
        if (fire == null || b.item.kind == ItemKind.Flint) return; Vector3 at = b.transform.position; if (!fire.Has(at)) return; Item it = b.item; b.inFire = true;
        if (!it.Burns) { fire.PutStone(it.id, at, it.half, b.transform.rotation); return; }
        if (it.along != null) { for (int i = 0; i < it.along.Length; i++) fire.Put(Part(b, i, 1f)); return; }
        if (it.Lies) { it.Skin(); b.Stale(); } for (int i = 0; i < Parts(it); i++) { var f = Part(b, i, Share(it, i)); if (i < b.had.Length) b.had[i] = f.wood; fire.Put(f); }
    }
    // To the fire a stick is one piece, a long log up to three; one that burns from an end is as many as it has.
    static int From(Item it, int part) => part * it.skin.n / Parts(it);
    static float Share(Item it, int i) => it.skin == null ? 1f / it.chain.Length : it.skin.Share(From(it, i), From(it, i + 1));
    static FirePart Part(ItemBody b, int i, float share)
    {
        Item it = b.item; var c = Shape(b, i); var s = it.along != null ? it.along[i] : it.state; var f = new FirePart { id = it.id, part = i, a = c.a, b = c.b, ra = c.ra, rb = c.rb, wood = s.wood * share, water = s.water, heat = s.heat, charred = s.charred, fineness = it.Fineness };
        // where it was hot and black before it was moved or broke
        if (it.along == null && it.skin != null && it.skin.told) { int from = From(it, i), to = From(it, i + 1); var k = it.skin; f.heats = 15f * Vector4.one + (s.heat - 15f) * k.Places(k.near, from, to); f.chars = k.Places(k.charred, from, to); f.lefts = Vector4.one; f.heat = Mathf.Max(f.heats.x, Mathf.Max(f.heats.y, Mathf.Max(f.heats.z, f.heats.w))); f.charred = 0.25f * (f.chars.x + f.chars.y + f.chars.z + f.chars.w); }
        return f;
    }
    static int Parts(Item it) => it.along != null ? it.along.Length : it.skin != null ? (it.kind == ItemKind.Log ? Mathf.Clamp(Mathf.RoundToInt(it.length / 0.45f), 1, 3) : 1) : it.chain.Length;
    static ItemCapsule Shape(ItemBody b, int i)
    {
        Item it = b.item; Vector3 at = b.transform.position; Quaternion q = b.transform.rotation; if (it.along != null) return it.InHeap(i, at, q); if (it.skin == null) return it.Part(i, at, q);
        var c = it.chain[From(it, i)]; var d = it.chain[From(it, i + 1) - 1]; c.b = d.b; c.rb = d.rb; int n = Parts(it);
        // a gap to the next piece of the same log: touching ends would hand the whole fire on, and the end that sticks out would burn like the middle
        Vector3 way = c.b - c.a; float l = way.magnitude; way *= Mathf.Min(0.09f, 0.25f * l) / Mathf.Max(l, 1e-4f); if (i > 0) c.a += way; if (i < n - 1) c.b -= way; return c.Moved(at, q);
    }
    void OutOfFire(ItemBody b) { if (!b.inFire) return; Read(b); b.inFire = false; if (!b.item.Burns) { fire.TakeStone(b.item.id); return; } for (int i = 0; i < Parts(b.item); i++) fire.Take(b.item.id, i, out _); }
    // A stick with one end out of the fire: from now on piece by piece.
    void Divide(ItemBody b)
    {
        Item it = b.item; Vector3 at = b.transform.position; Quaternion q = b.transform.rotation; var c = it.chain; if (!Item.EndIsOut(fire.HeatAt(at + q * c[0].a), fire.HeatAt(at), fire.HeatAt(at + q * c[c.Length - 1].b))) return;
        OutOfFire(b); it.Split(); IntoFire(b); b.Stale();
    }
    // What the fire has made of it.
    void Read(ItemBody b)
    {
        Item it = b.item; if (!it.Burns || fire == null) return; float wood = 0f, water = 0f, heat = 0f, charred = 0f, black = 0f, had = it.state.wood; var stage = CampStage.Cold; int n = 0, ash = 0; Quaternion q = b.transform.rotation; Vector3 up = Back(q) * Vector3.up; bool told = false;
        for (int i = 0; i < Parts(it); i++)
        {
            if (!fire.Get(it.id, i, out var f)) continue; n++; if (it.along != null) { ref var s = ref it.along[i]; s.wood = f.wood; s.water = f.water; s.heat = f.heat; s.charred = f.charred; } else if (it.skin != null)
            {
                black += f.charred * Share(it, i); if (f.heats != Vector4.zero) { told = true; it.skin.Tell(From(it, i), From(it, i + 1), f.heats, f.chars, f.heat, f.stage == CampStage.Flaming, Mathf.Max(0f, b.had[i] - f.wood), Back(q) * f.hotSide, up); b.had[i] = f.wood; }
            }
            wood += f.wood; water += f.water * f.wood; heat = Mathf.Max(heat, f.heat); charred = Mathf.Max(charred, f.charred); if (f.stage == CampStage.Ash) ash++; else if (Rank(f.stage) > Rank(stage)) stage = f.stage;
        }
        if (n == 0) return; it.state.wood = wood; it.state.water = wood > 1e-5f ? water / wood : 0f; it.state.heat = heat; it.state.charred = charred; if (it.along != null) { it.Weather(up); it.Gather(); } else if (it.skin != null) { if (told) it.skin.Eat(1f - wood / Mathf.Max(it.woodAtFirst, 1e-5f), heat); else it.skin.Spread(1f - wood / Mathf.Max(it.woodAtFirst, 1e-5f), black, heat, stage == CampStage.Flaming, up); it.Follow(); } if (it.skin != null && heat > 60f) b.Stale();
        b.stage = ash == n ? CampStage.Ash : stage; if (had > wood) Ashes(b, had - wood);
    }
    // It falls from where the wood burns: each time from one piece, from the hot ones most often, a little to the side.
    void Ashes(ItemBody b, float lost)
    {
        Item it = b.item; uint k = _fall++; Vector3 at = b.transform.position; float deg = it.state.heat;
        if (it.skin != null)
        {
            var s = it.skin; float all = 0f; for (int i = 0; i < s.n; i++) all += Hot(i); float u = ItemMath.Hash01(k, 3u) * all; int j = 0; while (j < s.n - 1 && (u -= Hot(j)) > 0f) j++; at += b.transform.rotation * s.Middle(j); deg = Mathf.Min(deg, s.heat[j]);
            float Hot(int i) => Mathf.Max(s.heat[i] - 350f, 0f) + 0.01f;
        }
        at += new Vector3(0.1f * (ItemMath.Hash01(k, 5u) - 0.5f), 0f, 0.1f * (ItemMath.Hash01(k, 7u) - 0.5f)); _ash.Add(at, lost, lost * AshTile.Falls(1f - it.state.wood / Mathf.Max(it.woodAtFirst, 1e-5f)), deg, b.air);
    }
    public void ClearAsh() => _ash.Close();       // it begins anew with the next that falls
    uint _fall;
    readonly AshBeds _ash = new AshBeds();
    static Quaternion Back(Quaternion q) => new Quaternion(-q.x, -q.y, -q.z, q.w);

    // How much heat of the other wood reaches piece i of this one, and from where: near things and things below count most.
    void Feel(ItemBody b, int i)
    {
        var k = b.item.skin; Quaternion q = b.transform.rotation; Vector3 p = b.transform.position + q * k.Middle(i), sum = Vector3.zero; float all = 0f;
        foreach (var o in bodies)
        {
            Item it = o.item; if (o == b || !o.inFire || !it.Burns || it.state.heat < 380f) continue; Vector3 at = o.transform.position; float far = 0.5f * it.length + 0.4f; if ((at - p).sqrMagnitude > far * far) continue; Quaternion t = o.transform.rotation;
            for (int j = 0; j < it.chain.Length; j++)
            {
                var c = it.Part(j, at, t); k.Warm(i, p, c.a, c.b, c.Radius, it.along != null ? it.along[j].heat : it.skin != null ? it.skin.Gives(j, it.state.heat) : it.state.heat, ref all, ref sum);
            }
        }
        k.Warmed(i, all, sum, Back(q));
    }
    // Does its middle hang, or do its ends? By the air under them.
    void Hang(ItemBody b)
    {
        var k = b.item.skin; Vector3 at = b.transform.position; Quaternion q = b.transform.rotation; float mid = Air(0.5f), ends = 0.5f * (Air(0f) + Air(1f)); k.sag = Mathf.Lerp(k.sag, Mathf.Clamp((mid - ends) / 0.04f, -1f, 1f), 0.25f); k.down = Vector3.Lerp(k.down, Back(q) * Vector3.down, 0.25f);
        float Air(float t)
        {
            int i = Mathf.RoundToInt(t * k.n); float r = k.RadiusNow(Mathf.Min(i, k.n - 1)); int n = Physics.RaycastNonAlloc(at + q * (Vector3)k.now[i], Vector3.down, s_hits, 0.12f + r, ~0, QueryTriggerInteraction.Ignore); float g = 0.12f; for (int j = 0; j < n; j++) if (s_hits[j].rigidbody != b.rb) g = Mathf.Min(g, Mathf.Max(0f, s_hits[j].distance - r)); return g;
        }
    }
    // Two of one, at the point `at` of its skin. Each stays where it was, so nothing jumps.
    void Break(ItemBody b, int at)
    {
        Vector3 p = b.transform.position, y = b.transform.rotation * Vector3.up, v = b.rb.isKinematic ? Vector3.zero : b.rb.linearVelocity; Quaternion q = b.transform.rotation; var air = b.air; Item it = Lift(b), o = it.BreakOff(at, out float lo, out float mid, out float hi, out float s0, out float s1);
        if (it.mesh != null) { o.mesh = Instantiate(it.mesh); o.ownsMesh = true; ItemMeshes.Shorten(o, mid, hi, s1); ItemMeshes.Shorten(it, lo, mid, s0); }
        foreach (var part in new[] { (it, s0), (o, s1) }) { var n = Spawn(part.Item1, p + y * part.Item2, q); n.air = air; n.rb.maxDepenetrationVelocity = 0.2f; n.rb.linearVelocity = v; }
    }

    static int Rank(CampStage s) => s == CampStage.Flaming ? 3 : s == CampStage.Embers ? 2 : s == CampStage.Smoking ? 1 : 0;

    void Update()
    {
        using var clocked = BlastClock.Of("ItemWorld.Update");
        if (fire is PracticeFire stand) stand.Step(Time.deltaTime);
        bool move = Time.time >= _moveAt; if (move) _moveAt = Time.time + 0.1f;
        if (move) foreach (var b in bodies)
        {
            if (!b.moved) continue; b.moved = false; if (!b.inFire) { IntoFire(b); continue; } Vector3 at = b.transform.position; if (fire == null) continue; if (!fire.Has(at)) { OutOfFire(b); continue; }
            if (!b.item.Burns) fire.PutStone(b.item.id, at, b.item.half, b.transform.rotation); else for (int i = 0; i < Parts(b.item); i++) { var c = Shape(b, i); fire.Move(b.item.id, i, c.a, c.b); }
        }
        if (fire != null && Time.time >= _feelAt) { _feelAt = Time.time + 0.2f; fire.Feel(); }
        // each item about five times a second
        int todo = Mathf.CeilToInt(bodies.Count * Mathf.Min(5f * Time.deltaTime, 1f)); float wet = 0f; if (Time.time >= _wetAt) { _wetAt = Time.time + 1f; if (fire != null && bodies.Count > 0) wet = fire.Air(bodies[0].transform.position).rain; }
        for (int k = 0; k < todo && bodies.Count > 0; k++)
        {
            _poll = (_poll + 1) % bodies.Count; var b = bodies[_poll]; if (b.transform.position.y < -4000f) { Remove(b); continue; }
            if (b.inFire && b.item.Burns)
            {
                if (b.item.kind == ItemKind.Stick && b.item.along == null && b.item.state.heat < 70f) Divide(b);
                b.air = b.item.state.heat > 300f ? fire.Air(b.transform.position).wind : Vector3.zero; Read(b); if (b.stage == CampStage.Ash || b.item.Left < 0.03f) { Remove(b); continue; }
                if (b.item.skin != null && b.item.state.heat > 120f) { var k0 = b.item.skin; b.turn = (b.turn + 1) % k0.n; if (!k0.told) { Feel(b, b.turn); Feel(b, (b.turn + (k0.n >> 1)) % k0.n); } if (b.turn == 0 && b.item.Left < 0.75f) Hang(b); int weak = k0.Weakest(out _); if (weak > 0) { Break(b, weak); continue; } }
                if (b.Slim()) Wake(b.transform.position, 0.5f * b.item.length + 0.4f); if (b.stands && b.item.Left < 0.45f) b.Stand(false);
            }
            else if (b.item.state.heat > 16f && b.item.wick == null) { if (b.item.along == null) { b.item.state.heat = Mathf.Lerp(b.item.state.heat, 15f, 0.02f); if (b.item.skin != null) { for (int i = 0; i < b.item.skin.n; i++) b.item.skin.heat[i] = Mathf.Lerp(b.item.skin.heat[i], 15f, 0.02f); b.item.Follow(); b.Stale(); } } else { for (int i = 0; i < b.item.along.Length; i++) b.item.along[i].heat = Mathf.Lerp(b.item.along[i].heat, 15f, 0.02f); b.item.Weather(Vector3.zero); b.item.Gather(); b.Stale(); } }
            if (fire != null && !b.inFire && b.item.Burns && b.item.state.heat < 330f && Catch(b, wet)) continue;
            if (drying && fire != null && b.item.Burns && b.item.state.heat < 95f && b.item.state.water > 0.1f) Dry(b);
            if (b.item.Soft) Settle(b);
        }
        if (wet > 0f) foreach (var b in bodies) if (!b.inFire && b.item.Burns) b.item.state.water = Mathf.Min(b.item.state.water + wet * 0.004f * Mathf.Sqrt(b.item.Fineness), 0.9f);
        foreach (var b in bodies) b.Show(b == looked ? 1f : 0f); _ash.Draw(Time.deltaTime);
    }
    [System.NonSerialized] public ItemBody looked;

    static readonly RaycastHit[] s_hits = new RaycastHit[16];
    // Grass and twigs weigh nothing: no physics, they sink onto what is under them when it goes.
    static void Settle(ItemBody b)
    {
        Vector3 p = b.transform.position; float low = b.item.kind == ItemKind.Twigs ? b.item.radius : b.item.half.y; int n = Physics.RaycastNonAlloc(p + Vector3.up * 0.02f, Vector3.down, s_hits, 3f, ~0, QueryTriggerInteraction.Ignore); float best = 1e9f;
        for (int i = 0; i < n; i++) { var o = Of(s_hits[i].collider); if (o != b && s_hits[i].distance < best) best = s_hits[i].distance; }
        float gap = best - 0.02f - low; if (best < 1e8f && gap > 0.02f) { b.rb.MovePosition(p + Vector3.down * Mathf.Min(gap, 0.15f)); b.moved = true; }
    }

    // A pile that hardly moves is put to sleep: PhysX lets capsules creep.
    void FixedUpdate()
    {
        float dt = Time.fixedDeltaTime;
        foreach (var b in bodies)
        {
            var rb = b.rb; if (rb.isKinematic || rb.IsSleeping()) continue; b.moved = true;
            if (rb.linearVelocity.sqrMagnitude < 0.06f * 0.06f && rb.angularVelocity.sqrMagnitude < 0.15f * 0.15f) { b.quiet += dt; if (b.quiet > 0.6f) { b.quiet = 0f; rb.Sleep(); } } else b.quiet = 0f;
        }
    }
}

using System.Collections.Generic;
using UnityEngine;

// What a swung thing is good for. Item.origin of a tool; stones and sticks have none.
public sealed class Tool
{
    public string name; public float wood = 1f, stone = 1f;             // how sharp it is: the same blow on a smaller spot
    public static Tool Of(Item i) => i != null ? i.origin as Tool : null;

    public static Item StoneAxe() { var s = new ToolShape(); s.Axe(0.72f); return Make(s, "stone axe", 0.72f, 1.9f, 0.018f, new Vector3(0f, 0.275f, -0.03f), new Vector3(0f, 0.275f, 0.10f), 0.032f, new Tool { wood = 3f, stone = 1.3f }); }
    public static Item Sledge() { var s = new ToolShape(); s.Sledge(0.92f); return Make(s, "sledgehammer", 0.92f, 6f, 0.019f, new Vector3(0f, 0.405f, -0.05f), new Vector3(0f, 0.405f, 0.05f), 0.037f, new Tool { wood = 1.2f, stone = 2.2f }); }
    static Item Make(ToolShape s, string name, float length, float mass, float r, Vector3 a, Vector3 b, float head, Tool t)
    {
        t.name = name; return new Item { kind = ItemKind.Stick, name = name, length = length, radius = r, half = new Vector3(0.04f, 0.5f * length, 0.1f), stoneMass = mass, state = new ItemState { heat = 15f }, mesh = s.Mesh(name), ownsMesh = true, origin = t, chain = new[] { new ItemCapsule(new Vector3(0f, -0.5f * length + r, 0f), new Vector3(0f, 0.5f * length - r, 0f), r, r), new ItemCapsule(a, b, head, 0.8f * head) } };
    }
    // For BreakWorld.Sharp.
    public static float Sharp(Item i, BreakMaterial on) { var t = Of(i); if (t == null) return i != null && i.kind == ItemKind.Flint ? 2f : 1f; return on != null && on.stuff.Grain ? t.wood : t.stone; }
}

// Tools and charges on the number keys, for SmashLab. The same key again: empty hands.
public sealed class SmashTools
{
    public readonly Explosive[] kinds; public float own = 5f;           // own: sticks, the slider
    readonly Hands _hands; readonly Camera _cam; readonly Dictionary<int, Item> _tools = new Dictionary<int, Item>(); readonly HashSet<ItemBody> _seen = new HashSet<ItemBody>(); readonly List<Explosive> _made = new List<Explosive>(); int _dropped = -9;
    public const string Keys = "1 stone, 2 stone axe, 3 sledgehammer\n4 5 6 dynamite: 1, 3, 10 sticks   7 powder keg   8 crate (100)\n9 lays 1, 10 and 100 side by side   0 a charge of your strength\nT a bottle: right mouse throws it"; public float force = 1f;

    public SmashTools(Hands hands, Camera cam, Explosive[] assets)
    {
        _hands = hands; _cam = cam; hands.keys.firstSlot = KeyCode.Joystick8Button0;      // the numbers are ours here
        kinds = new Explosive[Explosive.Names.Length]; for (int i = 0; i < kinds.Length; i++) { foreach (var a in assets) if (a != null && a.name == Explosive.Names[i]) kinds[i] = a; if (kinds[i] == null) { kinds[i] = Explosive.Make(Explosive.Names[i]); _made.Add(kinds[i]); } } BreakWorld.Sharp = Tool.Sharp;
    }
    public void Close()
    {
        if (BreakWorld.Sharp == Tool.Sharp) BreakWorld.Sharp = null; if (_hands != null) _hands.keys.firstSlot = KeyCode.Alpha1; foreach (var t in _tools.Values) if (!InBag(t) && Lying(t) == null) ItemWorld.Discard(t); _tools.Clear(); foreach (var e in _made) if (e != null) Object.Destroy(e); _made.Clear();
    }

    static bool Mine(Item i) => i != null && (i.origin is Tool || i.origin is Charge || i.wick != null || i.name == kStone); const string kStone = "hammer stone";
    bool InBag(Item i) { if (_hands == null) return false; if (_hands.bag.Arms == i) return true; for (int k = 0; k < Bag.Slots; k++) if (_hands.bag.Top(k) == i) return true; return false; }
    static ItemBody Lying(Item i) { if (ItemWorld.Instance != null) foreach (var b in ItemWorld.Instance.bodies) if (b != null && b.item == i) return b; return null; }

    // Puts away what is in the hand if it came from here. Charges go for good.
    void Away() { var it = _hands.bag.InHand; if (!Mine(it) || it.wick != null) { _hands.bag.Select(-1); return; } _hands.bag.Release(); _hands.bag.Select(-1); if (it.origin is Charge) ItemWorld.Discard(it); }
    void Hold(Item it)
    {
        if (_hands.bag.Arms != null) { _hands.Say("your arms are full"); if (!InBag(it) && it.origin is Charge) ItemWorld.Discard(it); return; } var b = Lying(it); if (b != null) ItemWorld.Instance.Lift(b);
        if (!InBag(it)) { string why = _hands.bag.Take(it); if (why != null) { _hands.Say(why); if (it.origin is Charge) ItemWorld.Discard(it); return; } }
        for (int k = 0; k < Bag.Slots; k++) if (_hands.bag.Top(k) == it && _hands.bag.Selected != k) _hands.bag.Select(k);
    }
    void Swap(int key)
    {
        if (!_hands.Busy) { _hands.Say("stand on the ground (F) and click into the picture first"); return; } var was = _hands.bag.InHand; bool same = false; if (key == 11) same = was != null && was.wick != null; else if (key <= 3) same = was != null && _tools.TryGetValue(key, out var t0) && t0 == was; else { var c = Charge.Of(was); same = c != null && (key == 10 ? Mathf.Abs(c.kind.sticks - own) < 0.02f * own && System.Array.IndexOf(kinds, c.kind) < 0 : key - 4 < kinds.Length && c.kind == kinds[key - 4]); }
        Away(); if (same) return;
        if (key == 11) { Item had = null; for (int i = 0; i < Bag.Slots; i++) { var o = _hands.bag.Top(i); if (o != null && o.wick != null) had = o; } Hold(had ?? Item.GlassBottle(_bottles++)); } else if (key <= 3) { if (!_tools.TryGetValue(key, out var t) || t.mesh == null) { if (key == 1) { t = Item.Stone(new Vector3(0.068f, 0.05f, 0.058f), 17u); t.name = kStone; } else t = key == 2 ? Tool.StoneAxe() : Tool.Sledge(); _tools[key] = t; } Hold(t); }
        else Hold((key == 10 ? Own() : kinds[key - 4]).Thing());
    }
    uint _bottles = 1;
    Explosive Own() { foreach (var e in _made) if (System.Array.IndexOf(kinds, e) < 0 && Mathf.Abs(e.sticks - own) < 0.005f * own) return e; var n = Explosive.Of(own); _made.Add(n); return n; }

    public void Update(bool keys)
    {
        if (Input.GetKeyUp(_hands.keys.drop)) _dropped = Time.frameCount;
        if (keys) { for (int i = 1; i <= 8; i++) if (Input.GetKeyDown(KeyCode.Alpha0 + i)) Swap(i); if (Input.GetKeyDown(KeyCode.Alpha0)) Swap(10); if (Input.GetKeyDown(KeyCode.Alpha9)) Row(); if (Input.GetKeyDown(KeyCode.T)) Swap(11); }
        // a charge that left the hand: its fuse burns, unless it was only dropped (G)
        var w = ItemWorld.Instance; if (w == null) return; _seen.RemoveWhere(b => b == null); if (!BottleBreak.Full) foreach (var b in w.bodies) if (b != null && b.item.wick != null) { var l = b.transform.Find("liquid"); if (l != null && l.gameObject.activeSelf) l.gameObject.SetActive(false); } for (int i = 0; i < w.bodies.Count; i++) { var b = w.bodies[i]; if (b == null || Charge.Of(b.item) == null || !_seen.Add(b) || b.TryGetComponent<Dynamite>(out _)) continue; bool lit = Time.frameCount - _dropped > 2; Dynamite.On(b, lit); if (lit) _hands.Say($"{b.item.name}: {Charge.Of(b.item).kind.fuse:0} s", 2f); }
    }
    // Right mouse with a charge or a bottle in the hand: a charge is lit and thrown. False: there is none.
    public bool Throw()
    {
        var it = _hands.bag.InHand; bool glass = it != null && it.wick != null; if (Charge.Of(it) == null && !glass || !_hands.Busy) return false; _hands.bag.Release(); Vector3 f = _cam.transform.forward, at = _cam.transform.position; float r = it.radius + 0.05f, far = 0.45f + r; if (Physics.SphereCast(at, 0.8f * r, f, out var h, far, ~0, QueryTriggerInteraction.Ignore)) far = Mathf.Max(0.05f, h.distance);
        var b = ItemWorld.Instance.Spawn(it, at + f * far, Quaternion.Euler(0f, _cam.transform.eulerAngles.y, 0f)); b.rb.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic; float v = glass ? Bottle.Throw * Mathf.Sqrt(force) : Mathf.Clamp(16f / (1f + 0.25f * it.Mass), 1.6f, 14f); b.rb.linearVelocity = f * v + Vector3.up * (0.12f * v); b.rb.angularVelocity = glass ? _cam.transform.right * Random.Range(4f, 12f) : Random.insideUnitSphere * Mathf.Min(6f, 6f / it.Mass); return true;
    }

    // 1, 10 and 100 sticks beside each other, far enough apart to compare, all with the same fuse.
    public void Row()
    {
        Vector3 f = _cam.transform.forward; f.y = 0f; f = f.sqrMagnitude > 1e-4f ? f.normalized : Vector3.forward; Vector3 side = new Vector3(f.z, 0f, -f.x), mid = Physics.Raycast(_cam.transform.position, _cam.transform.forward, out var h, 60f, ~0, QueryTriggerInteraction.Ignore) ? h.point : _cam.transform.position + f * 20f; float[] many = { 1f, 10f, 100f }, x = { -13f, -5f, 13f }; float was = own;
        for (int i = 0; i < 3; i++) { own = many[i]; Vector3 p = mid + side * x[i]; p.y = _cam.transform.position.y + 20f; if (!Physics.Raycast(p, Vector3.down, out var g, 80f, ~0, QueryTriggerInteraction.Ignore)) continue; var d = Dynamite.Lay(Own(), g.point, Mathf.Atan2(f.x, f.z) * Mathf.Rad2Deg, true); if (d != null) { d.left = 8f; _seen.Add(d.GetComponent<ItemBody>()); } } own = was; _hands.Say("1, 10 and 100 sticks: 8 s. Go back!", 4f);
    }
}

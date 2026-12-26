using System.Collections.Generic;
using UnityEngine;

// Broken wood (WoodWorld) becomes items: look at a lying piece, take or chop it. And the camp's things are solid to falling branches.
public sealed class WoodLink : IItemSource, ISwingTarget
{
    readonly WoodWorld _wood; readonly ItemWorld _items;
    public WoodLink(WoodWorld wood, ItemWorld items) { _wood = wood; _items = items; items.sources.Add(this); items.cutter = Cut; items.targets.Add(this); ItemHits.Happened += Hit; }
    public void Close() { _items.targets.Remove(this); ItemHits.Happened -= Hit; }

    // A swung stick or stone against a tree.
    public bool Meets(Vector3 a, Vector3 b, float radius, out ItemHit hit)
    {
        hit = default; if (!_wood.Sweep(a, b, radius, out int tree, out int rod, out Vector3 point, out Vector3 normal)) return false;
        hit.point = point; hit.normal = normal; hit.source = this; hit.tree = tree; hit.rod = rod; return true;
    }
    void Hit(ItemHit h) { if (h.source == this) _wood.Strike(h.tree, h.point, h.way * h.impulse); }

    public bool Aim(in Ray ray, float reach, out Pick pick)
    {
        pick = default; if (!_wood.Aim(ray, reach, out int tree, out int piece, out Vector3 point) || !_wood.Peek(tree, piece, out float length, out float radius, out float mass)) return false;
        var kind = Item.WoodKindOf(length, radius); pick = new Pick { a = tree, b = piece, point = point, distance = (point - ray.origin).magnitude, name = piece == 0 ? "trunk" : kind == ItemKind.Log ? "log" : "stick", kind = kind, mass = mass, small = kind == ItemKind.Stick && length <= 1.05f && mass <= 8f }; return true;
    }
    public Item Take(in Pick pick) { if (!_wood.Take(pick.a, pick.b, 60f, out var p)) return null; Twigs(p); return From(p); }
    public bool Chop(in Pick pick) => _wood.Chop(pick.a, pick.b, pick.point);

    // The thin twigs come off when a branch is taken: a bundle of them stays where it lay.
    void Twigs(in WoodPiece p)
    {
        if (p.length < 0.8f || p.radius > 0.07f) return; Vector3 at = p.chain[p.chain.Count - 1].b; at.y = p.chain[0].a.y + 0.1f; for (int i = 0; i < (p.length > 1.6f ? 2 : 1); i++) _items.Spawn(Bundle(p, i), at + new Vector3(0.18f * i, 0f, 0.1f * i), ItemMath.Along(ItemMath.Ahead(70f * i + p.piece * 40f), 0f, 0f));
    }

    static Item Bundle(in WoodPiece p, int i) { var t = Item.TwigBundle(Mathf.Min(p.moisture, 0.5f), (uint)(p.tree * 31 + p.piece + i)); t.bark = p.kind.density < 900f ? WoodBark.Pine : WoodBark.Oak; return t; }

    public static Item From(in WoodPiece p)
    {
        var into = p.place.inverse; int n = p.chain.Count; var c = new List<ItemCapsule>(n);
        for (int i = 0; i < n; i++)
        {
            var w = p.chain[i]; var one = new ItemCapsule(into.MultiplyPoint3x4(w.a), into.MultiplyPoint3x4(w.b), w.ra, w.rb);
            // short rods in line become one collider
            if (c.Count > 0) { var last = c[c.Count - 1]; Vector3 v = one.b - last.a; float bend = v.sqrMagnitude > 1e-8f ? Vector3.Cross(one.a - last.a, v.normalized).magnitude : 0f; if (bend < 0.25f * last.ra + 0.004f && v.magnitude < 1f) { last.b = one.b; last.rb = one.rb; c[c.Count - 1] = last; continue; } }
            c.Add(one);
        }
        // round ends stay inside the sawn ones
        var e = c[0]; Vector3 d = e.b - e.a; if (d.magnitude > 2f * e.ra) { e.a += d.normalized * (0.9f * e.ra); c[0] = e; } e = c[c.Count - 1]; d = e.b - e.a; if (d.magnitude > 2f * e.rb) { e.b -= d.normalized * (0.9f * e.rb); c[c.Count - 1] = e; }
        var chain = c.ToArray(); var it = new Item { kind = Item.WoodKindOf(p.length, p.radius), length = p.length, radius = p.radius, half = new Vector3(p.radius, 0.5f * p.length, p.radius), chain = chain, roll = ItemMeshes.RollOf(chain), mesh = p.mesh, bark = p.kind.density < 900f ? WoodBark.Pine : WoodBark.Oak, sap = p.moisture, ownsMesh = true, seed = (uint)(p.tree * 977 + p.piece), origin = p };
        ItemMeshes.GiveBark(p.mesh, c); it.name = it.kind == ItemKind.Log ? "log" : "stick"; float dry = p.mass / (1f + p.moisture); it.woodAtFirst = dry; it.state = new ItemState { wood = dry, water = p.moisture, heat = 15f, charred = Mathf.Clamp01(p.burnt * 3f), dead = p.dead }; return it;
    }
    static (Item, Item, float, float)? Cut(Item it, float along)
    {
        if (!(it.origin is WoodPiece p) || it.length < 0.36f) return null; float at = Mathf.Clamp(along + 0.5f * it.length, 0.18f, it.length - 0.18f); if (!WoodMeshes.Cut(p, at, out var a, out var b)) return null;
        Item low = Half(it, a, it.length, out float s0), high = Half(it, b, it.length, out float s1); return (low, high, s0, s1);
        Item Half(Item was, in WoodPiece q, float whole, out float shift) { var h = From(q); float share = q.mass / Mathf.Max(p.mass, 1e-4f); h.woodAtFirst = was.woodAtFirst * share; h.state = was.state; h.state.wood *= share; h.tint = was.tint; h.sap = was.sap; shift = p.place.inverse.MultiplyPoint3x4(q.place.GetColumn(3)).y; return h; }
    }

    // What falling wood lands on: once a frame, only while something moves.
    readonly List<ItemCapsule> _still = new List<ItemCapsule>();
    public void AddStill(Vector3 at, Vector3 half) { float r = Mathf.Min(half.y, Mathf.Min(half.x, half.z)); Vector3 d = (half.x > half.z ? Vector3.right : Vector3.forward) * (Mathf.Max(half.x, half.z) - r); _still.Add(new ItemCapsule(at - d, at + d, r, r)); }
    public void Step()
    {
        var to = _wood.things; to.Clear(); if (_wood.Awake() == 0) return; foreach (var c in _still) to.Add(One(c));
        foreach (var b in _items.bodies) if (!b.item.Soft) { Vector3 at = b.transform.position; Quaternion q = b.transform.rotation; for (int i = 0; i < b.item.chain.Length; i++) to.Add(One(b.item.Part(i, at, q))); }
    }
    static WoodCapsule One(in ItemCapsule c) => new WoodCapsule { a = c.a, b = c.b, ra = c.ra, rb = c.rb, tree = -1, rod = -1 };
}

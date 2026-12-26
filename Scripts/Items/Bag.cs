using System.Collections.Generic;
using UnityEngine;

// What one person carries: small things in the slots of a bag, or one big thing in both arms. Plain data; Hands uses it.
public sealed class Bag
{
    public const int Slots = 8;
    public float limit = 40f;                                       // kg the bag holds
    public float armsLimit = 60f;                                   // kg one can lift at all
    readonly List<Item>[] _slots = new List<Item>[Slots];
    public Item Arms { get; private set; }
    public int Selected { get; private set; } = -1;                 // -1: empty hands
    public int Version { get; private set; }                        // goes up with every change

    public Bag() { for (int i = 0; i < Slots; i++) _slots[i] = new List<Item>(); }
    public int Count(int slot) => _slots[slot].Count;
    public Item Top(int slot) => slot >= 0 && _slots[slot].Count > 0 ? _slots[slot][_slots[slot].Count - 1] : null;
    public Item InHand => Arms ?? Top(Selected);
    public bool Empty { get { if (Arms != null) return false; foreach (var s in _slots) if (s.Count > 0) return false; return true; } }
    public float Mass { get { float m = 0f; foreach (var s in _slots) foreach (var i in s) m += i.Mass; return m; } }

    public static int Most(ItemKind k) => k == ItemKind.Tinder ? 10 : k == ItemKind.Twigs ? 6 : k == ItemKind.Stick || k == ItemKind.Stone ? 4 : k == ItemKind.Bottle ? 3 : k == ItemKind.Flint ? 1 : 0;
    public static bool ForBag(Item i) => i.kind != ItemKind.Log && i.length <= 1.05f && i.Mass <= 8f;

    // null: it was taken. Otherwise why not, for the player to read.
    public string Take(Item i)
    {
        string why = Room(i.kind, i.Mass, ForBag(i), i.Hot, i.name); if (why != null) return why; Version++;
        if (!ForBag(i)) { Arms = i; return null; }
        int s = SlotFor(i.kind, i.name); _slots[s].Insert(s == Selected && _slots[s].Count > 0 ? _slots[s].Count - 1 : _slots[s].Count, i);      // the hand keeps what it holds
        if (Selected < 0) Selected = s; return null;
    }
    // The same question before the thing exists.
    public string Room(ItemKind kind, float mass, bool small, bool hot, string name = null)
    {
        if (hot) return "too hot to touch";
        if (Arms != null) return "your arms are full";
        if (!small) return mass > armsLimit ? "too heavy: chop it" : null;
        if (Mass + mass > limit) return "the bag is too heavy";
        return SlotFor(kind, name) < 0 ? "no room in the bag" : null;
    }
    // The slot that already holds such things, or -1: there it would go under what lies on top.
    public int SlotOf(Item i) { for (int s = 0; s < Slots; s++) if (_slots[s].Count > 0 && Same(_slots[s][0], i.kind, i.name)) return s; return -1; }
    int SlotFor(ItemKind k, string name)
    {
        for (int i = 0; i < Slots; i++) if (_slots[i].Count > 0 && Same(_slots[i][0], k, name) && _slots[i].Count < Most(k)) return i;
        for (int i = 0; i < Slots; i++) if (_slots[i].Count == 0) return i;
        return -1;
    }
    // A knife does not lie among the hammer stones: stones share a slot only with their own name.
    static bool Same(Item a, ItemKind k, string name) => a.kind == k && (k != ItemKind.Stone || name == null || a.name == name);
    // Lets go of what is in the hand. A slot that runs out goes on with the next one of the same kind.
    public Item Release()
    {
        Item i = InHand; if (i == null) return null; Version++;
        if (Arms != null) { Arms = null; return i; }
        var s = _slots[Selected]; s.RemoveAt(s.Count - 1); if (s.Count > 0) return i;
        Selected = -1; for (int k = 0; k < Slots; k++) if (_slots[k].Count > 0 && Same(_slots[k][0], i.kind, i.name)) { Selected = k; break; }
        return i;
    }
    // All that `goes` out of the bag and the arms, into `to`. A hand that held such a thing is empty then.
    public void TakeOut(System.Predicate<Item> goes, List<Item> to)
    {
        Version++; if (Arms != null && goes(Arms)) { to.Add(Arms); Arms = null; } var held = Top(Selected);
        foreach (var s in _slots) for (int i = s.Count - 1; i >= 0; i--) if (goes(s[i])) { to.Add(s[i]); s.RemoveAt(i); } if (Top(Selected) != held) Selected = -1;
    }
    // What is in the hand burnt away.
    public void Changed() => Version++;
    // The same slot again: empty hands.
    public void Select(int slot) { if (Arms != null || slot >= Slots) return; Selected = slot < 0 || slot == Selected || _slots[slot].Count == 0 ? -1 : slot; Version++; }
    // The wheel: next slot with something in it, by way of empty hands.
    public void Step(int by)
    {
        if (Arms != null || by == 0) return; int n = Slots + 1, at = Selected + 1;
        for (int k = 0; k < n; k++) { at = (at + (by > 0 ? 1 : n - 1)) % n; if (at == 0 || _slots[at - 1].Count > 0) break; }
        Selected = at - 1; Version++;
    }
    // Share of the usual speed on foot.
    public float Pace => Arms != null ? Mathf.Lerp(0.85f, 0.45f, Mathf.InverseLerp(5f, armsLimit, Arms.Mass)) : Mathf.Lerp(1f, 0.75f, Mathf.InverseLerp(8f, limit, Mass));
}

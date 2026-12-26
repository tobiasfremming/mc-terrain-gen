using System;
using System.Collections.Generic;
using UnityEngine;

// Trees (Scripts/Wood) and blows, blasts: they have their own way of breaking, this only tells it what comes. Blasts push the trunk and limbs; a strong one close by takes the tree down; an axe takes it down after enough blows.
public sealed class BreakTrees
{
    readonly WoodWorld _wood; readonly List<int> _trees = new List<int>(); readonly Dictionary<int, float> _cut = new Dictionary<int, float>(); public Action<string> say; public float force = 1f;
    // Tears a trunk apart by a blast: world, tree, the charge, away from it, how many times what it takes. Null, or false: it is felled as by an axe.
    public static Func<WoodWorld, int, Vector3, Vector3, float, bool> Torn;
    public BreakTrees(WoodWorld wood) { _wood = wood; Explosion.Happened += Blown; ItemHits.Happened += Struck; }
    public void Close() { Explosion.Happened -= Blown; ItemHits.Happened -= Struck; }
    public void Add(int tree) => _trees.Add(tree);
    public void Clear() { _trees.Clear(); _cut.Clear(); }

    // Sticks that fell a trunk this thick (m) at this distance from its bark: on it, 1 for 25 cm. A slow charge (heave) shatters less.
    public static float Needs(float across, float gap, float heave) => across * across / (0.25f * 0.25f) * (1f + gap * gap / (0.3f * 0.3f)) * (1f + 2f * heave);
    // J with a sharp axe through a trunk this thick: a full swing of the stone axe counts about 315, so 4 for 20 cm and 14 for 60.
    public static float Chop(float across) => 1200f * Mathf.Pow(Mathf.Max(across, 0.03f) / 0.2f, 1.2f);

    // Its trunk still carries it: not uprooted, not lying, not broken through at the charge or below. Lost limbs, a lost top and a wound do not count.
    public static bool Stands(WoodWorld w, int id, WoodTree t, float y)
    {
        if (w.Uprooted(id) || t.fallen || t.down || t.rods[0].free != 0 || t.rods[0].mass <= 0f) return false;
        foreach (var b in t.breaks) if (!b.wound && b.rod < t.shape.count && t.shape.segments[t.shape.segmentOf[b.rod]].level == 0 && t.PointAt(b.rod, 0f).y < y + 1f) return false; return true;
    }

    void Blown(ExplosionHit e)
    {
        for (int n = 0; n < _trees.Count; n++)
        {
            int id = _trees[n]; _wood.Place(id, out Vector3 foot, out _, out _); Vector3 low = new Vector3(foot.x, Mathf.Clamp(e.point.y, foot.y + 0.4f, foot.y + 4f), foot.z), way = low - e.point; way.y = 0f; float d = way.magnitude; if (d > e.radius) continue; way = d > 0.01f ? way / d : Vector3.right; float p = Explosion.Push(e.energy, Mathf.Max(d, 0.1f)) * (1f + 0.6f * e.heave); if (p < 25f) continue;
            float open = Blast.Open(e.point, low, p, null); _wood.Strike(id, low, way * 0.5f); var t = _wood.Tree(id); if (t == null || t.shape == null) continue; float across = 2f * t.shape.rods[0].radius * t.scale; bool stood = Stands(_wood, id, t, low.y);
            // up the trunk and along the limbs: at most 28 places, the thick ones first (rods go from the root up)
            int all = Mathf.Min(t.count, t.shape.count), step = Mathf.Max(1, all / 28); for (int i = 1; i < all; i += step) { if (!t.Has(i)) continue; Vector3 at = t.ShownAt(i, 0.6f), to = at - e.point; float far = Mathf.Max(to.magnitude, 0.3f), one = Explosion.Push(e.energy, far) * (1f + 0.6f * e.heave) * open * 2f * t.rods[i].radius * t.rods[i].end.magnitude * 1.2f; if (one > 2f) _wood.Strike(id, at, to / far * Mathf.Min(one, 25f * t.rods[i].mass)); }
            float over = e.energy / Explosion.Stick * open / Needs(across, Mathf.Max(0f, d - 0.5f * across), e.heave); if (stood && over >= 1f && !(Torn != null && Torn(_wood, id, e.point, way, over))) _wood.Fell(id, way, 0.03f);
        }
    }
    void Struck(ItemHit h)
    {
        if (!(h.source is WoodLink) || !_trees.Contains(h.tree)) return; var axe = Tool.Of(h.item); if (axe == null || axe.wood < 2f || h.rod < 0) return; var t = _wood.Tree(h.tree); if (t == null || t.breaks.Count > 0 && t.breaks[0].rod == 0 && !t.breaks[0].wound || h.point.y - t.foot.y > 2.2f) return;
        float across = 2f * t.shape.rods[0].radius * t.scale, need = Chop(across); if (t.rods[Mathf.Min(h.rod, t.count - 1)].radius < 0.35f * across) return; _cut.TryGetValue(h.tree, out float had); had += h.energy * force * force * axe.wood; _cut[h.tree] = had; if (had < need) { say?.Invoke($"{Mathf.FloorToInt(100f * had / need)} % through"); return; }
        _cut.Remove(h.tree); Vector3 way = h.way; way.y = 0f; if (_wood.Fell(h.tree, way)) say?.Invoke("it falls!");
    }
}

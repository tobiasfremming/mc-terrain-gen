using UnityEngine;

// The ground is another now (dug, blown out, filled): what lay on it falls or is lifted, a tree loses the roots that stood in the hole, a stump goes down with its ground.
public sealed partial class WoodWorld
{
    const float kMoved = 0.03f;       // m the ground must have changed under a piece before it wakes
    // Share of a tree's root plate whose ground has been taken away
    public float Undercut(int tree) => _stands[tree].cut;
    // m that a far tree which tipped over has gone down since
    public float Sunk(int tree) => _stands[tree].sunk;

    public void Moved(Bounds b)
    {
        for (int i = 0; i < _stands.Count; i++)
        {
            var s = _stands[i]; if (s.gone) continue; float r = WoodRoots.PlateRadius(s.shape, s.scale), far = s.tree != null ? (s.shape.height + 12f) * s.scale : r;
            if (s.foot.x + far < b.min.x || s.foot.x - far > b.max.x || s.foot.z + far < b.min.z || s.foot.z - far > b.max.z) { if (s.tip <= 0f || !Under(s, b)) continue; }
            if (s.tree != null) Lies(s.tree, b); if (s.tip > 0f) { Settle(s); continue; }
            if (s.foot.x + r > b.min.x && s.foot.x - r < b.max.x && s.foot.z + r > b.min.z && s.foot.z - r < b.max.z && s.foot.y + 1f > b.min.y && s.foot.y - 2f - s.sunk < b.max.y) Foot(i, s, r);
        }
    }

    // Pieces and fallen trees at rest whose ground there is not where it was. Those that the new ground covers stay under it.
    void Lies(WoodTree t, Bounds b)
    {
        for (int i = 0; i < t.count; i++)
        {
            int q = t.Root(i); if (t.rods[i].mass <= 0f || t.quiet[q] >= 0f) continue; Vector3 o = t.foot + t.state[i].at, p = t.PointAt(i, 1f), lo = Vector3.Min(o, p), hi = Vector3.Max(o, p); float e = t.rods[i].radius + 0.2f;
            if (hi.x + e < b.min.x || lo.x - e > b.max.x || hi.z + e < b.min.z || lo.z - e > b.max.z || hi.y + e < b.min.y || lo.y - e > b.max.y + 0.5f) continue;
            Vector4 g = t.state[i].ground; Vector3 at = p - t.foot; float was = t.foot.y + (g.w - g.x * at.x - g.z * at.z) / Mathf.Max(g.y, 0.1f), y = ground(p.x, p.z); if (Mathf.Abs(y - was) < kMoved || y > hi.y + e + 0.1f) continue;
            if (t.rods[q].free == 0 && !t.fallen && lo.y - was > t.rods[i].pad + e) continue;       // high in a standing tree
            if (y > was) t.lifts = 3f; t.Rouse(q); t.creaks = 0; t.creak = t.lull = t.calm = 0f;
        }
    }

    // How much of the plate has lost its ground, 0 .. 1, and the way the weight now pulls: to the side of what is gone, m. A slope is not a hole: there the other side rises by as much.
    float Gone(Stand s, float radius, out Vector3 pull)
    {
        const int N = 8; float deep = Mathf.Max(0.42f * radius, 0.25f), all = 0f; pull = Vector3.zero;
        for (int ring = 0; ring < 2; ring++)
        {
            float r = (ring == 0 ? 0.4f : 0.8f) * radius, share = (ring == 0 ? 0.35f : 0.65f) / N;
            for (int k = 0; k < N; k++) { float a = (k + 0.5f * ring) * 2f * Mathf.PI / N; Vector3 d = new Vector3(Mathf.Cos(a) * r, 0f, Mathf.Sin(a) * r); float drop = s.foot.y - ground(s.foot.x + d.x, s.foot.z + d.z); if (drop <= 0f) continue; drop -= Mathf.Max(0f, ground(s.foot.x - d.x, s.foot.z - d.z) - s.foot.y) + 0.08f + 0.1f * r; float g = Mathf.Clamp01(drop / deep) * share; all += g; pull += d * g; }
        }
        pull /= Mathf.Max(1f - all, 0.25f); return all;
    }

    void Foot(int tree, Stand s, float radius)
    {
        var t = s.tree; float drop = s.foot.y - ground(s.foot.x, s.foot.z); if (t != null && (t.rods[0].free != 0 || t.rods[0].mass <= 0f)) { if (t.Stubbed && drop > t.sunk + 0.1f) t.sinks = drop; return; }
        if (t != null && Stump(t)) { if (drop > t.sunk + 0.1f) { t.Rouse(0); t.quiet[0] = 0f; t.sinks = drop; } return; }
        float gone = Gone(s, radius, out Vector3 pull); if (gone < s.cut + 0.02f) return; s.cut = gone; s.pull = pull;
        if (t == null && (Far(s) || (t = Wake(tree)) == null)) { s.danger = CheckStand(s, 1.6f); if (gone > 0.6f) s.uproot = Mathf.Max(s.uproot, 1.5f); if (s.uproot > 1f) { Tip(s, pull); if (s.tip > 0f) Settle(s); } return; }     // the drop comes with the tipping
        t.Rouse(0); t.calm = 0f; t.roots.Cut(gone, pull, Weight(s)); if (gone > (t.fallen ? 0.5f : 0.75f)) { Drop(t, pull); if (t.Stubbed && drop > 0.1f) t.sinks = drop; }
    }

    float Weight(Stand s) => s.shape.mass * s.scale * s.scale * s.scale * -gravity.y;
    // What is left of a tree that broke low: less than a quarter of it stands
    static bool Stump(WoodTree t)
    {
        bool off = false; foreach (var b in t.breaks) if (b.rod < t.shape.count && t.shape.segments[t.shape.segmentOf[b.rod]].level == 0) { if (!b.done) return false; off = true; } if (!off) return false;
        float up = 0f, all = 0f; for (int i = 0; i < t.count; i++) { all += t.rods[i].mass; if (t.Root(i) == 0) up += t.rods[i].mass; } return up - t.roots.mass * (t.roots.moved ? 1f : 0f) < 0.25f * all;
    }

    // Nothing is left to stand on: the whole tree comes loose, its plate with it, falls into the hole and goes over there.
    void Drop(WoodTree t, Vector3 pull)
    {
        ref WoodRod r = ref t.rods[0]; ref WoodState s = ref t.state[0]; pull.y = 0f; if (pull.sqrMagnitude < 1e-4f) { float a = WoodMath.Hash01(t.seed, 77u) * 6.28f; pull = new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a)); } Vector3 axis = Vector3.Cross(Vector3.up, pull.normalized); bool whole = t.count == t.shape.count; foreach (var b in t.breaks) if (b.rod == 0 || b.flat) whole = false;
        if (whole && !t.roots.moved) { t.roots.Begin(t, ref r, ref s, axis, -gravity.y); t.roots.most = Mathf.Max(t.roots.most, WoodRoots.Harm); Tell(new WoodEvent { kind = WoodEventKind.Uproot, tree = t.id, segment = 0, point = t.foot, energy = t.shape.mass * 9.81f, radius = t.roots.radius, green = true }); }
        if (!t.fallen) for (int i = 0; i < t.count; i++) if (t.Root(i) == 0) { t.state[i].spin += axis * 0.25f; t.state[i].speed += Vector3.Cross(axis * 0.25f, t.state[i].at + t.state[i].turn * t.rods[i].com - s.at); }
        t.harmed = t.down = t.fallen = true; foreach (var b in t.breaks) if (b.rod == 0 && !b.done) { b.done = true; b.version++; } t.Loosen(0); t.Sort(); t.Regroup();
    }

    // Far trees that lie: the trunk's end or its foot may have lost its ground
    bool Under(Stand s, Bounds b) { Vector3 p = End(s); return p.x > b.min.x - 1f && p.x < b.max.x + 1f && p.z > b.min.z - 1f && p.z < b.max.z + 1f; }
    static Vector3 End(Stand s) => s.foot + Vector3.Cross(s.tipAxis, Vector3.up) * (s.shape.height * s.scale * 0.8f);
    void Settle(Stand s)
    {
        float reach = s.shape.height * s.scale * 0.8f, drop = Mathf.Max(s.sinks, s.foot.y - ground(s.foot.x, s.foot.z) - 0.1f); if (drop > s.sinks + 0.1f) { s.sinks = drop; s.tipping = true; } Vector3 p = End(s);
        float end = Mathf.PI * 0.5f - Mathf.Atan2(ground(p.x, p.z) - s.foot.y + s.sinks + 0.10f * reach, reach); if (Mathf.Abs(end - s.tipEnd) > 0.01f) { s.tipEnd = end; s.tipping = true; }
    }
}

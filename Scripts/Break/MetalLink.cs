using System.Collections.Generic;
using UnityEngine;

// Iron parts of what BREAK makes (BreakStuff.bends above 0): they bend, dent and tear as all metal does and do not crack. With the first blow such a part gets a MetalThing in its place, and what BREAK
// shows of it is hidden. In a building it stays a part of it: BREAK's sums go on as if it were straight, and tell of every blow and blast here. If BREAK drops it, it falls as a thing of its own.
public static class MetalLink
{
    sealed class Held { public BreakThing of; public BreakPart part; public GameObject hidden; public MetalThing metal; }
    static readonly List<Held> s_held = new List<Held>(); static readonly Collider[] s_near = new Collider[16]; static readonly List<BreakThing> s_free = new List<BreakThing>();

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)] static void Begin() { s_held.Clear(); s_free.Clear(); BreakWorld.Bend = Take; }

    // True: nothing cracks. It may be asked in the middle of a physics step, so a loose thing is only swapped for its metal in the next Update.
    static bool Take(BreakBend b)
    {
        if (b.thing == null || b.part == null) return false; if (b.energy < 2f && !b.blast || s_free.Contains(b.thing)) return true; var h = s_held.Find(x => x.part == b.part && x.metal != null); if (h == null) { if (b.thing.disguise != null || b.thing.loose && b.thing.shown.Count > 1 || !b.thing.shown.TryGetValue(b.part, out var g) || g == null) return true; h = Make(b.thing, b.part, g); if (h == null) return true; }
        if (!b.blast && h.metal.told == Time.frameCount || h.of != null && !h.metal.ofHouse) return true; h.metal.told = Time.frameCount;
        if (b.blast) { Vector3 s = 2f * b.part.half; float area = Mathf.Max(s.x * s.y, 1e-4f), d = Mathf.Max((h.metal.body.worldCenterOfMass - b.at).magnitude, 0.3f); h.metal.Blast(b.at - b.way * d, b.push / area); } else { float E = b.energy, m = E > 0f ? b.push * b.push / (2f * E) : 5f; h.metal.Hit(b.at, b.way, E, 0.03f / Mathf.Sqrt(Mathf.Max(b.sharp, 1f)), Mathf.Clamp(m, 0.1f, 1e4f)); } return true;
    }
    static MetalStuff StuffOf(BreakPart p)
    {
        var s = MetalStuff.WroughtIron; s.density = Mathf.Max(p.stuff.density, 1000f); s.bends = Mathf.Clamp(p.stuff.bends, 0.02f, 1f); s.stiff = Mathf.Max(p.stuff.stiff, 10f); s.yield = Mathf.Max(0.6f * p.stuff.pull, 20f); if (p.material != null) { Color c = p.material.tint.linear; s.tint = c; } return s;
    }
    static Held Make(BreakThing thing, BreakPart part, GameObject g)
    {
        var f = g.GetComponent<MeshFilter>(); if (f == null || f.sharedMesh == null) return null; var stuff = StuffOf(part); Vector3 size = 2f * part.half; bool stands = !thing.loose; Transform t = g.transform, under = stands ? thing.transform : MetalWorld.Ensure().transform; MetalThing m; float mass = Mathf.Max(part.Mass, 0.02f);
        int l = size.x >= size.y && size.x >= size.z ? 0 : size.y >= size.z ? 1 : 2; int o = l == 0 ? 1 : 0, q = 3 - l - o; bool box = part is BreakPlate && f.sharedMesh.vertexCount < 400 && Mathf.Abs(Filled(f.sharedMesh) / Mathf.Max(size.x * size.y * size.z, 1e-9f) - 1f) < 0.12f;
        if (box && size[l] > 5f * Mathf.Max(size[o], size[q]))
        {
            Vector3 along = default, high = default; along[l] = 1f; high[o] = 1f; Quaternion turn = t.rotation * BreakMath.Axes(along, high); float thick = 0.5f * Mathf.Max(size[o], size[q]); System.Func<float, bool> fast = null;
            if (stands) { int n = 0; fast = x => { bool on = Holds(t.position + turn * new Vector3((x - 0.5f) * size[l], 0f, 0f), thick + 0.004f, g); if (on) n++; return on; }; } m = MetalThing.Bar(part.name, stuff, size[l], size[o], size[q], false, 0f, t.position, turn, under, fast);
            if (stands && !m.stands) { m.stands = true; m.body.isKinematic = true; m.bar.fast[0] = m.bar.fast[m.bar.n - 1] = true; }      // nothing found that holds it: its ends do
        }
        else
        {
            var s = new MetalShapes(); float thin = Mathf.Min(size.x, Mathf.Min(size.y, size.z)); if (box && thin < 0.02f) { s.Sheet(size.x, size.y, size.z, Mathf.Max(0.06f, 0.05f * Mathf.Max(size.x, size.y))); if (size.z > thin + 1e-5f) return null; }
            else { var mesh = f.sharedMesh; mesh.GetVertices(s.at); mesh.GetNormals(s.dir); mesh.GetTriangles(s.tri, 0); thin = part is BreakPlate ? size.z : 0.25f * thin; } var cells = new Vector3Int(Cells(size.x), Cells(size.y), Cells(size.z)); m = MetalThing.Sheet(part.name, stuff, s, thin, mass, cells, 0.4f * Mathf.Min(Mathf.Max(size.x, size.y), Mathf.Max(size.y, size.z)), t.position, t.rotation, under, stands);
        }
        if (!stands) { var was = thing.body; if (was != null) { m.body.linearVelocity = was.linearVelocity; m.body.angularVelocity = was.angularVelocity; } Hide(g); s_free.Add(thing); return new Held { of = null, part = part, metal = m }; }
        m.ofHouse = true; Hide(g); var h = new Held { of = thing, part = part, hidden = g, metal = m }; s_held.Add(h); return h;
    }
    static int Cells(float x) => Mathf.Clamp(Mathf.CeilToInt(x / 0.35f), 1, 3);
    static float Filled(Mesh m) { var p = m.vertices; var t = m.triangles; float v = 0f; for (int i = 0; i < t.Length; i += 3) v += Vector3.Dot(p[t[i]], Vector3.Cross(p[t[i + 1]], p[t[i + 2]])) / 6f; return Mathf.Abs(v); }
    // Does another part or the ground hold it at this place?
    static bool Holds(Vector3 at, float r, GameObject own) { int n = Physics.OverlapSphereNonAlloc(at, r, s_near, ~0, QueryTriggerInteraction.Ignore); for (int i = 0; i < n; i++) { var c = s_near[i]; if (c is CharacterController || c.transform.IsChildOf(own.transform)) continue; var b = c.attachedRigidbody; if (b == null || b.isKinematic) return true; } return false; }
    static void Hide(GameObject g) { if (g.TryGetComponent(out MeshRenderer r)) r.enabled = false; foreach (var c in g.GetComponents<Collider>()) c.enabled = false; }

    // Each frame (MetalWorld): BREAK makes the shape of a part anew now and then, and parts break out of their building.
    internal static void Follow()
    {
        for (int i = s_free.Count - 1; i >= 0; i--) { var t = s_free[i]; if (t != null) { if (t.busy) continue; t.dead = true; Object.Destroy(t.gameObject); } s_free.RemoveAt(i); }
        for (int i = s_held.Count - 1; i >= 0; i--)
        {
            var h = s_held[i]; if (h.metal == null) { if (h.of == null) { s_held.RemoveAt(i); continue; } }
            if (h.of != null && !h.of.dead && h.of.shown.TryGetValue(h.part, out var g) && g != null) { if (g != h.hidden) { Hide(g); h.hidden = g; } continue; }
            if (h.of != null && !h.of.dead && h.hidden != null) { BreakPart other = null; foreach (var kv in h.of.shown) if (kv.Value == h.hidden) other = kv.Key; if (other != null) { h.part = other; continue; } }      // cut finer: another part now, the same thing to look at
            // not a part of it any more: BREAK's own piece goes, the metal falls
            BreakThing now = null; var w = BreakWorld.Instance; if (w != null) foreach (var t in w.things) if (t != null && t.loose && t.shown.ContainsKey(h.part)) { now = t; break; } if (now != null && now.busy) { if (now.shown.TryGetValue(h.part, out g) && g != null) Hide(g); continue; }
            Vector3 v = default, s = default; if (now != null) { if (now.body != null) { v = now.body.linearVelocity; s = now.body.angularVelocity; } if (now.shown.Count == 1) { now.dead = true; Object.Destroy(now.gameObject); } else if (now.shown.TryGetValue(h.part, out g) && g != null) Hide(g); } if (h.metal != null) h.metal.Free(v, s); s_held.RemoveAt(i);
        }
    }
}

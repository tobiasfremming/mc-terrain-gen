using System;
using System.Collections.Generic;
using UnityEngine;

// Ready-made things out of parts. A house is no more than a list of parts that touch each other. stuff: where a material comes from (the lab gives its own, tests the usual ones).
public sealed class BreakSets
{
    readonly Action<BreakPartDef, string> _stuff; public BreakSets(Action<BreakPartDef, string> stuff = null) { _stuff = stuff ?? ((d, n) => d.stuff = BreakMaterial.Usual(n, out _, out _)); }
    public BreakPartDef Part(string name, string material, Vector3 at, Vector3 size, Quaternion? turn = null) { var d = new BreakPartDef { name = name, at = at, size = size, turn = turn ?? new Quaternion(0f, 0f, 0f, 1f), seed = (uint)(Mathf.Abs(at.x * 71f + at.z * 131f + at.y * 37f) * 10f) + 1u }; _stuff(d, material); return d; }
    // A beam, post or plank from here to there; high: along `up`.
    public BreakPartDef Bar(string name, string material, Vector3 from, Vector3 to, float high, float wide, Vector3 up) => Part(name, material, 0.5f * (from + to), new Vector3((to - from).magnitude, high, wide), BreakMath.Axes(to - from, up));

    // Three stone walls, an open front on three posts, two front beams that meet on the middle post, rafters, boards with turf on them.
    public List<BreakPartDef> House()
    {
        const float X = 2.5f, Z = 2f, t = 0.32f, H = 2.2f, h = 2.06f; var l = new List<BreakPartDef>(); Vector3 up = Vector3.up; var back = Part("back wall", "StoneWall", new Vector3(0f, 0.5f * H, -Z + 0.5f * t), new Vector3(2f * X, H, t)); back.holes.Add(new Rect(-1.7f, 0f, 0.8f, 0.7f)); back.holes.Add(new Rect(0.9f, 0f, 0.8f, 0.7f)); l.Add(back);
        for (int s = -1; s <= 1; s += 2) { float z0 = -Z + t, z1 = 0.35f; var w = Part(s < 0 ? "left wall" : "right wall", "StoneWall", new Vector3(s * (X - 0.5f * t), 0.5f * h, 0.5f * (z0 + z1)), new Vector3(z1 - z0, h, t), BreakMath.Turn(90f)); if (s > 0) w.holes.Add(new Rect(-0.45f, -0.5f * h, 0.85f, 1.75f)); else w.holes.Add(new Rect(-0.35f, 0f, 0.7f, 0.6f)); l.Add(w); }
        float top = H + 0.16f; for (int i = -1; i <= 1; i++) l.Add(Bar("post", "Timber", new Vector3(2.35f * i, 0f, Z - 0.15f), new Vector3(2.35f * i, top, Z - 0.15f), 0.15f, 0.15f, Vector3.right)); l.Add(Bar("front beam", "Timber", new Vector3(-X - 0.1f, top + 0.07f, Z - 0.15f), new Vector3(0f, top + 0.07f, Z - 0.15f), 0.14f, 0.12f, up)); l.Add(Bar("front beam", "Timber", new Vector3(0f, top + 0.07f, Z - 0.15f), new Vector3(X + 0.1f, top + 0.07f, Z - 0.15f), 0.14f, 0.12f, up));
        float y0 = H + 0.06f, y1 = top + 0.14f + 0.06f, za = -Z + 0.5f * t, zb = Z - 0.15f, k = (y1 - y0) / (zb - za); float Y(float z) => y0 + k * (z - za); Vector3 slope = new Vector3(0f, k, 1f).normalized, n = new Vector3(0f, 1f, -k).normalized; for (int i = 0; i < 4; i++) { float x = -2.35f + 4.7f * i / 3f; l.Add(Bar("rafter", "Timber", new Vector3(x, Y(-Z - 0.2f), -Z - 0.2f), new Vector3(x, Y(Z + 0.25f), Z + 0.25f), 0.15f, 0.1f, up)); }
        for (int i = 0; i < 9; i++) { float z = -Z - 0.2f + 0.245f + i * 0.4945f; var c = new Vector3(0f, Y(z), z) + n * (0.075f + 0.008f); float cut = i % 2 == 0 ? -0.783f : 0.783f; for (int s = 0; s < 2; s++) { var b = Bar("roof board", "Plank", c + Vector3.right * (s == 0 ? -X - 0.2f : cut + 0.003f), c + Vector3.right * (s == 0 ? cut - 0.003f : X + 0.2f), 0.476f, 0.022f, slope); b.load = 170f; l.Add(b); } }      // two lengths, met on a rafter by turns
        return l;
    }
    public List<BreakPartDef> Wall(Vector3 size, bool hole, string material = "StoneWall", bool courses = false, float cell = 0f) { var w = Part("wall", material, new Vector3(0f, 0.5f * size.y, 0f), size); w.courses = courses; if (hole) w.holes.Add(new Rect(0.35f, -0.35f, 0.9f, 0.75f)); if (cell > 0f && w.material is null) w.stuff.cell = cell; return new List<BreakPartDef> { w }; }
    // A stone slab on two stone feet.
    public List<BreakPartDef> Slab() { var l = new List<BreakPartDef>(); for (int s = -1; s <= 1; s += 2) l.Add(Part("foot", "Granite", new Vector3(s * 0.95f, 0.3f, 0f), new Vector3(0.3f, 0.6f, 0.7f))); l.Add(Part("slab", "Granite", new Vector3(0f, 0.65f, 0f), new Vector3(2.3f, 0.75f, 0.1f), BreakMath.Turn(0f, 90f))); l[2].laid = true; return l; }
    // A shelf on two brick feet, sawn into from both sides at one place.
    public List<BreakPartDef> Shelf() { var l = new List<BreakPartDef>(); for (int s = -1; s <= 1; s += 2) l.Add(Part("foot", "Brick", new Vector3(s * 0.85f, 0.35f, 0f), new Vector3(0.22f, 0.7f, 0.34f))); var b = Part("shelf", "Plank", new Vector3(0f, 0.72f, 0f), new Vector3(2f, 0.3f, 0.04f), BreakMath.Turn(0f, 90f)); b.holes.Add(new Rect(0.38f, -0.151f, 0.05f, 0.1f)); b.holes.Add(new Rect(0.38f, 0.051f, 0.05f, 0.1f)); l.Add(b); return l; }
    public BreakPartDef Boulder(string material, float r, uint seed, float ground = 0f) { var d = Part("boulder", material, new Vector3(0f, ground + 0.72f * r, 0f), Vector3.one); d.seed = seed; d.field = BreakField.Boulder(new Vector3(1.15f, 0.8f, 0.95f) * r, seed); return d; }
    public BreakPartDef Pot(string kind)
    {
        Vector2 V(float x, float y) => new Vector2(x, y); Vector2[] p; float t = 0.008f; switch (kind)
        {
            case "bowl": p = new[] { V(0f, 0f), V(0.05f, 0f), V(0.1f, 0.03f), V(0.135f, 0.075f), V(0.15f, 0.12f) }; break;
            case "plate": p = new[] { V(0f, 0f), V(0.08f, 0f), V(0.1f, 0.012f), V(0.15f, 0.025f) }; t = 0.007f; break;
            default: p = new[] { V(0f, 0f), V(0.075f, 0f), V(0.115f, 0.05f), V(0.145f, 0.12f), V(0.15f, 0.19f), V(0.13f, 0.26f), V(0.095f, 0.31f), V(0.085f, 0.335f), V(0.1f, 0.36f) }; t = 0.01f; break;
        }
        float h = 0f; foreach (var q in p) h = Mathf.Max(h, q.y); var d = Part(kind, "Ceramic", new Vector3(0f, 0.5f * h + 0.5f * t, 0f), new Vector3(1f, 1f, t)); d.profile = p; return d;
    }
    public BreakPartDef Tile() => Part("tile", "Ceramic", new Vector3(0f, 0.16f, 0f), new Vector3(0.3f, 0.3f, 0.012f), BreakMath.Turn(0f, -14f));
    public BreakPartDef Pane(Vector3 at, float w, float h) => Part("pane", "Glass", at, new Vector3(w, h, 0.006f));
    // A pane in a timber frame that stands on the ground.
    public List<BreakPartDef> Window()
    {
        var l = new List<BreakPartDef>(); const float w = 1f, h = 1.1f, b = 0.09f; Vector3 up = Vector3.up; for (int s = -1; s <= 1; s += 2) l.Add(Bar("frame", "Timber", new Vector3(s * (0.5f * w + 0.5f * b), 0f, 0f), new Vector3(s * (0.5f * w + 0.5f * b), 0.5f + h + b, 0f), b, b, Vector3.right)); l.Add(Bar("frame", "Timber", new Vector3(-0.5f * w, 0.5f - 0.5f * b, 0f), new Vector3(0.5f * w, 0.5f - 0.5f * b, 0f), b, b, up)); l.Add(Bar("frame", "Timber", new Vector3(-0.5f * w, 0.5f + h + 0.5f * b, 0f), new Vector3(0.5f * w, 0.5f + h + 0.5f * b, 0f), b, b, up)); l.Add(Pane(new Vector3(0f, 0.5f + 0.5f * h, 0f), w + 0.02f, h + 0.02f)); return l;
    }
    // Loose bricks in a heap of rows; each one is a thing of its own.
    public BreakPartDef Brick(Vector3 at, float yaw) { var d = Part("brick", "Brick", at, new Vector3(0.24f, 0.07f, 0.115f), BreakMath.Turn(yaw)); d.durable = 4f; return d; }
    // A plank on two blocks.
    public List<BreakPartDef> Plank() { var l = new List<BreakPartDef>(); for (int s = -1; s <= 1; s += 2) l.Add(Part("block", "Granite", new Vector3(s * 0.8f, 0.2f, 0f), new Vector3(0.25f, 0.4f, 0.3f))); l.Add(Part("plank", "Plank", new Vector3(0f, 0.415f, 0f), new Vector3(2f, 0.22f, 0.03f), BreakMath.Turn(0f, 90f))); l[2].laid = true; return l; }

    public static BreakGraph Build(IEnumerable<BreakPartDef> l, Func<float, float, float> ground) { var p = new List<BreakPart>(); foreach (var d in l) p.Add(BreakPart.Make(d)); return BreakGraph.Build(p, ground); }
    public static BreakGraph One(BreakPartDef d, Func<float, float, float> ground = null) => Build(new[] { d }, ground);
}

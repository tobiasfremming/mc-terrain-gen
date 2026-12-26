using System;
using System.Collections.Generic;
using UnityEngine;

// A stick that left the simulation: somebody else's now (Scripts/Items). WOOD.md, "Pieces".
public struct WoodPiece
{
    public int tree, piece;             // where it came from; piece = its lowest rod
    public List<WoodCapsule> chain;     // world space, from the thick end to the tip
    public WoodSkin skin;               // its shape in the space of place: at (points), dir (normals), color, tri
    public Mesh mesh;                   // the same for the graphics card; the owner destroys it
    public Matrix4x4 place;             // origin at the centre of mass, +y along the wood from the thick end, metres
    public float length, radius, mass;  // m, m at the thick end, kg
    public float moisture;              // kg of water per kg of dry wood
    public float dead, burnt;           // 0 .. 1
    public WoodKind kind;
}

public sealed partial class WoodWorld
{
    // The lying wood a ray meets first. piece: the lowest rod of its piece (0 with the trunk still on its stump: that can be chopped, not taken).
    public bool Aim(Ray ray, float reach, out int tree, out int piece, out Vector3 point)
    {
        tree = piece = -1; point = default; float best = reach; Vector3 d = ray.direction.normalized;
        foreach (var t in trees)
        {
            if (!t.harmed) continue;
            for (int i = 0; i < t.count; i++)
            {
                if (t.rods[i].mass <= 0f || t.rods[i].radius < 0.008f) continue; int r = t.Root(i); if (t.quiet[r] >= 0f) continue;
                Vector3 a = t.ShownAt(i, 0f), e = t.ShownAt(i, 1f) - a, w = ray.origin - a; float ee = Mathf.Max(e.sqrMagnitude, 1e-8f), b = Vector3.Dot(d, e), f = Vector3.Dot(e, w), c = Vector3.Dot(d, w), den = ee - b * b;
                float u = Mathf.Clamp01(den > 1e-8f ? (f - b * c) / den : 0f), s = Mathf.Max(0f, u * b - c); if (s > best) continue;
                Vector3 p = a + e * u; if ((ray.origin + d * s - p).magnitude > Mathf.Lerp(t.rods[i].radius, t.rods[i].tipRadius, u) + 0.03f) continue; best = s; tree = t.id; piece = r; point = p;
            }
        }
        return tree >= 0;
    }

    // Any branch a ray meets, standing trees too, thicker than thinnest. at: share of the rod's length.
    public bool Point(Ray ray, float reach, float thinnest, out int tree, out int rod, out float at, out float far)
    {
        tree = rod = -1; at = 0f; far = reach; Vector3 d = ray.direction.normalized;
        for (int j = 0; j < _stands.Count; j++)
        {
            var s = _stands[j]; if (s.gone || s.tip > 0f) continue; Vector3 c = s.foot + Vector3.up * (0.5f * s.shape.height * s.scale) - ray.origin; float big = s.shape.height * s.scale * 1.3f + 4f; if ((c - d * Vector3.Dot(c, d)).sqrMagnitude > big * big) continue; int n = s.tree != null ? s.tree.count : s.shape.count; bool snowy = s.tree == null && Laden(s);
            for (int i = 0; i < n; i++)
            {
                Vector3 a, e; float r;
                if (s.tree != null) { r = s.tree.rods[i].radius; a = s.tree.ShownAt(i, 0f); e = s.tree.ShownAt(i, 1f) - a; if (s.tree.rods[i].mass <= 0f) continue; }
                else { r = s.shape.rods[i].radius * s.scale; a = s.foot + s.turn * ((snowy ? s.hungAt[i] : s.shape.still[i].at) * s.scale); e = s.turn * ((snowy ? s.hungTurn[i] * s.shape.rods[i].end : s.shape.rods[i].end) * s.scale); }
                if (r < thinnest) continue; Vector3 w = ray.origin - a; float ee = Mathf.Max(e.sqrMagnitude, 1e-8f), b = Vector3.Dot(d, e), f = Vector3.Dot(e, w), k = Vector3.Dot(d, w), den = ee - b * b, u = Mathf.Clamp01(den > 1e-8f ? (f - b * k) / den : 0f), q = Mathf.Max(0f, u * b - k);
                if (q < far && (ray.origin + d * q - a - e * u).magnitude < r + 0.012f * q + 0.02f) { far = q; tree = j; rod = i; at = u; }
            }
        }
        return tree >= 0;
    }

    bool Lying(int tree, int piece, out WoodTree t) { t = tree >= 0 && tree < _stands.Count ? _stands[tree].tree : null; return t != null && piece >= 0 && piece < t.count && t.rods[piece].mass > 0f && t.Root(piece) == piece && t.quiet[piece] < 0f; }

    // Of the stick one would take: the stretch from the thick end to the tip, its thin twigs stripped.
    public bool Peek(int tree, int piece, out float length, out float radius, out float mass)
    {
        length = radius = mass = 0f; if (!Lying(tree, piece, out var t)) return false; radius = t.rods[piece].radius;
        for (int i = piece; i >= 0; i = Up(t, i)) { if (t.Halved(i)) return false;      /* half a trunk has no mesh to carry */ length += t.rods[i].end.magnitude; mass += Bare(t, i); }
        return true;
    }
    static int Up(WoodTree t, int i) { for (int k = i + 1; k < t.count; k++) if (t.rods[k].parent == i && t.rods[k].free == 0 && t.rods[k].mass > 0f && !(k < t.shape.count && t.shape.fork[k])) return k; return -1; }
    static float Bare(WoodTree t, int i) { ref WoodRod r = ref t.rods[i]; return t.shape.kind.density * WoodTree.Light(t.condition.dry, Dead(t, i)) * Mathf.PI * r.end.magnitude * (r.radius * r.radius + r.radius * r.tipRadius + r.tipRadius * r.tipRadius) / 3f; }
    static float Dead(WoodTree t, int i) => Mathf.Max(t.condition.dead, t.shape.deadRod[i < t.shape.count ? i : t.twin[i]] ? 0.8f : 0f);

    // Takes a lying stick out of the world. False: not loose, still moving, or heavier than mostMass (chop it).
    public bool Take(int tree, int piece, float mostMass, out WoodPiece p) { if (!Lift(tree, piece, mostMass, out p)) return false; p.mesh = p.skin.ToMesh(); return true; }

    public bool Lift(int tree, int piece, float mostMass, out WoodPiece p)
    {
        p = default; if (!Lying(tree, piece, out var t) || t.rods[piece].free == 0 || piece >= t.shape.count || !Peek(tree, piece, out float length, out float radius, out float mass) || mass > mostMass) return false;
        var sh = t.shape; var mine = new bool[t.count]; for (int i = piece; i >= 0; i = Up(t, i)) mine[i] = true;
        // stout side branches are cut off and stay; thin ones go with the twigs
        for (int k = piece + 1; k < sh.count; k++) { int q = t.rods[k].parent; if (mine[k] || t.rods[k].free != 0 || t.rods[k].mass <= 0f || !mine[q] || t.rods[k].radius < 0.018f) continue; t.Sever(k, 1.1f * t.rods[q].radius, TakeBreak(), settings); }
        for (int k = piece + 1; k < sh.count; k++) if (!mine[k] && t.rods[k].free == 0 && t.rods[k].parent >= 0 && mine[t.rods[k].parent] && sh.fork[k]) Strip(t, k);

        var poses = new ShrubSegFrame[WoodTree.Rows(sh)]; t.FillPose(poses, null, 0f, true);
        p.tree = tree; p.piece = piece; p.length = length; p.radius = radius; p.mass = mass; p.dead = Dead(t, piece); p.burnt = t.burnt[piece]; p.kind = sh.kind; p.moisture = Mathf.Lerp(Mathf.Lerp(0.8f, 0.15f, t.condition.dry), 0.2f, p.dead) * (1f - 0.8f * Mathf.Clamp01(p.burnt * 2f));
        p.chain = new List<WoodCapsule>(); Vector3 mid = Vector3.zero, first = t.PointAt(piece, 0f), last = first;
        for (int i = 0; i < t.count; i++) if (mine[i]) { Vector3 a = t.PointAt(i, 0f), b = t.PointAt(i, 1f); p.chain.Add(new WoodCapsule { a = a, b = b, ra = t.rods[i].radius, rb = t.rods[i].tipRadius, tree = -1, rod = -1 }); mid += (a + b) * (0.5f * Bare(t, i)); last = b; }
        mid /= Mathf.Max(mass, 1e-6f); Vector3 y = (last - first).normalized, x = WoodMath.Side(y), z = Vector3.Cross(x, y); Quaternion home = WoodMath.Conj(t.turn);
        p.place = new Matrix4x4(new Vector4(x.x, x.y, x.z, 0f), new Vector4(y.x, y.y, y.z, 0f), new Vector4(z.x, z.y, z.z, 0f), new Vector4(mid.x, mid.y, mid.z, 1f));

        var bark = new WoodSkin(); WoodMeshes.Bark(bark, sh, 0f, s => sh.segmentOf[sh.rodOf[s]] == s && mine[sh.rodOf[s]]); bark.Pose(sh.segments, poses, t.start, t); p.skin = new WoodSkin(); Put(p.skin, bark);
        foreach (var b in t.breaks)
        {
            if (b.rod >= sh.count || b.side != Vector2.zero) continue; bool over = mine[b.rod], stub = b.stub >= 0 && mine[b.stub]; if (!over && !stub) continue; bool s0 = b.stubGone, o0 = b.overGone;
            if (b.done) { b.stubGone |= !stub; b.overGone |= !over; }   // our side of it now, the other side stays
            if (!(b.stubGone && b.overGone)) { var m = new WoodSkin(); bool two = b.parted; b.parted = false; WoodMeshes.Open(m, t, b); b.parted = two; m.PoseTorn(sh.segments, poses, sh.segmentOf[b.rod]); Put(p.skin, m); }
            b.stubGone = s0 || stub; b.overGone = o0 || over; b.version++;
        }
        void Put(WoodSkin to, WoodSkin from)
        {
            int o = to.points; for (int i = 0; i < from.points; i++) { Vector3 w = t.foot + t.turn * (from.at[i] * t.scale) - mid, n = t.turn * from.dir[i]; int k = to.Point(default, default, 0f, 0f, from.color[i]); to.at[k] = new Vector3(Vector3.Dot(w, x), Vector3.Dot(w, y), Vector3.Dot(w, z)); to.dir[k] = new Vector3(Vector3.Dot(n, x), Vector3.Dot(n, y), Vector3.Dot(n, z)).normalized; to.skin[k] = from.skin[i]; }
            for (int i = 0; i < from.corners; i += 3) { int a = from.tri[i] + o, b = from.tri[i + 1] + o, c = from.tri[i + 2] + o; if (Vector3.Cross(to.at[b] - to.at[a], to.at[c] - to.at[a]).sqrMagnitude > 1e-16f) to.Tri(a, b, c); }
        }
        for (int i = piece; i < t.count; i++) if (mine[i]) Gone(t, i);
        t.version++; t.Sort(); t.Regroup(); return true;
    }
    // Lying wood that nobody sees any more.
    public void Vanish(int tree, int piece)
    {
        var t = _stands[tree].tree; if (t == null || t.rods[piece].mass <= 0f || t.Root(piece) != piece) return; var mine = new bool[t.count]; for (int i = 0; i < t.count; i++) mine[i] = t.rods[i].mass > 0f && t.Root(i) == piece;
        foreach (var b in t.breaks) { bool over = mine[b.rod], stub = b.stub >= 0 && mine[b.stub]; if (!over && !stub) continue; b.overGone |= over; b.stubGone |= stub; if (!b.done) b.done = true; b.version++; }
        for (int i = 0; i < t.count; i++) if (mine[i]) Gone(t, i); t.version++; t.Sort(); t.Regroup();
    }
    void Strip(WoodTree t, int i) { for (int k = i + 1; k < t.count; k++) if (t.rods[k].parent == i && t.rods[k].free == 0) Strip(t, k); foreach (var b in t.breaks) if (b.rod == i || b.stub == i) { b.stubGone = b.overGone = b.done = true; b.version++; } Gone(t, i); }
    static void Gone(WoodTree t, int i) { t.rods[i].mass = 0f; t.rods[i].radius = 0f; var sh = t.shape; for (int s = 0; s < sh.segments.Length; s++) if (sh.rodOf[s] == i) t.start[s] = 2f; }
    WoodBreak TakeBreak() => Take();

    // An axe on lying wood: two pieces, hacked ends. Cuts at the point, or at the nearest place a joint can be (a stretch near the thick end moves up to it).
    public bool Chop(int tree, int piece, Vector3 point)
    {
        if (!Lying(tree, piece, out var t)) return false; Vector3 p = point - t.foot; int best = -1; float far = 1e9f, at = 0f;
        for (int i = 0; i < Mathf.Min(t.count, t.shape.count); i++) { if (t.rods[i].mass <= 0f || t.Root(i) != piece) continue; Vector3 a = t.ShownAt(i, 0f) - t.foot, d = t.ShownAt(i, 1f) - t.foot - a; float u = Mathf.Clamp01(Vector3.Dot(p - a, d) / Mathf.Max(d.sqrMagnitude, 1e-9f)), e = (a + d * u - p).magnitude - t.rods[i].radius; if (e < far) { far = e; best = i; at = u; } }
        if (best < 0) return false; int up = Up(t, best); float place = at * t.rods[best].end.magnitude; if ((best == piece || at > 0.75f || t.BreakOf(best) != null) && up >= 0) { best = up; place = 0f; } if (best == piece) return false;
        var old = t.BreakOf(best); if (old != null) { old.done = true; old.left = 0; old.alive = 0u; old.version++; t.Loosen(best); t.Sort(); t.Regroup(); Report(t, old, WoodEventKind.Break); }
        else { if (t.shape.fork[best]) place = Mathf.Max(place, 1.1f * t.rods[t.rods[best].parent].radius); Report(t, t.Sever(best, place, TakeBreak(), settings), WoodEventKind.Break); }
        t.calm = 0f; return true;
    }
}

public static partial class WoodMeshes
{
    // Saws a taken stick in two, metres from its thick end. Its mesh is cut by a plane; the cut faces show the wood.
    public static bool Cut(in WoodPiece p, float metres, out WoodPiece a, out WoodPiece b) { if (!Halve(p, metres, out a, out b)) return false; a.mesh = a.skin.ToMesh(); b.mesh = b.skin.ToMesh(); return true; }

    public static bool Halve(in WoodPiece p, float metres, out WoodPiece a, out WoodPiece b)
    {
        a = b = default; if (p.chain == null || metres < 0.05f || metres > p.length - 0.05f) return false; float along = 0f; int k = 0; for (; k < p.chain.Count - 1; k++) { float l = (p.chain[k].b - p.chain[k].a).magnitude; if (along + l > metres) break; along += l; }
        WoodCapsule c = p.chain[k]; float u = Mathf.Clamp01((metres - along) / Mathf.Max((c.b - c.a).magnitude, 1e-5f)); Vector3 at = Vector3.Lerp(c.a, c.b, u), n = (c.b - c.a).normalized; float r = Mathf.Lerp(c.ra, c.rb, u);
        a = Half(p, 0, k, true); b = Half(p, k, p.chain.Count - 1, false); return true;

        WoodPiece Half(in WoodPiece from, int i0, int i1, bool low)
        {
            WoodPiece q = from; q.chain = new List<WoodCapsule>(); float vol = 0f, all = 0f; Vector3 mid = Vector3.zero; q.length = low ? metres : from.length - metres;
            for (int i = 0; i < from.chain.Count; i++) all += Volume(from.chain[i]);
            for (int i = i0; i <= i1; i++) { WoodCapsule x = from.chain[i]; if (i == k) { if (low) { x.b = at; x.rb = r; } else { x.a = at; x.ra = r; } } float v = Volume(x); vol += v; mid += (x.a + x.b) * (0.5f * v); q.chain.Add(x); }
            mid /= Mathf.Max(vol, 1e-9f); q.mass = from.mass * vol / Mathf.Max(all, 1e-9f); q.radius = q.chain[0].ra; q.place = from.place; q.place.SetColumn(3, new Vector4(mid.x, mid.y, mid.z, 1f)); q.mesh = null; q.skin = new WoodSkin(); Vector3 X = from.place.GetColumn(0), Y = from.place.GetColumn(1), Z = from.place.GetColumn(2);
            Vector3 L(Vector3 w) => new Vector3(Vector3.Dot(w, X), Vector3.Dot(w, Y), Vector3.Dot(w, Z));
            Vector3 shift = L((Vector3)from.place.GetColumn(3) - mid), face = L(at - mid), up = L(n) * (low ? 1f : -1f); Slice(from.skin, q.skin, shift, face, up, from); return q;
        }
        float Volume(WoodCapsule x) => (x.b - x.a).magnitude * (x.ra * x.ra + x.ra * x.rb + x.rb * x.rb);
    }

    // Keeps what lies behind the plane (n points off the part kept) and closes it.
    static void Slice(WoodSkin s, WoodSkin to, Vector3 shift, Vector3 at, Vector3 n, in WoodPiece p)
    {
        var map = new int[s.points]; for (int i = 0; i < map.Length; i++) map[i] = -1; var rim = new List<Vector3>(); float D(int i) => Vector3.Dot(s.at[i] + shift - at, n);
        int Keep(int i) { if (map[i] < 0) { int k = to.Point(default, default, 0f, 0f, s.color[i]); to.at[k] = s.at[i] + shift; to.dir[k] = s.dir[i]; to.skin[k] = s.skin[i]; map[i] = k; } return map[i]; }
        int Mix(int i, int j, float di, float dj) { float u = di / (di - dj); int k = to.Point(default, default, 0f, 0f, Color32.Lerp(s.color[i], s.color[j], u)); to.at[k] = Vector3.Lerp(s.at[i], s.at[j], u) + shift; to.dir[k] = Vector3.Lerp(s.dir[i], s.dir[j], u).normalized; to.skin[k] = Vector4.Lerp(s.skin[i], s.skin[j], u); rim.Add(to.at[k]); return k; }
        for (int t = 0; t < s.corners; t += 3)
        {
            int a = s.tri[t], b = s.tri[t + 1], c = s.tri[t + 2]; float x = D(a), y = D(b), z = D(c); int beyond = (x > 0f ? 1 : 0) + (y > 0f ? 1 : 0) + (z > 0f ? 1 : 0); if (beyond == 3) continue; if (beyond == 0) { to.Tri(Keep(a), Keep(b), Keep(c)); continue; }
            while (beyond == 1 ? x <= 0f : x > 0f) { int w = a; a = b; b = c; c = w; float v = x; x = y; y = z; z = v; }   // a: the odd one out
            int ab = Mix(a, b, x, y), ac = Mix(a, c, x, z); if (beyond == 1) { int kb = Keep(b), kc = Keep(c); to.Tri(ab, kb, kc); to.Tri(ab, kc, ac); } else to.Tri(Keep(a), ab, ac);
        }
        if (rim.Count < 3) return;
        // the sawn face: a fan round the middle, corners in order of their angle, two rings of colour
        Vector3 mid = Vector3.zero; foreach (var q in rim) mid += q; mid /= rim.Count; Vector3 e1 = WoodMath.Side(n), e2 = Vector3.Cross(n, e1); const int M = 28; var reach = new float[M]; foreach (var q in rim) { Vector3 d = q - mid; int k = (int)((Mathf.Atan2(Vector3.Dot(d, e2), Vector3.Dot(d, e1)) / (2f * Mathf.PI) + 1f) * M) % M; reach[k] = Mathf.Max(reach[k], d.magnitude); }
        float mean = 0f; foreach (float q in reach) mean = Mathf.Max(mean, q); for (int k = 0; k < M; k++) if (reach[k] <= 0f) reach[k] = Mathf.Max(reach[(k + 1) % M], reach[(k + M - 1) % M]) is float g && g > 0f ? g : mean * 0.9f;
        Color wood = Color.Lerp(p.kind.wood, new Color(0.50f, 0.44f, 0.36f), p.dead * 0.8f), heart = Color.Lerp(p.kind.heart, new Color(0.36f, 0.29f, 0.22f), p.dead * 0.8f); int o = At(mid, heart), ring = to.points;
        for (int j = 0; j < 2; j++) for (int k = 0; k < M; k++) { float w = (k + 0.5f) * 2f * Mathf.PI / M; At(mid + (e1 * Mathf.Cos(w) + e2 * Mathf.Sin(w)) * (reach[k] * (j == 0 ? 0.55f : 1f)), Color.Lerp(heart, wood, j == 0 ? 0.5f : 1f)); }
        for (int k = 0; k < M; k++) { int l = (k + 1) % M; to.Tri(o, ring + k, ring + l); to.Quad(ring + k, ring + M + k, ring + M + l, ring + l); }
        int At(Vector3 q, Color c) { int k = to.Point(default, default, 0f, 0f, c); to.at[k] = q; to.dir[k] = n; return k; }
    }
}

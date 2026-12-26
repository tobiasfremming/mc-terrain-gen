using System.Collections.Generic;
using UnityEngine;

// The looks of items that have no mesh of their own: logs, twigs, dry grass, stones. Colours are in the vertices, linear; TEXCOORD1 of wood: metres round, metres along, 1 bark, girth (Item.shader). Main thread.
public static class ItemMeshes
{
    static readonly List<Vector3> s_v = new List<Vector3>(), s_n = new List<Vector3>(); static readonly List<Color> s_c = new List<Color>(); static readonly List<Vector4> s_u = new List<Vector4>(), s_m = new List<Vector4>(), s_w = new List<Vector4>(); static readonly List<int> s_t = new List<int>();
    static readonly Mesh[] s_twigs = new Mesh[3], s_grass = new Mesh[4]; static RockStyle s_round, s_sharp;

    static void Start() { s_v.Clear(); s_n.Clear(); s_c.Clear(); s_u.Clear(); s_t.Clear(); s_m.Clear(); s_w.Clear(); }
    // Everything since `from` is one twig or blade: its middle, its number, and half of it as a vector. The shader curls it up as it chars.
    static void Strand(int from, Vector3 mid, Vector3 way, float number) { for (int i = from; i < s_v.Count; i++) { s_m.Add(new Vector4(mid.x, mid.y, mid.z, number)); s_w.Add(way); } }
    static Mesh Done(string name) { var m = new Mesh { name = name }; m.SetVertices(s_v); m.SetNormals(s_n); m.SetColors(s_c); if (s_u.Count == s_v.Count) m.SetUVs(1, s_u); if (s_m.Count == s_v.Count) { m.SetUVs(2, s_m); m.SetUVs(3, s_w); } m.SetTriangles(s_t, 0); m.RecalculateBounds(); return m; }
    static float H(uint seed, uint k) => ItemMath.Hash01(seed, k);

    // Which way a crooked piece bends, deg about Y (Item.roll).
    public static float RollOf(ItemCapsule[] chain)
    {
        Vector3 a = chain[0].a, d = chain[chain.Length - 1].b - a, most = Vector3.zero; if (chain.Length < 2 || d.y < 1e-4f) return 0f;
        for (int i = 0; i < chain.Length - 1; i++) { Vector3 v = chain[i].b - a - d * ((chain[i].b.y - a.y) / d.y); if (v.sqrMagnitude > most.sqrMagnitude) most = v; }
        return most.sqrMagnitude < 1e-8f ? 0f : Mathf.Atan2(-most.z, most.x) * Mathf.Rad2Deg;
    }

    public static void Dress(Item it)
    {
        if (it.mesh != null) return; if (it.kind == ItemKind.Bottle) { it.mesh = BottleMeshes.Rag; return; }
        if (it.kind == ItemKind.Tinder) { int i = (int)(it.seed % (uint)s_grass.Length); it.mesh = s_grass[i] != null ? s_grass[i] : s_grass[i] = Grass((uint)i + 5u); return; }
        if (it.kind == ItemKind.Twigs) { int i = (int)(it.seed % (uint)s_twigs.Length); it.mesh = s_twigs[i] != null ? s_twigs[i] : s_twigs[i] = Twigs((uint)i + 3u); return; }
        it.ownsMesh = true; it.mesh = it.Lies ? Log(it) : Rock(it.half, it.seed, it.kind == ItemKind.Flint);
    }

    // The collider of a stone; null for all else (wood, grass and twigs collide as capsules, Item.chain).
    public static Mesh Hull(Item it)
    {
        if (it.kind == ItemKind.Bottle) return BottleMeshes.Hull; if (it.kind != ItemKind.Stone && it.kind != ItemKind.Flint) return null; if (it.hull != null) return it.hull; Dress(it);
        s_v.Clear(); it.mesh.GetVertices(s_v); var corners = new List<Vector3>(); if (!ItemHull.Build(s_v, corners, s_t)) return null;
        var m = new Mesh { name = it.mesh.name + " hull" }; m.SetVertices(corners); m.SetTriangles(s_t, 0); m.RecalculateBounds(); return it.hull = m;
    }

    // linear; bark: the mean of the project's oak bark with its tint (Config/Shrub/OakTree)
    static readonly Color s_bark = new Color(0.163f, 0.141f, 0.115f), s_wood = new Color(0.507f, 0.296f, 0.119f), s_heart = new Color(0.263f, 0.119f, 0.040f);
    static float Lin(float v) => v <= 0.04045f ? v / 12.92f : Mathf.Pow((v + 0.055f) / 1.055f, 2.4f);
    static Color Lin(Color c) => new Color(Lin(c.r), Lin(c.g), Lin(c.b), 1f);
    static Color Mix(Color a, Color b, float t) => new Color(a.r + (b.r - a.r) * t, a.g + (b.g - a.g) * t, a.b + (b.b - a.b) * t, 1f);
    static Color Grey(Color c, float k) => new Color(Mathf.Clamp01(c.r * k), Mathf.Clamp01(c.g * k), Mathf.Clamp01(c.b * k), 1f);

    static void Tube(Vector3 a, Vector3 b, float ra, float rb, int sides, int rings, float rough, uint seed, bool caps)
    {
        Vector3 y = (b - a).normalized, x = Vector3.Cross(y, Mathf.Abs(y.y) < 0.9f ? Vector3.up : Vector3.right).normalized, z = Vector3.Cross(x, y); int first = s_v.Count;
        // thick logs burn round at the ends: two more rings there
        float lg = (b - a).magnitude, e0 = Mathf.Min(0.35f * ra / lg, 0.04f), e1 = Mathf.Min(1.1f * ra / lg, 0.13f); bool more = caps && sides > 8; int inner = rings; if (more) rings += 4; float At(int i) => !more ? i / (float)rings : i == 0 ? 0f : i == 1 ? e0 : i == rings - 1 ? 1f - e0 : i == rings ? 1f : Mathf.Lerp(e1, 1f - e1, (i - 2) / (float)inner);
        for (int i = 0; i <= rings; i++) for (int k = 0; k <= sides; k++)
        {
            float t = At(i), an = k * 2f * Mathf.PI / sides; uint kk = (uint)(k % sides); Vector3 n = x * Mathf.Cos(an) + z * Mathf.Sin(an);
            float r = Mathf.Lerp(ra, rb, t) * (1f - rough * (0.6f * H(seed + kk, (uint)i) + 0.8f * H(seed, 200u + kk)));      // plates along the bark, and lumps
            s_v.Add(a + (b - a) * t + n * r); s_n.Add(n); s_c.Add(Grey(s_bark, 0.86f + 0.28f * H(seed + kk * 7u, (uint)i + 50u))); s_u.Add(new Vector4(6.28319f * ra * k / sides, (b - a).magnitude * t, 1f, 6.28319f * ra));
        }
        for (int i = 0; i < rings; i++) for (int k = 0; k < sides; k++) { int p = first + i * (sides + 1) + k, q = p + sides + 1; s_t.Add(p); s_t.Add(q); s_t.Add(p + 1); s_t.Add(p + 1); s_t.Add(q); s_t.Add(q + 1); }
        if (!caps) return;
        for (int e = 0; e < 2; e++)
        {
            Vector3 n = e == 0 ? -y : y; int from = first + (e == 0 ? 0 : rings * (sides + 1)), at = s_v.Count; Vector3 mid = e == 0 ? a : b; const int kRings = 4;      // year rings
            for (int j = 0; j <= kRings; j++) for (int k = 0; k <= sides; k++) { float f = j / (float)kRings; s_v.Add(mid + (s_v[from + k] - mid) * f); s_n.Add(n); s_c.Add(j == kRings ? Grey(s_bark, 0.9f) : Mix(s_heart, s_wood, Mathf.Clamp01(f * 1.3f + (j % 2 == 0 ? 0.12f : -0.12f)))); s_u.Add(Vector4.zero); }
            for (int j = 0; j < kRings; j++) for (int k = 0; k < sides; k++) { int p = at + j * (sides + 1) + k, q = p + sides + 1; if (e == 0) { s_t.Add(p); s_t.Add(q); s_t.Add(p + 1); s_t.Add(p + 1); s_t.Add(q); s_t.Add(q + 1); } else { s_t.Add(p); s_t.Add(p + 1); s_t.Add(q); s_t.Add(p + 1); s_t.Add(q + 1); s_t.Add(q); } }
        }
    }
    // Burnt off outside from .. to (Y): what was there is pressed onto the new end, so it stays closed. The mesh must be the item's own.
    public static void Shorten(Item it, float from, float to, float shift)
    {
        if (it.mesh == null || !it.ownsMesh) return; s_v.Clear(); it.mesh.GetVertices(s_v);
        for (int i = 0; i < s_v.Count; i++) { Vector3 p = s_v[i]; float over = Mathf.Max(p.y - to, from - p.y); if (over > 0f) { float k = Mathf.Exp(-over / 0.05f); p.x *= k; p.z *= k; p.y = p.y > to ? to + 0.012f * (1f - k) : from - 0.012f * (1f - k); } p.y -= shift; s_v[i] = p; }
        it.mesh.SetVertices(s_v); it.mesh.RecalculateBounds();
    }

    // Bark for wood whose mesh knows of none (broken off a tree): how far round and along every point of the outer skin lies. A mesh that has TEXCOORD1 is left as it is.
    public static void GiveBark(Mesh m, List<ItemCapsule> chain)
    {
        if (m == null || m.HasVertexAttribute(UnityEngine.Rendering.VertexAttribute.TexCoord1)) return; Start(); m.GetVertices(s_v); m.GetNormals(s_n); m.GetColors(s_c); m.GetTriangles(s_t, 0);
        BarkMap.Lay(s_v, s_n, s_c, s_t, s_u, chain); m.SetVertices(s_v); m.SetNormals(s_n); m.SetColors(s_c); m.SetUVs(1, s_u); m.SetTriangles(s_t, 0);
    }
    static Mesh Log(Item it)
    {
        Start(); Vector3 up = Vector3.up * (0.5f * it.length); bool thick = it.radius > 0.03f;
        Tube(-up, up, it.chain[0].ra, it.chain[it.chain.Length - 1].rb, thick ? 16 : 8, Mathf.Clamp(Mathf.RoundToInt(it.length / 0.12f), 3, 24), thick ? 0.09f : 0.14f, it.seed, true); return Done("Item log");
    }
    static Mesh Twigs(uint seed)
    {
        Start();
        for (uint i = 0; i < 16; i++) { float a = 6.283f * H(seed, i), r = 0.036f * Mathf.Sqrt(H(seed, i + 40u)), t = 0.35f * (H(seed, i + 80u) - 0.5f), l = 0.13f + 0.07f * H(seed, i + 120u); Vector3 m = new Vector3(Mathf.Cos(a) * r, 0.05f * (H(seed, i + 160u) - 0.5f), Mathf.Sin(a) * r), d = new Vector3(t, 1f, 0.35f * (H(seed, i + 200u) - 0.5f)).normalized * l; int at = s_v.Count; Tube(m - d, m + d, 0.0055f, 0.0025f, 5, 8, 0.2f, seed * 31u + i, false); Strand(at, m, d, H(seed, i + 240u)); }
        return Done("Item twigs");
    }
    static Mesh Grass(uint seed)
    {
        Start(); Color straw = new Color(0.66f, 0.55f, 0.30f);
        for (uint i = 0; i < 110; i++)
        {
            float a = 6.283f * H(seed, i), r = 0.05f * H(seed, i + 300u), way = 0.9f * (H(seed, i + 600u) - 0.5f), l = 0.07f + 0.07f * H(seed, i + 900u); Vector3 m = new Vector3(Mathf.Cos(a) * r, 0.055f * (H(seed, i + 1200u) - 0.6f), Mathf.Sin(a) * r), d = new Vector3(Mathf.Cos(way), 0.15f * (H(seed, i + 1500u) - 0.5f), Mathf.Sin(way)) * l, w = Vector3.Cross(d, Vector3.up).normalized * 0.0016f; Color c = Lin(Grey(straw, 0.65f + 0.6f * H(seed, i + 1800u))); int at = s_v.Count;
            for (int k = 0; k < 7; k++) { float t = k / 6f * 2f - 1f; Vector3 p = m + d * t + Vector3.up * (0.03f * (1f - t * t) - 0.012f); float thin = 1f - 0.7f * t * t; s_v.Add(p - w * thin); s_v.Add(p + w * thin); s_n.Add((Vector3.up + w * -200f).normalized); s_n.Add((Vector3.up + w * 200f).normalized); s_c.Add(c); s_c.Add(c); }
            Strand(at, m, d, H(seed, i + 2100u)); for (int k = 0; k < 6; k++) { int p = at + 2 * k; s_t.Add(p); s_t.Add(p + 2); s_t.Add(p + 1); s_t.Add(p + 1); s_t.Add(p + 2); s_t.Add(p + 3); s_t.Add(p); s_t.Add(p + 1); s_t.Add(p + 2); s_t.Add(p + 1); s_t.Add(p + 3); s_t.Add(p + 2); }
        }
        return Done("Item dry grass");
    }
    // One of the project's rocks, stretched to exactly this half size about its middle.
    public static Mesh Rock(Vector3 half, uint seed, bool flint, int lod = 1)
    {
        if (s_round == null) { s_round = RockStylePresets.Create("WindRounded"); s_sharp = RockStylePresets.Create("Blocky"); s_round.hideFlags = s_sharp.hideFlags = HideFlags.HideAndDontSave; }
        var m = RockMeshBuilder.BuildMesh(flint ? s_sharp : s_round, seed, lod); s_v.Clear(); s_n.Clear(); s_c.Clear(); m.GetVertices(s_v); m.GetNormals(s_n); var was = new List<Color>(); m.GetColors(was); Bounds b = m.bounds;
        var k = new Vector3(half.x / b.extents.x, half.y / b.extents.y, half.z / b.extents.z); float hue = H(seed, 9u), value = 0.75f + 0.5f * H(seed, 10u); Color stone = flint ? new Color(0.20f, 0.21f, 0.24f) : Grey(Mix(new Color(0.46f, 0.44f, 0.41f), new Color(0.50f, 0.43f, 0.35f), hue), value);
        for (int i = 0; i < s_v.Count; i++) { s_v[i] = Vector3.Scale(s_v[i] - b.center, k); s_n[i] = new Vector3(s_n[i].x / k.x, s_n[i].y / k.y, s_n[i].z / k.z).normalized; s_c.Add(Lin(Grey(stone, (0.55f + 0.45f * was[i].r) * (1f + 0.35f * was[i].g)))); }
        m.SetVertices(s_v); m.SetNormals(s_n); m.SetColors(s_c); m.RecalculateBounds(); m.name = flint ? "Item flint" : "Item stone"; return m;
    }
}

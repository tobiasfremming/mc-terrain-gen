using System;
using UnityEngine;

// The large water plants. Mesh units as in WaterPlantMeshes.cs. Each kind has a few variants (Variants): other meshes of the same
// species, so that neighbours differ in more than turn and size.
public static partial class WaterPlantMeshes
{
    public const int MostVariants = 3;
    public static int Variants(GpuFloraLayout.WaterKind kind) => kind switch
    {
        GpuFloraLayout.WaterKind.BullKelp or GpuFloraLayout.WaterKind.ForestKelp => 2,
        GpuFloraLayout.WaterKind.BarrelSponge or GpuFloraLayout.WaterKind.TableCoral or GpuFloraLayout.WaterKind.BlackCoral => 3,
        _ => 1,
    };

    static float Smooth01(float a, float b, float x) { float t = Mathf.Clamp01((x - a) / (b - a)); return t * t * (3f - 2f * t); }

    // A sheet over u, v (rows along v), normals from its own slope. flip: the normal's other side.
    static void Sheet(Shape o, Func<float, float, Vector3> at, float u0, float u1, int cols, float[] v, Part part, Func<float, float, Vector2> uv, bool flip = false)
    {
        int b = o.v.Count;
        const float e = 0.004f;
        foreach (float r in v)
            for (int c = 0; c <= cols; c++)
            {
                float u = Mathf.Lerp(u0, u1, (float)c / cols);
                Vector3 n = Vector3.Cross((at(u, r + e) - at(u, r - e)) * 100f, (at(u + e, r) - at(u - e, r)) * 100f);
                n = n.sqrMagnitude > 1e-8f ? n.normalized : Vector3.up;
                o.v.Add(new Vertex { pos = at(u, r), normal = flip ? -n : n, uv = uv(u, r), part = (float)part });
            }
        for (int r = 0; r + 1 < v.Length; r++)
            for (int c = 0; c < cols; c++)
            {
                int a = b + r * (cols + 1) + c, d = a + cols + 1;
                o.t.Add(a); o.t.Add(a + 1); o.t.Add(d); o.t.Add(a + 1); o.t.Add(d + 1); o.t.Add(d);
            }
    }

    static void Tri(Shape o, Vector3 p, Vector3 q, Vector3 side, float w, Part part, float y0, float y1)
    {
        int b = o.v.Count;
        Vector3 n = Vector3.Cross(side, q - p).normalized;
        for (int k = -1; k <= 1; k += 2) o.v.Add(new Vertex { pos = p, normal = (n + side * (0.7f * k)).normalized, side = side * (k * w), uv = new Vector2(k, y0), part = (float)part });
        o.v.Add(new Vertex { pos = q, normal = n, uv = new Vector2(0f, y1), part = (float)part });
        o.t.Add(b); o.t.Add(b + 1); o.t.Add(b + 2);
    }

    // The holdfast's roots, spreading over the ground.
    static void Roots(Shape o, int n, float up, float r0, float r1, float thick, int sides, int id)
    {
        for (int k = 0; k < n; k++)
        {
            float a = (k + R(id + k, 141, -0.3f, 0.3f)) * 6.2832f / n, l = R(id + k, 142, r0, r1), h = up * R(id + k, 143, 0.6f, 1.1f);
            Vector3 e = Dir(a, 0f), f = Dir(a + R(id + k, 144, -0.5f, 0.5f), 0f);
            Tube(o, new[] { Vector3.up * h + e * thick, Vector3.up * (0.5f * h) + e * (0.55f * l), e * (0.6f * l) + f * (0.4f * l) - Vector3.up * 0.05f }, new[] { thick, thick * 0.85f, thick * 0.45f }, sides, 0f, 0f, 0f, Part.Stem);
        }
    }

    // ---- bull kelp (Nereocystis): size 1 = its blades about 2.2 m; as tall as the water is deep ----

    const float BullTop = 0.97f;
    static Vector3 BullOff(float f) => new Vector3(0.10f * Mathf.Sin(3.1f * f), 0f, 0.07f * Mathf.Sin(5.2f * f + 0.8f) - 0.05f) * f;

    // One whip of a stalk, thin below and widening into the gas bulb, on which all the long straps sit in two bundles.
    static void BullKelp(Shape o, int lod, int kind)
    {
        int rows = lod == 0 ? 17 : lod == 1 ? 9 : 5, sides = lod == 0 ? 6 : 3;
        var p = new Vector3[rows]; var r = new float[rows]; var at = new float[rows];
        for (int i = 0; i < rows; i++)
        {
            float f = StemAt((float)i / (rows - 1));
            p[i] = BullOff(f); at[i] = f * BullTop;
            r[i] = Mathf.Lerp(0.0105f, 0.0145f, f) + 0.017f * Smooth01(0.8f, 0.97f, f) - 0.006f * Smooth01(0.97f, 1f, f);
            if (lod == 2) r[i] *= 1.25f;
        }
        Tube(o, p, r, sides, 0f, 0f, 0f, Part.Stem, at);
        SitOnSelf(o, 0);
        int crown = o.v.Count;
        Vector3 top = BullOff(1f);
        Vector3 Up(float y) => top + Vector3.up * y;
        if (lod == 2) Bulb(o, Up(0.11f), Vector3.up, 0.095f, 0.12f, BullTop, 0f, 0f);
        else if (lod == 1) Tube(o, new[] { Up(0f), Up(0.07f), Up(0.15f), Up(0.215f) }, new[] { 0.023f, 0.08f, 0.085f, 0.024f }, 5, BullTop, 0f, 0f, Part.Float, null, true);
        else Tube(o, new[] { Up(0f), Up(0.03f), Up(0.075f), Up(0.125f), Up(0.175f), Up(0.21f), Up(0.225f) }, new[] { 0.023f, 0.041f, 0.074f, 0.088f, 0.075f, 0.043f, 0.016f }, 9, BullTop, 0f, 0f, Part.Float, null, true);
        int n = lod == 0 ? 36 : lod == 1 ? 20 : 11, steps = lod == 0 ? 11 : lod == 1 ? 6 : 4;
        for (int k = 0; k < n; k++)
        {
            int id = 8000 + 200 * kind + (lod == 0 ? k : (int)((k + 0.5f) * 36f / n));
            // up out of the bulb, over within a hand's breadth and then limply down, all a little to one side
            float half = (id & 1) == 0 ? 0f : Mathf.PI, a = 0.5f + half + R(id, 151, -1.5f, 1.5f), len = R(id, 152, 1.5f, 2.6f) * (U(id, 153) < 0.18f ? 0.55f : 1f), ph = 6.28f * U(id, 158);
            float rise = R(id, 156, 0.2f, 1.2f), hang = R(id, 155, -1.45f, -0.75f), wide = R(id, 157, 0.042f, 0.066f) * (lod == 0 ? 1f : lod == 1 ? 1.35f : 2f), twist = R(id, 160, -1.4f, 1.4f);
            Vector3 x = Up(0.212f) + Dir(0.5f + half, 0f) * 0.03f;
            var way = new Vector3[steps]; var across = new Vector3[steps]; var w = new float[steps];
            float was = 0f;
            for (int i = 0; i < steps; i++)
            {
                float f = Mathf.Pow((float)i / (steps - 1), 1.35f), g = 0.5f * (f + was), turn = a + 0.35f * Mathf.Sin(4f * g + ph) * g;
                x += (Dir(turn, Mathf.Lerp(rise, hang, Smooth01(0f, 0.34f, g)) + 0.24f * Mathf.Sin(9f * g + ph) * g) + new Vector3(0.3f * g, 0f, 0.1f * g)).normalized * (len * (f - was));
                way[i] = x; was = f;
                across[i] = Dir(turn + 1.5708f + 0.4f * Mathf.Sin(7f * f + ph), twist * f);
                w[i] = wide * Mathf.Lerp(0.2f, 1f, Smooth01(0f, 0.3f, f)) * (1f - 0.88f * Smooth01(0.5f, 1f, f));
            }
            Strip(o, way, across, w, BullTop, 0.12f, U(id, 159), Part.Leaf, null, lod == 0 ? 0.22f : 0f);
        }
        Sit(o, crown, top);
        if (lod == 2) return;
        int hold = o.v.Count;
        Roots(o, lod == 0 ? 11 : 5, 0.16f, 0.13f, 0.27f, 0.013f, lod == 0 ? 4 : 3, 8900 + 20 * kind);
        Sit(o, hold, BullOff(0f));
    }

    // ---- forest kelp (Laminaria hyperborea): size 1 = a blade about 1 m long, on a stiff stalk as tall as the record says ----

    static Vector3 ForestOff(float f) => new Vector3(0.09f * Mathf.Sin(2.6f * f), 0f, 0.05f * Mathf.Sin(4.4f * f)) * f;

    // A rough stalk, thick at the foot; on top one leathery blade, whole for its first quarter or half and then split into straps.
    static void ForestKelp(Shape o, int lod, int kind)
    {
        int id = 9000 + 300 * kind, rows = lod == 0 ? 9 : lod == 1 ? 5 : 3;
        var p = new Vector3[rows]; var r = new float[rows]; var at = new float[rows];
        for (int i = 0; i < rows; i++)
        {
            float f = (float)i / (rows - 1);
            p[i] = ForestOff(f); at[i] = f;
            r[i] = Mathf.Lerp(0.027f, 0.015f, Mathf.Pow(f, 0.7f)) * (lod == 0 && i > 0 && i < rows - 1 ? R(id + i, 161, 0.86f, 1.16f) : 1f);
        }
        Tube(o, p, r, lod == 0 ? 7 : 3, 0f, 0f, 0f, Part.Stem, at);
        SitOnSelf(o, 0);
        if (lod == 0)
            for (int k = 0; k < 14; k++)     // small weeds that hang on the rough stalk
            {
                float f = R(id + k, 162, 0.2f, 0.92f), a = k * 2.4f;
                int from = o.v.Count;
                Leaf(o, ForestOff(f) + Dir(a, 0f) * 0.012f, Dir(a, R(id + k, 163, -0.9f, 0.1f)), Dir(a + 1.57f, R(id + k, 164, -0.8f, 0.8f)), R(id + k, 165, 0.05f, 0.15f), 0.011f, 4, 0.7f, 0.3f, f, 0.02f, id + 40 + k, 0.6f, Part.Stem);
                Sit(o, from, ForestOff(f));
            }

        int blade = o.v.Count, n = lod == 2 ? 4 : kind == 0 ? 9 : 7;
        const float palm = 0.22f;
        // the blade's middle line: up from the stalk, over and down
        const int bow = 40;
        float droop = kind == 0 ? 2.75f : 2.3f, rise = kind == 0 ? 1.15f : 0.9f;
        var mid = new Vector3[bow + 1]; var over = new Vector3[bow + 1];
        Vector3 x = ForestOff(1f), z = Vector3.forward;
        for (int i = 0; i <= bow; i++)
        {
            float f = 1.15f * i / bow, a = rise - droop * Mathf.Pow(f, 0.85f);
            var d = new Vector3(Mathf.Cos(a), Mathf.Sin(a), 0f);
            mid[i] = x; over[i] = new Vector3(-d.y, d.x, 0f);
            x += d * (1.15f / bow);
        }
        Vector3 Line(Vector3[] s, float f) { float g = Mathf.Clamp(f / 1.15f, 0f, 1f) * bow; int i = Mathf.Min((int)g, bow - 1); return Vector3.Lerp(s[i], s[i + 1], g - i); }
        float Wide(float f) => 0.017f + (kind == 0 ? 0.4f : 0.32f) * Mathf.Sqrt(Smooth01(-0.02f, 0.30f, f)) * (1f - 0.12f * f);
        var edge = new float[n + 1]; var split = new float[n + 1];
        edge[0] = 0f;
        for (int i = 0; i < n; i++) edge[i + 1] = edge[i] + R(id + i, 166, 0.65f, 1.35f);
        for (int i = 0; i <= n; i++) { edge[i] = 2f * edge[i] / edge[n] - 1f; split[i] = i == 0 || i == n ? 0.5f : R(id + i, 167, palm, 0.52f); }
        for (int i = 0; i < n; i++)
        {
            float c = 0.5f * (edge[i] + edge[i + 1]), len = (1.06f - 0.34f * c * c) * R(id + i, 168, 0.82f, 1.05f), curl = R(id + i, 169, -0.22f, 0.24f), swing = R(id + i, 170, -0.15f, 0.15f) + 0.2f * c;
            Vector3 At(float u, float f)
            {
                float free = Mathf.Max(0f, f - palm) / (1f - palm), tip = Mathf.Clamp01((f - 0.6f * len) / (0.4f * len));
                float l = edge[i] + 0.16f * (edge[i + 1] - edge[i]) * Smooth01(split[i], split[i] + 0.12f, f), h = edge[i + 1] - 0.16f * (edge[i + 1] - edge[i]) * Smooth01(split[i + 1], split[i + 1] + 0.12f, f);
                float m = 0.5f * (l + h), y = Mathf.Lerp(m + u * 0.5f * (h - l), m, 0.97f * (1f - Mathf.Sqrt(Mathf.Max(0f, 1f - tip * tip))));
                float w = Wide(f), lift = -0.3f * w * y * y + curl * free * free + 0.022f * Mathf.Sin(13f * f + 2f * i + 2.5f * u) * free;
                return Line(mid, f) + Line(over, f) * lift + z * (w * y + swing * free * free);
            }
            float[] f = lod == 0 ? new[] { 0f, 0.05f, 0.13f, palm, 0f, 0f, 0f, 0f, 0f, 0f, 0f } : lod == 1 ? new[] { 0f, 0.1f, palm, 0f, 0f, 0f } : new[] { 0f, palm, 0f, 0f };
            int whole = lod == 0 ? 4 : lod == 1 ? 3 : 2;
            for (int k = whole; k < f.Length; k++) f[k] = Mathf.Lerp(f[whole - 1], len, Mathf.Pow((float)(k - whole + 1) / (f.Length - whole), 0.8f));
            int b = o.v.Count;
            Sheet(o, At, -1f, 1f, lod == 0 ? 2 : 1, f, Part.Leaf, (u, g) => new Vector2(u, g));
            for (int k = b; k < o.v.Count; k++) { var v = o.v[k]; float free = Mathf.Max(0f, v.uv.y - palm); v.at = 1f; v.flex = 0.1f * free * free; v.phase = U(id + i, 171); o.v[k] = v; }
        }
        Sit(o, blade, ForestOff(1f));
        if (lod == 2) return;
        int hold = o.v.Count;
        Roots(o, lod == 0 ? 9 : 4, 0.11f, 0.12f, 0.22f, 0.015f, lod == 0 ? 4 : 3, id + 80);
        Sit(o, hold, ForestOff(0f));
    }

    // ---- giant barrel sponge (Xestospongia): size = its height ----

    // A thick ribbed wall round a deep hollow; the ribs run up it, break off and start again.
    static void Barrel(Shape o, int lod, int kind)
    {
        int id = 9700 + 30 * kind, ribs = 15 + 2 * kind, cols = lod == 0 ? 4 * ribs : lod == 1 ? 2 * ribs : 14;
        float p0 = 6.28f * U(id, 181), p1 = 6.28f * U(id, 182), p2 = 6.28f * U(id, 183), wide = R(id, 184, 0.92f, 1.08f), mouth = R(id, 185, 0.68f, 0.86f), oval = R(id, 186, 0.05f, 0.11f), leanX = R(id, 187, -0.09f, 0.09f), leanZ = R(id, 188, -0.09f, 0.09f);
        float Rib(float a, float y) => ribs * a + 0.9f * Mathf.Sin(2f * a + p0) + 0.6f * Mathf.Sin(3f * a + p1) + 0.55f * Mathf.Sin(3.5f * y + p2 + 2f * a);
        // the angle at which the ribs' own count stands at a: the mesh's columns follow crests and furrows however they wander
        float Turn(float a, float y) { float b = a; for (int i = 0; i < 6; i++) b = a - (Rib(b, y) - ribs * b) / ribs; return b; }
        float Body(float y) => Mathf.Lerp(Mathf.Lerp(0.25f, 0.43f, Mathf.Sin(1.5708f * Mathf.Clamp01((y + 0.15f) / 0.75f))), 0.43f * mouth, Smooth01(0.55f, 1.02f, y)) * wide;
        float Top(float a) => 1f + 0.035f * Mathf.Sin(2f * a + p1) + (lod < 2 ? 0.016f * Mathf.Sin(5f * a + p2) : 0f);
        float Round(float a, float y) => 1f + oval * Mathf.Sin(2f * a + p2) + 0.05f * Mathf.Sin(3f * a + p0 + 2f * y) + 0.03f * Mathf.Sin(5f * a + 5f * y + p1);
        Vector3 Mid(float y) => new Vector3(leanX, 0f, leanZ) * (y * y);
        Vector3 Outside(float u, float t)
        {
            float a = Turn(u, Mathf.Lerp(-0.15f, 1f, t)), y = Mathf.Lerp(-0.15f, Top(a), t), c = 0.5f + 0.5f * Mathf.Cos(ribs * u);
            float some = 0.55f + 0.45f * Mathf.Sin(4f * a + p1 + 7f * y) * Mathf.Sin(9f * y + 3f * a + p0);
            float rib = (Mathf.Pow(c, 0.65f) - 0.5f) * 0.105f * some * (0.35f + 0.65f * Smooth01(-0.1f, 0.3f, y)) * (1f - 0.75f * Smooth01(0.72f, 1f, t)) * (lod < 2 ? 1f : 0f);     // the ribs run out below the rim
            return Mid(y) + new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a)) * (Body(y) * Round(a, y) + rib) + Vector3.up * y;
        }
        // from the rim down into the hollow
        Vector3 Hollow(float u, float t)
        {
            float a = Turn(u, 1f), top = Top(a), y = top - 0.8f * t * (0.2f + 0.8f * t) + 0.02f * Smooth01(0f, 0.06f, t) * (1f - Smooth01(0.06f, 0.16f, t));
            float r = Mathf.Lerp(Body(top) * Round(a, top) - 0.075f * Smooth01(0f, 0.12f, t), 0.1f, Mathf.Pow(t, 1.7f));
            Vector3 wall = Mid(top) * (1f - 0.5f * t) + new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a)) * r + Vector3.up * y;
            return Vector3.Lerp(Outside(u, 1f), wall, Smooth01(-0.03f, 0.07f, t));
        }
        Vector2 Lines(float u, float t) { float f = ribs * u / 6.283185f + 1e-4f; f -= Mathf.Floor(f); return new Vector2(lod < 2 ? 0.5f * (1f - Mathf.Abs(1f - 2f * f)) : 0.35f, 0.55f * t); }
        float[] Steps(int n) { var s = new float[n + 1]; for (int i = 0; i <= n; i++) s[i] = (float)i / n; return s; }
        const float round = 6.283185f;
        Sheet(o, Outside, 0f, round, cols, Steps(lod == 0 ? 13 : lod == 1 ? 6 : 4), Part.Leaf, Lines);
        int inner = lod == 2 ? cols : cols / 2;
        if (lod < 2) Sheet(o, Hollow, 0f, round, cols, lod == 0 ? new[] { 0f, 0.02f, 0.05f, 0.12f } : new[] { 0f, 0.12f }, Part.Tip, (a, t) => new Vector2(0.35f, 0.5f));
        Sheet(o, Hollow, 0f, round, inner, lod == 0 ? new[] { 0.12f, 0.24f, 0.38f } : new[] { lod == 1 ? 0.12f : 0f, 0.38f }, Part.Stem, (a, t) => new Vector2(0.35f, 0.4f));
        Sheet(o, Hollow, 0f, round, inner, lod == 0 ? new[] { 0.38f, 0.62f, 1f } : new[] { 0.38f, 1f }, Part.Inside, (a, t) => new Vector2(0.35f, 0.2f));
    }

    // ---- table coral (Acropora): size = the plate's half width ----

    // A flat plate on a short foot off its middle, a second one under or beside it on some, set all over with short blunt branchlets.
    static void Table(Shape o, int lod, int kind)
    {
        Plate(o, lod, 9800 + 10 * kind, Vector3.zero, new Vector3(kind == 1 ? -0.1f : 0.13f, 0.44f, 0.08f), kind == 1 ? 0.93f : 1f, kind == 0 ? 1f : 0.8f);
        if (kind == 1) Plate(o, lod, 9850, new Vector3(0.1f, 0f, 0.06f), new Vector3(0.45f, 0.27f, 0.1f), 0.5f, 0.25f);
        if (kind == 2) Plate(o, lod, 9860, new Vector3(-0.05f, 0.12f, 0f), new Vector3(-0.24f, 0.66f, -0.1f), 0.48f, 0.23f);
    }
    static void Plate(Shape o, int lod, int id, Vector3 foot, Vector3 mid, float wide, float share)
    {
        float p0 = 6.28f * U(id, 191), p1 = 6.28f * U(id, 192), p2 = 6.28f * U(id, 193), tiltX = R(id, 194, -0.035f, 0.035f), tiltZ = R(id, 195, -0.035f, 0.035f);
        float Rim(float a) => wide * (0.87f + 0.05f * Mathf.Sin(2f * a + p0) + 0.035f * Mathf.Sin(3f * a + p1) + 0.03f * Mathf.Sin(5f * a + p2) + 0.036f * Mathf.Sin(8f * a + p0 + 2.4f * Mathf.Sin(2f * a + p1)) + 0.02f * Mathf.Sin(15f * a + p1 + 2f * Mathf.Sin(3f * a)));
        Vector3 Top(float a, float r)
        {
            float g = Rim(a) * r, x = Mathf.Cos(a) * g, z = Mathf.Sin(a) * g;
            return mid + new Vector3(x, 0.05f * wide * r * r + tiltX * x + tiltZ * z + 0.02f * wide * r * Mathf.Sin(3f * a + p2 + 4f * r), z);
        }
        Vector3 Under(float a, float r) => Top(a, r) - Vector3.up * (wide * (0.013f + 0.13f * (1f - r) * (1f - r)) + 0.012f * wide * Mathf.Sin(14f * a + p1) * r * (1f - r) * 4f);
        const float round = 6.283185f;
        int cols = lod == 0 ? 54 : lod == 1 ? 24 : 14;
        if (wide < 0.6f) cols = cols * 2 / 3;
        Sheet(o, Top, 0f, round, cols, lod == 0 ? new[] { 0.004f, 0.5f, 1f } : new[] { 0.004f, 0.6f, 1f }, Part.Leaf, (a, r) => new Vector2(0.35f, 0.6f + 0.15f * r));     // nearly the branchlets' own colour
        Sheet(o, Under, 0f, round, cols, new[] { 0.12f, 1f }, Part.Stem, (a, r) => new Vector2(0.35f, r), true);
        // the foot: broad on the rock, narrow, then out into the plate
        Vector3 low = foot - Vector3.up * 0.19f, head = mid - Vector3.up * (0.075f * wide);
        Vector3 Foot(float a, float f)
        {
            float r = wide * (0.115f + 0.09f * (1f - f) * (1f - f) + 0.17f * f * f * f * f) * (1f + 0.12f * Mathf.Sin(3f * a + p0 + 2f * f) + 0.07f * Mathf.Sin(5f * a + p1));
            Vector3 m = Vector3.Lerp(low, head, Smooth01(0f, 1f, f));
            return new Vector3(m.x + r * Mathf.Cos(a), Mathf.Lerp(low.y, head.y, f), m.z + r * Mathf.Sin(a));
        }
        Sheet(o, Foot, 0f, round, lod == 0 ? 11 : lod == 1 ? 7 : 4, lod == 0 ? new[] { 0f, 0.33f, 0.7f, 1f } : lod == 1 ? new[] { 0f, 0.5f, 1f } : new[] { 0f, 1f }, Part.Stem, (a, f) => new Vector2(0.35f, f));

        // close together, longer toward the rim and bent outward there; near, every fourth one is solid and the thinner ones between are flat
        int n = Mathf.RoundToInt(share * (lod == 0 ? 990 : lod == 1 ? 300 : 36));
        float thick = lod == 0 ? 0.0165f : lod == 1 ? 0.02f : 0.05f;
        for (int k = 0; k < n; k++)
        {
            int s = id * 3 + 1000 * k;
            float r = Mathf.Sqrt((k + 0.5f) / n) * 0.965f, a = k * 2.39996f + R(s, 196, -0.5f, 0.5f) / Mathf.Max(0.2f, r * 14f);
            float lean = 0.06f + 0.6f * Mathf.Pow(r, 5f) + R(s, 198, -0.06f, 0.14f), len = Mathf.Lerp(0.03f, 0.056f, r * r) * R(s, 199, 0.6f, 1.35f) * (1f + 0.2f * Mathf.Sin(5f * a + p0 + 6f * r));
            Vector3 e = Dir(a + R(s, 197, -0.6f, 0.6f), 0f);
            Finger(o, Top(a, r), (Vector3.up * Mathf.Cos(lean) + e * Mathf.Sin(lean)).normalized, len, thick * R(s, 200, 0.8f, 1.2f) * (lod == 0 && k % 4 != 0 ? 0.85f : 1f), a + (k % 4 == 0 ? R(s, 205, -0.7f, 0.7f) : R(s, 205, 0f, 6.28f)), lod == 0 && k % 4 == 0 ? 3 : 0);
        }
        // and out over the rim
        int m = Mathf.RoundToInt((lod == 0 ? 72 : lod == 1 ? 40 : 14) * Mathf.Sqrt(share));
        for (int k = 0; k < m; k++)
        {
            float a = (k + R(id + k, 201, -0.4f, 0.4f)) * round / m;
            Finger(o, Top(a, 0.985f) - Vector3.up * 0.004f, Dir(a + R(id + k, 202, -0.3f, 0.3f), R(id + k, 203, 0.15f, 0.8f)), R(id + k, 204, 0.028f, 0.055f), thick * R(id + k, 206, 0.8f, 1.15f), a + 3.1416f, lod == 0 ? 4 : 0);
        }
    }
    // A branchlet with a blunt end. corners 3 or 4: a prism and its cap without the side turned from turn, where the others fill the
    // same outline. 0: one flat piece. The normals lean along it, so that it is lit like the plate.
    static void Finger(Shape o, Vector3 p, Vector3 d, float len, float w, float turn, int corners)
    {
        Vector3 x = Vector3.Cross(d, Vector3.Cross(Dir(turn, 0f), d)).normalized, z = Vector3.Cross(x, d);
        int b = o.v.Count, n = corners == 0 ? 2 : corners;
        for (int h = 0; h < 2; h++)
            for (int k = 0; k < n; k++)
            {
                float q = 2f * k / (n - 1) - 1f, a = q * Mathf.PI * (n - 1) / n;
                Vector3 e = corners == 0 ? z * q : x * Mathf.Cos(a) + z * Mathf.Sin(a), foot = p + d * (h == 0 ? -0.3f * w : len - 0.3f * w * Mathf.Max(0f, Vector3.Dot(e, x)));
                var v = new Vertex { pos = foot, normal = (corners == 0 ? x * 0.35f + e * 0.6f + d * 1.2f : e + d * (0.7f + 0.5f * h)).normalized, uv = new Vector2(0.35f, 0.45f + 0.55f * h), part = (float)Part.Leaf };
                if (corners == 0) v.side = e * (w * (1f - 0.35f * h)); else v.pos += e * (w * (1f - 0.22f * h));
                o.v.Add(v);
            }
        for (int k = 0; k + 1 < n; k++) { o.t.Add(b + k); o.t.Add(b + k + 1); o.t.Add(b + k + n); o.t.Add(b + k + 1); o.t.Add(b + k + n + 1); o.t.Add(b + k + n); }
        for (int k = 2; k < n; k++) { o.t.Add(b + n); o.t.Add(b + n + k - 1); o.t.Add(b + n + k); }
    }

    // ---- black coral tree (Antipathes): size = its height ----

    // A dark crooked trunk, limbs to all sides, each spread out in a plane of its own, fine twigs on both sides of every branch.
    static void BlackCoral(Shape o, int lod, int kind)
    {
        int id = 20000 + 5000 * kind, limbs = 7 + kind % 2, steps = lod == 0 ? 6 : lod == 1 ? 3 : 2;
        const int fine = 12;
        Vector3[] Way(Vector3 p, Vector3 d, float len, float lift, float crook, int s)
        {
            var w = new Vector3[fine + 1];
            float a = 6.28f * U(s, 211), c = 6.28f * U(s, 212);
            for (int i = 0; i <= fine; i++)
            {
                w[i] = p;
                float f = (float)i / fine;
                d = (d + Vector3.up * (lift / fine) + new Vector3(Mathf.Sin(9f * f + a), 0.4f * Mathf.Sin(13f * f + c), Mathf.Cos(8f * f + c)) * (crook / fine)).normalized;
                p += d * (len / fine);
            }
            return w;
        }
        Vector3 On(Vector3[] w, float f) { float g = Mathf.Clamp01(f) * fine; int i = Mathf.Min((int)g, fine - 1); return Vector3.Lerp(w[i], w[i + 1], g - i); }
        Vector3 Along(Vector3[] w, float f) { int i = Mathf.Clamp((int)(f * fine), 0, fine - 1); return (w[i + 1] - w[i]).normalized; }
        void Wood(Vector3[] w, int n, float r0, float r1, int sides, Part part)
        {
            var p = new Vector3[n + 1]; var r = new float[n + 1];
            for (int i = 0; i <= n; i++) { p[i] = On(w, (float)i / n); r[i] = Mathf.Lerp(r0, r1, (float)i / n); }
            Tube(o, p, r, sides, 0f, 0f, 0f, part);
        }

        var trunk = Way(new Vector3(0f, -0.06f, 0f), Dir(6.28f * U(id, 213), 1.38f), 0.56f, 0.2f, 1.7f, id);
        Wood(trunk, steps + 1, lod == 2 ? 0.026f : 0.021f, 0.008f, lod == 0 ? 7 : lod == 1 ? 4 : 3, Part.Stem);
        for (int k = 0; k <= limbs; k++)
        {
            int s = id + 200 * (k + 1);
            bool leader = k == limbs;
            float f = leader ? 1f : Mathf.Lerp(kind == 2 ? 0.1f : 0.2f, 0.95f, (k + 0.5f * U(s, 214)) / limbs), a = k * 2.4f + R(s, 215, -0.5f, 0.5f), len = leader ? 0.42f : Mathf.Lerp(0.8f, 0.5f, f) * R(s, 216, 0.78f, 1.12f);
            Vector3 dir = leader ? Along(trunk, 0.99f) : Dir(a, Mathf.Lerp(0.2f, 0.75f, f) + R(s, 217, -0.18f, 0.18f));
            var limb = Way(On(trunk, f), dir, len, 0.8f, 1.6f, s);
            Wood(limb, steps, lod == 2 ? 0.014f : 0.0095f, lod == 2 ? 0.005f : 0.0015f, lod == 0 ? 4 : 3, Part.Stem);
            // the limb's plane: along it and across, tipped a little to one side
            Vector3 across = (Dir(a + 1.5708f, 0f) + Vector3.up * R(s, 218, -0.35f, 0.35f)).normalized;
            int many = lod == 2 ? 7 : 12;
            for (int m = 0; m < many; m++)
            {
                int t = s + 1 + (lod == 2 ? m * 12 / 7 : m);
                float g = Mathf.Lerp(0.14f, 1f, (m + 0.5f) / many), sg = (m & 1) == 0 ? 1f : -1f, l = len * Mathf.Lerp(0.55f, 0.22f, g) * R(t, 219, 0.7f, 1.2f);
                Vector3 e = Along(limb, g), up = Vector3.Cross(across, e).normalized, d = (e * 0.75f + across * (sg * R(t, 220, 0.7f, 1.1f)) + up * R(t, 221, -0.35f, 0.35f)).normalized;
                var branch = Way(On(limb, g), d, l, 0.7f, 1.0f, t + 60);
                int bits = lod == 0 ? 4 : lod == 1 ? 2 : 1;
                var p = new Vector3[bits + 1]; var q = new Vector3[bits + 1]; var w = new float[bits + 1];
                Vector3 lie = Vector3.Cross(up, d).normalized;
                lie = (lie + up * R(t, 222, -0.8f, 0.8f)).normalized;
                for (int i = 0; i <= bits; i++) { float h = (float)i / bits; p[i] = On(branch, h); q[i] = lie; w[i] = Mathf.Lerp(0.0042f, 0.0018f, h) * (lod == 0 ? 1f : lod == 1 ? 1.5f : 2.6f); }
                Strip(o, p, q, w, 0f, 0f, 0f, Part.Leaf, null, 0f, 0.1f);
                int twigs = lod == 0 ? (l > 0.2f ? 13 : 9) : lod == 1 ? 5 : 2;
                for (int j = 0; j < twigs; j++)
                {
                    int v = t * 31 + 7 * (int)((j + 0.5f) * 13f / twigs);
                    float h = Mathf.Lerp(0.08f, 1f, (j + 0.5f) / twigs), tg = (j & 1) == 0 ? 1f : -1f, tl = R(v, 223, 0.075f, 0.135f) * (1.15f - 0.45f * h) * (lod == 2 ? 1.5f : lod == 1 ? 1.2f : 1f);
                    Vector3 be = Along(branch, h), wd = (be * 1.0f + Vector3.Cross(up, be).normalized * (tg * 0.9f) + up * R(v, 224, -0.65f, 0.65f) + Vector3.up * 0.2f).normalized;
                    Vector3 from = On(branch, h), ws = Vector3.Cross(wd, Dir(6.28f * U(v, 225), 0.3f)).normalized;
                    Tri(o, from, from + wd * tl, ws, lod == 0 ? 0.0023f : lod == 1 ? 0.0065f : 0.011f, Part.Leaf, 0.35f, 1f);
                    if (lod == 0)
                        for (int y = j & 1; y < 2; y++)
                        {
                            Vector3 yd = (wd + ws * (y == 0 ? 0.8f : -0.8f) + Vector3.up * 0.2f).normalized;
                            Tri(o, from + wd * (tl * (0.3f + 0.3f * y)), from + wd * (tl * (0.3f + 0.3f * y)) + yd * (0.55f * tl), Vector3.Cross(yd, up).normalized, 0.0017f, Part.Leaf, 0.6f, 1f);
                        }
                }
            }
        }
    }

    // ---- giant water lily (Victoria): size = the pad's radius ----

    // A great round pad with an upright rim that two notches break, a red underside braced by ribs, and the stalk to the bed.
    static void GiantPad(Shape o, int lod)
    {
        const float round = 6.283185f, spokes = 16f;
        float Notch(float a) { float d = Mathf.Abs(Mathf.Sin(0.5f * (a - 0.0654f) * 2f)); return Smooth01(0.02f, 0.11f, d); }
        // s: 0..1 over the floor, on to 2 up the rim
        Vector3 Skin(float a, float s, float off)
        {
            float w = 1f + 0.018f * Mathf.Sin(2f * a + 0.6f) + 0.012f * Mathf.Sin(3f * a + 2f), floor = Mathf.Min(s, 1f), up = Mathf.Clamp01(s - 1f), high = (0.14f + 0.011f * Mathf.Sin(3f * a + 1f) + 0.006f * Mathf.Sin(11f * a)) * Mathf.Lerp(0.2f, 1f, Notch(a));
            float r = 0.93f * floor + 0.055f * Mathf.Sin(1.5708f * up) + off * (0.3f + 0.7f * up), y = high * Mathf.Pow(up, 1.5f) + 0.006f * Mathf.Sin(5f * a + 7f * floor) * floor - off * (1f - Smooth01(0.4f, 1f, up));
            return new Vector3(Mathf.Cos(a) * r * w, y, Mathf.Sin(a) * r * w);
        }
        Vector2 Veins(float a, float s) { float f = a * spokes / round; f -= Mathf.Floor(f); return new Vector2(lod == 0 ? 1f - Mathf.Abs(1f - 2f * f) : 0.3f, s < 1.01f ? 0.55f * s : Mathf.Lerp(0.55f, 1f, s - 1f)); }
        int cols = lod == 0 ? 48 : lod == 1 ? 24 : 16;
        Sheet(o, (a, s) => Skin(a, s, 0f), 0f, round, cols, lod == 0 ? new[] { 0.003f, 0.35f, 0.7f, 1f, 1.45f, 2f } : lod == 1 ? new[] { 0.003f, 0.6f, 1f, 2f } : new[] { 0.003f, 1f, 2f }, Part.Leaf, Veins);
        if (lod == 2) return;
        Sheet(o, (a, s) => Skin(a, s, 0.013f), 0f, round, cols, lod == 0 ? new[] { 0.003f, 0.5f, 1f, 1.45f, 2f } : new[] { 0.003f, 1f, 2f }, Part.Stem, (a, s) => new Vector2(0.3f, s), true);
        // the ribs: upright fins, high at the stalk and low at the rim, forking once
        void Fin(float a0, float r0, float h0, float a1, float r1, float h1)
        {
            Vector3 p = new(Mathf.Cos(a0) * r0, -0.013f - h0, Mathf.Sin(a0) * r0), q = new(Mathf.Cos(a1) * r1, -0.013f - h1, Mathf.Sin(a1) * r1);
            Strip(o, new[] { p, q }, new[] { Vector3.up, Vector3.up }, new[] { h0, h1 }, 0f, 0f, 0f, Part.Tip);
        }
        const int main = 8;
        for (int k = 0; k < main; k++)
        {
            float a = (k + R(k, 231, -0.12f, 0.12f)) * round / main, d = round / main;
            if (lod == 1) { Fin(a, 0.03f, 0.036f, a, 0.9f, 0.008f); continue; }
            Fin(a, 0.03f, 0.036f, a, 0.3f, 0.029f);
            for (int g = -1; g <= 1; g += 2)
            {
                Fin(a, 0.3f, 0.027f, a + g * 0.22f * d, 0.6f, 0.018f);
                for (int h = -1; h <= 1; h += 2) Fin(a + g * 0.22f * d, 0.6f, 0.017f, a + (g * 0.25f + h * 0.115f) * d, 0.92f, 0.007f);
            }
        }
        if (lod == 0)
            for (int g = 0; g < 4; g++)
            {
                int n = 12 + 6 * g;
                float r = 0.24f + 0.19f * g, h = 0.02f - 0.0035f * g;
                for (int k = 0; k < n; k++) Fin(k * round / n, r, h, (k + 1) * round / n, r, h);
            }
        Tube(o, new[] { new Vector3(0.34f, 0f, 0.14f), new Vector3(0.13f, 0f, 0.03f), new Vector3(0f, -0.02f, 0f) }, new[] { 0.034f, 0.031f, 0.036f }, lod == 0 ? 5 : 3, 0f, 0f, 0f, Part.Stem, new[] { -1f, -0.45f, 0f });
    }
}

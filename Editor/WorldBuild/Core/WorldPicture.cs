using System;

namespace WorldBuild
{
    // The map of a build as RGBA bytes, first row south, and what lies at a point.
    public static class WorldPicture
    {
        public static readonly string[] Layers = { "Land", "Rivers", "Water kinds", "Sand", "Canyon rock", "Dolomite rock", "Rain", "Temperature", "Volcanism", "Plates" };
        static readonly string[] Kinds = { "land", "open sea", "inland sea", "lake", "river", "delta channel" };
        struct C { public float r, g, b; public C(float r, float g, float b) { this.r = r; this.g = g; this.b = b; } public static C Mix(C a, C b, float t) { t = t < 0f ? 0f : t > 1f ? 1f : t; return new C(a.r + (b.r - a.r) * t, a.g + (b.g - a.g) * t, a.b + (b.b - a.b) * t); } public static C operator *(C a, float k) => new C(a.r * k, a.g * k, a.b * k); }

        static int LandAt(Land l, World w, int i) => Math.Min((int)((i / w.size.W + 0.5f) * w.cell / l.cell), l.size.H - 1) * l.size.W + Math.Min((int)((i % w.size.W + 0.5f) * w.cell / l.cell), l.size.W - 1);

        public static byte[] Paint(BuildResult r, Land land, int layer)
        {
            var w = r.world; Size s = w.size; int W = s.W, H = s.H; float[] z = w.height; byte[] kind = r.water.kind; var o = new byte[4 * s.N]; C blue = new C(0.12f, 0.32f, 0.52f), grey = new C(0.62f, 0.62f, 0.60f);
            Rows.Run(H, (a, b) =>
            {
                for (int i = a * W; i < b * W; i++)
                {
                    int x = i % W, y = i / W; float h = z[i], gx = (z[x + 1 < W ? i + 1 : i] - z[x > 0 ? i - 1 : i]) / (2f * w.cell), gz = (z[y + 1 < H ? i + W : i] - z[y > 0 ? i - W : i]) / (2f * w.cell), shade = Math.Min(Math.Max((gx * 0.5f - gz * 0.5f + 0.7071f) / (float)Math.Sqrt(1f + gx * gx + gz * gz), 0f), 1.3f) * 0.95f + 0.35f;
                    bool sea = kind[i] == 1 || kind[i] == 2; C c = C.Mix(new C(0.16f, 0.38f, 0.52f), new C(0.02f, 0.07f, 0.15f), -h / 600f);
                    if (!sea && layer <= 1)
                    {
                        c = C.Mix(new C(0.72f, 0.62f, 0.40f), new C(0.30f, 0.47f, 0.20f), (w.rain[i] - 0.25f) / 0.3f); c = C.Mix(c, new C(0.45f, 0.40f, 0.37f), (h - 900f) / 900f); c = C.Mix(c, new C(0.93f, 0.95f, 0.98f), (0.22f - w.temperature[i] + (h - 1500f) / 9000f) / 0.08f); c = C.Mix(c, new C(0.85f, 0.76f, 0.55f), w.sand[i]);
                        if (layer == 1) c = C.Mix(grey, new C(0.05f, 0.25f, 0.75f), (float)Math.Log10(Math.Max(w.flow[i], 1f)) / 3f - 5f / 3f); c = c * shade; if (kind[i] >= 3) c = blue;
                    }
                    else if (layer == 2) c = kind[i] == 0 ? grey * shade : kind[i] == 1 ? new C(0.10f, 0.25f, 0.45f) : kind[i] == 2 ? new C(0.15f, 0.55f, 0.60f) : kind[i] == 3 ? new C(0.25f, 0.60f, 0.95f) : kind[i] == 4 ? new C(0.10f, 0.20f, 0.90f) : new C(0.80f, 0.25f, 0.75f);
                    else if (layer >= 3 && !(sea && layer != 9 && layer != 8))
                    {
                        int l = LandAt(land, w, i); float v = layer == 3 ? w.sand[i] : layer == 4 ? w.canyon[i] : layer == 5 ? w.dolomite[i] : layer == 6 ? w.rain[i] : layer == 7 ? w.temperature[i] : layer == 8 ? land.volcanism[l] : 0f;
                        C full = layer == 3 ? new C(0.95f, 0.80f, 0.40f) : layer == 4 ? new C(0.75f, 0.25f, 0.10f) : layer == 5 ? new C(0.95f, 0.85f, 0.70f) : layer == 6 ? new C(0.05f, 0.30f, 0.80f) : new C(0.95f, 0.15f, 0.05f);
                        if (layer == 7) c = v < 0.5f ? C.Mix(new C(0.20f, 0.35f, 0.90f), new C(0.95f, 0.95f, 0.80f), 2f * v) : C.Mix(new C(0.95f, 0.95f, 0.80f), new C(0.90f, 0.20f, 0.10f), 2f * v - 1f); else if (layer == 9) c = land.plate == null ? grey : Hue((int)land.plate[l]); else c = C.Mix(layer == 8 && sea ? c : layer == 5 ? new C(0.35f, 0.36f, 0.38f) : grey, full, v);
                        c = c * (sea ? 0.6f : shade);
                    }
                    int k = 4 * i; o[k] = B(c.r); o[k + 1] = B(c.g); o[k + 2] = B(c.b); o[k + 3] = 255;
                }
            });
            return o;
        }
        static byte B(float v) => (byte)(Math.Min(Math.Max(v, 0f), 1f) * 255f + 0.5f);
        static C Hue(int k) { double t = k * 0.61803398875 * 2 * Math.PI; return new C((float)(0.6 + 0.3 * Math.Cos(t)), (float)(0.6 + 0.3 * Math.Cos(t - 2.0944)), (float)(0.6 + 0.3 * Math.Cos(t + 2.0944))); }

        public static string Describe(BuildResult r, Land land, int i)
        {
            var w = r.world; int l = LandAt(land, w, i), k = r.water.kind[i]; string t = $"{Kinds[k]}, {w.height[i]:0} m"; if (k == 3) t += $", {w.filled[i] - w.height[i]:0} m deep"; if (k >= 4) t += $", {r.water.width[i]:0} m wide";
            return t + $"   |   {(i % w.size.W + 0.5f) * w.cell / 1000f:0.0} km east, {(i / w.size.W + 0.5f) * w.cell / 1000f:0.0} km north   |   rain {w.rain[i]:0.00}, temperature {w.temperature[i]:0.00}, volcanism {land.volcanism[l]:0.00}" + (land.plate != null ? $", plate {land.plate[l]:0}" : "");
        }
    }
}

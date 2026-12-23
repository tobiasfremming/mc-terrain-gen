// Reads baked plants (PlantPrototypeSet .asset, text) and draws them from the side in plain C#: the snow half of the impostor atlases without the Editor.
//   trees bake  <set.asset> <out.bin> [v]                     frames x variants pictures of 64 px: share of snow, cover
//   trees draw  <set.asset> <variant> <lod> <frame> <w> <h> <ss> <out.bin>   per sample: normal (towards the eye) xyz, albedo rgb, not-glowing, cover
using System; using System.Collections.Generic; using System.IO; using System.Linq; using System.Numerics; using System.Threading.Tasks;
class M { public Vector3[] p, n; public Vector4[] c; public int[] ix; public Vector3 min, max; }
static class Trees
{
    static byte[] Hex(string s) { s = s.Trim(); return Convert.FromHexString(s); }
    static float Lin(float s) => s <= .04045f ? s / 12.92f : MathF.Pow((s + .055f) / 1.055f, 2.4f);
    static (List<M[]> v, List<(Vector3, Vector3)> b) Read(string file)
    {
        var meshes = new Dictionary<string, M>(); var lods = new List<List<string>>(); var bounds = new List<(Vector3, Vector3)>(); string id = null; string kind = null; bool inLods = false; Vector3 cen = default;
        byte[] ib = null; int fmt = 1, nv = 0; var ch = new List<(int s, int o, int f, int d)>(); int st = 0, of = 0, fo = 0;
        Vector3 V(string l) { var q = l.Substring(l.IndexOf('{')).Trim('{', '}', ' ').Split(','); return new Vector3(float.Parse(q[0].Split(':')[1]), float.Parse(q[1].Split(':')[1]), float.Parse(q[2].Split(':')[1])); }
        foreach (var l in File.ReadLines(file))
        {
            if (l.StartsWith("--- !u!")) { kind = l.Substring(7).Split(' ')[0]; id = l.Substring(l.IndexOf('&') + 1).Split(' ')[0]; ch.Clear(); inLods = false; continue; }
            if (kind == "43")
            {
                if (l.StartsWith("  m_IndexFormat:")) fmt = int.Parse(l.Split(':')[1]);
                else if (l.StartsWith("  m_IndexBuffer:")) ib = Hex(l.Substring(16));
                else if (l.StartsWith("    m_VertexCount:")) nv = int.Parse(l.Split(':')[1]);
                else if (l.StartsWith("    - stream:")) st = int.Parse(l.Split(':')[1]);
                else if (l.StartsWith("      offset:")) of = int.Parse(l.Split(':')[1]);
                else if (l.StartsWith("      format:")) fo = int.Parse(l.Split(':')[1]);
                else if (l.StartsWith("      dimension:")) ch.Add((st, of, fo, int.Parse(l.Split(':')[1]) & 15));
                else if (l.StartsWith("    _typelessdata:"))
                {
                    var d = Hex(l.Substring(18)); int stride = nv > 0 ? d.Length / nv : 0; var m = new M { p = new Vector3[nv], n = new Vector3[nv], c = new Vector4[nv] };
                    m.min = new Vector3(1e9f); m.max = -m.min;
                    for (int i = 0; i < nv; i++)
                    {
                        Vector3 F(int o) => new Vector3(BitConverter.ToSingle(d, o), BitConverter.ToSingle(d, o + 4), BitConverter.ToSingle(d, o + 8));
                        int a = i * stride; m.p[i] = F(a + ch[0].o); if (ch[1].d > 0) m.n[i] = F(a + ch[1].o); m.min = Vector3.Min(m.min, m.p[i]); m.max = Vector3.Max(m.max, m.p[i]);
                        m.c[i] = ch[3].d > 0 ? new Vector4(d[a + ch[3].o], d[a + ch[3].o + 1], d[a + ch[3].o + 2], d[a + ch[3].o + 3]) / 255f : Vector4.One;
                    }
                    m.ix = fmt == 1 ? Enumerable.Range(0, ib.Length / 4).Select(i => BitConverter.ToInt32(ib, i * 4)).ToArray() : Enumerable.Range(0, ib.Length / 2).Select(i => (int)BitConverter.ToUInt16(ib, i * 2)).ToArray();
                    meshes[id] = m;
                }
            }
            else if (kind == "114")
            {
                if (l.StartsWith("    lods:")) { inLods = true; lods.Add(new List<string>()); }
                else if (inLods && l.StartsWith("    - {fileID:")) lods[^1].Add(l.Split(':')[1].Split(',')[0].Trim(' ', '}'));
                else if (l.StartsWith("    bounds:")) inLods = false;
                else if (l.StartsWith("      m_Center:")) cen = V(l);
                else if (l.StartsWith("      m_Extent:")) bounds.Add((cen - V(l), cen + V(l)));
            }
        }
        return (lods.Select(x => x.Select(k => meshes[k]).ToArray()).ToList(), bounds);
    }
    // The card of PlantPrototypeBaker.BakeImpostors: same reach, same frames.
    static (float r, float y0, float y1) Card((Vector3 a, Vector3 b) q)
    {
        float r = 0; for (int c = 0; c < 4; c++) { float x = (c & 1) == 0 ? q.a.X : q.b.X, z = (c & 2) == 0 ? q.a.Z : q.b.Z; r = MathF.Max(r, MathF.Sqrt(x * x + z * z)); }
        float h = MathF.Max(q.b.Y - q.a.Y, 1e-3f); return (MathF.Max(r, 1e-3f) * 1.04f, q.a.Y - .02f * h, q.b.Y + .02f * h);
    }
    // w x h samples, row 0 at the bottom; 8 floats each
    static float[] Draw(M m, (float r, float y0, float y1) k, int frame, int w, int h)
    {
        float a = frame * MathF.PI / 6f; var dir = new Vector3(MathF.Sin(a), 0, MathF.Cos(a)); var right = Vector3.Cross(dir, Vector3.UnitY);   // left-handed: cross(up, forward) with forward = -dir
        var z = new float[w * h]; Array.Fill(z, -1e9f); var o = new float[w * h * 8]; float sx = w / (2 * k.r), sy = h / (k.y1 - k.y0);
        for (int t = 0; t + 2 < m.ix.Length; t += 3)
        {
            int ia = m.ix[t], ib = m.ix[t + 1], ic = m.ix[t + 2]; Vector3 A = m.p[ia], B = m.p[ib], C = m.p[ic];
            float ax = (Vector3.Dot(A, right) + k.r) * sx, ay = (A.Y - k.y0) * sy, bx = (Vector3.Dot(B, right) + k.r) * sx, by = (B.Y - k.y0) * sy, cx = (Vector3.Dot(C, right) + k.r) * sx, cy = (C.Y - k.y0) * sy;
            float area = (bx - ax) * (cy - ay) - (by - ay) * (cx - ax); if (MathF.Abs(area) < 1e-9f) continue;
            bool front = Vector3.Dot(Vector3.Cross(B - A, C - A), dir) > 0; float az = Vector3.Dot(A, dir), bz = Vector3.Dot(B, dir), cz = Vector3.Dot(C, dir);
            int x0 = Math.Max(0, (int)MathF.Floor(MathF.Min(ax, MathF.Min(bx, cx)))), x1 = Math.Min(w - 1, (int)MathF.Ceiling(MathF.Max(ax, MathF.Max(bx, cx)))), y0 = Math.Max(0, (int)MathF.Floor(MathF.Min(ay, MathF.Min(by, cy)))), y1 = Math.Min(h - 1, (int)MathF.Ceiling(MathF.Max(ay, MathF.Max(by, cy))));
            for (int y = y0; y <= y1; y++) for (int x = x0; x <= x1; x++)
            {
                float px = x + .5f, py = y + .5f, wa = ((bx - px) * (cy - py) - (by - py) * (cx - px)) / area, wb = ((cx - px) * (ay - py) - (cy - py) * (ax - px)) / area, wc = 1 - wa - wb;
                if (wa < 0 || wb < 0 || wc < 0) continue;
                float d = wa * az + wb * bz + wc * cz; int i = y * w + x; if (d <= z[i]) continue; z[i] = d;
                var n = Vector3.Normalize(wa * m.n[ia] + wb * m.n[ib] + wc * m.n[ic]); if (!front) n = -n; var c = wa * m.c[ia] + wb * m.c[ib] + wc * m.c[ic];
                o[i * 8] = n.X; o[i * 8 + 1] = n.Y; o[i * 8 + 2] = n.Z; o[i * 8 + 3] = Lin(c.X); o[i * 8 + 4] = Lin(c.Y); o[i * 8 + 5] = Lin(c.Z); o[i * 8 + 6] = c.W; o[i * 8 + 7] = 1;
            }
        }
        return o;
    }
    static float Step(float a, float b, float x) { x = Math.Clamp((x - a) / (b - a), 0, 1); return x * x * (3 - 2 * x); }
    static void Save(string f, float[] a) { var b = new byte[a.Length * 4]; Buffer.BlockCopy(a, 0, b, 0, b.Length); File.WriteAllBytes(f, b); }
    static void Main(string[] a)
    {
        System.Globalization.CultureInfo.DefaultThreadCurrentCulture = System.Globalization.CultureInfo.InvariantCulture;
        var (v, b) = Read(a[1]);
        if (a[0] == "draw") { int I(int i) => int.Parse(a[i]); Save(a[8], Draw(v[I(2)][Math.Min(I(3), v[I(2)].Length - 1)], Card(b[I(2)]), I(4), I(5) * I(7), I(6) * I(7))); return; }
        const int F = 64, SS = 6, N = 12; var o = new float[v.Count * N * F * F * 2]; var share = new double[3, 4]; object gate = new();
        Parallel.For(0, v.Count * N, j =>
        {
            int vi = j / N, fr = j % N; var k = Card(b[vi]);
            for (int l = 0; l < v[vi].Length; l++)
            {
                var g = Draw(v[vi][l], k, fr, F * SS, F * SS); double s = 0, all = 0, flat = 0, up = 0;
                for (int i = 0; i < F * SS * F * SS; i++)
                {
                    if (g[i * 8 + 7] == 0) continue;
                    float ny = g[i * 8 + 1], w = Step(.05f, .6f, ny) * Math.Clamp(10 * g[i * 8 + 6], 0, 1); s += w; all++;
                    var n = Vector3.Lerp(new Vector3(g[i * 8], ny, g[i * 8 + 2]), Vector3.UnitY, .7f); flat += Step(.05f, .6f, n.Y / MathF.Max(n.Length(), 1e-6f)); up += ny;
                    if (l == 0) { int y = i / (F * SS) / SS, x = i % (F * SS) / SS, q = (((vi * F + y) * N * F) + fr * F + x) * 2; o[q] += w; o[q + 1]++; }
                }
                lock (gate) { share[l, 0] += s; share[l, 1] += all; share[l, 2] += flat; share[l, 3] += up; }
            }
        });
        Save(a[2], o); if (a.Length > 3) Console.WriteLine(v.Count + " " + string.Join(" ", Enumerable.Range(0, 3).Select(l => $"{share[l, 0] / share[l, 1]:f3} {share[l, 2] / share[l, 1]:f3} {share[l, 1] / share[0, 1]:f2}")));
    }
}

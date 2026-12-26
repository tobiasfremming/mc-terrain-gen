using UnityEngine;

// WorldGround as a field of the terrain (MCChunkManager): what the chunks of the World scene are made from. Meshed on the CPU, like every field without a compute twin.
public sealed class WorldGroundField : HeightDensityField
{
    [System.NonSerialized] public WorldGround ground; [System.NonSerialized] public GroundType[] types;      // in the order of SiteGround
    public override float HeightAt(float x, float z, float filterWidth) => ground != null ? ground.Under(x, z, filterWidth) : 0f;
    public override bool TryGetHeightBounds(out float minH, out float maxH) { minH = -12000f; maxH = 12000f; if (ground == null) return false; minH = ground.sites.world.low - 60f; maxH = ground.sites.world.high + 500f; return true; }
    public override bool TryGetEmptySkip(Vector3 boxMin, Vector3 boxMax) => ground != null && ground.Misses(boxMin, boxMax);
    GroundType Type(Vector3 p) { if (ground == null || types == null) return null; int k = (int)ground.KindAt(p); return k < types.Length ? types[k] : null; }
    public override GroundType GroundAt(Vector3 p, Vector3 normal) => Type(p);
    public override float SurfaceHardness(Vector3 p) { var t = Type(p); return t != null ? t.hardness : 0f; }
    public override float GroundPrint(Vector3 p, Vector3 normal) { var t = Type(p); return t != null ? t.Print : base.GroundPrint(p, normal); }
    protected override void OnValidate() { }

    // ---- the landforms of rock (RockForm): solid is what is under the ground or in the rock
    static float Solid(RockForm f, float under, Vector3 p, float x, float z, float level, float land, float fw) => Mathf.Max(under - p.y, p.y - level > f.Roof(x, z) + 2f ? -1e6f : -f.Rock(new Vector3(x, p.y - level, z), land, fw, out _));
    // Where the time of the workers goes, in ticks: only while someone measures. 0 waiting for the card, 1 asking it, 2 whole grids, 3 single points not on the card, 4 colours not on the card; how many of each
    public static bool Measure; public static readonly long[] Spent = new long[5], Times = new long[5];
    static void Took(int what, long since) { System.Threading.Interlocked.Add(ref Spent[what], System.Diagnostics.Stopwatch.GetTimestamp() - since); System.Threading.Interlocked.Increment(ref Times[what]); }
    static long Now => Measure ? System.Diagnostics.Stopwatch.GetTimestamp() : 0L;
    public override float Sample(Vector3 p, float fw)
    {
        long since = Now; float r = Point(p, fw, out bool exact); if (since != 0L && exact) Took(3, since); return r;
    }
    float Point(Vector3 p, float fw, out bool exact)
    {
        exact = false; if (ground == null || ground.over) return -p.y; float h = ground.Under(p.x, p.z, fw); if (Kept(p, fw, out float near, out _)) return Mathf.Max(h - p.y, -near); var f = ground.FormAt(p.x, p.z, fw, out float x, out float z, out float level, out float land); exact = f != null; return f == null ? h - p.y : Solid(f, h, p, x, z, level, land, fw);
    }
    public override void AddDensityColumn(float wx, float wz, float yStart, float yStep, int count, float weight, float[] dest, int destIndex, int destStride, float fw) { for (int i = 0; i < count; i++) dest[destIndex + i * destStride] += weight * Sample(new Vector3(wx, yStart + i * yStep, wz), fw); }
    public override Vector3 Gradient(Vector3 p, float eps, float fw)
    {
        if (ground == null || ground.forms == null || ground.FormAt(p.x, p.z, fw, out _, out _, out _, out _) == null) return base.Gradient(p, eps, fw);
        return new Vector3(Sample(p + new Vector3(eps, 0f, 0f), fw) - Sample(p - new Vector3(eps, 0f, 0f), fw), Sample(p + new Vector3(0f, eps, 0f), fw) - Sample(p - new Vector3(0f, eps, 0f), fw), Sample(p + new Vector3(0f, 0f, eps), fw) - Sample(p - new Vector3(0f, 0f, eps), fw)) / (2f * eps);
    }
    // What the colours need to know of a point just over the surface: -1 ground, -0.875 ground with fallen stones, -0.75 ground that is green however steep, 0 bare rock .. 1 covered by what grows on it (WorldGround.shader)
    public override float SurfaceRidge(Vector3 p, float fw)
    {
        long since = Now; float r = Colour(p, fw, out bool exact); if (since != 0L && exact) Took(4, since); return r;
    }
    float Colour(Vector3 p, float fw, out bool exact)
    {
        exact = false; if (ground == null || ground.over) return -1f; var f = ground.FormAt(p.x, p.z, fw, out float x, out float z, out float level, out float land); if (f == null) return -1f; if (Kept(p, fw, out float near, out float grown)) { float up = p.y - ground.Under(p.x, p.z, fw); if (up < 1.5f * near || up < 4f * fw && Kept(new Vector3(p.x, p.y - up, p.z), fw, out float foot, out _) && foot > 0.05f) return f.Bed(x, z); return grown; } exact = true; var q = new Vector3(x, p.y - level, z); float g = q.y - f.Ground(x, z, land), r = f.Rock(q, land, fw, out float leaf); if (g < 1.5f * r) return f.Bed(x, z); if (g < 4f * fw && f.Rock(new Vector3(x, q.y - g, z), land, fw, out _) > 0.05f) return f.Bed(x, z); if (Mathf.Abs(r) < 0.3f) return leaf;
        float e = Mathf.Max(0.4f, 0.5f * fw); var n = new Vector3(f.Rock(q + new Vector3(e, 0f, 0f), land, fw, out _) - r, f.Rock(q + new Vector3(0f, e, 0f), land, fw, out _) - r, f.Rock(q + new Vector3(0f, 0f, e), land, fw, out _) - r); if (n.sqrMagnitude < 1e-6f) return leaf; f.Rock(q - n.normalized * r, land, fw, out leaf); return leaf;
    }

    const int kSkip = 4, kLoose = 800; [System.ThreadStatic] static float[] t_coarse;
    // As Sample, point for point near every surface; far from one only the sign is right. Then what hangs in the air goes
    public override void SampleGrid(Vector3 origin, int nx, int ny, int nz, float step, float[] dest) { long since = Now; var g = ground; g?.Filling(1); try { Fill(origin, nx, ny, nz, step, dest); } finally { g?.Filling(-1); if (since != 0L) Took(2, since); } }
    void Fill(Vector3 origin, int nx, int ny, int nz, float step, float[] dest)
    {
        if (ground != null && ground.over) { System.Array.Clear(dest, 0, nx * ny * nz); return; } base.SampleGrid(origin, nx, ny, nz, step, dest); if (ground == null || ground.forms == null || ground.forms.None) return; bool any = false;
        int cx = Mathf.Max(1, (nx + kSkip - 2) / kSkip), cy = Mathf.Max(1, (ny + kSkip - 2) / kSkip), cz = Mathf.Max(1, (nz + kSkip - 2) / kSkip), sx = cx + 1, sy = cy + 1; int need = sx * sy * (cz + 1); if (t_coarse == null || t_coarse.Length < need) t_coarse = new float[need]; var c = t_coarse; float safe = 5.5f * step + 1.5f;
        for (int k = 0; k <= cz && !any; k++) for (int i = 0; i <= cx && !any; i++) any = ground.FormAt(origin.x + Mathf.Min(i * kSkip, nx - 1) * step, origin.z + Mathf.Min(k * kSkip, nz - 1) * step, step, out _, out _, out _, out _) != null;
        System.Array.Fill(c, float.NaN, 0, need);      // worked out when first asked for: most of a chunk is deep in the ground or high over it
        float Coarse(int i, int j, int k)
        {
            ref float v = ref c[(k * sy + j) * sx + i]; if (!float.IsNaN(v)) return v; float wx = origin.x + Mathf.Min(i * kSkip, nx - 1) * step, wz = origin.z + Mathf.Min(k * kSkip, nz - 1) * step; var f = ground.FormAt(wx, wz, step, out float x, out float z, out float level, out float land);
            float y = origin.y + Mathf.Min(j * kSkip, ny - 1) * step - level; return v = f == null ? 0f : y > f.Roof(x, z) + safe ? 1e6f : f.Rock(new Vector3(x, y, z), land, step, out _);
        }
        if (!any) return; bool solid = false; if (ground.card != null && Card(origin, nx, ny, nz, step, dest, safe, ref solid)) { if (solid) Loose(origin, nx, ny, nz, step, dest); return; } if (ground.over) return;
        for (int iz = 0; iz < nz; iz++) for (int ix = 0; ix < nx; ix++)
        {
            float wx = origin.x + ix * step, wz = origin.z + iz * step; var f = ground.FormAt(wx, wz, step, out float x, out float z, out float level, out float land); if (f == null) continue; int bx = Mathf.Min(ix / kSkip, cx - 1), bz = Mathf.Min(iz / kSkip, cz - 1), was = -1; bool far = false; float value = 0f, roof = f.Roof(x, z);
            for (int iy = 0; iy < ny; iy++)
            {
                int at = (iz * ny + iy) * nx + ix; if (dest[at] > safe) continue;      // so deep in the ground that no rock can change its surface
                int by = Mathf.Min(iy / kSkip, cy - 1); if (by != was)
                {
                    was = by; float low = float.MaxValue, high = float.MinValue; for (int n = 0; n < 8; n++) { float v = Coarse(bx + (n & 1), by + (n >> 1 & 1), bz + (n >> 2)); low = Mathf.Min(low, v); high = Mathf.Max(high, v); } far = low > safe || high < -safe; value = low > safe ? low : high;
                }
                float wy = origin.y + iy * step; float r = far ? value : wy - level > roof + 2f ? 1e6f : f.Rock(new Vector3(x, wy - level, z), land, step, out _); if (-r > dest[at]) { dest[at] = -r; solid |= r < 0f; }
            }
        }
        if (solid) Loose(origin, nx, ny, nz, step, dest);
    }
    void Loose(Vector3 origin, int nx, int ny, int nz, float step, float[] dest) => LoosePieces.Drop(dest, nx, ny, nz, kLoose, (a, b, d) => Sample(new Vector3(origin.x + a * step, origin.y + b * step, origin.z + d * step), step));

    // ---- the same from the graphics card. A thread keeps the last chunk it had from there: its colours ask for the same rock again
    sealed class Kept_ { public WorldGround of; public Vector3 origin; public int nx, ny, nz; public float step; public uint[] rock; } [System.ThreadStatic] static Kept_ t_kept;
    bool Card(Vector3 origin, int nx, int ny, int nz, float step, float[] dest, float safe, ref bool solid)
    {
        long since = Now; var r = new RockCard.Request(nx * nz) { grid = true, origin = origin, nx = nx, ny = ny, nz = nz, spacing = step }; bool any = false; float top = origin.y + (ny - 1) * step;
        for (int iz = 0; iz < nz; iz++) for (int ix = 0; ix < nx; ix++) { if (!r.Put(ground, origin.x + ix * step, origin.z + iz * step, step)) { RockCard.Lent<RockCard.Spot>.Give(r.spots); return false; } var s = r.spots[r.count - 1]; any |= s.slot >= 0 && top - s.ground > -safe && origin.y <= r.squares[s.slot].Roof(s.x, s.z) + 2f; }
        if (since != 0L) Took(1, since); if (!any) { RockCard.Lent<RockCard.Spot>.Give(r.spots); return true; } since = Now; bool there = ground.card.Ask(r); if (there) { MeshWorkers.Aside(); try { there = r.Wait(2000); } finally { MeshWorkers.Back(); } } if (since != 0L) Took(0, since); if (!there) return false; var o = r.rock; for (int i = 0, n = nx * ny * nz; i < n; i++) { if (dest[i] > safe) continue; float d = RockCard.Near(o[i]); if (-d > dest[i]) { dest[i] = -d; solid |= d < 0f; } }
        bool keep = nx > 8 && ny > 8 && nz > 8; if (keep) { if (t_kept != null) RockCard.Lent<uint>.Give(t_kept.rock); t_kept = new Kept_ { of = ground, origin = origin, nx = nx, ny = ny, nz = nz, step = step, rock = o }; } r.Done(!keep); return true;
    }
    bool Kept(Vector3 p, float fw, out float near, out float leaf)
    {
        near = leaf = 0f; var c = t_kept; if (c == null || c.of != ground || c.step != fw) return false; float x = (p.x - c.origin.x) / fw, y = (p.y - c.origin.y) / fw, z = (p.z - c.origin.z) / fw; if (!(x >= 0f && y >= 0f && z >= 0f && x < c.nx - 1 && y < c.ny - 1 && z < c.nz - 1)) return false;
        int i = (int)x, j = (int)y, k = (int)z, at = (k * c.ny + j) * c.nx + i; x -= i; y -= j; z -= k; for (int n = 0; n < 8; n++) { uint v = c.rock[at + (n & 1) + (n >> 1 & 1) * c.nx + (n >> 2) * c.nx * c.ny]; float w = ((n & 1) != 0 ? x : 1f - x) * ((n & 2) != 0 ? y : 1f - y) * ((n & 4) != 0 ? z : 1f - z); near += w * RockCard.Near(v); leaf += w * RockCard.Leaf(v); } return true;
    }
}

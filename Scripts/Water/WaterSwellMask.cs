using System.Collections.Generic;
using UnityEngine;

// Where a swell body's water is, for its LOD grid (Task 12c): a grid over the body's plane, in body-relative
// plane metres (relative to SurfaceCentre, like the footprint mesh), with two channels:
//   coverage  1 where the water is drawn: the footprint's wet cells dilated by one cell (as BuildFootprintMesh),
//             or the ellipse. The water shader clips the camera-centred grid with it.
//   taper     0 at the shore (and at the grid border) rising to 1 once `shoreTaper` metres of water lie between
//             the cell and the nearest dry cell (4-connected cell distance): the swell calms towards the shore
//             instead of lifting crests through the bank.
// Built once per body (WaterSystem caches it per slot, rebuilt after Register/UpdateBody). Texel (x, y) is cell
// (x, y)'s centre; the GPU samples it bilinear with clamp, and SampleTaper mirrors that on the CPU.
public sealed class WaterSwellMask
{
    public int width, height;
    public float cellSize;
    public Vector2 origin;      // plane coords (m, relative to SurfaceCentre) of cell (0,0)'s min corner
    public float[] coverage;    // width * height, row-major
    public float[] taper;

    public Vector2 Size => new Vector2(width * cellSize, height * cellSize);
    // xy = origin, zw = 1 / size: the shader's _OceanMaskRect.
    public Vector4 Rect => new Vector4(origin.x, origin.y, 1f / (width * cellSize), 1f / (height * cellSize));

    public static WaterSwellMask Build(in WaterBodyDesc d, float shoreTaper)
    {
        var f = d.footprint;
        if (f != null && f.wet != null && f.wetCount > 0) return FromFootprint(f, shoreTaper);
        return FromEllipse(d.radii, shoreTaper);
    }

    static WaterSwellMask FromFootprint(WaterFootprint f, float shoreTaper)
    {
        int w = f.width, h = f.height;
        var m = new WaterSwellMask { width = w, height = h, cellSize = f.cellSize, origin = f.OriginPlane,
                                     coverage = new float[w * h], taper = new float[w * h] };
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                if (!f.wet[y * w + x]) continue;
                for (int dy = -1; dy <= 1; dy++)
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        int qx = x + dx, qy = y + dy;
                        if (qx >= 0 && qy >= 0 && qx < w && qy < h) m.coverage[qy * w + qx] = 1f;
                    }
            }
        m.FillTaper(f.wet, shoreTaper);
        return m;
    }

    static WaterSwellMask FromEllipse(Vector2 radii, float shoreTaper)
    {
        float rx = Mathf.Max(0.01f, radii.x), ry = Mathf.Max(0.01f, radii.y);
        float c = Mathf.Max(rx, ry) / 48f;
        int w = Mathf.CeilToInt(2f * (rx + 2f * c) / c), h = Mathf.CeilToInt(2f * (ry + 2f * c) / c);
        var m = new WaterSwellMask { width = w, height = h, cellSize = c, origin = new Vector2(-0.5f * w * c, -0.5f * h * c),
                                     coverage = new float[w * h], taper = new float[w * h] };
        var wet = new bool[w * h];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                float u = (m.origin.x + (x + 0.5f) * c) / rx, v = (m.origin.y + (y + 0.5f) * c) / ry;
                bool inside = u * u + v * v <= 1f;
                wet[y * w + x] = inside;
                m.coverage[y * w + x] = inside ? 1f : 0f;
            }
        m.FillTaper(wet, shoreTaper);
        return m;
    }

    // Multi-source BFS from the dry cells (distance 0) and the grid border (outside counts as dry: distance 1 for
    // a wet border cell); taper = saturate(distance * cellSize / shoreTaper).
    void FillTaper(bool[] wet, float shoreTaper)
    {
        int w = width, h = height;
        var dist = new int[w * h];
        var queue = new Queue<int>();
        for (int i = 0; i < dist.Length; i++)
        {
            dist[i] = -1;
            if (!wet[i]) { dist[i] = 0; queue.Enqueue(i); }
        }
        for (int i = 0; i < dist.Length; i++)
        {
            int x = i % w, y = i / w;
            if (dist[i] < 0 && (x == 0 || y == 0 || x == w - 1 || y == h - 1)) { dist[i] = 1; queue.Enqueue(i); }
        }
        while (queue.Count > 0)
        {
            int i = queue.Dequeue();
            int x = i % w, y = i / w, nd = dist[i] + 1;
            if (x > 0 && dist[i - 1] < 0) { dist[i - 1] = nd; queue.Enqueue(i - 1); }
            if (x < w - 1 && dist[i + 1] < 0) { dist[i + 1] = nd; queue.Enqueue(i + 1); }
            if (y > 0 && dist[i - w] < 0) { dist[i - w] = nd; queue.Enqueue(i - w); }
            if (y < h - 1 && dist[i + w] < 0) { dist[i + w] = nd; queue.Enqueue(i + w); }
        }
        float inv = cellSize / Mathf.Max(0.01f, shoreTaper);
        for (int i = 0; i < dist.Length; i++) taper[i] = Mathf.Clamp01(Mathf.Max(0, dist[i]) * inv);
    }

    // Bilinear taper at plane coords (m, relative to SurfaceCentre), clamped at the edge texels, 0 outside the
    // mask: what the shader's OceanMaskAt(rel).y returns (up to its 8-bit storage).
    public float SampleTaper(Vector2 rel)
    {
        float u = (rel.x - origin.x) / (width * cellSize), v = (rel.y - origin.y) / (height * cellSize);
        if (u < 0f || v < 0f || u > 1f || v > 1f) return 0f;
        float tx = u * width - 0.5f, ty = v * height - 0.5f;
        int x0 = Mathf.FloorToInt(tx), y0 = Mathf.FloorToInt(ty);
        float fx = tx - x0, fy = ty - y0;
        float a = At(x0, y0), b = At(x0 + 1, y0), c = At(x0, y0 + 1), e = At(x0 + 1, y0 + 1);
        return Mathf.Lerp(Mathf.Lerp(a, b, fx), Mathf.Lerp(c, e, fx), fy);
    }

    float At(int x, int y)
    {
        x = Mathf.Clamp(x, 0, width - 1); y = Mathf.Clamp(y, 0, height - 1);
        return taper[y * width + x];
    }

    // R = coverage, G = taper (linear, bilinear, clamp, no mips).
    public Texture2D ToTexture()
    {
        var tex = new Texture2D(width, height, TextureFormat.RGBA32, false, true)
        {
            name = "WaterSwellMask", wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear, hideFlags = HideFlags.DontSave,
        };
        var px = new Color32[width * height];
        for (int i = 0; i < px.Length; i++)
            px[i] = new Color32((byte)Mathf.RoundToInt(coverage[i] * 255f), (byte)Mathf.RoundToInt(taper[i] * 255f), 0, 255);
        tex.SetPixels32(px);
        tex.Apply(false, true);
        return tex;
    }
}

using UnityEngine;

// CPU mirror of the grass Hi-Z occlusion (grass-ghost Task 9): the pyramid layout and reduction GrassHiZ.compute
// builds, and the tests CSSlotCull / CSCull run (GrassScatter.compute GrassHiZOccludedCore). Kept line for line with the
// HLSL so GrassHiZTests can prove the test conservative; GrassHiZFeature also uses Layout() to size the atlas.
//
// The pyramid is a mip atlas of R32F "farthest depth" (reversed-Z aware): level 0 is the camera depth reduced 2x2
// (ceil(w/2) x ceil(h/2)) at (0, 0); level k > 0 is level k-1 reduced 2x2 (ceil sizes, the odd last texel folds in by
// clamping), stacked in a column to the right of level 0. One texture, one UAV: no SRV/UAV hazard between mips.
// Level-L texel i covers level-0 texels [i 2^L, (i + 1) 2^L), so floor(t / 2^L) is always a covering texel.
public static class GrassHiZCpu
{
    public const int MaxMips = 16;   // = GRASS_HIZ_MAX_MIPS

    // Blade bounds for the occlusion test: centre halfway up the blade; the radius covers any pose whose tip stays
    // within one blade height of the root above the ground (1.118 h; 1.25 h for slack: wind lean, Bezier bend, the
    // static lean), plus the drawn (far-widened) width and the short blade's twin offset (GRASS_SECOND_OFFSET).
    public const float RadiusPerHeight = 1.25f;
    public const float TwinOffset = 0.06f;

    public static void BladeSphere(Vector3 root, Vector3 up, float height, float drawnWidth, out Vector3 centre, out float radius)
    {
        centre = root + up * (0.5f * height);
        radius = RadiusPerHeight * height + drawnWidth + TwinOffset;
    }

    // Shrub GPU system plan, Task 4: the tighter blade box CSCull now tests (GRASS_HIZ_BOX_RADIUS / _HALF). The same
    // assumption as the sphere (any pose keeps the tip within one blade height of the root, on the up side of the
    // ground: wind and sway push perpendicular to up, the static tilt is at most 90 deg) puts the blade inside the upper
    // hemisphere of radius h around the root; the box bounds the cylinder around up holding it: radius a = 1.12 h, half
    // height b = 0.56 h (axial -0.06 h .. 1.06 h), each + the drawn width + the twin offset, centred root + up h/2. Its
    // world AABB: e_i = b |u_i| + a sqrt(1 - u_i^2). The top drops from ~1.8 h to ~1.2 h above the root.
    public const float BoxRadiusPerHeight = 1.12f, BoxHalfHeightPerHeight = 0.56f;

    public static void BladeBox(Vector3 root, Vector3 up, float height, float drawnWidth, out Vector3 centre, out Vector3 extents)
    {
        float a = BoxRadiusPerHeight * height + drawnWidth + TwinOffset;
        float b = BoxHalfHeightPerHeight * height + drawnWidth + TwinOffset;
        centre = root + up * (0.5f * height);
        extents = new Vector3(BoxAxis(up.x, a, b), BoxAxis(up.y, a, b), BoxAxis(up.z, a, b));
    }

    static float BoxAxis(float u, float a, float b) => b * Mathf.Abs(u) + a * Mathf.Sqrt(Mathf.Max(0f, 1f - u * u));

    public sealed class Pyramid
    {
        public int depthWidth, depthHeight;   // the source depth (full res)
        public int atlasWidth, atlasHeight;
        public int mipCount;
        public readonly Vector4[] mips = new Vector4[MaxMips];   // xy atlas offset, zw size (texels)
        public float[] atlas;                                     // row-major, atlasWidth x atlasHeight
        public float At(int x, int y) => atlas[y * atlasWidth + x];
    }

    // Atlas layout for a depth of w x h. Returns the mip count.
    public static int Layout(int w, int h, Vector4[] mips, out int atlasWidth, out int atlasHeight)
    {
        int mw = Mathf.Max(1, (w + 1) / 2), mh = Mathf.Max(1, (h + 1) / 2);
        mips[0] = new Vector4(0, 0, mw, mh);
        int count = 1, x0 = mw, y = 0;
        while ((mw > 1 || mh > 1) && count < MaxMips)
        {
            mw = Mathf.Max(1, (mw + 1) / 2);
            mh = Mathf.Max(1, (mh + 1) / 2);
            mips[count++] = new Vector4(x0, y, mw, mh);
            y += mh;
        }
        atlasWidth = x0 + (count > 1 ? (int)mips[1].z : 0);
        atlasHeight = Mathf.Max((int)mips[0].w, y);
        return count;
    }

    // Reversed-Z: 1 near, 0 far, so the farther depth is the smaller.
    public static float Farther(float a, float b, bool reversed) => reversed ? Mathf.Min(a, b) : Mathf.Max(a, b);

    // CSHiZFirst + CSHiZReduce. depth is row-major w x h, row 0 = texture row 0.
    public static Pyramid Build(float[] depth, int w, int h, bool reversed)
    {
        var p = new Pyramid { depthWidth = w, depthHeight = h };
        p.mipCount = Layout(w, h, p.mips, out p.atlasWidth, out p.atlasHeight);
        p.atlas = new float[p.atlasWidth * p.atlasHeight];
        for (int l = 0; l < p.mipCount; l++)
        {
            Vector4 dst = p.mips[l];
            int sw = l == 0 ? w : (int)p.mips[l - 1].z, sh = l == 0 ? h : (int)p.mips[l - 1].w;
            int sx0 = l == 0 ? 0 : (int)p.mips[l - 1].x, sy0 = l == 0 ? 0 : (int)p.mips[l - 1].y;
            for (int y = 0; y < (int)dst.w; y++)
                for (int x = 0; x < (int)dst.z; x++)
                {
                    int ax = Mathf.Min(2 * x, sw - 1), bx = Mathf.Min(2 * x + 1, sw - 1);
                    int ay = Mathf.Min(2 * y, sh - 1), by = Mathf.Min(2 * y + 1, sh - 1);
                    float a, b, c, d;
                    if (l == 0) { a = depth[ay * w + ax]; b = depth[ay * w + bx]; c = depth[by * w + ax]; d = depth[by * w + bx]; }
                    else { a = p.At(sx0 + ax, sy0 + ay); b = p.At(sx0 + bx, sy0 + ay); c = p.At(sx0 + ax, sy0 + by); d = p.At(sx0 + bx, sy0 + by); }
                    p.atlas[((int)dst.y + y) * p.atlasWidth + (int)dst.x + x] = Farther(Farther(a, b, reversed), Farther(c, d, reversed), reversed);
                }
        }
        return p;
    }

    // CSCull's test (GrassHiZOccluded). viewProj = the GPU projection (GL.GetGPUProjectionMatrix(proj, false)) x view
    // of the frame the pyramid was built in; camForward its camera forward; margin (m) how far behind the occluder the
    // sphere's nearest point must be. Conservative: false whenever any part is off-screen, behind the camera or
    // through the near plane, or the footprint would need more than 2x2 texels.
    public static bool IsOccluded(Pyramid p, Matrix4x4 viewProj, Vector3 camForward, bool reversed, bool flipY,
                                  Vector3 centre, float radius, float margin) =>
        OccludedCore(p, viewProj, camForward, reversed, flipY, centre, new Vector3(radius, radius, radius), radius + margin);

    // Task 4: the same test for an axis-aligned box (GrassHiZOccludedBox). The nearest point is pulled by the box's
    // largest extent along the camera forward (dot(|fwd|, e)) + margin; the cube e = (r, r, r) pulls by more than the
    // sphere test's r, so IsOccluded keeps its own pull and stays bit-identical.
    public static bool IsOccludedBox(Pyramid p, Matrix4x4 viewProj, Vector3 camForward, bool reversed, bool flipY,
                                     Vector3 centre, Vector3 extents, float margin) =>
        OccludedCore(p, viewProj, camForward, reversed, flipY, centre, extents,
            Mathf.Abs(camForward.x) * extents.x + Mathf.Abs(camForward.y) * extents.y + Mathf.Abs(camForward.z) * extents.z + margin);

    // Task 4: CSSlotCull's test: the slot's world AABB grown by the blade pad on every axis (GrassSystem.Render uploads
    // exactly centre, extents + pad as _VisibleSlotBounds).
    public static bool IsSlotOccluded(Pyramid p, Matrix4x4 viewProj, Vector3 camForward, bool reversed, bool flipY,
                                      Bounds slot, float pad, float margin) =>
        IsOccludedBox(p, viewProj, camForward, reversed, flipY, slot.center, slot.extents + new Vector3(pad, pad, pad), margin);

    // = GrassHiZOccludedCore: the 8 corners centre +- extents give the screen rect and the depth; the 9th point,
    // centre - camForward x pull, only moves the depth.
    static bool OccludedCore(Pyramid p, Matrix4x4 viewProj, Vector3 camForward, bool reversed, bool flipY,
                             Vector3 centre, Vector3 extents, float pull)
    {
        if (p == null || p.mipCount <= 0 || p.depthWidth <= 0) return false;
        float mnx = float.MaxValue, mny = float.MaxValue, mxx = -float.MaxValue, mxy = -float.MaxValue;
        float nearD = reversed ? 0f : 1f;
        for (int k = 0; k < 9; k++)
        {
            Vector3 q = k < 8
                ? centre + Vector3.Scale(extents, new Vector3((k & 1) != 0 ? 1f : -1f, (k & 2) != 0 ? 1f : -1f, (k & 4) != 0 ? 1f : -1f))
                : centre - camForward * pull;
            Vector4 hc = viewProj * new Vector4(q.x, q.y, q.z, 1f);
            if (hc.w <= 1e-4f) return false;
            float nz = hc.z / hc.w;
            nearD = reversed ? Mathf.Max(nearD, nz) : Mathf.Min(nearD, nz);
            if (k == 8) break;   // the margin point only moves the depth, not the rect
            float nx = hc.x / hc.w, ny = hc.y / hc.w;
            if (flipY) ny = -ny;
            mnx = Mathf.Min(mnx, nx); mny = Mathf.Min(mny, ny);
            mxx = Mathf.Max(mxx, nx); mxy = Mathf.Max(mxy, ny);
        }
        if (reversed ? nearD >= 1f : nearD <= 0f) return false;            // through the near plane
        if (mnx < -1f || mny < -1f || mxx > 1f || mxy > 1f) return false;  // partly off-screen

        // Level-0 texel coordinates (level 0 is half the depth resolution), padded half a texel each side.
        float hx = p.depthWidth * 0.5f, hy = p.depthHeight * 0.5f;
        Vector4 m0 = p.mips[0];
        float t0x = Mathf.Max((mnx * 0.5f + 0.5f) * hx - 0.5f, 0f), t0y = Mathf.Max((mny * 0.5f + 0.5f) * hy - 0.5f, 0f);
        float t1x = Mathf.Min((mxx * 0.5f + 0.5f) * hx + 0.5f, m0.z - 0.001f), t1y = Mathf.Min((mxy * 0.5f + 0.5f) * hy + 0.5f, m0.w - 0.001f);
        float ext = Mathf.Max(t1x - t0x, t1y - t0y);
        int lvl = (int)Mathf.Ceil(Mathf.Log(Mathf.Max(ext, 1f), 2f));
        lvl = Mathf.Min(lvl, p.mipCount - 1);
        Vector4 m = p.mips[lvl];
        float sc = 1f / (1 << lvl);
        int ax = Mathf.Clamp((int)Mathf.Floor(t0x * sc), 0, (int)m.z - 1), ay = Mathf.Clamp((int)Mathf.Floor(t0y * sc), 0, (int)m.w - 1);
        int bx = Mathf.Clamp((int)Mathf.Floor(t1x * sc), 0, (int)m.z - 1), by = Mathf.Clamp((int)Mathf.Floor(t1y * sc), 0, (int)m.w - 1);
        if (bx - ax > 1 || by - ay > 1) return false;
        int ox = (int)m.x, oy = (int)m.y;
        float d = Farther(Farther(p.At(ox + ax, oy + ay), p.At(ox + bx, oy + ay), reversed),
                          Farther(p.At(ox + ax, oy + by), p.At(ox + bx, oy + by), reversed), reversed);
        return reversed ? nearD < d : nearD > d;
    }
}

#!/usr/bin/env python3
"""Side view of a shrub harness dump for the tree trace (GPU trees Task 7m): an OFFLINE APPROXIMATION of the Unity look,
drawn like the reference photo - orthographic, a level camera, a white background - so trace.py measures both alike.

  python render_side.py <dump.txt> <atlas.png> <azimuth deg> <out.png> [--px 240] [--ss 2]

The tree is drawn --ss x larger than --px (its height in pixels) and box-filtered down, like a small photo. The shading
is the 7h-7l plot raster's (Scratchpad render7l.py): z-buffered triangles, the atlas alpha cut at 0.5, a wrapped
Lambert sun + sky + translucency, the crown normals (crownNormalBlend / crownPuffiness about each card's lobe centre), the
baked cloud AO (hash bits 10-15) with the sun shadow and rim; species colours linear -> gamma. No shadow maps, SSAO or
fog. Frond / twig cards as 3 x 3 grids (the droop bends the spine), bark as camera-facing ribbons, loose leaves as
narrow quads. Env: LEAF_TOP / LEAF_UNDER (linear r,g,b), TRANS, BLEND, PUFF, SUNSH, RIM.
"""
import argparse, os
import numpy as np
from PIL import Image


def nrm(v):
    return v / (np.linalg.norm(v, axis=-1, keepdims=True) + 1e-12)


def load(path):
    D = {k: [] for k in 'SVLKFO'}
    for line in open(path):
        p = line.split()
        if p and p[0] in D:
            D[p[0]].append(list(map(float, p[1:])))
    return {k: np.array(v) for k, v in D.items()}


BG = np.array([0.965, 0.965, 0.965])
SUN = nrm(np.array([-0.8, 0.45, 0.25]))


class Ortho:
    def __init__(s, W, H, right, up, fwd, origin, scale):
        s.W, s.H, s.r, s.u, s.f, s.o, s.k = W, H, right, up, fwd, origin, scale
        s.z = np.full((H, W), np.inf)
        s.c = np.zeros((H, W, 3)); s.c[:] = BG

    def proj(s, P):
        d = P - s.o
        return np.stack([s.W / 2 + s.k * (d @ s.r), s.H - s.k * (d @ s.u), d @ s.f], -1)

    def tri(s, q, UV, col, tex=None):
        x0, x1 = int(max(0, np.floor(q[:, 0].min()))), int(min(s.W - 1, np.ceil(q[:, 0].max())))
        y0, y1 = int(max(0, np.floor(q[:, 1].min()))), int(min(s.H - 1, np.ceil(q[:, 1].max())))
        if x1 < x0 or y1 < y0:
            return
        (ax, ay), (bx, by), (cx, cy) = q[0, :2], q[1, :2], q[2, :2]
        den = (by - cy) * (ax - cx) + (cx - bx) * (ay - cy)
        if abs(den) < 1e-9:
            return
        X, Y = np.meshgrid(np.arange(x0, x1 + 1) + 0.5, np.arange(y0, y1 + 1) + 0.5)
        w0 = ((by - cy) * (X - cx) + (cx - bx) * (Y - cy)) / den
        w1 = ((cy - ay) * (X - cx) + (ax - cx) * (Y - cy)) / den
        w2 = 1 - w0 - w1
        m = (w0 >= 0) & (w1 >= 0) & (w2 >= 0)
        if not m.any():
            return
        z = w0 * q[0, 2] + w1 * q[1, 2] + w2 * q[2, 2]
        if tex is not None:
            u = w0 * UV[0, 0] + w1 * UV[1, 0] + w2 * UV[2, 0]
            v = w0 * UV[0, 1] + w1 * UV[1, 1] + w2 * UV[2, 1]
            th, tw = tex.shape[:2]
            texel = tex[np.clip(((1 - v) * th).astype(int), 0, th - 1), np.clip((u * tw).astype(int), 0, tw - 1)]
            m &= texel[..., 3] >= 0.5
        zs = s.z[y0:y1 + 1, x0:x1 + 1]
        m &= z < zs
        if not m.any():
            return
        c = w0[..., None] * col[0] + w1[..., None] * col[1] + w2[..., None] * col[2]
        if tex is not None:
            c = c * (0.55 + 1.6 * texel[..., :3])
        zs[m] = z[m]
        s.c[y0:y1 + 1, x0:x1 + 1][m] = np.clip(c[m], 0, 1)


def env3(k, d):
    return np.array([float(x) for x in os.environ.get(k, d).split(',')])


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument('dump'); ap.add_argument('atlas'); ap.add_argument('az', type=float); ap.add_argument('out')
    ap.add_argument('--px', type=int, default=240); ap.add_argument('--ss', type=int, default=2)
    a = ap.parse_args()
    LEAF = env3('LEAF_TOP', '0.05,0.11,0.08'); UNDER = env3('LEAF_UNDER', '0.1,0.17,0.13')
    BARK = np.array([0.075, 0.05, 0.035])
    TRANS = float(os.environ.get('TRANS', '0.15'))
    blend, puff = float(os.environ.get('BLEND', '0.8')), float(os.environ.get('PUFF', '0.3'))
    SUNSH, RIM = float(os.environ.get('SUNSH', '0.85')), float(os.environ.get('RIM', '0.35'))
    D = load(a.dump)
    tex = np.asarray(Image.open(a.atlas).convert('RGBA')).astype(np.float64) / 255.0
    S, V, O, F, Lv = D['S'], D['V'], D['O'], D['F'], D['L']
    az = np.radians(a.az)
    fwd = np.array([-np.sin(az), 0.0, -np.cos(az)])           # the camera looks along fwd (from +az toward the tree)
    right = nrm(np.cross(fwd, [0, 1, 0])); up = np.array([0.0, 1.0, 0.0])
    view = -fwd
    pts = np.concatenate([S[:, :3], S[:, 3:6]] + ([F[:, :3]] if len(F) else []))
    lo, hi = pts.min(0), pts.max(0)
    Ht = max(hi[1] - max(lo[1], 0.0), 1e-3)
    k = a.px * a.ss / (Ht * 1.03)
    xs = pts @ right
    half = max(abs(xs.min()), abs(xs.max())) + 1.0
    W = int(np.ceil(2 * half * k)) + 8; H = int(np.ceil((hi[1] + 0.6) * k)) + 8
    R = Ortho(W, H, right, up, fwd, np.array([0.0, 0.0, 0.0]) - up * (4 / k), k)

    def shade(n, ng, base, ao=None, vn=None):
        lam = np.clip(n @ SUN * 0.5 + 0.5, 0, 1) ** 1.6
        back = np.clip(-(ng @ SUN) * np.sign(ng @ view), 0, 1) * TRANS
        if ao is None:
            return base * (0.28 + 1.05 * lam + back)[..., None] * np.array([1.0, 1.02, 0.85])
        so = (1 - SUNSH + SUNSH * ao) * (1 + RIM * np.clip(vn @ SUN, 0, 1) * ao * ao)
        return base * (0.28 * ao + 1.05 * lam * so + back * (0.6 + 0.4 * ao))[..., None] * np.array([1.0, 1.02, 0.85])

    # bark ribbons (the twig-hidden volume twigs skipped as the 7h raster did for twig mode: radius <= 1.21 cm)
    for s_ in S:
        if s_[6] <= 0.0121:
            continue
        p0, p1, r = s_[:3], s_[3:6], max(s_[6], 0.01)
        ax = nrm(p1 - p0); side = nrm(np.cross(ax, view))
        if not np.isfinite(side).all() or np.linalg.norm(np.cross(ax, view)) < 1e-6:
            side = right
        P = np.array([p0 - side * r, p0 + side * r, p1 + side * r, p1 - side * r])
        nl, nr_ = nrm(-side + 0.3 * view), nrm(side + 0.3 * view)
        cl = shade(np.array([nl, nr_, nr_, nl]), np.array([nl, nr_, nr_, nl]), BARK)
        q = R.proj(P)
        R.tri(q[[0, 1, 2]], None, cl[[0, 1, 2]]); R.tri(q[[0, 2, 3]], None, cl[[0, 2, 3]])
    lobe = (lambda vi: O[int(vi), :3]) if len(O) else (lambda vi: None)
    ys_ = np.array([0, .5, 1.]); xs_ = np.array([-1., 0., 1.])
    for f in F:
        o, A, n, L, droop, kind, h, vi = f[:3], nrm(f[3:6]), nrm(f[6:9]), f[9], f[10], f[11], int(f[12]), f[13]
        X = nrm(np.cross(n, A)); hw = 0.25 * L
        G, U, LOC = [], [], []
        for y in ys_:
            for x in xs_:
                G.append(o + A * L * y + X * x * hw - np.array([0, 1, 0]) * droop * L * y * y)
                U.append(((x + 1) / 2, y)); LOC.append(X * x + A * (2 * y - 1))
        G, U, LOC = np.array(G), np.array(U), np.array(LOC)
        c0 = lobe(vi)
        N = np.repeat(n[None], 9, 0) if c0 is None else nrm((1 - blend) * n + blend * nrm(G - c0))
        if puff > 0:
            N = nrm(N + LOC * puff)
        base = LEAF if (n @ view) >= 0 else 0.7 * LEAF + 0.3 * UNDER
        ao = ((h >> 10) & 63) / 63.0
        vn = nrm((1 - blend) * n + blend * nrm(G.mean(0) - c0)) if c0 is not None else n
        C = shade(N, np.repeat(n[None], 9, 0), base, ao, vn)
        c = h & 7; cx, cy = c & 3, c >> 2
        UVc = np.stack([(cx + U[:, 0]) / 4, (cy + U[:, 1]) / 2], -1)
        q = R.proj(G)
        for r_ in range(2):
            for c_ in range(2):
                i = r_ * 3 + c_; p_, b_, d_, e_ = i, i + 1, i + 3, i + 4
                R.tri(q[[p_, b_, e_]], UVc[[p_, b_, e_]], C[[p_, b_, e_]], tex)
                R.tri(q[[p_, e_, d_]], UVc[[p_, e_, d_]], C[[p_, e_, d_]], tex)
    for l in Lv:
        b, t, n, ln, pet = l[:3], nrm(l[3:6]), nrm(l[6:9]), l[9], l[10]
        w = nrm(np.cross(n, t)); c0 = b + t * pet
        G = np.array([c0, c0 + t * ln * 0.35 + w * ln * 0.12, c0 + t * ln, c0 + t * ln * 0.35 - w * ln * 0.12])
        C = shade(np.repeat(n[None], 4, 0), np.repeat(n[None], 4, 0), (LEAF if (n @ view) >= 0 else UNDER) * 1.05)
        q = R.proj(G)
        R.tri(q[[0, 1, 2]], None, C[[0, 1, 2]]); R.tri(q[[0, 2, 3]], None, C[[0, 2, 3]])
    img = R.c
    bgm = np.isinf(R.z)
    img = np.where(bgm[..., None], img, np.clip(img, 0, 1) ** (1 / 2.2))
    # box filter by ss
    ss = a.ss
    h2, w2 = img.shape[0] // ss, img.shape[1] // ss
    img = img[:h2 * ss, :w2 * ss].reshape(h2, ss, w2, ss, 3).mean((1, 3))
    Image.fromarray((np.clip(img, 0, 1) * 255 + 0.5).astype(np.uint8)).save(a.out)


if __name__ == '__main__':
    main()

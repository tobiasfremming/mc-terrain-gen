"""Bakes the oak leafy-twig atlas (GPU trees plan 2026-12-23, Task 7h; SpeedTree Modeler 10's leaf-mesh method: a small
bent mesh cut close to a twig spray's outline instead of a round cluster card). Our own lobed oak leaf (the shader's
ShrubLobedCoverage, as gen_cluster_atlas.py), no third-party source.

Run:  python -I gen_twig_atlas.py [--species oak|olive] [--preview PATH] [--no-write]
(Task 7l: --species olive bakes Textures/Shrub/Twig_Olive.png, olive_cell below; the oak's output is unchanged.)
numpy + PIL, deterministic (SEED). Outputs Textures/Shrub/Twig_Oak.png, RGBA 1024 x 1024, sRGB: 4 x 2 cells of 256 x 512,
the frond atlas's layout (cell = hash & 7, column cell & 3, row cell >> 2 from the BOTTOM of the image, v up; the cell is
the frond card: x across = +-FrondAspect / 2 of its length, base at v 0). Each cell is one twig spray seen from above:
a crooked twig up the middle from the base and 5-12 lobed leaves along it on short petioles, alternating, angled
forward, crowding toward the tip with a terminal cluster (oak leaves gather at the shoot ends). Four kinds, twice each:
  0 young   few small, paler leaves on a slim twig
  1 full    many leaves, a dense spray
  2 old     fewer, larger leaves, gaps between them
  3 forked  a side twig with its own leaves
Every cell is cut to OUTLINE = Shrub.shader / ShrubCommon.hlsl ShrubTwigOutline (the near mesh's rows at y 0, .25, .5,
.75, 1, straight between them): the twig card mesh is that outline, so nothing drawn falls outside it. Leaves that
would cross it shrink first (no straight cuts at the alpha test). A 16 px margin keeps mips 0-4 inside their cell.
  rgb  neutral grey detail (per-leaf shade, back leaves darker, midrib, twig), mean under alpha >= 0.5 = LUMA_OAK,
       bled into the transparent texels
  a    coverage
Prints the fill (share of a cell at alpha >= 0.5 = ShrubBuildSettings.frondFill for the oak) and the share of the
full card the outline mesh saves (overdraw).
"""
import argparse, math, os, sys
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import numpy as np
from PIL import Image
from gen_needle_card import bleed
from gen_cluster_atlas import lin, write_png, lobed_coverage, lance_coverage, LUMA_OAK

SEED = 20261224 + 7
CW, CH, COLS, ROWS = 256, 512, 4, 2
W, H = CW * COLS, CH * ROWS
SS = 2
MARGIN = 16
ROWS_Y = (0.0, 0.25, 0.5, 0.75, 1.0)


def outline(y):
    """ShrubTwigOutline: the half-width share of the full card at y (0 base .. 1 tip)"""
    return 0.3 + 0.7 * np.power(np.clip(np.sin(np.pi * np.clip(y, 0, 1)), 0, 1), 0.6)


def mesh_half_width(Y):
    """the near mesh's half-width (cell-height units; the full card is +-0.25) at Y: straight between the rows"""
    return 0.25 * np.interp(Y, ROWS_Y, [outline(y) for y in ROWS_Y])


def cell(kind, rng):
    n_w, n_h = CW * SS, CH * SS
    yy, xx = np.mgrid[0:n_h, 0:n_w] + 0.5
    X = (xx / n_h) - 0.25                  # cell-height units, 0 = the spine line
    Y = 1.0 - yy / n_h                     # 0 base .. 1 tip
    col = np.zeros((n_h, n_w), np.float32); alpha = np.zeros_like(col)
    m_lo = (MARGIN + 6) / CH
    inside = (np.abs(X) <= mesh_half_width(Y) - m_lo * 0.5) & (Y >= m_lo) & (Y <= 1 - m_lo)

    def fits(px, py, r):
        return all(abs(px) + r <= mesh_half_width(py) - m_lo and m_lo + r <= py <= 1 - m_lo - r for _ in [0])

    def spine(x0, y0, ang, length, k=8):
        pts = [np.array([x0, y0])]
        bend = rng.uniform(-14, 14)
        for i in range(1, k + 1):
            a = math.radians(ang + bend * math.sin(math.pi * i / k) + rng.uniform(-6, 6))
            pts.append(pts[-1] + np.array([math.sin(a), math.cos(a)]) * length / k)
        return pts

    def draw_twig(pts, r0, r1):
        for i, (a, b) in enumerate(zip(pts[:-1], pts[1:])):
            r = r0 + (r1 - r0) * i / max(1, len(pts) - 2)
            d = b - a; L2 = float(d @ d) + 1e-12
            t = np.clip(((X - a[0]) * d[0] + (Y - a[1]) * d[1]) / L2, 0, 1)
            dist = np.hypot(X - (a[0] + d[0] * t), Y - (a[1] + d[1] * t))
            m = dist < r
            col[m] = np.where(alpha[m] > 0.5, col[m], 0.32 + 0.1 * (1 - dist[m] / r))
            alpha[m] = 1.0

    def point_on(pts, f):
        s = f * (len(pts) - 1); i = min(int(s), len(pts) - 2)
        return pts[i] + (pts[i + 1] - pts[i]) * (s - i), pts[i + 1] - pts[i]

    leaves = []

    def add_leaves(pts, count, Lr, shade, f0):
        side = 1 if rng.random() < 0.5 else -1
        for j in range(count):
            terminal = j >= count - 3                 # the tip cluster: the last three from the twig end
            f = 1.0 if terminal else f0 + (0.93 - f0) * (1 - (1 - (j + rng.uniform(0.2, 0.8)) / max(1, count - 3)) ** 1.5)
            p, d = point_on(pts, min(f, 1.0))
            base_ang = math.degrees(math.atan2(d[0], d[1]))
            if terminal:
                spread = (j - (count - 2)) * rng.uniform(22, 32)
            else:
                spread = side * rng.uniform(34, 56); side = -side
            ang = math.radians(base_ang + spread)
            pet = rng.uniform(0.008, 0.016)
            L = Lr * rng.uniform(0.8, 1.15) * (0.75 + 0.35 * min(f, 1.0))
            bx, by = p[0] + math.sin(ang) * pet, p[1] + math.cos(ang) * pet
            R = rng.uniform(0.55, 0.66)
            # shrink until the tip and the lobes beside it stay inside the mesh outline
            while L > 0.05:
                tipx, tipy = bx + math.sin(ang) * L, by + math.cos(ang) * L
                midx, midy = bx + math.sin(ang) * L * 0.55, by + math.cos(ang) * L * 0.55
                wr = 0.5 * R * 0.5 * L
                if fits(tipx, tipy, 0.01) and fits(midx + math.cos(ang) * wr, midy - math.sin(ang) * wr, 0.005) \
                        and fits(midx - math.cos(ang) * wr, midy + math.sin(ang) * wr, 0.005):
                    break
                L *= 0.92
            if L <= 0.05: continue
            leaves.append(dict(depth=rng.uniform() + (0.6 if terminal else 0.0), bx=bx, by=by, ang=ang, L=L, R=R,
                               tilt=rng.uniform(0.82, 1.1) * shade, shift=rng.uniform(-0.09, 0.09), p=p, pet=pet))

    base = (rng.uniform(-0.01, 0.01), m_lo + 0.005)
    length = 0.62 - m_lo                   # the tip cluster's leaves reach on to the card's top
    if kind == 0:
        pts = spine(*base, rng.uniform(-6, 6), length * 0.92)
        draw_twig(pts, 0.007, 0.004)
        add_leaves(pts, int(rng.integers(6, 9)), 0.30, 1.08, 0.12)
    elif kind == 1:
        pts = spine(*base, rng.uniform(-6, 6), length)
        draw_twig(pts, 0.009, 0.005)
        add_leaves(pts, int(rng.integers(11, 14)), 0.36, 1.0, 0.06)
    elif kind == 2:
        pts = spine(*base, rng.uniform(-8, 8), length)
        draw_twig(pts, 0.010, 0.005)
        add_leaves(pts, int(rng.integers(7, 10)), 0.42, 0.95, 0.1)
    else:
        pts = spine(*base, rng.uniform(-6, 6), length)
        p, d = point_on(pts, rng.uniform(0.3, 0.42))
        sd = 1 if rng.random() < 0.5 else -1
        side_pts = spine(p[0], p[1], math.degrees(math.atan2(d[0], d[1])) + sd * rng.uniform(26, 36), length * 0.45, 5)
        draw_twig(side_pts, 0.006, 0.004)
        draw_twig(pts, 0.009, 0.005)
        add_leaves(side_pts, int(rng.integers(4, 6)), 0.30, 0.9, 0.2)
        add_leaves(pts, int(rng.integers(8, 11)), 0.36, 1.0, 0.35)
    leaves.sort(key=lambda l: l['depth'])
    for i, lf in enumerate(leaves):
        ca, sa = math.cos(lf['ang']), math.sin(lf['ang'])   # leaf axis = (sa, ca) in (X, Y)
        L = lf['L']
        r = L * 1.1
        x0, x1 = int(max(0, (lf['bx'] - r + 0.25) * n_h)), int(min(n_w, (lf['bx'] + r + 0.25) * n_h) + 1)
        y0, y1 = int(max(0, (1 - lf['by'] - r) * n_h)), int(min(n_h, (1 - lf['by'] + r) * n_h) + 1)
        if x1 <= x0 or y1 <= y0: continue
        dx, dy = X[y0:y1, x0:x1] - lf['bx'], Y[y0:y1, x0:x1] - lf['by']
        along = (dx * sa + dy * ca) / L
        across = (dx * ca - dy * sa) / L
        cov = lobed_coverage(across, along, R=lf['R'], petiole=lf['pet'] / L + 0.02, side_shift=lf['shift'])
        m = cov > 0
        layer = 0.62 + 0.38 * (i + 0.5) / max(1, len(leaves))
        v = layer * lf['tilt'] * (0.88 + 0.12 * np.clip(1 - np.abs(across) / 0.3, 0, 1))
        v = v + 0.08 * np.exp(-(across / 0.012) ** 2) * (along > 0) * (along < 0.9)
        col[y0:y1, x0:x1] = np.where(m, v, col[y0:y1, x0:x1])
        alpha[y0:y1, x0:x1] = np.where(m, 1.0, alpha[y0:y1, x0:x1])
    col *= 0.75 + 0.25 * np.clip(Y / 0.5, 0, 1)                 # a little darker toward the spray's base
    keep = inside.astype(np.float32)
    return col * keep, alpha * keep


def olive_cell(kind, rng):
    """Task 7l: one olive spray seen from above, in the oak cell's frame and outline. A slim grey twig (with 1-3 side
    shoots on the fuller kinds) carrying narrow lanceolate leaves (gen_cluster_atlas.lance_coverage = the shader's
    olive leaf) in opposite pairs, angled forward 25-50 deg; every other pair is foreshortened (decussate: seen from
    above it points up or down, so it reads shorter); about a third turned over, their silvery undersides brighter
    (x1.5, as Cluster_Olive.png); open, with gaps between the leaves (sky through the spray). Kinds:
      0 young   one shoot, few leaves
      1 full    a main shoot + 2-3 side shoots, dense
      2 open    a main shoot + 1-2 long side shoots, sparse
      3 forked  two shoots from near the base"""
    n_w, n_h = CW * SS, CH * SS
    yy, xx = np.mgrid[0:n_h, 0:n_w] + 0.5
    X = (xx / n_h) - 0.25
    Y = 1.0 - yy / n_h
    col = np.zeros((n_h, n_w), np.float32); alpha = np.zeros_like(col)
    m_lo = (MARGIN + 6) / CH
    inside = (np.abs(X) <= mesh_half_width(Y) - m_lo * 0.5) & (Y >= m_lo) & (Y <= 1 - m_lo)

    def fits(px, py, r):
        return abs(px) + r <= mesh_half_width(py) - m_lo and m_lo + r <= py <= 1 - m_lo - r

    def spine(x0, y0, ang, length, k=8):
        pts = [np.array([x0, y0])]
        bend = rng.uniform(-16, 16)
        for i in range(1, k + 1):
            a = math.radians(ang + bend * math.sin(math.pi * i / k) + rng.uniform(-7, 7))
            pts.append(pts[-1] + np.array([math.sin(a), math.cos(a)]) * length / k)
        return pts

    def draw_twig(pts, r0, r1):
        for i, (a, b) in enumerate(zip(pts[:-1], pts[1:])):
            r = r0 + (r1 - r0) * i / max(1, len(pts) - 2)
            d = b - a; L2 = float(d @ d) + 1e-12
            t = np.clip(((X - a[0]) * d[0] + (Y - a[1]) * d[1]) / L2, 0, 1)
            dist = np.hypot(X - (a[0] + d[0] * t), Y - (a[1] + d[1] * t))
            m = dist < r
            col[m] = np.where(alpha[m] > 0.5, col[m], 0.36 + 0.1 * (1 - dist[m] / r))
            alpha[m] = 1.0

    def point_on(pts, f):
        s = f * (len(pts) - 1); i = min(int(s), len(pts) - 2)
        return pts[i] + (pts[i + 1] - pts[i]) * (s - i), pts[i + 1] - pts[i]

    leaves = []

    def add_leaves(pts, pairs, Lr, f0, depth0):
        for j in range(pairs):
            f = f0 + (0.97 - f0) * (j + rng.uniform(0.3, 0.7)) / pairs
            p, d = point_on(pts, min(f, 1.0))
            base_ang = math.degrees(math.atan2(d[0], d[1]))
            fore = (j & 1) == 1                          # decussate: this pair points up / down, seen foreshortened
            for side in (-1, 1):
                if rng.random() < 0.08: continue         # a dropped leaf: gaps
                ang = math.radians(base_ang + side * rng.uniform(30, 60) * (0.7 if fore else 1.0))
                L = Lr * rng.uniform(0.8, 1.2) * (0.55 if fore else 1.0) * (0.8 + 0.3 * f)
                bx, by = p[0] + math.sin(ang) * 0.004, p[1] + math.cos(ang) * 0.004
                while L > 0.03:
                    tipx, tipy = bx + math.sin(ang) * L, by + math.cos(ang) * L
                    if fits(tipx, tipy, 0.006): break
                    L *= 0.9
                if L <= 0.03: continue
                leaves.append(dict(depth=depth0 + rng.uniform(), bx=bx, by=by, ang=ang, L=L, R=rng.uniform(0.32, 0.4),
                                   tilt=rng.uniform(0.82, 1.1), under=rng.random() < 0.33))
        # the shoot's tip: a terminal pair + the bud leaf straight on
        p, d = point_on(pts, 1.0)
        base_ang = math.degrees(math.atan2(d[0], d[1]))
        for spread in (-14, 0, 14):
            ang = math.radians(base_ang + spread + rng.uniform(-5, 5))
            L = Lr * rng.uniform(0.75, 1.0)
            bx, by = p[0], p[1]
            while L > 0.03 and not fits(bx + math.sin(ang) * L, by + math.cos(ang) * L, 0.006): L *= 0.9
            if L > 0.03:
                leaves.append(dict(depth=depth0 + 1.0 + rng.uniform(), bx=bx, by=by, ang=ang, L=L, R=rng.uniform(0.32, 0.4),
                                   tilt=rng.uniform(0.9, 1.1), under=rng.random() < 0.33))

    def side_shoot(pts, f, sd, length, pairs, Lr):
        p, d = point_on(pts, f)
        sp = spine(p[0], p[1], math.degrees(math.atan2(d[0], d[1])) + sd * rng.uniform(24, 40), length, 6)
        draw_twig(sp, 0.0045, 0.003)
        add_leaves(sp, pairs, Lr, 0.15, 0.0)

    base = (rng.uniform(-0.01, 0.01), m_lo + 0.005)
    length = 0.86 - m_lo
    Lr = 0.17                                          # leaf length in cell heights (~0.13 m on a 0.8 m spray)
    if kind == 0:
        pts = spine(*base, rng.uniform(-6, 6), length * 0.9)
        draw_twig(pts, 0.006, 0.0035)
        side_shoot(pts, rng.uniform(0.3, 0.45), 1 if rng.random() < 0.5 else -1, length * 0.35, 4, Lr * 0.85)
        add_leaves(pts, int(rng.integers(10, 12)), Lr * 0.9, 0.08, 0.5)
    elif kind == 1:
        pts = spine(*base, rng.uniform(-5, 5), length)
        sd = 1 if rng.random() < 0.5 else -1
        for k, f in enumerate(sorted(rng.uniform(0.15, 0.7, int(rng.integers(3, 5))))):
            side_shoot(pts, f, sd, length * rng.uniform(0.32, 0.45), int(rng.integers(5, 7)), Lr * 0.9); sd = -sd
        draw_twig(pts, 0.0075, 0.0035)
        add_leaves(pts, int(rng.integers(12, 14)), Lr, 0.06, 0.5)
    elif kind == 2:
        pts = spine(*base, rng.uniform(-7, 7), length)
        sd = 1 if rng.random() < 0.5 else -1
        for k, f in enumerate(sorted(rng.uniform(0.2, 0.55, int(rng.integers(2, 4))))):
            side_shoot(pts, f, sd, length * rng.uniform(0.4, 0.5), int(rng.integers(5, 7)), Lr); sd = -sd
        draw_twig(pts, 0.007, 0.0035)
        add_leaves(pts, int(rng.integers(9, 11)), Lr * 1.05, 0.12, 0.5)
    else:
        a0 = rng.uniform(10, 16)
        pa = spine(*base, -a0, length * 0.95)
        pb = spine(*base, a0, length * 0.85)
        draw_twig(pa, 0.0065, 0.0035); draw_twig(pb, 0.006, 0.0035)
        side_shoot(pa, rng.uniform(0.35, 0.5), -1, length * 0.33, 4, Lr * 0.85)
        side_shoot(pb, rng.uniform(0.35, 0.5), 1, length * 0.3, 4, Lr * 0.85)
        add_leaves(pa, int(rng.integers(10, 12)), Lr * 0.95, 0.1, 0.5)
        add_leaves(pb, int(rng.integers(9, 11)), Lr * 0.95, 0.1, 0.0)
    leaves.sort(key=lambda l: l['depth'])
    for i, lf in enumerate(leaves):
        ca, sa = math.cos(lf['ang']), math.sin(lf['ang'])
        L = lf['L']
        r = L * 1.1
        x0, x1 = int(max(0, (lf['bx'] - r + 0.25) * n_h)), int(min(n_w, (lf['bx'] + r + 0.25) * n_h) + 1)
        y0, y1 = int(max(0, (1 - lf['by'] - r) * n_h)), int(min(n_h, (1 - lf['by'] + r) * n_h) + 1)
        if x1 <= x0 or y1 <= y0: continue
        dx, dy = X[y0:y1, x0:x1] - lf['bx'], Y[y0:y1, x0:x1] - lf['by']
        along = (dx * sa + dy * ca) / L
        across = (dx * ca - dy * sa) / L
        cov = lance_coverage(across, along, R=lf['R'], petiole=0.04)
        m = cov > 0
        layer = 0.62 + 0.38 * (i + 0.5) / max(1, len(leaves))
        v = layer * lf['tilt'] * (1.5 if lf['under'] else 1.0)
        v = v + 0.06 * np.exp(-(across / 0.008) ** 2) * (along > 0) * (along < 0.9)   # the midrib
        col[y0:y1, x0:x1] = np.where(m, v, col[y0:y1, x0:x1])
        alpha[y0:y1, x0:x1] = np.where(m, 1.0, alpha[y0:y1, x0:x1])
    col *= 0.8 + 0.2 * np.clip(Y / 0.5, 0, 1)
    keep = inside.astype(np.float32)
    return col * keep, alpha * keep


def assemble(cells):
    n_w, n_h = CW * SS, CH * SS
    col = np.zeros((H * SS, W * SS), np.float32); alpha = np.zeros_like(col)
    for k, (c, a) in enumerate(cells):
        cx, ry = k & 3, k >> 2
        y0 = (ROWS - 1 - ry) * n_h
        col[y0:y0 + n_h, cx * n_w:(cx + 1) * n_w] = c; alpha[y0:y0 + n_h, cx * n_w:(cx + 1) * n_w] = a
    down = lambda m: m.reshape(H, SS, W, SS).mean((1, 3))
    cov = down(alpha)
    rgb = down(col * alpha) / np.maximum(cov, 1e-6)
    m = cov >= 0.5
    for _ in range(6):
        k = LUMA_OAK / max(1e-6, float(lin(np.clip(rgb, 0, 1))[m].mean()))
        rgb = np.clip(rgb * k ** (1 / 2.4), 0, 1)
    rgb = bleed(rgb, cov)
    fills = []
    for k in range(8):
        cx, ry = k & 3, k >> 2
        y0 = (ROWS - 1 - ry) * CH
        fills.append(float((cov[y0:y0 + CH, cx * CW:(cx + 1) * CW] >= 0.5).mean()))
    return np.stack([rgb] * 3 + [cov], -1), fills


def mesh_share():
    """the outline mesh's area over the full card's (the overdraw it saves = 1 - this)"""
    y = np.linspace(0, 1, 4001)
    return float(np.trapezoid(mesh_half_width(y), y) / 0.25)


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument('--preview')
    ap.add_argument('--no-write', action='store_true')
    ap.add_argument('--species', choices=['oak', 'olive'], default='oak', help='Task 7l: olive = Twig_Olive.png (the oak atlas untouched)')
    args = ap.parse_args()
    olive = args.species == 'olive'
    rng = np.random.default_rng(SEED + 13 if olive else SEED)
    atlas, fills = assemble([(olive_cell if olive else cell)(k % 4, rng) for k in range(8)])
    print('twig fill per cell', ' '.join('%.3f' % f for f in fills), ' mean %.3f' % np.mean(fills),
          '| outline mesh = %.3f of the full card' % mesh_share())
    if not args.no_write:
        print('wrote', write_png('Twig_Olive.png' if olive else 'Twig_Oak.png', atlas))
    if args.preview:
        tint = np.array((0.27, 0.31, 0.24) if olive else (0.17, 0.30, 0.08)) * 3.3
        rgb, a = atlas[..., :3], atlas[..., 3:]
        img = np.clip(rgb * tint * a / LUMA_OAK * 0.25 + np.array((0.62, 0.74, 0.90)) * (1 - a), 0, 1)
        Image.fromarray(np.round(img * 255).astype(np.uint8)).save(args.preview)


if __name__ == '__main__':
    main()

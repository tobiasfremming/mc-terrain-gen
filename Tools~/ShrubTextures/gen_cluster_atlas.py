"""Bakes the clump-card atlases (GPU trees plan 2026-12-23, Task 7b; research docs/research/2026-12-23-foliage-clumps-research.md
§4.1.1): leaf clusters drawn from our own leaves, no third-party source.

Run:  python -I gen_cluster_atlas.py [--preview PATH] [--no-write]
numpy + PIL, deterministic (SEED). Outputs Textures/Shrub/Cluster_Oak.png and Cluster_Pine.png, RGBA 2048 x 1024, sRGB:
4 x 2 cells of 512^2 (cell = hash & 7 in Shrub.shader: column cell & 3, row cell >> 2 from the BOTTOM of the image, v up),
each one clump card seen face-on (u across, v up), content inside a 32 px transparent margin (mips up to 5 never mix
cells; at the shader's mip cap 6 a cell's edge texel is half margin).
  Oak   84-97 lobed oak leaves (the ShrubLobedCoverage maths of Shrub.shader: lobes 4, depth 0.6, width ratio 0.6, no
        teeth) a quarter in the middle any way, the rest fanned out from it, tips out, inside a round edge,
        so the edge is ragged leaf tips and lobes; back leaves
        darker, a per-leaf tilt shade, AO toward the middle.
  Pine  26-32 of our needle tufts (Textures/Shrub/Needle_Pine_Card.png, its needle part) scaled, turned outward from the middle and
        stacked back to front, shaded the same way.
  rgb  neutral grey detail + per-leaf shade (tinted by the leaf colours in the shader, which divides by
       SHRUB_CARD_LUMA = 0.225: the linear mean under alpha >= 0.5 is set to LUMA_OAK / LUMA_PINE), bled into the
       transparent texels (push-pull) so mips get no fringes
  a    coverage
Prints each atlas's fill (share of a card square at alpha >= 0.5): ShrubBuildSettings.clumpCardFill.
The .meta is written only when missing: the needle card's import settings (clamp, alpha from input, alphaIsTransparency,
mips preserve coverage at 0.5, compressed).
"""
import argparse, os, sys
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))   # -I drops the script's directory from sys.path
import numpy as np
from PIL import Image
from gen_bramble_textures import OUT, guid_for
from gen_needle_card import bleed

SEED = 20261224
CELL, COLS, ROWS = 512, 4, 2
W, H = CELL * COLS, CELL * ROWS
SS = 2                      # supersampling
MARGIN = 32                 # transparent px around each cell's content
LUMA_OAK = 0.225            # = SHRUB_CARD_LUMA: the cluster averages the leaf tint
LUMA_PINE = 0.249           # = the needle card's (gen_needle_card.LUMA_TARGET): pine pads as bright as its tufts
NEEDLE = os.path.join(OUT, 'Needle_Pine_Card.png')


def lin(v):
    return np.where(v <= 0.04045, v / 12.92, ((v + 0.055) / 1.055) ** 2.4)


# ---- the oak leaf (Shrub.shader ShrubLobedCoverage / ShrubCommon.hlsl ShrubBladeHalfWidth, no teeth, no damage) ----
def smin(a, b, k):
    m = np.minimum(a, b)
    return m - k * np.log(np.exp((m - a) / k) + np.exp((m - b) / k))


def blade_half_width(y):
    yy = np.clip(y, 0, 1)
    g = np.sqrt(yy + 0.06) * np.maximum(1 - yy, 0) ** 0.369 * (0.5 / 0.582)
    g *= 1 - 0.3 * np.clip((yy - 0.7) / 0.27, 0, 1) ** 2 * (3 - 2 * np.clip((yy - 0.7) / 0.27, 0, 1))
    return np.maximum(smin(g, 1.5 * (1 - yy), 0.03), 0)


def lobed_coverage(x, y, R=0.6, petiole=0.12, lobes=4, depth=0.6, side_shift=0.0):
    ax = np.abs(x)
    pet = np.where((y < 0.02) & (y > -petiole), 0.014 - ax, -1.0)
    yl = min(0.045, 0.45 * petiole)
    u = np.clip(-y / yl, 0, 1)
    g0 = R * 0.2104
    lobe = np.where((y < 0) & (y > -yl), np.minimum(g0 * (1 - 0.4 * u * u) - ax, ax - g0 * 0.6 * np.sqrt(u)), -1.0)
    q = (y - 0.04) * (lobes + 0.5) / 0.93 + np.where(x >= 0, side_shift, -side_shift)
    c = 0.5 + 0.5 * np.cos(2 * np.pi * q)
    sinus = c * c * (q >= 0.5) * (q <= lobes + 0.5)
    hw = R * blade_half_width(y) * (1 - depth * sinus)
    blade = np.where((y >= 0) & (y <= 1), hw - ax, -1.0)
    return np.maximum(pet, np.maximum(lobe, blade))


def oak_cell(rng):
    n = CELL * SS
    col = np.zeros((n, n), np.float32); alpha = np.zeros((n, n), np.float32)
    yy, xx = (np.mgrid[0:n, 0:n] + 0.5) / n          # cell units, y down (image rows)
    cx, cy = 0.5 + rng.uniform(-0.02, 0.02), 0.5 + rng.uniform(-0.02, 0.02)
    count = int(rng.integers(84, 98))
    leaves = []
    for j in range(count):
        # most: base in the middle part, tip pointing outward (jittered), longer outside: a ragged leafy edge; a
        # quarter fill the middle, any direction (no hollow centre)
        centre = j < count // 4
        rho = (0.15 if centre else 0.31) * np.sqrt(rng.uniform(0.0, 1.0))
        a = rng.uniform(0, 2 * np.pi)
        bx, by = cx + rho * np.cos(a), cy + rho * np.sin(a)
        out = rng.uniform(0, 2 * np.pi) if centre else a + rng.normal(0, 0.55)
        L = rng.uniform(0.17, 0.24) * (0.85 + 0.3 * rho / 0.30)
        # keep the tip (and the lobes beside it) inside the margin
        room = 0.5 - MARGIN / CELL - 0.035  # the lobes beside the tip stay clear of the margin (no straight cut)
        room = min(room, 0.385 + 0.02 * rng.uniform())   # round, ragged: the outline is leaf tips, never the cell
        while L > 0.08 and np.hypot(bx + L * np.cos(out) - 0.5, by + L * np.sin(out) - 0.5) > room: L *= 0.92
        leaves.append(dict(depth=rng.uniform(), bx=bx, by=by, ang=out, L=L, tilt=rng.uniform(0.82, 1.1),
                           shift=rng.uniform(-0.09, 0.09), R=rng.uniform(0.55, 0.66)))
    leaves.sort(key=lambda l: l['depth'])
    for i, lf in enumerate(leaves):
        ca, sa = np.cos(lf['ang']), np.sin(lf['ang'])
        L = lf['L']
        x0, x1 = int(max(0, (min(lf['bx'], lf['bx'] + L * ca) - 0.5 * L) * n)), int(min(n, (max(lf['bx'], lf['bx'] + L * ca) + 0.5 * L) * n) + 1)
        y0, y1 = int(max(0, (min(lf['by'], lf['by'] + L * sa) - 0.5 * L) * n)), int(min(n, (max(lf['by'], lf['by'] + L * sa) + 0.5 * L) * n) + 1)
        if x1 <= x0 or y1 <= y0: continue
        dx, dy = xx[y0:y1, x0:x1] - lf['bx'], yy[y0:y1, x0:x1] - lf['by']
        along = (dx * ca + dy * sa) / L                  # leaf y (0 base .. 1 tip)
        across = (-dx * sa + dy * ca) / L                # leaf x
        cov = lobed_coverage(across, along, R=lf['R'], side_shift=lf['shift'])
        m = cov > 0
        # value: back leaves darker, a per-leaf tilt shade, lighter toward the midrib, a light midrib line
        layer = 0.62 + 0.38 * (i + 0.5) / len(leaves)
        v = layer * lf['tilt'] * (0.88 + 0.12 * np.clip(1 - np.abs(across) / 0.3, 0, 1))
        v = v + 0.08 * np.exp(-(across / 0.012) ** 2) * (along > 0) * (along < 0.9)
        col[y0:y1, x0:x1] = np.where(m, v, col[y0:y1, x0:x1])
        alpha[y0:y1, x0:x1] = np.where(m, 1.0, alpha[y0:y1, x0:x1])
    r = np.hypot(xx - cx, yy - cy)
    col *= 0.62 + 0.38 * np.clip(r / 0.32, 0, 1)        # AO toward the cluster's middle
    edge = (np.minimum(np.minimum(xx, 1 - xx), np.minimum(yy, 1 - yy)) * CELL) >= MARGIN
    return col * edge, alpha * edge


# ---- the olive leaf (Task 13: Shrub.shader ShrubLobedCoverage with _ShrubTreeLeaf.y = 0, the lanceolate envelope) ----
def lance_shape(y):
    """the lanceolate factor on the hazel envelope (= ShrubLanceShape in Shrub.shader): a cuneate base, an acute tip"""
    yy = np.clip(y, 0, 1)
    sm = lambda a, b, x: (lambda t: t * t * (3 - 2 * t))(np.clip((x - a) / (b - a), 0, 1))
    return 0.6 * np.sqrt(sm(0.0, 0.4, yy)) * (1 - 0.4 * sm(0.5, 1.0, yy))


def lance_coverage(x, y, R=0.36, petiole=0.06):
    ax = np.abs(x)
    pet = np.where((y < 0.02) & (y > -petiole), 0.01 - ax, -1.0)
    hw = R * blade_half_width(y) * lance_shape(y)
    blade = np.where((y >= 0) & (y <= 1), hw - ax, -1.0)
    return np.maximum(pet, blade)


def olive_cell(rng):
    """110-140 narrow olive leaves fanned out from the middle (tips out), about a third turned over: their silvery
    undersides show as brighter leaves (the shader tints the grey by leafTop)."""
    n = CELL * SS
    col = np.zeros((n, n), np.float32); alpha = np.zeros((n, n), np.float32)
    yy, xx = (np.mgrid[0:n, 0:n] + 0.5) / n
    cx, cy = 0.5 + rng.uniform(-0.02, 0.02), 0.5 + rng.uniform(-0.02, 0.02)
    count = int(rng.integers(110, 141))
    leaves = []
    for j in range(count):
        centre = j < count // 4
        rho = (0.15 if centre else 0.30) * np.sqrt(rng.uniform(0.0, 1.0))
        a = rng.uniform(0, 2 * np.pi)
        bx, by = cx + rho * np.cos(a), cy + rho * np.sin(a)
        out = rng.uniform(0, 2 * np.pi) if centre else a + rng.normal(0, 0.6)
        L = rng.uniform(0.15, 0.21) * (0.85 + 0.3 * rho / 0.30)
        room = min(0.5 - MARGIN / CELL - 0.02, 0.4 + 0.02 * rng.uniform())
        while L > 0.06 and np.hypot(bx + L * np.cos(out) - 0.5, by + L * np.sin(out) - 0.5) > room: L *= 0.92
        leaves.append(dict(depth=rng.uniform(), bx=bx, by=by, ang=out, L=L, tilt=rng.uniform(0.82, 1.1),
                           under=rng.uniform() < 0.33, R=rng.uniform(0.32, 0.4)))
    leaves.sort(key=lambda l: l['depth'])
    for i, lf in enumerate(leaves):
        ca, sa = np.cos(lf['ang']), np.sin(lf['ang'])
        L = lf['L']
        x0, x1 = int(max(0, (min(lf['bx'], lf['bx'] + L * ca) - 0.2 * L) * n)), int(min(n, (max(lf['bx'], lf['bx'] + L * ca) + 0.2 * L) * n) + 1)
        y0, y1 = int(max(0, (min(lf['by'], lf['by'] + L * sa) - 0.2 * L) * n)), int(min(n, (max(lf['by'], lf['by'] + L * sa) + 0.2 * L) * n) + 1)
        if x1 <= x0 or y1 <= y0: continue
        dx, dy = xx[y0:y1, x0:x1] - lf['bx'], yy[y0:y1, x0:x1] - lf['by']
        along = (dx * ca + dy * sa) / L
        across = (-dx * sa + dy * ca) / L
        cov = lance_coverage(across, along, R=lf['R'])
        m = cov > 0
        layer = 0.62 + 0.38 * (i + 0.5) / len(leaves)
        v = layer * lf['tilt'] * (1.55 if lf['under'] else 1.0)
        v = v + 0.06 * np.exp(-(across / 0.008) ** 2) * (along > 0) * (along < 0.9)   # the midrib
        col[y0:y1, x0:x1] = np.where(m, v, col[y0:y1, x0:x1])
        alpha[y0:y1, x0:x1] = np.where(m, 1.0, alpha[y0:y1, x0:x1])
    r = np.hypot(xx - cx, yy - cy)
    col *= 0.62 + 0.38 * np.clip(r / 0.32, 0, 1)
    edge = (np.minimum(np.minimum(xx, 1 - xx), np.minimum(yy, 1 - yy)) * CELL) >= MARGIN
    return col * edge, alpha * edge


def pine_cell(rng, tuft):
    n = CELL * SS
    canvas = Image.new('RGBA', (n, n), (0, 0, 0, 0))
    count = int(rng.integers(26, 33))
    tufts = []
    for j in range(count):
        centre = j < count // 4                          # a quarter fill the middle, any direction
        rho = (0.07 if centre else 0.16) * np.sqrt(rng.uniform())
        a = rng.uniform(0, 2 * np.pi)
        out = rng.uniform(0, 2 * np.pi) if centre else a + rng.normal(0, 0.45)
        length = rng.uniform(0.29, 0.37)                 # of the cell: the needle part of the tuft card
        tufts.append((rng.uniform(), rho, a, out, length, rng.uniform(0.82, 1.1)))
    tufts.sort(key=lambda t: t[0])
    th, tw = tuft.shape[:2]
    for i, (_, rho, a, out, length, tilt) in enumerate(tufts):
        hpx = length * n
        scale = hpx / th
        img = Image.fromarray(tuft).resize((max(2, int(tw * scale)), max(2, int(hpx))), Image.LANCZOS)
        arr = np.asarray(img).astype(np.float32)
        layer = 0.66 + 0.34 * (i + 0.5) / len(tufts)
        arr[..., :3] *= layer * tilt
        img = Image.fromarray(np.clip(arr, 0, 255).astype(np.uint8), 'RGBA')
        # the tuft's v = 0 (image bottom, its twig base) at the base point, pointing along 'out' (image y down)
        deg = -np.degrees(out) - 90.0                     # PIL rotates counter-clockwise; the card points up (-y)
        rot = img.rotate(deg, resample=Image.BICUBIC, expand=True)
        # where the base (bottom middle of the unrotated card) went: rotate its offset from the centre
        w0, h0 = img.size
        off = np.array([0.0, h0 / 2.0])                   # bottom middle relative to the centre (y down)
        t = np.radians(deg)
        rx = off[0] * np.cos(t) + off[1] * np.sin(t)
        ry = -off[0] * np.sin(t) + off[1] * np.cos(t)
        bx = (0.5 + rho * np.cos(a)) * n; by = (0.5 + rho * np.sin(a)) * n
        cxp, cyp = bx - rx, by - ry
        layer_img = Image.new('RGBA', (n, n), (0, 0, 0, 0))
        layer_img.paste(rot, (int(round(cxp - rot.size[0] / 2)), int(round(cyp - rot.size[1] / 2))), rot)
        canvas = Image.alpha_composite(canvas, layer_img)
    arr = np.asarray(canvas).astype(np.float32) / 255.0
    yy, xx = (np.mgrid[0:n, 0:n] + 0.5) / n
    r = np.hypot(xx - 0.5, yy - 0.5)
    col = arr[..., :3].mean(-1) * (0.6 + 0.4 * np.clip(r / 0.3, 0, 1))
    alpha = arr[..., 3]
    # nothing in the margin
    edge = (np.minimum(np.minimum(xx, 1 - xx), np.minimum(yy, 1 - yy)) * CELL) >= MARGIN
    return col * edge, alpha * edge


def assemble(cells, luma):
    """cells: 8 (col, alpha) supersampled arrays, cell k at column k & 3, row k >> 2 counted from the image BOTTOM."""
    n = CELL * SS
    col = np.zeros((H * SS, W * SS), np.float32); alpha = np.zeros_like(col)
    for k, (c, a) in enumerate(cells):
        cx, ry = k & 3, k >> 2
        y0 = (ROWS - 1 - ry) * n
        col[y0:y0 + n, cx * n:(cx + 1) * n] = c; alpha[y0:y0 + n, cx * n:(cx + 1) * n] = a
    down = lambda m: m.reshape(H, SS, W, SS).mean((1, 3))
    cov = down(alpha)
    rgb = down(col * alpha) / np.maximum(cov, 1e-6)
    m = cov >= 0.5
    for _ in range(6):
        k = luma / max(1e-6, float(lin(np.clip(rgb, 0, 1))[m].mean()))
        rgb = np.clip(rgb * k ** (1 / 2.4), 0, 1)
    rgb = bleed(rgb, cov)
    fills = []
    for k in range(8):
        cx, ry = k & 3, k >> 2
        y0 = (ROWS - 1 - ry) * CELL
        fills.append(float((cov[y0:y0 + CELL, cx * CELL:(cx + 1) * CELL] >= 0.5).mean()))
    return np.stack([rgb] * 3 + [cov], -1), fills


def write_png(name, card):
    px = np.clip(np.round(card * 255), 0, 255).astype(np.uint8)
    path = os.path.join(OUT, name)
    Image.fromarray(px, 'RGBA').save(path, optimize=True)
    if not os.path.exists(path + '.meta'):
        t = open(NEEDLE + '.meta', 'rb').read().decode('ascii').split('\n')
        assert t[1].startswith('guid: ')
        t[1] = 'guid: ' + guid_for('Textures/Shrub/' + name)
        s = '\n'.join(t)
        if not s.endswith('\n'): s += '\n'
        open(path + '.meta', 'wb').write(s.encode('ascii'))
    return path


def preview(path, oak, pine):
    """Each atlas on dark and tinted green on sky, and the alpha test at 1/8 size (one cell = 64 px)."""
    def over(card, bg, tint):
        rgb, a = card[..., :3], card[..., 3:]
        return np.clip(rgb * np.array(tint) * a / LUMA_OAK * 0.2 + np.array(bg) * (1 - a), 0, 1)
    rows = []
    for card in (oak, pine):
        tint = (0.17, 0.30, 0.08) if card is oak else (0.11, 0.22, 0.12)
        a = over(card, (0.08, 0.09, 0.10), (1, 1, 1))
        b = over(card, (0.62, 0.74, 0.90), tuple(3.3 * t for t in tint))
        small = np.asarray(Image.fromarray(np.round(card * 255).astype(np.uint8), 'RGBA').resize((W // 8, H // 8), Image.BOX), np.float64) / 255.0
        s = np.where(small[..., 3:] >= 0.5, small[..., :3] * np.array(tint) * 3.3, (0.62, 0.74, 0.90))
        s = np.asarray(Image.fromarray(np.round(np.clip(s, 0, 1) * 255).astype(np.uint8)).resize((W // 2, H // 2), Image.NEAREST)) / 255.0
        rows.append(np.concatenate([np.asarray(Image.fromarray(np.round(x * 255).astype(np.uint8)).resize((W // 2, H // 2), Image.LANCZOS)) / 255.0
                                    for x in (a, b)] + [s], 1))
    sheet = np.concatenate(rows, 0)
    Image.fromarray(np.round(np.clip(sheet, 0, 1) * 255).astype(np.uint8)).save(path)


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument('--preview')
    ap.add_argument('--no-write', action='store_true')
    ap.add_argument('--only', choices=['olive'], help='bake only this atlas (Task 13: the olive; oak and pine untouched)')
    args = ap.parse_args()
    if args.only == 'olive':
        olive, fill = assemble([olive_cell(np.random.default_rng(SEED + 13)) for _ in range(1)] +
                               [olive_cell(np.random.default_rng(SEED + 13 + k)) for k in range(1, 8)], LUMA_OAK)
        print('olive fill per cell', ' '.join('%.3f' % f for f in fill), ' mean %.3f' % np.mean(fill))
        if not args.no_write: print('wrote', write_png('Cluster_Olive.png', olive))
        if args.preview: preview(args.preview, olive, olive)
        return
    rng = np.random.default_rng(SEED)
    oak, oak_fill = assemble([oak_cell(rng) for _ in range(8)], LUMA_OAK)
    tuft = np.asarray(Image.open(NEEDLE).convert('RGBA'))
    tuft = tuft[: int(tuft.shape[0] * 0.66)]            # the needles only (the card's lower third is bare twig)
    pine, pine_fill = assemble([pine_cell(rng, tuft) for _ in range(8)], LUMA_PINE)
    print('oak  fill per cell', ' '.join('%.3f' % f for f in oak_fill), ' mean %.3f' % np.mean(oak_fill))
    print('pine fill per cell', ' '.join('%.3f' % f for f in pine_fill), ' mean %.3f' % np.mean(pine_fill))
    if not args.no_write:
        print('wrote', write_png('Cluster_Oak.png', oak))
        print('wrote', write_png('Cluster_Pine.png', pine))
    if args.preview:
        preview(args.preview, oak, pine)


if __name__ == '__main__':
    main()

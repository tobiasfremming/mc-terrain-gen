"""Bakes the pine branch-frond atlas (GPU trees plan 2026-12-23, Task 7c; design docs/research/2026-12-23-foliage-redo-design.md
§2.2): 8 pine branchlets drawn from our own needle tuft, no third-party source.

Run:  python -I gen_frond_atlas.py [--preview PATH] [--no-write]
numpy + PIL, deterministic (SEED). Outputs Textures/Shrub/Frond_Pine.png, RGBA 1024 x 1024, sRGB: 4 x 2 cells of
256 x 512 (cell = hash & 7 in Shrub.shader, as the cluster atlas: column cell & 3, row cell >> 2 from the BOTTOM of the
image, v up). Each cell is one frond seen from above: its twig runs up the middle from the base (the cell's bottom
middle, v 0 = the shader's y -0.5) to the tip, with tufts alternating forward along it and a tip tuft; kinds 1-3 add one
or two side shoots. A 16 px transparent margin (mips up to 4 never mix cells).
  rgb  neutral grey detail, 2-3 tones (per-tuft shade, back tufts darker, a shade toward the spine base), the linear
       mean under alpha >= 0.5 set to LUMA (the needle card's: fronds as bright as its tufts), bled into the transparent
       texels (push-pull) so mips get no fringes
  a    coverage
Prints the fill (share of a cell at alpha >= 0.5): ShrubBuildSettings.frondFill. The .meta is written only when
missing: the needle card's import settings (clamp, alphaIsTransparency, mips preserve coverage at 0.5).
"""
import argparse, math, os, sys
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import numpy as np
from PIL import Image, ImageDraw
from gen_bramble_textures import OUT, guid_for
from gen_needle_card import bleed
from gen_cluster_atlas import lin, write_png, LUMA_PINE, NEEDLE

SEED = 20261225
CW, CH, COLS, ROWS = 256, 512, 4, 2
W, H = CW * COLS, CH * ROWS
SS = 2
MARGIN = 16
LUMA = LUMA_PINE


class Frond:
    def __init__(self, tuft, rng):
        self.tuft = Image.fromarray(tuft)
        self.rng = rng
        self.w, self.h = CW * SS, CH * SS
        self.canvas = Image.new('RGBA', (self.w, self.h), (0, 0, 0, 0))

    def paste_tuft(self, base, ang, length, shade):
        """a tuft whose base sits at base (px, y down) pointing at ang (deg, 0 = up, + = clockwise)"""
        t = self.tuft
        w = max(4, int(length * t.width / t.height * self.rng.uniform(0.6, 0.8)))
        h = max(4, int(length))
        im = t.resize((w, h), Image.LANCZOS)
        a = np.asarray(im).astype(np.float32)
        a[..., :3] *= shade
        im = Image.fromarray(np.clip(a, 0, 255).astype(np.uint8), 'RGBA')
        pad = Image.new('RGBA', (w, 2 * h), (0, 0, 0, 0))
        pad.paste(im, (0, 0))                                    # the base (bottom middle) at the pad's centre
        rot = pad.rotate(-ang, resample=Image.BICUBIC, expand=True)
        layer = Image.new('RGBA', self.canvas.size, (0, 0, 0, 0))
        layer.paste(rot, (int(base[0] - rot.width / 2), int(base[1] - rot.height / 2)), rot)
        self.canvas = Image.alpha_composite(self.canvas, layer)

    def twig(self, pts, r):
        d = ImageDraw.Draw(self.canvas)
        for a, b in zip(pts[:-1], pts[1:]):
            d.line([tuple(a), tuple(b)], fill=(96, 74, 52, 255), width=max(1, int(r)))

    def shoot(self, p0, ang, length, n, dense_from, width, back):
        rng = self.rng
        bend = rng.uniform(-7, 7)
        pts = [np.array(p0, float)]
        for k in range(1, 7):
            a2 = math.radians(ang + bend * k / 6)
            pts.append(pts[-1] + np.array([math.sin(a2), -math.cos(a2)]) * length / 6)
        self.twig(pts, width)
        side = 1 if rng.random() < 0.5 else -1
        tufts = []
        for i in range(n):
            f = dense_from + (0.9 - dense_from) * (i + rng.uniform(-0.25, 0.25)) / max(1, n - 1)
            f = min(max(f, 0.05), 0.95)
            k = min(int(f * 6), 5)
            p = pts[k] + (pts[k + 1] - pts[k]) * (f * 6 - k)
            spread = rng.uniform(20, 32) * side
            side = -side
            Lt = length * rng.uniform(0.31, 0.38) * (0.85 + 0.25 * f)
            tone = rng.choice([0.62, 0.8, 0.95]) * (0.85 + 0.15 * f) * back
            tufts.append((rng.uniform(), p, ang + bend * f + spread, Lt, tone))
        tufts.sort(key=lambda t: t[0])
        for _, p, a, L, s in tufts:
            self.paste_tuft(p, a, L, s)
        tip = pts[-1] - (pts[-1] - pts[-2]) * 1.3
        self.paste_tuft(tip, ang + bend, length * 0.26, rng.uniform(0.9, 1.05) * back)


def cell(tuft, kind, rng):
    f = Frond(tuft, rng)
    s = SS
    base = (CW * s / 2 + rng.uniform(-6, 6) * s, CH * s - (MARGIN + 4) * s)
    L = (CH - 2 * MARGIN - 40) * s * rng.uniform(0.82, 0.86)   # the tip tuft and the needles reach past the twig's end
    if kind in (1, 2, 3):
        for j in range(1 if kind == 1 else 2):
            fr = rng.uniform(0.25, 0.5)
            sd = 1 if (j + kind) % 2 else -1
            p = (base[0] + rng.uniform(-3, 3) * s, base[1] - L * fr)
            f.shoot(p, sd * rng.uniform(24, 34), L * rng.uniform(0.36, 0.46), 5, 0.15, 3 * s, 0.75)
    f.shoot(base, rng.uniform(-4, 4), L, 10 if kind != 3 else 8, 0.2, 4 * s, 1.0)
    arr = np.asarray(f.canvas).astype(np.float32) / 255.0
    yy, xx = (np.mgrid[0:f.h, 0:f.w] + 0.5) / np.array([f.h, f.w])[:, None, None]
    col = arr[..., :3].mean(-1) * (1.0 - 0.3 * yy)               # darker toward the base (image bottom = yy 1)
    alpha = arr[..., 3]
    # nothing in the margin; needles that would reach it fade out over 24 px first (no straight cut at the alpha test)
    edge = np.clip((np.minimum(np.minimum(xx * CW, (1 - xx) * CW), np.minimum(yy * CH, (1 - yy) * CH)) - MARGIN) / 24.0, 0, 1)
    return col * edge, alpha * edge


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
        k = LUMA / max(1e-6, float(lin(np.clip(rgb, 0, 1))[m].mean()))
        rgb = np.clip(rgb * k ** (1 / 2.4), 0, 1)
    rgb = bleed(rgb, cov)
    fills = []
    for k in range(8):
        cx, ry = k & 3, k >> 2
        y0 = (ROWS - 1 - ry) * CH
        fills.append(float((cov[y0:y0 + CH, cx * CW:(cx + 1) * CW] >= 0.5).mean()))
    return np.stack([rgb] * 3 + [cov], -1), fills


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument('--preview')
    ap.add_argument('--no-write', action='store_true')
    args = ap.parse_args()
    rng = np.random.default_rng(SEED)
    tuft = np.asarray(Image.open(NEEDLE).convert('RGBA'))
    tuft = tuft[: int(tuft.shape[0] * 0.66)]                    # the needles only
    atlas, fills = assemble([cell(tuft, k % 4, rng) for k in range(8)])
    print('frond fill per cell', ' '.join('%.3f' % f for f in fills), ' mean %.3f' % np.mean(fills))
    if not args.no_write:
        print('wrote', write_png('Frond_Pine.png', atlas))
    if args.preview:
        tint = np.array((0.11, 0.22, 0.12)) * 3.3
        rgb, a = atlas[..., :3], atlas[..., 3:]
        img = np.clip(rgb * tint * a / LUMA * 0.25 + np.array((0.62, 0.74, 0.90)) * (1 - a), 0, 1)
        Image.fromarray(np.round(img * 255).astype(np.uint8)).save(args.preview)


if __name__ == '__main__':
    main()

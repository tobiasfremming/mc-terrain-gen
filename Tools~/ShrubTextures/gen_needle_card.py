"""Generates the pine needle tuft card (plan 2026-12-23-gpu-trees-oak-pine, Task 1; redrawn in Task 9 as a tuft: long
needles fanning out and up from the distal part of a bare twig, not the Task 1 bottlebrush). No CC0 twig with alpha
exists on Poly Haven / ambientCG (ambientCG PineNeedles001 is fallen dry needles), so the card is drawn.

Run:  python -I gen_needle_card.py [--preview PATH] [--no-write]
numpy + PIL, deterministic (SEED). Output Textures/Shrub/Needle_Pine_Card.png, RGBA 512 (u) x 1024 (v), sRGB:
  v = 0 (image bottom) is the twig base, the twig runs up the middle to ~0.6; needles from ~0.42 up fan out and up to
  the card's top. The card stands for about 0.09 m x 0.18 m.
  rgb  neutral grey albedo detail (tint it in the shader), darker toward the twig (baked AO), bled into the
       transparent area so mips do not get dark or bright fringes
  a    coverage
The .meta is written only when missing: clamp, alpha from input, alphaIsTransparency, mips preserve coverage at 0.5.
"""
import argparse, os, sys
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))   # -I drops the script's directory from sys.path
import numpy as np
from PIL import Image, ImageDraw
from gen_bramble_textures import OUT, BARK, CLAMP, COMPRESSED, guid_for, write_meta

SEED = 20261223
W, H = 512, 1024
SS = 4                              # supersampling
PX_PER_M = H / 0.18
NAME = 'Needle_Pine_Card.png'
LUMA_TARGET = 0.249                  # linear rgb mean under alpha >= 0.5 of the Task 1 card (brightness kept)


def stroke(draw_c, draw_a, p0, p1, p2, w0, w1, value, rib):
    """A tapered quadratic Bezier in card pixels (y up), with a lighter midrib; w = full width."""
    t = np.linspace(0, 1, 40)[:, None]
    p = (1 - t) ** 2 * p0 + 2 * t * (1 - t) * p1 + t ** 2 * p2
    d = np.gradient(p, axis=0)
    n = np.stack([-d[:, 1], d[:, 0]], -1) / np.linalg.norm(d, axis=1, keepdims=True)
    w = w0 + (w1 - w0) * t
    w = w * np.minimum(1.0, (1 - t) / 0.12 + 0.2)            # pointed tip

    def poly(off_a, off_b):
        q = np.concatenate([p + n * w * off_a, (p + n * w * off_b)[::-1]])
        return [(x * SS, (H - y) * SS) for x, y in q]

    g = lambda v: int(np.clip(v, 0, 1) * 255 + 0.5)
    draw_a.polygon(poly(0.5, -0.5), fill=255)
    draw_c.polygon(poly(0.5, -0.5), fill=g(value * 0.80))     # shaded edges
    draw_c.polygon(poly(0.30, -0.22), fill=g(value))
    draw_c.polygon(poly(0.10, -0.02), fill=g(value + rib))


def draw_card(rng):
    """A pine tuft (Task 9, replacing the Task 1 bottlebrush that read as fern / spruce): a bare twig with bud scales over
    its lower ~45 %, then fascicles of three long needles (stylized density, coverage ~0.38 as the Task 1 card) from its distal ~55 % (from ~0.27 H to the tip at ~0.62 H), each
    fanning OUT and UP (the lower ones wider, the terminal tuft nearly straight up), long enough to fill the card's top.
    Needles are long (0.4-0.56 of the card) and slender; each leaves a little more outward and curls up toward its tip."""
    col = Image.new('L', (W * SS, H * SS), 128)
    alpha = Image.new('L', (W * SS, H * SS), 0)
    dc, da = ImageDraw.Draw(col), ImageDraw.Draw(alpha)

    def twig_x(y):
        return W * 0.5 + 6.0 * np.sin(y / H * 4.3 + 0.4) * min(1.0, y / 180.0)

    top = 0.62 * H                                            # the twig's tip: the tuft's centre
    y0 = 0.27 * H                                             # the first fascicle: needles on the distal ~55 % of the twig
    needles = []
    n_fasc = 70
    for i in range(n_fasc):
        u = float(np.clip((i + rng.uniform(-0.35, 0.35)) / (n_fasc - 1), 0, 1))   # 0 lowest .. 1 the tip
        y = y0 + (top - y0) * np.clip(u, 0, 1)
        side = rng.choice([-1, 1])                            # all round the shoot (a spiral), not a herringbone
        # out and up: the lower fascicles fan wide (to ~58 deg off the twig), the tip ones nearly straight up
        ang = np.radians(rng.uniform(3, 10) + (1 - u) ** 0.9 * rng.uniform(30, 52))
        length = rng.uniform(0.40, 0.56) * H * (0.9 + 0.1 * u)
        roll = rng.uniform(0.3, 1.0)                          # needles toward the viewer look closer to the twig
        base = np.array([twig_x(y), y])
        value = rng.uniform(0.60, 0.92)
        for k in (-1, 0, 1):                                  # stylized: three needles a fascicle (black pine 2, denser pads)
            a = ang + k * np.radians(rng.uniform(2.5, 7.0))
            ln = length * rng.uniform(0.92, 1.05)
            d = np.array([side * np.sin(a) * roll, np.cos(a)])
            d /= np.linalg.norm(d)
            room_y = (H - 6 - base[1]) / max(d[1], 1e-3)
            room_x = ((W - 8 - base[0]) if d[0] > 0 else (base[0] - 8)) / max(abs(d[0]), 1e-3)
            ln = min(ln, room_y, room_x)
            p2 = base + d * ln
            # the needle leaves a little more outward and curls up toward its tip (concave up)
            b0 = a + np.radians(rng.uniform(8, 16)) * (0.4 + 0.6 * (1 - u))
            e = np.array([side * np.sin(b0) * roll, np.cos(b0)]); e /= np.linalg.norm(e)
            p1 = base + e * ln * 0.5
            needles.append((rng.uniform(), base, p1, p2, value * rng.uniform(0.95, 1.05)))
    needles.sort(key=lambda s: s[0])                          # random depth order
    cut = len(needles) // 3

    def put(group, shade):
        for _, p0, p1, p2, v in group:
            stroke(dc, da, p0, p1, p2, 6.5, 4.0, v * shade, 0.08)

    put(needles[:cut], 0.80)                                  # the back layer, then the twig, then the front needles
    ys = np.linspace(0, top, 16)
    for ya, yb in zip(ys[:-1], ys[1:]):
        a = np.array([twig_x(ya), ya]); b = np.array([twig_x(yb), yb])
        wa = 15.0 - 6.0 * ya / top; wb = 15.0 - 6.0 * yb / top
        seg = [(a[0] - wa / 2, a[1]), (a[0] + wa / 2, a[1]), (b[0] + wb / 2, b[1] + 2), (b[0] - wb / 2, b[1] + 2)]
        pts = [(x * SS, (H - y) * SS) for x, y in seg]
        da.polygon(pts, fill=255); dc.polygon(pts, fill=int(0.34 * 255))
    for _ in range(170):                                      # bud scales / old needle scars on the bare twig
        y = rng.uniform(4, y0 + 20)
        x = twig_x(y) + rng.uniform(-0.38, 0.38) * (15.0 - 6.0 * y / top)
        box = [(x - 2.5) * SS, (H - y - 3.5) * SS, (x + 2.5) * SS, (H - y + 3.5) * SS]
        dc.ellipse(box, fill=int(rng.uniform(0.22, 0.50) * 255))
    for _ in range(7):                                        # a few short brown scale leaves standing off the bare part
        y = rng.uniform(40, y0 - 10); side = rng.choice([-1, 1])
        base = np.array([twig_x(y), y]); d = np.array([side * 0.55, 0.84]); ln = rng.uniform(10, 18)
        stroke(dc, da, base, base + d * ln * 0.5, base + d * ln, 4.0, 2.5, 0.30, 0.04)
    put(needles[cut:], 1.0)

    # AO: darker close to the twig axis and inside the tuft's root
    y = H - (np.arange(H * SS) + 0.5) / SS
    x = (np.arange(W * SS) + 0.5) / SS
    tx = W * 0.5 + 6.0 * np.sin(y / H * 4.3 + 0.4) * np.minimum(1.0, y / 180.0)
    dist = np.hypot(x[None, :] - tx[:, None], np.maximum(y - top, 0)[:, None])
    ao = 0.55 + 0.45 * np.clip((dist - 6) / 120.0, 0, 1)

    a = np.asarray(alpha, np.float32) / 255.0
    c = np.asarray(col, np.float32) / 255.0 * ao.astype(np.float32)

    def down(m):
        return m.reshape(H, SS, W, SS).mean((1, 3))

    cov = down(a)
    rgb = down(c * a) / np.maximum(cov, 1e-6)
    # keep the linear mean under the alpha at the Task 1 card's (0.249): Shrub.shader divides by SHRUB_CARD_LUMA, so
    # the needles keep their brightness without a shader change
    lin = lambda v: np.where(v <= 0.04045, v / 12.92, ((v + 0.055) / 1.055) ** 2.4)
    m = cov >= 0.5
    for _ in range(6):
        k = LUMA_TARGET / max(1e-6, float(lin(np.clip(rgb, 0, 1))[m].mean()))
        rgb = np.clip(rgb * k ** (1 / 2.4), 0, 1)
    return np.stack([bleed(rgb, cov)] * 3 + [cov], -1)


def bleed(rgb, cov):
    """Push-pull: fills texels without coverage from the coverage-weighted colour of ever larger neighbourhoods."""
    if rgb.shape == (1, 1):
        return rgb
    h, w = rgb.shape
    ph, pw = h + h % 2, w + w % 2
    c = np.pad(rgb * cov, ((0, ph - h), (0, pw - w)), 'edge')
    a = np.pad(cov, ((0, ph - h), (0, pw - w)), 'edge')
    c2 = c.reshape(ph // 2, 2, pw // 2, 2).mean((1, 3))
    a2 = a.reshape(ph // 2, 2, pw // 2, 2).mean((1, 3))
    coarse = bleed(c2 / np.maximum(a2, 1e-8), np.minimum(1.0, a2 * 4))
    up = np.repeat(np.repeat(coarse, 2, 0), 2, 1)[:h, :w]
    k = np.clip(cov * 8, 0, 1)
    return rgb * k + up * (1 - k)


def preview(path, card):
    """Left: the card on dark and on sky; right: green-tinted, at full, 1/4 and 1/8 size (alpha test 0.5)."""
    rgb, a = card[..., :3], card[..., 3:]
    def over(bg, tint=(1, 1, 1)):
        return Image.fromarray(np.round((rgb * tint * a + np.array(bg) * (1 - a)) * 255).astype(np.uint8))
    sheet = Image.new('RGB', (W * 3 + W // 4 + W // 8 + 40, H), (30, 30, 30))
    sheet.paste(over((0.10, 0.11, 0.12)), (0, 0))
    sheet.paste(over((0.62, 0.74, 0.90), (0.42, 0.62, 0.34)), (W + 10, 0))
    sheet.paste(Image.fromarray(np.round(rgb * 255).astype(np.uint8)), (W * 2 + 20, 0))
    x = W * 3 + 30
    for div in (4, 8):
        small = np.asarray(Image.fromarray(np.round(card * 255).astype(np.uint8), 'RGBA').resize(
            (W // div, H // div), Image.BOX), np.float64) / 255.0
        m = (small[..., 3:] >= 0.5)
        img = np.where(m, small[..., :3] * (0.42, 0.62, 0.34), (0.62, 0.74, 0.90))
        sheet.paste(Image.fromarray(np.round(img * 255).astype(np.uint8)), (x, 0))
        x += W // div + 10
    sheet.save(path)


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument('--preview')
    ap.add_argument('--no-write', action='store_true')
    args = ap.parse_args()
    card = draw_card(np.random.default_rng(SEED))
    px = np.clip(np.round(card * 255), 0, 255).astype(np.uint8)
    print(f'coverage mean {card[..., 3].mean():.3f}, above 0.5: {(card[..., 3] >= 0.5).mean():.3f}')
    if not args.no_write:
        os.makedirs(OUT, exist_ok=True)
        path = os.path.join(OUT, NAME)
        Image.fromarray(px, 'RGBA').save(path, optimize=True)
        write_meta(path, os.path.join(BARK, 'Bark_Hazel_Albedo.jpg.meta'), guid_for('Textures/Shrub/' + NAME),
                   CLAMP + COMPRESSED + (('    mipMapsPreserveCoverage: 0\n', '    mipMapsPreserveCoverage: 1\n'),
                            ('  alphaUsage: 0\n', '  alphaUsage: 1\n'),       # alpha source: from the file
                            ('  alphaIsTransparency: 0\n', '  alphaIsTransparency: 1\n')))
    if args.preview:
        preview(args.preview, px / 255.0)


if __name__ == '__main__':
    main()

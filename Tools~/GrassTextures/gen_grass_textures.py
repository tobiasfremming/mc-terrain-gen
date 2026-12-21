"""Generates every texture the Ghost-of-Tsushima grass uses (plan 2026-12-21-grass-ghost).

Run from the project root:  python -I Assets/TerrainGen/Tools~/GrassTextures/gen_grass_textures.py
Pure stdlib (zlib PNG writer), deterministic: the same seeds give the same bytes.

Textures (Assets/TerrainGen/Textures/Grass/, imported linear, wrap repeat; the .meta files are hand-written):
  GrassMap.png  256^2 RGBA, tileable. R = height scale (0..1 -> 0.6..1.4 in CSScatter), G = dryness (tips toward
                yellow), B = reserved type mask (0 for now), A = 1. Low-frequency periodic fBm; R and G use
                independent lattices so they are decorrelated.
  GrassColor.png 512^2 RGBA, tileable, imported sRGB, wrap repeat. Colour + alternate colours as a multiplier around
                sRGB grey 0.5 (Grass.shader: x unity's colour-space double, so grey 0.5 = x1): low-saturation value noise
                plus warm (yellow-olive) and cool (blue-green) alternate-colour patches on independent lattices.
  GrassVein.png 256x1, linear, clamp. Across the blade's width (u 0 edge .. 0.5 centre .. 1 edge): a bright centre
                vein, darker edges, faint parallel veins. Grass.shader divides by its mean (the 1x1 mip).
  GrassTypeMap.png 256^2 RGBA, tileable, linear, wrap repeat (look pass 1 Task 2). Grass-type weights: R = type 0
                (meadow), G = type 1 (short dry), B = A = 0 (types 2, 3 not defined yet). Soft blobs: a periodic fBm
                through a smoothstep, so dry patches have soft edges a few texels wide; CSScatter gathers 4 texels and
                picks a type per blade by its hash, which dithers the border. R + G = 1 everywhere.
  GrassGloss.png 256x1, linear, clamp. Smoothness across the width: 0.85 at the centre vein, 0.55 at the edges
                (look pass 1 Task 6); Grass.shader uses it as smoothness directly (x lerp(0.75, 1.1, t) toward the tip).
"""
import math, os, struct, sys, zlib

HERE = os.path.dirname(os.path.abspath(__file__))
OUT = os.path.normpath(os.path.join(HERE, '..', '..', 'Textures', 'Grass'))


def write_png(path, w, h, rows):
    """rows: list of bytes objects, each w*4 RGBA8."""
    raw = b''.join(b'\x00' + r for r in rows)
    def chunk(tag, data):
        c = tag + data
        return struct.pack('>I', len(data)) + c + struct.pack('>I', zlib.crc32(c) & 0xFFFFFFFF)
    png = b'\x89PNG\r\n\x1a\n' + chunk(b'IHDR', struct.pack('>IIBBBBB', w, h, 8, 6, 0, 0, 0))
    png += chunk(b'IDAT', zlib.compress(raw, 9)) + chunk(b'IEND', b'')
    with open(path, 'wb') as f:
        f.write(png)


def hash_u32(x):
    x &= 0xFFFFFFFF
    x ^= x >> 16; x = (x * 0x7FEB352D) & 0xFFFFFFFF
    x ^= x >> 15; x = (x * 0x846CA68B) & 0xFFFFFFFF
    x ^= x >> 16
    return x


def lattice(seed, period, i, j):
    i %= period; j %= period
    return hash_u32(seed * 0x9E3779B9 ^ hash_u32(i * 0x8DA6B343 ^ j * 0xD8163841)) / 4294967296.0


def periodic_value_noise(seed, period, u, v):
    """u, v in [0, 1): one tile; value noise on a period x period lattice that wraps."""
    x, y = u * period, v * period
    i, j = int(math.floor(x)), int(math.floor(y))
    fx, fy = x - i, y - j
    sx = fx * fx * fx * (fx * (fx * 6 - 15) + 10)
    sy = fy * fy * fy * (fy * (fy * 6 - 15) + 10)
    a = lattice(seed, period, i, j); b = lattice(seed, period, i + 1, j)
    c = lattice(seed, period, i, j + 1); d = lattice(seed, period, i + 1, j + 1)
    return (a + (b - a) * sx) + ((c + (d - c) * sx) - (a + (b - a) * sx)) * sy


def periodic_fbm(seed, u, v, base_period=3, octaves=4, gain=0.5):
    s, amp, norm, p = 0.0, 1.0, 0.0, base_period
    for k in range(octaves):
        s += amp * periodic_value_noise(seed + 101 * k, p, u, v)
        norm += amp; amp *= gain; p *= 2
    return s / norm


def normalise(img):
    lo, hi = min(img), max(img)
    return [(x - lo) / max(hi - lo, 1e-9) for x in img]


def grass_map(n=256):
    r = normalise([periodic_fbm(17, x / n, y / n) for y in range(n) for x in range(n)])
    # dryness: a different lattice, a little coarser, so dry patches do not line up with tall ones
    g = normalise([periodic_fbm(77, x / n, y / n, base_period=2) for y in range(n) for x in range(n)])
    rows = []
    for y in range(n):
        row = bytearray()
        for x in range(n):
            k = y * n + x
            row += bytes((int(r[k] * 255 + 0.5), int(g[k] * 255 + 0.5), 0, 255))
        rows.append(bytes(row))
    return rows, r, g


def smoothstep(a, b, x):
    t = min(max((x - a) / (b - a), 0.0), 1.0)
    return t * t * (3 - 2 * t)


TYPE_DRY_LO, TYPE_DRY_HI = 0.56, 0.68   # fBm (normalised) band where meadow turns into short dry grass


def grass_type_map(n=256):
    """Soft blobs of 'short dry' (G) in meadow (R). Base period 3 per tile (64 m): patches of roughly 10-20 m."""
    v = normalise([periodic_fbm(211, x / n, y / n, base_period=3, octaves=4) for y in range(n) for x in range(n)])
    dry = [smoothstep(TYPE_DRY_LO, TYPE_DRY_HI, x) for x in v]
    rows = []
    for y in range(n):
        row = bytearray()
        for x in range(n):
            g = int(dry[y * n + x] * 255 + 0.5)
            row += bytes((255 - g, g, 0, 0))
        rows.append(bytes(row))
    return rows, dry


GRASS_COLOR_DOUBLE = 4.59479380   # unity_ColorSpaceDouble in a Linear project (Grass.shader GRASS_COLOR_DOUBLE)


def srgb_to_linear(c):
    return c / 12.92 if c <= 0.04045 else ((c + 0.055) / 1.055) ** 2.4


def quant(c):
    return int(min(max(c, 0.0), 1.0) * 255 + 0.5)


def grass_color(n=512):
    """Multiplier around sRGB 0.5: value +-0.09, warm/cool alternate colours of low saturation."""
    val = normalise([periodic_fbm(31, x / n, y / n, base_period=4, octaves=4) for y in range(n) for x in range(n)])
    alt = normalise([periodic_fbm(53, x / n, y / n, base_period=3, octaves=3) for y in range(n) for x in range(n)])
    warm = (0.055, 0.025, -0.075)   # toward yellow-olive
    cool = (-0.045, 0.005, 0.035)   # toward blue-green
    px = []
    for k in range(n * n):
        v = 0.5 + 0.18 * (val[k] - 0.5)
        a = (alt[k] - 0.5) * 2.0            # -1 cool .. 1 warm
        w, c = max(a, 0.0), max(-a, 0.0)
        px.append([v + warm[i] * w + cool[i] * c for i in range(3)])
    # Neutral after the sRGB decode: Grass.shader multiplies the decoded colour by 4.5948 (Unity's linear colour-space
    # double), so each channel's LINEAR mean must be 1 / 4.5948. The warm/cool patches are not symmetric, so a gain per
    # channel (in sRGB value space, bisected) balances them: a blade's mean colour stays the biome colour.
    target = 1.0 / GRASS_COLOR_DOUBLE
    for ch in range(3):
        lo, hi = 0.5, 2.0
        for _ in range(60):
            k = 0.5 * (lo + hi)
            m = sum(srgb_to_linear(quant(p[ch] * k) / 255.0) for p in px) / len(px)
            if m < target: lo = k
            else: hi = k
        k = 0.5 * (lo + hi)
        for p in px: p[ch] = quant(p[ch] * k) / 255.0
    rows = []
    for y in range(n):
        row = bytearray()
        for x in range(n):
            row += bytes(tuple(int(round(c * 255)) for c in px[y * n + x]) + (255,))
        rows.append(bytes(row))
    return rows, val


def strip(values):
    row = bytearray()
    for v in values:
        b = int(min(max(v, 0.0), 1.0) * 255 + 0.5)
        row += bytes((b, b, b, 255))
    return [bytes(row)]


def vein_values(n=256):
    out = []
    for i in range(n):
        u = (i + 0.5) / n
        d = abs(u - 0.5) * 2.0                                  # 0 centre .. 1 edge
        v = 0.80 + 0.20 * math.exp(-(d / 0.07) ** 2)            # centre vein
        v *= 1.0 - 0.28 * (min(max((d - 0.55) / 0.45, 0.0), 1.0) ** 2)   # darker edges
        v += 0.035 * math.exp(-(((d * 4.0) % 1.0 - 0.5) / 0.12) ** 2) * (1.0 - d)   # faint parallel veins
        out.append(min(v, 1.0))
    return out


def gloss_values(n=256):
    out = []
    for i in range(n):
        u = (i + 0.5) / n
        d = abs(u - 0.5) * 2.0
        out.append(0.55 + 0.30 * math.exp(-(d / 0.35) ** 2))   # smoothness 0.85 centre vein .. 0.55 edge
    return out


def correlation(a, b):
    ma, mb = sum(a) / len(a), sum(b) / len(b)
    cov = sum((x - ma) * (y - mb) for x, y in zip(a, b))
    va = sum((x - ma) ** 2 for x in a); vb = sum((y - mb) ** 2 for y in b)
    return cov / math.sqrt(va * vb)


def main():
    os.makedirs(OUT, exist_ok=True)
    n = 256
    rows, r, g = grass_map(n)
    path = os.path.join(OUT, 'GrassMap.png')
    write_png(path, n, n, rows)
    # tileable check: the wrap seam step is no bigger than an interior step
    seam = max(abs(r[y * n] - r[y * n + n - 1]) for y in range(n))
    inner = max(abs(r[y * n + x] - r[y * n + x + 1]) for y in range(n) for x in range(n - 1))
    print('wrote %s  R/G correlation %.3f  seam step %.4f  max interior step %.4f' % (path, correlation(r, g), seam, inner))

    m = 512
    crow, val = grass_color(m)
    path = os.path.join(OUT, 'GrassColor.png')
    write_png(path, m, m, crow)
    seam = max(abs(val[y * m] - val[y * m + m - 1]) for y in range(m))
    inner = max(abs(val[y * m + x] - val[y * m + x + 1]) for y in range(m) for x in range(m - 1))
    mean = [sum(r[i] for r in crow for i in range(c, len(r), 4)) / (m * m * 255.0) for c in range(3)]
    print('wrote %s  mean sRGB (%.3f, %.3f, %.3f)  seam step %.4f  max interior step %.4f' % ((path,) + tuple(mean) + (seam, inner)))
    lin = [sum(srgb_to_linear(r[i] / 255.0) for r in crow for i in range(c, len(r), 4)) / (m * m) for c in range(3)]
    print('  linear mean (%.5f, %.5f, %.5f)  x %.4f = (%.4f, %.4f, %.4f)' % (tuple(lin) + (GRASS_COLOR_DOUBLE,) + tuple(v * GRASS_COLOR_DOUBLE for v in lin)))

    vein = vein_values()
    path = os.path.join(OUT, 'GrassVein.png')
    write_png(path, len(vein), 1, strip(vein))
    print('wrote %s  centre %.3f  edge %.3f  mean %.3f' % (path, vein[128], vein[0], sum(vein) / len(vein)))

    rows, dry = grass_type_map(n)
    path = os.path.join(OUT, 'GrassTypeMap.png')
    write_png(path, n, n, rows)
    seam = max(abs(dry[y * n] - dry[y * n + n - 1]) for y in range(n))
    inner = max(abs(dry[y * n + x] - dry[y * n + x + 1]) for y in range(n) for x in range(n - 1))
    cover = sum(dry) / len(dry)
    border = sum(1 for d in dry if 0.05 < d < 0.95) / len(dry)
    edge = sum(1 for y in range(n) for x in range(n) if (dry[y * n + x] >= 0.5) != (dry[y * n + (x + 1) % n] >= 0.5)) \
        + sum(1 for y in range(n) for x in range(n) if (dry[y * n + x] >= 0.5) != (dry[((y + 1) % n) * n + x] >= 0.5))
    # mean width of the soft band in texels ~ band area / (edge length in texels, ~ crossings x pi / 4)
    width = border * n * n / max(edge * math.pi / 4, 1)
    print('wrote %s  dry cover %.3f  soft band %.3f of texels, ~%.1f texels wide  seam step %.4f  max interior step %.4f'
          % (path, cover, border, width, seam, inner))

    gloss = gloss_values()
    path = os.path.join(OUT, 'GrassGloss.png')
    write_png(path, len(gloss), 1, strip(gloss))
    print('wrote %s  centre %.3f  edge %.3f' % (path, gloss[128], gloss[0]))


if __name__ == '__main__':
    sys.exit(main())

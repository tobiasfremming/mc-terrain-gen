"""Generates every texture the Ghost-of-Tsushima grass uses (plan 2026-12-21-grass-ghost).

Run from the project root:  python -I Assets/TerrainGen/Tools~/GrassTextures/gen_grass_textures.py
Pure stdlib (zlib PNG writer), deterministic: the same seeds give the same bytes.

Textures (Assets/TerrainGen/Textures/Grass/, imported linear, wrap repeat; the .meta files are hand-written):
  GrassMap.png  256^2 RGBA, tileable. R = height scale (0..1 -> 0.6..1.4 in CSScatter), G = dryness (tips toward
                yellow), B = reserved type mask (0 for now), A = 1. Low-frequency periodic fBm; R and G use
                independent lattices so they are decorrelated.
Task 7 adds the vein / gloss strips here.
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


if __name__ == '__main__':
    sys.exit(main())

"""Generates the bramble shrub's texture sets (plan 2026-12-22-bramble-berries-tips, Task 1).

Run from anywhere:  python Assets/TerrainGen/Tools~/ShrubTextures/gen_bramble_textures.py [--preview PATH]
numpy + PIL, deterministic (SEED below): the same seed gives the same pixels. The .meta files are written only when
missing, with guids derived from the asset path (md5), so re-running never changes a guid.

Outputs (Assets/TerrainGen/Textures/Shrub/):

  Berry set - a FULL-SPHERE OCTAHEDRAL map of one blackberry (512^2, wrap clamp). A texel stands for the direction d
  (unit, berry frame) from the berry centre; the berry frame's +Z points from the berry centre to the stalk (calyx),
  X/Y are arbitrary (rotate per berry by hash for variety). uv = oct_encode(d):
        d /= |d.x| + |d.y| + |d.z|
        xy = d.z >= 0 ? d.xy : (1 - |d.yx|) * sign(d.xy)       (sign(0) = +1)
        uv = xy * 0.5 + 0.5                                   (v up = PIL row 0 is v = 1, i.e. Unity's convention)
  so the calyx is the texture centre and the berry's free tip folds to the four corners.
    Berry_Drupelet_Albedo.png  sRGB. NEUTRAL grey drupelet pattern (tops ~0.85, dark seams, tiny dark style dot per
                               drupelet); the shader multiplies by a ripeness tint (green -> red -> black).
    Berry_Drupelet_Normal.png  OBJECT-SPACE normal in the berry frame, rgb = n * 0.5 + 0.5, LINEAR, imported as a
                               Default texture (textureType 0, sRGB off) - NOT a Unity normal map: object-space normals
                               have negative z, which UnpackNormal / BC5 would destroy. Decode n = tex * 2 - 1,
                               normalize, rotate by the berry frame.
    Berry_Drupelet_Mask.png    linear. R gloss (smoothness: high on drupelet tops, low in seams and on the style dot),
                               G AO, B height (0 seam .. 1 drupelet top), A sepal coverage (5 green sepals + the
                               receptacle around +Z; the shader lerps the albedo to a sepal green there, ripeness-free).

  Cane set - tileable along u (around the cane) and v (along it), 1024 (u) x 512 (v), the same channel layout as the
  hazel bark set (Shrub.shader's bark path: uv = metres / _BarkTile, u around, v along):
    Bark_Bramble_Albedo.jpg    sRGB: reddish-purple cane, faint lengthwise striations, pale blotchy waxy bloom,
                               light lenticel specks, sparse prickle bases. Already coloured: use _BarkDesaturate 0
                               and a near-white _BarkTint.
    Bark_Bramble_Normal.jpg    tangent-space OpenGL (+Y) normal map, x = u (around), y = v (along).
    Bark_Bramble_Mask.png      linear: R roughness, G AO, B height (white = high), A 255.
  The tile is authored square in metres (aspect handled), meant for _BarkTile ~ 0.10 m.

--preview PATH writes a contact sheet (tinted albedos, normal, mask, lit balls, cane tiled 2x2 + a lit cane).
"""
import argparse, hashlib, os
import numpy as np
from PIL import Image

SEED = 20261222
HERE = os.path.dirname(os.path.abspath(__file__))
OUT = os.path.normpath(os.path.join(HERE, '..', '..', 'Textures', 'Shrub'))
BARK = os.path.normpath(os.path.join(HERE, '..', '..', 'Textures', 'Bark'))
BERRY_N = 512
CANE_W, CANE_H = 1024, 512

# ripeness tints (sRGB at drupelet tops) and gloss scales, for the preview and as Task 3's starting values
RIPENESS = {
    'green': ((0.62, 0.72, 0.30), 0.45),
    'red':   ((0.72, 0.09, 0.12), 0.75),
    'black': ((0.10, 0.06, 0.12), 1.00),
}
SEPAL_SRGB = (0.30, 0.42, 0.16)


# ---------------------------------------------------------------- helpers
def srgb_to_lin(c):
    c = np.asarray(c, np.float64)
    return np.where(c <= 0.04045, c / 12.92, ((c + 0.055) / 1.055) ** 2.4)


def lin_to_srgb(c):
    c = np.clip(c, 0, 1)
    return np.where(c <= 0.0031308, c * 12.92, 1.055 * c ** (1 / 2.4) - 0.055)


def smoothstep(a, b, x):
    t = np.clip((x - a) / (b - a), 0, 1)
    return t * t * (3 - 2 * t)


def to8(a):
    return np.clip(np.round(a * 255.0), 0, 255).astype(np.uint8)


def oct_decode(u, v):
    """uv in [0,1] -> unit direction (inverse of the encode in the module doc)."""
    x, y = u * 2 - 1, v * 2 - 1
    z = 1 - np.abs(x) - np.abs(y)
    sx, sy = np.where(x >= 0, 1.0, -1.0), np.where(y >= 0, 1.0, -1.0)
    neg = z < 0
    x2 = np.where(neg, (1 - np.abs(y)) * sx, x)
    y2 = np.where(neg, (1 - np.abs(x)) * sy, y)
    d = np.stack([x2, y2, z], -1)
    return d / np.linalg.norm(d, axis=-1, keepdims=True)


def oct_encode(d):
    d = d / np.sum(np.abs(d), axis=-1, keepdims=True)
    x, y, z = d[..., 0], d[..., 1], d[..., 2]
    sx, sy = np.where(x >= 0, 1.0, -1.0), np.where(y >= 0, 1.0, -1.0)
    neg = z < 0
    x2 = np.where(neg, (1 - np.abs(y)) * sx, x)
    y2 = np.where(neg, (1 - np.abs(x)) * sy, y)
    return x2 * 0.5 + 0.5, y2 * 0.5 + 0.5


def sample_bilinear(img, u, v, wrap):
    """img [H, W, C] with row 0 = v 1 (PIL order). u, v any shape."""
    H, W = img.shape[:2]
    x = u * W - 0.5
    y = (1 - v) * H - 0.5
    x0, y0 = np.floor(x).astype(int), np.floor(y).astype(int)
    fx, fy = (x - x0)[..., None], (y - y0)[..., None]
    def idx(a, n):
        return np.mod(a, n) if wrap else np.clip(a, 0, n - 1)
    xa, xb, ya, yb = idx(x0, W), idx(x0 + 1, W), idx(y0, H), idx(y0 + 1, H)
    return (img[ya, xa] * (1 - fx) * (1 - fy) + img[ya, xb] * fx * (1 - fy)
            + img[yb, xa] * (1 - fx) * fy + img[yb, xb] * fx * fy)


# ---------------------------------------------------------------- berry
def berry_textures(rng):
    N = BERRY_N
    # texel centres -> directions (row 0 = v 1)
    u = (np.arange(N) + 0.5) / N
    v = 1 - (np.arange(N) + 0.5) / N
    U, V = np.meshgrid(u, v)
    d = oct_decode(U, V).reshape(-1, 3)

    # drupelet centres: a Fibonacci sphere, jittered, minus the calyx cap around +Z
    M = 96
    k = np.arange(M) + 0.5
    zc = 1 - 2 * k / M
    phi = k * np.pi * (3 - np.sqrt(5)) + rng.uniform(0, 2 * np.pi)
    c = np.stack([np.sqrt(1 - zc * zc) * np.cos(phi), np.sqrt(1 - zc * zc) * np.sin(phi), zc], -1)
    spacing = np.sqrt(4 * np.pi / M)
    c = c + rng.normal(0, 0.11 * spacing, c.shape)
    c /= np.linalg.norm(c, axis=1, keepdims=True)
    cap = 0.40                                     # rad: receptacle under the calyx, no drupelets
    c = c[np.arccos(np.clip(c[:, 2], -1, 1)) > cap]
    Mk = len(c)
    # each drupelet a small sphere centred inside the berry; radius from its nearest neighbour, so they press together
    Rc = 0.84
    cd = c @ c.T
    np.fill_diagonal(cd, -1)
    nn = np.arccos(np.clip(cd.max(1), -1, 1))       # angular gap to the nearest neighbour
    rho = 0.64 * nn * Rc * rng.uniform(0.92, 1.08, Mk)
    C = c * Rc

    t_best = np.full(len(d), Rc)
    t_second = np.full(len(d), Rc)
    owner = np.full(len(d), -1)
    for s in range(0, len(d), 32768):
        dd = d[s:s + 32768]
        b = dd @ C.T                                 # [n, Mk]
        disc = rho[None, :] ** 2 - (Rc * Rc - b * b)
        t = np.where((disc > 0) & (b > 0), b + np.sqrt(np.maximum(disc, 0)), -1.0)
        o = np.argsort(-t, axis=1)[:, :2]
        t1 = np.take_along_axis(t, o[:, :1], 1)[:, 0]
        t2 = np.take_along_axis(t, o[:, 1:2], 1)[:, 0]
        hit = t1 > Rc
        t_best[s:s + 32768] = np.where(hit, t1, Rc)
        t_second[s:s + 32768] = np.maximum(t2, Rc)
        owner[s:s + 32768] = np.where(hit, o[:, 0], -1)

    P = d * t_best[:, None]
    hasO = owner >= 0
    n = d.copy()
    n[hasO] = P[hasO] - C[owner[hasO]]
    n /= np.linalg.norm(n, axis=1, keepdims=True)
    # soften the very crease a touch (blend toward the berry normal where two domes meet), keeps mips calm
    crease = 1 - smoothstep(0.0, 0.012, t_best - t_second)
    n = n * (1 - 0.35 * crease[:, None]) + d * (0.35 * crease[:, None])
    n /= np.linalg.norm(n, axis=1, keepdims=True)

    # per-drupelet height 0..1 (relative to its own top, so small drupelets still reach 1)
    top = np.zeros(len(d)); top[:] = Rc
    tops = Rc * np.sum(c * c, 1) + rho              # approx outermost radius of each drupelet (b + rho with b = Rc)
    top[hasO] = tops[owner[hasO]]
    h = np.where(hasO, (t_best - Rc) / np.maximum(top - Rc, 1e-6), 0.0)
    h = np.clip(h, 0, 1)

    # style dot: the dried style at each drupelet's outer pole
    ang = np.zeros(len(d))
    ang[hasO] = np.arccos(np.clip(np.sum(d[hasO] * c[owner[hasO]], 1), -1, 1))
    rel = np.where(hasO, ang / np.maximum(nn[np.maximum(owner, 0)], 1e-6), 9)
    style = (1 - smoothstep(0.05, 0.085, rel)) * hasO
    # a short hair from the dot, toward a per-drupelet direction (cheap: a thin wedge in the drupelet's tangent plane)
    hair_dir = rng.normal(0, 1, (Mk, 3)); hair_dir -= c * np.sum(hair_dir * c, 1, keepdims=True)
    hair_dir /= np.linalg.norm(hair_dir, axis=1, keepdims=True)
    hair = np.zeros(len(d))
    if hasO.any():
        oi = owner[hasO]
        off = d[hasO] - c[oi] * np.sum(d[hasO] * c[oi], 1, keepdims=True)
        along = np.sum(off * hair_dir[oi], 1) / nn[oi]
        across = np.linalg.norm(off - hair_dir[oi] * (along * nn[oi])[:, None], axis=1) / nn[oi]
        hair[hasO] = (smoothstep(0.0, 0.02, along) * (1 - smoothstep(0.16, 0.24, along))
                      * (1 - smoothstep(0.004, 0.010, across)))
    style = np.maximum(style, 0.45 * hair)

    # albedo: neutral grey, lighter on tops, dark seams, per-drupelet value jitter, dark style
    jit = rng.uniform(-0.07, 0.07, Mk)
    val = 0.34 + 0.52 * h ** 0.6 + np.where(hasO, jit[np.maximum(owner, 0)], 0)
    val = val * (1 - 0.45 * crease)
    val = np.where(hasO, val, 0.30)
    val = val * (1 - 0.75 * style)
    # gloss / AO
    gloss = 0.18 + 0.72 * smoothstep(0.15, 0.85, h)
    gloss = gloss * (1 - 0.6 * crease) * (1 - 0.7 * style)
    ao = 0.30 + 0.70 * smoothstep(0.0, 0.55, h)
    ao = np.where(hasO, ao, 0.35)

    # sepals: 5 pointed lobes + the receptacle disc around +Z
    th = np.arccos(np.clip(d[:, 2], -1, 1))
    ph = np.arctan2(d[:, 1], d[:, 0])
    ph0 = rng.uniform(0, 2 * np.pi)
    lobe = np.zeros(len(d))
    for i in range(5):
        dp = np.angle(np.exp(1j * (ph - ph0 - 2 * np.pi * i / 5)))
        w = np.abs(dp) / (np.pi / 5 * 0.62)
        reach = 0.78 * np.maximum(1 - w, 0) ** 0.8
        lobe = np.maximum(lobe, 1 - smoothstep(reach - 0.03, reach + 0.01, th))
    sepal = np.maximum(lobe, 1 - smoothstep(cap - 0.10, cap - 0.02, th))
    sepal = np.clip(sepal, 0, 1)
    # under the sepals: smooth, matte, a faint midrib in the albedo
    gloss = gloss * (1 - 0.8 * sepal)
    n = n * (1 - sepal[:, None]) + d * sepal[:, None]
    n /= np.linalg.norm(n, axis=1, keepdims=True)
    val = val * (1 - sepal) + sepal * 0.62

    sh = (N, N)
    alb = np.repeat(np.clip(val, 0, 1).reshape(sh)[..., None], 3, -1)     # authored as sRGB-encoded grey
    nrm = (n.reshape(N, N, 3) * 0.5 + 0.5)
    mask = np.stack([gloss, ao, h, sepal], -1).reshape(N, N, 4)
    return alb, nrm, mask


# ---------------------------------------------------------------- cane
def spectral_noise(rng, H, W, band, aniso=(1.0, 1.0), beta=1.0):
    """Periodic noise over a square physical tile sampled W (u) x H (v). band = (lo, hi) cycles per tile; aniso scales
    the u / v frequencies before the band test (aniso v > 1 squeezes the spectrum toward low v -> streaks along v)."""
    ku = np.fft.fftfreq(W) * W
    kv = np.fft.fftfreq(H) * H
    KU, KV = np.meshgrid(ku, kv)
    k = np.sqrt((KU * aniso[0]) ** 2 + (KV * aniso[1]) ** 2)
    lo, hi = band
    f = smoothstep(lo * 0.5, lo, k) * (1 - smoothstep(hi, hi * 1.6, k)) / np.maximum(k, 1) ** beta
    f[0, 0] = 0
    w = rng.normal(0, 1, (H, W))
    r = np.real(np.fft.ifft2(np.fft.fft2(w) * f))
    return r / (r.std() + 1e-9)


def spots(rng, H, W, count, ru, rv, jitter=0.3):
    """Toroidal soft elliptical spots, radii in tile units. Returns (profile 0..1, id map)."""
    yy = (np.arange(H) + 0.5) / H
    xx = (np.arange(W) + 0.5) / W
    X, Y = np.meshgrid(xx, yy)
    out = np.zeros((H, W)); ids = np.full((H, W), -1)
    for i in range(count):
        cx, cy = rng.uniform(0, 1, 2)
        s = rng.uniform(1 - jitter, 1 + jitter)
        dx = (X - cx + 0.5) % 1 - 0.5
        dy = (Y - cy + 0.5) % 1 - 0.5
        r = np.sqrt((dx / (ru * s)) ** 2 + (dy / (rv * s)) ** 2)
        p = (1 - smoothstep(0.55, 1.0, r))
        ids = np.where(p > out, i, ids)
        out = np.maximum(out, p)
    return out, ids


def height_to_normal(h, strength, W, H):
    """Tangent-space GL normal from a periodic height (tile units), x = u, y = v."""
    du = (np.roll(h, -1, 1) - np.roll(h, 1, 1)) * 0.5 * W
    dv = -(np.roll(h, -1, 0) - np.roll(h, 1, 0)) * 0.5 * H     # row 0 = v 1, so +v is up the image
    n = np.stack([-du * strength, -dv * strength, np.ones_like(h)], -1)
    return n / np.linalg.norm(n, axis=-1, keepdims=True)


def cane_textures(rng):
    W, H = CANE_W, CANE_H
    low = spectral_noise(rng, H, W, (1, 4), beta=1.0)
    green = spectral_noise(rng, H, W, (1, 3), aniso=(1.0, 2.5))
    stri = spectral_noise(rng, H, W, (40, 140), aniso=(1.0, 30.0), beta=0.3)   # lengthwise striations
    stri_fine = spectral_noise(rng, H, W, (140, 320), aniso=(1.0, 40.0), beta=0.0)
    bloom_n = spectral_noise(rng, H, W, (2, 9), aniso=(1.0, 2.2), beta=0.8)
    bloom_d = spectral_noise(rng, H, W, (10, 40), aniso=(1.0, 3.0), beta=0.5)
    bloom = smoothstep(-0.1, 1.3, bloom_n + 0.35 * bloom_d)
    bloom_streak = smoothstep(0.6, 2.2, spectral_noise(rng, H, W, (6, 30), aniso=(1.0, 12.0)))
    bloom = np.clip(0.55 * bloom + 0.45 * bloom_streak, 0, 1)
    len_p, _ = spots(rng, H, W, 140, 0.0032, 0.0048)
    pr_p, _ = spots(rng, H, W, 7, 0.018, 0.034, jitter=0.25)
    # prickle bases: raised, redder, with a darker tip scar in the middle
    pr_scar = smoothstep(0.88, 0.99, pr_p)

    # colour (sRGB)
    deep = np.array([0.36, 0.11, 0.17]); light = np.array([0.52, 0.20, 0.23]); grn = np.array([0.40, 0.38, 0.19])
    base = deep + (light - deep) * smoothstep(-1.6, 1.6, low)[..., None]
    base = base + (grn - base) * (0.30 * smoothstep(0.2, 1.8, green))[..., None]
    base = base * (1 + 0.05 * stri[..., None] + 0.03 * stri_fine[..., None])
    bloom_c = np.array([0.66, 0.60, 0.66])
    col = base + (bloom_c - base) * (0.30 * bloom)[..., None]
    len_c = np.array([0.70, 0.58, 0.50])
    col = col + (len_c - col) * (0.70 * len_p)[..., None]
    pr_c = np.array([0.55, 0.14, 0.16])
    col = col + (pr_c - col) * (0.8 * pr_p * (1 - 0.6 * bloom))[..., None]
    col = col * (1 - 0.30 * pr_scar)[..., None]

    # height / normal / mask
    h = 0.12 * stri + 0.05 * stri_fine + 0.05 * low + 0.6 * len_p + 1.6 * pr_p ** 1.5 - 0.5 * pr_scar
    hn = (h - h.min()) / (h.max() - h.min())
    nrm = height_to_normal(h * 0.0012, 1.0, W, H)
    rough = 0.40 + 0.38 * bloom + 0.25 * len_p - 0.08 * pr_p + 0.03 * stri
    ao = 1 - 0.08 * smoothstep(0.0, 2.0, -stri) - 0.12 * pr_scar - 0.06 * smoothstep(0.1, 0.4, pr_p) * (1 - pr_p)
    mask = np.stack([np.clip(rough, 0, 1), np.clip(ao, 0, 1), hn, np.ones_like(hn)], -1)
    return np.clip(col, 0, 1), nrm * 0.5 + 0.5, mask


# ---------------------------------------------------------------- metas
def guid_for(rel):
    return hashlib.md5(('MarchingCubes/Assets/TerrainGen/' + rel).encode()).hexdigest()


def write_meta(path, template, guid, replace=()):
    if os.path.exists(path + '.meta'):
        return
    with open(template, 'rb') as f:
        t = f.read().decode('ascii')
    lines = t.split('\n')
    assert lines[1].startswith('guid: ')
    lines[1] = 'guid: ' + guid
    t = '\n'.join(lines)
    for a, b in replace:
        assert t.count(a) == 1, (template, a)
        t = t.replace(a, b)
    if not t.endswith('\n'):
        t += '\n'
    with open(path + '.meta', 'wb') as f:
        f.write(t.encode('ascii'))


CLAMP = (('    wrapU: 0\n    wrapV: 0\n    wrapW: 0\n', '    wrapU: 1\n    wrapV: 1\n    wrapW: 1\n'),)
ALPHA_FROM_INPUT = (('  alphaUsage: 0\n', '  alphaUsage: 1\n'),)     # the hazel template drops alpha
COMPRESSED = (('    textureCompression: 0\n', '    textureCompression: 1\n'),)   # tree textures


def write_all(alb, nrm, mask, calb, cnrm, cmask):
    os.makedirs(OUT, exist_ok=True)
    folder_meta = OUT + '.meta'
    write_meta(OUT, os.path.join(BARK + '.meta'), guid_for('Textures/Shrub'))
    A = os.path.join(BARK, 'Bark_Hazel_Albedo.jpg.meta')
    Nm = os.path.join(BARK, 'Bark_Hazel_Normal.jpg.meta')
    Mm = os.path.join(BARK, 'Bark_Hazel_Mask.png.meta')
    S = os.path.join(BARK, 'SOURCES.md.meta')

    def save(name, arr, tmpl, repl=(), **kw):
        p = os.path.join(OUT, name)
        mode = 'RGBA' if arr.shape[-1] == 4 else 'RGB'
        Image.fromarray(to8(arr), mode).save(p, **kw)
        write_meta(p, tmpl, guid_for('Textures/Shrub/' + name), repl)

    save('Berry_Drupelet_Albedo.png', alb, A, CLAMP, optimize=True)
    save('Berry_Drupelet_Normal.png', nrm, Mm, CLAMP, optimize=True)   # object space: Default type, linear
    save('Berry_Drupelet_Mask.png', mask, Mm, CLAMP + ALPHA_FROM_INPUT, optimize=True)
    save('Bark_Bramble_Albedo.jpg', calb, A, quality=88)
    save('Bark_Bramble_Normal.jpg', cnrm, Nm, quality=94, subsampling=0)
    save('Bark_Bramble_Mask.png', cmask, Mm, optimize=True)
    src = os.path.join(OUT, 'SOURCES.md')
    keep = ''                                       # other scripts' notes live below the marker: keep them
    if os.path.exists(src):
        with open(src, encoding='utf-8') as f:
            old = f.read()
        at = old.find(SOURCES_MARKER)
        if at >= 0:
            keep = '\n' + old[at:]
    with open(src, 'w', newline='\n', encoding='utf-8') as f:
        f.write(SOURCES_MD + keep)
    write_meta(src, S, guid_for('Textures/Shrub/SOURCES.md'))


SOURCES_MARKER = '<!-- downloaded CC0 sets (pack_tree_textures.py) -->'

SOURCES_MD = f"""# Shrub texture sources

The berry and bramble files in this table are generated (no third-party source) by `Assets/TerrainGen/Tools~/ShrubTextures/gen_bramble_textures.py`
(numpy + PIL), seed `{SEED}`. Re-run the script to rebuild them; the .meta files are kept (written only when missing,
guids derived from the asset path). Plan: `docs/superpowers/plans/2026-12-22-bramble-berries-tips.md`, Task 1.

| File | Size | Import | Content |
|---|---|---|---|
| `Berry_Drupelet_Albedo.png` | 512 | sRGB, clamp | full-sphere octahedral map of one blackberry, berry frame +Z = toward the stalk. Neutral grey drupelets (dark seams, style dot); tint per ripeness in the shader |
| `Berry_Drupelet_Normal.png` | 512 | linear, Default type (NOT normal map), clamp | object-space normal in the berry frame, rgb = n * 0.5 + 0.5 |
| `Berry_Drupelet_Mask.png` | 512 | linear, clamp | R gloss (smoothness), G AO, B height, A sepal coverage |
| `Bark_Bramble_Albedo.jpg` | 1024 x 512 | sRGB, repeat | reddish-purple cane, lengthwise striations, waxy bloom, lenticels, prickle bases; u around, v along, square tile in metres (~0.10 m) |
| `Bark_Bramble_Normal.jpg` | 1024 x 512 | normal map (OpenGL +Y), repeat | from the cane height |
| `Bark_Bramble_Mask.png` | 1024 x 512 | linear, repeat | R roughness, G AO, B height, A 255 (the hazel bark layout) |

Octahedral encode (berry frame direction d -> uv): `d /= |d.x|+|d.y|+|d.z|; xy = d.z >= 0 ? d.xy : (1-|d.yx|)*sign(d.xy); uv = xy*0.5+0.5`.
"""


# ---------------------------------------------------------------- preview
def rot(axis, a):
    axis = np.asarray(axis, float) / np.linalg.norm(axis)
    K = np.array([[0, -axis[2], axis[1]], [axis[2], 0, -axis[0]], [-axis[1], axis[0], 0]])
    return np.eye(3) + np.sin(a) * K + (1 - np.cos(a)) * K @ K


def lit_ball(alb, nrm, mask, ripe, R, size=256, elong=1.18):
    tint, gscale = RIPENESS[ripe]
    tint_l = srgb_to_lin(tint)
    sep_l = srgb_to_lin(SEPAL_SRGB)
    ys, xs = np.mgrid[0:size, 0:size]
    x = (xs + 0.5) / size * 2 - 1
    y = 1 - (ys + 0.5) / size * 2
    x = x * elong                                   # berries are a bit longer than wide along the stalk axis
    r2 = x * x + y * y
    inside = r2 < 1
    z = np.sqrt(np.maximum(0, 1 - r2))
    p = np.stack([x, y, z], -1)                     # view space, camera looks down -z
    d_b = p @ R                                     # R: berry -> view, so view -> berry = R^T, row-vector form p @ R
    u, v = oct_encode(d_b)
    a = sample_bilinear(alb, u, v, False)
    nn = sample_bilinear(nrm, u, v, False) * 2 - 1
    m = sample_bilinear(mask, u, v, False)
    n_v = nn @ R.T
    n_v /= np.linalg.norm(n_v, axis=-1, keepdims=True)
    L = np.array([-0.45, 0.65, 0.62]); L /= np.linalg.norm(L)
    V = np.array([0, 0, 1.0]); Hh = (L + V) / np.linalg.norm(L + V)
    al = srgb_to_lin(a) * tint_l / srgb_to_lin(0.85)
    al = al * (1 - m[..., 3:4]) + sep_l * m[..., 3:4]
    ndl = np.clip(n_v @ L, 0, 1)[..., None]
    ao = m[..., 1:2]
    g = np.clip(m[..., 0:1] * gscale, 0, 1)
    power = 2 ** (2 + 9 * g)
    spec = (np.clip(n_v @ Hh, 0, 1)[..., None] ** power) * (power + 8) / (8 * np.pi) * 0.04 * g * 4
    fres = 0.04 + 0.96 * (1 - np.clip(n_v @ V, 0, 1)[..., None]) ** 5
    col = al * (ndl * 1.1 + 0.18 * ao) + spec * ndl + fres * 0.08 * g * ao
    bg = np.array([0.20, 0.22, 0.20])
    col = np.where(inside[..., None], col, srgb_to_lin(bg))
    return lin_to_srgb(col)


def lit_cane(calb, cnrm, cmask, width=160, height=512, girth_tiles=0.3):
    xs = (np.arange(width) + 0.5) / width * 2 - 1
    ang = np.arcsin(np.clip(xs, -1, 1))             # around the cylinder, facing the camera at 0
    u = (ang / (2 * np.pi)) * girth_tiles % 1.0
    vv = (np.arange(height) + 0.5) / height * (girth_tiles / np.pi * height / width * 1.0)
    U, Vv = np.meshgrid(u, vv)
    a = sample_bilinear(calb, U, 1 - Vv, True)
    nt = sample_bilinear(cnrm, U, 1 - Vv, True) * 2 - 1
    m = sample_bilinear(cmask, U, 1 - Vv, True)
    A = ang[None, :]
    N0 = np.stack([np.sin(A), np.zeros_like(A), np.cos(A)], -1) * np.ones((height, 1, 1))
    T = np.stack([np.cos(A), np.zeros_like(A), -np.sin(A)], -1) * np.ones((height, 1, 1))
    B = np.array([0, -1.0, 0]) * np.ones((height, width, 1))     # v increases down the image here
    n = T * nt[..., 0:1] + B * nt[..., 1:2] + N0 * nt[..., 2:3]
    n /= np.linalg.norm(n, axis=-1, keepdims=True)
    L = np.array([-0.45, 0.55, 0.70]); L /= np.linalg.norm(L)
    Hh = (L + np.array([0, 0, 1.0])); Hh /= np.linalg.norm(Hh)
    rough = np.maximum(0.45, m[..., 0:1])
    power = 2 / np.maximum(rough ** 4, 1e-3) - 2
    spec = np.clip(n @ Hh, 0, 1)[..., None] ** power * (power + 8) / (8 * np.pi) * 0.04
    col = srgb_to_lin(a) * (np.clip(n @ L, 0, 1)[..., None] * 1.1 + 0.2 * m[..., 1:2]) + spec
    return lin_to_srgb(col)


def label(img, text):
    from PIL import ImageDraw
    d = ImageDraw.Draw(img)
    d.rectangle([0, 0, 8 + 6 * len(text), 14], fill=(0, 0, 0))
    d.text((4, 2), text, fill=(255, 255, 255))
    return img


def preview(path, alb, nrm, mask, calb, cnrm, cmask):
    T = 256
    tiles = []
    def im(a, t=T, sz=None):
        x = Image.fromarray(to8(a[..., :3] if a.shape[-1] >= 3 else a))
        return x.resize(sz or (t, t), Image.LANCZOS)
    row1 = []
    for r in RIPENESS:
        tint = np.array(RIPENESS[r][0])
        t_alb = lin_to_srgb(srgb_to_lin(alb) * srgb_to_lin(tint) / srgb_to_lin(0.85))
        t_alb = t_alb * (1 - mask[..., 3:4]) + np.array(SEPAL_SRGB) * mask[..., 3:4]
        row1.append(label(im(t_alb), f'albedo x {r}'))
    row1.append(label(im(nrm), 'normal (obj space)'))
    row1.append(label(im(mask[..., :3]), 'mask RGB gloss/AO/h'))
    row1.append(label(im(np.repeat(mask[..., 3:4], 3, -1)), 'mask A sepal'))
    row2 = []
    R_side = rot([1, 0, 0], -np.pi / 2)                # stalk (+Z berry) up the screen (+Y view)
    R_tilt = rot([0, 1, 0], 0.9) @ rot([1, 0, 0], -np.pi / 2 + 0.55)
    R_tip = rot([1, 0, 0], -np.pi / 2 - 1.1)            # look from below at the free tip
    for r in RIPENESS:
        row2.append(label(Image.fromarray(to8(lit_ball(alb, nrm, mask, r, R_side))), f'lit {r} side'))
    row2.append(label(Image.fromarray(to8(lit_ball(alb, nrm, mask, 'black', R_tilt))), 'lit black tilted'))
    row2.append(label(Image.fromarray(to8(lit_ball(alb, nrm, mask, 'black', R_tip))), 'lit black from below'))
    row2.append(label(Image.fromarray(to8(lit_ball(alb, nrm, mask, 'red', R_tilt))), 'lit red tilted'))
    # cane row: 2x2 tiles of each map (physical square tile -> 256 px square), lit cylinder
    def tile2(a):
        t = np.array(Image.fromarray(to8(a[..., :3])).resize((T // 2, T // 2), Image.LANCZOS)) / 255.0
        return np.concatenate([np.concatenate([t, t], 1)] * 2, 0)
    row3 = [label(Image.fromarray(to8(tile2(calb))), 'cane albedo 2x2'),
            label(Image.fromarray(to8(tile2(cnrm))), 'cane normal 2x2'),
            label(Image.fromarray(to8(tile2(cmask))), 'cane mask 2x2')]
    full = np.array(Image.fromarray(to8(calb)).resize((T * 2, T), Image.LANCZOS)) / 255.0
    row3.append(label(Image.fromarray(to8(full[:, :T])), 'cane albedo 1:1 crop'))
    canes = [lit_cane(calb, cnrm, cmask, 120, T, g) for g in (0.25, 0.5)]
    pad = np.full((T, 8, 3), 0.2)
    cane_img = np.concatenate([pad, canes[0], pad, canes[1], pad], 1)
    row3.append(label(Image.fromarray(to8(cane_img)), 'lit canes'))
    W = 6 * T
    sheet = Image.new('RGB', (W, 3 * T), (40, 44, 40))
    for ri, row in enumerate([row1, row2, row3]):
        x = 0
        for t in row:
            sheet.paste(t, (x, ri * T)); x += t.size[0]
    sheet.save(path)


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument('--preview')
    ap.add_argument('--no-write', action='store_true')
    a = ap.parse_args()
    rng = np.random.default_rng(SEED)
    alb, nrm, mask = berry_textures(rng)
    calb, cnrm, cmask = cane_textures(np.random.default_rng(SEED + 1))
    if not a.no_write:
        write_all(alb, nrm, mask, calb, cnrm, cmask)
    if a.preview:
        # preview from the 8-bit files' values so it shows what Unity gets
        q = lambda x: to8(x) / 255.0
        preview(a.preview, q(alb), q(nrm), q(mask), q(calb), q(cnrm), q(cmask))


if __name__ == '__main__':
    main()

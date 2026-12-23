"""Packs a downloaded CC0 PBR set into the shrub bark layout (plan 2026-12-23-gpu-trees-oak-pine, Task 1).

Run:  python -I pack_tree_textures.py <set_dir> <source:ambientcg|polyhaven> <asset_id> <Name>
                [--prefix Bark|Wood] [--rotate 0|90] [--size 2048]

Input names in <set_dir>:
  ambientCG   <id>_2K-JPG_{Color,NormalGL,Roughness,AmbientOcclusion,Displacement}.jpg
  Poly Haven  <id>_{diff,nor_gl,rough,ao,disp}_2k.jpg (or <id>_arm_2k.jpg: R AO, G roughness)
Output (Textures/Shrub), grain along v:
  <Prefix>_<Name>_Albedo.jpg  sRGB, q86
  <Prefix>_<Name>_Normal.jpg  OpenGL (+Y), q92, 4:4:4
  <Prefix>_<Name>_Mask.png    linear, long side 1024: R roughness, G AO, B height, A 255
plus .meta files (written only when missing, guids from the asset path).
Missing roughness -> 0.85; missing AO -> cavity AO from the height; missing height -> blurred albedo luminance.
A 1:2 (or 2:1) set is doubled along its short side to a square tile (one tile size for u and v in the shader),
the second copy shifted by half the long side and stitched along a minimum-difference cut.
--rotate 90 turns the whole set counter-clockwise, tangent-space normals with it.
"""
import argparse, os, sys
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))   # -I drops the script's directory from sys.path
import numpy as np
from PIL import Image, ImageFile, ImageFilter
from gen_bramble_textures import OUT, BARK, COMPRESSED, guid_for, write_meta

ImageFile.MAXBLOCK = 1 << 27   # optimize=True needs a big encoder buffer for 2K JPGs

NAMES = {
    'ambientcg': ('{id}_2K-JPG_{k}.jpg', dict(color='Color', normal='NormalGL', rough='Roughness',
                                             ao='AmbientOcclusion', height='Displacement')),
    'polyhaven': ('{id}_{k}_2k.jpg', dict(color='diff', normal='nor_gl', rough='rough', ao='ao',
                                          height='disp', arm='arm')),
}


def height_to_normal(h, strength=8.0):
    """Tangent-space GL normal (uint8 RGB) of a periodic height [H, W] in PIL row order (row 0 = v 1)."""
    du = (np.roll(h, -1, 1) - np.roll(h, 1, 1)) * 0.5
    dv = -(np.roll(h, -1, 0) - np.roll(h, 1, 0)) * 0.5
    n = np.stack([-du * strength, -dv * strength, np.ones_like(h)], -1)
    n /= np.linalg.norm(n, axis=-1, keepdims=True)
    return np.round((n * 0.5 + 0.5) * 255.0).astype(np.uint8)


def rotate_set(maps, deg):
    """Turns every map in the dict counter-clockwise by 0 or 90 degrees; maps['normal'] also turns its vectors."""
    if deg == 0:
        return dict(maps)
    assert deg == 90, deg
    out = {k: np.rot90(v).copy() for k, v in maps.items()}
    if 'normal' in out:
        n = out['normal']
        nx, ny = n[..., 0].copy(), n[..., 1].copy()
        n[..., 0] = 255 - ny          # (nx, ny) -> (-ny, nx) on the 0..255 encoding
        n[..., 1] = nx
    return out


def min_cut(cost):
    """Cheapest top-to-bottom path through cost[rows, cols], moving at most one column per row, periodic in rows."""
    rows, cols = cost.shape
    big = np.concatenate([cost] * 3)
    total = big[0].copy()
    step = np.zeros(big.shape, np.int8)
    for y in range(1, len(big)):
        prev = np.stack([np.r_[np.inf, total[:-1]], total, np.r_[total[1:], np.inf]])
        k = prev.argmin(0)
        step[y] = k - 1
        total = big[y] + prev[k, np.arange(cols)]
    path = np.empty(len(big), int)
    path[-1] = total.argmin()
    for y in range(len(big) - 1, 0, -1):
        path[y - 1] = path[y] + step[y, path[y]]
    return path[rows:2 * rows]


def square(maps):
    """Doubles a 1:2 (or 2:1) set along its short side to a square: the shader has one tile size for u and v. The
    second copy is shifted by half the long side so features do not repeat side by side. A shifted copy does not
    match its neighbour at the join, so the two are stitched along the path where they differ least (found on the
    albedo, scaled to every map's size) with a short feather; the same path serves both joins, so it still tiles."""
    h, w = next(iter(maps.values())).shape[:2]
    if h == w:
        return dict(maps)                                   # every map has the same aspect, at its own size
    if w > h:                                               # same thing with the axes swapped
        swap = lambda m: {k: np.swapaxes(v, 0, 1) for k, v in m.items()}
        return swap(square(swap(maps)))
    assert h == 2 * w, (h, w)
    half = max(2, w // 8)                                   # half width of the overlap the cut may wander in
    feather = max(1, w // 32)
    guide = np.asarray(maps['albedo'] if 'albedo' in maps else next(iter(maps.values())), np.float64)
    guide = guide.reshape(h, w, -1)
    d = np.arange(-half, half)                              # columns relative to the join
    cost = np.abs(guide[:, d % w] - np.roll(guide, h // 2, 0)[:, d % w]).sum(-1)
    margin = min(half - 1, feather // 2 + 1)
    cost[:, :margin] += 1e9
    cost[:, 2 * half - margin:] += 1e9
    path = d[min_cut(cost)]

    x = np.arange(2 * w)
    weight = np.tile((x >= w).astype(np.float64), (h, 1))   # 0 = first copy, 1 = shifted copy
    for join, rising in ((w, True), (0, False)):
        cols = (join + d) % (2 * w)
        t = np.clip((d[None, :] + 0.5 - path[:, None]) / feather + 0.5, 0, 1)
        t = t * t * (3 - 2 * t)
        weight[:, cols] = t if rising else 1 - t

    weight_img = Image.fromarray(weight.astype(np.float32))
    out = {}
    for k, v in maps.items():
        vh, vw = v.shape[:2]
        first = np.concatenate([v, v], 1)
        second = np.roll(first, vh // 2, 0)
        a = weight if vh == h else np.asarray(weight_img.resize((2 * vw, vh), Image.BILINEAR), np.float64)
        a = a.reshape(a.shape + (1,) * (v.ndim - 2))
        m = first * (1 - a) + second * a
        if k == 'normal':                                   # blended vectors are renormalised
            n = m / 255.0 * 2 - 1
            n /= np.maximum(np.linalg.norm(n, axis=-1, keepdims=True), 1e-6)
            m = (n * 0.5 + 0.5) * 255.0
            m = np.where((a > 0) & (a < 1), m, first * (1 - a) + second * a)
        out[k] = np.round(m).astype(v.dtype) if v.dtype == np.uint8 else m
    return out


def cavity_ao(height, floor=0.4):
    """AO for a set without an AO map, from its periodic height [H, W] in 0..1: texels below their blurred
    surroundings are darkened, flat and raised ones stay 1. The strength puts the deeper fissures near 0.6."""
    rows, cols = height.shape
    sigma = max(2.0, cols / 64.0)
    ky = np.fft.fftfreq(rows)[:, None]
    kx = np.fft.fftfreq(cols)[None, :]
    g = np.exp(-2 * (np.pi * sigma) ** 2 * (kx * kx + ky * ky))
    blurred = np.real(np.fft.ifft2(np.fft.fft2(height) * g))
    cavity = np.maximum(0.0, blurred - height)
    deep = cavity[cavity > 1e-3]
    if deep.size == 0:
        return np.ones_like(height)
    k = min(0.4 / np.percentile(deep, 90), 16.0)            # capped: a nearly flat surface is not turned into noise
    return np.clip(1.0 - k * cavity, floor, 1.0)


def pack_mask(rough, ao, height):
    """Three [H, W] arrays in 0..1 -> uint8 RGBA: R roughness, G AO, B height, A 255."""
    rgb = [np.clip(np.round(np.asarray(a, np.float64) * 255.0), 0, 255).astype(np.uint8) for a in (rough, ao, height)]
    return np.stack(rgb + [np.full_like(rgb[0], 255)], -1)


def load(set_dir, source, asset_id, kind, mode):
    pattern, kinds = NAMES[source]
    if kind not in kinds:
        return None
    p = os.path.join(set_dir, pattern.format(id=asset_id, k=kinds[kind]))
    return Image.open(p).convert(mode) if os.path.exists(p) else None


def fit(size, long_side):
    s = min(1.0, long_side / max(size))
    return (round(size[0] * s), round(size[1] * s))


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument('set_dir')
    ap.add_argument('source', choices=sorted(NAMES))
    ap.add_argument('asset_id')
    ap.add_argument('name')
    ap.add_argument('--prefix', choices=('Bark', 'Wood'), default='Bark')
    ap.add_argument('--rotate', type=int, choices=(0, 90), default=0)
    ap.add_argument('--size', type=int, default=2048)
    a = ap.parse_args()

    def get(kind, mode):
        return load(a.set_dir, a.source, a.asset_id, kind, mode)

    col, nrm = get('color', 'RGB'), get('normal', 'RGB')
    if col is None or nrm is None:
        sys.exit(f'no colour or normal map for {a.asset_id} in {a.set_dir}')
    size = fit(col.size, a.size)
    msize = fit(col.size, 1024)

    def scalar(img):
        return np.asarray(img.resize(msize, Image.LANCZOS), np.float64) / 255.0

    arm = get('arm', 'RGB')
    rough, ao, height = get('rough', 'L'), get('ao', 'L'), get('height', 'L')
    if rough is None and arm is not None:
        rough = arm.getchannel('G')
    if ao is None and arm is not None:
        ao = arm.getchannel('R')
    if height is None:
        print('no height map: using blurred albedo luminance')
        height = col.convert('L').filter(ImageFilter.GaussianBlur(3))
    shape = (msize[1], msize[0])
    maps = {
        'albedo': np.asarray(col.resize(size, Image.LANCZOS)),
        'normal': np.asarray(nrm.resize(size, Image.LANCZOS)),
        'rough': scalar(rough) if rough is not None else np.full(shape, 0.85),
        'height': scalar(height),
    }
    if ao is not None:
        maps['ao'] = scalar(ao)
    maps = square(rotate_set(maps, a.rotate))
    if 'ao' not in maps:
        print('no AO map: cavity AO from the height')
        maps['ao'] = cavity_ao(maps['height'])

    os.makedirs(OUT, exist_ok=True)

    def save(kind, ext, arr, **kw):
        name = f'{a.prefix}_{a.name}_{kind}.{ext}'
        path = os.path.join(OUT, name)
        Image.fromarray(np.ascontiguousarray(arr)).save(path, **kw)
        write_meta(path, os.path.join(BARK, f'Bark_Hazel_{kind}.{ext}.meta'), guid_for('Textures/Shrub/' + name), COMPRESSED)
        print(name, arr.shape, os.path.getsize(path))

    save('Albedo', 'jpg', maps['albedo'], quality=86, optimize=True, subsampling=2)
    save('Normal', 'jpg', maps['normal'], quality=92, optimize=True, subsampling=0)
    save('Mask', 'png', pack_mask(maps['rough'], maps['ao'], maps['height']), optimize=True)


if __name__ == '__main__':
    main()

"""The snow part of the plants' far cards without the Editor, as PlantPrototypeBaker.BakeImpostors makes it: python atlas.py [Oak Fern ...]; no name: all that have none.
An atlas holds the colour in the lower two thirds of its height; above it on the left the same frames at half size: how much of each texel carries snow."""
import glob, os, subprocess, tempfile, sys, numpy as np
from concurrent.futures import ThreadPoolExecutor
from PIL import Image
HERE = os.path.dirname(os.path.abspath(__file__)); SETS = os.path.join(HERE, "..", "..", "Config", "Flora", "Prototypes")
def spread(v, has, passes):
    """Empty texels take the mean of their full neighbours, ring by ring."""
    v, has = v.copy(), has.copy()
    for _ in range(passes):
        s = np.zeros_like(v); n = np.zeros(has.shape)
        for dy in (-1, 0, 1):
            for dx in (-1, 0, 1):
                if dx or dy:
                    h = np.pad(has, 1)[1 + dy:has.shape[0] + 1 + dy, 1 + dx:has.shape[1] + 1 + dx]; q = np.pad(v, ((1, 1), (1, 1), (0, 0)))[1 + dy:has.shape[0] + 1 + dy, 1 + dx:has.shape[1] + 1 + dx]
                    s += q * h[..., None]; n += h
        new = ~has & (n > 0); v[new] = s[new] / n[new][:, None]; has |= new
    return v
def make(old, raw):
    im = np.asarray(Image.open(old).convert('RGBA')); h, w = im.shape[:2]; assert w == 1536 and h % 128 == 0, 'has it already?'
    c = im.astype(float); c[..., :3] = spread(c[..., :3], im[..., 3] > 0, 3)
    b = np.fromfile(raw, 'f4').reshape(h // 2, w // 2, 2)[::-1]; m = np.where(b[..., 1] > 0, b[..., 0] / np.maximum(b[..., 1], 1), 0)
    mean = b[..., 0].sum() / b[..., 1].sum(); f = spread(np.where(b[..., 1] > 0, m, mean)[..., None], b[..., 1] > 0, 3)[..., 0]
    s = np.where(f <= .0031308, f * 12.92, 1.055 * f ** (1 / 2.4) - .055); top = np.zeros((h // 2, w, 4)); top[..., :3] = 1.055 * mean ** (1 / 2.4) * 255 - 14; top[:, :w // 2, :3] = np.round(s * 31)[..., None] * 255 / 31
    return np.vstack([top, c]).round().clip(0, 255).astype('u1')
def trees(*a):
    exe = os.path.join(HERE, 'bin', 'trees.exe')
    if not os.path.exists(exe): subprocess.run(['dotnet', 'build', HERE, '-c', 'Release', '-o', os.path.join(HERE, 'bin')], check=True, stdout=subprocess.DEVNULL)
    subprocess.run([exe, *map(str, a)], check=True)
def one(png):
    meta = open(png + '.meta', newline='').read()
    if 'alphaIsTransparency: 1' not in meta: return 0       # has its snow part already
    raw = os.path.join(tempfile.mkdtemp(), 'snow.bin'); trees('bake', png.replace('_Impostor.png', '.asset'), raw); im = make(png, raw)
    Image.fromarray(im).save(png, optimize=True); open(png + '.meta', 'w', newline='').write(meta.replace('alphaIsTransparency: 1', 'alphaIsTransparency: 0')); return 1
if __name__ == '__main__':
    files = [os.path.join(SETS, s + 'Plant_Prototypes_Impostor.png') for s in sys.argv[1:]] or sorted(glob.glob(SETS + '/*_Impostor.png'))
    with ThreadPoolExecutor(6) as e: print(sum(e.map(one, files)), 'atlases have a snow part now')

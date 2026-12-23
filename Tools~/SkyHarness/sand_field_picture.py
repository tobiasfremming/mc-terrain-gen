"""Prints in sand: Shaders/Snow/SandField.compute lays what Scripts/Snow/SandShape.cs has worked out. No Editor.
python Tools~/SkyHarness/sand_field_picture.py [sand/walk_dry.bin ...] [--test]     how much sand lies round them, how steep; --test: remembered = as they were made
sand/*.bin: prints from SandShape.cs (a walk, a trodden place, the monitor), 16 floats each as Foot in SandField.cs. When SandShape.cs changes they are old. Pictures: sand_pass_picture.py"""
import argparse, glob, math, os
import numpy as np
from PIL import Image
from sky_hlsl import run, device, Resource, TG
from snow_picture import Mipped, mips

T, N, SLIDE, M = 1 / 128, 2048, 320, 30     # as SandField.cs has them
HERE = os.path.dirname(os.path.abspath(__file__)); K = 'Shaders/Snow/SandField.compute:'
class Sand:
    """The fine window as SandField.cs keeps it, round the origin."""
    def __init__(self, wears=1.):
        d = device(); self.raw = Resource(d, (N, N), 'r32u'); self.t = [Resource(d, (N, N), 'r32f')]; self.s = [Resource(d, (SLIDE, SLIDE), 'rg32f') for _ in range(2)]; self.wears = np.full((32, 32), wears, 'f4'); self.raw.clear(); self.t[0].clear()
        self.c = {'_SandAt': (T, N, N // 2, N)}
    def h(self): return np.roll(self.t[0].read().reshape(N, N), (N // 2, N // 2), (0, 1))[N // 2 - 512:N // 2 + 512, N // 2 - 512:N // 2 + 512]
    def lay(self, feet, fresh=1, each=False, rect=(-512, -512, 1024, 1024), settle=True):
        w = {'_SandWears': self.wears}; x, z, a, b = rect
        for i in range(len(feet) if each else 1): run(K + 'CSPrint', {'_SandAt': (T, N, 0, 1), '_SandRect': rect, '_SandList': (i, 1, 0, 0) if each else (0, len(feet), fresh, 0)}, {**w, '_SandFeet': feet}, {'_SandRawOut': self.raw}, (a // 8, b // 8, 1), read=False)
        for pz in range(z, z + b, 260) if settle else ():
            for px in range(x, x + a, 260):
                run(K + 'CSLift', {'_SandAt': (T, N, 0, 1), '_SandRect': (px - M, pz - M, SLIDE, SLIDE)}, {**w, '_SandRaw': self.raw}, {'_SandSlideOut': self.s[0]}, (40, 40, 1), read=False)
                for _ in range(M): run(K + 'CSSettle', {'_SandRect': (0, 0, SLIDE, SLIDE)}, {'_SandSlide': self.s[0]}, {'_SandSlideOut': self.s[1]}, (40, 40, 1), read=False); self.s.reverse()
                run(K + 'CSLay', {'_SandAt': (T, N, 0, 1), '_SandRect': (px, pz, min(260, x + a - px), min(260, z + b - pz)), '_SandList': (M, M, 0, 0)}, {'_SandSlide': self.s[0]}, {'_SandNearOut': self.t[0]}, (33, 33, 1), read=False)
def feet(f): return np.fromfile(f, 'f4').reshape(-1, 16)
def textures():
    f = lambda n: np.asarray(Image.open(os.path.join(os.environ.get('TERRAINGEN', TG), 'Textures', n)).convert('RGB').resize((512, 512), Image.BOX), 'f4') / 255
    a, n = f('SandAlbedo.png'), f('SandNormal.png'); four = lambda x: np.dstack([x, np.ones_like(x[..., :1])]); return Mipped(mips(four(np.where(a < .04045, a / 12.92, ((a + .055) / 1.055) ** 2.4))), 'rgba8un'), Mipped(mips(four(n)), 'rgba8un')
def slopes(h): gy, gx = np.gradient(h, T); return np.degrees(np.arctan(np.hypot(gx, gy)))
def raw(s): return np.frombuffer((s.raw.read().astype('u4') & 0xffff).astype('u2').tobytes(), 'f2').astype(float)
if __name__ == '__main__':
    p = argparse.ArgumentParser(); p.add_argument('feet', nargs='*', default=sorted(glob.glob(os.path.join(HERE, 'sand', '*.bin')))); p.add_argument('--test', action='store_true')
    a = p.parse_args()
    for f in a.feet:
        s = Sand(); e = feet(f); s.lay(e); h = s.h(); t = slopes(h); low, up = -h[h < 0].sum() * T * T, h[h > 0].sum() * T * T; name = os.path.basename(f)[:-4]
        print('%s: %d prints, hollows %.1f l, walls %.1f l = %.0f %%; deepest %.1f cm, highest %.1f; slope: 99 %% under %.0f degrees, at most %.0f' % (name, len(e), 1e3 * low, 1e3 * up, 100 * up / low, -100 * h.min(), 100 * h.max(), np.percentile(t[np.abs(h) > .002], 99), t.max()))
        if not a.test: continue
        # one by one while the wind wears them, against all at once from memory, and tile by tile
        e[:, 12] = np.linspace(0, .8, len(e)); one, all_, tiles = Sand(1.3), Sand(1.3), Sand(1.3); one.lay(e, each=True, settle=False); all_.lay(e, settle=False)
        for z in range(-512, 512, 128):
            for x in range(-512, 512, 128): tiles.lay(e, rect=(x, z, 128, 128), settle=False)
        print('   as they were made against remembered: at most %.2f mm; in tiles: %.3f mm' % (1e3 * abs(raw(one) - raw(all_)).max(), 1e3 * abs(raw(tiles) - raw(all_)).max()))

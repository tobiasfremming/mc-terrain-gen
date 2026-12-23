"""Spheres and ground of soil, bark, stone, leaves and grass in the snow. No Editor. Rows: noon, overcast, dusk, night. Columns: depths in cm.
python Tools~/SkyHarness/snow_picture.py --out C:/scratch [--view mid|low|close] [--depths 0.6,2,12] [--light noon,...] [--melt 0]"""
import argparse, os
import numpy as np
from PIL import Image
import sky_hlsl as H
from sky_hlsl import run

CAMERAS = {'mid': ((0, 1.7, -5.6), (0, -.20, .42)), 'low': ((0, .75, -6.5), (0, -.05, .42)), 'close': ((0.4, 1.0, -1.9), (0, -.32, .42))}     # place; yaw, pitch, tan of half the height
# light as SkySystem puts it on the scene (Config/Sky/Sky.asset): the sky from above, the sides, below; the sun, the way to it. The picture: +2.45 EV and ACES.
LIGHT = {'noon': ([.105, .125, .155], [.085, .097, .115], [.035, .035, .033], (.31, .295, .262), (.45, .75, -.5)),
         'overcast': ([.155, .162, .172], [.10, .106, .114], [.035, .035, .035], (0, 0, 0), (.3, .8, .5)),
         'dusk': ([.045, .058, .092], [.075, .07, .085], [.02, .018, .018], (.17, .098, .05), (-.8, .22, -.35)),
         'night': ([.010, .014, .022], [.008, .011, .017], [.003, .004, .005], (.020, .0245, .031), (.5, .55, -.4))}
EXPOSURE = 5.46 * .6

def light(kind):
    up, side, down, sun, at = [np.array(x, float) for x in LIGHT[kind]]
    bend = (up + down) / 2 - side
    c = {'unity_SHA' + n: (0, (up - down)[i] / 2, 0, side[i] + bend[i] / 2) for i, n in enumerate('rgb')}
    c.update({'unity_SHB' + n: (0, 0, 0, 0) for n in 'rgb'})
    return {**c, 'unity_SHC': (*(-bend / 2), 1), '_Sun': (*(at / np.linalg.norm(at)), 0), '_SunCol': (*sun, 1)}
def grain(n=512):
    """What CSGrain of Shaders/Snow/SnowField.compute makes: value noise that repeats after n texels."""
    q = np.random.default_rng(3)
    def noise(cells):
        v = q.random((cells, cells)); x = np.arange(n) * cells / n; i = x.astype(int); f = x - i; f = f * f * (3 - 2 * f); j = (i + 1) % cells
        a = v[i][:, i] * (1 - f) + v[i][:, j] * f; b = v[j][:, i] * (1 - f) + v[j][:, j] * f
        return a * (1 - f[:, None]) + b * f[:, None]
    return Mipped([np.stack(l, -1) for l in zip(mips(.46 * noise(10) + .33 * noise(50) + .21 * noise(200)), mips(.45 * noise(90) + .55 * noise(250)))])
def mips(a):
    out = [a]
    while len(a) > 1: a = (a[::2, ::2] + a[1::2, ::2] + a[::2, 1::2] + a[1::2, 1::2]) / 4; out.append(a)
    return out
H.FORMATS['rg8un'] = (49, 'u1', 2)
class Mipped(H.Resource):
    """An 8-bit texture with the mips given, 0..1, as the game has it: with floats and no mips its loads cost several times as much."""
    def __init__(self, levels, fmt='rg8un'):
        self.dev, self.shape, self.fmt, self.stride, self.array = H.device(), levels[0].shape[1::-1], fmt, 0, False
        self.ptr, self.srv, self.uav = H.P(), H.P(), H.P(); dx, _, ch = H.FORMATS[fmt]; self.pixel = ch; w, h = self.shape
        raw = [np.ascontiguousarray((np.clip(l, 0, 1) * 255 + .5).astype('u1')) for l in levels]
        self.make = (5, H.Tex2D(w, h, len(levels), 1, dx, 1, 0, 0, 8, 0, 0)); init = (H.SubData * len(raw))(*[H.SubData(r.ctypes.data, r.shape[1] * ch, 0) for r in raw])
        H.call(self.dev.dev, 5, H.ref(self.make[1]), init, H.ref(self.ptr), types=[H.P, H.P, H.P])
        H.call(self.dev.dev, 7, self.ptr, H.ref(H.View(dx, 4, 0, len(levels))), H.ref(self.srv), types=[H.P, H.P, H.P])
GLINT = {'_SnowGlint': (1.8, 1.15, 1.5, 130), '_SnowGlintB': (.6, .5, .13, .25)}      # Snow.asset
def snow(depth, melt=0, softness=.8, sparkle=1, closes=3): return {'_SnowHere': (depth, 0, 0, 1 if depth > 0 else 0), '_SnowLook': (softness, sparkle, melt, closes), '_SnowSun': (0, .5, -.87, .7), **GLINT}

if __name__ == '__main__':
    p = argparse.ArgumentParser()
    p.add_argument('--out', required=True); p.add_argument('--view', default='mid', choices=CAMERAS); p.add_argument('--depths', default='0.6,2,12'); p.add_argument('--light', default=','.join(LIGHT))
    p.add_argument('--melt', type=float, default=0); p.add_argument('--size', default='800x420'); p.add_argument('--name', default='')
    a = p.parse_args(); size = tuple(map(int, a.size.split('x')))
    kernel = os.path.join(os.path.dirname(os.path.abspath(__file__)), 'snow_picture.compute') + ':Main'
    at, look = CAMERAS[a.view]; GRAIN = grain()
    rows = [np.hstack([run(kernel, constants={**light(k), **snow(float(d), a.melt), '_WorldSpaceCameraPos': at, '_View': (*look, EXPOSURE), '_SkyWet': (0, 1, 1, .5), '_SkyWetAt': (1e5, 1, 0, 0)},
                           textures={'_SnowGrain': GRAIN}, outputs={'_Out': size}, tile=('_Tile', 25, 14))['_Out'][..., :3] for d in a.depths.split(',')]) for k in a.light.split(',')]
    f = os.path.join(a.out, 'snow_%s%s.png' % (a.view, a.name))
    Image.fromarray((np.clip(np.vstack(rows), 0, 1) * 255).astype('u1')).save(f); print(f)

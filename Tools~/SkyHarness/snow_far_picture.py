"""The snow far out and the grass in it. No Editor.  python Tools~/SkyHarness/snow_far_picture.py --out C:/scratch [--depths 0,4,8,15,30] [--view eye,hill,down] [--light noon,dusk] [--grass 0.5]"""
import argparse, math, os
import numpy as np
from PIL import Image
import snow_field_picture as F
from snow_field_picture import Snow, run, light, snow, grain, EXPOSURE, HERE
from sky_hlsl import device, Resource

ME = os.path.join(HERE, 'snow_far_picture.compute') + ':'; F.PICTURE = ME          # its own ground
VIEWS = {'zoom': (1.7, (.78, -.27, .2)), 'eye': (1.7, (.25, -.09, .55)), 'hill': (14, (.25, -.10, .55)), 'down': (1.9, (.1, -.42, .5)), 'far': (6, (.25, -.03, .25))}
def drifts():
    d = Resource(device(), (256, 256), 'rg32f'); run(F.FIELD + 'CSDrifts', {}, {}, {'_DriftsOut': d}, read=False); return d
def meadow(c, height=.55, per=60 * .05 * .75):
    m = Resource(device(), (64, 1), 'rgba32f'); run(F.FIELD + 'CSMeadow', {**c, '_MeadowBlades': (height, .35, per, 0)}, {}, {'_MeadowOut': m}, (1, 1, 1), read=False); return m
def trail(path, n=1024, texel=.5):
    """As SnowTrail.cs draws them."""
    v = np.zeros((n, n), 'f4'); i = (np.arange(n) + .5) * texel; i = np.where(i > n * texel / 2, i - n * texel, i); x, z = np.meshgrid(i, i)
    for a, b in zip(path, path[1:]):
        L = math.dist(a, b)
        for k in range(int(L / .55)):
            s = k * .55 / L; k_ = np.maximum(0, 1 - ((x - a[0] - s * (b[0] - a[0])) ** 2 + (z - a[1] - s * (b[1] - a[1])) ** 2) / .36); v += (1 - v) * k_ * .55
    return v
def picture(s, depth, view, kind, size, grass, T, at=(0, -1.5), thickest=.45, up=None):
    big = (size[0] * 2, size[1] * 2); y, look = VIEWS[view]; eye = (at[0], s.at(*at) + min(depth, 45) / 100 * .5 + (up or y), at[1]); d = device()
    c = {**s.c, **light(kind), **snow(depth), '_WorldSpaceCameraPos': eye, '_View': (*look, EXPOSURE), '_SkyWet': (0, 1, 1, .5), '_SkyWetAt': (1e5, 1, 0, 0), '_SnowFieldAt': (at[0], 19, at[1], 6),
         '_SnowField': (*s.c['_SnowField'][:3], 1 if depth > .5 else 0), '_SnowFar': (thickest, 2 * look[2] / size[1], 0, 0), '_SnowMeadowAt': (14.4, 70, 0, grass > 0), '_SnowTrailAt': (2, 1024, 1, 224), '_Grass': (.09, grass, 0, .6 if thickest else -.6)}
    t = {**s.shown(), '_SnowGrain': F.grain_(), '_SnowDrifts': T[0], '_SnowTrail': T[1], '_SnowMeadow': meadow(c)}; o = {'_Out': Resource(d, big), '_Dist': Resource(d, big, 'r32u')}
    run(ME + 'Main', c, t, o, (-(-big[0] // 8), -(-big[1] // 8), 1), tile=('_Tile', 20, 9), read=False)
    if grass > 0:
        for z in (0, 1): run(ME + 'Blades', {**c, '_Grass': (.09, grass, z, .6 if thickest else -.6)}, t, o, (195, 195, 1), tile=('_Tile', 20, 20), read=False)
    a = o['_Out'].read()[..., :3]; [r.free() for r in o.values()]; a = (a[::2, ::2] + a[1::2, ::2] + a[::2, 1::2] + a[1::2, 1::2]) / 4
    return (np.clip(a, 0, 1) * 255).astype('u1')
_g = []
def grain_():
    if not _g: _g.append(grain())
    return _g[0]
F.grain_ = grain_
WALK = [(-.6, -9), (-.3, -1.5), (1.4, 5), (4, 14), (5.5, 19), (9.5, 24), (12, 45), (30, 75), (28, 110), (60, 160)]
def scene(depth):
    s = Snow(min(max(depth, .01), 45)); s.walk([p for p in WALK if p[1] < 20], stride=.55); return s
if __name__ == '__main__':
    p = argparse.ArgumentParser(); p.add_argument('--out', required=True); p.add_argument('--depths', default='4,8,15,30'); p.add_argument('--view', default='eye'); p.add_argument('--light', default='noon')
    p.add_argument('--grass', type=float, default=.55); p.add_argument('--size', default='960x540'); p.add_argument('--name', default=''); p.add_argument('--old', action='store_true', help='without the raised ground and with grass that takes no notice, as it was'); a = p.parse_args()
    T = (drifts(), trail(WALK)); size = tuple(map(int, a.size.split('x'))); rows = []
    for d in map(float, a.depths.split(',')):
        s = scene(d); rows.append(np.hstack([picture(s, d, v, l, size, a.grass, T, thickest=0 if a.old else .45) for l in a.light.split(',') for v in a.view.split(',')]))
    f = os.path.join(a.out, 'snow_far%s.png' % a.name); Image.fromarray(np.vstack(rows)).save(f); print(f)

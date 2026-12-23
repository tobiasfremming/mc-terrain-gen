"""Where the wind drops the sand of a storm: a stone, a trunk, a bank, by minutes of storm; after 15 the wind turns by 90 degrees. No Editor, CPU renderer only.
python sand_drift_picture.py <out, without ending> 1,5,15,20 0.6 noon"""
import math, sys, os, time, numpy as np
from PIL import Image
import snow_field_picture as F
from sky_hlsl import run, device, Resource
from snow_picture import light, snow, grain, EXPOSURE
assert 'Basic Render' in device().name, device().name
print(device().name)
N = F.N; W = np.array((.94, .34)); W /= np.linalg.norm(W)
class Dune(F.Snow):
    def __init__(s, film):
        s.deep = Resource(device(), (N // 2, N // 2), 'r32f'); s.post = None
        super().__init__(film, wind=(.9 * W[0], .9 * W[1]), uneven=.2, bank=9)
        s.foot = s.at(.6, .5); s.c['_PostCount'] = 1
        s.c['_Posts'] = np.array([[.6, .5, .17, s.foot]] + [[0, 0, 0, 0]] * 31, 'f4')
    def under(s): return {**super().under(), '_SandLies': s.deep}
    way = math.atan2(W[1], W[0]); turn0 = None
    def storm(s, a, b, dt=2.):
        t = a
        while t < b - 1e-6:
            t += dt / 60; A = 12 * (1 - math.exp(-2.4 * t / 12)); w = s.way + (math.radians(90) * min(1, (t - s.turn0) / 3) if s.turn0 else 0); w = (math.cos(w), math.sin(w)); s.w = w
            c = {**s.c, '_SandWay': (*w, .04 * A, min(1, A / 3)), '_SandMore': (4 + 4 * min(1, A / 10), .02 * 60 * t, 0, 1), '_SandGoes': (1 - math.exp(-dt / 30), 1 - math.exp(-dt / 60), 0, 0)}; old = s.deep.read()
            for y in range(0, N, 256): run(F.FIELD + 'CSSand', {**c, '_Rect': (-N // 2, -N // 2 + y, N, 256)}, {**F.Snow.under(s), '_SandSlow': np.ones((4, 4, 1), 'f4')}, {'_SandOut': s.deep}, (N // 16, 16, 1), read=False)
            s.jump = max(s.jump, float(np.abs(np.maximum(s.deep.read(), 0) - np.maximum(old, 0)).max()))
        return A
VIEWS = [((-1.2, 8.6, -5.2), (.12, -1.02, .52)), ((-1.5, 1.7, -2.6), (-.50, -.36, .55)), ((2.6, 1.7, -2.2), (-.55, -.33, .5)), ((9.2, 1.7, -2.6), (-.80, -.24, .5))]
s = Dune(.01); rows = []; t0 = 0; turned = 0; size = (560, 330)
for m in [float(x) for x in sys.argv[2].split(',')]:
    s.jump = 0.
    if m > 15 and s.turn0 is None: s.turn0 = 15.
    T = time.time(); A = s.storm(t0, m); t0 = m; film = float(sys.argv[3]) * (1 - math.exp(-A / 1.5)); s.compose(_Lies=(film / 100, 0, 0, .025), _Fill=(1, 0, 1, 0)); row = []
    d = s.deep.read()[..., 0]; print('%g min: about %.1f cm, film %.2f, deepest %.0f cm, over 3 cm on %.0f %% of the ground, mean %.2f cm, largest change in 2 s %.1f cm; %.0f s' % (m, A, film, 100 * d.max(), 100 * (d > .03).mean(), 100 * np.maximum(d, 0).mean(), 100 * s.jump, time.time() - T), flush=True)
    for p, look in VIEWS:
        c = {**s.c, **light(sys.argv[4]), **snow(film, closes=2), '_WorldSpaceCameraPos': (p[0], p[1] + s.at(p[0], p[2]), p[2]), '_View': (*look, EXPOSURE), '_SkyWet': (0, 1, 1, .5), '_SkyWetAt': (1e5, 1, 0, 0), '_SnowFieldAt': (p[0], 30, p[2], 6),
             '_SandOn': (1, -1, .45, 1), '_SandTint': (.477, .319, .171, 0), '_SandRipples': (*s.w, 1, 0), '_SandWind': (*s.w, 1, 0)}
        r = run(F.PICTURE + 'Main', c, {**s.shown(), **s.sand, '_SnowGrain': grain()}, {'_Out': size}, tile=('_Tile', 10, 9)); row.append((np.clip(r['_Out'][..., :3], 0, 1) * 255).astype('u1'))
    rows.append(np.vstack([np.hstack(row[:2]), np.hstack(row[2:])])); f = sys.argv[1] + '_%gmin.png' % m; Image.fromarray(rows[-1]).save(f); print(f, flush=True)

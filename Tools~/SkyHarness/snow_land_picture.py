"""Snow the wind has laid on a made-up range (Scripts/Snow/SnowLand.cs run offline). python snow_land_picture.py out.png state.bin[,state.bin..] [cm] [--off]"""
import os, sys, numpy as np
from PIL import Image
from sky_hlsl import run, Resource, device
import snow_picture as P, snow_field_picture as F
ME = os.path.join(os.path.dirname(os.path.abspath(__file__)), 'snow_land_picture.compute') + ':'
VIEW = {'far': ((-150, 330, -900), (0.05, -.03, .42)), 'near': ((-500, 420, 350), (.45, -.02, .5)), 'foot': ((-632, None, -440), (.35, -.08, .55))}
def load(f):
    a = np.fromfile(f, 'f4'); n = 2 * 65536; m = np.zeros((576, 256, 2), 'f4'); m[64:, :, 0] = a[:n].reshape(512, 256); m[64:, :, 1] = a[n:2 * n].reshape(512, 256)
    return m, a[2 * n:2 * n + 256].reshape(64, 4), a[2 * n + 256:].reshape(768, 768)
HEIGHT = None
def base(view, cm, on, size, sun=(-.75, .30, -.45)):
    at, look = VIEW[view]; at = at if at[1] is not None else (at[0], 1.7 + HEIGHT(at), at[2]); L = P.light('noon'); d = np.array(sun) / np.linalg.norm(sun)
    return {**L, '_Sun': (*d, 0), '_SunCol': (.36, .29, .21, 0), **P.snow(cm, sparkle=0), '_WorldSpaceCameraPos': at, '_View': (*look, P.EXPOSURE * .85), '_SkyWet': (0, 1, 1, .5), '_SkyWetAt': (1e5, 1, 0, 0), '_SnowFar': (.45, 2 * look[2] / size[1], 0, 0), '_SnowLandAt': (127.5, 127.5 - 64, 1 / 16, 1. if on else 0)}
def air(crests, blow, d, speed, t):
    """As Scripts/Snow/SnowBlow.cs has it after t seconds of a steady wind"""
    L = ((1 / 190, 1 / 120, .8), (1 / 75, 1 / 60, .45), (1 / 64, 1 / 6.5, .6), (1 / 26, 1 / 2.4, .75)); s = [((-speed * v * t * a) % 1, 0.) for a, _, v in L]; p = np.zeros((64, 4), 'f4'); w = np.zeros((64, 4), 'f4'); n = min(64, len(crests))
    if blow > 0:
        for k in range(n): p[k] = (*crests[k, :3], min(1, 2.5 * crests[k, 3]) * blow); w[k] = (*d, speed * 1.15, (.6180339 * k + .37) % 1)
    return {'_BlowWind': (*d, blow, 160), '_BlowAt': (0, 500, speed * .8 * t % 150, speed * t % 52), '_BlowShift': [(*s[0], *s[1]), (*s[2], *s[3])], '_Plumes': p, '_PlumeWinds': w, '_PlumeCount': n if blow > 0 else 0}
def shot(f, view='far', cm=25, on=True, size=(1100, 520), extra={}, blow=0., wind=(1, 0), speed=14., time=20., sun=(-.75, .30, -.45)):
    global HEIGHT
    m, crests, land = load(f); HEIGHT = lambda p: float(land[int(round((p[2] - 1024) / 8 + 384)), int(round(p[0] / 8 + 384))]); D = Resource(device(), (256, 256), 'rg16f'); run(F.FIELD + 'CSDrifts', {}, {}, {'_DriftsOut': D}, read=False)
    o = {'_Out': Resource(device(), size), '_Depth': Resource(device(), size, 'r32f')}
    run(ME + 'Main', {**base(view, cm, on, size, sun), **air(crests, blow, wind, speed, time), **extra}, {'_SnowMap': m, '_Land': land, '_SnowGrain': P.grain(), '_SnowDrifts': D}, o, (-(-size[0] // 8), -(-size[1] // 8), 1), tile=('_Tile', 20, 13), samplers={'sampler_SnowGrain': 'trilinear repeat'}, read=False)
    return o
if __name__ == '__main__':
    fs = sys.argv[2].split(','); cm = float(sys.argv[3]) if len(sys.argv) > 3 else 25; pic = lambda *a, **k: (np.clip(shot(*a, **k)['_Out'].read()[..., :3], 0, 1) * 255).astype('u1')
    Image.fromarray(np.vstack([np.hstack([pic(fs[0], v, cm, False) for v in VIEW])] + [np.hstack([pic(f, v, cm) for v in VIEW]) for f in fs])).save(sys.argv[1])

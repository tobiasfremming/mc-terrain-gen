"""A stone, a tree, an animal and a ridge under the sand a storm has laid. No Editor. python sand_cover_picture.py out.png [--depths 0.3,1,3,8] [--light noon,dusk] [--top 1] [--snow 0] [--wet 0]"""
import argparse, os, sys, numpy as np
from PIL import Image
from sky_hlsl import run, device
import snow_picture as P
ME = os.path.join(os.path.dirname(os.path.abspath(__file__)), 'sand_cover_picture.compute') + ':Main'
def land(n=256, per=8.):
    """As Scripts/Snow/SnowLand.cs lays it with the wind from the front: the crest thin, behind it and behind what stands there deep"""
    x, z = np.meshgrid((np.arange(n) - 127.5) / per, (np.arange(n) - 127.5) / per + 4); r = z - 5.5 - .5 * np.sin(.4 * x); s = 1 - .75 * np.exp(-(r + .3) ** 2 / .9) + 1.6 * np.exp(-(r - 2.) ** 2 / 1.6)
    for cx, cz, w in ((-2.3, .6, .9), (3., .3, .7), (.9, 1.6, .3)): s += 1.6 * np.exp(-((x - cx) / w) ** 2 - ((z - cz - 1.5 * w - .3) / (1.3 * w)) ** 2) - .5 * np.exp(-((x - cx) / w) ** 2 - ((z - cz + 1.3 * w) / (.6 * w)) ** 2)
    m = np.zeros((576, 256, 2), 'f4'); m[64:320, :, 0] = np.clip(s, .15, 3); m[320:, :, 0] = 1; return m
def shot(kind, cm, top=1., size=(560, 340), wet=0., at=(.4, 1.9, -5.0), look=(0., -.17, .42), tint=(.477, .319, .171), desert=None, sand=True):
    return run(ME, constants={**P.light(kind), **P.snow(cm, closes=3 - top if sand else 3), '_WorldSpaceCameraPos': at, '_View': (*look, P.EXPOSURE), '_SkyWet': (wet, 1, 1, .5), '_SkyWetAt': (1e5, 1, 0, 0), '_SnowFar': (.45, .002, 0, 0), '_SnowLandAt': (127.5, 127.5 - 4 * 8, 8, 1),
        '_SandOn': (top, -1, .45, 1) if sand else (0, 0, 0, 0), '_SandTint': (*tint, 0), '_Desert': (*desert, 1) if desert else (0, 0, 0, 0)}, textures={'_SnowGrain': G, '_SnowMap': M}, outputs={'_Out': size}, tile=('_Tile', 12, 8))['_Out'][..., :3]
if __name__ == '__main__':
    p = argparse.ArgumentParser(); p.add_argument('out'); p.add_argument('--depths', default='0.3,1,3,8'); p.add_argument('--light', default='noon,dusk'); p.add_argument('--top', default='1'); p.add_argument('--wet', type=float, default=0); p.add_argument('--desert', action='store_true')
    p.add_argument('--cpu', action='store_true', help='refuse any graphics card')
    a = p.parse_args(); own = dict(desert=(.74, .416, .151), tint=(.74, .416, .151)) if a.desert else {}
    if a.cpu and 'Basic Render' not in device().name: raise SystemExit('not the CPU renderer: ' + device().name)
    G, M = P.grain(), land()
    cells = [(float(d), float(t)) for t in a.top.split(',') for d in a.depths.split(',')]; rows = []
    for k in a.light.split(','):
        s = [shot(k, d, t, wet=a.wet, sand=t >= 0, **own) for d, t in [(d, t) for d, t in cells]]; rows += [np.hstack(s[i:i + 2]) for i in range(0, len(s), 2)]
    Image.fromarray((np.clip(np.vstack(rows), 0, 1) * 255).astype('u1')).save(a.out); print(a.out)

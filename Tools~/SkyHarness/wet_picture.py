"""Spheres and ground of soil, bark, stone, leaf and skin: dry, half wet, soaked; above under an overcast sky, below under a low sun. No Editor.
python Tools~/SkyHarness/wet_picture.py --out C:/scratch [--view mid|low|top] [--darkening 1 --gloss 1 --puddles 0.5]"""
import argparse, os
import numpy as np
from PIL import Image
from sky_hlsl import run

CAMERAS = {'mid': ((0, 1.7, -5.6), (0, -.20, .42)), 'low': ((0, .75, -6.5), (0, -.05, .42)), 'top': ((0, 4.2, -4.2), (0, -.72, .42))}     # place; yaw, pitch, tan of half the height

def light(kind):
    if kind == 'overcast': up, side, down, sun, at = [.62, .66, .72], [.40, .43, .47], [.14, .13, .12], (.03, .03, .03, 1), (.3, .8, .5)
    else: up, side, down, sun, at = [.16, .24, .42], [.38, .36, .38], [.09, .075, .06], (1.5, .95, .52, 1), (-.55, .24, .75)
    up, side, down, at = map(np.array, (up, side, down, at))
    bend = (up + down) / 2 - side
    c = {'unity_SHA' + n: (0, (up - down)[i] / 2, 0, side[i] + bend[i] / 2) for i, n in enumerate('rgb')}
    c.update({'unity_SHB' + n: (0, 0, 0, 0) for n in 'rgb'})
    return {**c, 'unity_SHC': (*(-bend / 2), 1), '_Sun': (*(at / np.linalg.norm(at)), 0), '_SunCol': sun}

if __name__ == '__main__':
    p = argparse.ArgumentParser()
    p.add_argument('--out', required=True); p.add_argument('--view', default='mid', choices=CAMERAS)
    for n, v in (('darkening', 1), ('gloss', 1), ('puddles', .5)): p.add_argument('--' + n, type=float, default=v)
    a = p.parse_args()
    kernel = os.path.join(os.path.dirname(os.path.abspath(__file__)), 'wet_picture.compute') + ':Main'
    at, look = CAMERAS[a.view]
    rows = [np.hstack([run(kernel, constants={**light(k), '_WorldSpaceCameraPos': at, '_View': (*look, 0), '_SkyWet': (w, a.darkening, a.gloss, a.puddles), '_SkyWetAt': (1e5, 1, 0, 0)},
                           outputs={'_Out': (800, 420)})['_Out'][..., :3] for w in (0, .5, 1)]) for k in ('overcast', 'low sun')]
    f = os.path.join(a.out, 'wet_%s.png' % a.view)
    Image.fromarray((np.clip(np.vstack(rows), 0, 1) * 255).astype('u1')).save(f); print(f)

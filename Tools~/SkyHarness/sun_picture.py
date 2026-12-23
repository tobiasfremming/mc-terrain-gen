"""The sun and the moon as they are drawn, with the glare, over fog_picture.py's land, by the real shaders: SkyCelestial.hlsl, the composite and its one pixel of how much is seen. No Editor.
python Tools~/SkyHarness/sun_picture.py --out C:/scratch [--view noon,hazy,cloud,trees,low,set,full,half,thin,mlow,mfog] [--set sun=3 moon=4 glare=1 ...] [--size 960x540] [--adapter nvidia|basic] [--time]
basic: Windows' software renderer, slow, no graphics card. The cloud of the view cloud is made up here, not marched."""
import argparse, math, os, tempfile
import numpy as np
from PIL import Image
import sky_hlsl as H, fog_picture as F
from sky_hlsl import Resource
VIEWS = {
    'noon': dict(look=(28, 40, 60), sun=(28, 50), fog=0),
    'noon2': dict(look=(40, 44, 60), sun=(28, 50), fog=0),
    'hazy': dict(look=(28, 22, 60), sun=(28, 32), fog=0, air=4.),
    'cloud': dict(look=(28, 32, 50), sun=(28, 38), fog=0, cloud=1.),
    'trees': dict(look=(14, 14, 55), sun=(14, 21), fog=0, eye=(-60, 1.7, -8)),
    'low': dict(eye=(-420, 30, -330), look=(38, 3, 50), sun=(34, 7), fog=0),
    'set': dict(eye=(-300, 26, 520), look=(180, 1, 24), sun=(180, -.35), fog=0, hills=.02, trees=0),
    'set2': dict(eye=(-300, 26, 520), look=(180, 1, 24), sun=(180, 1.2), fog=0, hills=.02, trees=0),
    'sethill': dict(eye=(-420, 120, -330), look=(38, 0, 24), sun=(38, -.4), fog=0, hills=.4),
    'low4': dict(eye=(-420, 30, -330), look=(38, 3, 50), sun=(34, 4), fog=0),
    'low11': dict(eye=(-420, 30, -330), look=(38, 6, 50), sun=(34, 11), fog=0),
    'leaves': dict(eye=(38, 1.7, 5), look=(63, 24, 50), sun=(68, 30), fog=0, wood=1),
    'leaves2': dict(eye=(38.35, 1.7, 5.1), look=(63, 24, 50), sun=(68, 30), fog=0, wood=1),
    'leaves3': dict(eye=(38.7, 1.7, 5.2), look=(63, 24, 50), sun=(68, 30), fog=0, wood=1),
    'full': dict(look=(75, 28, 24), sun=(250, -30), moon=(75, 30), fog=0),
    'half': dict(look=(75, 28, 24), sun=(-20, -25), moon=(75, 30), fog=0),
    'thin': dict(look=(20, 10, 24), sun=(12, -13), moon=(20, 13), fog=0),
    'mlow': dict(eye=(-420, 30, -330), look=(38, 3, 40), sun=(215, -35), moon=(38, 6), fog=0),
    'mfog': dict(eye=(-60, 1.7, -8), look=(14, 6, 40), sun=(200, -35), moon=(9, 8), fog=.3),
}
EXTRA = dict(sun=3., moon=4., glare=1., air=1.25, cloud=0.)
def noise(p, seed):
    r = np.random.default_rng(seed).random((64, 64)); i = np.floor(p).astype(int); f = p - i; f = f * f * (3 - 2 * f); g = lambda a, b: r[(i[..., 1] + b) % 64, (i[..., 0] + a) % 64]
    return (g(0, 0) * (1 - f[..., 0]) + g(1, 0) * f[..., 0]) * (1 - f[..., 1]) + (g(0, 1) * (1 - f[..., 0]) + g(1, 1) * f[..., 0]) * f[..., 1]

class Sky:
    def __init__(self, size, view, more):
        o = {**VIEWS[view]}; x = {**EXTRA, **{k: v for k, v in o.items() if k in ('air', 'cloud')}}; x.update({k: v for k, v in more.items() if k in EXTRA}); self.x = x
        sun, moon = [F.direction(*o.get(n, F.BASE[n])) for n in ('sun', 'moon')]; lit = .5 * (1 - sun @ moon); own = H.run; wood = o.pop('wood', 0); F.SCENE = os.path.join(F.HERE, 'leaf_picture.compute' if wood else 'fog_picture.compute')
        fixed = {'_SkyDiscs': (x['sun'], x['moon'], 1, 1), '_SkyGlareOn': (0,) * 4}
        def run(k, c={}, *a, **m): c = {**c, **fixed}; c['_SkyAirA'] = (x['air'], 1.5, .82, 1); return own(k, {**c, '_Hills': (.12, .75, 0, .6)} if wood else c, *a, **m)
        F.run = self.run = run; look = {k: v for k, v in o.items() if k not in EXTRA or k in ('sun', 'moon')}
        self.p = p = F.Picture(size, lit=lit, **look, **{k: v for k, v in more.items() if k in F.BASE and k not in EXTRA}); w, h = size
        self.on, self.tex = {}, {}; night = 1 - F.smooth(-.19, -.055, sun[1]); self.glare = (x['glare'] * (sun[1] > -.045), x['glare'] * night * lit * (moon[1] > -.05), 1, 1)
        if p.o['fog'] > 0: v, self.on, _ = p.fog(); self.tex['_SkyFogVolume'] = v
        if x['cloud'] > 0:
            a, b = w // 2, h // 2; u, v = np.meshgrid((np.arange(a) + .5) / a * 2 - 1, (np.arange(b) + .5) / b * 2 - 1); d = u[..., None] * np.array(p.c['_Right'][:3]) + v[..., None] * np.array(p.c['_Up'][:3]) + np.array(p.c['_Forward'][:3])
            d /= np.linalg.norm(d, axis=-1, keepdims=True); q = d[..., [0, 2]] / np.maximum(.05, d[..., 1:2]); n = sum(noise(q * 5. * 2 ** i + 7 * i + x['cloud'] * 3.1, i) / 2 ** i for i in range(6)) / 1.97
            tau = 9 * np.clip(n - .36, 0, 1) * x['cloud']; T = np.exp(-tau); mu = d @ p.to; light = (.20 + .02 / (1.03 - mu)) * (1 - T) * (.55 + .45 * T) / p.exposure
            self.tex['_SkyCloudData'] = np.stack([T, 0 * T + 8, 0 * T + 2000, 0 * T], -1).astype('f4'); self.tex['_SkyCloudColor'] = np.stack([light * .98, light, light * 1.03, light], -1).astype('f4'); self.on['_AirParts'] = (1, 0, 0, 1)
            self.on['_SkyCloudL'] = np.zeros((32, 4))
    def picture(self, kernels, repeat=1, read=True):
        p = self.p; on, tex, ms = {**p.k, **self.on}, {**p.luts, '_AirDepth': p.z, **self.tex}, []; own = H.run; k = {**on, '_SkyDiscs': (self.x['sun'], self.x['moon'], 1, 1), '_SkyAirA': (self.x['air'], 1.5, .82, 1), '_SkyGlareOn': self.glare}
        if kernels[1]:
            seen = Resource(H.device(), (1, 1), 'rgba16f'); ms.append(own(kernels[1], k, tex, {'_Seen': seen}, groups=(1, 1, 1), repeat=repeat, read=False)['_ms_all']); tex['_SkyGlareSeen'] = seen; self.seen = seen.read()[0, 0]
        r = own(kernels[0], k, {**tex, '_AirScene': p.colour}, {'_Out': (p.w, p.h)}, repeat=repeat, read=read); return r['_Out'][..., :3] if read else ms + [r['_ms_all']]

def kernels(tmp):
    k = F.composite(tmp, F.SKY)
    if not os.path.exists(os.path.join(F.SKY, 'SkyGlare.hlsl')): return k, None      # an older sky, to compare with
    f = os.path.join(tmp, 'seen.compute'); s = F.SKY.replace('\\', '/')
    open(f, 'w').write('#define SKY_COMPOSE\n' + ''.join('#include "%s/%s.hlsl"\n' % (s, n) for n in ('SkyAir', 'SkyFog', 'SkyGlare')) + 'RWTexture2D<float4> _Seen;\n[numthreads(1, 1, 1)] void Look() { _Seen[uint2(0, 0)] = SkyGlareLook(); }\n'); return k, f + ':Look'

def main():
    p = argparse.ArgumentParser(); p.add_argument('--out', required=True); p.add_argument('--view', default=','.join(VIEWS)); p.add_argument('--set', nargs='*', action='extend', default=[]); p.add_argument('--size', default='960x540')
    p.add_argument('--name', default=''); p.add_argument('--adapter', default='nvidia'); p.add_argument('--time', action='store_true'); a = p.parse_args()
    H._devices['nvidia'] = H.Device(a.adapter); os.makedirs(a.out, exist_ok=True); size = tuple(int(x) for x in a.size.split('x')); more = {k: eval(v) for k, v in (s.split('=', 1) for s in a.set)}
    with tempfile.TemporaryDirectory(prefix='sun_') as tmp:
        k = kernels(tmp)
        for n in a.view.split(','):
            s = Sky(size, n, more)
            if a.time:
                s.picture(k, 5, False); on = [np.nanmin(t) for t in s.picture(k, 25, False)]; s.glare = (0,) * 4; off = np.nanmin(s.picture(k, 25, False)[-1])
                print('%s %s: seen %.4f, composite %.3f with glare and %.3f without: %.3f ms more' % (n, a.size, sum(on[:-1]), on[-1], off, sum(on) - off)); continue
            Image.fromarray(F.display(s.picture(k))).save(os.path.join(a.out, 'sun_%s%s.png' % (n, a.name))); print(n, 'lit %.2f, exposure %.2f, seen' % (s.p.o['lit'], s.p.exposure), getattr(s, 'seen', None), flush=True)

if __name__ == '__main__': main()

"""Beams between leaves over a wood of the project's own trees (leaf_wood.py), by the real shaders: SkyLeafRays.compute, SkyFog.compute and the composite's own fragment function, with a shadow map of
2 x 1024 as the game has it (URP: 50 m, 2 cascades, a quarter). No Editor.
python Tools~/SkyHarness/leaf_picture.py --out C:/scratch [--view edge,noon,damp,fog,away] [--set damp=0.5 ...] [--size 960x540] [--time] [--compare]"""
import argparse, math, os, tempfile
import numpy as np
from PIL import Image
import fog_picture as F
from sky_hlsl import run, device, Resource
F.SCENE = os.path.join(F.HERE, 'leaf_picture.compute'); LEAF = os.path.join(F.SKY, 'SkyLeafRays.compute')
W = dict(hills=.12, stand='wood', damp=.35, fog=0., strength=1., reach=50., sway=0., div=4, steps=12, air=.012, aim=(.35, .7, 3.), shade=(.2, .7), even=3.)
VIEWS = {
    'edge': dict(eye=(-9, 1.7, 3), look=(4, 7, 60), sun=(6, 13)),
    'noon': dict(eye=(38, 1.7, 5), look=(20, 12, 65), sun=(35, 50), damp=.12),
    'damp': dict(eye=(38, 1.7, 5), look=(24, 7, 60), sun=(33, 24), damp=1.),
    'lone': dict(eye=(-14, 1.7, 0), look=(2, 9, 58), sun=(2, 19), damp=1., stand='lone'),
    'fog': dict(eye=(38, 1.7, 5), look=(24, 7, 60), sun=(33, 24), damp=1., fog=.45),
    'away': dict(eye=(38, 1.7, 5), look=(213, 6, 60), sun=(33, 24), damp=1.),
    'open': dict(eye=(-60, 1.7, 5), look=(200, 3, 60), sun=(180, 14), stand='open'),
    'moon': dict(eye=(38, 1.7, 5), look=(24, 14, 60), sun=(215, -30), moon=(35, 30), damp=1.),
}
def smooth(a, b, x): return F.smooth(a, b, x)

def stand(kind, height):
    """trees and grass: 'wood' beyond x = 0, 'lone' one oak and some far off, 'open' none; height(x, z)"""
    r = np.random.default_rng(5); t = []
    if kind == 'wood':
        for i in range(0, 14):
            for j in range(-9, 13):
                if r.random() < .55: x, z = 8. * (i + .15 + .7 * r.random()), 8. * (j + .15 + .7 * r.random()); t.append(('Oak', r.integers(3), x, 0, z, r.random() * 6.28, .85 + .5 * r.random()))
    elif kind == 'lone': t = [('Oak', 1, 2, 0, .5, 1., 1.05), ('Oak', 0, 15, 0, 17, 2., 1.), ('Oak', 1, 31, 0, -16, 4., 1.1), ('Oak', 0, 52, 0, 12, 3., 1.), ('Oak', 1, 63, 0, -3, .5, 1.2)]
    t = [(s, int(v), x, float(height(x, z)) - .05, z, *m) for s, v, x, _, z, *m in t]; return t
class Wood(F.Picture):
    def __init__(self, size, **o):
        """the land and the sky are leaf_picture.compute's, the trees the project's own"""
        from scipy.ndimage import map_coordinates
        from leaf_wood import Wood as Trees
        o = {**W, **o}; self.w3 = o; hills = (o['hills'], 0, 0, .6); calls = []
        def run2(k, c, *a, **m):
            c = {**c, '_Hills': hills, '_Sway': 0.}
            if not k.endswith(':Scene'): return run_(k, c, *a, **m)
            m = {**m, 'tile': ('_Tile', 20, 17)}; calls.append(run_(k, {**c, '_SunOnLand': (0,) * 4}, *a, **m)); return run_(k, c, *a, **m)
        run_, F.run = F.run, run2
        try: super().__init__(size, **o)
        finally: F.run = run_
        n, width = 1024, 260.; area = (self.eye[0] - width / 2, self.eye[2] - width / 2, width, n); c = self.c
        land = run_(F.SCENE + ':Ground', {**c, '_Hills': hills, '_Area': area}, {}, {'_Height': (n, n)})['_Height'][..., 0]
        height = lambda x, z: map_coordinates(land, [np.atleast_1d((z - area[1]) / width * n - .5), np.atleast_1d((x - area[0]) / width * n - .5)], order=1, mode='nearest') if np.ndim(x) else map_coordinates(land, [[(z - area[1]) / width * n - .5], [(x - area[0]) / width * n - .5]], order=1, mode='nearest')[0]
        self.eye[1] = height(self.eye[0], self.eye[2]) + o['eye'][1]; c['_Eye'] = (*self.eye, c['_Eye'][3])
        r = np.random.default_rng(3); m = 90000; q = r.random((m, 6)); far = 45 * q[:, 0] ** .75; an = q[:, 1] * 6.283; x, z = self.eye[0] + far * np.cos(an), self.eye[2] + far * np.sin(an); grass = np.stack([x, height(x, z), z, q[:, 2] * 6.283, (.5 + .8 * q[:, 3]) * (1 + far / 25)], 1)
        self.trees = Trees(stand(o['stand'], height), land, area, grass, o['sway'])
        # one fine map for the shading of what is seen
        f = self.to; rr = np.cross([0, 1, 0], f); rr /= np.linalg.norm(rr); u = np.cross(f, rr); M = np.eye(4); H = 75.; mid = self.eye + 45 * np.array([c['_Forward'][0], 0, c['_Forward'][2]]); M[:3, 0] = rr * 2 * H; M[:3, 1] = u * 2 * H; M[:3, 2] = f * 400; M[:3, 3] = mid - rr * H - u * H - f * 200
        s = run2(F.SCENE + ':Scene', c, self.luts, {'_Colour': (self.w, self.h), '_Depth': (self.w, self.h)}); lit, dark = s['_Colour'], calls[-1]['_Colour']; v3 = lambda n: np.array(c[n][:3])
        C, G = self.trees.draw((self.w, self.h), self.eye, v3('_Right'), v3('_Up'), v3('_Forward'), np.linalg.inv(M), self.to, v3('_SunOnLand'), v3('_SkyOnLand'))
        up = lambda a: a.repeat(2, 0).repeat(2, 1); land_ = up(dark[..., :3]) + (up(lit[..., :3]) - up(dark[..., :3])) * G[..., 1:2]; far = up(lit[..., :3])
        shown = np.where(G[..., 3:] < .5, far, np.where(G[..., 2:3] > 1.5, land_, C[..., :3])); self.colour = np.ones((self.h, self.w, 4), 'f4'); self.colour[..., :3] = shown.reshape(self.h, 2, self.w, 2, 3).mean((1, 3))
        g = G[::2, ::2]; d = np.where(g[..., 3] > .5, (1 / np.maximum(g[..., 0], .1) - self.depth[1]) / self.depth[0], s['_Depth'][..., 0]); self.z = d.astype('f4')
        self.cascades()
    def cascades(self):
        """URP's spheres round the two parts of the view; the map's texels stand still in the world"""
        o, c, n = self.w3, self.c, 1024; f = self.to; r = np.cross([0, 1, 0], f); r /= np.linalg.norm(r); u = np.cross(f, r)
        t = np.linalg.norm(np.add(c['_Right'][:3], c['_Up'][:3])); M, W2S, self.spheres = [], np.zeros((5, 4, 4)), []
        for i, (a, b) in enumerate(((.1, 12.5), (12.5, 50.))):
            z = min(b, (a + b) / 2 * (1 + t * t)); R = max(math.hypot(b - z, b * t), math.hypot(z - a, a * t)); at = self.eye + np.array(c['_Forward'][:3]) * z
            texel = 2 * R / n; x, y = [round(at @ v / texel) * texel for v in (r, u)]; base = r * (x - R) + u * (y - R) + f * (at @ f - 100)
            m = np.eye(4); m[:3, 0] = r * 2 * R; m[:3, 1] = u * 2 * R; m[:3, 2] = f * 200; m[:3, 3] = base; M.append(m)
            half = np.diag([.5, 1, 1, 1.]); half[0, 3] = .5 * i; W2S[i] = half @ np.linalg.inv(m); self.spheres.append((*at, R * R))
        self.W2S = W2S; self.sm2 = np.hstack([self.trees.map(np.linalg.inv(m), n) for m in M]).astype('f4'); self.sm2 = device().upload(self.sm2)
        self.shadowk = {'_MainLightWorldToShadow': W2S, '_CascadeShadowSplitSphereRadii': (self.spheres[0][3], self.spheres[1][3], 0, 0), '_CascadeShadowSplitSpheres0': self.spheres[0], '_CascadeShadowSplitSpheres1': self.spheres[1],
                        '_CascadeShadowSplitSpheres2': (0,) * 4, '_CascadeShadowSplitSpheres3': (0,) * 4}

    def rays(self, repeat=1, on={}):
        o, c = self.w3, self.c; w, h = -(-self.w // o['div']), -(-self.h // o['div']); R = lambda s, f: Resource(device(), s, f); a, b = [R((w, h), 'rgba16f') for _ in range(2)]; r, lost = [R((w, h), 'rg16f') for _ in range(2)]
        some, mean, vol, wide = R((1, 1), 'r16f'), R((-(-w // 8), -(-h // 8)), 'r16f'), R((256, 256, 16), 'r8un'), R((16, 16, 16), 'r8un'); reach = o['reach']
        low = 1 + 1.2 * (1 - smooth(.2, .7, self.to[1])); air = o['air'] * (.55 + .85 * o['damp']) * low * o['strength']
        k = {**self.shadowk, '_LeafSize': (w, h, self.w, self.h), '_LeafDepthParams': self.depth, '_LeafRight': c['_Right'], '_LeafUp': c['_Up'], '_LeafForward': c['_Forward'], '_LeafEye': (*self.eye, o['steps']), '_LeafToLight': (*self.to, 0),
             '_LeafAir': (air, reach, .6 * reach, 1 / 60), '_LeafAim': (*o['aim'], 0), '_LeafAim2': (*o['shade'], o['even'], 0), '_LeafMap': (2048, 1024, 1024, 2), '_LeafFog': (1, on['_SkyFogOn'][1], on['_SkyFogOn'][2], on['_SkyFogOn'][3]) if on else (0,) * 4, '_SkyShadowOn': (0,) * 4}
        go = lambda n, t, out, g: run(LEAF + ':' + n, k, t, out, groups=g, repeat=repeat, read=False)['_ms_all']; g = (-(-w // 8), -(-h // 8), 1)
        ms = [go('CSAny', {'_LeafShadow': self.sm2}, {'_LeafAnyOut': some}, (1, 1, 1)), go('CSLight', {'_LeafShadow': self.sm2, '_LeafAny': some}, {'_LeafLightOut': vol}, (32, 32, 1)),
              go('CSWide', {'_LeafLight': vol, '_LeafAny': some}, {'_LeafLightOut': wide}, (4, 4, 4)),
              go('CSMarch', {'_LeafDepth': self.z, '_LeafLight': vol, '_LeafWide': wide, '_LeafAny': some, **({'_SkyFogSun': self.fogsunvol} if on else {})}, {'_LeafOut': a, '_LeafLostOut': r}, g),
              go('CSMean', {'_LeafIn': a, '_LeafAny': some}, {'_LeafMeanOut': mean}, (-(-g[0] // 8), -(-g[1] // 8), 1)),
              go('CSFilter', {'_LeafMean': mean, '_LeafIn': a, '_LeafLostIn': r, '_LeafAny': some}, {'_LeafOut': b, '_LeafLostOut': lost}, g)]
        self.some = some; sun = self.fogsun * (1 if self.sun[1] > 0 else 1.5)
        return {'_SkyLeafTex': b, '_SkyLeafLost': lost, '_SkyLeafAny': some}, {'_SkyLeafOn': (1, 1 if on else 0, w, h), '_SkyLeafSun': (*sun, 0), '_SkyLeafFogSun': (*self.fogsun, 0)}, ms
    def picture(self, kernel, rays=True, old=False, repeat=1, read=True):
        """rays: with the beams; old: the fog's own coarse shafts instead"""
        tex, on, ms = {}, {}, []
        if self.o['fog'] > 0:
            self.o['shadows'] = int(old); v, on, _ = self.fog(); tex['_SkyFogVolume'] = v
        if rays: t, k, ms = self.rays(repeat, dict(on)); tex.update(t); on = {**on, **k}
        r = run(kernel, {**self.k, **on}, {**self.luts, '_AirScene': self.colour, '_AirDepth': self.z, **tex}, {'_Out': (self.w, self.h)}, repeat=repeat, read=read)
        return r, ms + [r['_ms_all']]

def main():
    p = argparse.ArgumentParser(); p.add_argument('--out', required=True); p.add_argument('--view', default='edge,noon,damp,fog,away'); p.add_argument('--set', action='append', default=[]); p.add_argument('--size', default='960x540')
    p.add_argument('--name', default=''); p.add_argument('--time', action='store_true')
    a = p.parse_args(); os.makedirs(a.out, exist_ok=True); size = tuple(int(x) for x in a.size.split('x')); more = {k: eval(v) for k, v in (s.split('=', 1) for s in a.set)}
    with tempfile.TemporaryDirectory(prefix='leaf_') as tmp:
        k = F.composite(tmp, F.SKY)
        for n in a.view.split(','):
            q = Wood(size, **{**VIEWS[n], **more}); save = lambda r, end: Image.fromarray(F.display(r[0]['_Out'][..., :3])).save(os.path.join(a.out, 'leaf_%s%s%s.png' % (n, end, a.name)))
            if a.time:
                q.picture(k, True, repeat=6, read=False); on, off = q.picture(k, True, repeat=15, read=False)[1], q.picture(k, False, repeat=15, read=False)[1]; b = [np.nanmin(x) for x in on]; z = np.nanmin(off[-1])
                print('%s %s: any %.3f, light %.3f, wide %.3f, march %.3f, mean %.3f, filter %.3f, composite %.3f with and %.3f without: %.3f ms more' % (n, a.size, *b, z, sum(b) - z)); continue
            save(q.picture(k, True), ''); save(q.picture(k, False), '_without')
            if q.o['fog'] > 0: save(q.picture(k, False, True), '_old')

if __name__ == '__main__': main()

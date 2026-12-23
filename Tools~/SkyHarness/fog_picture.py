"""Ground fog over a made-up land with hills, a pond and trees, by the real shaders: SkyAtmosphere, SkyFog.compute and the composite's own fragment function. No Editor.
python Tools~/SkyHarness/fog_picture.py --out C:/scratch [--view valley,in,hill,night,wisps] [--set fog=0.5 ...] [--size 960x540] [--time] [--same <git revision>]
--time: GPU ms at 1920x1080, with and without. --same: without fog the picture must be what that revision's composite makes, bit for bit."""
import argparse, math, os, re, subprocess, sys, tempfile
import numpy as np
from PIL import Image
from sky_hlsl import run, device, Resource, TG

HERE = os.path.dirname(os.path.abspath(__file__)); SKY = os.path.join(TG, 'Shaders', 'Sky')
SCENE, FOG = os.path.join(HERE, 'fog_picture.compute'), os.path.join(SKY, 'SkyFog.compute')
# eye: x, m over the ground, z; look: yaw (0 = east, the sun's side), pitch, vertical fov; sun, moon: yaw, height in degrees
BASE = dict(eye=(0, 1.7, 0), look=(0, 0, 55), sun=(0, 4), moon=(40, -20), lit=1.0, fog=1.0, hills=1.0, trees=1.0, height=1.0, drift=(0, 0), look_of=(0.045, 1.0, 1.0, 0.8), end=2200, haze=10, flash=0, night=1.0, shadows=1)
VIEWS = {
    'valley': dict(eye=(-420, 30, -330), look=(38, -5, 50), sun=(28, 5), fog=.8),
    'in': dict(eye=(-60, 1.7, -8), look=(14, 3, 60), sun=(22, 9), fog=1.0),
    'hill': dict(eye=(-300, 26, 520), look=(-42, -9, 58), sun=(-100, 14), fog=.9),
    'night': dict(eye=(-420, 30, -330), look=(38, -5, 50), sun=(200, -35), moon=(75, 28), fog=.8),
    'wisps': dict(eye=(-300, 14, -190), look=(30, -5, 55), sun=(75, 11), fog=.3),
    'noon': dict(eye=(-420, 30, -330), look=(38, -5, 50), sun=(28, 48), fog=.8),
}

def composite(folder, sky):
    """the fragment function of SkyComposite.shader as a compute kernel"""
    text = open(os.path.join(sky, 'SkyComposite.shader'), encoding='utf-8').read()
    body = text[text.index('Texture2D<float4> _AirScene;'):text.index('ENDHLSL')]; new = 'V Vert(' in body; body = re.sub(r'\n\s*(?:float4|V) Vert\(.*', '', body).replace(': SV_POSITION', '').replace(': SV_Target', '')
    inc = '\n'.join('#include "%s/%s"' % (sky.replace('\\', '/'), i) for i in re.findall(r'#include "(Sky\w+\.hlsl)"', text))
    f = os.path.join(folder, 'composite.compute'); open(f, 'w').write('#define SKY_COMPOSE\n%s\nRWTexture2D<float4> _Out;\n%s\n[numthreads(8, 8, 1)] void Main(uint3 id : SV_DispatchThreadID) { %s; }\n' % (inc, body, 'V i; i.p = float4(id.xy + 0.5, 0.0, 1.0); Once(i); _Out[id.xy] = Frag(i)' if new else '_Out[id.xy] = Frag(float4(id.xy + 0.5, 0.0, 1.0))'))
    return f + ':Main'

def direction(yaw, height): a, b = math.radians(yaw), math.radians(height); return np.array([math.cos(a) * math.cos(b), math.sin(b), math.sin(a) * math.cos(b)])
def smooth(a, b, x): t = min(1, max(0, (x - a) / (b - a))); return t * t * (3 - 2 * t)
def display(x, dither=False):
    x = np.maximum(x, 0) / .306; return (np.clip(x * (2.51 * x + .03) / (x * (2.43 * x + .59) + .14), 0, 1) ** (1 / 2.2) * 255 + .5).astype('u1')[::-1]     # SKY.md, Brightness

class Picture:
    def __init__(self, size, **o):
        self.o = o = {**BASE, **o}; self.w, self.h = size
        yaw, pitch, fov = o['look']; f = direction(yaw, pitch); right = np.cross([0, 1, 0], f); right /= np.linalg.norm(right); up = np.cross(f, right); th = math.tan(math.radians(fov) / 2)
        self.sun, self.moon = direction(*o['sun']), direction(*o['moon'])
        near, far = .1, 5000.; self.depth = (1 / near - 1 / far, 1 / far, 0, 0)
        area = (-2048, -2048, 4096, 128); self.area = area
        c = self.c = {'_SkyLutSize': (256, 96, 32, 32), '_SkyViewSize': (192, 128, 0, 0), '_SkyAirA': (1.25, 1.5, .82, 1), '_SkyAirB': (.12, .13, .10, 1), '_SkySun': (*self.sun, 1), '_SkyMoon': (*self.moon, o['lit']),
                      '_SkyStars': (1, 1, .48, 0), '_SkyPlace': (1.04, 1, 0, 0), '_SkyTime': (7, .016, 6, 200), '_Hills': (o['hills'], o['trees'], 0, 0), '_Area': area}
        self.ground = run(SCENE + ':Ground', c, {}, {'_Height': (128, 128)})['_Height']
        gx, gz = [(v + 2048) / 32 - .5 for v in (o['eye'][0], o['eye'][2])]; i, j = int(gx), int(gz); fx, fz = gx - i, gz - j; g = self.ground[..., 0]
        floor = (g[j, i] * (1 - fx) + g[j, i + 1] * fx) * (1 - fz) + (g[j + 1, i] * (1 - fx) + g[j + 1, i + 1] * fx) * fz
        self.eye = np.array([o['eye'][0], floor + o['eye'][1], o['eye'][2]]); km = max(.002, (self.eye[1] + 60) * .001)
        c.update({'_SkyWorld': (self.eye[0] * .001, self.eye[2] * .001, km, -60)})
        keep = lambda s, f='rgba16f': Resource(device(), s, f)
        self.t, self.ms, self.view = keep((256, 96)), keep((32, 32)), keep((384, 256)); A = 'Shaders/Sky/SkyAtmosphere.compute:'
        run(A + 'CSTransmittance', c, {}, {'_SkyOut': self.t}, read=False); run(A + 'CSMultiScatter', c, {'_SkyTransmittance': self.t}, {'_SkyOut': self.ms}, read=False)
        self.luts = {'_SkyTransmittance': self.t, '_SkyMultiScatter': self.ms, '_SkyView': self.view}
        run(A + 'CSSkyView', c, {'_SkyTransmittance': self.t, '_SkyMultiScatter': self.ms}, {'_SkyOut': self.view}, read=False)
        L = run(SCENE + ':Light', c, self.luts, {'_LightOut': (3, 1)}, groups=(1, 1, 1))['_LightOut'][0, :, :3]
        # SkySystem: the eye, the sun or the moon, the shares the land gets
        sy = self.sun[1]; meter = .84 + 1.6 * (1 - smooth(-.08, .22, sy)) + 32 * (1 - smooth(-.23, -.04, sy)); noon = 1.4 / (L[2] @ [.2126, .7152, .0722] * 20 / math.pi * .84); e = self.exposure = meter * noon
        sunlight = L[0] * 20 / math.pi; moonlight = np.array([.00065, .00094, .00145]) * o['lit'] * smooth(-.02, .075, self.moon[1]); day = sunlight @ [.2126, .7152, .0722] > moonlight @ [.2126, .7152, .0722]
        self.to = self.sun if day else self.moon; light = (sunlight if day else moonlight) * e
        share = math.exp(math.log(4) + (math.log(.65) - math.log(4)) * smooth(-.045, .04, sy)); night = 1 - smooth(-.139, -.035, sy)
        c.update({'_SkyExposure': (e, e, meter, 0), '_ToLight': (*self.to, 0), '_SunOnLand': (*(light * (.22 if day else 4)), 0), '_SkyOnLand': (*(L[1] * e * 1.6 * share * 1.3), 0),
                  '_Right': (*(right * th * self.w / self.h), 0), '_Up': (*(up * th), 0), '_Forward': (*f, 0), '_Eye': (*self.eye, .52 * 2 * th / self.h), '_Size': (self.w, self.h, 1024, 0), '_DepthParams': self.depth})
        s = run(SCENE + ':Scene', c, self.luts, {'_Colour': (self.w, self.h), '_Depth': (self.w, self.h)}, tile=('_Tile', 20, 17)); self.colour, self.z = s['_Colour'], s['_Depth']
        # SkyAir: what the composite gets
        self.k = {**c, '_SkyHaze': (o['haze'], .7, .65 * o['end'], o['end']), '_AirRight': (*c['_Right'][:3], 4000), '_AirUp': (*c['_Up'][:3], 4950), '_AirForward': c['_Forward'], '_AirSize': (self.w, self.h, self.w // 4, self.h // 4),
                  '_AirDepthParams': self.depth, '_AirEye': (km, self.eye[0] * .001, self.eye[2] * .001, c['_Eye'][3]), '_AirParts': (0, 0, 0, 1), '_AirRays': (0,) * 4, '_AirRaysB': (0,) * 4,
                  '_SkyNightEye': (night * .85, night * .5, .004, .3 * smooth(.05, .35, sy)), '_SkyCover': (0,) * 4, '_SkyDeckL': np.zeros((32, 4)), '_SkyFogOn': (0,) * 4, '_SkyLeafOn': (0,) * 4, '_SkyPrecipSize': (0,) * 4, '_SkyFlashB': (o['flash'], o['flash'], 3, 0), '_SkyFlashA': (self.eye[0] * .001 + 2, self.eye[2] * .001 + 1, 1.2, 4), '_SkyFlashE': (1, 1, 1, 1), '_SkyFlashD': (0,) * 4}
        # SkyFog.cs: the light of the fog
        # sun and moon as they fall on it; the sky's own light; by night it is as much brighter as the land is (nightOnScene)
        self.fogsun = light * math.pi * (.6 if day else o['night'] * 4); self.fogsky = L[1] * e * (1.2 * (1 + o['night'] * 1.4 * night))
        grey = .3 * night; self.fogsun, self.fogsky = [c + (c @ [.2126, .7152, .0722] - c) * grey for c in (self.fogsun, self.fogsky)]

    def shadow(self):
        """the sun's shadow map as URP has it: one cascade of 50 m, reversed z"""
        if not hasattr(self, 'sm'):
            n = 1024; f = self.to; r = np.cross([0, 1, 0], f); r /= np.linalg.norm(r); u = np.cross(f, r); m = np.eye(4); R = 52.
            m[:3, 0] = r * 2 * R; m[:3, 1] = u * 2 * R; m[:3, 2] = f * 400; m[:3, 3] = self.eye - r * R - u * R - f * 150
            self.world = np.linalg.inv(m)
            self.sm = run(SCENE + ':Shadow', {**self.c, '_ShadowToWorld': m}, {}, {'_ShadowOut': (n, n)}, tile=('_Tile', 32, 32))['_ShadowOut']
        return self.sm

    def fog(self, repeat=1, size=None, volume=(8, 64)):
        o = self.o; n = Resource(device(), (64, 64, 64), 'r16f'); run(FOG + ':CSNoise', {}, {}, {'_FogNoiseOut': n}, read=False); keep = lambda f: Resource(device(), (128, 128), f)
        a, b, m, s = keep('rg32f'), keep('rg32f'), keep('rgba32f'), keep('rg16f'); w, h = size or (self.w, self.h); w, h, d = -(-w // volume[0]), -(-h // volume[0]), volume[1]; far = float(o['end'])
        run(FOG + ':CSLow', {}, {'_FogGround': self.ground}, {'_FogLowOut': a}, read=False); run(FOG + ':CSLowBlur', {}, {'_FogLowIn': a}, {'_FogLowOut': b}, read=False)
        self.weather = np.zeros((64, 64, 2), 'f4'); self.weather[..., 0] = o['fog']; self.weather[..., 1] = 30 + 150 * o['fog']
        own = getattr(self, 'sm2', None); sm = np.zeros((1, 1), 'f4') if not o['shadows'] else own or self.shadow(); M = np.zeros((5, 4, 4)); M[0] = self.world if o['shadows'] and not own else 0; sigma, high, wisp, torn = o['look_of']
        k = {'_FogArea': self.area, '_FogWeatherArea': (-1e5, -1e5, 2e5, 0), '_FogLook': (sigma, high * o['height'], wisp, torn), '_FogDrift': (o['drift'][0], o['drift'][1] * .1, 0, o['drift'][1]), '_FogSunDir': (*self.to, 0),
             '_FogRight': self.c['_Right'], '_FogUp': self.c['_Up'], '_FogForward': self.c['_Forward'], '_FogEye': (*self.eye, far), '_FogSize': (w, h, d, 0), '_FogEdge': (.65 * o['end'], o['end'], 0, 0), '_FogSun': (*self.fogsun, 0), '_FogSky': (*self.fogsky, 0),
             '_FogShadowOn': (o['shadows'], 50, 1024, 1024), '_MainLightWorldToShadow': M, '_CascadeShadowSplitSphereRadii': (0,) * 4, '_SkyShadowOn': (0,) * 4, **({**self.shadowk, '_FogShadowOn': (o['shadows'], 50, 2048, 1024)} if own else {})}
        v = Resource(device(), (w, h, d), 'rgba16f'); self.fogsunvol = Resource(device(), (w, h, d), 'rg16f')
        t0 = run(FOG + ':CSMap', k, {'_FogLow': b, '_FogWeather': self.weather, '_FogNoise': n, '_FogGround': self.ground}, {'_FogMapOut': m, '_FogShadeOut': s}, repeat=repeat, read=False)['_ms_all']
        t1 = run(FOG + ':CSVolume', k, {'_FogMap': m, '_FogShade': s, '_FogNoise': n, '_FogShadow': sm}, {'_FogVolumeOut': v, '_FogSunOut': self.fogsunvol}, groups=((w + 7) // 8, (h + 7) // 8, 1), repeat=repeat, read=False)['_ms_all']
        self.map = m
        return v, {'_SkyFogOn': (1, 1 / far, d, 1 / d)}, (t0, t1)

    def compose(self, kernel, volume=None, on={}, repeat=1, read=True):
        # the camera's picture is R11G11B10: the dither is of that size
        return run(kernel, {**self.k, **on}, {**self.luts, '_AirScene': self.colour, '_AirDepth': self.z, **({'_SkyFogVolume': volume} if volume else {})}, {'_Out': (self.w, self.h)}, repeat=repeat, read=read)

def main():
    p = argparse.ArgumentParser(); p.add_argument('--out', required=True); p.add_argument('--view', default='valley,in,hill,night,wisps'); p.add_argument('--set', action='append', default=[]); p.add_argument('--size', default='960x540')
    p.add_argument('--time', action='store_true'); p.add_argument('--same'); p.add_argument('--name', default=''); p.add_argument('--clear', action='store_true', help='also without fog')
    a = p.parse_args(); os.makedirs(a.out, exist_ok=True); size = tuple(int(x) for x in a.size.split('x')); more = {k: eval(v) for k, v in (s.split('=', 1) for s in a.set)}
    tmp = tempfile.mkdtemp(prefix='fog_', dir=a.out); ours = composite(tmp, SKY)
    if a.time:
        q = Picture((1920, 1080), **{**VIEWS['valley'], **more}); v, on, t = q.fog(repeat=25); q.compose(ours, v, on, 5, False); with_, without = q.compose(ours, v, on, 25, False)['_ms_all'], q.compose(ours, None, {}, 25, False)['_ms_all']
        for kind, f in (('median', np.nanmedian), ('best', np.nanmin)):      # others may be using the card: the best is nearest the truth
            m, u, x, y = f(t[0]), f(t[1]), f(with_), f(without); print('1920x1080, %s: map %.3f, volume %.3f, composite %.3f with fog and %.3f without: %.3f ms more' % (kind, m, u, x, y, m + u + x - y))
        return
    for name in a.view.split(','):
        q = Picture(size, **{**VIEWS[name], **more}); f = os.path.join(a.out, 'fog_%s%s.png' % (name, a.name))
        if a.same:
            old = os.path.join(tmp, 'old'); os.makedirs(old, exist_ok=True)
            for n in subprocess.run(['git', 'ls-tree', '--name-only', a.same, 'Shaders/Sky/'], cwd=TG, capture_output=True, text=True).stdout.split(): open(os.path.join(old, os.path.basename(n)), 'wb').write(subprocess.run(['git', 'show', a.same + ':./' + n], cwd=TG, capture_output=True).stdout)
            os.makedirs(os.path.join(tmp, 'o'), exist_ok=True); x, y = q.compose(ours)['_Out'], q.compose(composite(os.path.join(tmp, 'o'), old))['_Out']
            print('%s without fog, ours against %s: %s (largest difference %g)' % (name, a.same, 'identical' if np.array_equal(x, y) else 'DIFFERENT', np.abs(x - y).max())); continue
        v, on, _ = q.fog(); Image.fromarray(display(q.compose(ours, v, on)['_Out'][..., :3])).save(f); print(f)
        if a.clear: f = f[:-4] + '_clear.png'; Image.fromarray(display(q.compose(ours)['_Out'][..., :3])).save(f); print(f)

if __name__ == '__main__': main()

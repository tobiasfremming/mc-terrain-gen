# sky_ref.py -- runs the frozen Shadertoy sky (docs/SkyWeather/Reference/ShadertoyV9_9) offscreen with moderngl. See README.md.
#   python Tools~/SkyHarness/sky_ref.py --preset Three_cloud_decks --time 0 --size 960x540 --what image --out C:/scratch/decks
# The files on disk are never changed: every setting is edited in the strings in memory.
import argparse, json, os, re, sys, time as clock
import numpy as np

HERE = os.path.dirname(os.path.abspath(__file__))
PROJECT = os.path.normpath(os.path.join(HERE, '..', '..', '..', '..'))
SRC = os.path.join(PROJECT, 'docs', 'SkyWeather', 'Reference', 'ShadertoyV9_9')
TILE_TARGET = 0.10      # seconds of GPU per submission; the Windows limit is 2 s
FRAMES = 3              # A, B and D are finished after frame 0 and then only copy themselves; the rest proves it

# ---------------------------------------------------------------- shared numpy helpers (sky_diff.py uses them too)
def display(linear, exposure=1.0):
    """The original's own transform: exposure, highlight compression, tone curve, sRGB. No dither, no lens. Returns 0..1."""
    x = np.nan_to_num(np.asarray(linear, np.float32)[..., :3] * exposure, nan=0.0, posinf=1e6, neginf=0.0)
    peak = x.max(-1, keepdims=True)
    k = np.clip((peak - 1) / 7, 0, 1); k = 0.45 * k * k * (3 - 2 * k)
    x = x + (x @ np.array([.2126, .7152, .0722], np.float32)[:, None] - x) * k
    x = np.clip(x * (2.51 * x + .03) / (x * (2.43 * x + .59) + .14), 0, 1)
    return np.where(x > .0031308, 1.055 * np.power(np.maximum(x, 1e-9), 1 / 2.4) - .055, 12.92 * x)

def save_png(path, rgb01):
    from PIL import Image
    Image.fromarray((np.clip(rgb01, 0, 1) * 255 + .5).astype(np.uint8)).save(path)

def ray_dirs(meta):
    """World ray of every pixel of an image/clouds .npy (row 0 = top), from its json. +x east, +y up, +z north."""
    w, h = meta['size']; m = meta['camera']
    px = np.arange(w) + .5; py = h - (np.arange(h) + .5)
    s = m['sensor'] / h
    u, v = np.meshgrid((px - .5 * w) * s, (py - .5 * h) * s)
    d = u[..., None] * np.array(m['right']) + v[..., None] * np.array(m['up']) + np.array(m['forward'])
    return (d / np.linalg.norm(d, axis=-1, keepdims=True)).astype(np.float32)

# ---------------------------------------------------------------- sources
def read(p):
    with open(p, encoding='utf-8') as f: return f.read()

def find_preset(name):
    if not name or name in ('Common', 'Common.glsl', 'default'): return os.path.join(SRC, 'Common.glsl')
    if os.path.isfile(name): return name
    folder = os.path.join(SRC, 'Presets')
    want = re.sub(r'\.glsl$', '', os.path.basename(name)).lower()
    names = sorted(os.listdir(folder))
    for n in names:
        if n[:-5].lower() in (want, 'common_' + want): return os.path.join(folder, n)
    near = [n for n in names if want in n.lower()]
    sys.exit('no preset "%s"%s' % (name, ('; did you mean: ' + ', '.join(near)) if near else '; see ' + folder))

def replace_once(src, old, new):
    if src.count(old) != 1: raise RuntimeError('expected one "%s" in the source, found %d' % (old, src.count(old)))
    return src.replace(old, new)

def set_value(src, name, value):
    """Overrides a #define, or a scalar inside a 'const float A=.., B=..;' list (CAMERA_HEIGHT). Returns (src, done)."""
    value = str(value)
    m = re.search(r'^(#define[ \t]+%s[ \t]+)(\S+)' % re.escape(name), src, re.M)
    if m:
        if re.search(r'[.]', m.group(2)) and re.fullmatch(r'[-+]?\d+', value): value += '.'
        if value.startswith('-'): value = '(' + value + ')'
        return src[:m.start(2)] + value + src[m.end(2):], True
    m = re.search(r'^const float\b[^;]*?\b%s=([^,;]+)' % re.escape(name), src, re.M)
    if m:
        if re.fullmatch(r'[-+]?\d+', value): value += '.'
        return src[:m.start(1)] + value + src[m.end(1):], True
    return src, False

HEAD = '''#version 330 core
uniform vec3 iResolution; uniform float iTime; uniform float iTimeDelta; uniform int iFrame; uniform vec4 iMouse; uniform vec4 iDate;
uniform sampler2D iChannel0; uniform sampler2D iChannel1; uniform sampler2D iChannel2; uniform sampler2D iChannel3;
#line 1
'''
BUFFER_MAIN = '\nlayout(location=0) out vec4 ref_o0;\nvoid main(){vec4 c=vec4(0.);mainImage(c,gl_FragCoord.xy);ref_o0=c;}\n'
IMAGE_GLOBALS = 'vec3 refLinear=vec3(0.);bool refSet=false;vec4 refClouds=vec4(0.,0.,0.,1.);float refDist=0.;\n#line 1\n'
IMAGE_MAIN = '''
layout(location=0) out vec4 ref_o0; layout(location=1) out vec4 ref_o1; layout(location=2) out vec4 ref_o2; layout(location=3) out vec4 ref_o3;
void main(){vec4 c=vec4(0.);mainImage(c,gl_FragCoord.xy);ref_o0=c;ref_o1=vec4(refSet?refLinear:c.rgb,1.);ref_o2=refClouds;ref_o3=vec4(refDist);}
'''
PROBE = '''
layout(location=0) out vec4 ref_o0;
void main(){
    int i=int(gl_FragCoord.x);vec2 r=iResolution.xy;vec3 s=sun(vec4(0.),r,1);mat3 c=camera(vec4(0.),r,1);
    ref_o0=i==0?vec4(s,meter(s.y)):i==1?vec4(moonDir(),.5*(1.-dot(s,moonDir()))):i==2?vec4(c[0],sensor()):i==3?vec4(c[1],float(cloudN(r)))
        :i==4?vec4(c[2],CAMERA_HEIGHT):i==5?vec4(sidereal(),radians(LAT),civil(),HAZE):vec4(sizeA(r),sizeC(r));
}'''
VERT = '#version 330 core\nvoid main(){gl_Position=vec4(vec2(gl_VertexID==1?3.:-1.,gl_VertexID==2?3.:-1.),0.,1.);}'
# Channels as README.txt and the tabs' comments give them. Everything linear, clamp.
CHANNELS = {'A': '...A', 'B': 'A..B', 'C': 'AB.C', 'D': '...D', 'image': 'ACBD'}

class Sky:
    """One preset with its settings; render() gives arrays. Import this from other tools."""
    def __init__(self, preset='', sets=None, sun=None, moon=None, cam=None, size=(960, 540), time=0.0, dt=1 / 60, lens=False, ctx=None, gpu_log=False):
        import moderngl
        self.gl, self.size, self.time, self.dt, self.log = moderngl, tuple(size), float(time), dt, gpu_log
        self.preset = find_preset(preset)
        self.sets = dict(sets or {})
        if cam: self.sets.update(YAW=repr(float(cam[0])), PITCH=repr(float(cam[1])), VFOV=repr(float(cam[2])), FOLLOW_SUN='0')
        common, image = read(self.preset), read(os.path.join(SRC, 'Image.glsl'))
        for k, v in self.sets.items():
            common, a = set_value(common, k, v); image, b = set_value(image, k, v)
            if not (a or b): sys.exit('--set %s: no such #define or const float in Common or Image' % k)
        for fn, d in (('geographicSun', sun), ('moonDir', moon)):
            if d is not None:
                d = np.asarray(d, float); d = d / np.linalg.norm(d)
                common = replace_once(common, 'vec3 %s(){' % fn, 'vec3 %s(){ return vec3(%.9f,%.9f,%.9f);' % ((fn,) + tuple(d)))
        # what the image needs to hand out besides its colour
        if lens: image = replace_once(image, '    if(STAGE>=5){\n        x*=texelFetch', '    refLinear=x;refSet=true;\n    if(STAGE>=5){\n        x*=texelFetch')
        else: image = replace_once(image, 'x=scene(cam*d,s,moon,pixel,p);', 'x=scene(cam*d,s,moon,pixel,p);refLinear=x;refSet=true;')
        image = replace_once(image, 'x=x*c.transmittance+c.radiance;', 'refClouds=vec4(c.radiance,c.transmittance);refDist=c.meanDistance;x=x*c.transmittance+c.radiance;')
        image = replace_once(image, 'if(c.transmittance<.99999)x=compositeCloud(',
            'refClouds=vec4(compositeCloud(c,vec3(0.),sky(d,s,pixel,false),d)*step(c.transmittance,.99999),c.transmittance);refDist=c.meanDistance;\n        if(c.transmittance<.99999)x=compositeCloud(')
        self.common, self.lens = common, lens
        self.sources = {n: read(os.path.join(SRC, 'Buffer_%s.glsl' % n)) for n in 'ABCD'}
        self.sources['image'] = image
        self.ctx = ctx or moderngl.create_standalone_context(require=330)
        self.vao = {}; self.stats = {'gpu': self.ctx.info['GL_RENDERER'], 'seconds': {}, 'longest_submission_s': 0.0}
        self.buffers = None

    def program(self, name, body, extra=''):
        if name not in self.vao:
            t = clock.time()
            p = self.ctx.program(vertex_shader=VERT, fragment_shader=HEAD + self.common + '\n' + extra + body)
            self.vao[name] = (p, self.ctx.vertex_array(p, []))
            self.stats['seconds']['compile ' + name] = round(clock.time() - t, 2)
        return self.vao[name]

    def texture(self, size=None):
        t = self.ctx.texture(size or self.size, 4, dtype='f4')
        t.filter = (self.gl.LINEAR, self.gl.LINEAR); t.repeat_x = t.repeat_y = False
        return t

    def draw(self, name, prog, targets, channels, frame, size=None):
        p, vao = prog; w, h = size or self.size
        for i, t in enumerate(channels):
            if t is not None: t.use(i)
            if 'iChannel%d' % i in p: p['iChannel%d' % i].value = i
        for k, v in dict(iResolution=(self.size[0], self.size[1], 1.0), iTime=self.time, iTimeDelta=self.dt, iFrame=frame, iMouse=(0, 0, 0, 0)).items():
            if k in p: p[k].value = v
        fbo = self.ctx.framebuffer(targets); fbo.use(); fbo.viewport = (0, 0, w, h)
        def tile(r):
            fbo.scissor = r; t = clock.perf_counter()
            vao.render(self.gl.TRIANGLES, 3); self.ctx.finish()
            return clock.perf_counter() - t
        start = clock.time()
        tile((0, 0, min(4, w), min(4, h)))              # the driver finishes compiling here
        tw, th, y = 64, 32, 0
        while y < h:                                    # short tiles, sized by what the last row cost
            x, worst, hh = 0, 0.0, min(th, h - y)
            while x < w:
                ww = min(tw, w - x); dt = tile((x, y, ww, hh)); x += ww
                worst = max(worst, dt); self.stats['longest_submission_s'] = round(max(self.stats['longest_submission_s'], dt), 3)
                if dt > 3 * TILE_TARGET: tw = max(16, tw // 2)
            y += hh
            if worst < TILE_TARGET / 3: tw = min(w, tw * 2); th = min(128, th * 2) if tw >= 256 else th
            elif worst > TILE_TARGET: th = max(8, th // 2)
        fbo.release()
        s = self.stats['seconds']; s[name] = round(s.get(name, 0) + clock.time() - start, 3)

    def run_buffers(self):
        if self.buffers: return self.buffers
        now = {n: self.texture() for n in 'ABCD'}; prev = {n: self.texture() for n in 'ABCD'}
        for t in list(now.values()) + list(prev.values()): t.write(np.zeros(self.size[0] * self.size[1] * 4, 'f4').tobytes())
        for f in range(FRAMES):
            for n in 'ABCD':
                now[n], prev[n] = prev[n], now[n]       # prev = this buffer's last frame, now = the target
                ch = [None if c == '.' else prev[n] if c == n else now[c] for c in CHANNELS[n]]
                self.draw(n, self.program(n, self.sources[n] + BUFFER_MAIN), [now[n]], ch, f)
        self.buffers = now
        return now

    def array(self, tex, flip):
        a = np.frombuffer(tex.read(), 'f4').reshape(tex.size[1], tex.size[0], 4)
        return (a[::-1] if flip else a).copy()

    def meta(self):
        t = self.texture((8, 1)); self.draw('probe', self.program('probe', PROBE), [t], [], 0, (8, 1)); v = self.array(t, False)[0].astype(float)
        f = lambda a: [round(float(x), 7) for x in a]
        m = dict(preset=os.path.basename(self.preset), size=list(self.size), time=self.time, dt=self.dt, lens=self.lens,
            sun=f(v[0, :3]), sun_elevation_deg=round(float(np.degrees(np.arcsin(np.clip(v[0, 1], -1, 1)))), 4), exposure=round(v[0, 3], 6),
            moon=f(v[1, :3]), moon_lit=round(v[1, 3], 6),
            camera=dict(right=f(v[2, :3]), up=f(v[3, :3]), forward=f(v[4, :3]), sensor=round(v[2, 3], 7), height_km=round(v[4, 3], 6)),
            sidereal_rad=round(v[5, 0], 7), latitude_rad=round(v[5, 1], 7), utc_hour=round(v[5, 2], 5),
            cloud_noise_size=int(v[3, 3]), size_A=f(v[6, :2]), size_C_tile=f(v[6, 2:]), overridden=self.sets)
        m['settings'] = {k: x for k, x in re.findall(r'^#define[ \t]+(\w+)[ \t]+(\S+)', self.common, re.M)}
        m['camera'].update(yaw=float(m['settings']['YAW'].strip('()')), pitch=float(m['settings']['PITCH'].strip('()')), vfov=float(m['settings']['VFOV'].strip('()')))
        if m['cloud_noise_size'] < 64: m['warning'] = 'the size is too small for the 64^3 cloud noise: clouds differ from the 960x540 look'
        return m

    def render(self, what='image'):
        """what: image | clouds | A | B | C | D -> dict(data=array, png=array 0..1, extra={suffix: array}, meta=dict)."""
        b = self.run_buffers(); m = self.meta(); m['what'] = what; extra = {}
        if what in 'ABCD' and len(what) == 1:
            m['rows'] = 'row 0 = texel y 0 (as Texture2D.Load would see it)'
            data = self.array(b[what], False); png = np.clip(data[::-1, :, :3], 0, 1) ** (1 / 2.2)
        else:
            m['rows'] = 'row 0 = top of the picture'
            t = [self.texture() for _ in range(4)]
            self.draw('image', self.program('image', self.sources['image'] + IMAGE_MAIN, IMAGE_GLOBALS), t, [b[c] for c in CHANNELS['image']], FRAMES - 1)
            m['exposure_in_buffer_C'] = round(float(self.array(b['C'], False)[0, 3, 3]), 6)
            if what == 'image': data = self.array(t[1], True)[..., :3]; png = self.array(t[0], True)[..., :3]
            else:
                data = self.array(t[2], True); extra['_dist'] = self.array(t[3], True)[..., 0]
                png = np.concatenate([display(data, m['exposure']), np.repeat(data[..., 3:], 3, -1)], 1)
            m['nonfinite'] = int((~np.isfinite(data)).sum())
        m['stats'] = self.stats
        return dict(data=data, png=png, extra=extra, meta=m)

def save(result, out):
    os.makedirs(os.path.dirname(os.path.abspath(out)), exist_ok=True)
    np.save(out + '.npy', result['data'])
    for k, v in result['extra'].items(): np.save(out + k + '.npy', v)
    save_png(out + '.png', result['png'])
    with open(out + '.json', 'w') as f: json.dump(result['meta'], f, indent=1)

def main():
    a = argparse.ArgumentParser(description='Render the original Shadertoy sky offscreen.')
    a.add_argument('--preset', default='', help='name or path of a Presets file (default Common.glsl)')
    a.add_argument('--set', action='append', default=[], metavar='NAME=VALUE', help='override a #define (or a const float such as CAMERA_HEIGHT)')
    a.add_argument('--define-sun', help='x,y,z toward the sun, in place of the date'); a.add_argument('--define-moon', help='x,y,z toward the moon')
    a.add_argument('--time', type=float, default=0.0); a.add_argument('--dt', type=float, default=1 / 60)
    a.add_argument('--size', default='960x540'); a.add_argument('--cam', help='yaw,pitch,vertical fov in degrees; yaw 0 = north, 90 = east')
    a.add_argument('--what', default='image', choices=['image', 'A', 'B', 'C', 'D', 'clouds'])
    a.add_argument('--lens', action='store_true', help='keep vignette and ghosts in the .npy (the PNG always has them)')
    a.add_argument('--out', required=True)
    # a value that starts with a minus (--cam -20,5,55) is read as an option by argparse: glue it on
    argv = sys.argv[1:]; i = 0
    while i < len(argv) - 1:
        if argv[i] in ('--cam', '--define-sun', '--define-moon', '--time') and re.match(r'-[\d.]', argv[i + 1]): argv[i:i + 2] = [argv[i] + '=' + argv[i + 1]]
        i += 1
    a = a.parse_args(argv)
    vec = lambda s: [float(x) for x in s.split(',')] if s else None
    sets = dict(s.split('=', 1) for s in a.set)
    if a.what == 'clouds': sets.setdefault('TERRAIN', '0')      # the prototype's mountains would cut the clouds off
    sky = Sky(a.preset, sets, vec(a.define_sun), vec(a.define_moon), vec(a.cam), [int(x) for x in a.size.lower().split('x')], a.time, a.dt, a.lens)
    r = sky.render(a.what); save(r, a.out)
    m = r['meta']
    print('%s.npy %s  sun %s (%.2f deg)  exposure %.4f  %s  longest submission %.3f s  %s' % (a.out, r['data'].shape, m['sun'], m['sun_elevation_deg'],
          m['exposure'], m['stats']['gpu'], m['stats']['longest_submission_s'], m['stats']['seconds']))
    if 'warning' in m: print('WARNING: ' + m['warning'])
    if m.get('nonfinite'): print('WARNING: %d values are NaN or inf' % m['nonfinite'])

if __name__ == '__main__': main()

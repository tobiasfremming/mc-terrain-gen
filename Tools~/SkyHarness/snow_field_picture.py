"""The soft snow near the viewer, made by Shaders/Snow/SnowField.compute itself: a walked trail, a creature's, a ball's, and old prints half filled. No Editor.
python Tools~/SkyHarness/snow_field_picture.py --out C:/scratch [--view eye,close,low,wide] [--light noon,overcast,dusk,night] [--depth 14] [--time]"""
import argparse, math, os
import numpy as np
from PIL import Image
from sky_hlsl import run, device, Resource
from snow_picture import LIGHT, EXPOSURE, light, snow, grain

TEXEL, N, ROUND = 3 / 64, 1024, 80
HERE = os.path.dirname(os.path.abspath(__file__)); FIELD = 'Shaders/Snow/SnowField.compute:'; PICTURE = os.path.join(HERE, 'snow_field_picture.compute') + ':'
VIEWS = {'boot': ((-.36, 1.6, -2.05), (.10, -.92, .30)), 'paws': ((1.75, 1.35, -1.9), (-.05, -.80, .34)), 'eye': ((-.4, 2.5, -4.6), (.05, -.42, .52)), 'close': ((-.55, 1.45, -1.6), (.0, -.75, .40)), 'low': ((-1.6, 1.25, -3.2), (.35, -.20, .42)), 'bank': ((-.5, 3.6, -4.2), (.0, -.35, .55)), 'stones': ((1.3, 2.9, -1.9), (.0, -.50, .5)), 'under': ((.9, 2.3, -.6), (-.9, -.42, .42)), 'foot': ((-.5, 2.2, -2.2), (.0, -.50, .45)), 'dunes': ((0, 5.5, -13), (.15, -.30, .55)), 'wide': ((-5, 4.2, -8.5), (.45, -.33, .55))}

SMOOTH = 'rg32f'; FADE = .04; FINE, NF = 3 / 256, 1536; KINDS = {'round': 0, 'boot': 1, 'drag': 2, 'paw': 3}
class Snow:
    def __init__(self, depth_cm, wind=(.45, .2), uneven=.5, hollows=.7, sand=None, cells=0, bank=0):
        d = device(); self.c = {'_SnowField': (TEXEL, N, 1 / (TEXEL * N), 1), '_SnowFine': (FINE, NF, 1 / (FINE * NF), 7), '_GroundAt': (-N // 2 - ROUND, -N // 2 - ROUND), '_LandCell': cells, '_LandBank': bank, '_Rings': 0, '_Lies': (depth_cm / 100, 0, 0, .035), '_Drift': (*wind, uneven, hollows), '_Fill': (1, 0, 1, 0), '_WaterCount': 0}
        self.t = [Resource(d, (N, N), 'r32f') for _ in range(3)]; self.f = [Resource(d, (NF, NF), 'r32f') for _ in range(2)]; self.g, self.r, self.smooth = [Resource(d, (n, n), f) for n, f in ((N + 2 * ROUND, 'r32f'), (N + 2 * ROUND, 'r32f'), ((N + 2 * ROUND) // 4, SMOOTH))]; self.ms = {}; self.feet = []; self.left = 1.
        run(PICTURE + 'Land', self.c, {}, {'_LandOut': self.g}, read=False); run(FIELD + 'CSSmooth', self.c, {'_Ground': self.g}, {'_SmoothOut': self.smooth}, read=False); run(FIELD + 'CSRound', self.c, {'_Ground': self.g, '_GroundSmooth': self.smooth}, {'_RoundOut': self.r}, read=False); self.sand = {'_SandWide': np.zeros((4, 4, 1), 'f4'), '_SandWears': np.zeros((32, 32, 1), 'f4')}
        if sand:
            import sand_pass_picture as SP
            m = SP.maps(sand)[0]; self.sand = {k: m[k] for k in self.sand}; self.c.update({'_SandWideAt': (1 / 32, SP.N, 30, 8), '_SandOrigin': (0, 0, 0, 0), '_SandViewer': (0, 0, 0, 0)})
        self.compose()
        self.ground = self.g.read()[ROUND:-ROUND, ROUND:-ROUND, 0]
    def under(self): return {'_Ground': self.g, '_GroundRound': self.r, '_GroundSmooth': self.smooth, **self.sand, '_WaterFieldWet': np.zeros((4, 4, 4), 'f4'), '_WaterFieldFloor': np.zeros((4, 4, 4), 'f4')}
    def out(self): return dict(zip(('_TopOut', '_ThickOut', '_PressOut'), self.t))
    def shown(self): return dict(zip(('_SnowTop', '_SnowThick', '_SnowPress', '_SnowFineTop', '_SnowFinePress'), self.t + self.f))
    def fine(self, kernel, c, groups, repeat=1, feet=None):
        return run(FIELD + kernel, {**self.c, **c}, {**{k: v for k, v in self.shown().items() if 'Fine' not in k}, **({**self.under(), '_Feet': feet} if 'Press' in kernel else {})}, dict(zip(('_FineTopOut', '_FinePressOut'), self.f)), groups, read=False, repeat=repeat)['_ms']
    def compose(self, repeat=1, rows=128, **c):
        self.c.update(c); ms = 0
        for y in range(0, N, rows): ms += run(FIELD + 'CSCompose', {**self.c, '_Rect': (-N // 2, -N // 2 + y, N, rows)}, self.under(), self.out(), (N // 8, rows // 8, 1), read=False, repeat=repeat)['_ms']
        self.ms['compose'] = ms
        self.ms['fine'] = sum(self.fine('CSFine', {'_Rect': (-NF // 2, -NF // 2 + y, NF, 64)}, (NF // 8, 8, 1), repeat) for y in range(0, NF, 64))
        self.c['_Fill'] = (1, 0, 0, 0)
    def age(self, left, steps=5):
        """left: what is left of every print, 0..1"""
        self.left *= left
        for _ in range(steps): self.compose(_Fill=(left ** (1 / steps), 0, 0, 0))
    def snows(self, cm, steps=30):
        """New snow, as SnowSystem passes it on: deeper, and prints fill with six tenths of it."""
        d = self.c['_Lies']; left = math.exp(-.006 * cm / FADE); self.left *= left
        for i in range(steps): self.compose(_Lies=(d[0] + .01 * cm * (i + 1) / steps, *d[1:]), _Fill=(left ** (1 / steps), 0, 0, 0))
    def at(self, x, z): return float(self.ground[int(math.floor(z / TEXEL)) + N // 2, int(math.floor(x / TEXEL)) + N // 2])
    def press(self, x, z, radius, along=(0, 0), leave=0, rim=.25, y=None, kind='round', side=1, toes=0):
        f = {'_Foot': (x, self.at(x, z) if y is None else y, z, radius), '_FootTo': (*along, leave, rim), '_FootShape': (KINDS[kind], side, toes, len(self.feet) % 61)}
        self.feet.append((f, self.left, self.c['_Lies'][0])); self.stamp(f, 1.)
    def row(self, f, left, then=None):
        x, _, z, radius = f['_Foot']; now = self.c['_Lies'][0]; then = then or now
        return [*f['_Foot'], *f['_FootTo'], *f['_FootShape'], 0 if then == now else then, left, 0, radius + math.hypot(*f['_FootTo'][:2]) + .2 + .9 * max(now, then)]
    def stamp(self, f, left, repeat=1, then=None):
        b = np.array([self.row(f, left, then)], 'f4'); r = b[0, -1]; x, z = b[0, 0], b[0, 2]; self.press_list(b, (x - r, z - r), (x + r, z + r), repeat)
    def press_list(self, b, lo, hi, repeat=1, windows=(0, 1)):
        """Many in one go into a part of the ground, as SnowField.Press; big parts in pieces."""
        for w in windows:
            texel, n = ((TEXEL, N), (FINE, NF))[w]; x0, z0 = [max(-n // 2, math.floor(v / texel)) for v in lo]; x1, z1 = [min(n // 2, math.ceil(v / texel)) for v in hi]; ms = 0
            for z in range(z0, z1, 128):
                for x in range(x0, x1, 128):
                    q = (min(128, x1 - x), min(128, z1 - z)); g = (-(-q[0] // 8), -(-q[1] // 8), 1); c = {'_Rect': (x, z, *q), '_List': (0, len(b))}
                    if w: ms += self.fine('CSPressFine', c, g, repeat, b)
                    else: ms += run(FIELD + 'CSPress', {**self.c, **c}, {**self.under(), '_Feet': b}, self.out(), g, read=False, repeat=repeat)['_ms']
            self.ms[('press', 'press fine')[w]] = ms
    def replay(self):
        """As when one comes back: no prints, then every remembered one again with what is left of it."""
        self.compose(_Fill=(1, 0, 1, 0))
        if self.feet: self.press_list(np.array([self.row(f, self.left / was, depth) for f, was, depth in self.feet], 'f4'), (-40, -40), (40, 40))
    def again(self, lo, hi):
        """A part of the ground from memory, as SnowField.Again does it in one frame."""
        b = np.array([q for q in (self.row(f, self.left / was, depth) for f, was, depth in self.feet) if q[0] + q[-1] > lo[0] and q[0] - q[-1] < hi[0] and q[2] + q[-1] > lo[1] and q[2] - q[-1] < hi[1]], 'f4')
        for w, (texel, n) in enumerate(((TEXEL, N), (FINE, NF))):
            x0, z0 = [max(-n // 2, math.floor(v / texel)) for v in lo]; x1, z1 = [min(n // 2, math.ceil(v / texel)) for v in hi]; c = {'_Rect': (x0, z0, x1 - x0, z1 - z0), '_Fill': (1, 0, 1, 0)}; g = (-(-(x1 - x0) // 8), -(-(z1 - z0) // 8), 1)
            if w: self.fine('CSFine', c, g)
            else: run(FIELD + 'CSCompose', {**self.c, **c}, self.under(), self.out(), g, read=False)
        if len(b): self.press_list(b, lo, hi)
    def tread(self, steps, area, seed=2):
        """To and fro on one place, as the game does it: of many prints on one spot the last few count, and what is round a new one is made again."""
        q = np.random.default_rng(seed); x = z = 0.; side = 1
        while steps > 0:
            tx, tz = (q.random(2) - .5) * area; L = math.hypot(tx - x, tz - z); h = ((tx - x) / L, (tz - z) / L)
            for _ in range(int(L / .74)):
                x += .74 * h[0]; z += .74 * h[1]; side = -side; steps -= 1; lo, hi = [], []
                for kind, back, r, al, leave in (('drag', .35, .055, .22, .5), ('boot', 0, .058, .098, 0)):
                    px, pz = x + side * .11 * h[1] - back * h[0], z - side * .11 * h[0] - back * h[1]; here = 0
                    for i in range(len(self.feet) - 1, -1, -1):
                        f = self.feet[i][0]
                        if f['_FootShape'][0] == KINDS[kind] and math.hypot(f['_Foot'][0] - px, f['_Foot'][2] - pz) < .12:
                            here += 1
                            if here > 1: del self.feet[i]
                    self.feet.append(({'_Foot': (px, self.at(px, pz), pz, r), '_FootTo': (al * h[0], al * h[1], leave, .25), '_FootShape': (KINDS[kind], side, 0, len(self.feet) % 61)}, self.left, self.c['_Lies'][0]))
                    k = self.row(*self.feet[-1])[-1] + .13; lo.append((px - k, pz - k)); hi.append((px + k, pz + k))
                self.again(np.min(lo, 0), np.max(hi, 0))
    def walk(self, path, stride=.72, wide=.11, drag=.55):
        """Feet left and right along a line of points, as SnowTracks sets them."""
        side = 1; last = None; left = 0.; out = math.radians(8)
        for (x0, z0), (x1, z1) in zip(path, path[1:]):
            L = math.hypot(x1 - x0, z1 - z0); h = ((x1 - x0) / L, (z1 - z0) / L); s = left
            while s < L:
                x, z = x0 + h[0] * s + side * wide * h[1], z0 + h[1] * s - side * wide * h[0]
                t = (h[0] * math.cos(out) + side * h[1] * math.sin(out), h[1] * math.cos(out) - side * h[0] * math.sin(out))
                if last and drag < 1: self.press(x - h[0] * .27, z - h[1] * .27, .045, (h[0] * .15, h[1] * .15), leave=drag, rim=0, kind='drag')
                self.press(x, z, .052, (t[0] * .088, t[1] * .088), kind='boot', side=side)
                last = (x, z); side = -side; s += stride
            left = s - L
    def beast(self, path, stride=.34, wide=.16, foot=.055, belly=.09, clear=.10):
        side = 1
        for (x0, z0), (x1, z1) in zip(path, path[1:]):
            L = math.hypot(x1 - x0, z1 - z0); h = ((x1 - x0) / L, (z1 - z0) / L)
            for i in range(int(L / stride)):
                x, z = x0 + h[0] * stride * i, z0 + h[1] * stride * i
                self.press(x, z, belly, (h[0] * stride * .6, h[1] * stride * .6), y=self.at(x, z) + clear, rim=.1)
                for k in (-1, 1): self.press(x + k * wide * h[1] + k * side * .08 * h[0], z - k * wide * h[0] + k * side * .08 * h[1], foot, (h[0] * .002, h[1] * .002), kind='paw', side=k, toes=4)
                side = -side

def scene(depth, **more):
    s = Snow(depth, **more)
    if more.get('cells'):
        s.walk([(-.35, -4.5), (-.25, -1.2), (.15, 1.2), (-.6, 5)])
        if more.get('bank') != 2:      # and three right at the foot, pressed as far down as the ground lets them
            for x in (.45, 1.0, 1.55):
                z = -2.5
                while z < 2 and s.at(x, z + .1) - s.at(x, z) < .07: z += .02
                s.press(x, z - .12 * (x - .45), .058, (.0, .098), y=s.at(x, z) - .04, kind='boot')
        return s
    s.walk([(-2.3, -4.5), (-1.6, -1), (-.9, 4.5)], stride=.76); s.age(.4)      # yesterday's, more than half filled
    s.walk([(-.35, -4.5), (-.25, -1.2), (.15, 1.2), (-.6, 5)])
    s.beast([(2.6, -2.5), (1.2, .2), (-2.4, 2.1)])
    for i in range(22): x, z = 1.5 + .07 * i + .12 * math.sin(.35 * i), .9 + .12 * i; s.press(x, z, .16, (.035, .06), y=s.at(x, z))     # a ball
    return s
def remembered():
    """A print that stayed in the window against the same one pressed again from memory: difference in mm."""
    def differ(name, s):
        a = [r.read()[..., 0] for r in (*s.t, *s.f)]; s.replay(); b = [r.read()[..., 0] for r in (*s.t, *s.f)]
        for n, i in (('coarse', 2), ('fine', 4)):
            d = 1000 * np.abs(a[i] - b[i]); m = np.minimum(a[i], b[i]) < -.003
            print('%-52s %-6s prints down to %5.1f mm; difference: largest %.3f, 99.9 %% below %.3f' % (name, n, -1000 * a[i].min(), d.max(), np.percentile(d[m], 99.9)), '; over 2 mm: %.4f %% of the trodden texels' % (100 * (d[m] > 2).mean()))
        return a, b
    s = Snow(14); s.walk([(-.35, -3), (.15, 1.2), (-.6, 3)]); differ('left and come back', s)
    s = Snow(14); s.walk([(-.35, -3), (.15, 1.2), (-.6, 3)]); s.snows(1); differ('1 cm of new snow: then tiles are made again', s); s.snows(2); differ('2 cm more at once', s)
    s = Snow(52.8); s.tread(300, 5); s.again((-1.5, -3), (0, 3)); s.again((.3, -1.5), (1.8, 0)); s.age(.97); differ('52.8 cm, 300 steps on 5 x 5 m, made again, aged', s)
    a = s.f[1].read()[..., 0]
    for cm in (30, 10, 25, 52.8): s.compose(_Lies=(cm / 100, *s.c['_Lies'][1:]))
    was = s.f[1].read()[..., 0].min(); s.again((-40, -40), (40, 40)); b = s.f[1].read()[..., 0]
    print('slider 52.8, 10, 52.8 cm: prints down to %.0f mm, %.0f as only laid again, %.0f when pressed again; difference to before: largest %.3f' % (-1000 * a.min(), -1000 * was, -1000 * b.min(), 1000 * np.abs(a - b).max()))
    s = Snow(14); s.walk([(-2, -2), (2, 2)]); s.snows(1.5); s.walk([(-2, 2), (2, -2)]); s.beast([(-2, .3), (2, -.3)]); s.snows(1.5); a, b = differ('a new trail over a half filled one, snow all along', s)
def filling(size, out):
    """One trail as it snows, 0, 1, 3 and 6 cm; the lower row caught while its rows are renewed in hard snowfall, half of them done."""
    s = Snow(14); s.walk([(-.35, -4.5), (-.25, -1.2), (.15, 1.2), (-.6, 5)]); rows = [[], []]; view = ((-.35, 1.5, -2.3), (.05, -.72, .42)); fell = 0
    for cm in (0, 1, 3, 6):
        if cm > fell: s.snows(cm - fell)
        fell = cm; rows[0].append(picture(s, 'eye', 'dusk', 14 + cm, size, view)); d = s.c['_Lies']; old = [r.read()[..., 0] for r in s.f]
        # 3 cm an hour, an hour a minute: what falls while all rows have their turn once, 6 bands a frame
        fall = 3 / 60 * (N / 16 / 6 / 60); s.c.update(_Lies=(d[0] + .01 * fall, *d[1:]), _Fill=(math.exp(-.006 * fall / FADE), 0, 0, 0))
        for k, g, rect, t in (('CSCompose', (N // 8, 96, 1), (-N // 2, -N // 2, N, 736), None), ('CSFine', (NF // 8, 88, 1), (-NF // 2, -NF // 2, NF, 640), 1)):
            if t: s.fine(k, {'_Rect': rect}, g)
            else: run(FIELD + k, {**s.c, '_Rect': rect}, s.under(), s.out(), g, read=False)
        rows[1].append(picture(s, 'eye', 'dusk', 14 + cm, size, view)); print('%d cm: step between done and not done at most %.2f mm' % (cm, 1000 * np.abs(s.f[0].read()[..., 0] - old[0]).max()))
        s.c['_Fill'] = (1, 0, 0, 0)
    f = os.path.join(out, 'snow_filling.png'); Image.fromarray(np.vstack([np.hstack(r) for r in rows])).save(f); print(f)
def picture(s, view, kind, depth, size=(960, 540), at=None):
    p, look = at or VIEWS[view]
    c = {**s.c, **light(kind), **snow(depth), '_WorldSpaceCameraPos': (p[0], p[1] + s.at(p[0], p[2]) - .8, p[2]), '_View': (*look, EXPOSURE), '_SkyWet': (0, 1, 1, .5), '_SkyWetAt': (1e5, 1, 0, 0), '_SnowFieldAt': (p[0], 30, p[2], 6)}
    r = run(PICTURE + 'Main', c, {**s.shown(), **s.sand, '_SnowGrain': grain()}, {'_Out': size}, tile=('_Tile', 20, 17))
    return (np.clip(r['_Out'][..., :3], 0, 1) * 255).astype('u1')

if __name__ == '__main__':
    p = argparse.ArgumentParser(); p.add_argument('--out', required=True); p.add_argument('--view', default='eye,close'); p.add_argument('--light', default='noon,dusk'); p.add_argument('--depth', type=float, default=14); p.add_argument('--name', default='')
    p.add_argument('--test', action='store_true'); p.add_argument('--filling', action='store_true'); p.add_argument('--size', default='960x540'); p.add_argument('--time', action='store_true'); p.add_argument('--sand', help='prints in the sand under it: a file for sand_pass_picture.py'); p.add_argument('--bank', type=float, default=0, help='with --cells, instead of the dunes: 1 a steep bank, 2 stones on a slope, over 2 as 1 with so steep a wall (m a m)'); p.add_argument('--rings', action='store_true', help='through the triangles of the mesh it is drawn with'); p.add_argument('--cells', type=float, default=0, help='dunes made of flat triangles so wide (m), as the chunks are: 0.5'); a = p.parse_args()
    if a.test: remembered(); raise SystemExit
    if a.filling: filling(tuple(map(int, a.size.split('x'))), a.out); raise SystemExit
    s = scene(a.depth, sand=a.sand, cells=a.cells, bank=a.bank); s.c['_Rings'] = float(a.rings)
    if a.time:
        # short pieces, each done before the Editor takes the GPU back; what counts is how the time grows from one to the next
        s.compose(repeat=9, rows=16); s.stamp(s.feet[20][0], 1., repeat=25)
        print('a band renewed %.3f ms and %.3f for the fine rows on it, a foot %.3f + %.3f ms; clock ' % (s.ms['compose'] / (N / 16), s.ms['fine'] / (NF / 64), s.ms['press'], s.ms['press fine']) + os.popen('nvidia-smi --query-gpu=clocks.sm --format=csv,noheader').read().strip())
        c = {**s.c, **light('dusk'), **snow(a.depth), '_WorldSpaceCameraPos': (0, s.at(0, -4) + 1.7, -4.), '_SkyWet': (0, 1, 1, .5), '_SkyWetAt': (1e5, 1, 0, 0), '_SnowFieldAt': (0, 30, -4, 7)}
        ms = {(k, w): run(PICTURE + k, c, {**s.shown(), '_SnowGrain': grain()}, {'_Out': (1920, 136)}, (w, 17, 1), read=False, repeat=25)['_ms'] for k in ('Bare', 'Cost') for w in (4, 16)}
        print('its shading: %.2f ms for a million pixels' % ((ms['Cost', 16] - ms['Cost', 4] - ms['Bare', 16] + ms['Bare', 4]) / 13056 * 1e6))
    im = np.vstack([np.hstack([picture(s, v, l, a.depth, tuple(map(int, a.size.split('x')))) for v in a.view.split(',')]) for l in a.light.split(',')])
    f = os.path.join(a.out, 'snow_field%s.png' % a.name); Image.fromarray(im).save(f); print(f)

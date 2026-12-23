"""Draws Shaders/Snow/SandPrints.shader itself, with triangles, as URP does with depth priming: the ground's depth, the walls into it (its DepthNormals pass), a copy for the shaders to read,
then ground and prints with ZTest Equal. The ground is the same shader without prints, which is SandTerrain's Sand style. A box stands in for a foot. No Editor.
python Tools~/SkyHarness/sand_pass_picture.py --out C:/scratch --feet Tools~/SkyHarness/sand/walk_dry.bin [--shot eye,close,...] [--size 960x540] [--walls 1,0] [--foot 5] [--wet 1]"""
import argparse, ctypes as C, math, os, re, subprocess, tempfile, glob, hashlib
import numpy as np
from PIL import Image
import sky_hlsl as H
from sky_hlsl import P, U, S as Str, call, ref, struct, run, device, Resource
from sand_field_picture import Sand, feet, textures, T, N, K
from snow_picture import light, EXPOSURE
HERE = os.path.dirname(os.path.abspath(__file__)); SHADER = os.path.join(HERE, '..', '..', 'Shaders', 'Snow', 'SandPrints.shader')
PLAIN = '''SandHere w0 = (SandHere)0; SandSeen s = (SandSeen)0; s.normal = n; s.open = 1.0; float shade = 1.0; float3 P = i.positionWS;\n'''
ALL = 'if (SandNone(o.rel)) o.positionCS = asfloat(0x7fc00000u);'      # the ground itself is drawn whole
def source(name, plain=False, defs=()):
    t = open(SHADER, encoding='utf-8').read(); m = re.search(r'Name "%s".*?HLSLPROGRAM(.*?)ENDHLSL' % name, t, re.S).group(1)
    if plain:
        assert ALL in m; m = m.replace(ALL, '')
        a = m.index('SandHere w0 = SandHereAt'); b = m.index('                // --- triplanar'); m = m[:a] + PLAIN + m[b:]; m = m.replace('half4 Frag(Varyings i, out float depth : SV_Depth)', 'half4 Frag(Varyings i)')
    return ''.join('#define %s %s\n' % tuple((x.split('=', 1) + ['1'])[:2]) for x in H.DEFINES[:4] + list(defs)) + '\n'.join(l for l in m.split('\n') if not l.strip().startswith('#pragma'))
def compiled(text, entry, prof):
    roots = sorted(glob.glob(os.path.join(tempfile.gettempdir(), 'mc_plant_fxc', '*')))[-1:]; inc = [os.path.dirname(os.path.abspath(SHADER))] + roots
    f = os.path.join(tempfile.gettempdir(), 'mc_sky_cso', 'draw_%s.hlsl' % hashlib.sha1((prof + text).encode()).hexdigest()[:16]); os.makedirs(os.path.dirname(f), exist_ok=True); open(f, 'w', encoding='utf-8').write(text)
    r = subprocess.run([H.fxc(), '/nologo', '/T', prof, '/E', entry, '/O3', '/Gec'] + sum([['/I', d] for d in inc], []) + ['/Fo', f + '.bin', f], capture_output=True, text=True)
    if r.returncode: raise RuntimeError('\n'.join(l for l in (r.stdout + r.stderr).splitlines() if 'error' in l)[:3000])
    return open(f + '.bin', 'rb').read()
class Stage(H.Kernel):
    def __init__(self, dev, code, make):
        class NoThreads: pass
        self.code = code; real = dev.dev; self.dev = dev; self.ptr = P(); call(real, make, code, len(code), None, ref(self.ptr), types=[Str, C.c_size_t, P, P])
        r = P(); g = H.guid('8d536ca1-0cca-4956-a837-786963755584'); f = C.WinDLL('d3dcompiler_47.dll').D3DReflect; f.argtypes = [Str, C.c_size_t, P, P]; f.restype = C.c_long; f(code, len(code), ref(g), ref(r))
        d = H.ShDesc(); call(r, 3, ref(d)); self.binds, self.cbs = [], {}
        for i in range(d.BoundResources): b = H.ShaderBind(); call(r, 6, i, ref(b)); self.binds.append({n: getattr(b, n) for n, _ in b._fields_}); self.binds[-1]['Name'] = b.Name.decode()
        for i in range(d.ConstantBuffers):
            cb = call(r, 4, i, ret=P); c = H.CbDesc(); call(cb, 0, ref(c)); vs = []
            if c.Type != 0: continue
            for k in range(c.Variables):
                v = call(cb, 1, k, ret=P); vd = H.VarDesc(); call(v, 0, ref(vd)); t = call(v, 1, ret=P); td = H.TypeDesc(); call(t, 0, ref(td))
                vs.append(dict(name=vd.Name.decode(), offset=vd.Offset, size=vd.Size, used=bool(vd.Flags & 2), cls=td.Class, type=td.Type, rows=td.Rows, cols=td.Columns, n=td.Elements))
            self.cbs[c.Name.decode()] = (c.Size, vs)
BOX = '''float4x4 unity_MatrixVP; float4 _Sunny; struct V { float4 p : SV_POSITION; float3 n : NORMAL; };
V Vert(float3 p : POSITION, float3 n : NORMAL, float4 c : COLOR) { V o; o.p = mul(unity_MatrixVP, float4(p, 1)); o.n = n; return o; }
float4 Frag(V i) : SV_Target { return float4(float3(.10, .07, .05) * (0.5 + 0.8 * saturate(dot(i.n, _Sunny.xyz))), 1); }'''
class Pass:
    def __init__(self, text): d = device(); self.vs = Stage(d, compiled(text, 'Vert', 'vs_5_0'), 12); self.ps = Stage(d, compiled(text, 'Frag', 'ps_5_0'), 15)
Elem = struct(('Name', Str), ('Index', U), ('Format', U), ('Slot', U), ('Offset', U), ('Class', U), ('Rate', U))
class Mesh:
    def __init__(self, v, i):
        d = device(); self.v, self.i, self.count = P(), P(), len(i); v = np.ascontiguousarray(v, 'f4'); i = np.ascontiguousarray(i, 'u4')
        for a, bind, p in ((v, 1, self.v), (i, 2, self.i)): call(d.dev, 3, ref(H.BufDesc(a.nbytes, 0, bind, 0, 0, 0)), ref(H.SubData(a.ctypes.data, 0, 0)), ref(p), types=[P, P, P])
def grid(land, half=40., cell=.5):
    a = np.arange(-half, half + cell / 2, cell); X, Z = np.meshgrid(a, a); e = .05; h = land(X, Z); nx, nz = land(X - e, Z) - land(X + e, Z), land(X, Z - e) - land(X, Z + e); n = np.stack([nx, 0 * nx + 2 * e, nz], -1); n /= np.linalg.norm(n, axis=-1, keepdims=True)
    k = len(a); v = np.concatenate([np.stack([X, h, Z], -1), n, np.broadcast_to(np.array([0, 0, 0, 1.]), (k, k, 4))], -1).reshape(-1, 10); j, i = np.meshgrid(np.arange(k - 1), np.arange(k - 1), indexing='ij'); o = (j * k + i).ravel(); return Mesh(v, np.stack([o, o + k, o + 1, o + 1, o + k, o + k + 1], -1).ravel())
def box(c, half, turn=0.):
    v, i = [], []; ct, st = math.cos(turn), math.sin(turn); rot = lambda q: (q[0] * ct + q[2] * st, q[1], q[2] * ct - q[0] * st)
    for ax in range(3):
        for s in (-1, 1):
            n = [0, 0, 0]; n[ax] = s; b, d = (ax + 1) % 3, (ax + 2) % 3; o = len(v)
            for x, y in ((-1, -1), (1, -1), (1, 1), (-1, 1)): q = [0, 0, 0]; q[ax] = s * half[ax]; q[b] = x * half[b]; q[d] = y * half[d]; r = rot(q); v.append([c[0] + r[0], c[1] + r[1], c[2] + r[2], *rot(n), 0, 0, 0, 1])
            i += [o, o + 1, o + 2, o, o + 2, o + 3]
    return Mesh(np.array(v), np.array(i))
class Screen:
    def __init__(self, w, h):
        d = device(); self.w, self.h = w, h; self.color = P(); self.depth = P(); self.copy = P(); self.rtv, self.dsv, self.srv = P(), P(), P()
        call(d.dev, 5, ref(H.Tex2D(w, h, 1, 1, 2, 1, 0, 0, 0x20, 0, 0)), None, ref(self.color), types=[P, P, P]); call(d.dev, 5, ref(H.Tex2D(w, h, 1, 1, 39, 1, 0, 0, 0x40, 0, 0)), None, ref(self.depth), types=[P, P, P])
        call(d.dev, 5, ref(H.Tex2D(w, h, 1, 1, 41, 1, 0, 0, 0x8, 0, 0)), None, ref(self.copy), types=[P, P, P]); call(d.dev, 9, self.color, None, ref(self.rtv), types=[P, P, P]); call(d.dev, 7, self.copy, None, ref(self.srv), types=[P, P, P])
        call(d.dev, 10, self.depth, ref(struct(('f', U), ('d', U), ('fl', U), ('m', U))(40, 3, 0, 0)), ref(self.dsv), types=[P, P, P]); self.rs, self.ds = {}, {}
        for cull in (1, 3): p = P(); call(d.dev, 22, ref(struct(*[(c, U) for c in 'fill cull front bias clamp slope clip sc ms aa'.split()])(3, cull, 0, 0, 0, 0, 1, 0, 0, 0)), ref(p), types=[P, P]); self.rs[cull] = p
        for write, func in ((1, 7), (0, 3), (1, 5)): p = P(); call(d.dev, 21, ref(struct(*[('x%d' % k, U) for k in range(14)])(1, write, func, 0, 0, 1, 1, 1, 8, 1, 1, 1, 8, 0)), ref(p), types=[P, P]); self.ds[write, func] = p
    def clear(self): c = device().ctx; call(c, 50, self.rtv, (C.c_float * 4)(.35, .45, .62, 1), types=[P, P], ret=None); call(c, 53, self.dsv, 1, 0.0, 0, types=[P, U, C.c_float, C.c_uint8], ret=None)
    def draw(self, p, mesh, consts, tex, color=True, state=(1, 7), cull=1, times=1):
        d = device(); c = d.ctx; own = []; missing = []
        call(c, 33, 1 if color else 0, ref(self.rtv) if color else None, self.dsv, types=[U, P, P], ret=None); call(c, 44, 1, ref(struct(*[(k, C.c_float) for k in 'xywhab'])(0, 0, self.w, self.h, 0, 1)), types=[U, P], ret=None)
        call(c, 43, self.rs[cull], types=[P], ret=None); call(c, 36, self.ds[state], 0, types=[P, U], ret=None); call(c, 24, 4, ret=None)
        lay = P(); e = (Elem * 3)(Elem(b'POSITION', 0, 6, 0, 0, 0, 0), Elem(b'NORMAL', 0, 6, 0, 12, 0, 0), Elem(b'COLOR', 0, 2, 0, 24, 0, 0)); call(d.dev, 11, ref(e), 3, p.vs.code, len(p.vs.code), ref(lay), types=[P, U, Str, C.c_size_t, P]); call(c, 17, lay, types=[P], ret=None)
        call(c, 18, 0, 1, ref(mesh.v), ref(U(40)), ref(U(0)), types=[U, U, P, P, P], ret=None); call(c, 19, mesh.i, 42, 0, types=[P, U, U], ret=None)
        for st, sh, cb, sr, sa in ((p.vs, 11, 7, 25, 26), (p.ps, 9, 16, 8, 10)):
            call(c, sh, st.ptr, None, 0, types=[P, P, U], ret=None)
            for b in st.binds:
                n, t, s = b['Name'], b['Type'], b['BindPoint']
                if t == 0: raw = st.pack(n, consts, missing); q = P(); call(d.dev, 3, ref(H.BufDesc(len(raw), 0, 4, 0, 0, 0)), ref(H.SubData(C.cast(C.c_char_p(raw), P), 0, 0)), ref(q), types=[P, P, P]); own.append(q); call(c, cb, s, 1, ref(q), types=[U, U, P], ret=None)
                elif t == 3:
                    if 'Shadow' in n or 'Compare' in n:
                        if 'cmp' not in d.samplers: q = P(); call(d.dev, 23, ref(H.Sampler(0x94, 3, 3, 3, 0, 1, 7, (0, 0, 0, 0), 0, 3e38)), ref(q)); d.samplers['cmp'] = q
                        q = d.samplers['cmp']
                    else: q = d.sampler('linearrepeat' if n in ('sampler_MainTex', 'sampler_NormalTex') or 'epeat' in n else n)
                    call(c, sa, s, 1, ref(q), types=[U, U, P], ret=None)
                elif t in (2, 5, 7):
                    v = self.srv.value if n == '_CameraDepthTexture' else tex[n].view(False) if n in tex else None
                    if v is None: missing.append(n + ' (texture)'); v = 0
                    call(c, sr, s, 1, ref(P(v)), types=[U, U, P], ret=None)
        dis, t0, t1, ev = d.q; ms = []
        for _ in range(times):
            call(c, 27, dis, ret=None); call(c, 28, t0, ret=None); call(c, 12, mesh.count, 0, 0, types=[U, U, C.c_int], ret=None); call(c, 28, t1, ret=None); call(c, 28, dis, ret=None); call(c, 111, ret=None)
            j, a, b = d.wait(dis, H.Disjoint()), d.wait(t0, C.c_uint64()), d.wait(t1, C.c_uint64()); ms.append((b.value - a.value) / j.Frequency * 1e3)
        call(c, 110, ret=None); [H.release(q) for q in own + [lay]]; self.missing = missing; return float(np.median(ms))
    def keep(self): call(device().ctx, 47, self.copy, self.depth, types=[P, P], ret=None)
    def read(self, what=None):
        r = Resource.__new__(Resource); r.dev = device(); r.shape = (self.w, self.h); r.array = False; r.stride = 0; r.ptr = self.color if what is None else self.copy; r.fmt = 'rgba32f' if what is None else 'r32f'; r.pixel = 16 if what is None else 4; r.make = (5, H.Tex2D(self.w, self.h, 1, 1, 2 if what is None else 41, 1, 0, 0, 0, 0, 0)); return r.read()
def view(eye, look, fov, w, h, near=.1, far=1000.):
    y, p = look; f = np.array([math.cos(p) * math.sin(y), math.sin(p), math.cos(p) * math.cos(y)]); r = np.cross([0, 1, 0], f); r /= np.linalg.norm(r); u = np.cross(f, r); V = np.eye(4); V[0, :3], V[1, :3], V[2, :3] = r, u, f; V[:3, 3] = -V[:3, :3] @ np.array(eye)
    g = 1 / math.tan(fov / 2); Pm = np.zeros((4, 4)); Pm[0, 0] = g * h / w; Pm[1, 1] = g; Pm[2, 2] = -near / (far - near); Pm[2, 3] = near * far / (far - near); Pm[3, 2] = 1; return Pm @ V       # z goes from 1 near to 0 far
def tone(c): c = np.clip(c[..., :3], 0, None) * EXPOSURE * .8; c = np.clip(c * (2.51 * c + .03) / (c * (2.43 * c + .59) + .14), 0, 1); return (c ** (1 / 2.2) * 255).astype('u1')
SHOTS = {'side': ((2.3, 1.15, .4), (-1.57, -.42), .75), 'against': ((1.1, .75, 1.9), (-2.45, -.50), .75), 'eye': ((-.75, 1.65, -4.3), (.12, -.46), .9), 'close': ((-.55, .62, -1.75), (.42, -.55), .8), 'low': ((-.9, .32, -2.6), (.45, -.20), .7), 'far': ((-.6, 1.65, -15), (.04, -.10), .35), 'foot': ((-.75, .38, -1.55), (.62, -.36), .55)}
def land(x, z): return .10 * np.sin(x * .55 + 1) * np.cos(z * .4) + .06 * np.sin(x * .21 + z * .33)
def constants(vp, eye, w, h, kind='dusk', low=True, wet=0., walls=1, amount=1.):
    c = light(kind)
    if low: a = np.array((-.80, .30, .38)); c.update(_Sun=(*(a / np.linalg.norm(a)), 0), _SunCol=(.26, .185, .115, 1))
    c.update({'unity_MatrixVP': vp, 'unity_ObjectToWorld': np.eye(4), 'unity_WorldToObject': np.eye(4), '_WorldSpaceCameraPos': eye, '_ZBufferParams': (1000. / .1 - 1, 1, (1000. / .1 - 1) / 1000., 1 / 1000.), '_ScreenParams': (w, h, 1 + 1 / w, 1 + 1 / h), '_ProjectionParams': (1, .1, 1000, .001),
        '_MainLightPosition': (*c['_Sun'][:3], 0), '_MainLightColor': tuple(math.pi * 0 + x for x in c['_SunCol']), '_Sunny': c['_Sun'], '_BiomeSelParams': (0, 1000, 1, 1), '_BiomeShadeA': [(0, 1, 0, 0)] * 8, '_BiomeShadeFlat': [(.823, .549, .261, 1)] * 8, '_BiomeShadeSteep': [(.680, .400, .170, 1)] * 8,
        '_TexScale': 3.5, '_TexBrightness': 1.22, '_NormalStrength': 1, '_ShadowWarmth': .55, '_SheenPower': 4.69, '_SheenStrength': .69, '_SheenColor': (1, .8, .55, 1), '_SlopeStart': 21, '_SlopeEnd': 33, '_TintScale': 13, '_TintStrength': .06, '_GlitterStrength': .3, '_VertexAO': .75,
        '_SkyWet': (.75 * wet, 1, 1, .5), '_SkyWetAt': (1e5, 1, 0, 0), 'unity_FogColor': (.35, .45, .62, 1), '_SandOrigin': (0, 0, 0, 1), '_SandViewer': (eye[0], 0, eye[2], walls), '_SandNearAt': (T, N, 7, 2), '_SandWideAt': (1 / 32, N, 28 * amount, 10)}); return c
def maps(f):
    s = Sand(); e = feet(f); s.lay(e); wide = Resource(device(), (N, N), 'r32f'); wide.clear()
    run(K + 'CSPrintWide', {'_SandAt': (1 / 32, N, 0, 1), '_SandRect': (-256, -256, 512, 512), '_SandList': (0, len(e), 1, 0)}, {'_SandWears': s.wears, '_SandFeet': e}, {'_SandWideOut': wide}, (64, 64, 1), read=False)
    cells = np.full((256, 256), -1e9, 'f4')      # as SandField.Mark
    for x in e:
        r = math.hypot(x[4], x[5]) + x[3] + .28; a, b, c, d = [int(math.floor(v * 4)) for v in (x[0] - r, x[0] + r, x[2] - r, x[2] + r)]
        for z in range(c, d + 1):
            for q in range(a, b + 1): cells[z & 255, q & 255] = land(x[0], x[2])
    b = (cells.reshape(64, 4, 64, 4) > -1e8).any((1, 3)); near = np.zeros((64, 64), 'f4')
    for z in (-1, 0, 1):
        for x in (-1, 0, 1): near = np.maximum(near, np.roll(b, (z, x), (0, 1)))
    cells = np.concatenate([cells.ravel(), near.ravel().astype('f4')]); tex = textures(); d = device(); return {'_SandNear': s.t[0], '_SandWide': wide, '_SandRaw': s.raw, '_SandWears': d.upload(s.wears), '_SandCells': d.upload(cells.ravel(), stride=4), '_MainTex': tex[0], '_NormalTex': tex[1]}, e
SCREENS = {}      # one for each size: read a picture before the next is drawn
class Seen:
    def __init__(self, s): self.s = s
    def view(self, write): return self.s.srv.value
SHADOWS = ('_MAIN_LIGHT_SHADOWS', '_SHADOWS_SOFT')
def sunlit(q, sun, things, size=2048, half=7.):
    """The sun's shadow map of the ground and the things, as URP lays it. Gives what the shader wants of it."""
    f = -np.array(sun[:3]); r = np.cross([0, 1, 0], f); r /= np.linalg.norm(r); u = np.cross(f, r); vp = np.eye(4); vp[0, :3], vp[1, :3], vp[2, :3], vp[2, 3] = r / half, u / half, -f / 40, .5; cast = vp.copy(); cast[2, 3] -= .025 / 40
    s = Screen(size, size); s.clear(); [s.draw(q.box, m, {'unity_MatrixVP': cast, '_Sunny': sun}, {}, color=False, cull=1) for m in [q.ground] + things]; s.keep(); q.tex['_MainLightShadowmapTexture'] = Seen(s)
    uv = np.eye(4); uv[0, 0], uv[0, 3], uv[1, 1], uv[1, 3] = .5, .5, -.5, .5; return {'_MainLightWorldToShadow': [uv @ vp] * 5, '_MainLightShadowParams': (1, 1, 0, 0), '_MainLightShadowmapSize': (1 / size, 1 / size, size, size)}
class Scene:
    def __init__(self, f, defs=()):
        self.tex, self.feet = maps(f); self.ground = grid(land); self.plainDepth = Pass(source('DepthOnly').replace(ALL, '').replace('Wall(i, depth, n); return 0;', 'depth = i.positionCS.z; return 0;')); self.wall = Pass(source('DepthNormals')); self.plain = Pass(source('Forward', True, defs)); self.sand = Pass(source('Forward', False, defs)); self.box = Pass(BOX)
    def draw(self, shot, w, h, walls=1, thing=None, prints=True, times=1, primed=True, **more):
        eye, look, fov = SHOTS[shot]; eye = (eye[0], eye[1] + land(eye[0], eye[2]), eye[2]); extra = more.pop('extra', {}); c = constants(view(eye, look, fov, w, h), eye, w, h, walls=walls, **more); c.update(extra); s = SCREENS.setdefault((w, h), None) or Screen(w, h); SCREENS[w, h] = s; s.clear(); ms = {}
        if not primed: c['_SandOrigin'] = (0, 0, 0, 0)
        def pre():
            s.draw(self.plainDepth, self.ground, c, self.tex)
            if thing: [s.draw(self.box, m, c, self.tex, color=False) for m in (thing if isinstance(thing, list) else [thing])]
            if prints: ms['walls'] = s.draw(self.wall, self.ground, c, self.tex, times=times)
        eq = (0, 3) if primed else (1, 7)
        if primed: pre(); s.keep(); d = device(); call(d.ctx, 50, s.rtv, (C.c_float * 4)(.35, .45, .62, 1), types=[P, P], ret=None)
        ms['ground'] = s.draw(self.plain, self.ground, c, self.tex, state=eq, times=times)
        if thing: [s.draw(self.box, m, c, self.tex, state=eq) for m in (thing if isinstance(thing, list) else [thing])]
        if prints: ms['prints'] = s.draw(self.sand, self.ground, c, self.tex, state=eq, times=times); self.missing = s.missing
        return s, ms
if __name__ == '__main__':
    p = argparse.ArgumentParser(); p.add_argument('--out', required=True); p.add_argument('--feet', required=True); p.add_argument('--shot', default='eye,close'); p.add_argument('--size', default='960x540'); p.add_argument('--walls', default='1'); p.add_argument('--wet', type=float, default=0); p.add_argument('--foot', type=int, default=-1); p.add_argument('--name', default='')
    a = p.parse_args(); w, h = map(int, a.size.split('x')); q = Scene(a.feet); rows = []
    thing = None
    if a.foot >= 0: x = q.feet[a.foot]; thing = box((x[0], land(x[0], x[2]) + .055, x[2]), (.045, .055, .14), math.atan2(x[4], x[5]))
    for wl in a.walls.split(','): rows.append(np.hstack([tone(q.draw(k, w, h, int(wl), thing, wet=a.wet)[0].read()) for k in a.shot.split(',')]))
    f = os.path.join(a.out, 'pass_%s%s.png' % (os.path.basename(a.feet)[:-4], a.name)); Image.fromarray(np.vstack(rows)).save(f); print(f, 'not given:', q.missing)

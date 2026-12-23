# sky_hlsl.py -- runs our compute kernels outside Unity: fxc cs_5_0 + D3D11 through ctypes, no packages needed. See README.md.
#   from sky_hlsl import run
#   r = run('Shaders/Sky/SkyAtmosphere.compute:Transmittance', constants={'_SkyLutSize': (256, 96, 32, 32)}, outputs={'_Out': (256, 96)})
#   r['_Out'] -> float32 array [y, x, channel] (row 0 = texel y 0), r['_ms'] -> GPU milliseconds
import argparse, ctypes as C, glob, hashlib, json, os, re, subprocess, sys, tempfile, time as clock
import numpy as np

HERE = os.path.dirname(os.path.abspath(__file__))
TG = os.path.normpath(os.path.join(HERE, '..', '..'))
FORBIDDEN = ('sandterrain', 'rock')          # minutes-long compiles
DEFINES = ['SHADER_API_D3D11', 'SHADER_TARGET=45', 'UNITY_COMPILER_HLSL', 'UNITY_VERSION=600020', 'SHADER_STAGE_COMPUTE']
P, U, S = C.c_void_p, C.c_uint32, C.c_char_p

# ---------------------------------------------------------------- compile
def fxc():
    c = [os.environ['FXC']] if os.environ.get('FXC') else sorted(glob.glob(r'C:\Program Files (x86)\Windows Kits\10\bin\10.*\x64\fxc.exe'))
    if not c: raise RuntimeError('fxc.exe not found (Windows 10 SDK); set env FXC')
    return c[-1]

def sources(path, dirs, seen=None):
    """The file and everything it includes, for the cache key."""
    seen = {} if seen is None else seen
    path = os.path.normpath(path)
    if path in seen or not os.path.isfile(path): return seen
    text = open(path, encoding='utf-8-sig').read(); seen[path] = text
    for inc in re.findall(r'^\s*#\s*include(?:_with_pragmas)?\s+"([^"]+)"', text, re.M):
        for d in [os.path.dirname(path)] + dirs: sources(os.path.join(d, inc), dirs, seen)
    return seen

def compile_kernel(path, kernel, defines=()):
    if any(f in os.path.basename(path).lower() for f in FORBIDDEN): raise RuntimeError('SandTerrain and Rock shaders are never compiled here')
    roots = sorted(glob.glob(os.path.join(tempfile.gettempdir(), 'mc_plant_fxc', '*')))[-1:]   # Packages/, made by PlantGates/grass_fxc.py
    dirs = [os.path.dirname(os.path.abspath(path))] + roots
    files = sources(path, dirs)
    if not files: raise FileNotFoundError(path)
    names = DEFINES + list(defines)
    key = hashlib.sha1(repr((kernel, names, sorted(files.items()))).encode()).hexdigest()[:20]
    out = os.path.join(tempfile.gettempdir(), 'mc_sky_cso'); os.makedirs(out, exist_ok=True)
    cso = os.path.join(out, key + '.cso')
    if not os.path.exists(cso):
        tmp = '%s.%d' % (cso, os.getpid())
        r = subprocess.run([fxc(), '/nologo', '/T', 'cs_5_0', '/E', kernel, '/O3'] + sum([['/I', d] for d in dirs], []) + sum([['/D', d] for d in names], [])
                           + ['/Fo', tmp, os.path.abspath(path)], capture_output=True, text=True)
        if r.returncode: raise RuntimeError('fxc failed on %s:%s\n%s' % (path, kernel, '\n'.join(l for l in (r.stdout + r.stderr).splitlines() if 'error' in l)[:4000]))
        os.replace(tmp, cso)
    return open(cso, 'rb').read()

# ---------------------------------------------------------------- COM by vtable index
def call(obj, index, *args, types=None, ret=C.c_long):
    v = C.cast(C.cast(obj, C.POINTER(P))[0], C.POINTER(P))[index]
    types = types or [U if isinstance(a, int) else P for a in args]
    r = C.WINFUNCTYPE(ret, P, *types)(v)(obj, *args)
    if ret is C.c_long and r < 0: raise OSError('D3D call %d failed: 0x%08X%s' % (index, r & 0xffffffff, ' (GPU reset or hang)' if (r & 0xffffffff) in (0x887A0005, 0x887A0006, 0x887A0007) else ''))
    return r
def ref(x): return C.cast(C.pointer(x), P)      # keeps x alive, and is never a plain int (those are passed as UINT)
def release(p):
    if p: call(p, 2, ret=C.c_ulong)
def guid(s):
    import uuid
    return (C.c_byte * 16).from_buffer_copy(uuid.UUID(s).bytes_le)
def struct(*f): return type('St', (C.Structure,), {'_fields_': [(n, t) for n, t in f]})

ShaderBind = struct(('Name', S), ('Type', U), ('BindPoint', U), ('BindCount', U), ('Flags', U), ('Return', U), ('Dimension', U), ('NumSamples', U))
CbDesc = struct(('Name', S), ('Type', U), ('Variables', U), ('Size', U), ('Flags', U))
VarDesc = struct(('Name', S), ('Offset', U), ('Size', U), ('Flags', U), ('Default', P), ('a', U), ('b', U), ('c', U), ('d', U))
TypeDesc = struct(('Class', U), ('Type', U), ('Rows', U), ('Columns', U), ('Elements', U), ('Members', U), ('Offset', U), ('Name', S))
ShDesc = struct(('Version', U), ('Creator', S), ('Flags', U), ('ConstantBuffers', U), ('BoundResources', U), ('rest', U * 64))
Tex2D = struct(*[(n, U) for n in 'Width Height MipLevels ArraySize Format Count Quality Usage Bind Cpu Misc'.split()])
Tex3D = struct(*[(n, U) for n in 'Width Height Depth MipLevels Format Usage Bind Cpu Misc'.split()])
BufDesc = struct(*[(n, U) for n in 'ByteWidth Usage Bind Cpu Misc Stride'.split()])
SubData = struct(('p', P), ('row', U), ('slice', U))
Mapped = SubData
View = struct(('Format', U), ('Dim', U), ('a', U), ('b', U), ('c', U), ('d', U), ('e', U))
Sampler = struct(('Filter', U), ('U', U), ('V', U), ('W', U), ('Bias', C.c_float), ('Aniso', U), ('Cmp', U), ('Border', C.c_float * 4), ('Min', C.c_float), ('Max', C.c_float))
Query = struct(('Query', U), ('Misc', U))
Disjoint = struct(('Frequency', C.c_uint64), ('Disjoint', C.c_int))
# name: (DXGI format, numpy type, channels). r11g11b10f can be written but is read back raw.
FORMATS = {'rgba32f': (2, 'f4', 4), 'rgba32u': (3, 'u4', 4), 'rgba32i': (4, 'i4', 4), 'rgba16f': (10, 'f2', 4), 'rgba16un': (11, 'u2', 4), 'rg32f': (16, 'f4', 2), 'rg32u': (17, 'u4', 2),
           'rg32i': (18, 'i4', 2), 'r11g11b10f': (26, 'u4', 1), 'rgba8un': (28, 'u1', 4), 'rg16f': (34, 'f2', 2), 'rg16un': (35, 'u2', 2), 'r32f': (41, 'f4', 1), 'r32u': (42, 'u4', 1), 'r32i': (43, 'i4', 1),
           'rg8un': (49, 'u1', 2), 'r16f': (54, 'f2', 1), 'r16un': (56, 'u2', 1), 'r8un': (61, 'u1', 1)}

class Resource:
    """A texture or buffer that stays on the GPU; pass it as a texture or an output, read() gives the array. shape: (w,h), (w,h,d) or a buffer's (count,)."""
    def __init__(self, dev, shape, fmt='rgba32f', data=None, stride=0, array=False):
        self.dev, self.shape, self.fmt, self.stride, self.array = dev, tuple(int(x) for x in shape), fmt, stride, array
        self.ptr = P(); self.srv = P(); self.uav = P(); init = None
        if len(self.shape) == 1:
            size = self.shape[0] * stride
            if data is not None: raw = np.ascontiguousarray(data).tobytes(); raw += b'\0' * (size - len(raw)); init = SubData(C.cast(C.c_char_p(raw), P), 0, 0)
            d = BufDesc(size, 0, 0x88, 0, 0x40, stride); self.make = (3, d)
        else:
            dx, ty, ch = FORMATS[fmt]; w, h = self.shape[:2]; self.pixel = np.dtype(ty).itemsize * ch
            if data is not None: raw = np.ascontiguousarray(data.astype(ty)); init = SubData(raw.ctypes.data, w * self.pixel, w * h * self.pixel)
            if len(self.shape) == 3 and not array: self.make = (6, Tex3D(w, h, self.shape[2], 1, dx, 0, 0x88, 0, 0))
            else:
                n = self.shape[2] if len(self.shape) == 3 else 1; self.make = (5, Tex2D(w, h, 1, n, dx, 1, 0, 0, 0x88, 0, 0))
                if init is not None and n > 1: init = (SubData * n)(*[SubData(raw.ctypes.data + i * w * h * self.pixel, w * self.pixel, 0) for i in range(n)])
        call(dev.dev, self.make[0], ref(self.make[1]), ref(init) if init is not None else None, ref(self.ptr), types=[P, P, P])
        if data is None: self.clear()

    def view(self, write):
        v = self.uav if write else self.srv
        if not v:
            if len(self.shape) == 1: d = View(0, 1, 0, self.shape[0]) if write else View(0, 1, 0, self.shape[0])
            else:
                f = FORMATS[self.fmt][0]; n = self.shape[2] if len(self.shape) == 3 else 1
                if n > 1 and not self.array or self.make[0] == 6: d = View(f, 8, 0, 0, n) if write else View(f, 8, 0, 1)
                elif self.array: d = View(f, 5, 0, 0, n) if write else View(f, 5, 0, 1, 0, n)
                else: d = View(f, 4, 0) if write else View(f, 4, 0, 1)
            call(self.dev.dev, 8 if write else 7, self.ptr, ref(d), ref(v), types=[P, P, P])
        return v.value

    def clear(self): call(self.dev.ctx, 52 if len(self.shape) > 1 and FORMATS[self.fmt][1][0] in 'fu' and self.fmt[-1] in 'fn' else 51, self.view(True), (U * 4)(), types=[P, P], ret=None)

    def read(self):
        i, d = self.make; d = type(d).from_buffer_copy(d); d.Usage, d.Bind, d.Cpu, d.Misc = 3, 0, 0x20000, 0
        if i == 3: d.Stride = 0
        st = P(); call(self.dev.dev, i, ref(d), None, ref(st), types=[P, P, P])
        call(self.dev.ctx, 47, st, self.ptr, types=[P, P], ret=None)
        layers = self.shape[2] if self.array else 1; out = []
        for l in range(layers):
            m = Mapped(); call(self.dev.ctx, 14, st, l, 1, 0, ref(m), types=[P, U, U, U, P])
            if i == 3: out = np.frombuffer(C.string_at(m.p, self.shape[0] * self.stride), 'f4').reshape(self.shape[0], -1).copy()
            else:
                w, h = self.shape[:2]; deep = self.shape[2] if i == 6 else 1; _, ty, ch = FORMATS[self.fmt]
                for z in range(deep):
                    rows = np.frombuffer(C.string_at(m.p + z * m.slice, m.row * h), 'u1').reshape(h, m.row)[:, :w * self.pixel]
                    out.append(np.frombuffer(rows.tobytes(), ty).reshape(h, w, ch))
            call(self.dev.ctx, 15, st, l, types=[P, U], ret=None)
        release(st)
        if i == 3: return out
        a = np.stack(out) if len(self.shape) == 3 else out[0]
        if self.fmt.endswith('un'): return a.astype('f4') / np.iinfo(a.dtype).max
        return a.astype('f4') if a.dtype == np.float16 else a.copy()

    def free(self):
        for p in (self.srv, self.uav, self.ptr): release(p); p.value = None

class Kernel:
    def __init__(self, dev, code):
        self.dev = dev; self.ptr = P()
        call(dev.dev, 18, code, len(code), None, ref(self.ptr), types=[S, C.c_size_t, P, P])
        r = P(); g = guid('8d536ca1-0cca-4956-a837-786963755584')
        f = C.WinDLL('d3dcompiler_47.dll').D3DReflect; f.argtypes = [S, C.c_size_t, P, P]; f.restype = C.c_long
        if f(code, len(code), ref(g), ref(r)) < 0: raise OSError('D3DReflect failed')
        d = ShDesc(); call(r, 3, ref(d))
        x, y, z = U(), U(), U(); call(r, 20, ref(x), ref(y), ref(z), ret=U); self.threads = (x.value, y.value, z.value)
        self.binds, self.cbs = [], {}
        for i in range(d.BoundResources):
            b = ShaderBind(); call(r, 6, i, ref(b)); self.binds.append({n: getattr(b, n) for n, _ in b._fields_}); self.binds[-1]['Name'] = b.Name.decode()
        for i in range(d.ConstantBuffers):
            cb = call(r, 4, i, ret=P); c = CbDesc(); call(cb, 0, ref(c))
            if c.Type != 0: continue
            vs = []
            for k in range(c.Variables):
                v = call(cb, 1, k, ret=P); vd = VarDesc(); call(v, 0, ref(vd)); t = call(v, 1, ret=P); td = TypeDesc(); call(t, 0, ref(td))
                vs.append(dict(name=vd.Name.decode(), offset=vd.Offset, size=vd.Size, used=bool(vd.Flags & 2), cls=td.Class, type=td.Type, rows=td.Rows, cols=td.Columns, n=td.Elements))
            self.cbs[c.Name.decode()] = (c.Size, vs)
        release(r)

    def pack(self, name, constants, missing):
        size, vs = self.cbs[name]; raw = bytearray((size + 15) // 16 * 16)
        for v in vs:
            if v['name'] not in constants:
                if v['used']: missing.append(v['name'])
                continue
            a = np.asarray(constants[v['name']]); ty = {3: 'f4', 2: 'i4', 19: 'u4', 1: 'u4'}.get(v['type'], 'f4'); a = a.astype(ty)
            if v['cls'] == 3:                                                   # column_major, as Unity uploads: give M so that mul(M, v) is M @ v
                a = np.swapaxes(a.reshape(max(1, v['n']), v['rows'], v['cols']), 1, 2); a = np.pad(a, ((0, 0), (0, 0), (0, 4 - v['rows']))).reshape(-1)
            elif v['n']:
                a = a.reshape(v['n'], -1); a = np.pad(a, ((0, 0), (0, 4 - a.shape[1]))).reshape(-1)     # every array element starts a register
            else:
                a = np.broadcast_to(a.reshape(-1), (v['cols'],)) if a.size == 1 else a.reshape(-1)
            b = a.astype(ty).tobytes()[:v['size']]; raw[v['offset']:v['offset'] + len(b)] = b
        return bytes(raw)

class Device:
    def __init__(self, adapter='nvidia'):
        """adapter: part of its name (nvidia, amd/radeon), or its number."""
        dxgi, d3d = C.WinDLL('dxgi.dll'), C.WinDLL('d3d11.dll')
        fac = P(); g = guid('770aae78-f26f-4dba-a829-253c83d1b387')
        if dxgi.CreateDXGIFactory1(C.byref(g), C.byref(fac)) < 0: raise OSError('CreateDXGIFactory1')
        self.names, chosen = [], None
        for i in range(16):
            a = P()
            try: call(fac, 12, i, ref(a))
            except OSError: break
            desc = (C.c_byte * 512)(); call(a, 8, ref(desc)); name = bytes(desc)[:256].decode('utf-16le').split('\0')[0]; self.names.append(name)
            if chosen is None and (str(adapter) == str(i) or str(adapter).lower().replace('amd', 'radeon') in name.lower()): chosen = a; self.name = name
        if chosen is None: raise RuntimeError('no adapter "%s" in %s' % (adapter, self.names))
        self.dev, self.ctx = P(), P(); level = U(0xb000)
        f = d3d.D3D11CreateDevice; f.argtypes = [P, U, P, U, P, U, U, P, P, P]; f.restype = C.c_long
        r = f(chosen, 0, None, 0, ref(level), 1, 7, ref(self.dev), None, ref(self.ctx))
        if r < 0: raise OSError('D3D11CreateDevice 0x%08X' % (r & 0xffffffff))
        self.kernels, self.samplers, self.warned = {}, {}, set()
        self.q = [self.query(3), self.query(2), self.query(2), self.query(0)]     # disjoint, start, end, event

    def query(self, kind):
        q = P(); call(self.dev, 24, ref(Query(kind, 0)), ref(q)); return q
    def wait(self, q, out):
        end = clock.time() + 10
        while call(self.ctx, 29, q, ref(out), C.sizeof(out), 0, types=[P, P, U, U]) == 1:
            if clock.time() > end: raise RuntimeError('the GPU did not answer in 10 s')
            clock.sleep(.0002)
        return out

    def sampler(self, name, override=None):
        n = (override or name).lower()
        filt = 0 if 'point' in n else 0x15 if 'trilinear' in n else 0x14
        mode = 1 if 'repeat' in n else 2 if 'mirror' in n else 3                   # Unity's inline names; anything unnamed is linear clamp
        if (filt, mode) not in self.samplers:
            s = P(); d = Sampler(filt, mode, mode, mode, 0, 1, 1, (0, 0, 0, 0), 0, 3e38); call(self.dev, 23, ref(d), ref(s)); self.samplers[filt, mode] = s
        return self.samplers[filt, mode]

    def upload(self, a, dim=4, stride=0, fmt=None):
        """numpy -> Resource. [y,x(,c)] for 2D, [z,y,x(,c)] for 3D and arrays; 3 channels get a fourth."""
        a = np.asarray(a)
        if stride: a = np.ascontiguousarray(a); return Resource(self, (max(1, a.nbytes // stride),), data=a, stride=stride)
        if a.dtype == np.float64: a = a.astype('f4')
        if a.dtype in (np.int64, np.bool_): a = a.astype('i4')
        rank = 3 if dim in (5, 8) else 2
        if a.ndim == rank: a = a[..., None]
        if a.ndim != rank + 1: raise ValueError('expected %d dimensions plus channels, got the shape %s' % (rank, a.shape))
        if a.shape[-1] == 3: a = np.concatenate([a, np.zeros_like(a[..., :1])], -1)
        if not fmt: fmt = {1: 'r', 2: 'rg', 4: 'rgba'}[a.shape[-1]] + {'f4': '32f', 'f2': '16f', 'u4': '32u', 'i4': '32i', 'u1': '8un', 'u2': '16un'}[a.dtype.str[1:]]
        return Resource(self, a.shape[:rank][::-1], fmt, a, array=dim == 5)

    def kernel(self, spec, defines=()):
        path, name = spec.rsplit(':', 1)
        if not os.path.isfile(path): path = os.path.join(TG, path)
        code = compile_kernel(path, name, defines); k = hashlib.sha1(code).digest()
        if k not in self.kernels: self.kernels[k] = Kernel(self, code)
        return self.kernels[k]

    def run(self, kernel, constants={}, textures={}, outputs={}, groups=None, defines=(), samplers={}, repeat=1, tile=None, read=True, strict=False):
        """constants: name -> number, tuple or matrix. textures: name -> array or Resource (structured buffers too).
        outputs: name -> (w,h), (w,h,d), count of a buffer, ((w,h), 'rgba16f'), an array to start from, or a Resource.
        groups: (x,y,z), default covers the first output. tile: (constant, gx, gy): dispatches gx x gy groups at a time and puts the first pixel
        of each tile in that int2/uint2/float2 constant (the kernel must add it to its id). repeat: dispatches for the timing; _ms is the median."""
        k = self.kernel(kernel, defines); srvs, uavs, sams, cbs, own, res, missing = {}, {}, {}, {}, [], {}, []
        try:
            for b in k.binds:
                n, t, slot = b['Name'], b['Type'], b['BindPoint']; stride = b['NumSamples'] if t in (5, 6, 9, 10, 11) else 4 if t in (7, 8) else 0
                if t == 0: cbs[slot] = n
                elif t == 3: sams[slot] = self.sampler(n, samplers.get(n))
                elif t in (2, 5, 7):
                    if n not in textures: missing.append(n); continue
                    v = textures[n]
                    if not isinstance(v, Resource): v = self.upload(v, b['Dimension'], stride); own.append(v)
                    srvs[slot] = v.view(False)
                elif t in (4, 6, 8):
                    if n not in outputs: missing.append(n); continue
                    v = outputs[n]
                    if isinstance(v, np.ndarray): v = self.upload(v, b['Dimension'], stride); own.append(v)
                    elif not isinstance(v, Resource):
                        fmt = None
                        if isinstance(v, tuple) and len(v) == 2 and isinstance(v[1], str): v, fmt = v
                        shape = (v,) if isinstance(v, int) else tuple(v)
                        fmt = fmt or ['r', 'rg', 'rgba', 'rgba'][b['Flags'] >> 2 & 3] + {3: '32i', 4: '32u'}.get(b['Return'], '32f')
                        v = Resource(self, shape, fmt, stride=stride, array=b['Dimension'] == 5); own.append(v)
                    res[n] = v; uavs[slot] = v.view(True)
                else: raise RuntimeError('%s: this kind of resource (%d) is not supported' % (n, t))
            # a buffer of other elements than the shader's struct reads and writes past its end: the driver resets the card
            for b in k.binds:
                v = textures.get(b['Name']) if b['Type'] == 5 else outputs.get(b['Name']) if b['Type'] in (6, 9, 10, 11) else None
                if isinstance(v, Resource) and v.stride != b['NumSamples']: raise RuntimeError('%s: elements of %d bytes, the shader has %d' % (b['Name'], v.stride, b['NumSamples']))
            unknown = [n for n in list(textures) + list(outputs) if n not in [b['Name'] for b in k.binds]]
            if groups is None:
                if not res: raise RuntimeError('the kernel writes nothing that was given in outputs (it writes: %s)' % [b['Name'] for b in k.binds if b['Type'] in (4, 6, 8)])
                s = (next(res[n] for n in outputs if n in res).shape + (1, 1))[:3]; groups = tuple(-(-s[i] // k.threads[i]) for i in range(3))
            groups = (tuple(groups) + (1, 1))[:3]
            tiles = [((0, 0), groups)]
            if tile:
                tiles = [((x * k.threads[0], y * k.threads[1]), (min(tile[1], groups[0] - x), min(tile[2], groups[1] - y), groups[2]))
                         for y in range(0, groups[1], tile[2]) for x in range(0, groups[0], tile[1])]
            ctx = self.ctx; call(ctx, 69, k.ptr, None, 0, types=[P, P, U], ret=None)
            for i, v in uavs.items(): call(ctx, 68, i, 1, ref(P(v)), None, types=[U, U, P, P], ret=None)
            for i, v in srvs.items(): call(ctx, 67, i, 1, ref(P(v)), types=[U, U, P], ret=None)
            for i, v in sams.items(): call(ctx, 70, i, 1, ref(v), types=[U, U, P], ret=None)
            bufs = {}
            for i, n in cbs.items():
                d = BufDesc((k.cbs[n][0] + 15) // 16 * 16, 0, 4, 0, 0, 0); p = P(); call(self.dev, 3, ref(d), None, ref(p), types=[P, P, P]); bufs[i] = p
                call(ctx, 71, i, 1, ref(p), types=[U, U, P], ret=None)
            times, longest = [], 0.0
            for r in range(max(1, repeat)):
                total = 0.0
                for origin, g in tiles:
                    values = dict(constants, **{tile[0]: origin}) if tile else constants; miss = []
                    if r == 0 or tile:
                        for i, n in cbs.items():
                            raw = k.pack(n, values, miss); call(ctx, 48, bufs[i], 0, None, C.c_char_p(raw), 0, 0, types=[P, U, P, S, U, U], ret=None)
                        if r == 0 and origin == (0, 0): missing += miss
                    dis, t0, t1, ev = self.q
                    call(ctx, 27, dis, ret=None); call(ctx, 28, t0, ret=None); call(ctx, 41, *g, ret=None); call(ctx, 28, t1, ret=None); call(ctx, 28, dis, ret=None)
                    call(ctx, 111, ret=None)
                    dj, a, b = self.wait(dis, Disjoint()), self.wait(t0, C.c_uint64()), self.wait(t1, C.c_uint64())
                    ms = (b.value - a.value) / dj.Frequency * 1000 if dj.Frequency and not dj.Disjoint else float('nan')
                    total += ms; longest = max(longest, 0 if ms != ms else ms)
                times.append(total)
                if longest > 700 and repeat > 1: break                              # never insist near the 2 s limit
            call(ctx, 110, ret=None)
            for p in bufs.values(): release(p)
            lost = call(self.dev, 39, ret=C.c_ulong)
            if lost: raise RuntimeError('the GPU device was lost: 0x%08X' % lost)
            for what, names in (('not given, read as 0', missing), ('not used by the kernel', unknown)):
                if names and strict: raise RuntimeError('%s: %s: %s' % (kernel, what, names))
                if names and (kernel, what, tuple(names)) not in self.warned: self.warned.add((kernel, what, tuple(names))); print('sky_hlsl: %s: %s: %s' % (kernel, what, ', '.join(names)), file=sys.stderr)
            if longest > 500: print('sky_hlsl: WARNING: one dispatch took %.0f ms; Windows resets the GPU at 2000 ms. Use tile= or less work.' % longest, file=sys.stderr)
            out = {n: (v.read() if read else v) for n, v in res.items()}
            out.update(_ms=float(np.nanmedian(times)) if not np.isnan(times).all() else float('nan'), _ms_all=times, _longest_ms=longest, _adapter=self.name)
            return out
        finally:
            if read:
                for v in own: v.free()

_devices = {}
def device(adapter='nvidia'):
    if adapter not in _devices: _devices[adapter] = Device(adapter)
    return _devices[adapter]
def run(kernel, constants={}, textures={}, outputs={}, groups=None, adapter='nvidia', **more):
    return device(adapter).run(kernel, constants, textures, outputs, groups, **more)

# ---------------------------------------------------------------- command line
def selftest(adapter):
    """The transmittance table made by selftest.compute with SkyShared.hlsl must be the original's Buffer A; then 3D, arrays, buffers, tiles, matrices."""
    from sky_ref import Sky
    f = os.path.join(HERE, 'selftest.compute'); ok = True
    def check(name, err, limit):
        nonlocal ok; good = bool(err <= limit); ok &= good; print('%-46s %s  error %.2e (limit %.0e)' % (name, 'ok  ' if good else 'FAIL', err, limit))
    sky = Sky(size=(512, 288)); A = sky.render('A')['data'][:96, :256]
    air = dict(_Tile=(0, 0), _SkyAirA=(1.25, 1.5, .82, 1), _SkyAirB=(.12, .13, .10, 1), _SkyLutSize=(256, 96, 32, 32))
    r = run(f + ':Transmittance', air, {}, {'_Out': (256, 96)}, adapter=adapter, repeat=9)
    check('Buffer A through SkyShared.hlsl', np.abs(r['_Out'][..., :3] - A[..., :3]).max(), 1e-5); print('   %s, GPU %.3f ms (rough)' % (r['_adapter'], r['_ms']))
    t = run(f + ':Transmittance', air, {}, {'_Out': (256, 96)}, adapter=adapter, tile=('_Tile', 8, 4)); check('the same in tiles', np.abs(t['_Out'] - r['_Out']).max(), 0)
    q = np.random.default_rng(1).random((5, 6, 7, 4), 'f4'); m = np.arange(16, dtype='f4').reshape(4, 4)
    r = run(f + ':Mixed', dict(_M=m, _List=[(i, i * 2, 0, 0) for i in range(4)], _K=3), {'_Vol': q, '_Img': A, '_Items': np.arange(20, dtype='f4').reshape(5, 4)},
            {'_Half': ((7, 6, 5), 'rgba16f'), '_Result': 5}, groups=(1, 1, 1), adapter=adapter)
    check('3D texture in, half-float 3D out', np.abs(r['_Half'] - q).max(), 5e-4)
    want = np.array([m @ [1, 2, 3, 4], [3, 6, 3, 0], [16, 17, 18, 19], (q[2, 3, 3] + q[2, 3, 4]) / 2, A[10, 20]], 'f4')
    check('matrix, array, int, buffer, linear sampler, 2D', np.abs(r['_Result'] - want).max(), 2e-3)
    return ok

def value(s):
    v = [float(x) for x in s.split(',')]; return v[0] if len(v) == 1 else v
def main():
    p = argparse.ArgumentParser(description='Run one compute kernel outside Unity.')
    p.add_argument('kernel', nargs='?', help='file.compute:Kernel (the path may be relative to Assets/TerrainGen)')
    p.add_argument('--const', action='append', default=[], metavar='NAME=1,2,3'); p.add_argument('--tex', action='append', default=[], metavar='NAME=file.npy')
    p.add_argument('--output', action='append', default=[], metavar='NAME=WxH[xD][:format]'); p.add_argument('--groups', help='x,y,z'); p.add_argument('--define', action='append', default=[])
    p.add_argument('--repeat', type=int, default=1, help='dispatches for the timing'); p.add_argument('--tile', help='constant,groupsX,groupsY')
    p.add_argument('--adapter', default='nvidia', help='nvidia (default) or amd'); p.add_argument('--out', help='prefix: writes <prefix>_<NAME>.npy')
    p.add_argument('--info', action='store_true', help='only list what the kernel binds'); p.add_argument('--selftest', action='store_true')
    a = p.parse_args()
    if a.selftest: sys.exit(0 if selftest(a.adapter) else 1)
    if not a.kernel: p.error('which kernel?')
    if a.info:
        k = device(a.adapter).kernel(a.kernel, a.define); print('threads', k.threads)
        for b in k.binds: print('  %-28s %s slot %d' % (b['Name'], {0: 'cbuffer', 2: 'texture', 3: 'sampler', 4: 'RW texture', 5: 'buffer', 6: 'RW buffer'}.get(b['Type'], b['Type']), b['BindPoint']))
        for n, (size, vs) in k.cbs.items(): print('  %s: %s' % (n, ', '.join(v['name'] for v in vs if v['used'])))
        return
    pair = lambda l: dict(x.split('=', 1) for x in l); outs = {}
    for n, s in pair(a.output).items():
        s, _, fmt = s.partition(':'); s = tuple(int(x) for x in s.split('x')); s = s[0] if len(s) == 1 else s; outs[n] = (s, fmt) if fmt else s
    t = a.tile.split(',') if a.tile else None
    r = run(a.kernel, {n: value(v) for n, v in pair(a.const).items()}, {n: np.load(v) for n, v in pair(a.tex).items()}, outs, [int(x) for x in a.groups.split(',')] if a.groups else None,
            adapter=a.adapter, defines=a.define, repeat=a.repeat, tile=(t[0], int(t[1]), int(t[2])) if t else None)
    for n, v in r.items():
        if n[0] == '_' and n in ('_ms', '_ms_all', '_longest_ms', '_adapter'): continue
        print('%s %s  min %.5g  max %.5g  NaN/inf %d' % (n, v.shape, np.nanmin(v), np.nanmax(v), (~np.isfinite(v)).sum()))
        if a.out: os.makedirs(os.path.dirname(os.path.abspath(a.out)), exist_ok=True); np.save('%s_%s.npy' % (a.out, n.strip('_')), v)
    print('GPU %.3f ms (median of %d, best %.3f), %s' % (r['_ms'], len(r['_ms_all']), min(r['_ms_all']), r['_adapter']))

if __name__ == '__main__': main()

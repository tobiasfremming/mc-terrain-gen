"""The project's own trees (Config/Flora/Prototypes/*Plant_Prototypes.asset, LOD0) for leaf_picture.py: drawn with OpenGL into the camera's picture, its depth and the two cascades
of the sun's shadow map. Meshes are kept in the temp folder after the first reading."""
import os, re, tempfile
import numpy as np, moderngl
from sky_hlsl import TG
LIVE = os.environ.get('MC_TERRAINGEN', TG)

def meshes(species, lod=0):
    """[(vertices n x 10: position, normal, colour, not-glowing), indices] of each variant, colours linear"""
    f = os.path.join(LIVE, 'Config/Flora/Prototypes/%sPlant_Prototypes.asset' % species); keep = os.path.join(tempfile.gettempdir(), 'leafwood_%s_%d_%d.npz' % (species, lod, os.path.getmtime(f)))
    if not os.path.exists(keep):
        found, lods, kind, inl = {}, [], '', False
        for l in open(f):
            if l.startswith('--- !u!'): kind, id = l[7:].split(' ')[0], l.split('&')[1].split()[0]; ch = []; inl = False; continue
            if kind == '43':
                if l.startswith('  m_IndexFormat:'): fmt = int(l.split(':')[1])
                elif l.startswith('  m_IndexBuffer:'): ib = bytes.fromhex(l[16:].strip())
                elif l.startswith('    m_VertexCount:'): nv = int(l.split(':')[1])
                elif l.startswith('      offset:'): of = int(l.split(':')[1])
                elif l.startswith('      dimension:'): ch.append((of, int(l.split(':')[1]) & 15))
                elif l.startswith('    _typelessdata:') and nv:
                    d = np.frombuffer(bytes.fromhex(l[18:].strip()), 'u1').reshape(nv, -1); F = lambda o: d[:, o:o + 12].copy().view('f4').reshape(nv, 3)
                    c = d[:, ch[3][0]:ch[3][0] + 4] / 255. if ch[3][1] else np.ones((nv, 4)); c[:, :3] = np.where(c[:, :3] <= .04045, c[:, :3] / 12.92, ((c[:, :3] + .055) / 1.055) ** 2.4)
                    found[id] = np.hstack([F(ch[0][0]), F(ch[1][0]), c]).astype('f4'), np.frombuffer(ib, 'u4' if fmt else 'u2').astype('u4')
            elif kind == '114':
                if l.startswith('    lods:'): inl = True; lods.append([])
                elif inl and l.startswith('    - {fileID:'): lods[-1].append(re.search(r'fileID: (-?\d+)', l)[1])
                elif l.startswith('    bounds:'): inl = False
        np.savez(keep, **{'%s%d' % (n, i): found[v[min(lod, len(v) - 1)]][k] for i, v in enumerate(lods) for k, n in enumerate('vi')})
    z = np.load(keep); return [(z['v%d' % i], z['i%d' % i]) for i in range(len(z.files) // 2)]

VS = '''#version 330
uniform mat4 M; uniform float sway; in vec3 p, n; in vec4 c; in vec4 at; in float big; out vec3 w, N; out vec4 C; flat out float land;
void main() { float s = sin(at.w), k = cos(at.w); mat3 r = mat3(k, 0, -s, 0, 1, 0, s, 0, k); w = r * p * big + at.xyz; w.xz += sway * .02 * p.y * sin(vec2(.7, 1.1) * p.y + w.zx); N = r * n; C = c; land = big; gl_Position = M * vec4(w, 1); }'''
FS = '''#version 330
uniform sampler2D sm; uniform mat4 S; uniform vec3 to, sun, sky, eye, fwd; in vec3 w, N; in vec4 C; layout(location = 0) out vec4 o; layout(location = 1) out vec4 g;
float lit(vec3 p) { vec3 q = (S * vec4(p, 1)).xyz; if (any(lessThan(q.xy, vec2(0))) || any(greaterThan(q.xy, vec2(1)))) return 1.; float s = 0.; for (int i = -1; i < 2; i++) for (int j = -1; j < 2; j++) s += q.z >= texture(sm, q.xy + vec2(i, j) / 4096.).r - .0004 ? 1. : 0.; return s / 9.; }
void main()
{
    vec3 d = normalize(w - eye), n = normalize(N); if (dot(n, d) > 0.) n = -n; float nl = dot(n, to); bool leaf = C.g > C.r * 1.05;
    float l = lit(w + n * .05 + to * .05), a = leaf ? max(nl, 0.) * .8 + .2 : max(nl, 0.); vec3 c = C.rgb * (sun * a * l + sky * (.6 + .4 * n.y));
    if (leaf) c += C.rgb * vec3(1.5, 1.5, .5) * sun * max(-nl, 0.) * .7 * l;
    o = vec4(c, 1); g = vec4(dot(w - eye, fwd), lit(w), C.a, 1);
}'''
class Wood:
    """trees: [(species, variant, x, y, z, yaw, scale)]; land: heights n x n over (x, z, width)"""
    def __init__(self, trees, land, area, grass=None, sway=0.):
        g = self.gl = moderngl.create_standalone_context(); self.p = g.program(vertex_shader=VS, fragment_shader=FS); self.s = g.program(vertex_shader=VS, fragment_shader='#version 330\nin vec3 w, N; in vec4 C; void main() {}')
        self.p['sway'] = self.s['sway'] = sway; self.parts = []; self.ground = None
        kinds = {}
        for s, v, *at in trees: kinds.setdefault((s, v), []).append(at)
        for (s, v), at in kinds.items(): m = meshes(s); self.add(*m[v % len(m)], np.array(at, 'f4'), True)
        n = len(land); x = area[0] + (np.arange(n) + .5) / n * area[2]; X, Z = np.meshgrid(x, area[1] + (np.arange(n) + .5) / n * area[2]); v = np.zeros((n * n, 10), 'f4'); v[:, 0], v[:, 1], v[:, 2] = X.ravel(), land.ravel(), Z.ravel(); v[:, 4] = 1; v[:, 9] = 2      # 2: the land, coloured by the harness
        a = (np.arange(n - 1)[:, None] * n + np.arange(n - 1)).ravel(); self.add(v, np.stack([a, a + 1, a + n, a + 1, a + n + 1, a + n], 1).ravel().astype('u4'), np.array([[0, 0, 0, 0, 1]], 'f4'), False)
        if grass is not None:
            b = np.zeros((7, 10), 'f4'); b[:, :3] = [(-.011, 0, 0), (.011, 0, 0), (-.009, .16, .02), (.009, .16, .02), (-.005, .30, .07), (.005, .30, .07), (0, .42, .15)]; b[:, 3:6] = (0, .75, -.65); t = b[:, 1:2] / .42; b[:, 6:9] = np.array([.035, .06, .012]) * (.35 + 1.4 * t) + np.array([.05, .035, .0]) * t; b[:, 9] = 1
            self.add(b, np.array([0, 1, 2, 1, 3, 2, 2, 3, 4, 3, 5, 4, 4, 5, 6], 'u4'), grass.astype('f4'), None)
    def add(self, v, i, at, cast):
        g = self.gl; vb, ib, ab = g.buffer(v.tobytes()), g.buffer(i.tobytes()), g.buffer(at.astype('f4').tobytes())
        make = lambda p, names, f: g.vertex_array(p, [(vb, f, *names), (ab, '4f 1f/i', 'at', 'big')], ib)
        full = [x for x in ('p', 'n', 'c')]; have = lambda p: [x for x in full if x in p]; fm = lambda p: ' '.join(('%df' % k if x in p else '%dx4' % k) for x, k in zip(full, (3, 3, 4)))
        self.parts.append((make(self.p, have(self.p), fm(self.p)), make(self.s, have(self.s), fm(self.s)), len(at), cast))
    def depth(self, W, size):
        """W: world -> uv 0..1 and z 0..1, 1 at the light (URP's reversed z). Returns that z, 0 = nothing"""
        g = self.gl; t = g.depth_texture(size); f = g.framebuffer(depth_attachment=t); f.use(); f.viewport = (0, 0, *size); g.enable(moderngl.DEPTH_TEST)
        P = np.array([[2, 0, 0, -1], [0, 2, 0, -1], [0, 0, -2, 1], [0, 0, 0, 1.]]) @ W; f.clear(depth=1.); self.s['M'].write(P.T.astype('f4').tobytes())
        for _, a, n, cast in self.parts:
            if cast is not None: a.render(instances=n)
        return t, f
    def map(self, W, n): t, f = self.depth(W, (n, n)); a = 1 - np.frombuffer(t.read(), 'f4').reshape(n, n); a[a <= 0] = 0; f.release(); t.release(); return a
    def draw(self, size, eye, right, up, fwd, W, to, sun, sky):
        """colour, metres along fwd (inf = nothing) and sunlight; W: the sun's map for the shading, z as in depth(). Row 0 at the bottom, as the harness has it"""
        g = self.gl; t, f = self.depth(W, (4096, 4096)); t.compare_func = ''; t.repeat_x = t.repeat_y = False; t.use(0); ss = 2; w, h = size[0] * ss, size[1] * ss
        c, m, z = g.texture((w, h), 4, dtype='f4'), g.texture((w, h), 4, dtype='f4'), g.depth_renderbuffer((w, h)); b = g.framebuffer([c, m], z); b.use(); b.viewport = (0, 0, w, h); b.clear(0, 0, 0, 0, depth=1.)
        R, U = right / (right @ right), up / (up @ up); near, far = .1, 5000.; V = np.eye(4); V[0, :3], V[1, :3], V[2, :3], V[3, :3] = R, U, (far + near) / (far - near) * fwd, fwd; V[:, 3] = 0; V[:, 3] = -V[:, :3] @ eye; V[2, 3] -= 2 * far * near / (far - near)
        self.p['M'].write(V.T.astype('f4').tobytes()); K = W.copy(); K[2] = -K[2]; K[2, 3] += 1; self.p['S'].write(K.T.astype('f4').tobytes())
        for n, v in (('to', to), ('sun', sun), ('sky', sky), ('eye', eye), ('fwd', fwd)): self.p[n].value = tuple(float(x) for x in v)
        self.p['sm'] = 0
        for a, _, n, cast in self.parts: a.render(instances=n)
        read = lambda t: np.frombuffer(t.read(), 'f4').reshape(h, w, 4).copy(); C, G = read(c), read(m); return C, G

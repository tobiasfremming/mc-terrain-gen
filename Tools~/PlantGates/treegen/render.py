"""python render.py <out.png> <item>...: rendered trees side by side, same light, shadows and textures (moderngl).
item = a mesh_*.bin of Program.cs, or theirs:<folder> (ProcThreeTree's own mesh, wood + foliage). TREE_TEX = folder with
EnglishOak_leaf_albedo.raw / EnglishOak_bark_albedo.raw (1024 RGBA). TREE_CLOSE=1: a close view. The leaf shape, colour and
light are a stand-in for Shrub.shader: use it for shape and density, not for the final look."""
import os, sys, numpy as np, moderngl
from PIL import Image
TEX = os.environ['TREE_TEX']; W, H = 900, 900; wide = .35; close = os.environ.get('TREE_CLOSE') == '1'
rng = np.random.default_rng(1)
def norm(v): return v / np.maximum(np.linalg.norm(v, axis=-1, keepdims=True), 1e-9)
def theirs(d):
    r = []
    for k in ('wood', 'foliage'):
        b = open(os.path.join(d, 'theirs_' + k + '.bin'), 'rb').read(); n, m = np.frombuffer(b, 'u4', 2); o = 8; a = []
        for c in (3, 3, 3, 2): a.append(np.frombuffer(b, 'f4', n * c, o).reshape(n, c)); o += 4 * n * c
        r.append((np.hstack(a).astype('f4'), np.frombuffer(b, 'u4', m, o)))
    return r
def ours(p):
    b = open(p, 'rb').read(); nv, ni, nl = np.frombuffer(b, 'i4', 3); o = 12
    pos = np.frombuffer(b, 'f4', nv * 3, o).reshape(-1, 3); o += nv * 12; nor = np.frombuffer(b, 'f4', nv * 3, o).reshape(-1, 3); o += nv * 12
    uv = np.frombuffer(b, 'f4', nv * 2, o).reshape(-1, 2); o += nv * 8; ix = np.frombuffer(b, 'u4', ni, o); o += ni * 4
    L = np.frombuffer(b, 'f4', nl * 14, o).reshape(-1, 14)
    wood = np.hstack([pos, nor, np.full((nv, 3), .75), uv]).astype('f4')
    B, T, N, C, ln, sh = L[:, :3], L[:, 3:6], L[:, 6:9], L[:, 9:12], L[:, 12:13], L[:, 13:14]
    X = np.cross(N, T); mid = B.mean(0); h1 = rng.random((nl, 1)); tile = rng.integers(0, 4, nl)
    out = norm(.5 * norm(B - mid) + .5 * norm(B + T * ln * .5 - C) + [0, .35, 0]); hue = 1 + (np.array([[.95, .6, .2]]) * (.04 + .55 * h1 * h1)); col = sh * hue * 1.15
    rows = []
    for y in (0, .5, 1):
        for x in (-1, 0, 1):
            p3 = B + T * ln * y + X * ln * wide * x + N * ln * (.06 * abs(x) + .07 * np.sin(np.pi * y) - .09 * y * y)
            rows.append(np.hstack([p3, norm(out + X * x * .4), col, ((tile % 2 + .5 + x * .495) * .5)[:, None], ((tile // 2 + .005 + y * .99) * .5)[:, None]]))
    v = np.stack(rows, 1).reshape(-1, 11).astype('f4'); q = []
    for r in (0, 1):
        for c in (0, 1): i = r * 3 + c; q += [i, i + 1, i + 4, i, i + 4, i + 3]
    side = lambda k: p.replace('mesh_', k + '_') if k == 'parts' else p.replace('mesh_', k + '_').replace('.bin', '.txt')
    r = [(wood, ix), (v, (np.arange(nl)[:, None] * 9 + np.array(q)).astype('u4').ravel())]
    if os.path.exists(side('colour')):   # PlantBook: its own leaf colour, and its flowers and berries as small discs
        c = np.array(open(side('colour')).read().split(), 'f4') ** 2.2; v[:, 6:9] = np.repeat(sh * (.75 + .5 * h1) * 1.15 * c, 9, 0); f = np.fromfile(side('parts'), 'f4').reshape(-1, 11); f[:, 3:6] = norm(f[:, 3:6]); k = 6
        X = norm(np.cross(f[:, 3:6], [.31, .2, .93])); Y = np.cross(f[:, 3:6], X); a = np.arange(k) * 2 * np.pi / k; rim = [f[:, :3] + f[:, 6:7] * (X * np.cos(t) + Y * np.sin(t)) + f[:, 3:6] * f[:, 6:7] * .25 for t in a]; col = f[:, 8:11] ** 2.2
        d = np.stack([np.hstack([x, f[:, 3:6], col, np.zeros((len(f), 2))]) for x in [f[:, :3]] + rim], 1).reshape(-1, 11).astype('f4'); tri = np.array([i for t in range(k) for i in (0, 1 + t, 1 + (t + 1) % k)]); r.append((d, (np.arange(len(f))[:, None] * (k + 1) + tri).astype('u4').ravel()))
    return r
ctx = moderngl.create_standalone_context(); ctx.enable(moderngl.DEPTH_TEST)
def tex(n):
    t = ctx.texture((1024, 1024), 4, open(os.path.join(TEX, n), 'rb').read()); t.build_mipmaps(); t.anisotropy = 8; return t
leaf, bark = tex('EnglishOak_leaf_albedo.raw'), tex('EnglishOak_bark_albedo.raw')
VS = '''#version 330
in vec3 p, n, c; in vec2 t; uniform mat4 M, S; out vec3 N, C, P; out vec4 Q; out vec2 U; void main(){N=n;C=c;U=t;P=p;Q=S*vec4(p,1);gl_Position=M*vec4(p,1);}'''
FS = '''#version 330
in vec3 N, C, P; in vec4 Q; in vec2 U; uniform sampler2D A, D; uniform float L, B; uniform vec3 E; out vec4 o; const vec3 sun=normalize(vec3(.55,.75,.45));
void main(){ vec4 a=texture(A,U); if(L>.5&&L<1.5&&a.a<.35) discard; vec3 k=pow(a.rgb,vec3(2.2)); if(L>.5&&L<1.5&&B>.5) k=vec3(clamp(dot(k,vec3(.3,.6,.1))*9.,.6,1.4)); if(L>1.5&&L<2.5){k=vec3(.62,.66,.63);} if(L>2.5) k=vec3(1); vec3 n=normalize(N);
 vec3 q=Q.xyz/Q.w*.5+.5; float s=0; for(int x=-1;x<2;x++)for(int y=-1;y<2;y++) s+=q.z-.004>texture(D,q.xy+vec2(x,y)/2048.).r?0.:1.; s/=9.;
 float d=L>.5&&L<1.5?clamp((dot(n,sun)+.3)/1.3,0,1):max(dot(n,sun),0); vec3 amb=mix(vec3(.20,.21,.18),vec3(.50,.56,.62),n.y*.5+.5);
 vec3 r=k*C*(d*s*vec3(2.5,2.35,2.05)+amb); if(L>.5&&L<1.5) r+=k*C*vec3(1.1,1.2,.4)*s*.35*clamp(dot(normalize(P-E),sun)*.5+.5,0,1);
 o=vec4(pow(r/(1+r*.35),vec3(1/2.2)),1);}'''
prog = ctx.program(VS, FS)
def look(e, t):
    f = norm(np.array(t, float) - e); s = norm(np.cross(f, [0, 1, 0.001])); u = np.cross(s, f); m = np.eye(4); m[0, :3], m[1, :3], m[2, :3] = s, u, -f; m[:3, 3] = -m[:3, :3] @ e; return m
def shot(item):   # item@Leaf+Bark (or @Both): the textures of another ProcThreeTree species
    global leaf, bark
    global wide
    item, _, skin = item.partition('@'); skin, _, w = skin.partition(':'); wide = float(w or .7) / 2; skin = skin or 'EnglishOak'; leaf, bark = tex(skin.split('+')[0] + '_leaf_albedo.raw'), tex(skin.split('+')[-1] + '_bark_albedo.raw')
    parts = theirs(item[7:]) if item.startswith('theirs:') else ours(item); top = max(p[0][:, 1].max() for p in parts if len(p[0])); k = 10 / top
    parts = [(np.hstack([p[0][:, :3] * k, p[0][:, 3:]]).astype('f4'), p[1]) for p in parts]
    g = np.array([[x * 40, 0, z * 40, 0, 1, 0, 1, 1, 1, 0, 0] for x, z in ((-1, -1), (1, -1), (1, 1), (-1, 1))], 'f4'); own = len(parts) > 2; prog['B'] = float(own); parts.insert(2, (g, np.array([0, 1, 2, 0, 2, 3], 'u4'))); parts = [p for p in parts if len(p[1])]
    e = np.array([4., 4.5, 9.]) if close else np.array([3., 5.5, 23.]); t = [0, 5.5, 0] if close else [0, 5, 0]; f = 1 / np.tan(np.radians(16)); n, fa = 1, 100.
    if close: f = 1 / np.tan(np.radians(20))
    Pm = np.array([[f, 0, 0, 0], [0, f, 0, 0], [0, 0, -(fa + n) / (fa - n), -2 * fa * n / (fa - n)], [0, 0, -1, 0]]); M = Pm @ look(e, t)
    sun = norm(np.array([.55, .75, .45])); O = np.diag([1 / 11, 1 / 11, -1 / 30, 1.]); Sm = O @ look(sun * 30 + [0, 4, 0], [0, 4, 0]); Sm[2, 3] -= 1
    va = [ctx.vertex_array(prog, [(ctx.buffer(p[0].tobytes()), '3f 3f 3f 2f', 'p', 'n', 'c', 't')], ctx.buffer(p[1].tobytes())) for p in parts]
    D = ctx.depth_texture((2048, 2048)); D.compare_func = ''; D.repeat_x = D.repeat_y = False; dummy = ctx.depth_texture((4, 4)); dummy.compare_func = ''
    sf = ctx.framebuffer([ctx.texture((2048, 2048), 4)], D); prog['A'] = 0; prog['D'] = 1; prog['S'].write(Sm.T.astype('f4').tobytes()); prog['E'] = tuple(e)
    def draw(m):
        prog['M'].write(m.T.astype('f4').tobytes())
        for i, v in enumerate(va): (bark if i == 0 else leaf).use(0); prog['L'] = float(i); v.render()
    sf.use(); sf.clear(); dummy.use(1); draw(Sm); ms = ctx.framebuffer([ctx.renderbuffer((W, H), 4, 8)], ctx.depth_renderbuffer((W, H), 8)); ms.use(); ms.clear(.86, .89, .88, 1); D.use(1); draw(M)
    r = ctx.simple_framebuffer((W, H)); ctx.copy_framebuffer(r, ms); return Image.frombytes('RGB', (W, H), r.read()).transpose(Image.FLIP_TOP_BOTTOM)
im = [shot(i) for i in sys.argv[2:]]; out = Image.new('RGB', (W * len(im), H)); [out.paste(x, (i * W, 0)) for i, x in enumerate(im)]; out.save(sys.argv[1])

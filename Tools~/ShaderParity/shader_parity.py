#!/usr/bin/env python3
"""Depth-priming parity check, offline (FXC only, no Unity Editor).

With depth priming (PC_Renderer m_DepthPrimingMode Auto) URP draws every opaque object first in the DepthNormals
prepass, then runs the opaque passes (UniversalForward and SRPDefaultUnlit) with ZWrite Off and ZTest Equal. So, for
every opaque shader:
  * the Forward pass must produce the SAME clip-space position as DepthNormals (and DepthOnly), bit for bit, or the
    surface speckles with holes;
  * a Forward discard/clip must be reproduced in DepthNormals/DepthOnly with the same inputs, or the prepass writes a
    depth the Forward pass then discards: a hole;
  * an extra SRPDefaultUnlit pass (an inverted-hull outline) vanishes, and a shader without a DepthNormals pass
    disappears.

What it does: compiles each listed shader's passes with fxc (ps/vs_5_0, /O3 /Gec, the D3D11 path) against the URP 17
ShaderLibrary in Library/PackageCache, then evaluates the DXBC symbolically:
  position  the SV_Position expression DAG of each pass' vertex shader (inputs named by semantic, cbuffer reads by
            variable, commutative operands sorted). IDENTICAL means the same operations on the same inputs.
  clip      every discard of the pixel shader as (path conditions, condition), with each pixel-shader input replaced by
            (interpolation mode, the vertex shader's expression for that output): the whole VS -> PS chain, whatever
            the interpolator packing. SV_Position.xy in the PS (dithers) is the rasterised position itself.
  precise   the share of the position DAG's instructions FXC marked [precise] (the guard against the driver
            reassociating differently per pass).
ShadowCaster positions differ by design (light view, bias); for it only the clip is compared, against the expected
relation (`sc` below: "same", or "none" for the creatures' shadow-only cloak).

Normalisations (as possym.py in the 2026-12-19 analysis): unity_ObjectToWorld's row 3 and the instanced PerDraw rows'
w are taken as (0, 0, 0, 1), which is what Unity uploads; x*0 -> 0, x*1 -> x, x+0 -> x.

Usage:
  python shader_parity.py                 all shaders, writes a table (and --json)
  python shader_parity.py Grass Creature  only these
  python shader_parity.py --root <dir>    another project checkout (e.g. a `git archive` of HEAD, for deltas)
  python shader_parity.py --list          the shader list
Exit code 1 when any check fails. Needs the Windows 10 SDK's fxc.exe (env FXC overrides the search).
"""
import argparse, concurrent.futures as cf, json, os, re, shutil, subprocess, sys, tempfile, time
from pathlib import Path

HERE = Path(__file__).resolve().parent
DEFAULT_ROOT = HERE.parents[3]          # <project>/Assets/TerrainGen/Tools~/ShaderParity

# Keywords of a lit game frame (the Forward pass gets those it declares).
LIT = ['_MAIN_LIGHT_SHADOWS_CASCADE', '_SHADOWS_SOFT', 'FOG_LINEAR', '_CLUSTER_LIGHT_LOOP']
TG = 'Assets/TerrainGen/'
# name, path, variants (keyword lists applied to every pass that declares them), sc = expected ShadowCaster clip,
# psdefs = extra keywords for the Forward pixel shader only (compile weight; the clip and position do not depend on them)
SHADERS = [
    dict(name='SandTerrain', path=TG + 'Shaders/SandTerrain.shader', variants=[[], ['MC_TERRAIN_PULLED']], psdefs=['MC_STYLE_SAND']),
    dict(name='CaveCrystal', path=TG + 'Shaders/CaveCrystal.shader', variants=[[]]),
    dict(name='Plant', path=TG + 'Shaders/Plant.shader', variants=[['INSTANCING_ON'], ['PROCEDURAL_INSTANCING_ON']]),
    dict(name='PlantImpostor', path=TG + 'Shaders/PlantImpostor.shader',
         variants=[['INSTANCING_ON'], ['PROCEDURAL_INSTANCING_ON']]),
    dict(name='Rock', path=TG + 'Shaders/Rocks/Rock.shader', variants=[['INSTANCING_ON'], ['PROCEDURAL_INSTANCING_ON']]),
    dict(name='Grass', path=TG + 'Shaders/Grass.shader', variants=[[], ['_GRASS_STRAW'], ['_GRASS_FLOWER']]),
    # _SHRUB_PART (berries and flowers, bramble plan 2026-12-22 Task 3): a berry is a card ray-cast per pixel with its own
    # SV_Depth (compared Forward vs the prepass and MotionVectors, like the position; allowed only in the depth_variants),
    # its shadow card turns to the light: own clip ('own'). _SHRUB_CORE (the volume core, shrub shell-core plan
    # 2026-12-22): no SV_Depth; its ShadowCaster cuts the leafy outline as seen from the light ('own').
    # _SHRUB_CUT (Task 7f fix round 2, cut tree bark): the bridge clip (ShrubCutClip) is the same discard in every pass.
    dict(name='Shrub', path=TG + 'Shaders/Shrub.shader',
         variants=[[], ['_SHRUB_LEAF'], ['_SHRUB_INSTANCED'], ['_SHRUB_LEAF', '_SHRUB_INSTANCED'], ['_SHRUB_TUBE'],
                   ['_SHRUB_PART'], ['_SHRUB_PART', '_SHRUB_INSTANCED'], ['_SHRUB_CORE'], ['_SHRUB_CORE', '_SHRUB_INSTANCED'],
                   ['_SHRUB_DRYWOOD'], ['_SHRUB_DRYWOOD', '_SHRUB_INSTANCED'], ['_SHRUB_DRYWOOD', '_SHRUB_INSTANCED', '_SHRUB_CUT'],
                   ['_SHRUB_TREELEAF'], ['_SHRUB_TREELEAF', '_SHRUB_INSTANCED']],
         sc_variants={'_SHRUB_PART': 'own', '_SHRUB_CORE': 'own'}, depth_variants={'_SHRUB_PART'}),
    dict(name='WindParticle', path=TG + 'Shaders/WindParticle.shader', variants=[[]]),
    dict(name='Creature', path=TG + 'Shaders/Creature.shader', variants=[[], ['_CREATURE_FOUR_BONES']], sc='none'),
    dict(name='CreatureOctopus', path=TG + 'Shaders/CreatureOctopus.shader', variants=[[]], sc='none'),
    dict(name='CreatureFurShell', path=TG + 'Resources/CreatureFur/CreatureFurShell.shader', variants=[[]]),
    dict(name='CreatureFurStrands', path=TG + 'Resources/CreatureFur/CreatureFurStrands.shader', variants=[[]]),
    dict(name='VideoLizardCreature', path='Assets/VideoLizard/Shaders/VideoLizardCreature.shader',
         variants=[[], ['_CREATURE_FOUR_BONES']], sc='none'),
    dict(name='VideoLizardToon', path='Assets/VideoLizard/Shaders/VideoLizardToon.shader',
         variants=[[], ['_CREATURE_FOUR_BONES']]),
    dict(name='VideoLizardToonLegs', path='Assets/VideoLizard/Shaders/VideoLizardToonLegs.shader', variants=[[]]),
]
# SV_Depth written by a pass: only in a spec's depth_variants (a keyword list; e.g. Shrub's ray-cast berries), and then
# the same expression in Forward, the prepass (DepthNormals, DepthOnly) and MotionVectors (which depth-tests against
# the primed depth), with at least this share of the depth DAG's instructions [precise] (VS and PS together).
DEPTH_PRECISE_MIN = 0.9
# LightModes the opaque DrawObjectsPass draws (and so primes to ZTest Equal)
OPAQUE_MODES = ('UniversalForward', 'UniversalForwardOnly', 'SRPDefaultUnlit')


# ----------------------------------------------------------------------------------------------------------- setup

def find_fxc():
    if os.environ.get('FXC'):
        return os.environ['FXC']
    base = Path(r'C:\Program Files (x86)\Windows Kits\10\bin')
    cands = sorted(base.glob('10.*/x64/fxc.exe'), key=lambda p: [int(x) for x in p.parts[-3].split('.')])
    if not cands:
        sys.exit('fxc.exe not found (set FXC)')
    return str(cands[-1])


def unity_cgincludes(root):
    """The Editor's CGIncludes (UnityIndirect.cginc), of the project's own Unity version; env UNITY_CGINCLUDES overrides."""
    if os.environ.get('UNITY_CGINCLUDES'):
        return os.environ['UNITY_CGINCLUDES']
    ver = re.search(r'm_EditorVersion:\s*(\S+)', (Path(root) / 'ProjectSettings' / 'ProjectVersion.txt').read_text())
    return r'C:\Program Files\Unity\Hub\Editor\%s\Editor\Data\CGIncludes' % ver.group(1)


def include_root(root):
    """Packages/<name>/... copied from Library/PackageCache/<name>@hash (shader sources only), with the one fix FXC
    needs: `#define PopMarker()` (an empty macro parameter list, which Unity's preprocessor accepts)."""
    cache = Path(root) / 'Library' / 'PackageCache'
    pkgs = sorted(p for p in cache.glob('com.unity.render*@*') if p.is_dir())
    if not pkgs:
        sys.exit('no URP packages under %s' % cache)
    key = '_'.join(p.name for p in pkgs)
    out = Path(tempfile.gettempdir()) / 'mc_shader_parity' / ('inc_' + str(abs(hash(key)) % 10**10))
    stamp = out / 'stamp.txt'
    if stamp.exists() and stamp.read_text() == key:
        return out
    if out.exists():
        shutil.rmtree(out)
    for p in pkgs:
        name = p.name.split('@')[0]
        for f in p.rglob('*'):
            if f.suffix.lower() in ('.hlsl', '.cginc', '.h', '.hlslinc') and f.is_file():
                d = out / 'Packages' / name / f.relative_to(p)
                d.parent.mkdir(parents=True, exist_ok=True)
                shutil.copyfile(f, d)
    common = out / 'Packages' / 'com.unity.render-pipelines.core' / 'ShaderLibrary' / 'Common.hlsl'
    if common.exists():
        common.write_text(common.read_text(encoding='utf-8').replace('#define PopMarker()', '#define PopMarker(_x)'),
                          encoding='utf-8')
    stamp.write_text(key)
    return out


# ------------------------------------------------------------------------------------------------- shader parsing

def strip_comments(s):
    s = re.sub(r'/\*.*?\*/', lambda m: re.sub(r'[^\n]', ' ', m.group(0)), s, flags=re.S)
    return re.sub(r'//[^\n]*', '', s)


def balanced(src, i):
    """src[i] == '{': returns the index just past the matching brace."""
    d = 0
    for j in range(i, len(src)):
        if src[j] == '{': d += 1
        elif src[j] == '}':
            d -= 1
            if d == 0: return j + 1
    raise ValueError('unbalanced braces')


def parse_shader(path):
    raw = Path(path).read_text(encoding='utf-8')
    src = strip_comments(raw)
    # HLSL blocks are opaque to the brace walk
    blocks = []
    def hide(m):
        blocks.append(m.group(2)); return '%s@@%d@@ENDHLSL' % (m.group(1), len(blocks) - 1)
    s = re.sub(r'(HLSLINCLUDE|HLSLPROGRAM)(.*?)ENDHLSL', hide, src, flags=re.S)
    m = re.search(r'SubShader\s*\{', s)
    if not m: raise ValueError('no SubShader')
    sub_start = m.end() - 1
    sub = s[sub_start:balanced(s, sub_start)]
    before = s[:sub_start]
    inc = ''.join(blocks[int(k)] for k in re.findall(r'HLSLINCLUDE@@(\d+)@@ENDHLSL', before))
    inc += ''.join(blocks[int(k)] for k in re.findall(r'HLSLINCLUDE@@(\d+)@@ENDHLSL', re.sub(r'Pass\s*\{.*', '', sub, flags=re.S)))
    tags = dict(re.findall(r'"(\w+)"\s*=\s*"([^"]*)"', (re.search(r'Tags\s*\{([^}]*)\}', sub) or [None, ''])[1] or ''))
    head = re.sub(r'Pass\s*\{.*', '', sub, flags=re.S)
    sub_cull = (re.search(r'\bCull\s+(\w+)', head) or [None, 'Back'])[1]
    passes = []
    for pm in re.finditer(r'\bPass\s*\{', sub):
        st = pm.end() - 1
        body = sub[st:balanced(sub, st)]
        name = (re.search(r'Name\s+"([^"]+)"', body) or [None, '?'])[1]
        ptags = dict(re.findall(r'"(\w+)"\s*=\s*"([^"]*)"', (re.search(r'Tags\s*\{([^}]*)\}', body) or [None, ''])[1] or ''))
        prog = ''.join(blocks[int(k)] for k in re.findall(r'HLSLPROGRAM@@(\d+)@@ENDHLSL', body))
        state = re.sub(r'HLSLPROGRAM@@\d+@@ENDHLSL', '', body)
        cull = (re.search(r'\bCull\s+(\w+)', state) or [None, sub_cull])[1]
        ztest = (re.search(r'\bZTest\s+(\w+)', state) or [None, 'LEqual'])[1]
        zwrite = (re.search(r'\bZWrite\s+(\w+)', state) or [None, 'On'])[1]
        prag = re.findall(r'#pragma\s+(.*)', inc + prog)
        vs = next((p.split()[1] for p in prag if p.split()[0] == 'vertex'), None)
        ps = next((p.split()[1] for p in prag if p.split()[0] == 'fragment'), None)
        kws, vkws, dyn, proc = set(), set(), set(), None
        for p in prag:
            t = p.split()
            if t[0].startswith(('multi_compile', 'shader_feature')):
                if t[0] == 'multi_compile_instancing': kws |= {'INSTANCING_ON', 'PROCEDURAL_INSTANCING_ON'}; continue
                if t[0] == 'multi_compile_fog': kws |= {'FOG_LINEAR', 'FOG_EXP', 'FOG_EXP2'}; continue
                kws |= {k for k in t[1:] if k != '_'}
                if t[0].endswith('_vertex'): vkws |= {k for k in t[1:] if k != '_'}
            elif t[0].startswith('dynamic_branch'):
                dyn |= {k for k in t[1:] if k != '_'}
            elif t[0] == 'instancing_options':
                for o in t[1:]:
                    if o.startswith('procedural:'): proc = o.split(':', 1)[1]
        if 'PROCEDURAL_INSTANCING_ON' in kws and not proc:
            kws.discard('PROCEDURAL_INSTANCING_ON')
        text = '\n'.join(l for l in (inc + '\n' + prog).split('\n') if not l.strip().startswith('#pragma'))
        passes.append(dict(name=name, lightmode=ptags.get('LightMode', 'SRPDefaultUnlit'), vs=vs, ps=ps, kws=kws, vkws=vkws,
                           dyn=dyn, proc=proc, cull=cull, ztest=ztest, zwrite=zwrite, text=text))
    return dict(tags=tags, passes=passes)


def defines_for(p, keywords, stage):
    d = ['SHADER_API_D3D11', 'SHADER_TARGET=45', 'UNITY_COMPILER_HLSL', 'UNITY_VERSION=600020',
         'SHADER_STAGE_FRAGMENT' if stage == 'ps' else 'SHADER_STAGE_VERTEX']
    for k in keywords:
        if k in p['kws'] and not (stage == 'ps' and k in p['vkws']): d.append(k)
    for k in sorted(p['dyn']):   # dynamic_branch: every keyword of the set is a declared uniform bool; constants here
        d += [k + '_KEYWORD_DECLARED', '%s=%d' % (k, 1 if k in keywords else 0)]
    if p['proc']: d.append('UNITY_INSTANCING_PROCEDURAL_FUNC=' + p['proc'])
    return d


def compile_stage(fxc, inc, cginc, root, shader_path, p, stage, defs, work, tag):
    entry = p['vs'] if stage == 'vs' else p['ps']
    hdr = ''.join('#define %s %s\n' % tuple((x.split('=', 1) + ['1'])[:2]) for x in defs)
    src = work / (tag + '.hlsl')
    src.write_text(hdr + p['text'], encoding='utf-8')
    asm = work / (tag + '.asm')
    args = [fxc, '/nologo', '/T', stage + '_5_0', '/E', entry, '/O3', '/Gec', '/I', str(inc), '/I', str(root),
            '/I', str(Path(shader_path).parent), '/I', str(cginc), '/Fc', str(asm), '/Fo', str(work / (tag + '.bin')), str(src)]
    t = time.time()
    r = subprocess.run(args, capture_output=True, text=True)
    if r.returncode != 0:
        errs = [l for l in (r.stdout + r.stderr).split('\n') if 'error' in l][:4]
        return dict(ok=False, err='\n'.join(errs) or (r.stdout + r.stderr)[-400:], secs=time.time() - t)
    a = asm.read_text()
    m = re.search(r'// Approximately (\d+) instruction slots used', a)
    return dict(ok=True, asm=str(asm), slots=int(m.group(1)) if m else -1, secs=time.time() - t,
                temps=int((re.search(r'dcl_temps (\d+)', a) or [0, 0])[1]))


# -------------------------------------------------------------------------------------------- symbolic evaluation

NODES = {}
def N(*t):
    if t not in NODES: NODES[t] = len(NODES)
    return NODES[t]
REV = {}
def rev(n):
    if len(REV) != len(NODES): REV.update({v: k for k, v in NODES.items()})
    return REV[n]
def const(v): return N('const', float(v))
ZERO, ONE = const(0.0), const(1.0)
COMM = {'add', 'mul', 'min', 'max', 'and', 'or', 'xor', 'iadd', 'imul', 'umul', 'umax', 'umin', 'imax', 'imin',
        'eq', 'ne', 'ieq', 'ine'}


def op(name, *a):
    a = list(a)
    if name in COMM: a = sorted(a)
    if name == 'mul':
        if ZERO in a: return ZERO
        if a[0] == ONE: return a[1]
        if a[1] == ONE: return a[0]
    if name == 'add':
        if a[0] == ZERO: return a[1]
        if a[1] == ZERO: return a[0]
    if name == 'mad':
        m = op('mul', a[0], a[1])
        if m == ZERO: return a[2]
        if a[2] == ZERO: return m
        if ONE in (a[0], a[1]): return op('add', m, a[2])
        x, y = sorted(a[:2])
        return N('mad', x, y, a[2])
    if name == 'neg' and a[0] == ZERO: return ZERO
    return N(name, *a)


def split_ops(rest):
    out, depth, cur = [], 0, ''
    for ch in rest:
        if ch in '[(': depth += 1
        if ch in '])': depth -= 1
        if ch == ',' and depth == 0: out.append(cur.strip()); cur = ''
        else: cur += ch
    if cur.strip(): out.append(cur.strip())
    return out


def parse_instr(s):
    """'mad_sat [precise(xy)] r0.xy, ...' -> ('mad_sat', precise mask or '', [operands])"""
    m = re.match(r'(\w+)', s)
    opn, rest, prec = m.group(1), s[m.end():], ''
    while True:
        rest = rest.lstrip()
        if rest.startswith('[precise'):
            j = rest.index(']')
            pm = re.match(r'\[precise(?:\(([xyzw]+)\))?\]', rest[:j + 1])
            prec = pm.group(1) or 'xyzw'
            rest = rest[j + 1:]
        elif rest.startswith('('):
            d = 0
            for j, ch in enumerate(rest):
                if ch == '(': d += 1
                elif ch == ')':
                    d -= 1
                    if d == 0: break
            rest = rest[j + 1:]
        else:
            break
    rest = re.sub(r'\{[^}]*\}', '', rest)  # {min16f} etc.
    return opn, prec, split_ops(rest)


def literal(c, pol):
    """(condition, polarity) with complementary comparisons folded: ne(a,b) is exactly NOT eq(a,b) (NaN included),
    ine NOT ieq, a bitwise not of a mask flips it."""
    t = rev(c)
    if t[0] in ('ne', 'ine'): return (N({'ne': 'eq', 'ine': 'ieq'}[t[0]], *t[1:]), not pol)
    if t[0] == 'not': return literal(t[1], not pol)
    return (c, pol)


class Unsupported(Exception):
    pass


class Machine:
    def __init__(self, path, link=None):
        L = open(path).read().split('\n')
        self.link = link            # VS outputs {(sem, idx, offset): node} for a pixel shader
        self.layout, self.cbslot, self.tslot, self.sslot = {}, {}, {}, {}
        cur = None
        for l in L:
            m = re.match(r'// cbuffer (\S+)', l)
            if m: cur = m.group(1); self.layout[cur] = {}; continue
            m = re.match(r'//\s+\w[\w\s]*?\s+(\w+)(\[\d+\])?;\s*// Offset:\s+(\d+) Size:\s+(\d+)', l)
            if m and cur:
                off, size = int(m.group(3)), int(m.group(4))
                for r in range(off // 16, (off + size + 15) // 16):
                    self.layout[cur].setdefault(r, (m.group(1), r - off // 16))
            m = re.match(r'//\s+(\S+)\s+cbuffer\s+NA\s+NA\s+cb(\d+)', l)
            if m: self.cbslot[int(m.group(2))] = m.group(1)
            m = re.match(r'//\s+(\S+)\s+(?:texture|byte|struct)\s+.*?\bt(\d+)\s', l)
            if m: self.tslot[int(m.group(2))] = m.group(1)
            m = re.match(r'//\s+(\S+)\s+sampler\s+.*?\bs(\d+)\s', l)
            if m: self.sslot[int(m.group(2))] = m.group(1)
        self.insig, self.outsig, sec = {}, [], None
        for l in L:
            if l.startswith('// Input signature'): sec = 'in'; continue
            if l.startswith('// Output signature'): sec = 'out'; continue
            if not l.startswith('//'): sec = None
            m = re.match(r'//\s+(\w+)\s+(\d+)\s+([xyzw]+)\s+(\d+)\s+(\w+)\s+(\w+)', l)
            if m and sec:
                e = (m.group(1).upper(), int(m.group(2)), m.group(3), int(m.group(4)), m.group(5))
                if sec == 'in':
                    for c in e[2]: self.insig[('v%d' % e[3], c)] = (e[0], e[1], e[2].index(c), e[4])
                else:
                    self.outsig.append(e)
        self.mode = {}
        self.body = []
        self.depth_out = False
        for l in L:
            s = l.strip()
            if not s or s.startswith('//'): continue
            m = re.match(r'dcl_input_ps(?:_siv|_sgv)?\s+(.*?)\s*(v\d+)\.([xyzw]+)', s)
            if m:
                for c in m.group(3): self.mode[(m.group(2), c)] = m.group(1)
            if s.startswith('dcl_output') and 'oDepth' in s: self.depth_out = True
            if s.startswith(('dcl_', 'vs_', 'ps_')) or not re.match(r'[a-z]', s): continue   # also icb data rows
            self.body.append(s)
        self.regs, self.precise = {}, set()
        self.kills, self.rets = [], []
        self.unsupported = None

    def cbname(self, slot, row):
        nm = self.layout.get(self.cbslot.get(slot, ''), {}).get(row)
        return nm if nm else (self.cbslot.get(slot, 'cb%d' % slot), row)   # by cbuffer name: slots differ per pass

    def input(self, reg, c):
        sig = self.insig.get((reg, c))
        if sig is None: return N('in', reg, c)
        sem, idx, off, sysv = sig
        if self.link is None:
            return N('in', sem, idx, off)
        if sem == 'SV_POSITION': return N('svpos', off)
        if sem.startswith('SV_'): return N('sys', sem, off)
        v = self.link.get((sem, idx, off))
        if v is None: return N('unlinked', sem, idx, off)
        return N('interp', self.mode.get((reg, c), '?'), v)

    def src(self, o):
        neg = o.startswith('-'); o = o.lstrip('-')
        ab = o.startswith('|'); o = o.strip('|')
        m = re.match(r'l\(([^)]*)\)', o)
        if m:
            vals = [v.strip() for v in m.group(1).split(',')]
            vals = [const(float(v)) if re.match(r'^[-+]?[0-9.]+(e[-+]?\d+)?$', v) else N('lit', v) for v in vals]
            while len(vals) < 4: vals.append(vals[-1])
            res = vals
        else:
            m = re.match(r'(.+?)(?:\.([xyzw]+))?$', o)
            reg, sw = m.group(1), m.group(2) or 'xyzw'
            sw = (sw + sw[-1] * 4)[:4]
            mc = re.match(r'cb(\d+)\[(\d+)\]$', reg)
            mi = re.match(r'(cb\d+|icb|x\d+)\[(.+)\]$', reg)
            if mc:
                nm = self.cbname(int(mc.group(1)), int(mc.group(2)))
                res = []
                for c in sw:
                    if nm[0] == 'unity_ObjectToWorld' and c == 'w': res.append(ONE if nm[1] == 3 else ZERO)
                    else: res.append(N('cb', nm[0], nm[1], c))
            elif mi:
                base = mi.group(1)
                mm = re.match(r'(r\d+\.[xyzw])\s*(?:\+\s*(\d+))?$', mi.group(2).strip())
                if mm:
                    idx = self.src(mm.group(1))[0]; k = int(mm.group(2) or 0)
                else:
                    idx = N('lit', mi.group(2)); k = 0
                if base.startswith('cb'):
                    cbn = self.cbslot.get(int(base[2:]), base)
                    nm = self.cbname(int(base[2:]), k)     # the array's base by variable, not by register
                    res = []
                    for c in sw:
                        if 'PerDraw0' in cbn and k % 8 < 4 and c == 'w': res.append(ONE if k % 8 == 3 else ZERO)
                        else: res.append(N('cbdyn', nm[0], idx, nm[1], c))
                elif base == 'icb':
                    res = [N('icb', idx, k, c) for c in sw]
                else:
                    res = [self.regs.get((base, ('idx', idx, k), c), N('xmem', base, idx, k, c)) for c in sw]
            elif re.match(r'^v\d+$', reg):
                res = [self.input(reg, c) for c in sw]
            elif re.match(r'^t\d+$', reg):
                res = [N('res', self.tslot.get(int(reg[1:]), reg), c) for c in sw]
            elif re.match(r'^s\d+$', reg):
                res = [N('smp', self.sslot.get(int(reg[1:]), reg))] * 4
            elif reg in ('vCoverage', 'vPrim', 'vInstanceID', 'vVertexID'):
                res = [N('sys', reg, c) for c in sw]
            else:
                res = [self.regs.get((reg, c), N('undef', reg, c)) for c in sw]
        if ab: res = [op('abs', x) for x in res]
        if neg: res = [op('neg', x) for x in res]
        return res

    def write(self, d, f, prec=''):
        if d == 'null': return
        m = re.match(r'(.+?)(?:\.([xyzw]+))?$', d)
        reg, mask = m.group(1), m.group(2) or 'xyzw'
        mx = re.match(r'(x\d+)\[(.+)\]$', reg)
        for c in mask:
            v = f('xyzw'.index(c))
            if c in prec: self.precise.add(v)
            if mx:
                mm = re.match(r'(r\d+\.[xyzw])\s*(?:\+\s*(\d+))?$', mx.group(2).strip())
                idx = self.src(mm.group(1))[0] if mm else N('lit', mx.group(2))
                self.regs[(mx.group(1), ('idx', idx, int(mm.group(2) or 0) if mm else 0), c)] = v
            else:
                self.regs[(reg, c)] = v

    def pathnode(self, stack):
        return N('path', tuple((fr['cond'], fr['pol']) for fr in stack))

    def run(self):
        stack, loopdepth, loopstart = [], 0, None
        dead = False
        for idx, s in enumerate(self.body):
            opn, prec, ops = parse_instr(s)
            base = opn[:-4] if opn.endswith('_sat') else opn
            sat = opn.endswith('_sat')
            fin = (lambda x: op('sat', x)) if sat else (lambda x: x)
            if loopdepth:
                # a loop is opaque: every register it writes becomes a value of (its text, its entry state)
                if base == 'loop': loopdepth += 1
                elif base == 'endloop':
                    loopdepth -= 1
                    if loopdepth == 0:
                        text = tuple(self.body[loopstart:idx])
                        reads = sorted({t for l in text for t in re.findall(r'\b([rx]\d+)\b', l)})
                        entry = tuple(sorted((k, v) for k, v in self.regs.items() if k[0] in reads))
                        sig = N('loop', text, entry)
                        for l in text:
                            o2, _, oo = parse_instr(l)
                            if o2.startswith(('if_', 'else', 'endif', 'break', 'continue', 'loop', 'endloop', 'ret',
                                              'discard')) or not oo: continue
                            nd = 2 if o2.split('_')[0] in ('sincos', 'imul', 'umul', 'udiv', 'swapc') else 1
                            for dd in oo[:nd]:
                                mm = re.match(r'(.+?)(?:\.([xyzw]+))?$', dd)
                                if dd == 'null' or not mm.group(1).startswith(('r', 'o')): continue
                                for c in (mm.group(2) or 'xyzw'): self.regs[(mm.group(1), c)] = N('loopval', sig, mm.group(1), c)
                elif base.startswith(('discard', 'ret')):
                    self.unsupported = '%s inside a loop' % base
                continue
            if base == 'loop':
                loopdepth, loopstart = 1, idx + 1; continue
            if base in ('switch', 'case', 'default', 'endswitch', 'call', 'callc', 'label'):
                raise Unsupported(base)
            if base == 'ret':
                self.rets.append((self.pathnode(stack), dict(self.regs)))
                if not stack: break
                dead = True; continue
            if base in ('retc_nz', 'retc_z'):
                cond = self.src(ops[0])[0]
                stack.append(dict(cond=cond, pol=base == 'retc_nz'))
                self.rets.append((self.pathnode(stack), dict(self.regs)))
                stack.pop(); continue
            if base.startswith('if_'):
                stack.append(dict(cond=self.src(ops[0])[0], pol=base == 'if_nz', before=dict(self.regs), then=None,
                                  dead_then=False))
                continue
            if base == 'else':
                fr = stack[-1]
                fr['then'], fr['dead_then'] = dict(self.regs), dead
                self.regs, dead = dict(fr['before']), False
                fr['pol'] = not fr['pol']; continue
            if base == 'endif':
                fr = stack.pop()
                if fr['then'] is None:      # no else: the other path is the state before the if
                    a, da, b, db = dict(self.regs), dead, fr['before'], False
                    pol = fr['pol']
                else:                       # then-state saved, current = else-state (pol was flipped)
                    a, da, b, db = fr['then'], fr['dead_then'], dict(self.regs), dead
                    pol = not fr['pol']
                if da and db: self.regs, dead = a, True
                elif da: self.regs, dead = b, False
                elif db: self.regs, dead = a, False
                else:
                    t, e = (a, b) if pol else (b, a)
                    merged = {}
                    for k in set(t) | set(e):
                        x = t.get(k, N('undef', *k)); y = e.get(k, N('undef', *k))
                        merged[k] = x if x == y else N('phi', fr['cond'], x, y)
                    self.regs, dead = merged, False
                continue
            if base in ('discard_nz', 'discard_z'):
                # a kill = the conjunction of literals (condition, polarity): the enclosing ifs, NOT each earlier
                # conditional return's path, and the discard's own test. As a sorted set, so `if (a) return; if (b)
                # discard;` and `if (!a) if (b) discard;` compare equal.
                lits = [(fr['cond'], fr['pol']) for fr in stack]
                for rp, _ in self.rets:
                    rl = rev(rp)[1]
                    if not rl: continue
                    lits.append((rl[0][0], not rl[0][1]) if len(rl) == 1 else (N('notall', rp), True))
                lits.append((self.src(ops[0])[0], base == 'discard_nz'))
                self.kills.append(N('kill', tuple(sorted(set(literal(c, p_) for c, p_ in lits)))))
                continue
            if base in ('break', 'breakc_nz', 'breakc_z', 'continue', 'continuec_nz', 'continuec_z', 'endloop'):
                raise Unsupported(base)
            if base == 'sincos':
                x = self.src(ops[2])
                self.write(ops[0], lambda i: fin(op('sin', x[i])), prec)
                self.write(ops[1], lambda i: fin(op('cos', x[i])), prec)
                continue
            if base in ('imul', 'umul', 'udiv', 'swapc'):
                srcs = [self.src(o) for o in ops[2:]]
                self.write(ops[0], lambda i: N(base + '0', *[s_[i] for s_ in srcs]), prec)
                self.write(ops[1], lambda i: N(base + '1', *[s_[i] for s_ in srcs]) if base != 'imul' and base != 'umul'
                           else op(base, *[s_[i] for s_ in srcs]), prec)
                continue
            d, srcs = ops[0], [self.src(o) for o in ops[1:]]
            if base in ('dp2', 'dp3', 'dp4'):
                k = int(base[2])
                v = fin(N('dp', *[op('mul', srcs[0][j], srcs[1][j]) for j in range(k)]))
                self.write(d, lambda i: v, prec); continue
            if base.startswith('ld_structured') or base.startswith('ld_raw'):
                # an opaque input of (resource, address DAG, byte offset); a raw load has no separate offset
                if base.startswith('ld_raw'): addr, off, res = srcs[0][0], ZERO, srcs[1]
                else: addr, off, res = srcs[0][0], srcs[1][0], srcs[2]
                def ldv(i):
                    # by byte address: `ld [off 0].w` and `ld [off 12].x` read the same element
                    r, o = rev(res[i]), rev(off)
                    if r[0] == 'res' and o[0] == 'const':
                        return N('ld', r[1], addr, int(o[1]) + 4 * 'xyzw'.index(r[2]))
                    return N('ld', res[i], addr, off)
                self.write(d, ldv, prec); continue
            if base.startswith(('sample', 'ld', 'gather', 'resinfo', 'bufinfo', 'lod')):
                rest = tuple(tuple(s_) for k_, s_ in enumerate(srcs) if k_ != 1)
                resv = srcs[1] if len(srcs) > 1 else [N('none')] * 4
                self.write(d, lambda i: N(base, resv[i], rest), prec); continue
            if base == 'mov':
                self.write(d, lambda i: fin(srcs[0][i]), prec); continue
            if base == 'movc':
                self.write(d, lambda i: fin(srcs[1][i] if srcs[1][i] == srcs[2][i] else N('movc', srcs[0][i], srcs[1][i], srcs[2][i])), prec)
                continue
            self.write(d, lambda i: fin(op(base, *[s_[i] for s_ in srcs])), prec)
        return self

    def outputs(self):
        """{(sem, idx, offset): node}, the rets merged in (a later path only where the earlier ret was not taken)."""
        def at(regs):
            out = {}
            for sem, idx, mask, reg, sysv in self.outsig:
                for k, c in enumerate(mask):
                    out[(sem, idx, k)] = regs.get(('o%d' % reg, c), N('unwritten', sem, idx, k))
            return out
        final = at(self.regs) if not self.rets or self.rets[-1][0] != N('path', ()) else None
        rets = list(self.rets)
        if final is None:
            final = at(rets.pop()[1])
        for path, regs in reversed(rets):
            r = at(regs)
            final = {k: (v if r[k] == v else N('phi', path, r[k], v)) for k, v in final.items()}
        return final

    def depth_output(self):
        """The SV_Depth (oDepth) expression with the rets merged in, as outputs() merges the signature outputs."""
        key = ('oDepth', 'x')
        final = self.regs.get(key, N('unwritten', 'oDepth')) if not self.rets or self.rets[-1][0] != N('path', ()) else None
        rets = list(self.rets)
        if final is None:
            final = rets.pop()[1].get(key, N('unwritten', 'oDepth'))
        for path, regs in reversed(rets):
            r = regs.get(key, N('unwritten', 'oDepth'))
            final = final if r == final else N('phi', path, r, final)
        return final

    def dag_stats(self, n):
        seen, prec, total, stack = set(), 0, 0, [n]
        while stack:
            x = stack.pop()
            if x in seen: continue
            seen.add(x)
            t = rev(x)
            # a buffer load is an input: exact, and its integer address cannot be reassociated into another value
            if t[0] in ('const', 'cb', 'in', 'res', 'undef', 'lit', 'svpos', 'sys', 'ld'): continue
            total += 1
            if x in self.precise: prec += 1
            for y in t[1:]:
                if isinstance(y, int) and y in REV: stack.append(y)
                elif isinstance(y, tuple):
                    stack += [z for z in _flat(y) if isinstance(z, int) and z in REV]
        return prec, total


def _flat(t):
    for x in t:
        if isinstance(x, tuple): yield from _flat(x)
        else: yield x


def show(n, depth=0, maxd=5):
    t = rev(n)
    if depth > maxd: return '..'
    if t[0] in ('const', 'cb', 'in', 'res', 'undef', 'lit', 'svpos', 'sys', 'smp', 'unwritten', 'unlinked'):
        return '%s(%s)' % (t[0], ','.join(str(x) for x in t[1:]))
    if t[0] == 'ld':
        return 'ld(%s, %s, +%s)' % (t[1], show(t[2], depth + 1, maxd), t[3])
    if t[0] == 'cbdyn':
        return 'cbdyn(%s, %s, +%s, %s)' % (t[1], show(t[2], depth + 1, maxd), t[3], t[4])
    args = [show(x, depth + 1, maxd) if isinstance(x, int) else str(x)[:40] for x in t[1:]]
    return '%s(%s)' % (t[0], ', '.join(args))


def firstdiff(a, b):
    """A short description of where two DAGs part."""
    path = ''
    while True:
        ta, tb = rev(a), rev(b)
        if ta[0] != tb[0] or len(ta) != len(tb) or ta[0] in ('const', 'cb', 'in', 'res', 'undef'):
            return path, show(a, 0, 3), show(b, 0, 3)
        fa, fb = list(_flat(ta[1:])), list(_flat(tb[1:]))
        if ta[0] in COMM or ta[0] == 'mad':           # operands sorted by node id: pair up the common ones first
            k = 2 if ta[0] == 'mad' else len(fa)
            ra = [x for x in fa[:k] if x not in fb[:k]]; rb = [y for y in fb[:k] if y not in fa[:k]]
            if len(ra) == 1 and len(rb) == 1:
                path += '/' + ta[0]; a, b = ra[0], rb[0]; continue
        if len(fa) != len(fb):
            return path, show(a, 0, 3), show(b, 0, 3)
        dif = [(x, y) for x, y in zip(fa, fb) if x != y and isinstance(x, int) and isinstance(y, int)
               and not isinstance(x, bool) and x in REV and y in REV]
        if not dif:
            return path, show(a, 0, 3), show(b, 0, 3)
        path += '/' + ta[0]
        a, b = dif[0]


# ------------------------------------------------------------------------------------------------------- the checks

def depth_precise(n, mv, mp):
    """(precise, total) instructions of an SV_Depth DAG, walking through the interpolants into the vertex shader's
    expressions: an instruction counts as precise when FXC marked it so in the VS or the PS."""
    # Counted: DXBC instructions only. Source modifiers (neg, abs) and the per-component products this tool builds inside
    # a dp node are not instructions of their own (they carry no [precise] mark); they are walked through, not counted.
    seen, synth, prec, total, stack = set(), set(), 0, 0, [n]
    while stack:
        x = stack.pop()
        if x in seen: continue
        seen.add(x)
        t = rev(x)
        if t[0] in ('const', 'cb', 'in', 'res', 'undef', 'lit', 'svpos', 'sys', 'ld'): continue
        if t[0] not in ('interp', 'phi', 'path', 'kill', 'neg', 'abs') and x not in synth:
            total += 1
            if x in mv.precise or x in mp.precise: prec += 1
        for y in t[1:]:
            if isinstance(y, int) and y in REV:
                if t[0] == 'dp': synth.add(y)
                stack.append(y)
            elif isinstance(y, tuple):
                stack += [z for z in _flat(y) if isinstance(z, int) and z in REV]
    return prec, total


def analyse(jobs_out, spec, variant, parsed):
    """jobs_out: {(pass, stage): compile result}. Returns rows for the table."""
    rows, issues = [], []
    passes = {p['name']: p for p in parsed['passes']}
    by_mode = {}
    for p in parsed['passes']:
        by_mode.setdefault(p['lightmode'], p)
    fwd = by_mode.get('UniversalForward') or by_mode.get('UniversalForwardOnly')
    queue = parsed['tags'].get('Queue', 'Geometry')
    for p in parsed['passes']:
        if p['lightmode'] == 'SRPDefaultUnlit' and fwd is not None:
            issues.append('pass "%s" is SRPDefaultUnlit: primed to ZTest Equal' % p['name'])
    if 'DepthNormals' not in by_mode:
        issues.append('no DepthNormals pass: missing from the prepass, vanishes under priming')
    depth_allowed = any(kw in variant for kw in spec.get('depth_variants', ()))
    res = {}
    for p in parsed['passes']:
        if p['lightmode'] not in ('UniversalForward', 'UniversalForwardOnly', 'DepthOnly', 'DepthNormals', 'ShadowCaster', 'MotionVectors'):
            continue
        vs, ps = jobs_out.get((p['name'], 'vs')), jobs_out.get((p['name'], 'ps'))
        if not vs or not vs['ok'] or not ps or not ps['ok']:
            issues.append('%s: compile failed: %s' % (p['name'], ((vs or {}).get('err') or (ps or {}).get('err') or '?')[:300]))
            continue
        try:
            mv = Machine(vs['asm']).run()
            outs = mv.outputs()
            mp = Machine(ps['asm'], link=outs).run()
        except Unsupported as e:
            issues.append('%s: unsupported DXBC (%s)' % (p['name'], e)); continue
        if mv.unsupported or mp.unsupported:
            issues.append('%s: %s' % (p['name'], mv.unsupported or mp.unsupported))
        pos = tuple(outs.get(('SV_POSITION', 0, k)) for k in range(4))
        pr, tot = 0, 0
        for c in pos:
            a, b = mv.dag_stats(c); pr += a; tot += b
        dexpr = mp.depth_output() if mp.depth_out else None
        dprec = depth_precise(dexpr, mv, mp) if dexpr is not None else (0, 0)
        res[p['lightmode']] = dict(p=p, pos=pos, kills=tuple(mp.kills), depth=mp.depth_out, dexpr=dexpr, prec=(pr, tot),
                                   dprec=dprec, vslots=vs['slots'], pslots=ps['slots'], mv=mv)
        # SV_Depth: only in an allowlisted variant (and then compared per row below), never in the ShadowCaster
        if mp.depth_out and (p['lightmode'] == 'ShadowCaster' or not depth_allowed):
            issues.append('%s writes SV_Depth%s' % (p['name'], '' if p['lightmode'] == 'ShadowCaster' else ' (not in depth_variants)'))
        if mp.depth_out and depth_allowed and p['lightmode'] != 'ShadowCaster' and dprec[0] < DEPTH_PRECISE_MIN * dprec[1]:
            issues.append('%s %s: SV_Depth only %d/%d precise (< %.0f%%)' % (' '.join(variant) or '-', p['name'], dprec[0], dprec[1], 100 * DEPTH_PRECISE_MIN))
    for p in parsed['passes']:
        if p['lightmode'] in ('UniversalForward', 'UniversalForwardOnly', 'DepthOnly', 'DepthNormals', 'ShadowCaster', 'MotionVectors'):
            continue
        for st in ('vs', 'ps'):
            r = jobs_out.get((p['name'], st))
            if r is not None and not r['ok']:
                issues.append('%s (%s): compile failed: %s' % (p['name'], p['lightmode'], r['err'][:300]))
    F = res.get('UniversalForward') or res.get('UniversalForwardOnly')
    if F is None:
        return rows, issues + ['no Forward result']
    # MotionVectors: only its SV_Depth is compared (when it writes one); its position is built twice by design
    MVR = res.get('MotionVectors')
    if MVR is not None and (MVR['depth'] or F['depth']) and depth_allowed:
        row = dict(shader=spec['name'], variant=' '.join(variant) or '-', passes='%s vs %s' % (F['p']['name'], MVR['p']['name']),
                   position='n/a (cur + prev)', clip='n/a', cull='-', vs='-', ps='-')
        dsame = F['depth'] and MVR['depth'] and F['dexpr'] == MVR['dexpr']
        row['depth'] = 'IDENTICAL' if dsame else 'DIFFERENT'
        row['precise'] = 'depth %d/%d ; %d/%d' % (F['dprec'] + MVR['dprec'])
        if not dsame:
            issues.append('%s %s: SV_Depth %s' % (row['variant'], row['passes'], 'DIFFERENT' if F['depth'] and MVR['depth'] else 'written by one pass only'))
        rows.append(row)
    for mode in ('DepthNormals', 'DepthOnly', 'ShadowCaster'):
        R = res.get(mode)
        if R is None: continue
        row = dict(shader=spec['name'], variant=' '.join(variant) or '-', passes='%s vs %s' % (F['p']['name'], R['p']['name']))
        if mode == 'ShadowCaster':
            row['position'] = 'n/a (light view)'
        else:
            same = R['pos'] == F['pos']
            row['position'] = 'IDENTICAL' if same else 'DIFFERENT'
            if not same:
                c = next(k for k in range(4) if R['pos'][k] != F['pos'][k])
                fd = firstdiff(F['pos'][c], R['pos'][c])
                row['detail'] = 'comp %s at %s: F=%s | %s=%s' % ('xyzw'[c], fd[0] or '/', fd[1][:160], mode, fd[2][:160])
                issues.append('%s %s: position DIFFERENT (%s)' % (row['variant'], row['passes'], row['detail']))
        if mode != 'ShadowCaster' and (F['depth'] or R['depth']):
            dsame = F['depth'] and R['depth'] and F['dexpr'] == R['dexpr']
            row['depth'] = 'IDENTICAL' if dsame else 'DIFFERENT'
            if not dsame:
                issues.append('%s %s: SV_Depth %s' % (row['variant'], row['passes'], 'DIFFERENT' if F['depth'] and R['depth'] else 'written by one pass only'))
        else:
            row['depth'] = '-'
        expect = spec.get('sc', 'same') if mode == 'ShadowCaster' else 'same'
        if mode == 'ShadowCaster':
            for kw, rel in spec.get('sc_variants', {}).items():
                if kw in variant: expect = rel
        fk, rk = F['kills'], R['kills']
        if expect == 'own':
            ok, row['clip'] = True, 'own (light-facing impostor, by design)'
        elif expect == 'none':
            ok = len(rk) == 0
            row['clip'] = ('none (by design)' if ok else 'HAS CLIP (expected none)') + (', Forward has %d' % len(fk) if fk else '')
        elif not fk and not rk:
            ok, row['clip'] = True, 'none'
        elif fk == rk:
            ok, row['clip'] = True, 'IDENTICAL (%d discard%s)' % (len(fk), '' if len(fk) == 1 else 's')
        else:
            ok = False
            row['clip'] = 'DIFFERENT (Forward %d, %s %d)' % (len(fk), mode, len(rk))
            if fk and rk and len(fk) == len(rk):
                k = next(i for i in range(len(fk)) if fk[i] != rk[i])
                fd = firstdiff(fk[k], rk[k])
                row['detail'] = (row.get('detail', '') + ' clip#%d at %s: F=%s | %s=%s' % (k, fd[0], fd[1][:200], mode, fd[2][:200])).strip()
        if not ok:
            issues.append('%s %s: clip %s' % (row['variant'], row['passes'], row['clip']))
        cull_f, cull_r = F['p']['cull'], R['p']['cull']
        row['cull'] = cull_f if cull_f == cull_r else '%s/%s' % (cull_f, cull_r)
        if mode != 'ShadowCaster' and cull_f.lower() != cull_r.lower():
            issues.append('%s %s: cull %s vs %s' % (row['variant'], row['passes'], cull_f, cull_r))
        row['precise'] = '%d/%d ; %d/%d' % (F['prec'] + R['prec']) if mode != 'ShadowCaster' else '-'
        if mode != 'ShadowCaster' and F['depth'] and R['depth']:
            row['precise'] += ' | depth %d/%d ; %d/%d' % (F['dprec'] + R['dprec'])
        row['vs'] = '%d / %d' % (F['vslots'], R['vslots'])
        row['ps'] = '%d / %d' % (F['pslots'], R['pslots'])
        rows.append(row)
    return rows, issues


def main():
    ap = argparse.ArgumentParser(description=__doc__.split('\n')[0])
    ap.add_argument('only', nargs='*')
    ap.add_argument('--root', default=str(DEFAULT_ROOT), help='project root (Assets/, Library/PackageCache)')
    ap.add_argument('--pkgroot', default=None, help='project whose Library/PackageCache to use (default --root)')
    ap.add_argument('--json', default=None, help='write the rows and issues here')
    ap.add_argument('--work', default=None, help='keep the hlsl/asm here (default: a temp dir)')
    ap.add_argument('--workers', type=int, default=max(2, (os.cpu_count() or 4) // 2))
    ap.add_argument('--list', action='store_true')
    a = ap.parse_args()
    if a.list:
        for s in SHADERS: print('%-20s %s' % (s['name'], s['path']))
        return 0
    root = Path(a.root).resolve()
    fxc = find_fxc()
    inc = include_root(a.pkgroot or root)
    cginc = unity_cgincludes(a.pkgroot or root)
    work = Path(a.work) if a.work else Path(tempfile.mkdtemp(prefix='mc_parity_'))
    work.mkdir(parents=True, exist_ok=True)
    specs = [s for s in SHADERS if not a.only or s['name'] in a.only]
    tasks, parsed = [], {}
    for s in specs:
        path = root / s['path']
        if not path.exists():
            print('skip %s: %s missing' % (s['name'], path)); continue
        parsed[s['name']] = pp = parse_shader(path)
        for vi, var in enumerate(s['variants']):
            for p in pp['passes']:
                # every pass is compiled (a compile check); the four priming-relevant ones are also analysed
                fwd = p['lightmode'].startswith('UniversalForward')
                kw = list(var) + (LIT if fwd else [])
                for stage in ('vs', 'ps'):
                    if not (p['vs'] if stage == 'vs' else p['ps']): continue
                    extra = s.get('psdefs', []) if fwd and stage == 'ps' else []
                    defs = defines_for(p, kw, stage) + extra
                    tag = re.sub(r'\W', '_', '%s_v%d_%s_%s' % (s['name'], vi, p['name'], stage))
                    tasks.append(((s['name'], vi, p['name'], stage), (fxc, inc, cginc, root, path, p, stage, defs, work, tag)))
    results = {}
    t0 = time.time()
    with cf.ThreadPoolExecutor(a.workers) as ex:
        futs = {ex.submit(compile_stage, *args): key for key, args in tasks}
        for f in cf.as_completed(futs):
            results[futs[f]] = f.result()
    allrows, allissues = [], []
    for s in specs:
        if s['name'] not in parsed: continue
        for vi, var in enumerate(s['variants']):
            jo = {(k[2], k[3]): v for k, v in results.items() if k[0] == s['name'] and k[1] == vi}
            rows, issues = analyse(jo, s, var, parsed[s['name']])
            allrows += rows
            allissues += ['%s: %s' % (s['name'], i) for i in issues]
    cols = ['shader', 'variant', 'passes', 'position', 'depth', 'clip', 'cull', 'precise', 'vs', 'ps']
    w = {c: max(len(c), *(len(str(r.get(c, ''))) for r in allrows)) if allrows else len(c) for c in cols}
    print(' | '.join(c.ljust(w[c]) for c in cols))
    print('-+-'.join('-' * w[c] for c in cols))
    for r in allrows:
        print(' | '.join(str(r.get(c, '')).ljust(w[c]) for c in cols))
    for r in allrows:
        if r.get('detail'): print('  %s %s: %s' % (r['shader'], r['passes'], r['detail']))
    print('\n%d compiles in %.0f s; %s' % (len(tasks), time.time() - t0, 'work dir ' + str(work)))
    if allissues:
        print('\nFAIL:'); [print('  ' + i) for i in allissues]
    else:
        print('\nPASS: every Forward/DepthNormals/DepthOnly position identical, every clip reproduced')
    if a.json:
        slots = {'%s|v%d|%s|%s' % k: v.get('slots') for k, v in results.items()}
        Path(a.json).write_text(json.dumps(dict(rows=allrows, issues=allissues, slots=slots), indent=1))
    if not a.work:
        shutil.rmtree(work, ignore_errors=True)
    return 1 if allissues else 0


if __name__ == '__main__':
    sys.exit(main())

# grass_fxc.py [--root <TerrainGen dir>] [--out <dir>]  -- offline fxc gate for the GPU plants (grass, shrub).
# Compiles every GrassScatter.compute kernel (cs_5_0) and every Grass.shader pass (vs_5_0 + ps_5_0, HLSLINCLUDE +
# pass body, #pragma stripped, Unity-like defines) against the project's URP ShaderLibrary (Library/PackageCache, copied
# once to %TEMP%/mc_plant_fxc/ with the PopMarker() fix FXC needs; env MC_FXC_ROOT2 = an existing Packages/ root instead).
# Keyword configs: --defs (e.g. _GRASS_STRAW,_MAIN_LIGHT_SHADOWS_CASCADE); all nine grass configs + the byte-identical
# check: fxc_variants.py. NEVER run this on SandTerrain or Rock shaders (FXC takes minutes and stalls everything).
# Other shaders/computes: --shader <path> / --compute <path> (repeatable; --no-compute / --no-shader drop the defaults). Prints one line per entry, exit 1 on any error.
import argparse, os, re, subprocess, sys, tempfile
HERE = os.path.dirname(os.path.abspath(__file__))
TG = os.path.normpath(os.path.join(HERE, '..', '..'))          # Assets/TerrainGen (this file: Tools~/PlantGates)
PROJECT = os.path.normpath(os.path.join(TG, '..', '..'))
FORBIDDEN = ('sandterrain', 'rock')                              # minutes-long FXC compiles: never from an agent

def find_fxc():
    if os.environ.get('FXC'): return os.environ['FXC']
    import glob
    c = sorted(glob.glob(r'C:\Program Files (x86)\Windows Kits\10\bin\10.*\x64\fxc.exe'))
    if not c: sys.exit('fxc.exe not found (Windows 10 SDK); set env FXC')
    return c[-1]

def include_root():
    """Packages/<name>/... from Library/PackageCache/<name>@hash (shader sources only), cached by package hashes."""
    if os.environ.get('MC_FXC_ROOT2'): return os.environ['MC_FXC_ROOT2']
    import hashlib, shutil
    cache = os.path.join(PROJECT, 'Library', 'PackageCache')
    pkgs = sorted(p for p in os.listdir(cache) if p.startswith('com.unity.render-pipelines') and '@' in p)
    if not pkgs: sys.exit('no URP packages under ' + cache)
    key = '_'.join(pkgs)
    out = os.path.join(tempfile.gettempdir(), 'mc_plant_fxc', hashlib.sha1(key.encode()).hexdigest()[:12])
    stamp = os.path.join(out, 'stamp.txt')
    if os.path.exists(stamp) and open(stamp).read() == key: return out
    if os.path.exists(out): shutil.rmtree(out)
    for p in pkgs:
        src = os.path.join(cache, p)
        for d, _, fs in os.walk(src):
            for f in fs:
                if os.path.splitext(f)[1].lower() in ('.hlsl', '.cginc', '.h', '.hlslinc'):
                    dst = os.path.join(out, 'Packages', p.split('@')[0], os.path.relpath(os.path.join(d, f), src))
                    os.makedirs(os.path.dirname(dst), exist_ok=True); shutil.copyfile(os.path.join(d, f), dst)
    common = os.path.join(out, 'Packages', 'com.unity.render-pipelines.core', 'ShaderLibrary', 'Common.hlsl')
    if os.path.exists(common):   # Unity's preprocessor accepts an empty macro parameter list, FXC does not
        t = open(common, encoding='utf-8').read().replace('#define PopMarker()', '#define PopMarker(_x)')
        open(common, 'w', encoding='utf-8').write(t)
    open(stamp, 'w').write(key)
    return out

BASE = ['SHADER_API_D3D11', 'SHADER_TARGET=45', 'UNITY_COMPILER_HLSL', 'UNITY_VERSION=600020']
ap = argparse.ArgumentParser()
ap.add_argument('--root', default=TG, help='the TerrainGen dir (default: this checkout)')
ap.add_argument('--out', default=os.path.join(HERE, 'out'), help='where the .bin/.cso land (fxc_variants.py reads them)')
ap.add_argument('--compute', action='append', default=[])
ap.add_argument('--shader', action='append', default=[])
ap.add_argument('--no-compute', action='store_true', help='skip the default GrassScatter.compute (shader passes only)')
ap.add_argument('--no-shader', action='store_true', help='skip the default Grass.shader (kernels only)')
ap.add_argument('--defs', default='', help='comma list of extra defines for shader passes (e.g. _MAIN_LIGHT_SHADOWS_CASCADE)')
a = ap.parse_args()
for p in a.shader + a.compute:
    if any(f in os.path.basename(p).lower() for f in FORBIDDEN): sys.exit('refusing %s: SandTerrain/Rock shaders are never compiled offline' % p)
FXC = find_fxc()
ROOT2 = include_root()
fails = 0

def run(args, label):
    global fails
    r = subprocess.run([FXC, '/nologo'] + args, capture_output=True, text=True)
    errs = [l for l in (r.stdout + r.stderr).splitlines() if 'error' in l.lower()]
    warns = [l for l in (r.stdout + r.stderr).splitlines() if 'warning' in l.lower()]
    print('%-55s rc=%d%s' % (label, r.returncode, ('  warnings=%d' % len(warns)) if warns else ''))
    for l in errs[:8]: print('    ' + l)
    if os.environ.get('GRASS_FXC_WARN'):
        for l in warns: print('    ' + l)
    if r.returncode != 0: fails += 1

out = a.out; os.makedirs(out, exist_ok=True)
computes = a.compute or [] if a.no_compute else a.compute or [os.path.join(a.root, 'Shaders', 'Compute', 'GrassScatter.compute')]
for cpath in computes:
    src = open(cpath, encoding='utf-8').read()
    for k in re.findall(r'^#pragma kernel (\w+)', src, re.M):
        run(['/T', 'cs_5_0', '/E', k, '/O3', '/I', ROOT2] + sum([['/D', d] for d in BASE + ['SHADER_STAGE_COMPUTE']], [])
            + ['/Fo', os.path.join(out, k + '.cso'), cpath], os.path.basename(cpath) + ' ' + k)

shaders = a.shader or [] if a.no_shader else a.shader or [os.path.join(a.root, 'Shaders', 'Grass.shader')]
extra = [d for d in a.defs.split(',') if d]
for spath in shaders:
    src = open(spath, encoding='utf-8').read()
    inc = re.search(r'HLSLINCLUDE(.*?)ENDHLSL', src, re.S)
    inc = inc.group(1) if inc else ''
    for m in re.finditer(r'Pass\s*\{(.*?)HLSLPROGRAM(.*?)ENDHLSL', src, re.S):
        nm = re.search(r'Name\s+"([^"]+)"', m.group(1)).group(1)
        body = m.group(2)
        vs = re.search(r'#pragma vertex (\w+)', body).group(1)
        ps = re.search(r'#pragma fragment (\w+)', body).group(1)
        text = '\n'.join(l for l in (inc + '\n' + body).split('\n') if not l.strip().startswith('#pragma'))
        for stage, entry, prof in (('VERTEX', vs, 'vs_5_0'), ('FRAGMENT', ps, 'ps_5_0')):
            hdr = ''.join('#define %s %s\n' % tuple((x.split('=', 1) + ['1'])[:2]) for x in BASE + extra + ['SHADER_STAGE_' + stage])
            tmp = os.path.join(out, '__%s_%s.hlsl' % (nm, stage))
            open(tmp, 'w', encoding='utf-8').write(hdr + text)
            run(['/T', prof, '/E', entry, '/O3', '/Gec', '/I', ROOT2, '/I', os.path.dirname(spath),
                 '/Fo', os.path.join(out, '%s_%s.bin' % (nm, stage)), tmp], '%s %s %s' % (os.path.basename(spath), nm, prof))
print('FAILED: %d' % fails if fails else 'ALL OK')
sys.exit(1 if fails else 0)

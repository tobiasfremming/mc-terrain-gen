#!/usr/bin/env python3
"""Build-identity gate for ShrubBuild / ShrubData / ShrubSpecies edits that must not change existing species.

  python identity_digest.py --base START                  hazel + bramble (default species)
  python identity_digest.py --base c2ebe9c2 --species HazelShrub

Builds the build harness (h.rsp) twice: once from `git show <ref>:` copies of every file that ref's h.rsp lists (the
Scripts/Shrub sources, the LSystem sources and the harness's own Program.cs / Species.cs / MQ.cs / TurtlePatched.cs, so
the base harness compiles against its own build code), once from the working tree (run_shrub.py --only build). Runs both
on the same species build settings, grammar and seeds and compares the `digest` line of every seed (FNV-1a over every
record and bark stream, Program.Digest).

Passing: `<species> digests identical n/n` for every species, last line `PASS` (else `FAIL (k)`).
`--base START` reads the plan's identity base (submodule HEAD before Task 1 of the 2026-12-23 trees plan).
"""
import argparse, glob, os, re, shutil, subprocess, sys, tempfile
HERE = os.path.dirname(os.path.abspath(__file__))
TG = os.path.normpath(os.path.join(HERE, '..', '..', '..'))          # Assets/TerrainGen (the submodule root)
REL = 'Tools~/PlantGates/shrub'
NAMED = {'START': 'c2ebe9c2'}

def git(*args, binary=False):
    r = subprocess.run(['git', '-C', TG] + list(args), capture_output=True)
    if r.returncode != 0: return None
    return r.stdout if binary else r.stdout.decode('utf-8')

def csc():
    c = sorted(glob.glob(r'C:\Program Files\dotnet\sdk\*\Roslyn\bincore\csc.dll'))
    if not c: sys.exit('no Roslyn csc.dll under C:\\Program Files\\dotnet\\sdk')
    return c[-1]

def repo_path(entry):
    # an h.rsp source entry (relative to the harness dir) -> its path in the repo, posix
    return os.path.relpath(os.path.normpath(os.path.join(HERE, entry)), TG).replace('\\', '/')

def build_base(ref, tmp):
    rsp = git('show', ref + ':' + REL + '/h.rsp')
    if rsp is None: sys.exit('no ' + REL + '/h.rsp at ' + ref)
    out_lines = []
    for line in rsp.splitlines():
        s = line.strip()
        if not s or s.startswith('/'):
            if '/out:' in s: s = re.sub(r'/out:\S+', lambda _m: '/out:"' + os.path.join(tmp, 'harness.dll') + '"', s)
            out_lines.append(s); continue
        rp = repo_path(s)
        blob = git('show', ref + ':' + rp, binary=True)
        dst = os.path.join(tmp, 'src', rp)
        os.makedirs(os.path.dirname(dst), exist_ok=True)
        if blob is None:
            src = os.path.join(TG, rp)
            if not os.path.exists(src): sys.exit('h.rsp at ' + ref + ' lists ' + s + ': not in the ref nor the tree')
            shutil.copyfile(src, dst)
        else:
            open(dst, 'wb').write(blob)
        out_lines.append('"' + dst + '"')
    p = os.path.join(tmp, 'base.rsp')
    open(p, 'w', encoding='utf-8').write('\n'.join(out_lines) + '\n')
    r = subprocess.run(['dotnet', 'exec', csc(), '@' + p], cwd=HERE, capture_output=True, text=True)
    if r.returncode != 0:
        print('\n'.join(l for l in (r.stdout + r.stderr).splitlines() if 'error' in l)[:4000]); sys.exit('BASE COMPILE FAILED')
    shutil.copyfile(os.path.join(HERE, 'out', 'UnityEngine.CoreModule.dll'), os.path.join(tmp, 'UnityEngine.CoreModule.dll'))
    open(os.path.join(tmp, 'harness.runtimeconfig.json'), 'w').write(
        '{"runtimeOptions":{"tfm":"net8.0","framework":{"name":"Microsoft.NETCore.App","version":"8.0.0"},"rollForward":"Major"}}')
    return os.path.join(tmp, 'harness.dll')

def digests(text):
    seeds, out, cur = [], {}, None
    for line in text.splitlines():
        m = re.match(r'\s*(\d+)\s+\d+\.\d+\s', line)
        if m and not line.startswith('     '): cur = int(m.group(1)); seeds.append(cur); continue
        m = re.match(r'\s+digest ([0-9A-F]{16})', line)
        if m and cur is not None: out[cur] = m.group(1)
    return seeds, out

ap = argparse.ArgumentParser()
ap.add_argument('--base', required=True)
ap.add_argument('--species', nargs='*', default=['HazelShrub', 'BrambleShrub'])
a = ap.parse_args()
ref = NAMED.get(a.base, a.base)
if git('rev-parse', '--verify', ref + '^{commit}') is None: sys.exit('unknown ref ' + a.base)
tmp = tempfile.mkdtemp(prefix='shrub_identity_')
fails = 0
try:
    base_dll = build_base(ref, tmp)
    for sp in a.species:
        asset = os.path.join(TG, 'Config', 'Shrub', sp + '.asset')
        r = subprocess.run([sys.executable, os.path.join(HERE, 'run_shrub.py'), '--species', asset, '--only', 'build'],
                           cwd=HERE, capture_output=True, text=True)
        if r.returncode != 0: print(r.stdout[-3000:], r.stderr[-2000:]); print(sp, 'working-tree harness FAILED'); fails += 1; continue
        m = re.search(r'variant seeds (\S+)', r.stdout)
        env = dict(os.environ, SHRUB_BUILD=os.path.join(HERE, 'out', 'species_build.txt'), SHRUB_SEEDS=m.group(1))
        # bladeWidthRatio for the fullness model (does not enter the digest; set as run_shrub.py does)
        w = re.search(r'bladeWidthRatio:\s*(\S+)', open(asset, encoding='utf-8').read())
        env['SHRUB_WIDTH'] = w.group(1) if w else '0.82'
        g = os.path.join(HERE, 'out', 'grammar.txt')
        rb = subprocess.run(['dotnet', base_dll, g], cwd=tmp, capture_output=True, text=True, env=env)
        if rb.returncode != 0: print(rb.stdout[-3000:], rb.stderr[-2000:]); print(sp, 'base harness FAILED'); fails += 1; continue
        sw, dw = digests(r.stdout)
        sb, db = digests(rb.stdout)
        same = [s for s in sb if s in dw and dw[s] == db.get(s)]
        diff = [s for s in sb if s not in same]
        if not sb or sw != sb: diff = diff or ['seed lists differ']
        print(f'{sp.replace("Shrub", "").lower()} digests identical {len(same)}/{len(sb)}' + (f'  DIFF seeds {diff}' if diff else ''))
        for s in diff[:3]:
            if isinstance(s, int): print(f'   seed {s}: base {db.get(s)} tree {dw.get(s)}')
        if diff: fails += 1
finally:
    shutil.rmtree(tmp, ignore_errors=True)
print('PASS' if fails == 0 else f'FAIL ({fails})')
sys.exit(1 if fails else 0)

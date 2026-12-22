#!/usr/bin/env python3
"""Offline shrub gate: the real Scripts/LSystem + Scripts/Shrub code, compiled with Roslyn outside Unity.

  python run_shrub.py                 build + run both harnesses on Config/Shrub/HazelShrubGrammar.asset
  python run_shrub.py --grammar g.txt  a grammar as plain text (or another LSystemGrammarAsset .asset)
  python run_shrub.py --only build|wind
  python run_shrub.py --dump          also write out/dump_<seed>.txt and out/shrubs.png (plot.py, needs numpy + matplotlib)

harness (Program.cs): per seed (1..8 + the six variant seeds) the build stats row + "checks: fails 0 | NaN 0 ..." +
  "deterministic True"; a failing structural check prints its first failure.
wind (WindProg.cs): bark LOD triangle ratios (ids/subset/stems True), the CPU wind mirror ShrubWindModel at high wind and
  the leaf-pinning run (leaf base vs bark distance).
TurtlePatched.cs = Scripts/LSystem/Turtle/TurtleInterpreter.cs with Quaternion.LookRotation/AngleAxis swapped for MQ.*
(managed maths: the Unity natives do not exist outside the Editor). It is re-derived from the source on every run.
"""
import argparse, glob, os, re, shutil, subprocess, sys
HERE = os.path.dirname(os.path.abspath(__file__))
TG = os.path.normpath(os.path.join(HERE, '..', '..', '..'))          # Assets/TerrainGen
UNITY = os.environ.get('UNITY_DATA', r'C:\Program Files\Unity\Hub\Editor\6000.2.6f2\Editor\Data')
OUT = os.path.join(HERE, 'out')

def csc():
    c = sorted(glob.glob(r'C:\Program Files\dotnet\sdk\*\Roslyn\bincore\csc.dll'))
    if not c: sys.exit('no Roslyn csc.dll under C:\\Program Files\\dotnet\\sdk')
    return c[-1]

def patch_turtle():
    src = open(os.path.join(TG, 'Scripts', 'LSystem', 'Turtle', 'TurtleInterpreter.cs'), encoding='utf-8').read()
    n = len(re.findall(r'Quaternion\.(LookRotation|AngleAxis)\(', src))
    dst = re.sub(r'Quaternion\.(LookRotation|AngleAxis)\(', r'MQ.\1(', src)
    if n == 0: sys.exit('TurtleInterpreter.cs has no Quaternion.LookRotation/AngleAxis calls: re-check the patch')
    p = os.path.join(HERE, 'TurtlePatched.cs')
    old = open(p, encoding='utf-8').read() if os.path.exists(p) else None
    if old != dst:
        open(p, 'w', encoding='utf-8', newline='').write(dst)
        print('TurtlePatched.cs refreshed from TurtleInterpreter.cs (%d calls patched)' % n)

def grammar_text(path):
    if not path.endswith('.asset'):
        return path
    import yaml
    body = '\n'.join(l for l in open(path, encoding='utf-8').read().splitlines() if not l.startswith('%') and not l.startswith('---'))
    g = os.path.join(OUT, 'grammar.txt')
    open(g, 'w', encoding='utf-8').write(yaml.safe_load(body)['MonoBehaviour']['source'])
    return g

ap = argparse.ArgumentParser()
ap.add_argument('--grammar', default=os.path.join(TG, 'Config', 'Shrub', 'HazelShrubGrammar.asset'))
ap.add_argument('--only', choices=['build', 'wind'])
ap.add_argument('--dump', action='store_true')
a = ap.parse_args()
os.makedirs(OUT, exist_ok=True)
patch_turtle()
shutil.copyfile(os.path.join(UNITY, 'Managed', 'UnityEngine', 'UnityEngine.CoreModule.dll'), os.path.join(OUT, 'UnityEngine.CoreModule.dll'))
g = grammar_text(os.path.abspath(a.grammar))
rc = 0
for name, rsp, dll in (('build', 'h.rsp', 'harness'), ('wind', 'w.rsp', 'wind')):
    if a.only and a.only != name: continue
    r = subprocess.run(['dotnet', 'exec', csc(), '@' + rsp], cwd=HERE, capture_output=True, text=True)
    if r.returncode != 0:
        print('\n'.join(l for l in (r.stdout + r.stderr).splitlines() if 'error' in l)[:4000]); print('COMPILE FAILED', rsp); sys.exit(1)
    open(os.path.join(OUT, dll + '.runtimeconfig.json'), 'w').write(
        '{"runtimeOptions":{"tfm":"net8.0","framework":{"name":"Microsoft.NETCore.App","version":"8.0.0"},"rollForward":"Major"}}')
    args = ['dotnet', os.path.join(OUT, dll + '.dll'), g] + ([OUT] if a.dump and name == 'build' else [])
    r = subprocess.run(args, cwd=OUT, capture_output=True, text=True)
    print('==', name); print(r.stdout[-12000:]); print(r.stderr[-3000:])
    rc |= r.returncode
if a.dump and not a.only == 'wind':
    seeds = ['11', '23', '37', '41', '59', '73']
    subprocess.run([sys.executable, os.path.join(HERE, 'plot.py'), OUT] + seeds)
    print('plot:', os.path.join(OUT, 'shrubs.png'))
sys.exit(rc)

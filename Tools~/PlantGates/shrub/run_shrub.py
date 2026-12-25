#!/usr/bin/env python3
"""Offline shrub gate: the real Scripts/LSystem + Scripts/Shrub code, compiled with Roslyn outside Unity.

  python run_shrub.py                 build + run both harnesses on Config/Shrub/HazelShrub.asset (its grammar, build
                                      settings and variant seeds)
  python run_shrub.py --species ../../../Config/Shrub/BrambleShrub.asset   another ShrubSpecies asset
  python run_shrub.py --grammar g.txt  a grammar as plain text (or another LSystemGrammarAsset .asset) instead of the
                                      species' grammar (the species' build settings and seeds still apply)
  python run_shrub.py --plot-seeds 1,2,3,4,5,6,7,8   which seeds the --dump plot shows (default: the variant seeds)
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

def unity_yaml(path):
    import yaml
    body = '\n'.join(l for l in open(path, encoding='utf-8').read().splitlines() if not l.startswith('%') and not l.startswith('---'))
    return yaml.safe_load(body)['MonoBehaviour']

def grammar_text(path):
    if not path.endswith('.asset'):
        return path
    g = os.path.join(OUT, 'grammar.txt')
    open(g, 'w', encoding='utf-8').write(unity_yaml(path)['source'])
    return g

def asset_by_guid(guid):
    for meta in glob.glob(os.path.join(TG, '**', '*.asset.meta'), recursive=True):
        with open(meta, encoding='utf-8') as f:
            if ('guid: ' + guid) in f.read(): return meta[:-5]
    sys.exit('no asset with guid ' + guid + ' under ' + TG)

# The species asset's build settings -> out/species_build.txt ("field v1 v2 ..." lines; Species.cs in the harnesses
# sets the matching ShrubBuildSettings fields by reflection, so a new field needs no harness edit) + its seeds.
def species_files(path):
    sp = unity_yaml(path)
    lines = []
    for k, v in (sp.get('build') or {}).items():
        if isinstance(v, dict): vals = [v[c] for c in ('x', 'y', 'z', 'w') if c in v]
        elif isinstance(v, list): vals = v
        else: vals = [v]
        lines.append(k + ' ' + ' '.join(str(x) for x in vals))
    lines.append('#iterationsOverride ' + str(sp.get('iterationsOverride', -1)))
    b = os.path.join(OUT, 'species_build.txt')
    open(b, 'w', encoding='utf-8').write('\n'.join(lines) + '\n')
    seeds = [str(x) for x in (sp.get('variantSeeds') or [11, 23, 37, 41, 59, 73])]
    os.environ['SHRUB_WIDTH'] = str(sp.get('bladeWidthRatio', 0.82))   # the fullness model's leaf width (shell + core plan)
    os.environ['SHRUB_LEAFSHAPE'] = str(sp.get('leafShape', 0))          # 0 Blade, 1 Lobed, 2 NeedleCard (cards: no petiole)
    os.environ['SHRUB_SNOWBENDS'] = str(sp.get('snowBends', 1))         # Task 7k: ShrubSnowDroop bends (WindProg SNOW rows)
    os.environ['SHRUB_SNOWHOLDS'] = str(sp.get('snowHolds', 14))        # Task 7k fix 1: kg/m2 held (far poses, SNOW25 rows)
    return b, seeds, asset_by_guid(sp['grammar']['guid'])

ap = argparse.ArgumentParser()
ap.add_argument('--species', default=os.path.join(TG, 'Config', 'Shrub', 'HazelShrub.asset'))
ap.add_argument('--grammar', default=None)
ap.add_argument('--only', choices=['build', 'wind'])
ap.add_argument('--dump', action='store_true')
ap.add_argument('--plot-seeds', default=None)
a = ap.parse_args()
os.makedirs(OUT, exist_ok=True)
patch_turtle()
shutil.copyfile(os.path.join(UNITY, 'Managed', 'UnityEngine', 'UnityEngine.CoreModule.dll'), os.path.join(OUT, 'UnityEngine.CoreModule.dll'))
build_file, variant_seeds, species_grammar = species_files(os.path.abspath(a.species))
g = grammar_text(os.path.abspath(a.grammar or species_grammar))
print('species', os.path.basename(a.species), '| grammar', os.path.basename(a.grammar or species_grammar), '| variant seeds', ','.join(variant_seeds))
os.environ['SHRUB_BUILD'] = build_file
os.environ['SHRUB_SEEDS'] = ','.join(variant_seeds)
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
    # Task 7l: stdout tail -60000 -> -400000 (it cut seed 1 off a 14-seed hazel run once LEAFREACH added a line per seed)
    print('==', name); print(r.stdout[-400000:]); print(r.stderr[-3000:])
    rc |= r.returncode
if a.dump and not a.only == 'wind':
    seeds = a.plot_seeds.split(',') if a.plot_seeds else variant_seeds
    subprocess.run([sys.executable, os.path.join(HERE, 'plot.py'), OUT] + seeds)
    print('plot:', os.path.join(OUT, 'shrubs.png'))
sys.exit(rc)

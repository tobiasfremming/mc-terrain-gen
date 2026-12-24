#!/usr/bin/env python3
"""Keyword-config fxc gate + byte-identical check against a git ref (the meadow passes' "nine configs" gate).

  python fxc_variants.py                       Grass.shader: 3 variants x 3 light configs, working tree vs HEAD
  python fxc_variants.py --base HEAD~1         compare against another commit of the submodule
  python fxc_variants.py --shader Shrub        Shrub.shader: 11 variants x 3 light configs ('' and _SHRUB_LEAF identical)
  python fxc_variants.py --allow-grass-diff    report, but do not fail, when the plain grass variant changed

Each config compiles every pass (vs + ps) with grass_fxc.py for both trees (the base tree comes from
`git archive <ref> Shaders`). PASS = every config compiles in the working tree AND every binary of the configs listed in
IDENTICAL (Grass: the plain grass variant, i.e. grass + thatch; Shrub: '' and _SHRUB_LEAF) is byte-identical to the base. Other variants print how many
pass binaries changed, for the report. Exit 1 otherwise. Never point this at SandTerrain or Rock.
"""
import argparse, filecmp, io, os, shutil, subprocess, sys, tarfile, tempfile
HERE = os.path.dirname(os.path.abspath(__file__))
TG = os.path.normpath(os.path.join(HERE, '..', '..'))
LIGHTS = ['', '_MAIN_LIGHT_SHADOWS_CASCADE,_SHADOWS_SOFT', '_CASTING_PUNCTUAL_LIGHT_SHADOW']
SHADERS = {
    'Grass': dict(variants=['', '_GRASS_STRAW', '_GRASS_FLOWER'], identical=['']),
    # Shrub: the old ShrubRenderer path ('' bark, _SHRUB_LEAF) must stay byte-identical (the F3 baseline; shrub GPU
    # system plan, Task 5); the ShrubSystem variants (_SHRUB_INSTANCED; _SHRUB_TUBE, Task 6, implies it) report only.
    # _SHRUB_PART (berries and flowers, bramble plan 2026-12-22 Task 3) and its instanced form report only; so do
    # _SHRUB_CORE (the volume core, shrub shell-core plan 2026-12-22) and its instanced form. _SHRUB_DRYWOOD (tree bark:
    # dry wood + callus by UV1.w, GPU trees plan 2026-12-23 Task 6) and its instanced form report only; so do
    # _SHRUB_TREELEAF (tree leaves: lobed oak blades, needle cards; Task 7) and its instanced form.
    # _SHRUB_CUT (Task 7f fix round 2: cut tree bark - range clamp, neighbour walk, bridge clip; cut instances only) reports only.
    'Shrub': dict(variants=['', '_SHRUB_LEAF', '_SHRUB_INSTANCED', '_SHRUB_LEAF,_SHRUB_INSTANCED', '_SHRUB_TUBE',
                            '_SHRUB_PART', '_SHRUB_PART,_SHRUB_INSTANCED', '_SHRUB_CORE', '_SHRUB_CORE,_SHRUB_INSTANCED',
                            '_SHRUB_DRYWOOD', '_SHRUB_DRYWOOD,_SHRUB_INSTANCED', '_SHRUB_DRYWOOD,_SHRUB_INSTANCED,_SHRUB_CUT',
                            '_SHRUB_TREELEAF', '_SHRUB_TREELEAF,_SHRUB_INSTANCED'],
                  identical=['', '_SHRUB_LEAF']),
}
ap = argparse.ArgumentParser()
ap.add_argument('--shader', default='Grass', choices=sorted(SHADERS))
ap.add_argument('--base', default='HEAD', help='git ref of the TerrainGen submodule to compare against')
ap.add_argument('--allow-grass-diff', action='store_true')
a = ap.parse_args()
cfg = SHADERS[a.shader]
work = os.path.join(HERE, 'out', 'variants', a.shader)
if os.path.isdir(work): shutil.rmtree(work)
base_root = os.path.join(work, 'base_src')
os.makedirs(base_root)
tar = subprocess.run(['git', '-C', TG, 'archive', '--format=tar', a.base, 'Shaders'], capture_output=True)
if tar.returncode != 0: sys.exit('git archive %s failed: %s' % (a.base, tar.stderr.decode(errors='replace')))
_t = tarfile.open(fileobj=io.BytesIO(tar.stdout))
try: _t.extractall(base_root, filter='data')
except TypeError: _t.extractall(base_root)   # Python without extraction filters

def build(root, dst, defs):
    out = os.path.join(work, 'tmp')
    if os.path.isdir(out): shutil.rmtree(out)
    r = subprocess.run([sys.executable, os.path.join(HERE, 'grass_fxc.py'), '--no-compute', '--out', out, '--defs', defs,
                        '--shader', os.path.join(root, 'Shaders', a.shader + '.shader')], capture_output=True, text=True)
    shutil.copytree(out, dst, ignore=shutil.ignore_patterns('*.hlsl', '*.cso'))
    return r

fails = 0
for v in cfg['variants']:
    for l in LIGHTS:
        defs = ','.join(x for x in (v, l) if x)
        tag = (v or 'plain') + '__' + (l.split(',')[0] or 'nolight')
        rn = build(TG, os.path.join(work, 'new', tag), defs)
        rb = build(base_root, os.path.join(work, 'base', tag), defs)
        if rn.returncode != 0:
            fails += 1; print('COMPILE FAIL', tag); print(rn.stdout[-3000:])
            continue
        if rb.returncode != 0: print('  (base does not compile for %s; no comparison)' % tag); continue
        nd, bd = os.path.join(work, 'new', tag), os.path.join(work, 'base', tag)
        diff = [f for f in sorted(os.listdir(nd)) if not os.path.exists(os.path.join(bd, f)) or not filecmp.cmp(os.path.join(nd, f), os.path.join(bd, f), shallow=False)]
        must = v in cfg['identical']
        bad = must and diff and not a.allow_grass_diff
        if bad: fails += 1
        print('%-48s ok   changed %2d/%2d %s%s' % (defs or '(plain)', len(diff), len(os.listdir(nd)),
              ' '.join(diff), '  <-- MUST BE IDENTICAL' if bad else ''))
print('PASS' if fails == 0 else 'FAIL (%d)' % fails)
sys.exit(1 if fails else 0)

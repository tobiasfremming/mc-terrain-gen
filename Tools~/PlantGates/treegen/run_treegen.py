#!/usr/bin/env python3
"""Offline gate of Scripts/TreeGen, with the real L-system and ShrubBuild code and the oak's build settings.
python run_treegen.py [--presets Oak,Willow] [--seeds 1,2,3] [--wild 0..1] [--age 0..2] [--plot]   (plots: out/<preset>.png)
The preset name Today = the --species asset as it is, for comparing: --presets Today,Oak --plot"""
import argparse, glob, os, shutil, subprocess, sys
H = os.path.dirname(os.path.abspath(__file__)); SH = os.path.normpath(os.path.join(H, '..', 'shrub')); O = os.path.join(H, 'out')
ap = argparse.ArgumentParser(); ap.add_argument('--presets', default='all'); ap.add_argument('--seeds', default='1,2,3')
ap.add_argument('--wild', default='-1'); ap.add_argument('--age', default='-1'); ap.add_argument('--plot', action='store_true')
ap.add_argument('--tests', action='store_true', help='run Tests/EditMode/TreeGenTests.cs instead')
ap.add_argument('--species', default=os.path.join(H, '..', '..', '..', 'Config', 'Shrub', 'OakTree.asset')); a = ap.parse_args()
os.makedirs(O, exist_ok=True)
sys.argv = ['run_shrub.py', '--species', a.species]
text = open(os.path.join(SH, 'run_shrub.py'), encoding='utf-8').read()
api = {'__file__': os.path.join(SH, 'run_shrub.py'), '__name__': 'shrub_api'}
exec(compile(text[:text.index('ap = argparse')], 'run_shrub.py', 'exec'), api)   # its helpers (turtle patch, asset reader) without its run
os.makedirs(api['OUT'], exist_ok=True); api['patch_turtle']()
build, _, own = api['species_files'](os.path.abspath(a.species)); os.environ['SHRUB_BUILD'] = shutil.copyfile(build, os.path.join(O, 'species_build.txt'))
rsp = [l.strip() for l in open(os.path.join(SH, 'h.rsp'), encoding='utf-8') if l.strip()]
rsp = [os.path.join(H, 'Program.cs') if l == 'Program.cs' else '/out:' + os.path.join(O, 'tg.dll') if l.startswith('/out:') else '/nologo /target:exe /langversion:9 /nowarn:CS0618,CS0649' if l.startswith('/nologo') else l for l in rsp]
rsp = [' '.join(p for p in l.split() if not p.startswith('/out:')) if l.startswith('/nologo') else l for l in rsp] + ['/out:"' + os.path.join(O, 'tg.dll') + '"']
rsp += ['"' + p + '"' for p in glob.glob(os.path.join(H, '..', '..', '..', 'Scripts', 'TreeGen', '*.cs')) if not p.endswith(('TreeLab.cs', 'TreeColliders.cs'))]   # those two need Scripts/Wood
if a.tests:
    T = os.path.join(H, '..', '..', '..'); P = os.environ.get('UNITY_PROJECT', os.path.join(T, '..', '..'))
    nunit = glob.glob(os.path.join(P, 'Library', 'PackageCache', 'com.unity.ext.nunit*', '**', 'nunit.framework.dll'), recursive=True)[0]
    shutil.copyfile(nunit, os.path.join(O, 'nunit.framework.dll')); mscorlib = os.path.join(api['UNITY'], 'NetStandard', 'compat', '2.1.0', 'shims', 'netfx', 'mscorlib.dll')
    rsp = [l for l in rsp if l != os.path.join(H, 'Program.cs')] + ['"' + os.path.join(H, 'TestMain.cs') + '"', '"' + os.path.join(T, 'Tests', 'EditMode', 'TreeGenTests.cs') + '"', '/r:"' + nunit + '"', '/r:"' + mscorlib + '"']
rsp = ['"' + l + '"' if l.endswith('.cs') and not l.startswith('"') else l for l in rsp]
open(os.path.join(O, 'tg.rsp'), 'w', encoding='utf-8').write('\n'.join(rsp))
shutil.copyfile(os.path.join(api['UNITY'], 'Managed', 'UnityEngine', 'UnityEngine.CoreModule.dll'), os.path.join(O, 'UnityEngine.CoreModule.dll'))
r = subprocess.run(['dotnet', 'exec', api['csc'](), '@' + os.path.join(O, 'tg.rsp')], cwd=SH, capture_output=True, text=True)
if r.returncode: print('\n'.join(l for l in (r.stdout + r.stderr).splitlines() if 'error' in l)[:4000]); sys.exit(1)
open(os.path.join(O, 'tg.runtimeconfig.json'), 'w').write('{"runtimeOptions":{"tfm":"net8.0","framework":{"name":"Microsoft.NETCore.App","version":"8.0.0"},"rollForward":"Major"}}')
r = subprocess.run(['dotnet', os.path.join(O, 'tg.dll'), O, a.presets, a.seeds, a.wild, a.age, api['grammar_text'](own)], capture_output=True, text=True); print(r.stdout, r.stderr[-3000:])
if a.plot:
    names = ['Oak', 'Willow', 'Acacia', 'Birch', 'Willow-acacia'] if a.presets == 'all' else a.presets.split(',')
    for n in names: subprocess.run([sys.executable, os.path.join(H, 'plot.py'), O, os.path.join(O, n + '.png'), ''] + [n + s for s in a.seeds.split(',')])
sys.exit(r.returncode)

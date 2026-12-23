"""What the snow of SkyWet.hlsl costs on open ground, as a multiple of the same picture (snow_cost.compute) without snow, which took 0.34 ms at 1700 MHz for 1920 x 1080
on an RTX 3050 laptop. python snow_cost.py [another SkyWet.hlsl to compare with]. YAW=2.4 looks towards the sun, LIGHT=dusk another light. All variants run in turn, shuffled, in short dispatches: the clock wanders and others use the GPU."""
import os, random, subprocess, sys
import numpy as np
import snow_picture as P, sky_hlsl as H
HERE = os.path.dirname(os.path.abspath(__file__)); BARE = .34; CLOCK = 1700
def kernels(other):
    ks = {'this': os.path.join(HERE, 'snow_cost.compute') + ':Main'}
    if other:
        f = os.path.join(HERE, '__pycache__', 'other.compute'); os.makedirs(os.path.dirname(f), exist_ok=True)
        open(f, 'w').write(open(ks['this'][:-5]).read().replace('../../Shaders/Sky/SkyWet.hlsl', os.path.abspath(other).replace('\\', '/'))); ks['other'] = f + ':Main'
    return ks
def bench(ks, cm, pitch, rounds=60, sparkle=1, melt=0):
    jobs = [(k, cm) for k in ks] + [('this', 0)]; T = {j: [[], []] for j in jobs}
    for _ in range(rounds):
        random.shuffle(jobs)
        for i, g in enumerate((3, 11)):      # what counts is how the time grows with the width
            for j in jobs:
                c = {**P.light(os.environ.get('LIGHT','noon')), **P.snow(j[1], melt, sparkle=sparkle), '_WorldSpaceCameraPos': (0, 1.7, 0), '_View': (float(os.environ.get('YAW', 0)), pitch, .58, 1), '_SkyWet': (0, 1, 1, .5), '_SkyWetAt': (1e5, 1, 0, 0), '_SkyWetArea': (0, 0, 1e-5, 0), '_SnowFar': (.45, 0, 0, 0), '_SnowTrailAt': (2, 1024, 1, 224)}
                T[j][i].append(min(H.run(ks[j[0]], c, {'_SnowGrain': GRAIN, '_SnowDrifts': DRIFTS, '_SnowTrail': TRAIL}, {'_Out': OUT}, (g, 135, 1), repeat=4, read=False)['_ms_all'][1:]))
    d = {j: np.array(t[1]) - np.array(t[0]) for j, t in T.items()}; bare = d['this', 0]; ok = bare > 0
    return {k: np.median(d[k, cm][ok] / bare[ok]) for k in ks}
if __name__ == '__main__':
    ks = kernels(sys.argv[1] if len(sys.argv) > 1 else None); GRAIN = P.grain(); DRIFTS = H.Resource(H.device(), (256, 256), 'rg16f'); H.run('Shaders/Snow/SnowField.compute:CSDrifts', {}, {}, {'_DriftsOut': DRIFTS}, read=False); TRAIL = H.Resource(H.device(), (1024, 1024), 'r8un'); OUT = H.Resource(H.device(), (1920, 1080))
    for name, cm, pitch in (('closed, ground all over', 12, -.6), ('patches, ground all over', 1.5, -.6), ('closed, ground in the lower half', 12, 0), ('patches, ground in the lower half', 1.5, 0)):
        r = bench(ks, cm, pitch); print('%-34s' % name + '   '.join('%s x%.2f = %+.2f ms' % (k, v, BARE * (v - 1)) for k, v in r.items()))
    print('ms at %d MHz; the clock now: ' % CLOCK + subprocess.run('nvidia-smi --query-gpu=clocks.sm --format=csv,noheader', shell=True, capture_output=True, text=True).stdout.strip())

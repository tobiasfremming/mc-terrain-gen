"""python plot.py <dump folder> <out.png> <title> <seed>...: side view of the wood (row 1) and wood + leaves (row 2), fast."""
import sys, numpy as np, matplotlib; matplotlib.use('Agg')
import matplotlib.pyplot as plt
from matplotlib.collections import LineCollection
d, out, title, seeds = sys.argv[1], sys.argv[2], sys.argv[3], sys.argv[4:]
fig, ax = plt.subplots(2, len(seeds), figsize=(6 * len(seeds), 12), squeeze=False)
for k, sd in enumerate(seeds):
    S, L = [], []
    for line in open(d + '/dump_' + sd + '.txt'):
        if line[:2] == 'S ': S.append([float(x) for x in line.split()[1:9]])
        elif line[:2] == 'L ': L.append([float(x) for x in line.split()[1:4]])
    S, L = np.array(S), np.array(L)
    top = max(S[:, 1].max(), S[:, 4].max()); ppm = 72 * 5.2 / max(top, np.ptp(S[:, 0]) * 1.1)
    for r in (0, 1):
        a = ax[r][k]; q = S if r else S[S[:, 7] < 3]
        a.add_collection(LineCollection(q[:, [0, 1, 3, 4]].reshape(-1, 2, 2), linewidths=np.maximum(0.3, 2 * q[:, 6] * ppm), colors='#4a3626', capstyle='round'))
        if r: a.scatter(L[:, 0], L[:, 1], s=2.5, c=L[:, 2], cmap='summer', alpha=0.5, lw=0, zorder=3)
        a.set_aspect('equal'); a.autoscale(); a.set_title('%s %s' % (title, sd)); a.grid(alpha=.25)
plt.tight_layout(); plt.savefig(out, dpi=60)

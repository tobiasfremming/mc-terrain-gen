import sys, numpy as np, matplotlib
matplotlib.use('Agg')
import matplotlib.pyplot as plt
from matplotlib.patches import Polygon
seeds = sys.argv[2:]
fig, axes = plt.subplots(2, len(seeds), figsize=(6*len(seeds), 11))
cols = ['#5a4030','#7a5a3a','#9a7a4a','#a08850','#b09860']
for si, sd in enumerate(seeds):
    S=[];V=[];L=[]
    for line in open(sys.argv[1] + '/dump_' + sd + '.txt'):
        p=line.split(); k=p[0]; f=list(map(float,p[1:]))
        (S if k=='S' else V if k=='V' else L).append(f)
    for row,(ia,ib,name) in enumerate([(0,1,'side x-y'),(0,2,'top x-z')]):
        ax = axes[row][si]
        # leaves as small ovate polygons projected
        for l in L:
            b=np.array(l[0:3]); t=np.array(l[3:6]); n=np.array(l[6:9]); ln=l[9]; pet=l[10]
            w=np.cross(n,t); w/=np.linalg.norm(w)+1e-9
            c0=b+t*pet
            pts=[c0, c0+t*ln*0.35+w*ln*0.38, c0+t*ln, c0+t*ln*0.35-w*ln*0.38]
            pts=np.array(pts)[:,[ia,ib]]
            ax.add_patch(Polygon(pts, closed=True, fc='#4f7a2a', ec='#2f4a1a', lw=0.2, alpha=0.75))
        for s in S:
            a=s[0:3]; b=s[3:6]; r=s[6]; lv=int(s[7])
            ax.plot([a[ia],b[ia]],[a[ib],b[ib]], color=cols[min(lv,4)], lw=max(0.3, r*2*72*1.2), solid_capstyle='round', zorder=3 if lv<3 else 2)
        ax.set_aspect('equal'); ax.set_title('seed %s %s' % (sd, name)); ax.grid(alpha=0.3)
plt.tight_layout(); plt.savefig(sys.argv[1] + '/shrubs.png', dpi=70)

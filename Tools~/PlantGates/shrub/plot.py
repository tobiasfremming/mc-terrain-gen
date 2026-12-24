import sys, numpy as np, matplotlib
matplotlib.use('Agg')
import matplotlib.pyplot as plt
from matplotlib.patches import Polygon
seeds = sys.argv[2:]
fig, axes = plt.subplots(2, len(seeds), figsize=(6*len(seeds), 11), squeeze=False)
cols = ['#5a4030','#7a5a3a','#9a7a4a','#a08850','#b09860']
for si, sd in enumerate(seeds):
    S=[];V=[];L=[];P=[];C=[]
    for line in open(sys.argv[1] + '/dump_' + sd + '.txt'):
        p=line.split(); k=p[0]; f=list(map(float,p[1:]))
        if k in 'FO': continue   # Task 7h dump lines (frond / twig cards, crown-normal centres)
        (S if k=='S' else V if k=='V' else P if k=='P' else C if k=='C' else L).append(f)
    for row,(ia,ib,name) in enumerate([(0,1,'side x-y'),(0,2,'top x-z')]):
        ax = axes[row][si]
        # volume cores (shell + core plan 2026-12-22): the convex hull of each core's rest vertices, dark interior green
        for c in C:
            q=np.array(c).reshape(-1,3)[:,[ia,ib]]
            pts=sorted(map(tuple,q)); hull=[]
            for seq in (pts, pts[::-1]):
                part=[]
                for pt in seq:
                    while len(part)>=2 and (part[-1][0]-part[-2][0])*(pt[1]-part[-2][1])-(part[-1][1]-part[-2][1])*(pt[0]-part[-2][0])<=0: part.pop()
                    part.append(pt)
                hull+=part[:-1]
            ax.add_patch(Polygon(np.array(hull), closed=True, fc='#1c2e0e', ec='none', alpha=0.9, zorder=1))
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
        # berries (green / red / black by ripeness) and flowers (white) with their stalks (bramble plan 2026-12-22 Task 3)
        for q in P:
            b=q[0:3]; c=q[3:6]; r=q[6]; kind=int(q[7]); ripe=q[8]
            ax.plot([b[ia],c[ia]],[b[ib],c[ib]], color='#4a5a22', lw=0.6, zorder=4)
            if kind == 1: fc, ec, rr = '#f4f2ea', '#b8b090', r
            else:
                g, rd, bk = np.array([0.62,0.72,0.30]), np.array([0.72,0.09,0.12]), np.array([0.10,0.06,0.12])
                fc = g + (rd-g)*min(1,ripe*2) if ripe < 0.5 else rd + (bk-rd)*min(1,ripe*2-1); ec, rr = '#20101a', r*1.1
            ax.add_patch(matplotlib.patches.Circle((c[ia], c[ib]), rr, fc=fc, ec=ec, lw=0.3, zorder=5))
        ax.set_aspect('equal'); ax.set_title('seed %s %s' % (sd, name)); ax.grid(alpha=0.3)
plt.tight_layout(); plt.savefig(sys.argv[1] + '/shrubs.png', dpi=70)

"""The chosen land -> Config/WorldLab/Land.bytes, the World Build window's input for seed 0.  python export_land.py [OUTFILE]
WLI1, int W, int H, float cell (m) | float32 layers: height, rain, temperature, volcanism, noise for heat, rain, pressure. Row 0 = south"""
import sys,os,struct,numpy as np
HERE=os.path.dirname(os.path.abspath(__file__));D=(os.environ.get('WORLD_PROTO') or os.path.abspath(os.path.join(HERE,'../../../../docs/terrain-research/erosion-proto')))+'/data/';t=np.load(D+'tect_BD.npz');n=np.load(D+'big_n.npy')
out=sys.argv[1] if len(sys.argv)>1 else os.path.join(HERE,'../../Config/WorldLab/Land.bytes');H,W=t['E'].shape
with open(out,'wb') as f:
    f.write(struct.pack('<4siif',b'WLI1',W,H,149333./H))
    for a in(t['E'],t['R'],t['T'],t['volc'],n[...,0],n[...,1],n[...,2]): f.write(np.asarray(a,'<f4').tobytes())
print(out,W,H,os.path.getsize(out))

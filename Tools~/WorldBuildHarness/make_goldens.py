"""Golden files for the C# port, from the Python prototype on a small crop of the chosen land.
python make_goldens.py   (needs docs/terrain-research/erosion-proto and its data/, numba, scipy)
golden/<name>.bin: int W, int H, float32 rows from the south"""
import sys,os,numpy as np
HERE=os.path.dirname(os.path.abspath(__file__));PROTO=os.environ.get('WORLD_PROTO') or os.path.abspath(os.path.join(HERE,'../../../../docs/terrain-research/erosion-proto'));sys.path.insert(0,PROTO)
from core2 import *
def save(n,a):
    a=np.asarray(a,np.float32)
    with open(os.path.join(HERE,'golden',n+'.bin'),'wb') as f: f.write(struct.pack('<ii',a.shape[1],a.shape[0]));f.write(a.astype('<f4').tobytes())
t=np.load(PROTO+'/data/tect_BD.npz');X0,Y0=int(os.environ.get('CROP_X','820')),int(os.environ.get('CROP_Y','400'));cut=lambda a:np.ascontiguousarray(a[Y0:Y0+96,X0:X0+128]).astype(np.float32)
C=149333.0/672;E=cut(t['E']);R=cut(t['R']);T=cut(t['T'])
def grid():
    save('land',E);save('rain',R);save('temperature',T);sea=E<=0
    save('resample',samp(E,140,180,75.,75.,150.,C));a=E.astype(np.float32)
    ys,xs=(75.+np.arange(140)*150.)/C-.5,(75.+np.arange(180)*150.)/C-.5;save('resample_linear',ndi.map_coordinates(a,np.meshgrid(ys,xs,indexing='ij'),order=1,mode='nearest'))
    save('blur_1.6',ndi.gaussian_filter(E,1.6));save('blur_20',ndi.gaussian_filter(E,20.));save('max_9',ndi.maximum_filter(E,9));save('distance',ndi.distance_transform_edt(~sea))
    save('label',ndi.label(sea)[0]);save('fbm_15000_5_7',fbm(96,128,-44444.+75,-24667.+75,150.,15000,5,7))
def flow():
    out=(E<=0);out[0]=out[-1]=True;out[:,0]=out[:,-1]=True;z=E.copy();z[out]=0;f,r,o=flood(z,out,0,0,3);H,W=z.shape;save('flood_filled',f.reshape(H,W));save('flood_receiver',r.reshape(H,W));save('flood_order',o.reshape(1,-1))
    q0=(np.clip(R,.03,1)**1.3*150*150).astype(np.float32);q=accum(r,o,q0);save('flow',q.reshape(H,W));save('flow_rain',q0)
    U=(.25*np.maximum(E,2)).astype(np.float32);K=(1-.75*R).astype(np.float32);S=(.05+.6*T).astype(np.float32);save('cut_uplift',U);save('cut_soft',K);save('cut_slope',S);step(z,f,r,o,q,U,K,S,np.zeros_like(out),150.,1.,.45);save('cut',z)
def erosion():
    """large9.py's own loop, on a crop of 256 x 192 land cells and two coarse levels"""
    import tempfile;a=lambda k:np.ascontiguousarray(t[k][330:522,740:996]).astype(np.float32);p=os.path.join(tempfile.gettempdir(),'world_crop.npz');np.savez(p,E=a('E'),T=a('T'),R=a('R'));save('e_land',a('E'));save('e_rain',a('R'));save('e_temperature',a('T'))
    src=open(PROTO+'/large9.py').read().split('from shape2 import *')[0];old='[(600,90),(300,26),(150,11),(75,5)]';assert old in src;src=src.replace(old,'[(600,10),(300,4)]')
    av=sys.argv;sys.argv=['large9','crop',repr(192*C/1000),'1.2','.085','.20',p];g={};exec(src,g);sys.argv=av
    for n in('rug','can','dol','z','base'): save('e_'+n,g[n])
    import shape2;shape2.SIZE=.2;shape2.fbm=lambda H,W,x,y,d,w,o,k:fbm(H,W,x,y,d,w,o,k) if w>=2*d else np.zeros((H,W),np.float32)   # its noise is finer than this test's cells
    z,out,can,dol,dx=g['z'],g['out'],g['can'],g['dol'],g['dx'];f,rec,order=flood(z,out,0,0,99);q=accum(rec,order,g['q0']).reshape(z.shape);qs=accum(rec,order,np.where(out,0,.25*g['target']*g['gain']*(1+2*(1-can))*dx*dx).astype(np.float32)).reshape(z.shape)
    save('e_flow',q);save('e_outlet',out);z=shape2.floors(z,q,~out,dx,np.clip(.75*can+.6*dol,0,.9));save('e_floors',z);z[out]=np.minimum(g['base'][out],-.5);z,dl,chan,info,sand=shape2.deltas(z,q,qs,rec,out,dx,60);save('e_deltas',np.array(info));save('e_sand',sand);print('deltas',len(info))
def climate():
    """fclimate.py and sheet2.py's temperature on the chosen world, every 6th cell"""
    L=np.load(PROTO+'/data/BD_lookup.npz');k=6;e=np.ascontiguousarray(L['height'][::k,::k]);nz=np.load(PROTO+'/data/big_n.npy')[::k,::k];src=open(PROTO+'/fclimate.py').read().split("if __name__")[0].replace('import wdgpu\n','').replace('_S=wdgpu.SRC','').replace('N=450/1.75','N=450/1.75/%d'%k);g={};exec(src,g);c=g['climate'](e,nz)
    H,W=e.shape;h=e*314/1e6;sea=e<0;lat=np.abs(np.linspace(-1,1,H))[:,None];T=np.clip(1-.8*lat**1.2-np.where(sea,.12+np.clip(-h/.3,0,1)**2*.6,0)+.45*nz[...,0]-np.where(sea,0,np.clip(e/3000,0,1)**1.3*.85)-.34*ss(.74,.96,lat),0,1)
    for n,v in dict(height=e,heat=nz[...,0],wet=nz[...,1],press=nz[...,2],pressure=c['pres'],rain=c['rain'],vapour=c['vap'],temperature=T,wind_x=c['u'],coast=c['coast']).items(): save('c_'+n,v)
def detail():
    """how rough the world map's detail is: spread and likeness at 4, 9 and 22 cells, coarse and fine; and the climate noises' spread"""
    E=np.load(PROTO+'/data/big_E.npy') if os.path.exists(PROTO+'/data/big_E.npy') else np.load('big_E.npy');nz=np.load(PROTO+'/data/big_n.npy');o=[]
    for s in(8,2.2): d=E-ndi.gaussian_filter(E,s*4.5);o.append([d.std()]+[(d[:,:-k]*d[:,k:]).mean()/d.var() for k in(4,9,22)])
    save('m_detail',np.array(o));save('m_climate',np.array([nz[...,k].std() for k in range(3)])[None])
def plates():
    """psim.py: two plates with a continent each, head on, one hot spot; 96 x 96 cells of 1 km, 6 steps"""
    import psim;psim.D=1.;y,x=np.mgrid[0:96,0:96].astype(np.float32);L=(x+.12*y>54).astype(int);w=np.maximum(np.clip((20-np.hypot(y-50,x-30))/9,-1,1),np.clip((17-np.hypot(y-42,x-74))/9,-1,1));e=np.where(w>0,170*w,680*w).astype(np.float32)
    s=psim.Sim(1,5,6,28,dict(L=L,pin=L,e=e));s.v=np.array([[.4,2.4],[-.3,-2.1]]);s.om=np.array([.01,-.015]);s.hot=[(14.,22.,1500.,.1,3)]
    for i in range(6): s.step(i)
    h,own,Q=s.height();save('p_plate',L);save('p_land',e);save('p_height',h);save('p_own',own);save('p_volcanism',s.volcanism(own,Q));save('p_collision',s.flux/s.flux.max());save('p_distance',s.dist);print('plates: highest %.0f, lowest %.0f, crushed %.0f km2'%(h.max(),h.min(),s.crush))
if __name__=='__main__':
    print('crop: land %.0f%%, highest %.0f, lowest %.0f'%(100*(E>0).mean(),E.max(),E.min()));only=sys.argv[1:] or ['grid','flow','erosion','climate','plates','detail'];[globals()[k]() for k in only]

# usage: python make_rock_detail.py [size 1024]. Fine relief of stone, seamless, made from noise only.
# RockDetail.png holds 2 x 3 tiles, to be imported as a texture array (row by row from the top: 0 fieldstone, 1 slab seen from its edge, 2 broken scree, 3 cobble, 4 granite, 5 slab seen on its flat).
# R, G: normal x, y (0.5: none, towards +u and +v, v up). B: height against what lies round it (hollows dark). A: tone of the minerals. A tile is SPAN metres wide.
import numpy as np, sys, os
from PIL import Image
from scipy.spatial import cKDTree
from scipy.ndimage import gaussian_filter
N=int(sys.argv[1]) if len(sys.argv)>1 else 1024; SPAN=0.6; MM=N/(SPAN*1000)       # pixels in a millimetre
g=(np.arange(N)+.5)/N; X,Y=np.meshgrid(g,g)      # Y grows downwards while working
def unit(a): return (a-a.mean())/a.std()
def noise(seed,lo,hi,slope=1.0,ax=1.0,ay=1.0):      # waves between lo and hi millimetres long, stronger the longer; ax, ay: stretched
    r=np.random.default_rng(seed); f=np.fft.fft2(r.standard_normal((N,N))); k=np.fft.fftfreq(N)*N/(SPAN*1000); K=np.hypot(k[None,:]*ax,k[:,None]*ay); w=np.where(K>0,K,1)**-slope
    return unit(np.fft.ifft2(f*w*np.exp(-(K*lo)**4)*(1-np.exp(-(K*hi)**4))).real)
def warp(a,dx,dy):      # millimetres
    from scipy.ndimage import map_coordinates
    j,i=np.meshgrid(np.arange(N),np.arange(N)); return map_coordinates(a,[i+dy*MM,j+dx*MM],order=1,mode='grid-wrap')
def cells(seed,mm,dx=0,dy=0,k=2,ax=1.0):      # distances to the nearest points in millimetres, and which
    r=np.random.default_rng(seed); W=SPAN*1000; n=int(W*W/mm**2*ax); p=r.random((n,2))*[W*ax**0,W]; q=np.stack([(X*W+dx)%W,(Y*W+dy)%W],-1).reshape(-1,2); d,i=cKDTree(p,boxsize=W).query(q,k=k); return d.reshape(N,N,k),i.reshape(N,N,k),p,r
ss=lambda a,b,x:(lambda t:t*t*(3-2*t))(np.clip((x-a)/(b-a),0,1))
def pits(seed,mm,rad,keep=1.0): d,i,p,r=cells(seed,mm,noise(seed+1,3,20)*rad*.25,noise(seed+2,3,20)*rad*.25,1); s=rad*(.4+.9*r.random(len(p)))*(r.random(len(p))<keep)+1e-3; return -np.clip(1-(d[...,0]/s[i[...,0]])**2,0,1)*s[i[...,0]]/rad
def cracks(seed,mm,wide): d,_,_,_=cells(seed,mm,noise(seed+3,8,90)*mm*.16,noise(seed+4,8,90)*mm*.16); return -ss(wide,0,d[...,1]-d[...,0])*ss(.1,1.1,noise(seed+5,60,400))
def hackle(seed,mm,tilt):       # small broken faces, each leaning its own way
    d,i,p,r=cells(seed,mm,noise(seed+1,6,50)*mm*.12,noise(seed+2,6,50)*mm*.12,3); W=SPAN*1000; a=r.normal(0,tilt,(len(p),2)); b=r.normal(0,tilt*mm*.35,len(p)); o=np.full((N,N),-1e9)
    for k in range(3):
        t=i[...,k]; e=(np.stack([X,Y],-1)*W-p[t]+W/2)%W-W/2; o=np.maximum(o,(e*a[t]).sum(-1)+b[t]-.10*d[...,k])
    return o
def fieldstone():
    h=.75*noise(1,1.6,70,1.25)+1.1*pits(10,17,3.6,.6)+.5*pits(13,7,1.6,.5)+1.6*cracks(20,150,1.6)+.35*hackle(24,38,.10)
    return h,.5*noise(30,8,200,1.1)+.35*noise(31,1.2,6,.3)
def slab_edge():
    y=Y*SPAN*1000+5*noise(40,60,500,1.2,1.6,.5); r=np.random.default_rng(41); h=0
    for thick,deep in ((11,1.5),(4.2,.65)):       # sheets, each standing out as far as it happened to break
        n=int(SPAN*1000/thick); e=np.sort((np.arange(n)+.8*r.random(n))/n)*SPAN*1000; yy=(y+.25*thick*noise(int(43+thick),14,120,1,1.5,.5))%(SPAN*1000); i=(np.searchsorted(e,yy)-1)%n; out=r.normal(0,1,n); near=np.minimum((yy-e[i])%(SPAN*1000),(e[(i+1)%n]-yy)%(SPAN*1000)); h=h+deep*(out[i]*ss(0,.8,near)-.9*ss(.9,0,near)+.6*noise(int(60+thick),4,60,.8,2.5,.6)*(.5+.5*np.sin(out[i]*9)))
    return h+.22*noise(47,1.2,14,.8,2.2,.7),.55*noise(48,5,120,1,4,.5)+.4*noise(49,20,300)
def scree(): return 1.0*hackle(50,46,.17)+.75*hackle(53,17,.17)+.3*noise(56,1.2,16,.9)+1.2*cracks(57,190,1.5),.45*noise(60,20,300)+.3*noise(61,1.2,7,.4)
def cobble(): return .30*noise(70,2.0,60,1.0)+.55*pits(72,9,1.5,.45)+.10*noise(75,1.2,3,.2),.45*noise(76,10,260,1,2,.8)+.45*noise(77,1.2,4,.1)
def granite():
    d,i,p,r=cells(80,5.0,noise(81,3,14)*.7,noise(82,3,14)*.7); a=i[...,0]; m=r.random(len(p)); out=r.normal(0,1,len(p)); h=.30*out[a]*ss(0,.8,d[...,1]-d[...,0])-.35*ss(.7,0,d[...,1]-d[...,0])+.65*noise(83,6,110,1.2)+1.1*pits(84,26,4.2,.5)+.12*noise(86,1.2,4,.3)
    return h,gaussian_filter(np.where(m<.2,-2.0,np.where(m<.55,.2,.9))[a],.5*MM,mode='wrap')*.62+.3*noise(87,30,300)
def slab_flat():
    a=noise(90,90,500,.8)+.22*noise(91,3,60,1.3); t=a*.75; f=np.floor(t); w=ss(.93,1,t-f); return 1.1*(f+w)*ss(-.3,.6,noise(97,80,400))+.8*noise(93,14,160,1.3)+.16*noise(92,1.5,30,.8,2,.8)+.7*cracks(94,170,1.1),.5*noise(95,14,300)+.35*noise(96,1.5,12,.6,2,.8)
o=np.zeros((N*3,N*2,4),np.uint8); mm=1/MM       # every kind is brought to its own typical lean, the steepest pressed down to 42 degrees
for k,f in enumerate((fieldstone,slab_edge,scree,cobble,granite,slab_flat)):
    h,t=f(); h=gaussian_filter(h,.45,mode='wrap'); gx=(np.roll(h,-1,1)-np.roll(h,1,1))/(2*mm); gy=-(np.roll(h,-1,0)-np.roll(h,1,0))/(2*mm); s=np.hypot(gx,gy); u=np.tan(np.radians((14,17,16,7,13,9)[k]))/np.median(s); lean=u/np.sqrt(1+(s*u/.9)**2); n=np.stack([-gx*lean,-gy*lean,np.ones_like(h)],-1); n/=np.linalg.norm(n,axis=-1,keepdims=True)
    c=h-gaussian_filter(h,7*MM,mode='wrap'); c=np.clip(.62+.19*c/c.std()*(.5 if k==3 else 1),0,1); a=np.stack([n[...,0]*.5+.5,n[...,1]*.5+.5,c,np.clip(.5+.17*unit(t),0,1)],-1); r,q=divmod(k,2); o[r*N:(r+1)*N,q*N:(q+1)*N]=(a*255+.5).astype(np.uint8)
    step=lambda b:max(np.abs(b[0]-b[-1]).mean()/np.abs(np.diff(b,axis=0)).mean(),np.abs(b[:,0]-b[:,-1]).mean()/np.abs(np.diff(b,axis=1)).mean()); tilt=np.degrees(np.arccos(n[...,2])); print(f.__name__,'relief %.1f mm'%(np.ptp(h)),'tilt p50 %.0f p95 %.0f'%tuple(np.percentile(tilt,[50,95])),'seam/inner step normal %.2f height %.2f'%(step(n),step(c)),'tone mean %.3f'%a[...,3].mean())
d=os.path.dirname(os.path.abspath(__file__)); Image.fromarray(o,'RGBA').save(d+'/RockDetail.png')

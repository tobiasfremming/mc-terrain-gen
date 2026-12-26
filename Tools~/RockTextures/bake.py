# usage: python bake.py ../../Textures/Rocks [relief 0.11]; the printed mean is WARPED_MEAN_MASKS in Rock.shader
# Still, seamless bake of the user's domain-warp shader (pattern(), iTime = 0): colour masks, height = f, OpenGL normal map.
import numpy as np, sys
from PIL import Image
P=6            # shader units per tile (the Shadertoy's screen height), whole number so every octave wraps
N=1024; SS=2; M=N*SS
STRENGTH=float(sys.argv[2]) if len(sys.argv)>2 else 0.11   # relief depth in shader units
def h(x,y): return np.modf(np.sin(x*12.121213+y*4.1231)*43256.12039)[0]%1.0
def noise(x,y,per):
    ix=np.floor(x);iy=np.floor(y);fx=x-ix;fy=y-iy
    a=ix%per;b=iy%per;a1=(ix+1)%per;b1=(iy+1)%per
    u=fx*fx*fx*(6*fx*fx-15*fx+10);v=fy*fy*fy*(6*fy*fy-15*fy+10)
    return (h(a,b)*(1-u)+h(a1,b)*u)*(1-v)+(h(a,b1)*(1-u)+h(a1,b1)*u)*v
def fbm(x,y):
    s=0;a=.5;f=1
    for i in range(5): s=s+a*noise(f*x,f*y,P*f);f*=2;a*=.5
    return s
ss=lambda x:(lambda t:t*t*(3-2*t))(np.clip(x,0,1))
g=(np.arange(M)+.5)/M*P; X,Y=np.meshgrid(g,g)          # row 0 = v 0 (bottom)
q0=fbm(X,Y);q1=fbm(X+5.2,Y+1.3)
r0=fbm(X+4*q0+1.7+1,Y+4*q1+9.2+1);r1=fbm(X+4*q0+8.3,Y+4*q1+2.8)
f=fbm(X+4*r0,Y+4*r1)
# masks, not colours: R = the pattern, G = blend to the middle colour, B = blend to the dark colour. Rock.shader mixes a
# scheme's three colours with them exactly as the shader's pattern() does, so one texture gives any colour scheme.
box=lambda a:a.reshape(N,SS,N,SS,-1).mean((1,3))
alb=box(np.stack([ss(f),ss(np.hypot(q0,q1)),ss(r1)],-1));L=alb
H=box(f)[...,0]
px=P/N;gx=(np.roll(H,-1,1)-np.roll(H,1,1))/(2*px)*STRENGTH;gy=(np.roll(H,-1,0)-np.roll(H,1,0))/(2*px)*STRENGTH
n=np.stack([-gx,-gy,np.ones_like(gx)],-1);n/=np.linalg.norm(n,axis=-1,keepdims=True)
o=sys.argv[1]
Image.fromarray((alb[::-1]*255+.5).astype(np.uint8)).save(o+'/WarpedRockMasks.png');Image.fromarray(((n[::-1]*.5+.5)*255+.5).astype(np.uint8)).save(o+'/WarpedRockNormal.png')
w=lambda a:max(np.abs(a[0]-a[-1]).mean(),np.abs(a[:,0]-a[:,-1]).mean())/np.abs(np.diff(a,axis=0)).mean()
print('mean masks',L.mean((0,1)).round(4),'edge step / inner step: albedo %.2f normal %.2f'%(w(alb),w(n)),'tilt p50/p95 deg',np.degrees(np.arccos(np.percentile(n[...,2],[50,5]))).round(1))

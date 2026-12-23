"""A shaded picture of a World.bytes.  python picture.py World.bytes OUT.png [x0 y0 x1 y1 as shares, y from the south] ; with --compare OTHER.bytes it also prints how alike they are"""
import sys,struct,numpy as np
from PIL import Image
def load(p):
    b=open(p,'rb').read();_,W,H,c,lo,hi,_=struct.unpack('<4siiffff',b[:28]);n=W*H;return np.frombuffer(b,'<u2',n,28).reshape(H,W)/65535.*(hi-lo)+lo,np.frombuffer(b,'u1',4*n,28+2*n).reshape(H,W,4)/255.,np.frombuffer(b,'u1',4*n,28+6*n).reshape(H,W,4)/255.,c
if __name__=='__main__':
    a=sys.argv[1:];other=None
    if '--compare' in a: i=a.index('--compare');other=a[i+1];del a[i:i+2]
    z,A,Bm,c=load(a[0])
    if other: y=load(other)[0];d=np.abs(z-y);print('correlation %.5f, difference median %.2f m, 99%% %.0f m; land %.2f%% / %.2f%%'%(np.corrcoef(z.ravel(),y.ravel())[0,1],np.median(d),np.percentile(d,99),100*(z>0).mean(),100*(y>0).mean()))
    H,W=z.shape
    if len(a)>5: x0,y0,x1,y1=[float(v) for v in a[2:6]];s=np.s_[int(y0*H):int(y1*H),int(x0*W):int(x1*W)];z,A,Bm=z[s],A[s],Bm[s];H,W=z.shape
    gy,gx=np.gradient(z,c);n=np.sqrt(1+gx*gx+gy*gy);sh=np.clip((gx*.5-gy*.5+.7071)/n,0,1.3)[...,None];L=lambda p,q,t:np.array(p)*(1-t)+np.array(q)*t;u=lambda v:np.clip(v,0,1)[...,None]
    g=L([.72,.62,.40],[.30,.47,.20],u((A[...,0]-.25)/.3));g=L(g,[.45,.40,.37],u((z-900)/900));g=L(g,[.93,.95,.98],u((.22-A[...,1]+(z-1500)/9000)/.08));g=L(g,[.85,.76,.55],u(A[...,3]));g=g*(.35+.95*sh);g=L(g,[.12,.32,.52],u(Bm[...,0]));sea=L([.16,.38,.52],[.02,.07,.15],u(-z/600));g=np.where((z<=0)[...,None],sea,g)
    im=Image.fromarray((np.clip(g[::-1],0,1)*255).astype('u1'));k=max(W/2100,.4);im.resize((int(W/k),int(H/k)),Image.LANCZOS).save(a[1])

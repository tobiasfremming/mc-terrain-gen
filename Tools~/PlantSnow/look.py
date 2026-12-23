"""One tree near (LOD0), middle (LOD1, leaves smaller than a pixel) and far (its card), before and after, as Plant.shader and PlantImpostor.shader shade them. Average colour and share of white: python look.py <out.png> Oak,Tree 5 noon,dusk"""
import os, sys, tempfile, numpy as np
from PIL import Image, ImageDraw
HERE=os.path.dirname(os.path.abspath(__file__)); sys.path[:0]=[HERE,HERE+'/../SkyHarness']
import snow_picture as P
from atlas import trees, SETS
TMP=tempfile.mkdtemp(); P0=SETS+'/'; WHITE=np.array([.76,.79,.83]); step=lambda a,b,x:(lambda t:t*t*(3-2*t))(np.clip((x-a)/(b-a),0,1)); norm=lambda v:v/np.maximum(np.linalg.norm(v,axis=-1,keepdims=True),1e-6)
def draw(s,v,l,f,w,h,ss):
    trees('draw',P0+s+'Plant_Prototypes.asset',v,l,f,w,h,ss,TMP+'/d.bin')
    return np.fromfile(TMP+'/d.bin','f4').reshape(h*ss,w*ss,8)[::-1]
def depthf(d,g=.5,close=3.): x=d/(d+.7*close); return x*(1+.004*d)*(1+(1-x)*(1.1-2.6*g))
def sh(L,n): return np.maximum(np.stack([L['unity_SHA'+c][1]*n[...,1]+L['unity_SHA'+c][3] for c in 'rgb'],-1),0)
def mesh(g,L,d,flat,new):
    n=g[...,:3]; up=np.array([0,1.,0]); m=norm(n+(up-n)*flat) if flat else n; alb=g[...,3:6]; sun=np.array(L['_Sun'][:3]); col=np.array(L['_SunCol'][:3])
    f=depthf(d); raw=np.clip(f*step(.05,.6,n[...,1]),0,1); k=raw if not flat else np.clip(f*step(.05,.6,m[...,1]),0,1) if not new else raw+(.25*min(f,1)-raw)*.6*flat
    k=k*np.clip(10*g[...,6],0,1); a=alb+(WHITE-alb)*k[...,None]; dif=np.maximum(np.clip((m@sun+.35)/1.35,0,1),.25)
    lit=a*(col*dif[...,None]+sh(L,m)); gl=alb*1.6; gl/=np.maximum(1,gl.max(-1,keepdims=True)); return gl+(lit-gl)*g[...,6:7],k
def down(c,k,cov,ss):
    r=lambda x:x.reshape(x.shape[0]//ss,ss,x.shape[1]//ss,ss,-1).mean((1,3)); w=r(cov[...,None]); q=np.maximum(w,1e-6); return r(c*cov[...,None])/q,r(k[...,None]*cov[...,None])/q,w[...,0]
def card(s,v,f,L,d,new,h):
    im=np.asarray(Image.open(P0+s+'Plant_Prototypes_Impostor.png').convert('RGBA'),float)[::-1]/255; rows=im.shape[0]//192; c=im[v*128:v*128+128,f*128:f*128+128]; at=rows*128+v*64
    m=linear(np.repeat(np.repeat(im[at:at+64,f*64:f*64+64,1],2,0),2,1))
    a=c[...,3]; alb=linear(c[...,:3]); f0=min(depthf(d),1)
    lum=alb@np.array([.2126,.7152,.0722]); up=(np.arange(128)[:,None]/128+v)/rows
    k=f0*(m if new else step(0,.14,lum)*(.45+.55*up)); a2=alb+(WHITE-alb)*k[...,None]; sun=np.array(L['_Sun'][:3]); col=np.array(L['_SunCol'][:3]); u=np.array([0,1.,0])
    return (a2*(col*(max(sun[1],0)*.7+.3)+sh(L,u)))[::-1],np.broadcast_to(k,a.shape)[::-1],(a>.4)[::-1].astype(float)
linear=lambda c:np.where(c<=.04045,c/12.92,((c+.055)/1.055)**2.4)
def film(c): c=c*3.276; return np.clip(c*(2.51*c+.03)/(c*(2.43*c+.59)+.14),0,1)**(1/2.2)
if __name__=='__main__':
    out,species,depths,lights=sys.argv[1],sys.argv[2].split(','),[float(x) for x in sys.argv[3].split(',')],sys.argv[4].split(','); rows=[]
    for s in species:
        g0=draw(s,0,0,0,128,128,3); g1=draw(s,0,1,0,96,96,4)
        for kind in lights:
            L=P.light(kind)
            for d in depths:
                T=[]
                for name,x in (('near',down(*mesh(g0,L,d,0,0),g0[...,7],3)),('middle old',down(*mesh(g1,L,d,.7,0),g1[...,7],4)),('far old',card(s,0,0,L,d,0,128)),('middle new',down(*mesh(g1,L,d,.7,1),g1[...,7],4)),('far new',card(s,0,0,L,d,1,128))):
                    c,k,w=x; k=k.reshape(w.shape); print('%-10s %-8s %4.1f cm %-11s white %.3f  colour %s'%(s,kind,d,name,(k*w).sum()/w.sum(),np.round((c*w[...,None]).sum((0,1))/w.sum(),3)))
                    sky=sh(L,np.array([0,1.,0])); w=w[...,None]; i=Image.fromarray((film(c*w+sky*(1-w))*255).astype('u1')).resize((300,300),Image.BICUBIC); ImageDraw.Draw(i).text((6,4),name,fill=(20,20,20)); T.append(np.asarray(i))
                rows.append(np.hstack(T))
    Image.fromarray(np.vstack(rows)).save(out)

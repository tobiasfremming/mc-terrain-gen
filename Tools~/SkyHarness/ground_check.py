"""python ground_check.py  -- after any change of a depth formula: TerrainGround.hlsl and Sky/SnowDepth.hlsl must give the same height"""
import os, numpy as np, sky_hlsl as H
rng=np.random.default_rng(1); m=rng.random((576,256,2)).astype('f4'); m[:64]*=np.array([80,200],'f4'); m[64:]=.3+1.4*m[64:]
G=np.zeros((64,64,2),'f4'); G[20:40,20:40]=(-.12,90)
def run(land,near):
    return H.run(os.path.abspath('ground_check.compute')+':Main',{'_SnowHere':(40,80,.004,1),'_SnowLook':(.5,1,0,2.5),'_SnowArea':(32,32,1/400,1),'_SnowFar':(.6,0,0,0),'_SnowLandAt':(128,128,1/16,land),
        '_SnowField':(0,0,1,near),'_SnowFieldAt':(3,30,-7,7),'_GroundMapAt':(32,32,1,63 if near else 0)},{'_SnowMap':m,'_GroundMap':G},{'_Out':(512,512)})['_Out']
for land in (0,1):
    for near in (0,1):
        a=run(land,near); up=a[...,0]; d=np.abs(up+a[...,2]-a[...,1])
        print('wind-laid %d, window %d: height %.2f..%.2f m, largest difference %.7f m, map moves %d points'%(land,near,up.min(),up.max(),d.max(),(a[...,2]!=0).sum()))

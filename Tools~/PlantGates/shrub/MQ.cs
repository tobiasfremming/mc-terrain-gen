using System; using UnityEngine;
public static class MQ {
  public static Quaternion AngleAxis(float deg, Vector3 axis) {
    axis = axis.normalized; double h = deg * Math.PI / 360.0; float s = (float)Math.Sin(h);
    return new Quaternion(axis.x*s, axis.y*s, axis.z*s, (float)Math.Cos(h)); }
  public static Quaternion LookRotation(Vector3 f, Vector3 up) {
    Vector3 z = f.normalized; Vector3 x = Vector3.Cross(up, z).normalized; Vector3 y = Vector3.Cross(z, x);
    float m00=x.x,m01=y.x,m02=z.x,m10=x.y,m11=y.y,m12=z.y,m20=x.z,m21=y.z,m22=z.z;
    float tr = m00+m11+m22; Quaternion q;
    if (tr > 0) { float s = (float)Math.Sqrt(tr+1)*2; q = new Quaternion((m21-m12)/s,(m02-m20)/s,(m10-m01)/s,0.25f*s); }
    else if (m00>m11 && m00>m22) { float s=(float)Math.Sqrt(1+m00-m11-m22)*2; q=new Quaternion(0.25f*s,(m01+m10)/s,(m02+m20)/s,(m21-m12)/s); }
    else if (m11>m22) { float s=(float)Math.Sqrt(1+m11-m00-m22)*2; q=new Quaternion((m01+m10)/s,0.25f*s,(m12+m21)/s,(m02-m20)/s); }
    else { float s=(float)Math.Sqrt(1+m22-m00-m11)*2; q=new Quaternion((m02+m20)/s,(m12+m21)/s,0.25f*s,(m10-m01)/s); }
    return q; }
}
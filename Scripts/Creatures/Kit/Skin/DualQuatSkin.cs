// Creature kit (Vesper skin pass 2, opt-in ImplicitSkin.dualQuaternion): dual-quaternion skinning, the CPU mirror of
// CreatureSkin.hlsl's CreatureDqs (line by line). Each skin matrix (bone world x bind pose: a rotation x uniform scale + a
// translation) becomes a unit dual quaternion and a scale; the vertex's bones are blended as dual quaternions (each turned
// to the heaviest's hemisphere), normalised, and applied to the point scaled by the blended scale. Unlike the linear blend of
// matrices it keeps the volume where the bones turn far apart (a shoulder, a hip, an elbow): the blend of two rigid motions
// is a rigid motion. The membrane and anything whose bones are not rigid stay on the linear blend (the shader decides per
// vertex by its layer). No allocation.
using UnityEngine;

namespace CreatureKit
{
    public static class DualQuatSkin
    {
        // A quaternion (x, y, z, w) without Unity's Vector4 maths (the offline harness's stubs lack it).
        public struct Q
        {
            public float x, y, z, w;
            public Q(float x, float y, float z, float w) { this.x = x; this.y = y; this.z = z; this.w = w; }
            public static Q operator +(Q a, Q b) => new Q(a.x + b.x, a.y + b.y, a.z + b.z, a.w + b.w);
            public static Q operator *(float k, Q a) => new Q(k * a.x, k * a.y, k * a.z, k * a.w);
            public float Dot(Q b) => x * b.x + y * b.y + z * b.z + w * b.w;
            public float Length => Mathf.Sqrt(Dot(this));
        }

        // The rotation of a rotation x uniform scale 3x3 (columns c0, c1, c2, each of length s).
        public static Q Quat(in Matrix4x4 m, out float s)
        {
            Vector3 c0 = m.GetColumn(0), c1 = m.GetColumn(1), c2 = m.GetColumn(2);
            s = c0.magnitude;
            float inv = s > 1e-12f ? 1f / s : 0f;
            float m00 = c0.x * inv, m10 = c0.y * inv, m20 = c0.z * inv;
            float m01 = c1.x * inv, m11 = c1.y * inv, m21 = c1.z * inv;
            float m02 = c2.x * inv, m12 = c2.y * inv, m22 = c2.z * inv;
            float tr = m00 + m11 + m22;
            Q q;
            if (tr > 0f) { float r = Mathf.Sqrt(tr + 1f) * 2f; q = new Q((m21 - m12) / r, (m02 - m20) / r, (m10 - m01) / r, 0.25f * r); }
            else if (m00 > m11 && m00 > m22) { float r = Mathf.Sqrt(1f + m00 - m11 - m22) * 2f; q = new Q(0.25f * r, (m01 + m10) / r, (m02 + m20) / r, (m21 - m12) / r); }
            else if (m11 > m22) { float r = Mathf.Sqrt(1f + m11 - m00 - m22) * 2f; q = new Q((m01 + m10) / r, 0.25f * r, (m12 + m21) / r, (m02 - m20) / r); }
            else { float r = Mathf.Sqrt(1f + m22 - m00 - m11) * 2f; q = new Q((m02 + m20) / r, (m12 + m21) / r, 0.25f * r, (m10 - m01) / r); }
            return (1f / Mathf.Max(1e-12f, q.Length)) * q;
        }

        static Q Mul(Q a, Q b) => new Q(
            a.w * b.x + a.x * b.w + a.y * b.z - a.z * b.y,
            a.w * b.y - a.x * b.z + a.y * b.w + a.z * b.x,
            a.w * b.z + a.x * b.y - a.y * b.x + a.z * b.w,
            a.w * b.w - a.x * b.x - a.y * b.y - a.z * b.z);

        static Vector3 Rotate(Q q, Vector3 v)
        {
            Vector3 u = new Vector3(q.x, q.y, q.z);
            Vector3 t = 2f * Vector3.Cross(u, v);
            return v + q.w * t + Vector3.Cross(u, t);
        }

        // The point p and normal n skinned by bones[0..count) with weights w (summing to 1) of the skin matrices.
        public static void Skin(Matrix4x4[] skin, int[] bones, float[] w, int count, Vector3 p, Vector3 n, out Vector3 op, out Vector3 on)
        {
            Q b0 = default, be = default, q0 = default;
            float sc = 0f;
            for (int i = 0; i < count; i++)
            {
                Matrix4x4 m = skin[bones[i]];
                Q q = Quat(m, out float s);
                Q d = 0.5f * Mul(new Q(m.m03, m.m13, m.m23, 0f), q);
                if (i == 0) q0 = q;
                float wi = q.Dot(q0) < 0f ? -w[i] : w[i];
                b0 = b0 + wi * q; be = be + wi * d; sc += w[i] * s;
            }
            float len = b0.Length;
            if (!(len > 1e-12f)) { op = p; on = n; return; }
            b0 = (1f / len) * b0; be = (1f / len) * be;
            Q tq = 2f * Mul(be, new Q(-b0.x, -b0.y, -b0.z, b0.w));
            op = Rotate(b0, p * sc) + new Vector3(tq.x, tq.y, tq.z);
            on = Rotate(b0, n).normalized;
        }
    }
}

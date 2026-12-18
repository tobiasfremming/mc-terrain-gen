// Creature kit (Wingwalker 2026-10-30, the user: "let the fin and skin flap smooth into the mesh, and let the shoulders also
// smooth into the mesh so that it looks organic ... the hind legs ... smooth those into the mesh as well"): a skirt - the
// fillet a part that sits on a SectionSpine body (a shoulder, a hip, a midline web) grows down to the body with, so its rim
// meets the body's surface tangentially instead of in a step. Pure geometry for the parts' EmitMesh (rest pose, scale 1):
//   Foot      the point the skirt ends on: from a rim point on the body, `width` further out along the body's surface (the
//             direction made square to the surface's outward normal there), pressed onto the posed sections `sink` inside
//             them (SectionSpine.SurfaceExcess, three passes as the parts press their rims);
//   Curve     a cubic Hermite from the part's own surface (a point and its tangent running down toward the body) to the foot
//             (arriving along the body's surface, outward): the part's surface turns smoothly into the body's;
//   Normal    the part's normal blended into the body's along the skirt (smoothstep), so the shading has no seam either.
// Allocation-free; used only when a part's blend / fillet parameter is > 0 (0 = the part as before, to the bit).
using UnityEngine;

namespace CreatureKit
{
    public static class BodySkirt
    {
        // the foot `width` out along the body's surface from the rim point q (dir: the outward way, roughly in the surface)
        public static Vector3 Foot(SectionSpine body, Vector3[] J, Quaternion[] Q, Vector3 q, Vector3 dir, float width, float sink, out Vector3 normal)
        {
            body.SurfaceExcess(J, Q, 1f, q, out Vector3 n0);
            Vector3 d = dir - n0 * Vector3.Dot(dir, n0);
            d = d.sqrMagnitude > 1e-10f ? d.normalized : PartMeshEmitter.Unit(Vector3.Cross(n0, Vector3.up), Vector3.right);
            Vector3 p = q + d * width;
            normal = n0;
            for (int it = 0; it < 3; it++)
            {
                float h = body.SurfaceExcess(J, Q, 1f, p, out Vector3 outw);
                p += outw * (-sink - h);
                normal = outw;
            }
            return p;
        }

        // the skirt's point at t (0 = the part's point a with its tangent ta, 1 = the foot b arriving along tb; both unit),
        // its tangents scaled by the span so the curve neither loops nor flattens
        public static Vector3 Curve(Vector3 a, Vector3 ta, Vector3 b, Vector3 tb, float t)
        {
            float L = (b - a).magnitude;
            float t2 = t * t, t3 = t2 * t;
            return (2f * t3 - 3f * t2 + 1f) * a + (t3 - 2f * t2 + t) * L * ta + (-2f * t3 + 3f * t2) * b + (t3 - t2) * L * tb;
        }

        // the part's normal na turned into the body's nb along the skirt
        public static Vector3 Normal(Vector3 na, Vector3 nb, float t)
        {
            float w = t * t * (3f - 2f * t);
            return PartMeshEmitter.Unit(Vector3.Lerp(na, nb, w), nb);
        }
    }
}

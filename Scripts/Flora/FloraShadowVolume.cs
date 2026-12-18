using UnityEngine;

// GPU-driven flora, step 4: the camera frustum swept toward the main light. It
// contains the frustum itself (everything the camera can show) and everything
// that can throw a main-light shadow into it, so ONE cull against it feeds both
// the main and the shadow pass (PlantScatter draws that list with shadows on).
// The far plane is min(far clip, farDistance); PlantScatter passes the farthest
// species cull as seen from the camera, which covers URP's shadow distance too.
// The sweep is infinite toward the light. As planes (inward normals) for FloraGpuCuller:
//   - every frustum face whose inward normal does not point against the
//     light (dot(n, towardLight) >= 0): sweeping toward the light never
//     crosses it;
//   - one plane per silhouette edge (an edge between a kept and a dropped
//     face), through the edge and parallel to the light direction.
// That is exactly the convex sweep; at most 12 planes (a hexahedron has 6 faces
// and at most 6 silhouette edges). If the count ever exceeds the cap, the extra
// planes are dropped, which only enlarges the volume (more casters, never fewer).
//
// No occlusion test. Main thread only (static scratch).
public static class FloraShadowVolume
{
    public const int MaxPlanes = FloraGpuCuller.MaxPlanes;

    // Corners: 0..3 near (bottom-left, top-left, top-right, bottom-right), 4..7 far, same order.
    // Faces: 0 left, 1 right, 2 bottom, 3 top, 4 near, 5 far.
    static readonly int[] kFaceCorners =
    {
        0, 1, 5, 4,   // left
        3, 2, 6, 7,   // right
        0, 3, 7, 4,   // bottom
        1, 2, 6, 5,   // top
        0, 1, 2, 3,   // near
        4, 5, 6, 7,   // far
    };
    // Edges: corner a, corner b, face p, face q.
    static readonly int[] kEdges =
    {
        0, 1, 0, 4,   1, 2, 3, 4,   2, 3, 1, 4,   3, 0, 2, 4,
        4, 5, 0, 5,   5, 6, 3, 5,   6, 7, 1, 5,   7, 4, 2, 5,
        0, 4, 0, 2,   1, 5, 0, 3,   2, 6, 1, 3,   3, 7, 1, 2,
    };

    const float kParallel = 1e-5f;   // |cos| below which a face counts as parallel to the light (kept)
    const float kEdgeSin = 1e-3f;    // sin(edge, light) below which a silhouette edge gives no plane

    static readonly Vector3[] s_corners = new Vector3[8];
    static readonly Plane[] s_faces = new Plane[6];
    static readonly bool[] s_kept = new bool[6];

    // Fills `planes` (length >= MaxPlanes) and returns the count; 0 when the
    // camera or light direction is unusable (the caller then culls the frustum).
    // Corners come from the camera's own projection matrix (lens shift, physical
    // cameras and custom off-centre projections included). An oblique projection
    // (tilted near plane) returns 0: the caller falls back to the plain frustum.
    public static int Build(Camera cam, float farDistance, Vector3 towardLight, Plane[] planes)
    {
        if (cam == null || planes == null || planes.Length < MaxPlanes) return 0;
        float far = Mathf.Min(cam.farClipPlane, farDistance);
        float near = cam.nearClipPlane;
        if (!(far > near)) return 0;
        Matrix4x4 proj = cam.projectionMatrix;
        if (Mathf.Abs(proj.m20) > 1e-6f || Mathf.Abs(proj.m21) > 1e-6f) return 0;   // oblique near plane
        Matrix4x4 inv = proj.inverse;
        // Camera-relative world axes: the planes are built around the camera (small
        // coordinates, better float precision) and moved out at the end.
        Matrix4x4 toWorld = cam.cameraToWorldMatrix;
        Vector3 origin = cam.transform.position;
        toWorld.m03 = 0f; toWorld.m13 = 0f; toWorld.m23 = 0f;
        for (int c = 0; c < 4; c++)
        {
            // Corner order: bottom-left, top-left, top-right, bottom-right.
            float x = c < 2 ? -1f : 1f, y = c == 0 || c == 3 ? -1f : 1f;
            Vector3 pn = Unproject(inv, x, y, -1f), pf = Unproject(inv, x, y, 1f);   // view space, -z forward
            float zn = -pn.z, zf = -pf.z;
            if (!(zf - zn > 1e-6f)) return 0;
            for (int k = 0; k < 2; k++)
            {
                float t = ((k == 0 ? near : far) - zn) / (zf - zn);
                s_corners[k * 4 + c] = toWorld.MultiplyPoint(pn + (pf - pn) * t);
            }
        }
        int count = BuildFromCorners(towardLight, planes);
        for (int i = 0; i < count; i++) planes[i] = new Plane(planes[i].normal, planes[i].distance - Vector3.Dot(planes[i].normal, origin));
        return count;
    }

    static Vector3 Unproject(in Matrix4x4 inv, float x, float y, float z)
    {
        Vector4 v = inv * new Vector4(x, y, z, 1f);
        return new Vector3(v.x, v.y, v.z) / v.w;
    }

    // s_corners filled: 0..3 near, 4..7 far (bottom-left, top-left, top-right, bottom-right).
    static int BuildFromCorners(Vector3 towardLight, Plane[] planes)
    {
        float lm = towardLight.magnitude;
        if (lm < 1e-6f) return 0;
        Vector3 L = towardLight / lm;

        Vector3 centroid = Vector3.zero;
        for (int i = 0; i < 8; i++) centroid += s_corners[i];
        centroid *= 0.125f;

        int count = 0;
        for (int f = 0; f < 6; f++)
        {
            Vector3 a = s_corners[kFaceCorners[f * 4]], b = s_corners[kFaceCorners[f * 4 + 1]], c = s_corners[kFaceCorners[f * 4 + 2]];
            Vector3 n = Vector3.Cross(b - a, c - a);
            if (n.sqrMagnitude < 1e-12f) { s_kept[f] = false; continue; }   // degenerate (e.g. ortho near = far): drop
            n.Normalize();
            if (Vector3.Dot(n, centroid - a) < 0f) n = -n;   // inward
            s_faces[f] = new Plane(n, a);
            // A face parallel to the light bounds the sweep exactly (dot = 0); float
            // noise must not flip it to "dropped", which would turn its edges --
            // parallel to the light -- into silhouette edges with arbitrary planes.
            s_kept[f] = Vector3.Dot(n, L) >= -kParallel;
            if (s_kept[f] && count < MaxPlanes) planes[count++] = s_faces[f];
        }

        for (int e = 0; e < 12; e++)
        {
            int p = kEdges[e * 4 + 2], q = kEdges[e * 4 + 3];
            if (s_kept[p] == s_kept[q]) continue;
            Vector3 a = s_corners[kEdges[e * 4]], b = s_corners[kEdges[e * 4 + 1]];
            // The plane through an edge (nearly) parallel to the light is undefined:
            // cross(edge, L) is then float noise and gives an arbitrary plane that can
            // cut the frustum (trial 6 of FloraShadowVolumeTests). Test the angle, not
            // the length, and skip such edges -- dropping a plane only enlarges the volume.
            Vector3 n = Vector3.Cross((b - a).normalized, L);
            if (n.magnitude < kEdgeSin) continue;
            n.Normalize();
            if (Vector3.Dot(n, centroid - a) < 0f) n = -n;
            if (count < MaxPlanes) planes[count++] = new Plane(n, a);
        }
        return count;
    }
}

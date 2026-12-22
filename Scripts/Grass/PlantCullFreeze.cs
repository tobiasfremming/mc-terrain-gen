using UnityEngine;

// Freeze cull (F2 in GrassLab; shrub GPU system plan, Task 3): a debug view that keeps one camera's CULL view where it
// was while the camera itself flies on, so you can look at what that view drew from outside. While Active, every plant
// cull for `Camera` (GrassSystem.Render, ShrubRenderer's per-camera cull and draw, and later the ShrubSystem) takes its
// eye and frustum planes from here instead of the camera, and GrassHiZFeature stops rebuilding that camera's Hi-Z
// pyramid and keeps accepting the frozen one (IsFresh). The eye is frozen for the shader's LOD and thinning too, so the
// bins and the morphs agree with the frozen cull.
//
// Off (the default), CullEye / CullPlanes cost one bool test over the live values. Release puts everything back: the
// live eye and planes at once, and the Hi-Z freshness rule (builtFrame >= frameCount - 1) so the frozen pyramid, now
// old, is refused until the pass has rebuilt it for the live view (one frame).
public static class PlantCullFreeze
{
    static readonly Plane[] s_planes = new Plane[6];
    static readonly Vector3[] s_corners = new Vector3[8];
    static readonly Vector3[] s_tmp = new Vector3[4];

    public static bool Active { get; private set; }
    // The frozen camera (null while not Active). Only this camera's culls are frozen; every other camera stays live.
    public static Camera Camera { get; private set; }
    public static Vector3 Eye { get; private set; }
    // GPU projection (not render-into-texture flipped) x view at the freeze, the same convention as the Hi-Z pyramid.
    public static Matrix4x4 ViewProj { get; private set; }
    // Time.frameCount at the freeze (Task 3 review): the frozen camera accepts only a pyramid built from the frame
    // before it on (GrassHiZFeature.IsFresh), never one left over from an earlier, stale pass.
    public static int FreezeFrame { get; private set; } = int.MinValue;

    public static void Freeze(Camera cam)
    {
        if (cam == null) { Release(); return; }
        Camera = cam;
        Eye = cam.transform.position;
        FreezeFrame = Time.frameCount;
        GeometryUtility.CalculateFrustumPlanes(cam, s_planes);
        ViewProj = GL.GetGPUProjectionMatrix(cam.projectionMatrix, false) * cam.worldToCameraMatrix;
        // corners: 0-3 near, 4-7 far, each bottom-left, top-left, top-right, bottom-right (CalculateFrustumCorners)
        var rect = new Rect(0f, 0f, 1f, 1f);
        var l2w = cam.transform.localToWorldMatrix;
        cam.CalculateFrustumCorners(rect, cam.nearClipPlane, UnityEngine.Camera.MonoOrStereoscopicEye.Mono, s_tmp);
        for (int i = 0; i < 4; i++) s_corners[i] = l2w.MultiplyPoint3x4(s_tmp[i]);
        cam.CalculateFrustumCorners(rect, cam.farClipPlane, UnityEngine.Camera.MonoOrStereoscopicEye.Mono, s_tmp);
        for (int i = 0; i < 4; i++) s_corners[4 + i] = l2w.MultiplyPoint3x4(s_tmp[i]);
        Active = true;
    }

    public static void Release()
    {
        Active = false;
        Camera = null;
        FreezeFrame = int.MinValue;
    }

    // True while `cam` is the frozen camera (a destroyed camera releases the freeze).
    public static bool IsFrozen(Camera cam)
    {
        if (!Active) return false;
        if (Camera == null) { Release(); return false; }
        return cam == Camera;
    }

    // The eye a cull for `cam` measures from: the frozen eye for the frozen camera, else `liveEye` unchanged.
    public static Vector3 CullEye(Camera cam, Vector3 liveEye) => IsFrozen(cam) ? Eye : liveEye;

    // The frustum planes a cull for `cam` tests against, into dst (6): the frozen ones for the frozen camera, else the
    // camera's live planes (GeometryUtility.CalculateFrustumPlanes, as before).
    public static void CullPlanes(Camera cam, Plane[] dst)
    {
        if (IsFrozen(cam)) { System.Array.Copy(s_planes, dst, 6); return; }
        GeometryUtility.CalculateFrustumPlanes(cam, dst);
    }

    // The frozen frustum's 8 corners (world): 0-3 near, 4-7 far, each bottom-left, top-left, top-right, bottom-right.
    public static void FrustumCorners(Vector3[] dst8) => System.Array.Copy(s_corners, dst8, 8);
}

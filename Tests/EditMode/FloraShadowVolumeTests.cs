using NUnit.Framework;
using UnityEngine;

namespace TerrainGen.Tests
{
    // GPU flora Task 4: the cull volume (camera frustum swept toward the sun) must
    // never be worse than the plain frustum -- everything the camera can see stays
    // in -- and stays within the kernel's 12 planes. CPU only, one seed.
    public class FloraShadowVolumeTests
    {
        [Test]
        public void SweptVolume_ContainsFrustum_AtMostTwelvePlanes()
        {
            var go = new GameObject("FloraShadowVolumeTests camera");
            try
            {
                Camera cam = go.AddComponent<Camera>();
                var rng = new System.Random(5);
                float R() => (float)rng.NextDouble();
                var planes = new Plane[FloraShadowVolume.MaxPlanes];
                var frustum = new Plane[6];

                // Sun cases relative to the camera, then random ones.
                Vector3[] fixedSuns =
                {
                    new Vector3(0.2f, 0.05f, 1f),    // low, in front
                    new Vector3(0f, 1f, 0f),         // overhead
                    new Vector3(0.1f, 0.3f, -1f),    // behind
                    new Vector3(1f, 0.02f, 0f),      // low, to the side
                    new Vector3(0f, -0.2f, 1f),      // below the horizon, in front
                };

                for (int trial = 0; trial < 200; trial++)
                {
                    cam.orthographic = trial % 10 == 9;
                    cam.fieldOfView = Mathf.Lerp(30f, 100f, R());
                    cam.orthographicSize = Mathf.Lerp(2f, 30f, R());
                    cam.aspect = Mathf.Lerp(0.5f, 2.5f, R());
                    cam.nearClipPlane = Mathf.Lerp(0.05f, 1f, R());
                    cam.farClipPlane = Mathf.Lerp(50f, 1500f, R());
                    cam.transform.SetPositionAndRotation(
                        new Vector3(R() * 200f - 100f, R() * 50f, R() * 200f - 100f),
                        Quaternion.Euler(R() * 170f - 85f, R() * 360f, R() * 20f - 10f));

                    Vector3 sun = trial < fixedSuns.Length * 4
                        ? cam.transform.TransformDirection(fixedSuns[trial % fixedSuns.Length])
                        : Random3(rng);
                    float far = Mathf.Lerp(20f, 700f, R());

                    int count = FloraShadowVolume.Build(cam, far, sun, planes);
                    Assert.Greater(count, 0, $"trial {trial}: built");
                    Assert.LessOrEqual(count, 12, $"trial {trial}: plane count");

                    // Every point inside the plain frustum (far clip at the same far) is inside the swept volume.
                    float savedFar = cam.farClipPlane;
                    cam.farClipPlane = Mathf.Min(savedFar, far);
                    GeometryUtility.CalculateFrustumPlanes(cam, frustum);
                    for (int k = 0; k < 64; k++)
                    {
                        float depth = Mathf.Lerp(cam.nearClipPlane, cam.farClipPlane, R());
                        Vector3 p = cam.ViewportToWorldPoint(new Vector3(R(), R(), depth));
                        bool inFrustum = true;
                        for (int f = 0; f < 6; f++) inFrustum &= frustum[f].GetDistanceToPoint(p) >= -1e-3f;
                        if (!inFrustum) continue;
                        float tol = 1e-3f * (1f + p.magnitude);
                        for (int i = 0; i < count; i++)
                            Assert.GreaterOrEqual(planes[i].GetDistanceToPoint(p), -tol, $"trial {trial}: frustum point {p} outside swept plane {i}");
                    }
                    cam.farClipPlane = savedFar;
                }
            }
            finally { Object.DestroyImmediate(go); }
        }

        // Regression: trial 6 of the test above (seed 5). The sun was the camera's own up,
        // so the left/right faces are parallel to it; float noise dropped one and its
        // edges (also parallel to the sun) produced arbitrary silhouette planes that cut
        // the frustum 6 m in front of the camera.
        [Test]
        public void SweptVolume_SunAlongCameraUp_KeepsFrustum()
        {
            var go = new GameObject("FloraShadowVolumeTests trial 6");
            try
            {
                Camera cam = go.AddComponent<Camera>();
                cam.orthographic = false;
                cam.fieldOfView = 81.07816f;
                cam.aspect = 1.6059929f;
                cam.nearClipPlane = 0.09618883f;
                cam.farClipPlane = 233.23706f;
                cam.transform.SetPositionAndRotation(new Vector3(-14.936989f, 34.92389f, -35.187843f), Quaternion.Euler(-38.971207f, 70.04502f, -6.9035416f));
                var planes = new Plane[FloraShadowVolume.MaxPlanes];
                int count = FloraShadowVolume.Build(cam, 226.67377f, cam.transform.up, planes);
                Assert.Greater(count, 0);
                var p = new Vector3(-14.00f, 40.66f, -33.26f);   // the point Unity reported outside plane 4
                for (int i = 0; i < count; i++)
                    Assert.GreaterOrEqual(planes[i].GetDistanceToPoint(p), -0.01f, $"plane {i}");
                cam.farClipPlane = 226.67377f;
                var rng = new System.Random(6);
                for (int k = 0; k < 2000; k++)
                {
                    Vector3 q = cam.ViewportToWorldPoint(new Vector3((float)rng.NextDouble(), (float)rng.NextDouble(),
                        Mathf.Lerp(cam.nearClipPlane, cam.farClipPlane, (float)rng.NextDouble())));
                    float tol = 1e-3f * (1f + q.magnitude);
                    for (int i = 0; i < count; i++)
                        Assert.GreaterOrEqual(planes[i].GetDistanceToPoint(q), -tol, $"point {q} plane {i}");
                }
            }
            finally { Object.DestroyImmediate(go); }
        }

        static Vector3 Random3(System.Random rng)
        {
            Vector3 v;
            do v = new Vector3((float)rng.NextDouble() * 2f - 1f, (float)rng.NextDouble() * 2f - 1f, (float)rng.NextDouble() * 2f - 1f);
            while (v.sqrMagnitude < 0.01f || v.sqrMagnitude > 1f);
            return v;
        }
    }
}

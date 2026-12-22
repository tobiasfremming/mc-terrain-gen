using NUnit.Framework;
using UnityEngine;

namespace TerrainGen.Tests
{
    // F2 freeze cull (shrub GPU system plan, Task 3): the frozen camera keeps its cull view, every other camera stays live,
    // and Release leaves nothing behind (live eye and planes, and the Hi-Z freshness rule back).
    public class PlantCullFreezeTests
    {
        // Live: a pyramid built last frame or this one is fresh, an older one is refused. Frozen: the kept pyramid is
        // always accepted (it is the frozen view's own depth).
        [Test]
        public void Freeze_IsFreshRule()
        {
            Assert.That(GrassHiZFeature.IsFresh(9, 10, false), Is.True);
            Assert.That(GrassHiZFeature.IsFresh(8, 10, false), Is.False);
            Assert.That(GrassHiZFeature.IsFresh(8, 10, true), Is.True);
            // Task 3 review: frozen in frame 9, the pyramid of frame 8 (the frozen view's) is kept, an older one is not
            Assert.That(GrassHiZFeature.IsFresh(8, 20, true, 9), Is.True);
            Assert.That(GrassHiZFeature.IsFresh(5, 20, true, 9), Is.False);
        }

        [Test]
        public void Freeze_ReleaseRestoresLiveView()
        {
            var goA = new GameObject("FreezeCamA");
            var goB = new GameObject("FreezeCamB");
            try
            {
                var a = goA.AddComponent<Camera>();
                var b = goB.AddComponent<Camera>();
                goA.transform.position = new Vector3(1f, 2f, 3f);
                goB.transform.position = new Vector3(-20f, 5f, 7f);
                goB.transform.rotation = Quaternion.Euler(0f, 90f, 0f);
                Vector3 oldEye = goA.transform.position;
                var oldPlanes = GeometryUtility.CalculateFrustumPlanes(a);

                PlantCullFreeze.Freeze(a);
                goA.transform.position += new Vector3(10f, 0f, 0f);
                Vector3 liveA = goA.transform.position;
                var got = new Plane[6];

                Assert.That(PlantCullFreeze.Active, Is.True);
                Assert.That(PlantCullFreeze.CullEye(a, liveA), Is.EqualTo(oldEye));
                PlantCullFreeze.CullPlanes(a, got);
                AssertPlanes(got, oldPlanes);

                // the second camera keeps its own live view
                Vector3 liveB = goB.transform.position;
                Assert.That(PlantCullFreeze.CullEye(b, liveB), Is.EqualTo(liveB));
                PlantCullFreeze.CullPlanes(b, got);
                AssertPlanes(got, GeometryUtility.CalculateFrustumPlanes(b));

                PlantCullFreeze.Release();
                Assert.That(PlantCullFreeze.Active, Is.False);
                Assert.That(PlantCullFreeze.CullEye(a, liveA), Is.EqualTo(liveA));
                PlantCullFreeze.CullPlanes(a, got);
                AssertPlanes(got, GeometryUtility.CalculateFrustumPlanes(a));
                Assert.That(PlantCullFreeze.CullEye(b, liveB), Is.EqualTo(liveB));
                PlantCullFreeze.CullPlanes(b, got);
                AssertPlanes(got, GeometryUtility.CalculateFrustumPlanes(b));
            }
            finally
            {
                PlantCullFreeze.Release();
                Object.DestroyImmediate(goA);
                Object.DestroyImmediate(goB);
            }
        }

        static void AssertPlanes(Plane[] got, Plane[] want)
        {
            for (int i = 0; i < 6; i++)
            {
                Assert.That(Vector3.Distance(got[i].normal, want[i].normal), Is.LessThan(1e-5f), $"plane {i} normal");
                Assert.That(got[i].distance, Is.EqualTo(want[i].distance).Within(1e-4f), $"plane {i} distance");
            }
        }
    }
}
